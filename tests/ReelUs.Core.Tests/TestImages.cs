using System.Buffers.Binary;
using SkiaSharp;

namespace ReelUs.Core.Tests;

/// <summary>Synthetic images generated in memory. No external or real-world files are used.</summary>
internal static class TestImages
{
    public static byte[] Jpeg(int width = 320, int height = 240, int quality = 92) =>
        Encode(width, height, SKEncodedImageFormat.Jpeg, quality);

    public static byte[] Png(int width = 64, int height = 48) =>
        Encode(width, height, SKEncodedImageFormat.Png, 100);

    private static byte[] Encode(int width, int height, SKEncodedImageFormat format, int quality)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            using var shader = SKShader.CreateLinearGradient(
                new SKPoint(0, 0),
                new SKPoint(width, height),
                [new SKColor(220, 80, 40), new SKColor(40, 160, 220), new SKColor(240, 230, 200)],
                SKShaderTileMode.Clamp);
            using var paint = new SKPaint { Shader = shader };
            canvas.DrawRect(0, 0, width, height, paint);
            using var dot = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(0, 0, Math.Max(1, width / 8), Math.Max(1, height / 8), dot);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, quality);
        return data.ToArray();
    }

    /// <summary>A PNG whose IHDR declares huge dimensions (decompression-bomb style header).</summary>
    public static byte[] PngHeaderWithDimensions(uint width, uint height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 13);
        "IHDR"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16), width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), height);
        bytes[24] = 8; // bit depth
        bytes[25] = 6; // RGBA
        return bytes;
    }

    /// <summary>A Windows PE header ("MZ") – stand-in for an executable renamed to .jpg. Not real malware.</summary>
    public static byte[] FakeExecutable()
    {
        var bytes = new byte[512];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        "This program cannot be run in DOS mode."u8.CopyTo(bytes.AsSpan(78));
        return bytes;
    }

    /// <summary>Inserts an APP1 "Exif" segment containing a GPS marker string right after SOI.</summary>
    public static byte[] WithFakeExifGps(byte[] jpeg)
    {
        byte[] payload = [.. "Exif\0\0"u8, .. "GPSLatitude=42.88;GPSLongitude=-8.54"u8];
        int segLength = payload.Length + 2;
        var result = new List<byte>(jpeg.Length + segLength + 2);
        result.AddRange(jpeg.AsSpan(0, 2).ToArray()); // SOI
        result.Add(0xFF);
        result.Add(0xE1);
        result.Add((byte)(segLength >> 8));
        result.Add((byte)(segLength & 0xFF));
        result.AddRange(payload);
        result.AddRange(jpeg.AsSpan(2).ToArray());
        return [.. result];
    }

    public static (double R, double G, double B) MeanColor(byte[] jpeg)
    {
        using var bitmap = SKBitmap.Decode(jpeg);
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = 0; y < bitmap.Height; y += 4)
        {
            for (int x = 0; x < bitmap.Width; x += 4)
            {
                var c = bitmap.GetPixel(x, y);
                r += c.Red;
                g += c.Green;
                b += c.Blue;
                n++;
            }
        }

        return (r / n, g / n, b / n);
    }

    public static bool ContainsAscii(byte[] haystack, string needle) =>
        haystack.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(needle)) >= 0;
}
