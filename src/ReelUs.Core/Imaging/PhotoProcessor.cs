using System.Runtime.InteropServices;
using ReelUs.Core.Interfaces;
using ReelUs.Core.Models;
using SkiaSharp;

namespace ReelUs.Core.Imaging;

/// <summary>
/// Deterministic photographic pipeline. Order (fixed):
/// 1-4 validate + safe decode + orientation (<see cref="SafeImageDecoder"/>),
/// 5 geometry (fisheye lens), 6 film colour, 7 style colour (6+7 composed in one matrix pass),
/// 8 effects: soft-focus glow → light leak → vignette → grain → date stamp,
/// 9 JPEG encode (no metadata), 10 thumbnail.
/// Same input + recipe + seed + date ⇒ same pixels.
/// </summary>
public sealed class PhotoProcessor : IPhotoProcessor
{
    private const int GrainTileSize = 128;

    public ProcessedPhoto Process(ReadOnlySpan<byte> input, PhotoRecipe recipe, ImageLimits limits, int seed, DateTime? stampDate = null, DateStampOptions? dateStamp = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(limits);
        var look = RecipeLook.From(recipe, dateStamp);
        var lens = look.Lens;
        float intensity = look.Intensity;

        SKBitmap current = SafeImageDecoder.Decode(input, limits, cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 5. Geometry
            if (lens.Kind == LensKind.Fisheye && lens.DistortionStrength > 0 && intensity > 0)
            {
                var warped = ApplyFisheye(current, lens.DistortionStrength * intensity, cancellationToken);
                current.Dispose();
                current = warped;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 6 + 7. Film then style, composed into one colour matrix (shared with the live preview).
            var matrix = look.Color;

            var graded = new SKBitmap(current.Info);
            try
            {
                using (var canvas = new SKCanvas(graded))
                using (var filter = SKColorFilter.CreateColorMatrix(matrix.ToSkiaArray()))
                using (var paint = new SKPaint { ColorFilter = filter })
                {
                    canvas.DrawBitmap(current, 0, 0, SKSamplingOptions.Default, paint);
                }

                current.Dispose();
                current = graded;
            }
            catch
            {
                graded.Dispose();
                throw;
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 8. Effects
            using (var canvas = new SKCanvas(current))
            {
                if (lens.Kind == LensKind.SoftFocus && lens.GlowAmount > 0 && intensity > 0)
                {
                    DrawSoftGlow(canvas, current, lens, intensity);
                }

                if (look.LightLeak > 0.001f)
                {
                    DrawLightLeak(canvas, current.Width, current.Height, look.LightLeak);
                }

                if (look.Vignette > 0.001f)
                {
                    DrawVignette(canvas, current.Width, current.Height, look.Vignette);
                }

                if (look.Grain > 0.001f)
                {
                    DrawGrain(canvas, current.Width, current.Height, look.Grain, look.GrainSize, seed);
                }

                if (look.DateStampText(stampDate ?? DateTime.Now) is { } stampText)
                {
                    DrawDateStamp(canvas, current.Width, current.Height, stampText);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 9-10. Encode output + thumbnail (Skia writes no EXIF/GPS).
            byte[] jpeg = Encode(current, limits.JpegQuality);
            byte[] thumb;
            using (var small = SafeImageDecoder.Resize(current, limits.ThumbnailMaxSide))
            {
                thumb = Encode(small, limits.ThumbnailJpegQuality);
            }

            return new ProcessedPhoto(jpeg, thumb, current.Width, current.Height);
        }
        finally
        {
            current.Dispose();
        }
    }

    internal static byte[] Encode(SKBitmap bitmap, int quality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality)
            ?? throw new InvalidOperationException("JPEG encoding failed.");
        return data.ToArray();
    }

    /// <summary>
    /// Barrel remap: r_src = r_dst * (1 + k r²) / (1 + k). Centre is magnified, edges compressed,
    /// corners stay anchored so no empty borders appear. Bilinear sampling.
    /// </summary>
    internal static SKBitmap ApplyFisheye(SKBitmap src, float k, CancellationToken cancellationToken)
    {
        int w = src.Width;
        int h = src.Height;
        int srcStride = src.RowBytes / 4;
        var dst = new SKBitmap(src.Info);
        int dstStride = dst.RowBytes / 4;
        float cx = (w - 1) / 2f;
        float cy = (h - 1) / 2f;
        float rmax = MathF.Sqrt(cx * cx + cy * cy);
        float norm = 1f / (1f + k);

        int bands = Math.Max(1, Math.Min(h, Environment.ProcessorCount * 2));
        var options = new ParallelOptions { CancellationToken = cancellationToken };
        Parallel.For(0, bands, options, band =>
        {
            int y0 = band * h / bands;
            int y1 = (band + 1) * h / bands;
            ReadOnlySpan<uint> s = MemoryMarshal.Cast<byte, uint>(src.GetPixelSpan());
            using var dstPixmap = dst.PeekPixels();
            Span<uint> d = dstPixmap.GetPixelSpan<uint>();

            for (int y = y0; y < y1; y++)
            {
                float dy = (y - cy) / rmax;
                for (int x = 0; x < w; x++)
                {
                    float dx = (x - cx) / rmax;
                    float f = (1f + k * (dx * dx + dy * dy)) * norm;
                    float sx = cx + dx * f * rmax;
                    float sy = cy + dy * f * rmax;
                    d[y * dstStride + x] = SampleBilinear(s, srcStride, w, h, sx, sy);
                }
            }
        });

        return dst;
    }

    private static uint SampleBilinear(ReadOnlySpan<uint> s, int stride, int w, int h, float x, float y)
    {
        x = Math.Clamp(x, 0, w - 1);
        y = Math.Clamp(y, 0, h - 1);
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, w - 1), y1 = Math.Min(y0 + 1, h - 1);
        float fx = x - x0, fy = y - y0;

        uint p00 = s[y0 * stride + x0], p10 = s[y0 * stride + x1];
        uint p01 = s[y1 * stride + x0], p11 = s[y1 * stride + x1];

        uint result = 0;
        for (int shift = 0; shift < 32; shift += 8)
        {
            float a = (p00 >> shift) & 0xFF, b = (p10 >> shift) & 0xFF;
            float c = (p01 >> shift) & 0xFF, e = (p11 >> shift) & 0xFF;
            float top = a + (b - a) * fx;
            float bottom = c + (e - c) * fx;
            uint v = (uint)Math.Clamp((int)(top + (bottom - top) * fy + 0.5f), 0, 255);
            result |= v << shift;
        }

        return result;
    }

    private static void DrawSoftGlow(SKCanvas canvas, SKBitmap source, LensProfile lens, float intensity)
    {
        float sigma = Math.Max(1f, Math.Min(source.Width, source.Height) * lens.GlowRadius);
        using var blurred = new SKBitmap(source.Info);
        using (var blurCanvas = new SKCanvas(blurred))
        using (var blurFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp))
        using (var blurPaint = new SKPaint { ImageFilter = blurFilter })
        {
            blurCanvas.DrawBitmap(source, 0, 0, SKSamplingOptions.Default, blurPaint);
        }

        byte alpha = (byte)Math.Clamp(lens.GlowAmount * intensity * 255f, 0f, 255f);
        using var paint = new SKPaint { BlendMode = SKBlendMode.Screen, Color = new SKColor(255, 255, 255, alpha) };
        canvas.DrawBitmap(blurred, 0, 0, SKSamplingOptions.Default, paint);
    }

    private static void DrawVignette(SKCanvas canvas, int w, int h, float strength)
    {
        var center = new SKPoint(w / 2f, h / 2f);
        float radius = MathF.Sqrt(w * w + h * h) / 2f;
        byte edge = (byte)Math.Clamp(strength * 255f, 0f, 255f);
        using var shader = SKShader.CreateRadialGradient(
            center,
            radius,
            [new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, 0), new SKColor(0, 0, 0, edge)],
            [0f, 0.55f, 1f],
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, w, h, paint);
    }

    /// <summary>Warm leak entering from the top-right corner, screen-blended like light on film.</summary>
    private static void DrawLightLeak(SKCanvas canvas, int w, int h, float strength)
    {
        var center = new SKPoint(w * RecipeLook.LightLeakX, h * RecipeLook.LightLeakY);
        float radius = Math.Max(w, h) * RecipeLook.LightLeakRadius;
        var (r, g, b) = RecipeLook.LightLeakColor;
        byte core = (byte)Math.Clamp(strength * 200f, 0f, 255f);
        using var shader = SKShader.CreateRadialGradient(
            center,
            radius,
            [new SKColor(r, g, b, core), new SKColor(r, g, b, (byte)(core / 3)), new SKColor(r, g, b, 0)],
            [0f, 0.45f, 1f],
            SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Screen };
        canvas.DrawRect(0, 0, w, h, paint);
    }

    /// <summary>The orange date in the bottom-right corner, with the soft halo of an LED print.</summary>
    private static void DrawDateStamp(SKCanvas canvas, int w, int h, string text)
    {
        float shortSide = Math.Min(w, h);
        float size = Math.Max(8f, shortSide * RecipeLook.DateStampHeight);
        float x = w - (shortSide * RecipeLook.DateStampMargin);
        float y = h - (shortSide * RecipeLook.DateStampMargin);
        var (r, g, b) = RecipeLook.DateStampColor;

        using var typeface = SKTypeface.FromFamilyName("monospace", SKFontStyle.Bold) ?? SKTypeface.Default;
        using var font = new SKFont(typeface, size);

        using (var halo = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, size * 0.12f))
        using (var glow = new SKPaint { Color = new SKColor(r, g, b, 150), IsAntialias = true, MaskFilter = halo })
        {
            canvas.DrawText(text, x, y, SKTextAlign.Right, font, glow);
        }

        using var ink = new SKPaint { Color = new SKColor(r, g, b, 235), IsAntialias = true };
        canvas.DrawText(text, x, y, SKTextAlign.Right, font, ink);
    }

    private static void DrawGrain(SKCanvas canvas, int w, int h, float amount, float size, int seed)
    {
        using var tile = CreateGrainTile(seed);

        // Fine, film-like grain: one tile texel per pixel up to a 2200 px short side.
        float scale = size * Math.Max(1f, Math.Min(w, h) / 2200f);
        using var shader = SKShader.CreateBitmap(tile, SKShaderTileMode.Repeat, SKShaderTileMode.Repeat, SKMatrix.CreateScale(scale, scale));
        byte alpha = (byte)Math.Clamp(amount * 255f, 0f, 255f);
        using var paint = new SKPaint { Shader = shader, BlendMode = SKBlendMode.Overlay, Color = new SKColor(255, 255, 255, alpha) };
        canvas.DrawRect(0, 0, w, h, paint);
    }

    /// <summary>Neutral-grey (128) tile with seeded gaussian noise. Overlay of 128 = no change.</summary>
    internal static SKBitmap CreateGrainTile(int seed)
    {
        var tile = new SKBitmap(new SKImageInfo(GrainTileSize, GrainTileSize, SKColorType.Rgba8888, SKAlphaType.Opaque));
        var random = new Random(seed);
        using var pixmap = tile.PeekPixels();
        Span<uint> px = pixmap.GetPixelSpan<uint>();
        for (int i = 0; i < px.Length; i++)
        {
            // Box–Muller
            double u1 = 1.0 - random.NextDouble();
            double u2 = random.NextDouble();
            double g = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            uint v = (uint)Math.Clamp((int)(128 + g * 30), 0, 255);
            px[i] = 0xFF000000u | (v << 16) | (v << 8) | v;
        }

        return tile;
    }
}
