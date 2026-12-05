using ReelUs.Core.Models;

namespace ReelUs.Core.Imaging;

/// <summary>
/// The resolved "look" of a recipe: the parameters both the final pipeline
/// (<see cref="PhotoProcessor"/>) and the live viewfinder preview use, so what is seen while
/// framing is what gets developed. Pure data, no imaging dependencies.
/// </summary>
public sealed record RecipeLook
{
    /// <summary>Maximum combined vignette strength (film + style).</summary>
    public const float MaxVignette = 0.85f;

    // Geometry shared by the final pipeline and the viewfinder overlay, relative to the frame.

    /// <summary>Date stamp text height, as a fraction of the short side.</summary>
    public const float DateStampHeight = 0.045f;

    /// <summary>Date stamp distance to the right and bottom edges, as a fraction of the short side.</summary>
    public const float DateStampMargin = 0.06f;

    /// <summary>Date stamp colour (the orange of LED-printed dates), RGB 0..255.</summary>
    public static readonly (byte R, byte G, byte B) DateStampColor = (255, 138, 36);

    /// <summary>Light leak centre (x, y) as fractions of width and height: top-right corner.</summary>
    public const float LightLeakX = 1.0f, LightLeakY = 0.12f;

    /// <summary>Light leak radius as a fraction of the long side.</summary>
    public const float LightLeakRadius = 0.75f;

    /// <summary>Light leak colour, RGB 0..255.</summary>
    public static readonly (byte R, byte G, byte B) LightLeakColor = (255, 104, 36);

    private RecipeLook(ColorMatrix color, float vignette, float grain, float grainSize, float lightLeak, bool dateStamp, DateStampFormat dateStampFormat, LensProfile lens, float intensity)
    {
        DateStampFormat = dateStampFormat;
        Color = color;
        Vignette = vignette;
        Grain = grain;
        GrainSize = grainSize;
        LightLeak = lightLeak;
        DateStamp = dateStamp;
        Lens = lens;
        Intensity = intensity;
    }

    /// <summary>Film then style colour grade, composed and scaled by intensity.</summary>
    public ColorMatrix Color { get; }

    /// <summary>Edge darkening 0..<see cref="MaxVignette"/>.</summary>
    public float Vignette { get; }

    /// <summary>Grain opacity 0..1 (final photo only: it is too fine to show in the viewfinder).</summary>
    public float Grain { get; }

    /// <summary>Grain particle size 1..4.</summary>
    public float GrainSize { get; }

    /// <summary>Warm light leak 0..1.</summary>
    public float LightLeak { get; }

    /// <summary>Whether the orange date is printed in the corner.</summary>
    public bool DateStamp { get; }

    /// <summary>What the date stamp prints (date order, with or without time).</summary>
    public DateStampFormat DateStampFormat { get; }

    /// <summary>Text this look prints for <paramref name="date"/>, or null without a date stamp.</summary>
    public string? DateStampText(DateTime date) => DateStamp ? DateStampFormats.Format(date, DateStampFormat) : null;

    public LensProfile Lens { get; }

    public float Intensity { get; }

    /// <summary>True when the lens changes geometry or adds glow (not reproducible as a colour filter).</summary>
    public bool HasLensEffect => Intensity > 0 && Lens.Kind switch
    {
        LensKind.Fisheye => Lens.DistortionStrength > 0,
        LensKind.SoftFocus => Lens.GlowAmount > 0,
        _ => false,
    };

    /// <summary>Colour matrix as 4x5 row-major with translations in 0..1 (Skia layout).</summary>
    public float[] ColorMatrix4x5 => Color.ToSkiaArray();

    /// <summary>Text of the date stamp, in the classic <c>'YY MM DD</c> camera format.</summary>
    public static string FormatDateStamp(DateTime date) => DateStampFormats.Format(date, DateStampFormat.YearMonthDay);

    /// <param name="recipe">Film, lens, style and intensity.</param>
    /// <param name="dateStamp">User preference for the date stamp. Null = <see cref="DateStampOptions.Default"/>.</param>
    public static RecipeLook From(PhotoRecipe recipe, DateStampOptions? dateStamp = null)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        dateStamp ??= DateStampOptions.Default;
        var (film, lens, style) = recipe.Resolve();
        float intensity = recipe.Intensity;

        var color = Imaging.ColorMatrix.FromGrade(film.Grade).Lerp(intensity)
            .Then(Imaging.ColorMatrix.FromGrade(style.Grade).Lerp(intensity));
        float vignette = Math.Clamp((film.Vignette + style.Vignette) * intensity, 0f, MaxVignette);
        float grain = Math.Clamp(film.GrainAmount * intensity, 0f, 1f);
        float leak = Math.Clamp(film.LightLeak * intensity, 0f, 1f);
        bool stamp = dateStamp.Mode switch
        {
            DateStampMode.Always => true,
            DateStampMode.Never => false,
            _ => film.DateStamp && intensity > 0f,
        };

        return new RecipeLook(color, vignette, grain, film.GrainSize, leak, stamp, dateStamp.Format, lens, intensity);
    }
}
