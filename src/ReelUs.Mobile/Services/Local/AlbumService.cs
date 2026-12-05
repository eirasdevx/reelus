using ReelUs.Core.Validation;

namespace ReelUs.Mobile.Services.Local;

public sealed record LocalAlbumSummary(LocalAlbum Album, int PhotoCount, string? CoverThumbnailPath);

/// <summary>
/// Local, private albums. They are never synchronised to the cloud. Deleting an album removes only
/// the album and its links — never the photos themselves.
/// </summary>
public sealed class AlbumService(LocalDatabase database, PhotoLibraryService library)
{
    public event EventHandler? AlbumsChanged;

    public async Task<List<LocalAlbumSummary>> GetAlbumsAsync()
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        var albums = await db.Table<LocalAlbum>().OrderByDescending(a => a.UpdatedUtc).ToListAsync().ConfigureAwait(false);
        var result = new List<LocalAlbumSummary>(albums.Count);
        foreach (var album in albums)
        {
            int count = await db.Table<LocalAlbumPhoto>().Where(l => l.AlbumId == album.Id).CountAsync().ConfigureAwait(false);
            string? coverId = album.CoverPhotoId;
            if (coverId is null)
            {
                var first = await db.Table<LocalAlbumPhoto>().Where(l => l.AlbumId == album.Id).OrderByDescending(l => l.AddedUtc).FirstOrDefaultAsync().ConfigureAwait(false);
                coverId = first?.PhotoId;
            }

            string? coverPath = null;
            if (coverId is not null && Guid.TryParseExact(coverId, "N", out var coverGuid))
            {
                var photo = await library.GetAsync(coverGuid).ConfigureAwait(false);
                if (photo is not null)
                {
                    coverPath = library.GetThumbnailPath(photo);
                }
            }

            result.Add(new LocalAlbumSummary(album, count, coverPath));
        }

        return result;
    }

    public async Task<LocalAlbum?> GetAsync(Guid id)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string key = id.ToString("N");
        return await db.Table<LocalAlbum>().Where(a => a.Id == key).FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public async Task<LocalAlbum> CreateAsync(string name)
    {
        string normalized = TextRules.NormalizeName(name, TextRules.AlbumNameMaxLength)
            ?? throw new ArgumentException("Nombre de álbum no válido.", nameof(name));
        var now = DateTime.UtcNow;
        var album = new LocalAlbum { Id = Guid.NewGuid().ToString("N"), Name = normalized, CreatedUtc = now, UpdatedUtc = now };
        var db = await database.GetAsync().ConfigureAwait(false);
        await db.InsertAsync(album).ConfigureAwait(false);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
        return album;
    }

    public async Task RenameAsync(Guid id, string name)
    {
        string normalized = TextRules.NormalizeName(name, TextRules.AlbumNameMaxLength)
            ?? throw new ArgumentException("Nombre de álbum no válido.", nameof(name));
        var db = await database.GetAsync().ConfigureAwait(false);
        await db.ExecuteAsync("UPDATE albums SET Name = ?, UpdatedUtc = ? WHERE Id = ?", normalized, DateTime.UtcNow.Ticks, id.ToString("N")).ConfigureAwait(false);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task SetCoverAsync(Guid albumId, Guid photoId)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string album = albumId.ToString("N"), photo = photoId.ToString("N");
        bool inAlbum = await db.Table<LocalAlbumPhoto>().Where(l => l.AlbumId == album && l.PhotoId == photo).CountAsync().ConfigureAwait(false) > 0;
        if (!inAlbum)
        {
            throw new InvalidOperationException("La foto no pertenece al álbum.");
        }

        await db.ExecuteAsync("UPDATE albums SET CoverPhotoId = ?, UpdatedUtc = ? WHERE Id = ?", photo, DateTime.UtcNow.Ticks, album).ConfigureAwait(false);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<int> AddPhotosAsync(Guid albumId, IEnumerable<Guid> photoIds)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string album = albumId.ToString("N");
        int added = 0;
        var now = DateTime.UtcNow;
        await db.RunInTransactionAsync(conn =>
        {
            foreach (var id in photoIds.Distinct())
            {
                string photo = id.ToString("N");
                bool photoExists = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM photos WHERE Id = ?", photo) > 0;
                bool linked = conn.ExecuteScalar<int>("SELECT COUNT(*) FROM album_photos WHERE AlbumId = ? AND PhotoId = ?", album, photo) > 0;
                if (photoExists && !linked)
                {
                    conn.Insert(new LocalAlbumPhoto { AlbumId = album, PhotoId = photo, AddedUtc = now });
                    added++;
                }
            }

            conn.Execute("UPDATE albums SET UpdatedUtc = ? WHERE Id = ?", now.Ticks, album);
        }).ConfigureAwait(false);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
        return added;
    }

    public async Task RemovePhotoAsync(Guid albumId, Guid photoId)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string album = albumId.ToString("N"), photo = photoId.ToString("N");
        await db.RunInTransactionAsync(conn =>
        {
            conn.Execute("DELETE FROM album_photos WHERE AlbumId = ? AND PhotoId = ?", album, photo);
            conn.Execute("UPDATE albums SET CoverPhotoId = NULL WHERE Id = ? AND CoverPhotoId = ?", album, photo);
        }).ConfigureAwait(false);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes the album and its links. Photos remain in the gallery.</summary>
    public async Task DeleteAsync(Guid albumId)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string album = albumId.ToString("N");
        await db.RunInTransactionAsync(conn =>
        {
            conn.Execute("DELETE FROM album_photos WHERE AlbumId = ?", album);
            conn.Execute("DELETE FROM albums WHERE Id = ?", album);
        }).ConfigureAwait(false);
        AlbumsChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<List<LocalPhoto>> GetPhotosAsync(Guid albumId)
    {
        var db = await database.GetAsync().ConfigureAwait(false);
        string album = albumId.ToString("N");
        return await db.QueryAsync<LocalPhoto>(
            "SELECT p.* FROM photos p INNER JOIN album_photos l ON l.PhotoId = p.Id WHERE l.AlbumId = ? ORDER BY l.AddedUtc DESC",
            album).ConfigureAwait(false);
    }
}
