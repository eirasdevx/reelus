using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReelUs.Mobile.Services.Remote;

// Formas exactas que devuelven Auth (GoTrue) y las funciones de `supabase/schema.sql`
// de la web. Son solo lectura: el cliente nunca manda ids de dueño, roles ni contadores;
// eso lo deciden las funciones con auth.uid().

/// <summary>Límites del esquema (checks de las tablas). La base es la autoridad; esto evita viajes inútiles.</summary>
public static class CarreteRules
{
    public const int NameMax = 40;
    public const int DescriptionMax = 280;
    public const int ProfileNameMax = 24;
    public const int PhotoLimitMin = 1;
    public const int PhotoLimitMax = 100;
    public const int PhotoLimitDefault = 30;
    public const int PasswordMin = 8;
    public const int CodeLength = 6;

    /// <summary>Alfabeto de los códigos: sin I, O, 0 ni 1.</summary>
    public const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

    public static string? NormalizeCode(string? raw)
    {
        if (raw is null) return null;
        string code = new(raw.Trim().ToUpperInvariant().Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray());
        return code.Length == CodeLength && code.All(CodeAlphabet.Contains) ? code : null;
    }

    /// <summary>Películas de la web. "libre" = cada cual dispara con la que quiera.</summary>
    public static IReadOnlyList<(string Id, string Name)> WebFilms { get; } =
    [
        ("libre", "Libre"),
        ("desechable", "Desechable"),
        ("cromo", "Cromo"),
        ("nocturna", "Nocturna"),
        ("caducado", "Caducado"),
        ("bn", "B/N 400"),
    ];

    public static string FilmName(string? id) =>
        WebFilms.FirstOrDefault(f => f.Id == id).Name
        ?? ReelUs.Mobile.Controls.ProfileNames.Film(id ?? string.Empty);
}

public sealed record AuthUser(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("email")] string? Email,
    [property: JsonPropertyName("user_metadata")] JsonElement? UserMetadata,
    [property: JsonPropertyName("identities")] JsonElement? Identities);

public sealed record AuthSession(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("user")] AuthUser? User);

/// <summary>Respuesta de /auth/v1/signup: con confirmación por correo trae el usuario sin sesión.</summary>
public sealed record SignUpResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("user")] AuthUser? User,
    [property: JsonPropertyName("id")] Guid? Id,
    [property: JsonPropertyName("identities")] JsonElement? Identities);

public sealed record ProfileRow(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name);

public sealed record MemberRow(
    [property: JsonPropertyName("uid")] Guid Uid,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("at")] DateTimeOffset At);

/// <summary>Fila de <c>albums_overview</c> / <c>album_detail</c>.</summary>
public sealed record AlbumRow(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("code")] string Code,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("description")] string? Description,
    [property: JsonPropertyName("owner_id")] Guid OwnerId,
    [property: JsonPropertyName("owner_name")] string? OwnerName,
    [property: JsonPropertyName("reveal_at")] DateTimeOffset RevealAt,
    [property: JsonPropertyName("photo_limit")] int PhotoLimit,
    [property: JsonPropertyName("film")] string? Film,
    [property: JsonPropertyName("allow_incomplete")] bool AllowIncomplete,
    [property: JsonPropertyName("require_photo_to_view")] bool RequirePhotoToView,
    [property: JsonPropertyName("cover_path")] string? CoverPath,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("deleted_at")] DateTimeOffset? DeletedAt,
    [property: JsonPropertyName("members")] List<MemberRow>? Members,
    [property: JsonPropertyName("photo_counts")] Dictionary<string, int>? PhotoCounts,
    [property: JsonPropertyName("photo_total")] int? PhotoTotal)
{
    public int CountFor(Guid uid) =>
        PhotoCounts is not null && PhotoCounts.TryGetValue(uid.ToString("D"), out int n) ? n : 0;

    public bool IsDeleted => DeletedAt is not null;

    public bool DatePassed(DateTimeOffset now) => now >= RevealAt;

    /// <summary>Misma regla que <c>album_is_revealed</c>: fecha pasada y (admite incompletos o nadie falta).</summary>
    public bool IsRevealed(DateTimeOffset now) =>
        !IsDeleted && DatePassed(now) && (AllowIncomplete || MissingMembers().Count == 0);

    public List<MemberRow> MissingMembers() =>
        (Members ?? []).Where(m => CountFor(m.Uid) == 0).ToList();
}

/// <summary>Fila de <c>album_photos</c>.</summary>
public sealed record PhotoRow(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("user_id")] Guid UserId,
    [property: JsonPropertyName("storage_path")] string StoragePath,
    [property: JsonPropertyName("film")] string? Film,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("captured_at")] DateTimeOffset? CapturedAt,
    [property: JsonPropertyName("client_capture_id")] Guid? ClientCaptureId);

public sealed record CreatedAlbumRow(
    [property: JsonPropertyName("album_id")] Guid AlbumId,
    [property: JsonPropertyName("code")] string Code);

public sealed record JoinResult(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("album_id")] Guid? AlbumId);

public sealed record UploadedPhoto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("duplicate")] bool Duplicate);

public sealed record SignedUrlRow(
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("signedURL")] string? SignedUrl,
    [property: JsonPropertyName("error")] string? Error);

/// <summary>Lo que hace falta para crear un carrete (los demás ajustes van con los valores de la web).</summary>
public sealed record NewCarrete(
    string Name,
    string Description,
    DateTimeOffset RevealAt,
    int PhotoLimit,
    string Film,
    bool AllowIncomplete,
    bool RequirePhotoToView);
