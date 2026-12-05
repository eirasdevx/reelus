using System.Net;
using ReelUs.Core.Imaging;

namespace ReelUs.Api.Infrastructure;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = string.Empty;
    public string Audience { get; set; } = string.Empty;

    /// <summary>Base64-encoded HMAC-SHA256 key, at least 32 bytes. Supplied via secrets/env only.</summary>
    public string SigningKey { get; set; } = string.Empty;

    public int AccessTokenMinutes { get; set; } = 10;
    public int RefreshTokenDays { get; set; } = 14;
    public int SessionMaxDays { get; set; } = 60;
}

public enum StorageProvider
{
    FileSystem,
    S3,
}

public sealed class StorageOptions
{
    public const string Section = "Storage";
    public StorageProvider Provider { get; set; } = StorageProvider.S3;

    /// <summary>Development/testing only.</summary>
    public string FileSystemRoot { get; set; } = string.Empty;

    public string ServiceUrl { get; set; } = string.Empty;
    public string Region { get; set; } = "us-east-1";
    public bool ForcePathStyle { get; set; } = true;
    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string QuarantineBucket { get; set; } = "reelus-quarantine";
    public string PublishedBucket { get; set; } = "reelus-published";
}

public enum MalwareScannerProvider
{
    ClamAv,

    /// <summary>NOT a real scan. Only detects the EICAR test string. Refused in Production.</summary>
    DevelopmentOnlyFake,
}

public sealed class MalwareScanningOptions
{
    public const string Section = "MalwareScanning";
    public MalwareScannerProvider Provider { get; set; } = MalwareScannerProvider.ClamAv;
    public string Host { get; set; } = "clamav";
    public int Port { get; set; } = 3310;
    public int TimeoutSeconds { get; set; } = 30;
}

public sealed class ImageProcessingOptions
{
    public const string Section = "ImageProcessing";
    public long MaxFileBytes { get; set; } = 15 * ImageLimits.MiB;
    public long MaxPixels { get; set; } = 24_000_000;
    public int MaxSide { get; set; } = 12_000;
    public int MaxOutputSide { get; set; } = 4096;
    public int ThumbnailMaxSide { get; set; } = 512;
    public int WorkerTimeoutSeconds { get; set; } = 20;
    public int WorkerHeapLimitMegabytes { get; set; } = 768;
    public int MaxConcurrentProcessing { get; set; } = 2;

    /// <summary>Optional overrides; defaults resolve next to the API binaries.</summary>
    public string? WorkerAssemblyPath { get; set; }
    public string? DotnetHostPath { get; set; }

    public ImageLimits ToLimits() => new()
    {
        MaxFileBytes = MaxFileBytes,
        MaxPixels = MaxPixels,
        MaxSide = MaxSide,
        MaxOutputSide = MaxOutputSide,
        ThumbnailMaxSide = ThumbnailMaxSide,
    };
}

public sealed class QuotaOptions
{
    public const string Section = "Quotas";
    public int MaxOwnedAlbumsPerUser { get; set; } = 50;
    public int MaxMembersPerAlbum { get; set; } = 50;
    public int MaxPhotosPerAlbum { get; set; } = 2000;
    public long MaxStorageBytesPerUser { get; set; } = 2L * 1024 * 1024 * 1024;
    public int MaxActiveInvitationsPerAlbum { get; set; } = 20;
    public int DefaultInvitationHours { get; set; } = 72;
    public int MaxInvitationHours { get; set; } = 168;
}

public enum EmailProvider
{
    /// <summary>Writes messages to a local folder. Development only.</summary>
    DevelopmentPickup,
    Smtp,
}

public sealed class EmailOptions
{
    public const string Section = "Email";
    public EmailProvider Provider { get; set; } = EmailProvider.Smtp;
    public string PickupDirectory { get; set; } = ".local/mail-outbox";
    public string FromAddress { get; set; } = string.Empty;
    public string FromName { get; set; } = "ReelUs";
    public string SmtpHost { get; set; } = string.Empty;
    public int SmtpPort { get; set; } = 587;
    public string SmtpUser { get; set; } = string.Empty;
    public string SmtpPassword { get; set; } = string.Empty;
}

public sealed class ReverseProxyOptions
{
    public const string Section = "ReverseProxy";

    /// <summary>Exact IPs of trusted proxies. X-Forwarded-* is ignored from anyone else.</summary>
    public List<string> KnownProxies { get; set; } = [];

    /// <summary>CIDR networks of trusted proxies (e.g. "10.0.0.0/8").</summary>
    public List<string> KnownNetworks { get; set; } = [];

    public IEnumerable<IPAddress> ParseProxies() => KnownProxies.Select(IPAddress.Parse);

    public IEnumerable<System.Net.IPNetwork> ParseNetworks() => KnownNetworks.Select(n => System.Net.IPNetwork.Parse(n));
}

public sealed class MaintenanceOptions
{
    public const string Section = "Maintenance";
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 60;
    public int StaleUploadMinutes { get; set; } = 60;
    public int RejectedRetentionDays { get; set; } = 7;
    public int InvitationRetentionDays { get; set; } = 30;
    public int SessionRetentionDays { get; set; } = 30;
    public int AuditRetentionDays { get; set; } = 180;
}

public sealed class RateLimitPolicyOptions
{
    public int PermitLimit { get; set; }
    public int WindowSeconds { get; set; }
}

public sealed class RateLimitingOptions
{
    public const string Section = "RateLimiting";
    public RateLimitPolicyOptions Global { get; set; } = new() { PermitLimit = 300, WindowSeconds = 60 };
    public RateLimitPolicyOptions Register { get; set; } = new() { PermitLimit = 5, WindowSeconds = 3600 };
    public RateLimitPolicyOptions Login { get; set; } = new() { PermitLimit = 10, WindowSeconds = 300 };
    public RateLimitPolicyOptions PasswordRecovery { get; set; } = new() { PermitLimit = 5, WindowSeconds = 3600 };
    public RateLimitPolicyOptions EmailVerification { get; set; } = new() { PermitLimit = 10, WindowSeconds = 3600 };
    public RateLimitPolicyOptions Refresh { get; set; } = new() { PermitLimit = 30, WindowSeconds = 300 };
    public RateLimitPolicyOptions InvitationCreate { get; set; } = new() { PermitLimit = 20, WindowSeconds = 3600 };
    public RateLimitPolicyOptions InvitationAccept { get; set; } = new() { PermitLimit = 10, WindowSeconds = 600 };
    public RateLimitPolicyOptions PhotoUpload { get; set; } = new() { PermitLimit = 60, WindowSeconds = 3600 };
    public RateLimitPolicyOptions PhotoDownload { get; set; } = new() { PermitLimit = 600, WindowSeconds = 60 };
}
