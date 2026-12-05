using SkiaSharp;

namespace ReelUs.Core.Imaging;

public sealed class ImageRejectedException(ImageInspectionStatus reason, string message) : Exception(message)
{
    public ImageInspectionStatus Reason { get; } = reason;
}

/// <summary>
/// Decodes untrusted JPEG/PNG bytes into an opaque, upright RGBA bitmap.
/// Order: managed header inspection → codec creation → format/dimension cross-check →
/// (down-sampled) decode → orientation normalisation → alpha flattening.
/// Metadata (EXIF, GPS, ICC text chunks) never survives: only pixels are kept.
/// </summary>
public static class SafeImageDecoder
{
    public const long MaxFullDecodePixels = 48_000_000;

    public static SKBitmap Decode(ReadOnlySpan<byte> data, ImageLimits limits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var inspection = ImageInspector.Inspect(data, limits);
        if (!inspection.IsValid)
        {
            throw new ImageRejectedException(inspection.Status, $"Image rejected: {inspection.Status}.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var skData = SKData.CreateCopy(data);
        using var codec = SKCodec.Create(skData) ?? throw Corrupt();

        var expected = inspection.Format == ImageFormatKind.Jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
        if (codec.EncodedFormat != expected)
        {
            throw Corrupt();
        }

        var info = codec.Info;
        if (info.Width != inspection.Width || info.Height != inspection.Height)
        {
            // Header parsed by us and by the codec disagree: treat as malformed.
            throw Corrupt();
        }

        int longest = Math.Max(info.Width, info.Height);
        float scale = longest > limits.MaxOutputSide ? (float)limits.MaxOutputSide / longest : 1f;

        SKBitmap decoded = DecodeScaled(codec, scale, inspection, limits);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            SKBitmap result = decoded;

            if (Math.Max(result.Width, result.Height) > limits.MaxOutputSide)
            {
                var resized = Resize(result, limits.MaxOutputSide);
                result.Dispose();
                result = resized;
            }

            var oriented = ApplyOrigin(result, codec.EncodedOrigin);
            if (!ReferenceEquals(oriented, result))
            {
                result.Dispose();
                result = oriented;
            }

            decoded = result;
            return decoded;
        }
        catch
        {
            decoded.Dispose();
            throw;
        }
    }

    private static SKBitmap DecodeScaled(SKCodec codec, float scale, ImageInspection inspection, ImageLimits limits)
    {
        if (scale < 1f)
        {
            // JPEG supports native 1/2, 1/4, 1/8 down-scaling: bounded memory for huge captures.
            var scaled = codec.GetScaledDimensions(scale);
            if (scaled.Width > 0 && scaled.Height > 0 && scaled.Width < codec.Info.Width)
            {
                var bitmap = TryDecode(codec, scaled.Width, scaled.Height);
                if (bitmap is not null)
                {
                    return bitmap;
                }
            }
        }

        // Full-resolution decode (no native down-scaling available) is capped to bound memory (~192 MB RGBA).
        if (inspection.PixelCount > Math.Min(limits.MaxPixels, MaxFullDecodePixels))
        {
            throw new ImageRejectedException(ImageInspectionStatus.DimensionsExceeded, "Image too large to decode.");
        }

        return TryDecode(codec, codec.Info.Width, codec.Info.Height) ?? throw Corrupt();
    }

    private static SKBitmap? TryDecode(SKCodec codec, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul, SKColorSpace.CreateSrgb());
        var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero)
        {
            bitmap.Dispose();
            throw new ImageRejectedException(ImageInspectionStatus.DimensionsExceeded, "Unable to allocate image memory.");
        }

        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result == SKCodecResult.Success)
        {
            return FlattenIfNeeded(bitmap);
        }

        bitmap.Dispose();
        if (result == SKCodecResult.InvalidScale)
        {
            return null;
        }

        // IncompleteInput, ErrorInInput, InvalidInput... => corrupt or truncated file.
        throw Corrupt();
    }

    /// <summary>Composites any transparency over white so the JPEG output is fully opaque.</summary>
    private static SKBitmap FlattenIfNeeded(SKBitmap bitmap)
    {
        var opaque = new SKBitmap(new SKImageInfo(bitmap.Width, bitmap.Height, SKColorType.Rgba8888, SKAlphaType.Opaque, SKColorSpace.CreateSrgb()));
        using (var canvas = new SKCanvas(opaque))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, 0, 0, SKSamplingOptions.Default, null);
        }

        bitmap.Dispose();
        return opaque;
    }

    public static SKBitmap Resize(SKBitmap source, int maxSide)
    {
        int longest = Math.Max(source.Width, source.Height);
        if (longest <= maxSide)
        {
            return source.Copy() ?? throw new InvalidOperationException("Bitmap copy failed.");
        }

        double ratio = (double)maxSide / longest;
        int w = Math.Max(1, (int)Math.Round(source.Width * ratio));
        int h = Math.Max(1, (int)Math.Round(source.Height * ratio));
        var info = new SKImageInfo(w, h, source.ColorType, source.AlphaType, source.ColorSpace);
        return source.Resize(info, new SKSamplingOptions(SKCubicResampler.Mitchell))
            ?? throw new InvalidOperationException("Bitmap resize failed.");
    }

    internal static SKBitmap ApplyOrigin(SKBitmap src, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.TopLeft or SKEncodedOrigin.Default)
        {
            return src;
        }

        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = swap ? src.Height : src.Width;
        int h = swap ? src.Width : src.Height;

        // x' = sx*x + kx*y + tx ; y' = ky*x + sy*y + ty
        SKMatrix m = origin switch
        {
            SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
            SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
            SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightTop => new SKMatrix(0, -1, w, 1, 0, 0, 0, 0, 1),
            SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, w, -1, 0, h, 0, 0, 1),
            SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, h, 0, 0, 1),
            _ => SKMatrix.Identity,
        };

        var dst = new SKBitmap(new SKImageInfo(w, h, src.ColorType, src.AlphaType, src.ColorSpace));
        using var canvas = new SKCanvas(dst);
        canvas.SetMatrix(m);
        canvas.DrawBitmap(src, 0, 0, SKSamplingOptions.Default, null);
        return dst;
    }

    private static ImageRejectedException Corrupt() => new(ImageInspectionStatus.Corrupt, "Image is corrupt or not decodable.");
}
