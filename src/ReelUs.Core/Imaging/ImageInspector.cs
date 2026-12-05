using System.Buffers.Binary;

namespace ReelUs.Core.Imaging;

public enum ImageFormatKind
{
    Unknown = 0,
    Jpeg = 1,
    Png = 2,
}

public enum ImageInspectionStatus
{
    Ok = 0,
    Empty,
    TooLarge,
    UnsupportedFormat,
    Corrupt,
    DimensionsExceeded,
}

public readonly record struct ImageInspection(ImageInspectionStatus Status, ImageFormatKind Format, int Width, int Height)
{
    public bool IsValid => Status == ImageInspectionStatus.Ok;
    public long PixelCount => (long)Width * Height;
}

/// <summary>
/// Validates untrusted image bytes WITHOUT decoding pixels: binary signature (magic bytes),
/// structural validation of headers and declared dimensions (PNG IHDR / JPEG SOFn).
/// Pure managed code with strict bounds checks; it never trusts file extensions or Content-Type.
/// </summary>
public static class ImageInspector
{
    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const int MaxJpegSegments = 4096;

    public static ImageFormatKind DetectFormat(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return ImageFormatKind.Jpeg;
        }

        if (data.Length >= 8 && data[..8].SequenceEqual(PngSignature))
        {
            return ImageFormatKind.Png;
        }

        return ImageFormatKind.Unknown;
    }

    public static ImageInspection Inspect(ReadOnlySpan<byte> data, ImageLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);

        if (data.IsEmpty)
        {
            return new(ImageInspectionStatus.Empty, ImageFormatKind.Unknown, 0, 0);
        }

        if (data.Length > limits.MaxFileBytes)
        {
            return new(ImageInspectionStatus.TooLarge, ImageFormatKind.Unknown, 0, 0);
        }

        var format = DetectFormat(data);
        if (format == ImageFormatKind.Unknown)
        {
            return new(ImageInspectionStatus.UnsupportedFormat, format, 0, 0);
        }

        int width, height;
        bool parsed = format == ImageFormatKind.Jpeg
            ? TryReadJpegSize(data, out width, out height)
            : TryReadPngSize(data, out width, out height);

        if (!parsed || width <= 0 || height <= 0)
        {
            return new(ImageInspectionStatus.Corrupt, format, 0, 0);
        }

        if (width > limits.MaxSide || height > limits.MaxSide || (long)width * height > limits.MaxPixels)
        {
            return new(ImageInspectionStatus.DimensionsExceeded, format, width, height);
        }

        return new(ImageInspectionStatus.Ok, format, width, height);
    }

    private static bool TryReadPngSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        // signature(8) + length(4) + "IHDR"(4) + IHDR data(13) + CRC(4)
        if (data.Length < 33)
        {
            return false;
        }

        uint chunkLength = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(8, 4));
        if (chunkLength != 13 || !data.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return false;
        }

        uint w = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
        uint h = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
        if (w == 0 || h == 0 || w > int.MaxValue || h > int.MaxValue)
        {
            return false;
        }

        // Structural allow-list of IHDR fields (PNG spec 11.2.2).
        byte bitDepth = data[24], colorType = data[25], compression = data[26], filter = data[27], interlace = data[28];
        bool validDepth = colorType switch
        {
            0 => bitDepth is 1 or 2 or 4 or 8 or 16,
            3 => bitDepth is 1 or 2 or 4 or 8,
            2 or 4 or 6 => bitDepth is 8 or 16,
            _ => false,
        };
        if (!validDepth || compression != 0 || filter != 0 || interlace > 1)
        {
            return false;
        }

        width = (int)w;
        height = (int)h;
        return true;
    }

    /// <summary>
    /// Walks every JPEG segment up to the first SOS and validates its structure in managed code,
    /// so malformed tables never reach the native decoder (defence in depth: a zeroed DHT table was
    /// observed to crash the native Skia codec). Only baseline (SOF0), extended (SOF1) and
    /// progressive (SOF2) Huffman JPEGs are accepted; arithmetic, lossless and hierarchical modes are not.
    /// </summary>
    private static bool TryReadJpegSize(ReadOnlySpan<byte> data, out int width, out int height)
    {
        width = 0;
        height = 0;
        bool sawSof = false;
        int components = 0;
        int pos = 2; // after SOI
        for (int segments = 0; segments < MaxJpegSegments; segments++)
        {
            if (pos >= data.Length || data[pos] != 0xFF)
            {
                return false;
            }

            while (pos < data.Length && data[pos] == 0xFF)
            {
                pos++; // fill bytes
            }

            if (pos >= data.Length)
            {
                return false;
            }

            byte marker = data[pos++];
            if (marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7))
            {
                continue; // standalone markers
            }

            if (marker is 0xD8 or 0xD9 or 0x00)
            {
                return false; // nested SOI, EOI before SOS, or stuffed byte where a marker is expected
            }

            if (pos + 2 > data.Length)
            {
                return false;
            }

            int length = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2));
            if (length < 2 || pos + length > data.Length)
            {
                return false;
            }

            var payload = data.Slice(pos + 2, length - 2);

            switch (marker)
            {
                case 0xC0 or 0xC1 or 0xC2:
                    if (sawSof || !ValidateSof(payload, out width, out height, out components))
                    {
                        return false;
                    }

                    sawSof = true;
                    break;

                case 0xC4:
                    if (!ValidateDht(payload)) return false;
                    break;

                case 0xDB:
                    if (!ValidateDqt(payload)) return false;
                    break;

                case 0xDD:
                    if (payload.Length != 2) return false; // DRI
                    break;

                case 0xDA:
                    // Start of scan: headers complete. Entropy-coded data is left to the decoder.
                    return sawSof && ValidateSos(payload, components) && width > 0 && height > 0;

                case >= 0xC3 and <= 0xCF:
                    return false; // lossless / arithmetic / hierarchical / reserved: not supported

                case 0xDC or 0xDE or 0xDF:
                    return false; // DNL / hierarchical
            }

            pos += length;
        }

        return false;
    }

    private static bool ValidateSof(ReadOnlySpan<byte> p, out int width, out int height, out int components)
    {
        width = height = components = 0;
        if (p.Length < 6)
        {
            return false;
        }

        byte precision = p[0];
        height = BinaryPrimitives.ReadUInt16BigEndian(p.Slice(1, 2));
        width = BinaryPrimitives.ReadUInt16BigEndian(p.Slice(3, 2));
        components = p[5];
        if (precision is not (8 or 12) || width == 0 || height == 0 || components is < 1 or > 4 || p.Length != 6 + 3 * components)
        {
            return false;
        }

        for (int i = 0; i < components; i++)
        {
            byte sampling = p[6 + 3 * i + 1];
            int h = sampling >> 4, v = sampling & 0x0F;
            if (h is < 1 or > 4 || v is < 1 or > 4 || p[6 + 3 * i + 2] > 3)
            {
                return false;
            }
        }

        return true;
    }

    private static bool ValidateDht(ReadOnlySpan<byte> p)
    {
        if (p.IsEmpty)
        {
            return false;
        }

        int i = 0;
        while (i < p.Length)
        {
            if (i + 17 > p.Length)
            {
                return false;
            }

            int tableClass = p[i] >> 4, tableId = p[i] & 0x0F;
            if (tableClass > 1 || tableId > 3)
            {
                return false;
            }

            int total = 0;
            for (int k = 1; k <= 16; k++)
            {
                total += p[i + k];
            }

            if (total is 0 or > 256 || (tableClass == 0 && total > 16))
            {
                return false;
            }

            i += 17;
            if (i + total > p.Length)
            {
                return false;
            }

            if (tableClass == 0)
            {
                for (int k = 0; k < total; k++)
                {
                    if (p[i + k] > 15) return false; // DC symbol = magnitude category
                }
            }

            i += total;
        }

        return i == p.Length;
    }

    private static bool ValidateDqt(ReadOnlySpan<byte> p)
    {
        if (p.IsEmpty)
        {
            return false;
        }

        int i = 0;
        while (i < p.Length)
        {
            int precision = p[i] >> 4, tableId = p[i] & 0x0F;
            if (precision > 1 || tableId > 3)
            {
                return false;
            }

            i += 1 + 64 * (precision + 1);
            if (i > p.Length)
            {
                return false;
            }
        }

        return i == p.Length;
    }

    private static bool ValidateSos(ReadOnlySpan<byte> p, int frameComponents)
    {
        if (p.Length < 1)
        {
            return false;
        }

        int count = p[0];
        if (count < 1 || count > 4 || count > frameComponents || p.Length != 4 + 2 * count)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            byte tables = p[1 + 2 * i + 1];
            if ((tables >> 4) > 3 || (tables & 0x0F) > 3)
            {
                return false;
            }
        }

        return true;
    }
}
