using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Local;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.SharedAlbums;

/// <summary>
/// Una foto del carrete a pantalla completa. En un carrete los disparos no se borran (igual que
/// en la web): solo se pueden guardar en el dispositivo.
/// </summary>
public sealed partial class SharedPhotoViewModel(CarretesClient carretes, ExportService exporter, IDialogService dialogs)
    : ViewModelBase, IQueryAttributable
{
    private Guid _albumId;
    private Guid _photoId;
    private string? _path;

    [ObservableProperty]
    public partial string? ImagePath { get; set; }

    [ObservableProperty]
    public partial string Caption { get; set; } = string.Empty;

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        string? path = query.TryGetValue("path", out var raw) && raw is string s ? Uri.UnescapeDataString(s) : null;
        if (!Routes.TryGetGuid(query, "albumId", out _albumId) || !Routes.TryGetGuid(query, "photoId", out _photoId)
            || !CarretesClient.IsMediaPath(path) || !path!.StartsWith($"albums/{_albumId:D}/photos/", StringComparison.Ordinal))
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        _path = path;
        string by = query.TryGetValue("by", out var b) && b is string name ? Uri.UnescapeDataString(name) : string.Empty;
        Caption = by.Length is > 0 and <= CarreteRules.ProfileNameMax ? $"Disparada por {by}" : string.Empty;

        await RunBusyAsync(async () =>
        {
            var signed = await carretes.SignAsync([_path]);
            if (signed.TryGetValue(_path, out var url))
            {
                ImagePath = await carretes.DownloadAsync(_path, url);
            }

            if (ImagePath is null) ErrorMessage = "No se pudo cargar la foto.";
        });
    }

    [RelayCommand]
    private Task SaveAsync() => RunBusyAsync(async () =>
    {
        if (ImagePath is null) return;
        try
        {
            // Se exporta el archivo tal cual (JPEG de la app o WebP de la web), sin decodificarlo.
            string ext = Path.GetExtension(ImagePath).ToLowerInvariant() is ".webp" or ".png" ? Path.GetExtension(ImagePath).ToLowerInvariant() : ".jpg";
            var r = await exporter.ExportAsync(ImagePath, $"ReelUs_{_photoId:N}{ext}");
            if (r == ExportResult.SavedToDevice) await dialogs.AlertAsync("Guardada", "La foto se ha guardado en Imágenes/ReelUs.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            await dialogs.AlertAsync("Guardar", "No se pudo guardar la foto (puede que ya estuviera guardada).");
        }
    });
}
