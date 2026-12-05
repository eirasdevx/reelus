using System.Buffers.Binary;
using System.Globalization;
using ReelUs.Core.Imaging;

// ReelUs.ImageWorker — sandboxed decoder for untrusted images.
//
// Contract (stable, versioned by the "RUS1" magic):
//   stdin : raw upload bytes (bounded by REELUS_MAX_FILE_BYTES)
//   stdout: "RUS1" | int32 width | int32 height | int32 len | JPEG | int32 len | thumbnail JPEG   (big-endian)
//   stderr: on rejection, a single ImageInspectionStatus token (no user data)
//   exit  : 0 = ok, 2 = rejected, 3 = internal error, 4 = watchdog timeout
//
// The process reads NO command-line arguments and NO request-derived values. Limits are passed by
// the API through environment variables from server configuration.

const int ExitOk = 0, ExitRejected = 2, ExitError = 3, ExitTimeout = 4;

var limits = new ImageLimits
{
    MaxFileBytes = ReadLong("REELUS_MAX_FILE_BYTES", ImageLimits.RemoteUpload.MaxFileBytes),
    MaxPixels = ReadLong("REELUS_MAX_PIXELS", ImageLimits.RemoteUpload.MaxPixels),
    MaxSide = (int)ReadLong("REELUS_MAX_SIDE", ImageLimits.RemoteUpload.MaxSide),
    MaxOutputSide = (int)ReadLong("REELUS_MAX_OUTPUT_SIDE", ImageLimits.RemoteUpload.MaxOutputSide),
    ThumbnailMaxSide = (int)ReadLong("REELUS_THUMBNAIL_SIDE", ImageLimits.RemoteUpload.ThumbnailMaxSide),
};
int timeoutSeconds = (int)ReadLong("REELUS_TIMEOUT_SECONDS", 20);

// Self-imposed watchdog in addition to the parent's timeout.
using var watchdog = new Timer(_ => Environment.Exit(ExitTimeout), null, TimeSpan.FromSeconds(timeoutSeconds), Timeout.InfiniteTimeSpan);

try
{
    limits.Validate();
    byte[] input;
    using (var stdin = Console.OpenStandardInput())
    using (var buffer = new MemoryStream())
    {
        var chunk = new byte[81920];
        int read;
        while ((read = stdin.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > limits.MaxFileBytes)
            {
                Console.Error.Write(nameof(ImageInspectionStatus.TooLarge));
                return ExitRejected;
            }

            buffer.Write(chunk, 0, read);
        }

        input = buffer.ToArray();
    }

    var result = ImageSanitizer.Sanitize(input, limits);

    using var stdout = Console.OpenStandardOutput();
    Span<byte> header = stackalloc byte[16];
    "RUS1"u8.CopyTo(header);
    BinaryPrimitives.WriteInt32BigEndian(header[4..], result.Width);
    BinaryPrimitives.WriteInt32BigEndian(header[8..], result.Height);
    BinaryPrimitives.WriteInt32BigEndian(header[12..], result.Content.Length);
    stdout.Write(header);
    stdout.Write(result.Content);
    Span<byte> len = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(len, result.Thumbnail.Length);
    stdout.Write(len);
    stdout.Write(result.Thumbnail);
    stdout.Flush();
    return ExitOk;
}
catch (ImageRejectedException ex)
{
    Console.Error.Write(ex.Reason.ToString());
    return ExitRejected;
}
catch (Exception)
{
    // No details: they could echo attacker-controlled data.
    Console.Error.Write("InternalError");
    return ExitError;
}

static long ReadLong(string name, long fallback) =>
    long.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0
        ? value
        : fallback;
