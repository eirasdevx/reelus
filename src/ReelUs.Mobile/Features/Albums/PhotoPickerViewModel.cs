using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Features.Gallery;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Local;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.Albums;

/// <summary>
/// Multi-select of local photos. Target is either a local album (albumId) or a shared album
/// (sharedAlbumId) — in the latter case the user explicitly chooses what leaves the device.
/// </summary>
public sealed partial class PhotoPickerViewModel(
    PhotoLibraryService library,
    AlbumService albums,
    CarretesClient carretes,
    IDialogService dialogs) : ViewModelBase, IQueryAttributable
{
    private Guid _localAlbumId;
    private Guid _sharedAlbumId;

    public ObservableCollection<PhotoItem> Photos { get; } = [];

    [ObservableProperty]
    public partial string ActionText { get; set; } = "Añadir";

    [ObservableProperty]
    public partial string Progress { get; set; } = string.Empty;

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        bool local = Routes.TryGetGuid(query, "albumId", out _localAlbumId);
        bool shared = Routes.TryGetGuid(query, "sharedAlbumId", out _sharedAlbumId);
        if (local == shared)
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        ActionText = shared ? "Subir al carrete" : "Añadir al álbum";
        var photos = await library.GetAllAsync();
        Photos.Clear();
        foreach (var p in photos)
        {
            Photos.Add(new PhotoItem(p.Guid, library.GetThumbnailPath(p), ProfileNames.Film(p.FilmId), Toggle));
        }
    }

    private static Task Toggle(PhotoItem item)
    {
        item.IsSelected = !item.IsSelected;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private Task ConfirmAsync() => RunBusyAsync(async () =>
    {
        var selected = Photos.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0)
        {
            await dialogs.AlertAsync("Fotos", "Selecciona al menos una foto.");
            return;
        }

        if (_localAlbumId != Guid.Empty)
        {
            await albums.AddPhotosAsync(_localAlbumId, selected.Select(s => s.Id));
            await Shell.Current.GoToAsync("..");
            return;
        }

        bool confirm = await dialogs.ConfirmAsync("Subir fotos",
            $"Se subirán {selected.Count} foto(s) procesadas, sin ubicación ni metadatos. Cuentan como disparos y la gente del carrete las verá al revelarse.", "Subir");
        if (!confirm) return;

        int ok = 0;
        var failures = new List<string>();
        for (int i = 0; i < selected.Count; i++)
        {
            Progress = $"Subiendo {i + 1} de {selected.Count}…";
            var photo = await library.GetAsync(selected[i].Id);
            if (photo is null) continue;

            // Idempotente: reintentar la misma foto nunca la duplica en el carrete.
            var result = await carretes.UploadPhotoAsync(
                _sharedAlbumId, photo.Guid, library.GetPhotoPath(photo), library.GetThumbnailPath(photo),
                photo.FilmId, new DateTimeOffset(DateTime.SpecifyKind(photo.CreatedUtc, DateTimeKind.Utc)));
            if (result.Ok)
            {
                ok++;
                selected[i].IsSelected = false;
            }
            else
            {
                failures.Add(result.Error ?? "Error desconocido");
            }
        }

        Progress = string.Empty;
        if (failures.Count == 0)
        {
            await Shell.Current.GoToAsync("..");
        }
        else
        {
            await dialogs.AlertAsync("Subida", $"{ok} subida(s) correctas. {failures.Count} fallida(s): {failures[0]}\nTus fotos locales siguen intactas; puedes reintentarlo.");
        }
    });
}
