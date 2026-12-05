using ReelUs.Core.Imaging;

namespace ReelUs.Core.Models;

/// <summary>User's choice of film, lens and style plus global effect intensity (0..1).</summary>
public sealed record PhotoRecipe(string FilmId, string LensId, string StyleId, float Intensity)
{
    public static PhotoRecipe Default { get; } = new(
        ProfileCatalog.DefaultFilm.Id,
        ProfileCatalog.DefaultLens.Id,
        ProfileCatalog.DefaultStyle.Id,
        1f);

    public bool IsValid =>
        ProfileCatalog.FindFilm(FilmId) is not null
        && ProfileCatalog.FindLens(LensId) is not null
        && ProfileCatalog.FindStyle(StyleId) is not null
        && float.IsFinite(Intensity) && Intensity >= 0f && Intensity <= 1f;

    public (FilmProfile Film, LensProfile Lens, StyleProfile Style) Resolve()
    {
        if (!IsValid)
        {
            throw new ArgumentException("Invalid photo recipe.");
        }

        return (ProfileCatalog.FindFilm(FilmId)!, ProfileCatalog.FindLens(LensId)!, ProfileCatalog.FindStyle(StyleId)!);
    }
}

public sealed record ProcessedPhoto(byte[] Jpeg, byte[] Thumbnail, int Width, int Height);

public sealed record SanitizedImage(byte[] Content, byte[] Thumbnail, int Width, int Height);
