using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ReelUs.Mobile.Services.Remote;

public enum RegisterOutcome
{
    Failed,
    SignedIn,
    ConfirmEmail,
}

/// <summary>
/// Cuenta de Supabase Auth: la MISMA que en la web, así un carrete se ve igual desde los dos
/// sitios. La contraseña viaja por TLS y no se guarda nunca en el dispositivo.
/// Los enlaces de confirmación y de recuperación del correo se abren en la web.
/// </summary>
public sealed class AuthService(IHttpClientFactory httpClientFactory, TokenStore tokens, ApiOptions options, ILogger<AuthService> logger)
{
    public const string AnonymousClient = "supabase-anon";
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public event EventHandler? SessionChanged;

    public bool IsConfigured => options.IsConfigured;
    public bool IsSignedIn => tokens.HasSession;
    public Guid UserId => tokens.UserId;

    /// <summary>Nombre elegido al registrarse (metadato), para crear el perfil en el primer acceso.</summary>
    public string? PendingProfileName { get; private set; }

    public async Task InitializeAsync()
    {
        await tokens.LoadAsync().ConfigureAwait(false);
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private HttpClient Client => httpClientFactory.CreateClient(AnonymousClient);

    public async Task<(RegisterOutcome Outcome, string? Error)> RegisterAsync(string email, string password, string displayName, CancellationToken ct = default)
    {
        if (!options.IsConfigured) return (RegisterOutcome.Failed, NotConfigured().Error);
        string name = displayName.Trim();
        if (name.Length > CarreteRules.ProfileNameMax) name = name[..CarreteRules.ProfileNameMax];

        try
        {
            var body = new { email = email.Trim(), password, data = new { name } };
            using var response = await Client.PostAsJsonAsync("auth/v1/signup", body, ApiJson.Options, ct).ConfigureAwait(false);
            var result = await ApiJson.ReadAsync<SignUpResponse>(response, ct).ConfigureAwait(false);
            if (!result.Ok || result.Value is null)
            {
                return (RegisterOutcome.Failed, result.Error);
            }

            // Con un correo ya registrado Supabase responde 200 con identidades vacías, para no
            // delatar qué correos existen. Aquí sí conviene decirlo (igual que la web).
            var identities = result.Value.User?.Identities ?? result.Value.Identities;
            if (identities is { ValueKind: JsonValueKind.Array } list && list.GetArrayLength() == 0)
            {
                return (RegisterOutcome.Failed, "Ya hay una cuenta con ese correo. Inicia sesión.");
            }

            PendingProfileName = name;
            if (result.Value.AccessToken is not null && result.Value.RefreshToken is not null && result.Value.User is not null)
            {
                await SaveSessionAsync(new AuthSession(result.Value.AccessToken, result.Value.RefreshToken, result.Value.ExpiresIn, result.Value.User)).ConfigureAwait(false);
                SessionChanged?.Invoke(this, EventArgs.Empty);
                return (RegisterOutcome.SignedIn, null);
            }

            return (RegisterOutcome.ConfirmEmail, null);
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            return (RegisterOutcome.Failed, Offline().Error);
        }
    }

    public async Task<ApiResult> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        if (!options.IsConfigured) return NotConfigured();

        try
        {
            using var response = await Client.PostAsJsonAsync("auth/v1/token?grant_type=password", new { email = email.Trim(), password }, ApiJson.Options, ct).ConfigureAwait(false);
            var result = await ApiJson.ReadAsync<AuthSession>(response, ct).ConfigureAwait(false);
            if (!result.Ok || result.Value is null || !IsValid(result.Value))
            {
                return new ApiResult(false, result.Error ?? "Respuesta no válida.", result.Status);
            }

            PendingProfileName ??= ReadMetadataName(result.Value.User);
            await SaveSessionAsync(result.Value).ConfigureAwait(false);
            SessionChanged?.Invoke(this, EventArgs.Empty);
            return ApiResult.Success();
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            return Offline();
        }
    }

    /// <summary>Reenvía el correo de confirmación. El enlace se abre en la web y luego se entra aquí.</summary>
    public Task<ApiResult> ResendConfirmationAsync(string email, CancellationToken ct = default) =>
        PostAsync("auth/v1/resend", new { type = "signup", email = email.Trim() }, ct);

    /// <summary>Correo de recuperación. La contraseña nueva se elige en la web (enlace del correo).</summary>
    public Task<ApiResult> RequestPasswordResetAsync(string email, CancellationToken ct = default) =>
        PostAsync("auth/v1/recover", new { email = email.Trim() }, ct);

    /// <summary>Cierra la sesión en el servidor (si se puede) y siempre borra las credenciales locales.</summary>
    public async Task LogoutAsync()
    {
        string? access = tokens.AccessToken;
        tokens.Clear();
        PendingProfileName = null;
        SessionChanged?.Invoke(this, EventArgs.Empty);

        if (access is not null && options.IsConfigured)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "auth/v1/logout");
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", access);
                using var response = await Client.SendAsync(request).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                logger.LogInformation("Remote logout not reachable; local credentials removed");
            }
        }
    }

    public Task HandleUnauthorizedAsync()
    {
        tokens.InvalidateAccessToken();
        return Task.CompletedTask;
    }

    /// <summary>Devuelve un access token válido, rotando el refresh token si hace falta (un solo vuelo).</summary>
    public async Task<string?> GetAccessTokenAsync(CancellationToken ct)
    {
        if (tokens.AccessToken is { } current) return current;
        if (!tokens.HasSession || !options.IsConfigured) return null;

        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (tokens.AccessToken is { } refreshed) return refreshed;
            string? refreshToken = tokens.RefreshToken;
            if (refreshToken is null) return null;

            using var response = await Client.PostAsJsonAsync("auth/v1/token?grant_type=refresh_token", new { refresh_token = refreshToken }, ApiJson.Options, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            {
                tokens.Clear();
                await MainThread.InvokeOnMainThreadAsync(() => SessionChanged?.Invoke(this, EventArgs.Empty)).ConfigureAwait(false);
                return null;
            }

            var result = await ApiJson.ReadAsync<AuthSession>(response, ct).ConfigureAwait(false);
            if (!result.Ok || result.Value is null || !IsValid(result.Value))
            {
                return null; // transitorio (429/5xx): se conserva la sesión
            }

            await SaveSessionAsync(result.Value).ConfigureAwait(false);
            return result.Value.AccessToken;
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            return null;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    public void NotifySessionEnded()
    {
        tokens.Clear();
        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    private Task SaveSessionAsync(AuthSession s) =>
        tokens.SaveAsync(s.AccessToken!, DateTime.UtcNow.AddSeconds(Math.Clamp(s.ExpiresIn, 60, 86_400)), s.RefreshToken!, s.User!.Id);

    private static bool IsValid(AuthSession s) =>
        !string.IsNullOrWhiteSpace(s.AccessToken) && s.AccessToken.Length < 8192
        && !string.IsNullOrWhiteSpace(s.RefreshToken) && s.RefreshToken.Length < 512
        && s.ExpiresIn > 0 && s.User is { Id: var id } && id != Guid.Empty;

    private static string? ReadMetadataName(AuthUser? user)
    {
        if (user?.UserMetadata is { ValueKind: JsonValueKind.Object } meta
            && meta.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
        {
            string name = (n.GetString() ?? string.Empty).Trim();
            return name.Length is > 0 and <= CarreteRules.ProfileNameMax ? name : null;
        }

        return null;
    }

    private async Task<ApiResult> PostAsync<T>(string path, T body, CancellationToken ct)
    {
        if (!options.IsConfigured) return NotConfigured();
        try
        {
            using var response = await Client.PostAsJsonAsync(path, body, ApiJson.Options, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? ApiResult.Success()
                : new ApiResult(false, await ApiJson.ReadErrorAsync(response, ct).ConfigureAwait(false), response.StatusCode);
        }
        catch (Exception ex) when (IsNetwork(ex, ct))
        {
            return Offline();
        }
    }

    internal static bool IsNetwork(Exception ex, CancellationToken ct) =>
        ex is HttpRequestException || (ex is TaskCanceledException && !ct.IsCancellationRequested);

    internal static ApiResult Offline() => new(false, "Sin conexión con el servidor. Los carretes compartidos no están disponibles.", null);

    internal static ApiResult NotConfigured() => new(false, "Los carretes compartidos no están configurados (falta la conexión segura con Supabase).", null);
}
