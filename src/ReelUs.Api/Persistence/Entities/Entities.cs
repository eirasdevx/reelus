using Microsoft.AspNetCore.Identity;
using ReelUs.Contracts;

namespace ReelUs.Api.Persistence.Entities;

// Internal persistence model. NEVER returned to clients: endpoints map to ReelUs.Contracts DTOs.
// All timestamps are UTC.

public sealed class AppUser : IdentityUser<Guid>
{
    public DateTime CreatedUtc { get; set; }
    public UserProfile? Profile { get; set; }
}

public sealed class UserProfile
{
    public Guid UserId { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public DateTime UpdatedUtc { get; set; }
    public AppUser? User { get; set; }
}

public sealed class SharedAlbum
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public Guid OwnerId { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime UpdatedUtc { get; set; }

    public AppUser? Owner { get; set; }
    public List<AlbumMember> Members { get; set; } = [];
    public List<SharedPhoto> Photos { get; set; } = [];
    public List<AlbumInvitation> Invitations { get; set; } = [];
}

public sealed class AlbumMember
{
    public Guid AlbumId { get; set; }
    public Guid UserId { get; set; }
    public AlbumRole Role { get; set; }
    public DateTime JoinedUtc { get; set; }

    public SharedAlbum? Album { get; set; }
    public AppUser? User { get; set; }
}

public sealed class AlbumInvitation
{
    public Guid Id { get; set; }
    public Guid AlbumId { get; set; }
    public Guid CreatedByUserId { get; set; }

    /// <summary>SHA-256 (hex) of the raw token. The raw token is never stored.</summary>
    public string TokenHash { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
    public DateTime? ConsumedUtc { get; set; }
    public Guid? ConsumedByUserId { get; set; }

    public SharedAlbum? Album { get; set; }
    public AppUser? CreatedBy { get; set; }
}

public enum PhotoStatus
{
    Pending = 0,
    Quarantined = 1,
    Validated = 2,
    Published = 3,
    Rejected = 4,
}

public sealed class SharedPhoto
{
    public Guid Id { get; set; }
    public Guid AlbumId { get; set; }
    public Guid UploaderId { get; set; }

    /// <summary>Client idempotency key; unique per (album, uploader).</summary>
    public Guid ClientUploadId { get; set; }

    public PhotoStatus Status { get; set; }
    public long SizeBytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    /// <summary>Server-generated storage keys. Never accepted from clients.</summary>
    public string? QuarantineKey { get; set; }
    public string? ContentKey { get; set; }
    public string? ThumbnailKey { get; set; }

    public string? RejectionReason { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? PublishedUtc { get; set; }

    public SharedAlbum? Album { get; set; }
    public AppUser? Uploader { get; set; }
}

/// <summary>
/// One refresh token in a rotation family. Session = family. A token is single-use: presenting a
/// used token again is treated as theft and revokes the whole family.
/// </summary>
public sealed class RefreshSession
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid FamilyId { get; set; }
    public string TokenHash { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; }
    public DateTime FamilyCreatedUtc { get; set; }
    public DateTime ExpiresUtc { get; set; }
    public DateTime? UsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
    public string? RevocationReason { get; set; }

    public AppUser? User { get; set; }
}

/// <summary>Security audit trail. UserId is a pseudonymous id kept after account deletion until retention expires.</summary>
public sealed class SecurityAuditEvent
{
    public long Id { get; set; }
    public DateTime OccurredUtc { get; set; }
    public string EventType { get; set; } = string.Empty;
    public Guid? UserId { get; set; }
    public Guid? ResourceId { get; set; }
    public string? Detail { get; set; }
}
