namespace ReelUs.Mobile.Services.Local;

public enum ExportResult
{
    SavedToDevice,
    SharedViaSystem,
}

/// <summary>
/// Exports the processed photo (never the original, never metadata) out of the private sandbox.
/// Android 10+: MediaStore "Pictures/ReelUs" (no storage permission required).
/// Windows: the user's Pictures\ReelUs folder.
/// Other platforms: the OS share sheet, where the user may choose "Save image".
/// </summary>
public sealed class ExportService
{
    public async Task<ExportResult> ExportAsync(string sourcePath, string displayName)
    {
#if ANDROID
        await Task.Run(() => ExportAndroid(sourcePath, displayName)).ConfigureAwait(false);
        return ExportResult.SavedToDevice;
#elif WINDOWS
        string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ReelUs");
        Directory.CreateDirectory(folder);
        File.Copy(sourcePath, Path.Combine(folder, displayName), overwrite: false);
        await Task.CompletedTask.ConfigureAwait(false);
        return ExportResult.SavedToDevice;
#else
        await ShareAsync(sourcePath, "ReelUs").ConfigureAwait(false);
        return ExportResult.SharedViaSystem;
#endif
    }

    /// <summary>Los bytes se exportan tal cual (las fotos de la web son WebP): nunca se decodifican aquí.</summary>
    internal static string MimeFor(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".webp" => "image/webp",
        ".png" => "image/png",
        _ => "image/jpeg",
    };

    public static Task ShareAsync(string path, string title) =>
        MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareFileRequest
        {
            Title = title,
            File = new ShareFile(path, MimeFor(path)),
        }));

#if ANDROID
    private static void ExportAndroid(string sourcePath, string displayName)
    {
        var resolver = Android.App.Application.Context.ContentResolver
            ?? throw new InvalidOperationException("Content resolver unavailable.");
        var values = new Android.Content.ContentValues();
        values.Put(Android.Provider.MediaStore.IMediaColumns.DisplayName, displayName);
        values.Put(Android.Provider.MediaStore.IMediaColumns.MimeType, MimeFor(sourcePath));
        values.Put(Android.Provider.MediaStore.IMediaColumns.RelativePath, "Pictures/ReelUs");
        values.Put(Android.Provider.MediaStore.IMediaColumns.IsPending, 1);

        var collection = Android.Provider.MediaStore.Images.Media.GetContentUri(Android.Provider.MediaStore.VolumeExternalPrimary)
            ?? throw new InvalidOperationException("MediaStore unavailable.");
        var uri = resolver.Insert(collection, values) ?? throw new InvalidOperationException("Export failed.");
        try
        {
            using (var output = resolver.OpenOutputStream(uri) ?? throw new InvalidOperationException("Export failed."))
            using (var input = File.OpenRead(sourcePath))
            {
                input.CopyTo(output);
            }

            values.Clear();
            values.Put(Android.Provider.MediaStore.IMediaColumns.IsPending, 0);
            resolver.Update(uri, values, null, null);
        }
        catch
        {
            resolver.Delete(uri, null, null);
            throw;
        }
    }
#endif
}
