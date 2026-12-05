using ReelUs.Core.Models;

namespace ReelUs.Core.Imaging;

/// <summary>
/// Server-side normalisation of untrusted uploads: validate → decode within limits → orient →
/// re-encode to a fresh JPEG (all metadata, including GPS, is dropped) → thumbnail.
/// Intended to run inside the isolated ReelUs.ImageWorker process, never inside the API process.
/// </summary>
public static class ImageSanitizer
{
    public static SanitizedImage Sanitize(ReadOnlySpan<byte> input, ImageLimits limits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        using var bitmap = SafeImageDecoder.Decode(input, limits, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        byte[] content = PhotoProcessor.Encode(bitmap, limits.JpegQuality);
        byte[] thumbnail;
        using (var small = SafeImageDecoder.Resize(bitmap, limits.ThumbnailMaxSide))
        {
            thumbnail = PhotoProcessor.Encode(small, limits.ThumbnailJpegQuality);
        }

        return new SanitizedImage(content, thumbnail, bitmap.Width, bitmap.Height);
    }
}
