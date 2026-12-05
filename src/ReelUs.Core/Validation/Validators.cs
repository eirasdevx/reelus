using System.Text.RegularExpressions;

namespace ReelUs.Core.Validation;

/// <summary>
/// File names are ALWAYS generated internally (GUID "N" format) and checked against an allow-list
/// before touching the file system. User-supplied names never become paths.
/// </summary>
public static partial class SafeFileName
{
    [GeneratedRegex("^[a-f0-9]{32}(_thumb|_orig)?\\.jpg$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex AllowedPattern();

    public static string ForPhoto(Guid id) => $"{id:N}.jpg";
    public static string ForThumbnail(Guid id) => $"{id:N}_thumb.jpg";
    public static string ForOriginal(Guid id) => $"{id:N}_orig.jpg";

    public static bool IsAllowed(string? name) => name is not null && AllowedPattern().IsMatch(name);

    /// <summary>Combines a root with an allow-listed file name and verifies the result stays inside the root.</summary>
    public static string Resolve(string root, string fileName)
    {
        if (!IsAllowed(fileName))
        {
            throw new ArgumentException("File name is not allowed.", nameof(fileName));
        }

        return PathGuard.ResolveWithin(root, fileName);
    }
}

public static class PathGuard
{
    public static string ResolveWithin(string root, string relative)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentNullException.ThrowIfNull(relative);

        if (Path.IsPathRooted(relative) || relative.Contains("..", StringComparison.Ordinal) || relative.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException("Path escapes its root.", nameof(relative));
        }

        string fullRoot = Path.GetFullPath(root);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            fullRoot += Path.DirectorySeparatorChar;
        }

        string full = Path.GetFullPath(Path.Combine(fullRoot, relative));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(fullRoot, comparison))
        {
            throw new ArgumentException("Path escapes its root.", nameof(relative));
        }

        return full;
    }
}

/// <summary>Shared rules for user-visible names (albums, display names).</summary>
public static class TextRules
{
    public const int AlbumNameMaxLength = 60;
    public const int DisplayNameMaxLength = 40;

    public static string? NormalizeName(string? value, int maxLength)
    {
        if (value is null)
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.Length > maxLength)
        {
            return null;
        }

        foreach (char c in trimmed)
        {
            if (char.IsControl(c) || c is '‮' or '‭' or '⁦' or '⁧' or '⁨' or '⁩')
            {
                return null; // control chars and bidi overrides are rejected
            }
        }

        return trimmed;
    }
}

/// <summary>Format check for invitation tokens (256-bit, base64url without padding = 43 chars).</summary>
public static partial class InvitationTokenFormat
{
    public const int Length = 43;

    [GeneratedRegex("^[A-Za-z0-9_-]{43}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex Pattern();

    public static bool IsWellFormed(string? token) => token is not null && Pattern().IsMatch(token);
}

/// <summary>
/// Transport policy for the mobile client: HTTPS is mandatory except for explicit local
/// development hosts in Debug builds. Certificate validation is never relaxed.
/// </summary>
public static class ApiEndpointPolicy
{
    private static readonly string[] LocalDevHosts = ["localhost", "127.0.0.1", "10.0.2.2", "[::1]", "::1"];

    public static bool IsAllowed(Uri? baseUri, bool allowLocalDevelopment)
    {
        if (baseUri is null || !baseUri.IsAbsoluteUri || !string.IsNullOrEmpty(baseUri.UserInfo))
        {
            return false;
        }

        if (baseUri.Scheme == Uri.UriSchemeHttps)
        {
            return true;
        }

        return allowLocalDevelopment
            && baseUri.Scheme == Uri.UriSchemeHttp
            && LocalDevHosts.Contains(baseUri.Host, StringComparer.OrdinalIgnoreCase);
    }
}
