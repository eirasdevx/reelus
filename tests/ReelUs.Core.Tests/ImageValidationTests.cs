using ReelUs.Core.Imaging;
using SkiaSharp;

namespace ReelUs.Core.Tests;

public class ImageValidationTests
{
    private static readonly ImageLimits Limits = ImageLimits.RemoteUpload;

    [Fact]
    public void Valid_jpeg_is_accepted_with_dimensions()
    {
        var result = ImageInspector.Inspect(TestImages.Jpeg(320, 240), Limits);
        Assert.Equal(ImageInspectionStatus.Ok, result.Status);
        Assert.Equal(ImageFormatKind.Jpeg, result.Format);
        Assert.Equal((320, 240), (result.Width, result.Height));
    }

    [Fact]
    public void Valid_png_is_accepted_with_dimensions()
    {
        var result = ImageInspector.Inspect(TestImages.Png(64, 48), Limits);
        Assert.Equal(ImageInspectionStatus.Ok, result.Status);
        Assert.Equal(ImageFormatKind.Png, result.Format);
        Assert.Equal((64, 48), (result.Width, result.Height));
    }

    [Fact] // S17
    public void Executable_renamed_as_jpeg_is_rejected()
    {
        var result = ImageInspector.Inspect(TestImages.FakeExecutable(), Limits);
        Assert.Equal(ImageInspectionStatus.UnsupportedFormat, result.Status);
        Assert.Throws<ImageRejectedException>(() => SafeImageDecoder.Decode(TestImages.FakeExecutable(), Limits));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("<!DOCTYPE html><html><script>alert(1)</script></html>")]
    [InlineData("%PDF-1.7")]
    [InlineData("PK\u0003\u0004zipcontent")]
    [InlineData("#!/bin/sh\nrm -rf /")]
    public void Active_or_unsupported_content_is_rejected(string content)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        Assert.Equal(ImageInspectionStatus.UnsupportedFormat, ImageInspector.Inspect(bytes, Limits).Status);
    }

    [Fact] // S18
    public void Corrupt_jpeg_is_rejected_by_decoder()
    {
        var jpeg = TestImages.Jpeg(200, 200);
        // 1) Truncated file.
        var truncated = jpeg.Take(jpeg.Length / 3).ToArray();

        // 2) Structurally invalid Huffman table (DHT segment zeroed).
        var badTables = jpeg.ToArray();
        int dht = badTables.AsSpan().IndexOf(new byte[] { 0xFF, 0xC4 });
        Assert.True(dht > 0);
        for (int i = dht + 4; i < dht + 4 + 17; i++)
        {
            badTables[i] = 0x00;
        }

        // 3) Valid headers, no scan data at all.
        int sos = jpeg.AsSpan().IndexOf(new byte[] { 0xFF, 0xDA });
        var headersOnly = jpeg.Take(sos).Concat(new byte[] { 0xFF, 0xD9 }).ToArray();

        Assert.Throws<ImageRejectedException>(() => SafeImageDecoder.Decode(truncated, Limits));
        Assert.Throws<ImageRejectedException>(() => SafeImageDecoder.Decode(badTables, Limits));
        Assert.Throws<ImageRejectedException>(() => SafeImageDecoder.Decode(headersOnly, Limits));
    }

    [Fact]
    public void Truncated_header_is_corrupt()
    {
        byte[] onlySoi = [0xFF, 0xD8, 0xFF, 0xE0, 0x00];
        Assert.Equal(ImageInspectionStatus.Corrupt, ImageInspector.Inspect(onlySoi, Limits).Status);
        Assert.Equal(ImageInspectionStatus.Corrupt, ImageInspector.Inspect(TestImages.PngHeaderWithDimensions(10, 10).AsSpan(0, 20), Limits).Status);
    }

    [Fact] // S19
    public void File_over_size_limit_is_rejected()
    {
        var limits = Limits with { MaxFileBytes = 1024 };
        var result = ImageInspector.Inspect(TestImages.Jpeg(400, 400), limits);
        Assert.Equal(ImageInspectionStatus.TooLarge, result.Status);
    }

    [Theory] // S20
    [InlineData(20_000u, 20_000u)]
    [InlineData(6_000u, 5_000u)] // 30 MP > 24 MP
    [InlineData(100_000u, 10u)]
    public void Excessive_dimensions_are_rejected_before_decoding(uint w, uint h)
    {
        var header = TestImages.PngHeaderWithDimensions(w, h);
        Assert.Equal(ImageInspectionStatus.DimensionsExceeded, ImageInspector.Inspect(header, Limits).Status);
        var ex = Assert.Throws<ImageRejectedException>(() => SafeImageDecoder.Decode(header, Limits));
        Assert.Equal(ImageInspectionStatus.DimensionsExceeded, ex.Reason);
    }

    [Fact]
    public void Empty_input_is_rejected()
    {
        Assert.Equal(ImageInspectionStatus.Empty, ImageInspector.Inspect([], Limits).Status);
    }

    [Fact]
    public void Sanitizer_strips_exif_and_gps_metadata()
    {
        var withExif = TestImages.WithFakeExifGps(TestImages.Jpeg(300, 200));
        Assert.True(TestImages.ContainsAscii(withExif, "GPSLatitude"));

        var sanitized = ImageSanitizer.Sanitize(withExif, Limits);

        Assert.False(TestImages.ContainsAscii(sanitized.Content, "GPSLatitude"));
        Assert.False(TestImages.ContainsAscii(sanitized.Content, "Exif"));
        Assert.Equal(ImageFormatKind.Jpeg, ImageInspector.DetectFormat(sanitized.Content));
        Assert.Equal((300, 200), (sanitized.Width, sanitized.Height));
    }

    [Fact]
    public void Sanitizer_reencodes_png_to_jpeg_and_creates_bounded_thumbnail()
    {
        var sanitized = ImageSanitizer.Sanitize(TestImages.Png(1200, 600), Limits);
        Assert.Equal(ImageFormatKind.Jpeg, ImageInspector.DetectFormat(sanitized.Content));
        var thumb = ImageInspector.Inspect(sanitized.Thumbnail, Limits);
        Assert.Equal(512, Math.Max(thumb.Width, thumb.Height));
    }

    [Fact]
    public void Output_is_downscaled_to_max_output_side()
    {
        var limits = Limits with { MaxOutputSide = 800, ThumbnailMaxSide = 200 };
        var sanitized = ImageSanitizer.Sanitize(TestImages.Jpeg(2400, 1200), limits);
        Assert.Equal(800, Math.Max(sanitized.Width, sanitized.Height));
    }

    [Fact]
    public void Orientation_rotates_dimensions_and_pixels()
    {
        using var src = new SKBitmap(new SKImageInfo(2, 1, SKColorType.Rgba8888, SKAlphaType.Opaque));
        src.SetPixel(0, 0, SKColors.Red);
        src.SetPixel(1, 0, SKColors.Blue);

        using var rotated = SafeImageDecoder.ApplyOrigin(src, SKEncodedOrigin.RightTop); // 90° CW
        Assert.Equal((1, 2), (rotated.Width, rotated.Height));
        Assert.Equal(SKColors.Red, rotated.GetPixel(0, 0));
        Assert.Equal(SKColors.Blue, rotated.GetPixel(0, 1));
    }
}
