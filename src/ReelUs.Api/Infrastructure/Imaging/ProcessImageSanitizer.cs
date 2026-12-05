using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;
using ReelUs.Core.Imaging;
using ReelUs.Core.Models;

namespace ReelUs.Api.Infrastructure.Imaging;

public enum SanitizeOutcome
{
    Success,
    Rejected,
    Failed,
}

public sealed record SanitizeResult(SanitizeOutcome Outcome, SanitizedImage? Image, string? Reason);

public interface IImageSanitizer
{
    Task<SanitizeResult> SanitizeAsync(ReadOnlyMemory<byte> input, CancellationToken cancellationToken);
}

/// <summary>
/// Runs ReelUs.ImageWorker as a child process. Isolation properties:
/// fixed executable + fixed argument (no shell, nothing from the request), EMPTY environment
/// (no secrets inherited), managed heap hard limit, wall-clock timeout with process-tree kill,
/// bounded output, bounded concurrency. A crash or hang only rejects the upload.
/// </summary>
public sealed class ProcessImageSanitizer : IImageSanitizer, IDisposable
{
    private const int MaxOutputBytes = 64 * 1024 * 1024;
    private readonly ImageProcessingOptions _options;
    private readonly ILogger<ProcessImageSanitizer> _logger;
    private readonly SemaphoreSlim _concurrency;
    private readonly string _dotnetPath;
    private readonly string _workerPath;

    public ProcessImageSanitizer(IOptions<ImageProcessingOptions> options, ILogger<ProcessImageSanitizer> logger)
    {
        _options = options.Value;
        _logger = logger;
        _concurrency = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrentProcessing));
        _workerPath = _options.WorkerAssemblyPath ?? Path.Combine(AppContext.BaseDirectory, "ReelUs.ImageWorker.dll");
        _dotnetPath = _options.DotnetHostPath ?? LocateDotnetHost();
    }

    public async Task<SanitizeResult> SanitizeAsync(ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
    {
        if (!await _concurrency.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken))
        {
            return new SanitizeResult(SanitizeOutcome.Failed, null, "Busy");
        }

        try
        {
            return await RunAsync(input, cancellationToken);
        }
        finally
        {
            _concurrency.Release();
        }
    }

    private async Task<SanitizeResult> RunAsync(ReadOnlyMemory<byte> input, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(_dotnetPath)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(_workerPath)!,
        };
        psi.ArgumentList.Add(_workerPath);

        // Start from an empty environment: DB/S3/JWT secrets must never reach the decoder process.
        psi.Environment.Clear();
        if (OperatingSystem.IsWindows())
        {
            foreach (var name in new[] { "SystemRoot", "windir", "TEMP", "TMP" })
            {
                if (Environment.GetEnvironmentVariable(name) is { } value) psi.Environment[name] = value;
            }
        }

        psi.Environment["DOTNET_GCHeapHardLimit"] = ((long)_options.WorkerHeapLimitMegabytes * 1024 * 1024).ToString("X", CultureInfo.InvariantCulture);
        psi.Environment["DOTNET_gcServer"] = "0";
        psi.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        psi.Environment["DOTNET_NOLOGO"] = "1";
        psi.Environment["REELUS_MAX_FILE_BYTES"] = _options.MaxFileBytes.ToString(CultureInfo.InvariantCulture);
        psi.Environment["REELUS_MAX_PIXELS"] = _options.MaxPixels.ToString(CultureInfo.InvariantCulture);
        psi.Environment["REELUS_MAX_SIDE"] = _options.MaxSide.ToString(CultureInfo.InvariantCulture);
        psi.Environment["REELUS_MAX_OUTPUT_SIDE"] = _options.MaxOutputSide.ToString(CultureInfo.InvariantCulture);
        psi.Environment["REELUS_THUMBNAIL_SIDE"] = _options.ThumbnailMaxSide.ToString(CultureInfo.InvariantCulture);
        psi.Environment["REELUS_TIMEOUT_SECONDS"] = _options.WorkerTimeoutSeconds.ToString(CultureInfo.InvariantCulture);

        using var process = new Process { StartInfo = psi };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.WorkerTimeoutSeconds + 5));

        try
        {
            if (!process.Start())
            {
                return new SanitizeResult(SanitizeOutcome.Failed, null, "WorkerStartFailed");
            }

            var stdoutTask = ReadBoundedAsync(process.StandardOutput.BaseStream, MaxOutputBytes, timeout.Token);
            var stderrTask = ReadBoundedAsync(process.StandardError.BaseStream, 256, timeout.Token);

            await process.StandardInput.BaseStream.WriteAsync(input, timeout.Token);
            process.StandardInput.Close();

            await process.WaitForExitAsync(timeout.Token);
            byte[] stdout = await stdoutTask;
            string stderr = System.Text.Encoding.ASCII.GetString(await stderrTask);

            return process.ExitCode switch
            {
                0 => Parse(stdout),
                2 => new SanitizeResult(SanitizeOutcome.Rejected, null, Enum.TryParse<ImageInspectionStatus>(stderr.Trim(), out var s) ? s.ToString() : "Rejected"),
                _ => new SanitizeResult(SanitizeOutcome.Rejected, null, "DecoderFailure"), // crash / watchdog: treat input as hostile
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Image worker timed out and was terminated");
            return new SanitizeResult(SanitizeOutcome.Rejected, null, "Timeout");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _logger.LogError(ex, "Image worker could not run");
            return new SanitizeResult(SanitizeOutcome.Failed, null, "WorkerUnavailable");
        }
        finally
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
                // never started or already exited
            }
        }
    }

    private static SanitizeResult Parse(byte[] output)
    {
        ReadOnlySpan<byte> span = output;
        if (span.Length < 20 || !span[..4].SequenceEqual("RUS1"u8))
        {
            return new SanitizeResult(SanitizeOutcome.Rejected, null, "MalformedWorkerOutput");
        }

        int width = BinaryPrimitives.ReadInt32BigEndian(span[4..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(span[8..]);
        int contentLength = BinaryPrimitives.ReadInt32BigEndian(span[12..]);
        if (contentLength <= 0 || 16 + contentLength + 4 > span.Length)
        {
            return new SanitizeResult(SanitizeOutcome.Rejected, null, "MalformedWorkerOutput");
        }

        byte[] content = span.Slice(16, contentLength).ToArray();
        int thumbLength = BinaryPrimitives.ReadInt32BigEndian(span[(16 + contentLength)..]);
        int thumbOffset = 20 + contentLength;
        if (thumbLength <= 0 || thumbOffset + thumbLength != span.Length)
        {
            return new SanitizeResult(SanitizeOutcome.Rejected, null, "MalformedWorkerOutput");
        }

        byte[] thumb = span.Slice(thumbOffset, thumbLength).ToArray();

        // Verify the worker really produced JPEGs (defence against a compromised worker).
        if (ImageInspector.DetectFormat(content) != ImageFormatKind.Jpeg || ImageInspector.DetectFormat(thumb) != ImageFormatKind.Jpeg || width <= 0 || height <= 0)
        {
            return new SanitizeResult(SanitizeOutcome.Rejected, null, "MalformedWorkerOutput");
        }

        return new SanitizeResult(SanitizeOutcome.Success, new SanitizedImage(content, thumb, width, height), null);
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int max, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > max)
            {
                throw new IOException("Worker output exceeded the limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Finds the dotnet host that runs this process (framework-dependent deployment).</summary>
    internal static string LocateDotnetHost()
    {
        string exe = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } hostPath && File.Exists(hostPath))
        {
            return hostPath;
        }

        // <root>/shared/Microsoft.NETCore.App/<version>/ -> <root>/dotnet
        string runtimeDir = RuntimeEnvironment.GetRuntimeDirectory();
        string candidate = Path.GetFullPath(Path.Combine(runtimeDir, "..", "..", "..", exe));
        if (File.Exists(candidate))
        {
            return candidate;
        }

        if (Environment.ProcessPath is { } processPath && Path.GetFileName(processPath).Equals(exe, StringComparison.OrdinalIgnoreCase))
        {
            return processPath;
        }

        return exe;
    }

    public void Dispose() => _concurrency.Dispose();
}
