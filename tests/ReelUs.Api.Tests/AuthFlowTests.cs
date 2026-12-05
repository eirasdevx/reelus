using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReelUs.Api.Persistence;
using ReelUs.Contracts;

namespace ReelUs.Api.Tests;

public class AuthFlowTests(ReelUsApiFactory factory) : IClassFixture<ReelUsApiFactory>
{
    [Fact]
    public async Task Register_verify_login_and_profile_work()
    {
        var user = await factory.CreateUserAsync("Ana");
        var me = await user.Client.GetFromJsonAsync<UserProfileResponse>("/api/v1/users/me");
        Assert.Equal("Ana", me!.DisplayName);
        Assert.True(me.EmailVerified);
        Assert.True(user.Tokens.AccessTokenExpiresUtc <= DateTime.UtcNow.AddMinutes(11));
    }

    [Fact]
    public async Task Unverified_account_cannot_login_with_generic_error()
    {
        using var anon = factory.CreateClient();
        string email = $"u-{Guid.NewGuid():N}@example.test";
        await anon.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(email, "Long-enough-pass", "X"));

        var login = await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "Long-enough-pass"));
        var unknown = await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest($"nobody-{Guid.NewGuid():N}@example.test", "Long-enough-pass"));

        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        // Same body detail for "unverified" and "unknown": no account enumeration.
        Assert.Equal(await ProblemDetailOf(login), await ProblemDetailOf(unknown));
    }

    [Fact]
    public async Task Register_and_forgot_password_do_not_reveal_existing_accounts()
    {
        var existing = await factory.CreateUserAsync();
        using var anon = factory.CreateClient();

        var dupRegister = await anon.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(existing.Email, "Another-long-pass", "Y"));
        var newRegister = await anon.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest($"n-{Guid.NewGuid():N}@example.test", "Another-long-pass", "Y"));
        Assert.Equal(HttpStatusCode.Accepted, dupRegister.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, newRegister.StatusCode);

        var forgotExisting = await anon.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(existing.Email));
        var forgotUnknown = await anon.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest($"x-{Guid.NewGuid():N}@example.test"));
        Assert.Equal(HttpStatusCode.Accepted, forgotExisting.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, forgotUnknown.StatusCode);
    }

    [Fact]
    public async Task Weak_password_is_rejected_regardless_of_account_existence()
    {
        var existing = await factory.CreateUserAsync();
        using var anon = factory.CreateClient();
        var a = await anon.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest(existing.Email, "short", "Y"));
        var b = await anon.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest($"n-{Guid.NewGuid():N}@example.test", "short", "Y"));
        Assert.Equal(HttpStatusCode.BadRequest, a.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, b.StatusCode);
    }

    [Fact]
    public async Task Refresh_rotates_tokens_and_reuse_revokes_the_whole_session()
    {
        var user = await factory.CreateUserAsync();
        using var anon = factory.CreateClient();

        var first = await anon.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(user.Tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var rotated = (await first.Content.ReadFromJsonAsync<TokenResponse>())!;
        Assert.NotEqual(user.Tokens.RefreshToken, rotated.RefreshToken);

        // Attacker replays the old (already used) refresh token → theft detected.
        var replay = await anon.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(user.Tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);

        // The legitimate rotated token is now revoked too, and so is the access token.
        var afterReuse = await anon.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(rotated.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, afterReuse.StatusCode);
        using var withNewAccess = factory.CreateClientWithToken(rotated.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await withNewAccess.GetAsync("/api/v1/users/me")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.AuditEvents.AnyAsync(e => e.EventType == "auth.refresh_reuse_detected" && e.UserId == user.Id));
    }

    [Fact] // S-session: logout revokes server session immediately
    public async Task Logout_revokes_session_and_access_token()
    {
        var user = await factory.CreateUserAsync();
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync("/api/v1/users/me")).StatusCode);

        using var anon = factory.CreateClient();
        var logout = await anon.PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(user.Tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await user.Client.GetAsync("/api/v1/users/me")).StatusCode);
        var refresh = await anon.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(user.Tokens.RefreshToken));
        Assert.Equal(HttpStatusCode.Unauthorized, refresh.StatusCode);
    }

    [Fact]
    public async Task Password_reset_changes_password_and_revokes_all_sessions()
    {
        var user = await factory.CreateUserAsync();
        using var anon = factory.CreateClient();
        await anon.PostAsJsonAsync("/api/v1/auth/forgot-password", new ForgotPasswordRequest(user.Email));
        string code = factory.Emails.LastCodeFor(user.Email)!;

        var bad = await anon.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(user.Email, "not-a-valid-token", "Brand-new-password-1"));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var reset = await anon.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(user.Email, code, "Brand-new-password-1"));
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await user.Client.GetAsync("/api/v1/users/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, user.Password))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, "Brand-new-password-1"))).StatusCode);

        // Reset tokens are single-use.
        var reuse = await anon.PostAsJsonAsync("/api/v1/auth/reset-password", new ResetPasswordRequest(user.Email, code, "Another-new-password-2"));
        Assert.Equal(HttpStatusCode.BadRequest, reuse.StatusCode);
    }

    [Fact]
    public async Task Lockout_is_temporary_and_generic()
    {
        var user = await factory.CreateUserAsync();
        using var anon = factory.CreateClient();
        for (int i = 0; i < 5; i++)
        {
            await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, "wrong-password-xx"));
        }

        // Even the right password is refused while locked, with the same generic error.
        var locked = await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(user.Email, user.Password));
        Assert.Equal(HttpStatusCode.Unauthorized, locked.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var lockoutEnd = await db.Users.Where(u => u.Id == user.Id).Select(u => u.LockoutEnd).FirstAsync();
        Assert.NotNull(lockoutEnd);
        Assert.True(lockoutEnd!.Value <= DateTimeOffset.UtcNow.AddMinutes(16), "Lockout must be temporary (≈15 min)");
    }

    [Fact]
    public async Task Account_deletion_requires_password_and_erases_data()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        await owner.Client.UploadOkAsync(album.Id);

        var wrong = await owner.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/v1/users/me") { Content = JsonContent.Create(new DeleteAccountRequest("wrong-password")) });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        var delete = await owner.Client.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/v1/users/me") { Content = JsonContent.Create(new DeleteAccountRequest(owner.Password)) });
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Users.AnyAsync(u => u.Id == owner.Id));
        Assert.False(await db.Albums.AnyAsync(a => a.Id == album.Id));
        Assert.False(await db.Photos.AnyAsync(p => p.UploaderId == owner.Id));
        Assert.Empty(Directory.Exists(Path.Combine(factory.StorageRoot, "published-area", "photos", album.Id.ToString("N")))
            ? Directory.GetFiles(Path.Combine(factory.StorageRoot, "published-area", "photos", album.Id.ToString("N")))
            : []);

        using var anon = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(owner.Email, owner.Password))).StatusCode);
    }

    private static async Task<string?> ProblemDetailOf(HttpResponseMessage response)
    {
        var doc = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        return doc.TryGetProperty("detail", out var d) ? d.GetString() : null;
    }
}
