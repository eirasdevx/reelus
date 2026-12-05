using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ReelUs.Mobile.Services.Remote;

public sealed record ApiResult(bool Ok, string? Error, HttpStatusCode? Status)
{
    public static ApiResult Success() => new(true, null, null);
}

public sealed record ApiResult<T>(bool Ok, T? Value, string? Error, HttpStatusCode? Status);

/// <summary>
/// Guarda el refresh token en el almacén seguro de la plataforma (SecureStorage). El access token
/// solo vive en memoria. Si SecureStorage no está disponible la sesión simplemente no se
/// conserva: NO hay alternativa insegura.
/// </summary>
public sealed class TokenStore(ILogger<TokenStore> logger)
{
    private const string RefreshTokenKey = "reelus.sb.refresh_token";
    private const string UserIdKey = "reelus.sb.user_id";
    private string? _accessToken;
    private DateTime _accessTokenExpiresUtc;
    private string? _refreshToken;

    public string? AccessToken => _accessToken is not null && DateTime.UtcNow < _accessTokenExpiresUtc.AddSeconds(-30) ? _accessToken : null;
    public string? RefreshToken => _refreshToken;
    public bool HasSession => _refreshToken is not null;

    /// <summary>uid de Supabase (auth.users.id). No es secreto: sirve para pintar "tus" disparos.</summary>
    public Guid UserId { get; private set; }

    public async Task LoadAsync()
    {
        try
        {
            _refreshToken = await SecureStorage.Default.GetAsync(RefreshTokenKey).ConfigureAwait(false);
            string? uid = await SecureStorage.Default.GetAsync(UserIdKey).ConfigureAwait(false);
            UserId = Guid.TryParse(uid, out var g) ? g : Guid.Empty;
            if (UserId == Guid.Empty)
            {
                _refreshToken = null;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SecureStorage unavailable; session will not be persisted");
            _refreshToken = null;
        }
    }

    public async Task SaveAsync(string accessToken, DateTime accessExpiresUtc, string refreshToken, Guid userId)
    {
        _accessToken = accessToken;
        _accessTokenExpiresUtc = accessExpiresUtc;
        _refreshToken = refreshToken;
        UserId = userId;
        try
        {
            await SecureStorage.Default.SetAsync(RefreshTokenKey, refreshToken).ConfigureAwait(false);
            await SecureStorage.Default.SetAsync(UserIdKey, userId.ToString("D")).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SecureStorage unavailable; session kept in memory only");
        }
    }

    public void InvalidateAccessToken()
    {
        _accessToken = null;
        _accessTokenExpiresUtc = DateTime.MinValue;
    }

    public void Clear()
    {
        _accessToken = null;
        _refreshToken = null;
        _accessTokenExpiresUtc = DateTime.MinValue;
        UserId = Guid.Empty;
        try
        {
            SecureStorage.Default.Remove(RefreshTokenKey);
            SecureStorage.Default.Remove(UserIdKey);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "SecureStorage remove failed");
        }
    }
}

public static class ApiJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);

    /// <summary>Mensajes de Auth (GoTrue) en castellano, los mismos que da la web.</summary>
    private static readonly Dictionary<string, string> AuthMessages = new(StringComparer.Ordinal)
    {
        ["invalid_credentials"] = "Correo o contraseña incorrectos.",
        ["email_not_confirmed"] = "Aún no has confirmado tu correo. Busca el mensaje en tu bandeja.",
        ["user_already_exists"] = "Ya hay una cuenta con ese correo.",
        ["email_exists"] = "Ya hay una cuenta con ese correo.",
        ["weak_password"] = "Esa contraseña es demasiado débil. Usa al menos 8 caracteres.",
        ["over_email_send_rate_limit"] = "Demasiados correos seguidos. Espera un minuto y vuelve a probar.",
        ["over_request_rate_limit"] = "Demasiados intentos. Espera un minuto y vuelve a probar.",
        ["signup_disabled"] = "El registro está cerrado en este momento.",
        ["validation_failed"] = "Revisa el correo y la contraseña.",
        ["refresh_token_not_found"] = "Tu sesión ha caducado. Inicia sesión de nuevo.",
        ["refresh_token_already_used"] = "Tu sesión ha caducado. Inicia sesión de nuevo.",
        ["session_not_found"] = "Tu sesión ha caducado. Inicia sesión de nuevo.",
    };

    public static async Task<ApiResult<T>> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            return new ApiResult<T>(false, default, await ReadErrorAsync(response, cancellationToken).ConfigureAwait(false), response.StatusCode);
        }

        if (response.Content.Headers.ContentType?.MediaType is not ("application/json" or "application/vnd.pgrst.object+json"))
        {
            return new ApiResult<T>(false, default, "Respuesta del servidor no válida.", response.StatusCode);
        }

        try
        {
            var value = await response.Content.ReadFromJsonAsync<T>(Options, cancellationToken).ConfigureAwait(false);
            return value is null
                ? new ApiResult<T>(false, default, "Respuesta del servidor vacía.", response.StatusCode)
                : new ApiResult<T>(true, value, null, response.StatusCode);
        }
        catch (JsonException)
        {
            return new ApiResult<T>(false, default, "Respuesta del servidor no válida.", response.StatusCode);
        }
    }

    /// <summary>
    /// Traduce los errores de Supabase. PostgREST devuelve {message, code}; las funciones del
    /// esquema lanzan mensajes ya escritos en castellano ("El carrete está cerrado"), que se
    /// enseñan tal cual. Auth devuelve {error_code | code, msg}.
    /// </summary>
    public static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string? code = null;
        string? message = null;
        try
        {
            if (response.Content.Headers.ContentType?.MediaType is "application/json")
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    code = ReadString(root, "error_code") ?? ReadString(root, "code") ?? ReadString(root, "error");
                    message = ReadString(root, "msg") ?? ReadString(root, "message") ?? ReadString(root, "error_description");
                }
            }
        }
        catch (JsonException)
        {
        }

        if (code is not null && AuthMessages.TryGetValue(code, out var known))
        {
            return known;
        }

        // P0001 = `raise exception` de las funciones del esquema: el texto es para el usuario.
        if (code == "P0001" && message is { Length: > 0 and <= 200 })
        {
            return message;
        }

        return response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => "Tu sesión ha caducado. Inicia sesión de nuevo.",
            HttpStatusCode.Forbidden => "No tienes permiso para realizar esta acción.",
            HttpStatusCode.NotFound => "No encontrado.",
            HttpStatusCode.Conflict => "La operación entra en conflicto con el estado actual.",
            HttpStatusCode.RequestEntityTooLarge => "El archivo es demasiado grande.",
            HttpStatusCode.UnsupportedMediaType => "Formato no admitido.",
            HttpStatusCode.TooManyRequests => "Demasiadas solicitudes. Espera un momento e inténtalo de nuevo.",
            HttpStatusCode.ServiceUnavailable => "Servicio no disponible temporalmente.",
            _ => "No se pudo completar la operación.",
        };
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Cabeceras de Supabase: siempre la clave pública; el JWT del usuario si hay sesión.</summary>
public sealed class SupabaseKeyHandler(ApiOptions options) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Remove("apikey");
        request.Headers.Add("apikey", options.AnonKey);
        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>Añade el JWT de la sesión; si el servidor lo rechaza, se descarta y la próxima llamada refresca.</summary>
public sealed class AuthenticatedHttpHandler(AuthService auth) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string? token = await auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (token is null)
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request };
        }

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            await auth.HandleUnauthorizedAsync().ConfigureAwait(false);
        }

        return response;
    }
}
