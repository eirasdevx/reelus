using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace ReelUs.Contracts;

// Public API contracts. These DTOs are the ONLY shapes accepted from or returned to clients.
// Privileged values (owner, roles, uploader, storage paths, security state) are never accepted:
// unknown JSON members are rejected by the API (UnmappedMemberHandling.Disallow).

public static class ContractLimits
{
    public const int EmailMaxLength = 254;
    public const int PasswordMinLength = 10;
    public const int PasswordMaxLength = 128;
    public const int DisplayNameMaxLength = 40;
    public const int AlbumNameMaxLength = 60;
    public const int TokenMaxLength = 2048;
    public const int InvitationTokenLength = 43;
    public const int MaxPageSize = 100;
}

public static class ApiHeaders
{
    /// <summary>Client-generated GUID that makes photo uploads idempotent across retries.</summary>
    public const string IdempotencyKey = "Idempotency-Key";
}

[JsonConverter(typeof(JsonStringEnumConverter<AlbumRole>))]
public enum AlbumRole
{
    Owner = 0,
    Member = 1,
}

[JsonConverter(typeof(JsonStringEnumConverter<InvitationStatus>))]
public enum InvitationStatus
{
    Active = 0,
    Consumed = 1,
    Revoked = 2,
    Expired = 3,
}

// ---------- Authentication ----------

public sealed record RegisterRequest(
    [property: Required, EmailAddress, StringLength(ContractLimits.EmailMaxLength)] string Email,
    [property: Required, StringLength(ContractLimits.PasswordMaxLength, MinimumLength = ContractLimits.PasswordMinLength)] string Password,
    [property: Required, StringLength(ContractLimits.DisplayNameMaxLength, MinimumLength = 1)] string DisplayName);

public sealed record LoginRequest(
    [property: Required, EmailAddress, StringLength(ContractLimits.EmailMaxLength)] string Email,
    [property: Required, StringLength(ContractLimits.PasswordMaxLength, MinimumLength = 1)] string Password);

public sealed record RefreshRequest(
    [property: Required, StringLength(ContractLimits.TokenMaxLength, MinimumLength = 20)] string RefreshToken);

public sealed record LogoutRequest(
    [property: Required, StringLength(ContractLimits.TokenMaxLength, MinimumLength = 20)] string RefreshToken);

public sealed record VerifyEmailRequest(
    [property: Required, EmailAddress, StringLength(ContractLimits.EmailMaxLength)] string Email,
    [property: Required, StringLength(ContractLimits.TokenMaxLength, MinimumLength = 6)] string Token);

public sealed record ForgotPasswordRequest(
    [property: Required, EmailAddress, StringLength(ContractLimits.EmailMaxLength)] string Email);

public sealed record ResetPasswordRequest(
    [property: Required, EmailAddress, StringLength(ContractLimits.EmailMaxLength)] string Email,
    [property: Required, StringLength(ContractLimits.TokenMaxLength, MinimumLength = 6)] string Token,
    [property: Required, StringLength(ContractLimits.PasswordMaxLength, MinimumLength = ContractLimits.PasswordMinLength)] string NewPassword);

public sealed record TokenResponse(
    string AccessToken,
    DateTime AccessTokenExpiresUtc,
    string RefreshToken,
    DateTime RefreshTokenExpiresUtc);

// ---------- Users ----------

public sealed record UserProfileResponse(Guid UserId, string Email, string DisplayName, bool EmailVerified, DateTime CreatedUtc);

public sealed record UpdateProfileRequest(
    [property: Required, StringLength(ContractLimits.DisplayNameMaxLength, MinimumLength = 1)] string DisplayName);

public sealed record DeleteAccountRequest(
    [property: Required, StringLength(ContractLimits.PasswordMaxLength, MinimumLength = 1)] string Password);

// ---------- Albums ----------

public sealed record CreateAlbumRequest(
    [property: Required, StringLength(ContractLimits.AlbumNameMaxLength, MinimumLength = 1)] string Name);

public sealed record UpdateAlbumRequest(
    [property: Required, StringLength(ContractLimits.AlbumNameMaxLength, MinimumLength = 1)] string Name);

public sealed record AlbumResponse(
    Guid Id,
    string Name,
    AlbumRole MyRole,
    string OwnerDisplayName,
    int MemberCount,
    int PhotoCount,
    DateTime CreatedUtc,
    DateTime UpdatedUtc);

public sealed record MemberResponse(Guid UserId, string DisplayName, AlbumRole Role, DateTime JoinedUtc, bool IsMe);

// ---------- Invitations ----------

public sealed record CreateInvitationRequest(
    [property: Range(1, 168)] int? ExpiresInHours);

/// <summary>The raw token is returned exactly once, at creation. The server stores only its hash.</summary>
public sealed record InvitationCreatedResponse(Guid Id, string Token, DateTime ExpiresUtc);

public sealed record InvitationResponse(Guid Id, DateTime CreatedUtc, DateTime ExpiresUtc, InvitationStatus Status);

public sealed record AcceptInvitationRequest(
    [property: Required, StringLength(ContractLimits.InvitationTokenLength, MinimumLength = ContractLimits.InvitationTokenLength)] string Token);

public sealed record AcceptInvitationResponse(Guid AlbumId, string AlbumName);

// ---------- Photos ----------

public sealed record PhotoResponse(
    Guid Id,
    Guid AlbumId,
    string UploaderDisplayName,
    bool IsMine,
    int Width,
    int Height,
    long SizeBytes,
    DateTime CreatedUtc);

public sealed record PagedResponse<T>(IReadOnlyList<T> Items, int Total, int Offset, int Limit);
