using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ReelUs.Api.Infrastructure.Storage;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;

namespace ReelUs.Api.Infrastructure;

/// <summary>
/// Periodic retention + DB/storage reconciliation:
/// stale Pending/Quarantined uploads, old Rejected rows, expired invitations, dead sessions,
/// old audit events, and storage objects without a matching published row (orphans).
/// </summary>
public sealed class MaintenanceService(IServiceScopeFactory scopes, IOptions<MaintenanceOptions> options, TimeProvider clock, ILogger<MaintenanceService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, options.Value.IntervalMinutes)));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Maintenance run failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
        var o = options.Value;
        var now = clock.GetUtcNow().UtcDateTime;

        var staleBefore = now.AddMinutes(-o.StaleUploadMinutes);
        var stale = await db.Photos.Where(p => (p.Status == PhotoStatus.Pending || p.Status == PhotoStatus.Quarantined || p.Status == PhotoStatus.Validated) && p.CreatedUtc < staleBefore)
            .Select(p => new { p.Id, p.QuarantineKey, p.ContentKey, p.ThumbnailKey }).ToListAsync(ct);
        foreach (var p in stale)
        {
            await TryDelete(storage, StorageArea.Quarantine, p.QuarantineKey, ct);
            await TryDelete(storage, StorageArea.Published, p.ContentKey, ct);
            await TryDelete(storage, StorageArea.Published, p.ThumbnailKey, ct);
        }

        await db.Photos.Where(p => (p.Status == PhotoStatus.Pending || p.Status == PhotoStatus.Quarantined || p.Status == PhotoStatus.Validated) && p.CreatedUtc < staleBefore).ExecuteDeleteAsync(ct);
        await db.Photos.Where(p => p.Status == PhotoStatus.Rejected && p.CreatedUtc < now.AddDays(-o.RejectedRetentionDays)).ExecuteDeleteAsync(ct);
        await db.Invitations.Where(i => (i.ExpiresUtc < now || i.ConsumedUtc != null || i.RevokedUtc != null) && i.CreatedUtc < now.AddDays(-o.InvitationRetentionDays)).ExecuteDeleteAsync(ct);
        await db.RefreshSessions.Where(s => (s.ExpiresUtc < now || s.RevokedUtc != null || s.UsedUtc != null) && s.CreatedUtc < now.AddDays(-o.SessionRetentionDays)).ExecuteDeleteAsync(ct);
        await db.AuditEvents.Where(a => a.OccurredUtc < now.AddDays(-o.AuditRetentionDays)).ExecuteDeleteAsync(ct);

        // Orphans: objects older than the stale window with no live row referencing them.
        await foreach (var obj in storage.ListAsync(StorageArea.Quarantine, ct))
        {
            if (obj.LastModifiedUtc < staleBefore)
            {
                await TryDelete(storage, StorageArea.Quarantine, obj.Key, ct);
            }
        }

        await foreach (var obj in storage.ListAsync(StorageArea.Published, ct))
        {
            if (obj.LastModifiedUtc >= staleBefore || StorageKeys.TryGetPhotoId(obj.Key) is not { } photoId)
            {
                continue;
            }

            bool referenced = await db.Photos.AnyAsync(p => p.Id == photoId && p.Status == PhotoStatus.Published, ct);
            if (!referenced)
            {
                await TryDelete(storage, StorageArea.Published, obj.Key, ct);
            }
        }
    }

    private async Task TryDelete(IObjectStorage storage, StorageArea area, string? key, CancellationToken ct)
    {
        if (key is null) return;
        try
        {
            await storage.DeleteAsync(area, key, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not delete storage object during maintenance");
        }
    }
}
