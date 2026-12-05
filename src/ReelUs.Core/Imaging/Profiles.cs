namespace ReelUs.Core.Imaging;

/// <summary>
/// Declarative colour grade. Every field is plain data with a validated range; profiles are
/// never executable code. All stages are affine so they compose into a single 4x5 colour matrix.
/// </summary>
public sealed record ColorGrade
{
    /// <summary>Additive exposure offset, -0.3..0.3.</summary>
    public float Exposure { get; init; }

    /// <summary>Contrast multiplier around mid-grey, 0.5..1.6.</summary>
    public float Contrast { get; init; } = 1f;

    /// <summary>Saturation multiplier, 0..1.6 (0 = monochrome).</summary>
    public float Saturation { get; init; } = 1f;

    /// <summary>Warm (+) / cool (-) shift, -1..1.</summary>
    public float Temperature { get; init; }

    /// <summary>Magenta (+) / green (-) shift, -1..1.</summary>
    public float Tint { get; init; }

    /// <summary>Lifted blacks / softened whites, 0..1.</summary>
    public float Fade { get; init; }

    public float RedGain { get; init; } = 1f;
    public float GreenGain { get; init; } = 1f;
    public float BlueGain { get; init; } = 1f;

    /// <summary>
    /// Toning ("virado"), applied after saturation and contrast so it also colours black and
    /// white: additive red/green/blue offset, -0.15..0.15 each (e.g. sepia, teal shadows).
    /// </summary>
    public float ToneRed { get; init; }
    public float ToneGreen { get; init; }
    public float ToneBlue { get; init; }

    public static ColorGrade Neutral { get; } = new();

    internal IEnumerable<string> Validate(string owner)
    {
        if (!InRange(Exposure, -0.3f, 0.3f)) yield return $"{owner}.Exposure";
        if (!InRange(Contrast, 0.5f, 1.6f)) yield return $"{owner}.Contrast";
        if (!InRange(Saturation, 0f, 1.6f)) yield return $"{owner}.Saturation";
        if (!InRange(Temperature, -1f, 1f)) yield return $"{owner}.Temperature";
        if (!InRange(Tint, -1f, 1f)) yield return $"{owner}.Tint";
        if (!InRange(Fade, 0f, 1f)) yield return $"{owner}.Fade";
        if (!InRange(RedGain, 0.7f, 1.3f)) yield return $"{owner}.RedGain";
        if (!InRange(GreenGain, 0.7f, 1.3f)) yield return $"{owner}.GreenGain";
        if (!InRange(BlueGain, 0.7f, 1.3f)) yield return $"{owner}.BlueGain";
        if (!InRange(ToneRed, -0.15f, 0.15f)) yield return $"{owner}.ToneRed";
        if (!InRange(ToneGreen, -0.15f, 0.15f)) yield return $"{owner}.ToneGreen";
        if (!InRange(ToneBlue, -0.15f, 0.15f)) yield return $"{owner}.ToneBlue";
    }

    internal static bool InRange(float value, float min, float max) => float.IsFinite(value) && value >= min && value <= max;
}

/// <summary>A virtual film stock ("carrete").</summary>
public sealed record FilmProfile
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }

    /// <summary>Family shown in the picker (Analógico, Desechable, Digital…).</summary>
    public string Category { get; init; } = "Analógico";

    public ColorGrade Grade { get; init; } = ColorGrade.Neutral;

    /// <summary>Grain opacity 0..1.</summary>
    public float GrainAmount { get; init; }

    /// <summary>Grain particle size 1..4.</summary>
    public float GrainSize { get; init; } = 1f;

    /// <summary>Edge darkening 0..1.</summary>
    public float Vignette { get; init; }

    /// <summary>Warm light leak from the top-right corner, 0..1 (expired / disposable film).</summary>
    public float LightLeak { get; init; }

    /// <summary>Prints the orange date in the corner, like disposables and early digital compacts.</summary>
    public bool DateStamp { get; init; }

    public IEnumerable<string> Validate()
    {
        foreach (var e in Grade.Validate(Id)) yield return e;
        if (string.IsNullOrWhiteSpace(Category) || Category.Length > 20) yield return $"{Id}.Category";
        if (!ColorGrade.InRange(GrainAmount, 0f, 1f)) yield return $"{Id}.GrainAmount";
        if (!ColorGrade.InRange(GrainSize, 1f, 4f)) yield return $"{Id}.GrainSize";
        if (!ColorGrade.InRange(Vignette, 0f, 1f)) yield return $"{Id}.Vignette";
        if (!ColorGrade.InRange(LightLeak, 0f, 1f)) yield return $"{Id}.LightLeak";
    }
}

/// <summary>A photographic style applied after the film stock.</summary>
public sealed record StyleProfile
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }
    public ColorGrade Grade { get; init; } = ColorGrade.Neutral;
    public float Vignette { get; init; }

    public IEnumerable<string> Validate()
    {
        foreach (var e in Grade.Validate(Id)) yield return e;
        if (!ColorGrade.InRange(Vignette, 0f, 1f)) yield return $"{Id}.Vignette";
    }
}

public enum LensKind
{
    Standard = 0,
    Fisheye = 1,
    SoftFocus = 2,
}

/// <summary>
/// A virtual (digital) lens simulation. It does NOT change the device optics.
/// </summary>
public sealed record LensProfile
{
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string Description { get; init; }
    public LensKind Kind { get; init; }

    /// <summary>Barrel distortion strength for fisheye, 0..1.</summary>
    public float DistortionStrength { get; init; }

    /// <summary>Glow blur radius as a fraction of the short side, 0..0.05.</summary>
    public float GlowRadius { get; init; }

    /// <summary>Glow opacity 0..1.</summary>
    public float GlowAmount { get; init; }

    public IEnumerable<string> Validate()
    {
        if (!Enum.IsDefined(Kind)) yield return $"{Id}.Kind";
        if (!ColorGrade.InRange(DistortionStrength, 0f, 1f)) yield return $"{Id}.DistortionStrength";
        if (!ColorGrade.InRange(GlowRadius, 0f, 0.05f)) yield return $"{Id}.GlowRadius";
        if (!ColorGrade.InRange(GlowAmount, 0f, 1f)) yield return $"{Id}.GlowAmount";
    }
}
