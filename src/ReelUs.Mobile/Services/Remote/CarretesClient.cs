using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using ReelUs.Core.Imaging;
using ReelUs.Core.Validation;
using ReelUs.Mobile.Services.Local;
using SkiaSharp;

namespace ReelUs.Mobile.Services.Remote;

/// <summary>
/// Carretes compartidos sobre el Supabase de la web: funciones RPC, PostgREST y Storage, siempre
/// con el JWT del usuario. Quien decide qué se puede ver, subir o borrar es la RLS y las funciones
/// del esquema (<c>supabase/schema.sql</c> de la web); el cliente nunca envía dueños, roles ni
/// contadores. Las rutas del bucket se construyen aquí con uuids, nunca con texto del usuario.
/// </summary>
public sealed class CarretesClient(IHttpClientFactory httpClientFactory, AuthService auth, ApiOptions options, AppPaths paths)
{
    public const string AuthenticatedClient = "supabase-user";

    /// <summary>Límite del bucket <c>album-media</c> (file_size_limit).</summary>
    private const long BucketMaxBytes = 6 * ImageLimits.MiB;
    private const int UploadMaxSide = 2560;
    private const long MaxDownloadBytes = 8 * ImageLimits.MiB;
    private const int SignTtlSeconds = 3600;
    private const int RemoveBatch = 100;

    private HttpClient Client => httpClientFactory.CreateClient(AuthenticatedClient);

    public Guid MyId => auth.UserId;

    // ------------------------------------------------------------------ perfil

    public async Task<ApiResult<ProfileRow?>> GetMyProfileAsync(CancellationToken ct = default)
    {
        var result = await GetAsync<List<ProfileRow>>($"rest/v1/profiles?select=id,name&id=eq.{MyId:D}", ct).ConfigureAwait(false);
        return result.Ok
            ? new ApiResult<ProfileRow?>(true, result.Value!.FirstOrDefault(), null, result.Status)
            : new ApiResult<ProfileRow?>(false, null, result.Error, result.Status);
    }

    /// <summary>
    /// El perfil (nombre visible) se crea en el primer acceso con el nombre del registro, igual
    /// que en la web. Devuelve null si aún no hay nombre: entonces hay que pedirlo.
    /// </summary>
    public async Task<ApiResult<ProfileRow?>> EnsureProfileAsync(CancellationToken ct = default)
    {
        var current = await GetMyProfileAsync(ct).ConfigureAwait(false);
        if (!current.Ok || current.Value is not null) return current;

        string? pending = auth.PendingProfileName;
        if (string.IsNullOrWhiteSpace(pending)) return current;

        var saved = await SaveProfileAsync(pending, ct).ConfigureAwait(false);
        return saved.Ok
            ? new ApiResult<ProfileRow?>(true, saved.Value, null, saved.Status)
            : new ApiResult<ProfileRow?>(false, null, saved.Error, saved.Status);
    }

    public async Task<ApiResult<ProfileRow>> SaveProfileAsync(string name, CancellationToken ct = default)
    {
        string clean = name.Trim();
        if (clean.Length is 0 or > CarreteRules.ProfileNameMax)
        {
            return new ApiResult<ProfileRow>(false, null, $"El nombre debe tener entre 1 y {CarreteRules.ProfileNameMax} caracteres.", null);
        }

        // El id sale de la sesión; la política `profiles_insert_self` exige que sea auth.uid().
        using var request = new HttpRequestMessage(HttpMethod.Post, "rest/v1/profiles?on_conflict=id")
        {
            Content = JsonContent.Create(new { id = MyId, name = clean }, options: ApiJson.Options),
        };
        request.Headers.Add("Prefer", "resolution=merge-duplicates,return=representation");
        var result = await SendForAsync<List<ProfileRow>>(request, ct).ConfigureAwait(false);
        return result.Ok && result.Value is [var row, ..]
            ? new ApiResult<ProfileRow>(true, row, null, result.Status)
            : new ApiResult<ProfileRow>(false, null, result.Error ?? "No se pudo guardar el nombre.", result.Status);
    }

    /// <summary>Correo de la cuenta (para enseñarlo en Perfil). No se guarda en el dispositivo.</summary>
    public async Task<string?> GetAccountEmailAsync(CancellationToken ct = default)
    {
        var result = await GetAsync<AuthUser>("auth/v1/user", ct).ConfigureAwait(false);
        return result.Ok && result.Value?.Email is { Length: <= 254 } email ? email : null;
    }

    // ---------------------------------------------------------------- carretes

    public Task<ApiResult<List<AlbumRow>>> ListAlbumsAsync(int offset = 0, int limit = 20, CancellationToken ct = default) =>
        RpcAsync<List<AlbumRow>>("albums_overview", new { p_limit = limit, p_offset = offset }, ct);

    public async Task<ApiResult<AlbumRow>> GetAlbumAsync(Guid albumId, CancellationToken ct = default)
    {
        var result = await RpcAsync<List<AlbumRow>>("album_detail", new { p_album_id = albumId }, ct).ConfigureAwait(false);
        if (!result.Ok) return new ApiResult<AlbumRow>(false, null, result.Error, result.Status);
        // La RLS no deja ver carretes ajenos: para quien no está dentro, sencillamente no existe.
        return result.Value is [var row, ..]
            ? new ApiResult<AlbumRow>(true, row, null, result.Status)
            : new ApiResult<AlbumRow>(false, null, "Este carrete ya no está disponible para ti.", HttpStatusCode.NotFound);
    }

    public Task<ApiResult<List<PhotoRow>>> GetPhotosAsync(Guid albumId, int offset, int limit = 40, CancellationToken ct = default) =>
        RpcAsync<List<PhotoRow>>("album_photos", new { p_album_id = albumId, p_offset = offset, p_limit = limit }, ct);

    public async Task<ApiResult<CreatedAlbumRow>> CreateAlbumAsync(NewCarrete input, CancellationToken ct = default)
    {
        var result = await RpcAsync<List<CreatedAlbumRow>>("create_album", new
        {
            p_name = input.Name.Trim(),
            p_description = input.Description.Trim(),
            p_reveal_at = input.RevealAt.ToUniversalTime(),
            p_photo_limit = Math.Clamp(input.PhotoLimit, CarreteRules.PhotoLimitMin, CarreteRules.PhotoLimitMax),
            p_film = input.Film,
            p_allow_incomplete = input.AllowIncomplete,
            p_require_photo_to_view = input.RequirePhotoToView,
            p_date_stamp = "clasico",
            p_camera = "libre",
        }, ct).ConfigureAwait(false);

        return result.Ok && result.Value is [var row, ..]
            ? new ApiResult<CreatedAlbumRow>(true, row, null, result.Status)
            : new ApiResult<CreatedAlbumRow>(false, null, result.Error ?? "No se pudo crear el carrete.", result.Status);
    }

    public async Task<ApiResult<Guid>> JoinAlbumAsync(string code, CancellationToken ct = default)
    {
        string? clean = CarreteRules.NormalizeCode(code);
        if (clean is null)
        {
            return new ApiResult<Guid>(false, default, "Un código son 6 letras y números (sin I, O, 0 ni 1).", null);
        }

        var result = await RpcAsync<JoinResult>("join_album", new { p_code = clean }, ct).ConfigureAwait(false);
        if (!result.Ok || result.Value is null) return new ApiResult<Guid>(false, default, result.Error, result.Status);
        if (result.Value.Ok && result.Value.AlbumId is { } id) return new ApiResult<Guid>(true, id, null, result.Status);

        string message = result.Value.Error switch
        {
            "rate_limit" => "Demasiados códigos fallidos. Espera un rato antes de volver a probar.",
            "deleted" => "Ese carrete se ha eliminado.",
            _ => "No hay ningún carrete con ese código.",
        };
        return new ApiResult<Guid>(false, default, message, result.Status);
    }

    /// <summary>Solo el dueño (política <c>albums_update_owner</c>); el servidor lo comprueba.</summary>
    public async Task<ApiResult> RenameAlbumAsync(Guid albumId, string name, CancellationToken ct = default)
    {
        string clean = name.Trim();
        if (clean.Length is 0 or > CarreteRules.NameMax)
        {
            return new ApiResult(false, $"El nombre debe tener entre 1 y {CarreteRules.NameMax} caracteres.", null);
        }

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"rest/v1/albums?id=eq.{albumId:D}")
        {
            Content = JsonContent.Create(new { name = clean }, options: ApiJson.Options),
        };
        request.Headers.Add("Prefer", "return=minimal");
        return await SendAsync(request, ct).ConfigureAwait(false);
    }

    public Task<ApiResult> RevealAlbumAsync(Guid albumId, CancellationToken ct = default) =>
        RpcVoidAsync("reveal_album", new { p_album_id = albumId }, ct);

    public Task<ApiResult> ForgetAlbumAsync(Guid albumId, CancellationToken ct = default) =>
        RpcVoidAsync("forget_album", new { p_album_id = albumId }, ct);

    public Task<ApiResult> PurgeDeletedAlbumsAsync(CancellationToken ct = default) =>
        RpcVoidAsync("purge_my_deleted_albums", new { }, ct);

    /// <summary>
    /// Como la web: primero se retiran los archivos (Storage no se vacía desde SQL) y solo si eso
    /// sale bien se marca el carrete. Si falla a medias, las filas siguen y se puede reintentar.
    /// </summary>
    public async Task<ApiResult> DeleteAlbumAsync(AlbumRow album, CancellationToken ct = default)
    {
        var files = new List<string>();
        if (IsMediaPath(album.CoverPath)) files.Add(album.CoverPath!);

        for (int offset = 0; ; offset += 200)
        {
            var page = await GetPhotosAsync(album.Id, offset, 200, ct).ConfigureAwait(false);
            if (!page.Ok || page.Value is null) return new ApiResult(false, page.Error, page.Status);
            foreach (var photo in page.Value.Where(p => IsMediaPath(p.StoragePath)))
            {
                files.Add(photo.StoragePath);
                files.Add(ThumbPathFor(photo.StoragePath));
            }

            if (page.Value.Count < 200) break;
        }

        for (int i = 0; i < files.Count; i += RemoveBatch)
        {
            var removed = await RemoveFilesAsync(files.Skip(i).Take(RemoveBatch).ToList(), ct).ConfigureAwait(false);
            if (!removed.Ok) return removed;
        }

        return await RpcVoidAsync("delete_album", new { p_album_id = album.Id }, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------- fotos

    /// <summary>
    /// Sube una foto local (ya procesada y re-codificada por ReelUs, sin EXIF) al carrete.
    /// El identificador de captura se deriva de (foto local, carrete): un reintento tras un fallo
    /// de red nunca crea un duplicado (lo garantiza <c>upload_photo</c>). El archivo local no se toca.
    /// </summary>
    public async Task<ApiResult<UploadedPhoto>> UploadPhotoAsync(
        Guid albumId, Guid localPhotoId, string photoPath, string? thumbnailPath, string film, DateTimeOffset capturedAt, CancellationToken ct = default)
    {
        Guid captureId = DeriveCaptureId(localPhotoId, albumId);
        string path = $"albums/{albumId:D}/photos/{captureId:D}.jpg";

        try
        {
            byte[] jpeg = await PrepareForUploadAsync(photoPath, ct).ConfigureAwait(false);
            var main = await UploadFileAsync(path, jpeg, ct).ConfigureAwait(false);
            if (!main.Ok) return new ApiResult<UploadedPhoto>(false, null, main.Error, main.Status);

            // La miniatura es un extra: si falla, la web y la app caen a la foto grande.
            if (thumbnailPath is not null && File.Exists(thumbnailPath))
            {
                byte[] thumb = await File.ReadAllBytesAsync(thumbnailPath, ct).ConfigureAwait(false);
                if (thumb.Length <= BucketMaxBytes)
                {
                    _ = await UploadFileAsync(ThumbPathFor(path), thumb, ct).ConfigureAwait(false);
                }
            }

            var result = await RpcAsync<UploadedPhoto>("upload_photo", new
            {
                p_album_id = albumId,
                p_capture_id = captureId,
                p_storage_path = path,
                p_film = film.Length <= 20 ? film : film[..20],
                p_captured_at = capturedAt.ToUniversalTime(),
            }, ct).ConfigureAwait(false);

            if (!result.Ok && result.Status is { } status && (int)status is >= 400 and < 500 && status != HttpStatusCode.Unauthorized)
            {
                // El servidor ha dicho que no (carrete cerrado, límite gastado): el archivo no
                // tendrá fila nunca, así que se retira para no dejarlo huérfano en el bucket.
                _ = await RemoveFilesAsync([path, ThumbPathFor(path)], ct).ConfigureAwait(false);
            }

            return result;
        }
        catch (Exception ex) when (AuthService.IsNetwork(ex, ct))
        {
            return Offline<UploadedPhoto>();
        }
        catch (Exception ex) when (ex is InvalidDataException or ImageRejectedException or IOException)
        {
            return new ApiResult<UploadedPhoto>(false, null, "No se pudo preparar la foto para subirla.", null);
        }
    }

    /// <summary>Firma rutas del bucket (la RLS decide cuáles). Las que no se pueden ver no vuelven.</summary>
    public async Task<Dictionary<string, Uri>> SignAsync(IReadOnlyCollection<string> storagePaths, CancellationToken ct = default)
    {
        var map = new Dictionary<string, Uri>(StringComparer.Ordinal);
        var clean = storagePaths.Where(IsMediaPath).Distinct(StringComparer.Ordinal).Take(100).ToList();
        if (clean.Count == 0) return map;

        var result = await PostForAsync<List<SignedUrlRow>>(
            $"storage/v1/object/sign/{SupabaseConfig.MediaBucket}", new { expiresIn = SignTtlSeconds, paths = clean }, ct).ConfigureAwait(false);
        if (!result.Ok || result.Value is null) return map;

        foreach (var row in result.Value)
        {
            if (row.Path is null || row.SignedUrl is null || row.Error is not null) continue;
            // signedURL viene relativo ("/object/sign/..."): siempre se cuelga de NUESTRO servidor.
            if (!row.SignedUrl.StartsWith("/object/sign/", StringComparison.Ordinal)) continue;
            if (Uri.TryCreate(options.BaseUri, "storage/v1" + row.SignedUrl, out var url) && url.Host == options.BaseUri.Host)
            {
                map[row.Path] = url;
            }
        }

        return map;
    }

    /// <summary>
    /// Descarga a la caché desechable una foto ya firmada. Se valida tamaño y firma de formato
    /// (JPEG/WebP/PNG) antes de escribir nada. La decodifica luego el visor del sistema.
    /// </summary>
    public async Task<string?> DownloadAsync(string storagePath, Uri signedUrl, CancellationToken ct = default)
    {
        string ext = Path.GetExtension(storagePath).ToLowerInvariant() switch
        {
            ".webp" => ".webp",
            ".png" => ".png",
            _ => ".jpg",
        };
        string name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(storagePath)))[..32].ToLowerInvariant() + ext;
        string target = PathGuard.ResolveWithin(paths.SharedCache, name);
        if (File.Exists(target)) return target;

        try
        {
            // La URL firmada ya es la credencial: sin cabeceras de sesión.
            using var response = await httpClientFactory.CreateClient(AuthService.AnonymousClient)
                .GetAsync(signedUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength is > MaxDownloadBytes) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            byte[] bytes = await AtomicFile.ReadBoundedAsync(stream, MaxDownloadBytes, ct).ConfigureAwait(false);
            if (!LooksLikeImage(bytes)) return null;

            await AtomicFile.WriteAsync(target, bytes, ct).ConfigureAwait(false);
            return target;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException || AuthService.IsNetwork(ex, ct))
        {
            return null;
        }
    }

    public static string ThumbPathFor(string storagePath) =>
        System.Text.RegularExpressions.Regex.Replace(storagePath, @"(\.[A-Za-z0-9]+)$", "-thumb$1");

    // ----------------------------------------------------------------- helpers

    private static readonly System.Text.RegularExpressions.Regex MediaPath = new(
        @"^albums/[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}/(photos/[A-Za-z0-9._-]+|cover[A-Za-z0-9._-]*)\.(jpg|jpeg|webp)$",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static bool IsMediaPath(string? value) => value is not null && value.Length < 300 && MediaPath.IsMatch(value);

    internal static Guid DeriveCaptureId(Guid localPhotoId, Guid albumId)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.ASCII.GetBytes($"reelus-capture:{localPhotoId:N}:{albumId:N}"), hash);
        Span<byte> bytes = hash[..16];
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // versión 5 (derivado por nombre)
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // variante RFC 4122
        return new Guid(bytes);
    }

    private static bool LooksLikeImage(ReadOnlySpan<byte> b) =>
        (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF)
        || (b.Length > 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8))
        || (b.Length > 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));

    /// <summary>Si la foto supera el límite del bucket, se reduce (es nuestra propia salida JPEG).</summary>
    private static async Task<byte[]> PrepareForUploadAsync(string photoPath, CancellationToken ct)
    {
        byte[] bytes = await File.ReadAllBytesAsync(photoPath, ct).ConfigureAwait(false);
        if (bytes.Length <= BucketMaxBytes) return bytes;

        return await Task.Run(() =>
        {
            using var decoded = SafeImageDecoder.Decode(bytes, ImageLimits.LocalCapture, ct);
            using var small = SafeImageDecoder.Resize(decoded, UploadMaxSide);
            using var image = SKImage.FromBitmap(small);
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, 85) ?? throw new InvalidDataException("encode");
            byte[] result = data.ToArray();
            return result.Length <= BucketMaxBytes ? result : throw new InvalidDataException("too large");
        }, ct).ConfigureAwait(false);
    }

    private async Task<ApiResult> UploadFileAsync(string path, byte[] content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"storage/v1/object/{SupabaseConfig.MediaBucket}/{path}")
        {
            Content = new ByteArrayContent(content),
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        request.Headers.Add("x-upsert", "false");
        request.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.FromDays(365) };

        using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return ApiResult.Success();

        // Reintento de una subida que ya llegó: el archivo está, se sigue con la fila.
        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Conflict || body.Contains("Duplicate", StringComparison.OrdinalIgnoreCase)
            || body.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            return ApiResult.Success();
        }

        return new ApiResult(false, response.StatusCode == HttpStatusCode.Forbidden
            ? "No puedes subir fotos a este carrete."
            : "No se pudo subir la foto.", response.StatusCode);
    }

    private async Task<ApiResult> RemoveFilesAsync(List<string> files, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"storage/v1/object/{SupabaseConfig.MediaBucket}")
        {
            Content = JsonContent.Create(new { prefixes = files }, options: ApiJson.Options),
        };
        return await SendAsync(request, ct).ConfigureAwait(false);
    }

    private Task<ApiResult<T>> RpcAsync<T>(string function, object args, CancellationToken ct) =>
        PostForAsync<T>($"rest/v1/rpc/{function}", args, ct);

    private async Task<ApiResult> RpcVoidAsync(string function, object args, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"rest/v1/rpc/{function}")
        {
            Content = JsonContent.Create(args, options: ApiJson.Options),
        };
        return await SendAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<ApiResult<T>> PostForAsync<T>(string path, object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: ApiJson.Options) };
        return await SendForAsync<T>(request, ct).ConfigureAwait(false);
    }

    private async Task<ApiResult<T>> GetAsync<T>(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await SendForAsync<T>(request, ct).ConfigureAwait(false);
    }

    private async Task<ApiResult<T>> SendForAsync<T>(HttpRequestMessage request, CancellationToken ct)
    {
        if (!options.IsConfigured) return new ApiResult<T>(false, default, AuthService.NotConfigured().Error, null);
        try
        {
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return await ApiJson.ReadAsync<T>(response, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (AuthService.IsNetwork(ex, ct))
        {
            return Offline<T>();
        }
    }

    private async Task<ApiResult> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (!options.IsConfigured) return AuthService.NotConfigured();
        try
        {
            using var response = await Client.SendAsync(request, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? ApiResult.Success()
                : new ApiResult(false, await ApiJson.ReadErrorAsync(response, ct).ConfigureAwait(false), response.StatusCode);
        }
        catch (Exception ex) when (AuthService.IsNetwork(ex, ct))
        {
            return AuthService.Offline();
        }
    }

    private static ApiResult<T> Offline<T>() => new(false, default, AuthService.Offline().Error, null);
}
