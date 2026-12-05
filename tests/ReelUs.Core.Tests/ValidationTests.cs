using ReelUs.Core.Validation;

namespace ReelUs.Core.Tests;

public class ValidationTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "reelus-tests-root");

    [Theory] // S16
    [InlineData("../secret.jpg")]
    [InlineData("..\\secret.jpg")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("photo.jpg")]
    [InlineData("0123456789abcdef0123456789abcdef.exe")]
    [InlineData("0123456789abcdef0123456789abcdef.jpg\0.png")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF.jpg")]
    public void Manipulated_file_names_are_rejected(string name)
    {
        Assert.False(SafeFileName.IsAllowed(name));
        Assert.Throws<ArgumentException>(() => SafeFileName.Resolve(Root, name));
    }

    [Fact]
    public void Generated_file_names_resolve_inside_root()
    {
        var id = Guid.NewGuid();
        foreach (var name in new[] { SafeFileName.ForPhoto(id), SafeFileName.ForThumbnail(id), SafeFileName.ForOriginal(id) })
        {
            Assert.True(SafeFileName.IsAllowed(name));
            var path = SafeFileName.Resolve(Root, name);
            Assert.StartsWith(Path.GetFullPath(Root), path, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("a/../../b")]
    [InlineData("..")]
    [InlineData("/abs")]
    public void PathGuard_blocks_escape(string relative)
    {
        Assert.Throws<ArgumentException>(() => PathGuard.ResolveWithin(Root, relative));
    }

    [Theory]
    [InlineData("  Verano 2026  ", "Verano 2026")]
    [InlineData("Viaje 🎞️", "Viaje 🎞️")]
    public void Names_are_normalised(string input, string expected)
    {
        Assert.Equal(expected, TextRules.NormalizeName(input, TextRules.AlbumNameMaxLength));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("line\nbreak")]
    [InlineData("evil\u202Etxt.exe")]
    public void Invalid_names_are_rejected(string input)
    {
        Assert.Null(TextRules.NormalizeName(input, TextRules.AlbumNameMaxLength));
    }

    [Fact]
    public void Overlong_names_are_rejected()
    {
        Assert.Null(TextRules.NormalizeName(new string('a', TextRules.AlbumNameMaxLength + 1), TextRules.AlbumNameMaxLength));
    }

    [Theory] // S30 (client transport policy)
    [InlineData("https://api.reelus.eirasdevx.com", false, true)]
    [InlineData("http://api.reelus.eirasdevx.com", false, false)]
    [InlineData("http://api.reelus.eirasdevx.com", true, false)]
    [InlineData("http://10.0.2.2:5080", true, true)]
    [InlineData("http://10.0.2.2:5080", false, false)]
    [InlineData("http://localhost:5080", false, false)]
    [InlineData("https://user:pass@api.example.com", false, false)]
    [InlineData("ftp://api.example.com", true, false)]
    public void Api_endpoint_requires_https_outside_local_development(string uri, bool dev, bool expected)
    {
        Assert.Equal(expected, ApiEndpointPolicy.IsAllowed(new Uri(uri), dev));
    }

    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQ", true)]
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOP", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNO'", false)]
    [InlineData("' OR 1=1 --", false)]
    public void Invitation_token_format(string token, bool expected)
    {
        Assert.Equal(expected, InvitationTokenFormat.IsWellFormed(token));
    }
}
