using System.Text;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;

namespace ReelUs.Api.Security;

public static class AuditEvents
{
    public const string LoginFailed = "auth.login_failed";
    public const string LoginSucceeded = "auth.login_succeeded";
    public const string RefreshTokenReuse = "auth.refresh_reuse_detected";
    public const string SessionRevoked = "auth.session_revoked";
    public const string PasswordReset = "auth.password_reset";
    public const string AccountDeleted = "user.account_deleted";
    public const string RateLimited = "abuse.rate_limited";
    public const string AccessDenied = "authz.access_denied";
    public const string AlbumCreated = "album.created";
    public const string AlbumDeleted = "album.deleted";
    public const string MemberRemoved = "album.member_removed";
    public const string MemberLeft = "album.member_left";
    public const string MemberJoined = "album.member_joined";
    public const string InvitationCreated = "invitation.created";
    public const string InvitationRevoked = "invitation.revoked";
    public const string InvitationRejected = "invitation.rejected";
    public const string UploadRejected = "upload.rejected";
    public const string MalwareDetected = "upload.malware_detected";
}

/// <summary>
/// Writes security events to the audit table and structured logs. Details are sanitised
/// (no CR/LF/control chars, truncated) and must never contain secrets, tokens or passwords.
/// </summary>
public sealed class AuditLogger(AppDbContext db, TimeProvider clock, ILogger<AuditLogger> logger)
{
    public async Task WriteAsync(string eventType, Guid? userId, Guid? resourceId, string? detail, CancellationToken cancellationToken)
    {
        string? safeDetail = Sanitize(detail);
        logger.LogInformation("Security event {EventType} user={UserId} resource={ResourceId} detail={Detail}", eventType, userId, resourceId, safeDetail);

        db.AuditEvents.Add(new SecurityAuditEvent
        {
            OccurredUtc = clock.GetUtcNow().UtcDateTime,
            EventType = eventType,
            UserId = userId,
            ResourceId = resourceId,
            Detail = safeDetail,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    internal static string? Sanitize(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var sb = new StringBuilder(Math.Min(value.Length, 200));
        foreach (char c in value)
        {
            if (sb.Length >= 200) break;
            sb.Append(char.IsControl(c) ? '_' : c);
        }

        return sb.ToString();
    }
}
