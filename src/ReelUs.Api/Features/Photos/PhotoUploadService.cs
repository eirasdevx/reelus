using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ReelUs.Api.Infrastructure;
using ReelUs.Api.Infrastructure.Imaging;
using ReelUs.Api.Infrastructure.Malware;
using ReelUs.Api.Infrastructure.Storage;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Api.Security;
using ReelUs.Core.Imaging;

namespace ReelUs.Api.Features.Photos;

public enum UploadStatus
{
    Published,
    AlreadyPublished,
    InProgress,
    Rejected,
    UnsupportedFormat,
    TooLarge,
    QuotaExceeded,
    ScannerUnavailable,
    ProcessingUnavailable,
}

public sealed record UploadOutcome(UploadStatus Status, Guid? PhotoId = null, string? Reason = null);

/// <summary>
/// Upload state machine: Pending → Quarantined → (scan) → (isolated decode + re-encode) → Validated → Published,
/// or Rejected at any step. Nothing outside the Published state is ever visible to other users.
/// The original bytes are kept only in the private quarantine area and deleted after processing.
/// </summary>
public sealed class PhotoUploadService(
    AppDbContext db,
    IObjectStorage storage,
    IMalwareScanner scanner,
    IImageSanitizer sanitizer,
    IOptions<ImageProcessingOptions> imageOptions,
    IOptions<QuotaOptions> quotas,
    TimeProvider clock,
    AuditLogger audit,
    ILogger<PhotoUploadService> logger)
{
    public async Task<UploadOutcome> UploadAsync(Guid albumId, Guid uploaderId, Guid clientUploadId, byte[] content, CancellationToken ct)
    {
        // Idempotency: a retry with the same key returns the original outcome, never a duplicate.
        var existing = await db.Photos.AsNoTracking()
            .FirstOrDefaultAsync(p => p.AlbumId == albumId && p.UploaderId == uploaderId && p.ClientUploadId == clientUploadId, ct);
        if (existing is not null)
        {
            return existing.Status switch
            {
                PhotoStatus.Published => new UploadOutcome(UploadStatus.AlreadyPublished, existing.Id),
                PhotoStatus.Rejected => new UploadOutcome(UploadStatus.Rejected, existing.Id, existing.RejectionReason),
                _ => new UploadOutcome(UploadStatus.InProgress, existing.Id),
            };
        }

        var limits = imageOptions.Value.ToLimits();
        if (content.LongLength > limits.MaxFileBytes)
        {
            return new UploadOutcome(UploadStatus.TooLarge);
        }

        var q = quotas.Value;
        int albumPhotos = await db.Photos.CountAsync(p => p.AlbumId == albumId && p.Status != PhotoStatus.Rejected, ct);
        long usedBytes = await db.Photos.Where(p => p.UploaderId == uploaderId && p.Status == PhotoStatus.Published).SumAsync(p => (long?)p.SizeBytes, ct) ?? 0;
        if (albumPhotos >= q.MaxPhotosPerAlbum || usedBytes + content.LongLength > q.MaxStorageBytesPerUser)
        {
            return new UploadOutcome(UploadStatus.QuotaExceeded);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var photo = new SharedPhoto
        {
            Id = Guid.NewGuid(),
            AlbumId = albumId,
            UploaderId = uploaderId,
            ClientUploadId = clientUploadId,
            Status = PhotoStatus.Pending,
            SizeBytes = content.LongLength,
            CreatedUtc = now,
        };
        db.Photos.Add(photo);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Concurrent retry with the same idempotency key won the unique index.
            db.ChangeTracker.Clear();
            return new UploadOutcome(UploadStatus.InProgress);
        }

        // 1-3. Size, signature and declared dimensions — managed code, no decoding.
        var inspection = ImageInspector.Inspect(content, limits);
        if (!inspection.IsValid)
        {
            await RejectAsync(photo, inspection.Status.ToString(), ct);
            return inspection.Status switch
            {
                ImageInspectionStatus.UnsupportedFormat or ImageInspectionStatus.Empty => new UploadOutcome(UploadStatus.UnsupportedFormat, photo.Id),
                ImageInspectionStatus.TooLarge => new UploadOutcome(UploadStatus.TooLarge, photo.Id),
                _ => new UploadOutcome(UploadStatus.Rejected, photo.Id, inspection.Status.ToString()),
            };
        }

        // Quarantine (private area, never served).
        photo.QuarantineKey = StorageKeys.Quarantine(photo.Id);
        await storage.PutAsync(StorageArea.Quarantine, photo.QuarantineKey, content, "application/octet-stream", ct);
        photo.Status = PhotoStatus.Quarantined;
        await db.SaveChangesAsync(ct);

        // Antimalware (defence in depth). Fail closed when unavailable.
        var verdict = await scanner.ScanAsync(content, ct);
        if (verdict == ScanVerdict.Infected)
        {
            await RejectAsync(photo, "Malware", ct);
            await audit.WriteAsync(AuditEvents.MalwareDetected, uploaderId, albumId, $"photo:{photo.Id:D}", ct);
            return new UploadOutcome(UploadStatus.Rejected, photo.Id, "Malware");
        }

        if (verdict == ScanVerdict.Unavailable)
        {
            await AbandonAsync(photo, ct); // removed so the client can retry later with the same key
            return new UploadOutcome(UploadStatus.ScannerUnavailable);
        }

        // Decode + orient + strip metadata + re-encode in the isolated worker process.
        var sanitized = await sanitizer.SanitizeAsync(content, ct);
        if (sanitized.Outcome == SanitizeOutcome.Failed)
        {
            await AbandonAsync(photo, ct);
            return new UploadOutcome(UploadStatus.ProcessingUnavailable);
        }

        if (sanitized.Outcome == SanitizeOutcome.Rejected || sanitized.Image is null)
        {
            await RejectAsync(photo, sanitized.Reason ?? "Rejected", ct);
            return new UploadOutcome(UploadStatus.Rejected, photo.Id, sanitized.Reason);
        }

        photo.Status = PhotoStatus.Validated;
        photo.Width = sanitized.Image.Width;
        photo.Height = sanitized.Image.Height;
        photo.SizeBytes = sanitized.Image.Content.LongLength + sanitized.Image.Thumbnail.LongLength;
        await db.SaveChangesAsync(ct);

        photo.ContentKey = StorageKeys.Content(albumId, photo.Id);
        photo.ThumbnailKey = StorageKeys.Thumbnail(albumId, photo.Id);
        await storage.PutAsync(StorageArea.Published, photo.ContentKey, sanitized.Image.Content, "image/jpeg", ct);
        await storage.PutAsync(StorageArea.Published, photo.ThumbnailKey, sanitized.Image.Thumbnail, "image/jpeg", ct);

        string quarantineKey = photo.QuarantineKey;
        photo.QuarantineKey = null;
        photo.Status = PhotoStatus.Published;
        photo.PublishedUtc = clock.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await db.Albums.Where(a => a.Id == albumId).ExecuteUpdateAsync(u => u.SetProperty(a => a.UpdatedUtc, photo.PublishedUtc), ct);

        await DeleteQuarantineAsync(quarantineKey);
        return new UploadOutcome(UploadStatus.Published, photo.Id);
    }

    private async Task RejectAsync(SharedPhoto photo, string reason, CancellationToken ct)
    {
        string? quarantineKey = photo.QuarantineKey;
        photo.Status = PhotoStatus.Rejected;
        photo.RejectionReason = AuditLogger.Sanitize(reason)?[..Math.Min(reason.Length, 64)];
        photo.QuarantineKey = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(AuditEvents.UploadRejected, photo.UploaderId, photo.AlbumId, $"photo:{photo.Id:D};reason:{photo.RejectionReason}", ct);
        if (quarantineKey is not null)
        {
            await DeleteQuarantineAsync(quarantineKey);
        }
    }

    private async Task AbandonAsync(SharedPhoto photo, CancellationToken ct)
    {
        string? quarantineKey = photo.QuarantineKey;
        db.Photos.Remove(photo);
        await db.SaveChangesAsync(ct);
        if (quarantineKey is not null)
        {
            await DeleteQuarantineAsync(quarantineKey);
        }
    }

    private async Task DeleteQuarantineAsync(string key)
    {
        try
        {
            await storage.DeleteAsync(StorageArea.Quarantine, key, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Quarantine object cleanup deferred to reconciliation");
        }
    }
}
