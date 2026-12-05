using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ReelUs.Contracts;

namespace ReelUs.Security.Tests;

/// <summary>Factory with very low limits on the login policy, used by S23.</summary>
public sealed class LowRateLimitFactory : ReelUsApiFactory
{
    protected override IDictionary<string, string?> ExtraSettings => new Dictionary<string, string?>
    {
        ["RateLimiting:Login:PermitLimit"] = "3",
        ["RateLimiting:Login:WindowSeconds"] = "300",
        ["RateLimiting:Register:PermitLimit"] = "2",
        ["RateLimiting:Register:WindowSeconds"] = "3600",
    };
}

public class RateLimitTests(LowRateLimitFactory factory) : IClassFixture<LowRateLimitFactory>
{
    [Fact] // S23
    public async Task S23_Sensitive_endpoints_return_429_when_abused()
    {
        using var anon = factory.CreateClient();
        HttpStatusCode last = HttpStatusCode.OK;
        for (int i = 0; i < 4; i++)
        {
            last = (await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("nobody@example.test", "whatever-password"))).StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);

        HttpStatusCode register = HttpStatusCode.OK;
        for (int i = 0; i < 3; i++)
        {
            register = (await anon.PostAsJsonAsync("/api/v1/auth/register", new RegisterRequest($"r{i}-{Guid.NewGuid():N}@example.test", "Long-enough-password", "R"))).StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, register);
    }
}

public class LoggingAndConfigurationTests(ReelUsApiFactory factory) : IClassFixture<ReelUsApiFactory>
{
    [Fact] // S25
    public async Task S25_Logs_never_contain_passwords_or_tokens()
    {
        var owner = await factory.CreateUserAsync();
        var guest = await factory.CreateUserAsync();
        using var anon = factory.CreateClient();

        await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(owner.Email, "Definitely-wrong-password-123"));
        var refresh = await anon.PostAsJsonAsync("/api/v1/auth/refresh", new RefreshRequest(owner.Tokens.RefreshToken));
        var rotated = await refresh.Content.ReadFromJsonAsync<TokenResponse>();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);
        await guest.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token));
        await anon.PostAsJsonAsync("/api/v1/auth/logout", new LogoutRequest(rotated!.RefreshToken));
        using var badToken = factory.CreateClientWithToken(owner.Tokens.AccessToken + "tampered");
        await badToken.GetAsync("/api/v1/users/me");

        string allLogs = string.Join('\n', factory.Logs.Lines);
        Assert.NotEmpty(allLogs);
        string[] secrets =
        [
            owner.Password, guest.Password, "Definitely-wrong-password-123",
            owner.Tokens.AccessToken, owner.Tokens.RefreshToken, rotated.AccessToken, rotated.RefreshToken,
            invitation.Token, owner.Tokens.AccessToken.Split('.')[2],
        ];
        foreach (var secret in secrets)
        {
            Assert.DoesNotContain(secret, allLogs, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Bearer ey", allLogs, StringComparison.Ordinal);
    }

    [Fact] // S29
    public void S29_Example_credentials_are_refused_in_production()
    {
        using var production = new ProductionWithExampleSecretsFactory();
        var ex = Assert.ThrowsAny<Exception>(() => production.CreateClient());
        var root = ex is AggregateException agg ? agg.Flatten().InnerExceptions[0] : ex;
        string message = root.ToString();
        Assert.Contains("Unsafe configuration", message, StringComparison.Ordinal);
        Assert.Contains("Jwt:SigningKey is an example value", message, StringComparison.Ordinal);
        Assert.Contains("MalwareScanning:Provider must be ClamAv", message, StringComparison.Ordinal);
        Assert.Contains("Storage:Provider must be S3", message, StringComparison.Ordinal);
        // Error text names settings only — never secret values.
        Assert.DoesNotContain(ReelUsApiFactory.TestSigningKey, message, StringComparison.Ordinal);
    }

    [Fact]
    public void Weak_signing_key_is_refused_in_every_environment()
    {
        using var weak = new WeakKeyFactory();
        Assert.ThrowsAny<Exception>(() => weak.CreateClient());
    }

    [Fact]
    public async Task Responses_carry_security_headers_and_no_server_banner()
    {
        using var anon = factory.CreateClient();
        var response = await anon.GetAsync("/api/v1/users/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.False(response.Headers.Contains("Server"));
        string body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal); // no stack traces
    }

    [Fact]
    public async Task Malformed_json_yields_problem_details_without_internals()
    {
        using var anon = factory.CreateClient();
        var response = await anon.PostAsync("/api/v1/auth/login", new StringContent("{\"email\": [}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("System.", body, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", body, StringComparison.Ordinal);
    }

    private sealed class ProductionWithExampleSecretsFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("Jwt:Issuer", "https://api.reelus.eirasdevx.com");
            builder.UseSetting("Jwt:Audience", "reelus-mobile");
            builder.UseSetting("Jwt:SigningKey", ReelUsApiFactory.TestSigningKey);
            builder.UseSetting("ConnectionStrings:Default", "Host=db;Username=reelus_app;Password=reelus_dev_password");
            builder.UseSetting("Storage:Provider", "FileSystem");
            builder.UseSetting("MalwareScanning:Provider", "DevelopmentOnlyFake");
        }
    }

    private sealed class WeakKeyFactory : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("Jwt:Issuer", "x");
            builder.UseSetting("Jwt:Audience", "y");
            builder.UseSetting("Jwt:SigningKey", Convert.ToBase64String(new byte[16]));
        }
    }
}
