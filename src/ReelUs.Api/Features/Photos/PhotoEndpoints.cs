using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using ReelUs.Api.Features.Albums;
using ReelUs.Api.Features.Users;
using ReelUs.Api.Infrastructure;
using ReelUs.Api.Infrastructure.Storage;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Api.Security;
using ReelUs.Contracts;

namespace ReelUs.Api.Features.Photos;

public static class PhotoEndpoints
{
    public static RouteGroupBuilder MapPhotoEndpoints(this RouteGroupBuilder api)
    {
        var g = api.MapGroup("/albums/{albumId:guid}/photos").WithTags("Photos");

        g.MapGet("/", ListAsync).Produces<PagedResponse<PhotoResponse>>();
        g.MapPost("/", UploadAsync)
            .RequireRateLimiting(RateLimitPolicies.PhotoUpload)
            .Accepts<IFormFile>("multipart/form-data")
            .Produces<PhotoResponse>(StatusCodes.Status201Created)
            .Produces<PhotoResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status413PayloadTooLarge)
            .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .WithRequestTimeout("upload");
        g.MapGet("/{photoId:guid}", GetAsync).Produces<PhotoResponse>();
        g.MapGet("/{photoId:guid}/content", ContentAsync)
            .RequireRateLimiting(RateLimitPolicies.PhotoDownload)
            .Produces(StatusCodes.Status200OK, contentType: "image/jpeg");
        g.MapDelete("/{photoId:guid}", DeleteAsync).Produces(StatusCodes.Status204NoContent);

        return g;
    }

    private static IQueryable<PhotoResponse> Project(IQueryable<SharedPhoto> photos, Guid me) =>
        photos.Select(p => new PhotoResponse(
            p.Id, p.AlbumId, p.Uploader!.Profile!.DisplayName, p.UploaderId == me, p.Width, p.Height, p.SizeBytes, p.PublishedUtc ?? p.CreatedUtc));

    private static async Task<IResult> ListAsync(
        Guid albumId, int? offset, int? limit, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Read, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        int skip = Math.Max(0, offset ?? 0);
        int take = Math.Clamp(limit ?? 50, 1, ContractLimits.MaxPageSize);
        var published = db.Photos.AsNoTracking().Where(p => p.AlbumId == albumId && p.Status == PhotoStatus.Published);
        int total = await published.CountAsync(ct);
        var items = await Project(published.OrderByDescending(p => p.CreatedUtc).Skip(skip).Take(take), principal.GetUserId()).ToListAsync(ct);
        return Results.Ok(new PagedResponse<PhotoResponse>(items, total, skip, take));
    }

    private static async Task<IResult> GetAsync(Guid albumId, Guid photoId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Read, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        // Photo must belong to the album in the URL AND be published.
        var photo = await Project(db.Photos.AsNoTracking().Where(p => p.Id == photoId && p.AlbumId == albumId && p.Status == PhotoStatus.Published), principal.GetUserId())
            .FirstOrDefaultAsync(ct);
        return photo is null ? AlbumEndpoints.ToProblem(AccessResult.NotFound) : Results.Ok(photo);
    }

    private static async Task<IResult> UploadAsync(
        Guid albumId,
        HttpContext http,
        ClaimsPrincipal principal,
        AppDbContext db,
        AlbumAccessService access,
        PhotoUploadService uploads,
        IOptions<ImageProcessingOptions> imageOptions,
        CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Contribute, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        if (!http.Request.Headers.TryGetValue(ApiHeaders.IdempotencyKey, out var keyValues)
            || !Guid.TryParse(keyValues.ToString(), out var clientUploadId) || clientUploadId == Guid.Empty)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Missing idempotency key",
                detail: $"Se requiere la cabecera {ApiHeaders.IdempotencyKey} con un GUID.");
        }

        long maxFile = imageOptions.Value.MaxFileBytes;
        var bodyLimit = http.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodyLimit is { IsReadOnly: false })
        {
            bodyLimit.MaxRequestBodySize = maxFile + (1024 * 1024); // multipart overhead
        }

        if (!http.Request.HasFormContentType || !(http.Request.ContentType ?? string.Empty).StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Unsupported media type", detail: "Se esperaba multipart/form-data.");
        }

        IFormCollection form;
        try
        {
            form = await http.Request.ReadFormAsync(new FormOptions
            {
                MultipartBodyLengthLimit = maxFile + (1024 * 1024),
                ValueCountLimit = 4,
                KeyLengthLimit = 64,
                MultipartHeadersCountLimit = 8,
                MultipartHeadersLengthLimit = 4096,
            }, ct);
        }
        catch (Exception ex) when (ex is BadHttpRequestException or InvalidDataException or IOException)
        {
            return Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Payload too large", detail: "El archivo supera el tamaño máximo permitido.");
        }

        if (form.Files.Count != 1 || form.Files[0].Name != "file")
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid upload", detail: "Envía exactamente un archivo en el campo «file».");
        }

        var file = form.Files[0];
        if (file.Length <= 0 || file.Length > maxFile)
        {
            return Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Payload too large", detail: "El archivo supera el tamaño máximo permitido.");
        }

        // The client's file name and Content-Type are ignored on purpose.
        byte[] content;
        await using (var stream = file.OpenReadStream())
        using (var buffer = new MemoryStream((int)file.Length))
        {
            await stream.CopyToAsync(buffer, ct);
            content = buffer.ToArray();
        }

        Guid me = principal.GetUserId();
        var outcome = await uploads.UploadAsync(albumId, me, clientUploadId, content, ct);

        return outcome.Status switch
        {
            UploadStatus.Published => Results.Created($"/api/v1/albums/{albumId:D}/photos/{outcome.PhotoId:D}", await LoadAsync(db, outcome.PhotoId!.Value, me, ct)),
            UploadStatus.AlreadyPublished => Results.Ok(await LoadAsync(db, outcome.PhotoId!.Value, me, ct)),
            UploadStatus.InProgress => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Upload in progress", detail: "Esta subida ya se está procesando."),
            UploadStatus.UnsupportedFormat => Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Unsupported format", detail: "Solo se admiten imágenes JPEG o PNG."),
            UploadStatus.TooLarge => Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Payload too large", detail: "El archivo supera el tamaño máximo permitido."),
            UploadStatus.QuotaExceeded => Results.Problem(statusCode: StatusCodes.Status409Conflict, title: "Quota exceeded", detail: "Se ha alcanzado el límite de almacenamiento o de fotos del álbum."),
            UploadStatus.ScannerUnavailable or UploadStatus.ProcessingUnavailable => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "Unavailable", detail: "No se puede validar la foto ahora mismo. Inténtalo más tarde."),
            _ => Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Rejected", detail: "El archivo fue rechazado porque no es una imagen válida o segura."),
        };
    }

    private static async Task<PhotoResponse> LoadAsync(AppDbContext db, Guid photoId, Guid me, CancellationToken ct) =>
        await Project(db.Photos.AsNoTracking().Where(p => p.Id == photoId), me).FirstAsync(ct);

    private static async Task<IResult> ContentAsync(
        Guid albumId, Guid photoId, string? variant, HttpContext http, ClaimsPrincipal principal, AppDbContext db,
        AlbumAccessService access, IObjectStorage storage, CancellationToken ct)
    {
        var (result, _) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Read, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        bool thumbnail = string.Equals(variant, "thumbnail", StringComparison.Ordinal);
        if (variant is not null && !thumbnail && !string.Equals(variant, "full", StringComparison.Ordinal))
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid variant");
        }

        // Only PUBLISHED photos of THIS album; quarantined/rejected never leave the server.
        var keys = await db.Photos.AsNoTracking()
            .Where(p => p.Id == photoId && p.AlbumId == albumId && p.Status == PhotoStatus.Published)
            .Select(p => new { p.ContentKey, p.ThumbnailKey })
            .FirstOrDefaultAsync(ct);
        string? key = thumbnail ? keys?.ThumbnailKey : keys?.ContentKey;
        if (key is null)
        {
            return AlbumEndpoints.ToProblem(AccessResult.NotFound);
        }

        var stream = await storage.OpenReadAsync(StorageArea.Published, key, ct);
        if (stream is null)
        {
            return AlbumEndpoints.ToProblem(AccessResult.NotFound);
        }

        http.Response.Headers.CacheControl = "private, no-store";
        http.Response.Headers.ContentDisposition = $"inline; filename=\"{photoId:N}.jpg\"";
        return Results.Stream(stream, "image/jpeg");
    }

    private static async Task<IResult> DeleteAsync(
        Guid albumId, Guid photoId, ClaimsPrincipal principal, AppDbContext db, AlbumAccessService access,
        IObjectStorage storage, AuditLogger audit, ILoggerFactory loggerFactory, CancellationToken ct)
    {
        var (result, album) = await access.AuthorizeAsync(principal, albumId, AlbumOperations.Read, ct);
        if (result != AccessResult.Allowed) return AlbumEndpoints.ToProblem(result);

        Guid me = principal.GetUserId();
        var photo = await db.Photos.AsNoTracking()
            .Where(p => p.Id == photoId && p.AlbumId == albumId)
            .Select(p => new { p.UploaderId, p.ContentKey, p.ThumbnailKey, p.QuarantineKey })
            .FirstOrDefaultAsync(ct);
        if (photo is null)
        {
            return AlbumEndpoints.ToProblem(AccessResult.NotFound);
        }

        // Members delete only their own photos; the owner may delete any photo in the album.
        if (photo.UploaderId != me && album!.CallerRole != AlbumRole.Owner)
        {
            await audit.WriteAsync(AuditEvents.AccessDenied, me, albumId, $"delete_photo:{photoId:D}", ct);
            return AlbumEndpoints.ToProblem(AccessResult.Forbidden);
        }

        await db.Photos.Where(p => p.Id == photoId && p.AlbumId == albumId).ExecuteDeleteAsync(ct);
        var logger = loggerFactory.CreateLogger("ReelUs.Photos");
        await UserEndpoints.DeleteQuietlyAsync(storage, StorageArea.Published, photo.ContentKey, logger);
        await UserEndpoints.DeleteQuietlyAsync(storage, StorageArea.Published, photo.ThumbnailKey, logger);
        await UserEndpoints.DeleteQuietlyAsync(storage, StorageArea.Quarantine, photo.QuarantineKey, logger);
        return Results.NoContent();
    }
}
