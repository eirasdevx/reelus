using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ReelUs.Contracts;

namespace ReelUs.Security.Tests;

/// <summary>Numbering (S#) follows section 30 of the master prompt.</summary>
public class AuthenticationSecurityTests(ReelUsApiFactory factory) : IClassFixture<ReelUsApiFactory>
{
    [Fact] // S1 — every non-anonymous endpoint rejects unauthenticated requests
    public async Task S01_All_private_endpoints_require_authentication()
    {
        using var anon = factory.CreateClient();
        var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();
        int checkedCount = 0;

        foreach (var endpoint in endpoints)
        {
            if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            string path = "/" + string.Join('/', endpoint.RoutePattern.PathSegments.Select(segment =>
                string.Concat(segment.Parts.Select(part => part switch
                {
                    Microsoft.AspNetCore.Routing.Patterns.RoutePatternLiteralPart l => l.Content,
                    Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart p when p.Name == "documentName" => "v1",
                    Microsoft.AspNetCore.Routing.Patterns.RoutePatternParameterPart => Guid.NewGuid().ToString(),
                    _ => string.Empty,
                }))));

            foreach (var method in methods)
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                if (method is "POST" or "PATCH" or "PUT" or "DELETE")
                {
                    request.Content = JsonContent.Create(new { });
                }

                var response = await anon.SendAsync(request);
                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{method} {path} returned {(int)response.StatusCode}");
                checkedCount++;
            }
        }

        Assert.True(checkedCount >= 20, $"Only {checkedCount} private endpoints discovered");
    }

    [Fact] // S2
    public async Task S02_Expired_token_is_rejected()
    {
        var user = await factory.CreateUserAsync();
        string token = Forge(user, issuer: ReelUsApiFactory.TestIssuer, expires: DateTime.UtcNow.AddMinutes(-5), issuedAt: DateTime.UtcNow.AddMinutes(-20));
        using var client = factory.CreateClientWithToken(token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/users/me")).StatusCode);
    }

    [Fact] // S3
    public async Task S03_Tampered_token_is_rejected()
    {
        var user = await factory.CreateUserAsync();
        string[] parts = user.Tokens.AccessToken.Split('.');

        // (a) Modify the payload (switch subject) keeping the original signature.
        var other = await factory.CreateUserAsync();
        string payload = Base64UrlEncoder.Decode(parts[1]).Replace(user.Id.ToString("D"), other.Id.ToString("D"), StringComparison.Ordinal);
        string tampered = $"{parts[0]}.{Base64UrlEncoder.Encode(payload)}.{parts[2]}";

        // (b) alg=none, no signature.
        string header = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        string unsigned = $"{header}.{parts[1]}.";

        // (c) Signed with a different key.
        string wrongKey = Forge(user, ReelUsApiFactory.TestIssuer, DateTime.UtcNow.AddMinutes(5), DateTime.UtcNow, key: new byte[32]);

        foreach (var token in new[] { tampered, unsigned, wrongKey })
        {
            using var client = factory.CreateClientWithToken(token);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/users/me")).StatusCode);
        }
    }

    [Fact] // S4
    public async Task S04_Token_with_wrong_issuer_or_audience_is_rejected()
    {
        var user = await factory.CreateUserAsync();
        string wrongIssuer = Forge(user, "https://evil.example", DateTime.UtcNow.AddMinutes(5), DateTime.UtcNow);
        string wrongAudience = Forge(user, ReelUsApiFactory.TestIssuer, DateTime.UtcNow.AddMinutes(5), DateTime.UtcNow, audience: "someone-else");

        foreach (var token in new[] { wrongIssuer, wrongAudience })
        {
            using var client = factory.CreateClientWithToken(token);
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/users/me")).StatusCode);
        }
    }

    [Fact]
    public async Task Valid_signature_without_active_session_is_rejected()
    {
        var user = await factory.CreateUserAsync();
        // Correct key/issuer/audience but a session id that does not exist server-side.
        string token = Forge(user, ReelUsApiFactory.TestIssuer, DateTime.UtcNow.AddMinutes(5), DateTime.UtcNow, sessionId: Guid.NewGuid());
        using var client = factory.CreateClientWithToken(token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/users/me")).StatusCode);
    }

    [Fact] // S15 (auth surface)
    public async Task S15_Sql_injection_in_credentials_is_treated_as_data()
    {
        using var anon = factory.CreateClient();
        var r1 = await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("' OR 1=1 --", "x"));
        var r2 = await anon.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest("a@b.test", "' OR '1'='1"));
        Assert.Equal(HttpStatusCode.BadRequest, r1.StatusCode); // not even a valid email
        Assert.Equal(HttpStatusCode.Unauthorized, r2.StatusCode);
    }

    [Fact] // S24 (auth surface)
    public async Task S24_Registration_rejects_privileged_extra_fields()
    {
        using var anon = factory.CreateClient();
        var response = await anon.PostAsJsonAsync("/api/v1/auth/register", new
        {
            email = $"x-{Guid.NewGuid():N}@example.test",
            password = "Long-enough-password",
            displayName = "X",
            isAdmin = true,
            emailConfirmed = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private static string Forge(ReelUsApiFactory.TestUser user, string issuer, DateTime expires, DateTime issuedAt,
        string audience = ReelUsApiFactory.TestAudience, byte[]? key = null, Guid? sessionId = null)
    {
        // Reuse the real session id from the genuine token unless overridden.
        var genuine = new JsonWebToken(user.Tokens.AccessToken);
        string sid = sessionId?.ToString("D") ?? genuine.GetClaim("sid").Value;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            IssuedAt = issuedAt,
            NotBefore = issuedAt,
            Expires = expires,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(key ?? Convert.FromBase64String(ReelUsApiFactory.TestSigningKey)),
                SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object> { ["sub"] = user.Id.ToString("D"), ["sid"] = sid },
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }
}
