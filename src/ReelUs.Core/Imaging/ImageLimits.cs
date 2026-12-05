namespace ReelUs.Core.Imaging;

/// <summary>
/// Hard limits applied before and during decoding. All values are configurable by the host.
/// </summary>
public sealed record ImageLimits
{
    public const long MiB = 1024 * 1024;

    /// <summary>Maximum accepted encoded size.</summary>
    public long MaxFileBytes { get; init; } = 15 * MiB;

    /// <summary>Maximum declared pixel count (width * height) accepted before decoding.</summary>
    public long MaxPixels { get; init; } = 24_000_000;

    /// <summary>Maximum declared length of either side.</summary>
    public int MaxSide { get; init; } = 12_000;

    /// <summary>Longest side of the stored, re-encoded output.</summary>
    public int MaxOutputSide { get; init; } = 4096;

    /// <summary>Longest side of generated thumbnails.</summary>
    public int ThumbnailMaxSide { get; init; } = 512;

    public int JpegQuality { get; init; } = 90;

    public int ThumbnailJpegQuality { get; init; } = 80;

    /// <summary>Limits for files received from the network (shared albums).</summary>
    public static ImageLimits RemoteUpload { get; } = new();

    /// <summary>
    /// Limits for photos captured by the device camera itself. Modern sensors can exceed 24 MP,
    /// so the pixel ceiling is higher, but decoding is always downsampled to <see cref="MaxOutputSide"/>.
    /// </summary>
    public static ImageLimits LocalCapture { get; } = new()
    {
        MaxFileBytes = 60 * MiB,
        MaxPixels = 210_000_000,
        MaxSide = 20_000,
        MaxOutputSide = 4096,
    };

    public void Validate()
    {
        if (MaxFileBytes <= 0 || MaxPixels <= 0 || MaxSide <= 0 || MaxOutputSide <= 0 || ThumbnailMaxSide <= 0)
        {
            throw new InvalidOperationException("Image limits must be positive.");
        }

        if (JpegQuality is < 50 or > 100 || ThumbnailJpegQuality is < 30 or > 100)
        {
            throw new InvalidOperationException("JPEG quality out of range.");
        }

        if (ThumbnailMaxSide > MaxOutputSide)
        {
            throw new InvalidOperationException("Thumbnail size cannot exceed output size.");
        }
    }
}
