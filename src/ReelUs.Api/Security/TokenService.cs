using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ReelUs.Api.Infrastructure;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Contracts;

namespace ReelUs.Api.Security;

public static class SecureTokens
{
    /// <summary>256-bit CSPRNG token, base64url without padding (43 chars).</summary>
    public static string Create() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    /// <summary>SHA-256 hex. Tokens have 256 bits of entropy, so an unsalted fast hash is appropriate.</summary>
    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));
}

public static class ReelUsClaims
{
    public const string Subject = "sub";
    public const string Session = "sid";

    public static Guid GetUserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(Subject), out var id) ? id : throw new InvalidOperationException("Authenticated user without subject.");

    public static Guid? GetSessionId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(Session), out var id) ? id : null;
}

public enum RefreshOutcome
{
    Success,
    Invalid,
    ReuseDetected,
}

/// <summary>
/// Issues short-lived JWT access tokens and opaque rotating refresh tokens.
/// Refresh tokens are stored only as SHA-256 hashes, are single-use, and reuse of a rotated token
/// revokes the entire session family (OAuth 2.0 Security BCP refresh-token rotation).
/// </summary>
public sealed class TokenService(AppDbContext db, IOptions<JwtOptions> options, TimeProvider clock, AuditLogger audit)
{
    private static readonly JsonWebTokenHandler Handler = new();

    public static SymmetricSecurityKey CreateSigningKey(JwtOptions options) => new(Convert.FromBase64String(options.SigningKey));

    public async Task<TokenResponse> IssueNewSessionAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await IssueAsync(userId, Guid.NewGuid(), now, now, cancellationToken);
    }

    public async Task<(RefreshOutcome Outcome, TokenResponse? Tokens)> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        string hash = SecureTokens.Hash(refreshToken);
        var session = await db.RefreshSessions.AsNoTracking().FirstOrDefaultAsync(s => s.TokenHash == hash, cancellationToken);
        if (session is null || session.RevokedUtc is not null || session.ExpiresUtc <= now
            || session.FamilyCreatedUtc.AddDays(options.Value.SessionMaxDays) <= now)
        {
            return (RefreshOutcome.Invalid, null);
        }

        if (session.UsedUtc is not null)
        {
            await RevokeFamilyAsync(session.FamilyId, "reuse_detected", cancellationToken);
            await audit.WriteAsync(AuditEvents.RefreshTokenReuse, session.UserId, session.FamilyId, null, cancellationToken);
            return (RefreshOutcome.ReuseDetected, null);
        }

        // Atomic single-use consumption: only one concurrent request can win.
        int updated = await db.RefreshSessions
            .Where(s => s.Id == session.Id && s.UsedUtc == null && s.RevokedUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.UsedUtc, now), cancellationToken);
        if (updated == 0)
        {
            await RevokeFamilyAsync(session.FamilyId, "reuse_detected", cancellationToken);
            await audit.WriteAsync(AuditEvents.RefreshTokenReuse, session.UserId, session.FamilyId, null, cancellationToken);
            return (RefreshOutcome.ReuseDetected, null);
        }

        var tokens = await IssueAsync(session.UserId, session.FamilyId, session.FamilyCreatedUtc, now, cancellationToken);
        return (RefreshOutcome.Success, tokens);
    }

    public async Task RevokeByRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken)
    {
        string hash = SecureTokens.Hash(refreshToken);
        var session = await db.RefreshSessions.AsNoTracking().FirstOrDefaultAsync(s => s.TokenHash == hash, cancellationToken);
        if (session is not null)
        {
            await RevokeFamilyAsync(session.FamilyId, "logout", cancellationToken);
            await audit.WriteAsync(AuditEvents.SessionRevoked, session.UserId, session.FamilyId, "logout", cancellationToken);
        }
    }

    public Task<int> RevokeFamilyAsync(Guid familyId, string reason, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.RefreshSessions
            .Where(s => s.FamilyId == familyId && s.RevokedUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedUtc, now).SetProperty(s => s.RevocationReason, reason), cancellationToken);
    }

    public Task<int> RevokeAllForUserAsync(Guid userId, string reason, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.RefreshSessions
            .Where(s => s.UserId == userId && s.RevokedUtc == null)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.RevokedUtc, now).SetProperty(s => s.RevocationReason, reason), cancellationToken);
    }

    /// <summary>Called on every authenticated request: the session (family) must still be active.</summary>
    public Task<bool> IsSessionActiveAsync(Guid userId, Guid familyId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.RefreshSessions.AnyAsync(
            s => s.FamilyId == familyId && s.UserId == userId && s.RevokedUtc == null && s.UsedUtc == null && s.ExpiresUtc > now,
            cancellationToken);
    }

    private async Task<TokenResponse> IssueAsync(Guid userId, Guid familyId, DateTime familyCreatedUtc, DateTime now, CancellationToken cancellationToken)
    {
        var o = options.Value;
        string refreshToken = SecureTokens.Create();
        var refreshExpires = now.AddDays(o.RefreshTokenDays);
        var familyLimit = familyCreatedUtc.AddDays(o.SessionMaxDays);
        if (refreshExpires > familyLimit)
        {
            refreshExpires = familyLimit;
        }

        db.RefreshSessions.Add(new RefreshSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            FamilyId = familyId,
            TokenHash = SecureTokens.Hash(refreshToken),
            CreatedUtc = now,
            FamilyCreatedUtc = familyCreatedUtc,
            ExpiresUtc = refreshExpires,
        });
        await db.SaveChangesAsync(cancellationToken);

        var accessExpires = now.AddMinutes(o.AccessTokenMinutes);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = o.Issuer,
            Audience = o.Audience,
            IssuedAt = now,
            NotBefore = now,
            Expires = accessExpires,
            SigningCredentials = new SigningCredentials(CreateSigningKey(o), SecurityAlgorithms.HmacSha256),
            Claims = new Dictionary<string, object>
            {
                [ReelUsClaims.Subject] = userId.ToString("D"),
                [ReelUsClaims.Session] = familyId.ToString("D"),
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            },
        };

        string accessToken = Handler.CreateToken(descriptor);
        return new TokenResponse(accessToken, accessExpires, refreshToken, refreshExpires);
    }
}
