using ReelUs.Core.Validation;
using SQLite;

namespace ReelUs.Mobile.Services.Local;

/// <summary>
/// All app files live in the private app sandbox. Directories are fixed; file names are
/// generated from GUIDs and validated by <see cref="SafeFileName"/> before use.
/// </summary>
public sealed class AppPaths
{
    public AppPaths()
    {
        Root = Path.Combine(FileSystem.AppDataDirectory, "library");
        Processed = Path.Combine(Root, "processed");
        Originals = Path.Combine(Root, "originals");
        Thumbnails = Path.Combine(Root, "thumbnails");
        Cache = Path.Combine(FileSystem.CacheDirectory, "reelus");
        SharedCache = Path.Combine(Cache, "shared");
        ExportStaging = Path.Combine(Cache, "export");
        Database = Path.Combine(FileSystem.AppDataDirectory, "reelus.db3");

        foreach (var dir in new[] { Root, Processed, Originals, Thumbnails, Cache, SharedCache, ExportStaging })
        {
            Directory.CreateDirectory(dir);
        }
    }

    public string Root { get; }
    public string Processed { get; }
    public string Originals { get; }
    public string Thumbnails { get; }
    public string Cache { get; }
    public string SharedCache { get; }
    public string ExportStaging { get; }
    public string Database { get; }
}

[Table("photos")]
public sealed class LocalPhoto
{
    [PrimaryKey]
    public string Id { get; set; } = string.Empty; // Guid "N"

    [Indexed]
    public DateTime CreatedUtc { get; set; }

    public string FilmId { get; set; } = string.Empty;
    public string LensId { get; set; } = string.Empty;
    public string StyleId { get; set; } = string.Empty;
    public float Intensity { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public long SizeBytes { get; set; }
    public bool HasOriginal { get; set; }

    [Ignore]
    public Guid Guid => Guid.ParseExact(Id, "N");
}

[Table("albums")]
public sealed class LocalAlbum
{
    [PrimaryKey]
    public string Id { get; set; } = string.Empty;

    [MaxLength(TextRules.AlbumNameMaxLength)]
    public string Name { get; set; } = string.Empty;

    public string? CoverPhotoId { get; set; }

    [Indexed]
    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }
}

[Table("album_photos")]
public sealed class LocalAlbumPhoto
{
    [PrimaryKey, AutoIncrement]
    public int Key { get; set; }

    [Indexed(Name = "UX_album_photo", Order = 1, Unique = true)]
    public string AlbumId { get; set; } = string.Empty;

    [Indexed(Name = "UX_album_photo", Order = 2, Unique = true)]
    public string PhotoId { get; set; } = string.Empty;

    public DateTime AddedUtc { get; set; }
}

/// <summary>SQLite metadata store. Never stores image bytes nor tokens.</summary>
public sealed class LocalDatabase(AppPaths paths)
{
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private SQLiteAsyncConnection? _connection;

    public async Task<SQLiteAsyncConnection> GetAsync()
    {
        if (_connection is not null)
        {
            return _connection;
        }

        await _initLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_connection is null)
            {
                var connection = new SQLiteAsyncConnection(
                    paths.Database,
                    SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex);
                await connection.EnableWriteAheadLoggingAsync().ConfigureAwait(false);
                await connection.CreateTableAsync<LocalPhoto>().ConfigureAwait(false);
                await connection.CreateTableAsync<LocalAlbum>().ConfigureAwait(false);
                await connection.CreateTableAsync<LocalAlbumPhoto>().ConfigureAwait(false);
                _connection = connection;
            }

            return _connection;
        }
        finally
        {
            _initLock.Release();
        }
    }
}

/// <summary>Write-to-temp + flush + rename so a crash never leaves a half-written final file.</summary>
public static class AtomicFile
{
    public const string TempSuffix = ".tmp";

    public static async Task WriteAsync(string finalPath, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        string tempPath = finalPath + TempSuffix;
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort: reconciliation removes leftovers on next start.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Reads at most <paramref name="maxBytes"/>; throws if the stream is larger.</summary>
    public static async Task<byte[]> ReadBoundedAsync(Stream source, long maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException("The file exceeds the maximum allowed size.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
