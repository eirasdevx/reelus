namespace ReelUs.Core.Imaging;

/// <summary>
/// Immutable 5x5 affine colour matrix (RGBA + translation row). Converts to Skia's 4x5 row-major
/// layout where the translation column is expressed in the 0..1 range.
/// </summary>
public readonly struct ColorMatrix
{
    private readonly float[] _m; // 5x5 row-major

    private ColorMatrix(float[] m) => _m = m;

    public static ColorMatrix Identity => new(
    [
        1, 0, 0, 0, 0,
        0, 1, 0, 0, 0,
        0, 0, 1, 0, 0,
        0, 0, 0, 1, 0,
        0, 0, 0, 0, 1,
    ]);

    private const float Lr = 0.2126f, Lg = 0.7152f, Lb = 0.0722f;

    public static ColorMatrix FromRows(float[] rows4x5)
    {
        if (rows4x5.Length != 20) throw new ArgumentException("Expected 20 values.", nameof(rows4x5));
        var m = new float[25];
        Array.Copy(rows4x5, m, 20);
        m[24] = 1;
        return new ColorMatrix(m);
    }

    public static ColorMatrix Saturation(float s)
    {
        float ir = (1 - s) * Lr, ig = (1 - s) * Lg, ib = (1 - s) * Lb;
        return FromRows(
        [
            ir + s, ig, ib, 0, 0,
            ir, ig + s, ib, 0, 0,
            ir, ig, ib + s, 0, 0,
            0, 0, 0, 1, 0,
        ]);
    }

    public static ColorMatrix Contrast(float c)
    {
        float t = 0.5f * (1 - c);
        return FromRows(
        [
            c, 0, 0, 0, t,
            0, c, 0, 0, t,
            0, 0, c, 0, t,
            0, 0, 0, 1, 0,
        ]);
    }

    public static ColorMatrix Offset(float r, float g, float b) => FromRows(
    [
        1, 0, 0, 0, r,
        0, 1, 0, 0, g,
        0, 0, 1, 0, b,
        0, 0, 0, 1, 0,
    ]);

    public static ColorMatrix Gain(float r, float g, float b) => FromRows(
    [
        r, 0, 0, 0, 0,
        0, g, 0, 0, 0,
        0, 0, b, 0, 0,
        0, 0, 0, 1, 0,
    ]);

    /// <summary>out = in * (1 - 0.18f) + 0.12f: lifts blacks and softens whites.</summary>
    public static ColorMatrix Fade(float f)
    {
        float scale = 1 - 0.18f * f;
        float lift = 0.12f * f;
        return FromRows(
        [
            scale, 0, 0, 0, lift,
            0, scale, 0, 0, lift,
            0, 0, scale, 0, lift,
            0, 0, 0, 1, 0,
        ]);
    }

    /// <summary>Applies <paramref name="next"/> after this matrix.</summary>
    public ColorMatrix Then(ColorMatrix next)
    {
        var a = next._m;
        var b = _m;
        var r = new float[25];
        for (int i = 0; i < 5; i++)
        {
            for (int j = 0; j < 5; j++)
            {
                float sum = 0;
                for (int k = 0; k < 5; k++)
                {
                    sum += a[i * 5 + k] * b[k * 5 + j];
                }

                r[i * 5 + j] = sum;
            }
        }

        return new ColorMatrix(r);
    }

    /// <summary>Linear interpolation between identity (t=0) and this matrix (t=1).</summary>
    public ColorMatrix Lerp(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        var id = Identity._m;
        var r = new float[25];
        for (int i = 0; i < 25; i++)
        {
            r[i] = id[i] + (_m[i] - id[i]) * t;
        }

        return new ColorMatrix(r);
    }

    public float[] ToSkiaArray()
    {
        var r = new float[20];
        Array.Copy(_m, r, 20);
        return r;
    }

    /// <summary>Applies the matrix to a single RGB colour in 0..1 (used by tests).</summary>
    public (float R, float G, float B) Apply(float r, float g, float b)
    {
        var m = _m;
        float Row(int i) => m[i * 5] * r + m[i * 5 + 1] * g + m[i * 5 + 2] * b + m[i * 5 + 3] * 1f + m[i * 5 + 4];
        return (Math.Clamp(Row(0), 0, 1), Math.Clamp(Row(1), 0, 1), Math.Clamp(Row(2), 0, 1));
    }

    public static ColorMatrix FromGrade(ColorGrade g)
    {
        ArgumentNullException.ThrowIfNull(g);
        float warm = g.Temperature * 0.10f;
        float tint = g.Tint * 0.06f;
        return Gain(g.RedGain, g.GreenGain, g.BlueGain)
            .Then(Gain(1 + warm, 1 - tint, 1 - warm))
            .Then(Offset(tint * 0.3f, 0, tint * 0.3f))
            .Then(Saturation(g.Saturation))
            .Then(Contrast(g.Contrast))
            .Then(Offset(g.Exposure, g.Exposure, g.Exposure))
            .Then(Offset(g.ToneRed, g.ToneGreen, g.ToneBlue))
            .Then(Fade(g.Fade));
    }
}
