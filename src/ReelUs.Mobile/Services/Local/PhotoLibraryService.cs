using Microsoft.Extensions.Logging;
using ReelUs.Core.Imaging;
using ReelUs.Core.Interfaces;
using ReelUs.Core.Models;
using ReelUs.Core.Validation;

namespace ReelUs.Mobile.Services.Local;

public sealed class PhotoLibraryService(
    LocalDatabase database,
    AppPaths paths,
    IPhotoProcessor processor,
    SettingsService settings,
    ILogger<PhotoLibraryService> logger)
{
    public event EventHandler? LibraryChanged;

    /// <summary>
    /// Pipeline steps 1-11: bounded read → process off the UI thread → atomic writes → metadata row.
    /// Files are written before the row; on failure files are removed and the row is never created.
    /// </summary>
    public Task<LocalPhoto> SaveCaptureAsync(Stream capture, PhotoRecipe recipe, CancellationToken cancellationToken) =>
        SavePhotoAsync(capture, recipe, DateTime.Now, settings.DateStamp, null, cancellationToken);

    /// <summary>Imports through the same validated pipeline, into local storage only.</summary>
    public Task<LocalPhoto> SaveImportedAsync(Stream source, PhotoRecipe recipe, DateTime importedAt,
        DateStampOptions dateStamp, int seed, CancellationToken cancellationToken) =>
        SavePhotoAsync(source, recipe, importedAt, dateStamp, seed, cancellationToken);

    private async Task<LocalPhoto> SavePhotoAsync(Stream capture, PhotoRecipe recipe, DateTime takenAt,
        DateStampOptions dateStamp, int? requestedSeed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(recipe);
        if (!recipe.IsValid)
        {
            throw new ArgumentException("Invalid recipe.", nameof(recipe));
        }

        byte[] raw = await AtomicFile.ReadBoundedAsync(capture, ImageLimits.LocalCapture.MaxFileBytes, cancellationToken).ConfigureAwait(false);
        var id = Guid.NewGuid();
        int seed = requestedSeed ?? BitConverter.ToInt32(id.ToByteArray(), 0);

        ProcessedPhoto processed = await Task.Run(
            () => processor.Process(raw, recipe, ImageLimits.LocalCapture, seed, takenAt, dateStamp, cancellationToken),
            cancellationToken).ConfigureAwait(false);

        string photoPath = SafeFileName.Resolve(paths.Processed, SafeFileName.ForPhoto(id));
        string thumbPath = SafeFileName.Resolve(paths.Thumbnails, SafeFileName.ForThumbnail(id));
        string originalPath = SafeFileName.Resolve(paths.Originals, SafeFileName.ForOriginal(id));
        bool keepOriginal = settings.KeepOriginals && ImageInspector.DetectFormat(raw) == ImageFormatKind.Jpeg;

        try
        {
            await AtomicFile.WriteAsync(photoPath, processed.Jpeg, cancellationToken).ConfigureAwait(false);
            await AtomicFile.WriteAsync(thumbPath, processed.Thumbnail, cancellationToken).ConfigureAwait(false);
            if (keepOriginal)
            {
                await AtomicFile.WriteAsync(originalPath, raw, cancellationToken).ConfigureAwait(false);
            }

            var photo = new LocalPhoto
            {
                Id = id.ToString("N"),
                CreatedUtc = DateTime.UtcNow,
                FilmId = recipe.FilmId,
                LensId = recipe.LensId,
                StyleId = recipe.StyleId,
                Intensity = recipe.Intensity,
                Width = processed.Width,
                Height = processed.Height,
                SizeBytes = processed.Jpeg.LongLength,
                HasOriginal = keepOriginal,
            };

            var db = await database.GetAsync().ConfigureAwait(false);
            await db.InsertAsync(photo).ConfigureAwait(false);
            LibraryChanged?.Invoke(this, EventArgs.Empty);
            return photo;
        }
        catch
        {
            AtomicFile.TryDelete(photoPath);
            AtomicFile.TryDelete(thumbPath);
            AtomicFile.TryDelete(originalPath);
            throw;
        }
    }

    public async Task<List<LocalPhoto>> GetAllAsync()
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        return await db.Table<LocalPhoto>().OrderByDescending(p => p.CreatedUtc).ToListAsync().ConfigureAwait(false);
    }

    public async Task<LocalPhoto?> GetAsync(Guid id)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string key = id.ToString("N");
        return await db.Table<LocalPhoto>().Where(p => p.Id == key).FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public async Task<LocalPhoto?> GetLatestAsync()
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        return await db.Table<LocalPhoto>().OrderByDescending(p => p.CreatedUtc).FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public string GetPhotoPath(LocalPhoto photo) => SafeFileName.Resolve(paths.Processed, SafeFileName.ForPhoto(photo.Guid));

    public string GetThumbnailPath(LocalPhoto photo) => SafeFileName.Resolve(paths.Thumbnails, SafeFileName.ForThumbnail(photo.Guid));

    /// <summary>Deletes the photo everywhere locally: album links, covers, row and files.</summary>
    public async Task DeleteAsync(Guid id)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string key = id.ToString("N");
        await db.RunInTransactionAsync(conn =>
        {
            conn.Execute("DELETE FROM album_photos WHERE PhotoId = ?", key);
            conn.Execute("UPDATE albums SET CoverPhotoId = NULL WHERE CoverPhotoId = ?", key);
            conn.Execute("DELETE FROM photos WHERE Id = ?", key);
        }).ConfigureAwait(false);

        AtomicFile.TryDelete(SafeFileName.Resolve(paths.Processed, SafeFileName.ForPhoto(id)));
        AtomicFile.TryDelete(SafeFileName.Resolve(paths.Thumbnails, SafeFileName.ForThumbnail(id)));
        AtomicFile.TryDelete(SafeFileName.Resolve(paths.Originals, SafeFileName.ForOriginal(id)));
        LibraryChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Startup recovery: removes temp leftovers, rows whose files are missing and files without rows.
    /// Only allow-listed names are touched.
    /// </summary>
    public async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var db = await database.GetAsync().ConfigureAwait(false);
            var photos = await db.Table<LocalPhoto>().ToListAsync().ConfigureAwait(false);
            var known = new HashSet<string>(StringComparer.Ordinal);

            foreach (var photo in photos)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Guid.TryParseExact(photo.Id, "N", out _) || !File.Exists(GetPhotoPath(photo)))
                {
                    logger.LogWarning("Removing local photo row with missing file");
                    await db.RunInTransactionAsync(conn =>
                    {
                        conn.Execute("DELETE FROM album_photos WHERE PhotoId = ?", photo.Id);
                        conn.Execute("UPDATE albums SET CoverPhotoId = NULL WHERE CoverPhotoId = ?", photo.Id);
                        conn.Execute("DELETE FROM photos WHERE Id = ?", photo.Id);
                    }).ConfigureAwait(false);
                    continue;
                }

                known.Add(photo.Id);
            }

            foreach (var dir in new[] { paths.Processed, paths.Thumbnails, paths.Originals })
            {
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    string name = Path.GetFileName(file);
                    if (name.EndsWith(AtomicFile.TempSuffix, StringComparison.Ordinal))
                    {
                        AtomicFile.TryDelete(file);
                        continue;
                    }

                    if (!SafeFileName.IsAllowed(name) || !known.Contains(name[..32]))
                    {
                        AtomicFile.TryDelete(file);
                    }
                }
            }

            // Shared-album downloads and export staging are disposable cache.
            foreach (var file in Directory.EnumerateFiles(paths.ExportStaging))
            {
                AtomicFile.TryDelete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SQLite.SQLiteException)
        {
            logger.LogError(ex, "Local library reconciliation failed");
        }
    }
}
