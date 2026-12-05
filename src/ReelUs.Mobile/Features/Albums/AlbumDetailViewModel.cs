using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Features.Gallery;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Local;

namespace ReelUs.Mobile.Features.Albums;

public sealed partial class AlbumDetailViewModel(AlbumService albums, PhotoLibraryService library, IDialogService dialogs)
    : ViewModelBase, IQueryAttributable
{
    private Guid _albumId;

    public ObservableCollection<PhotoItem> Photos { get; } = [];

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!Routes.TryGetGuid(query, "id", out _albumId))
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        await LoadAsync();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_albumId == Guid.Empty) return;
        var album = await albums.GetAsync(_albumId);
        if (album is null)
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        Name = album.Name;
        var photos = await albums.GetPhotosAsync(_albumId);
        Photos.Clear();
        foreach (var p in photos)
        {
            Photos.Add(new PhotoItem(p.Guid, library.GetThumbnailPath(p), ProfileNames.Film(p.FilmId), OnPhotoTappedAsync));
        }
    }

    [RelayCommand]
    private Task AddPhotosAsync() => Shell.Current.GoToAsync($"{Routes.PhotoPicker}?albumId={_albumId:D}");

    [RelayCommand]
    private async Task RenameAsync()
    {
        string? name = await dialogs.PromptAsync("Renombrar álbum", "Nuevo nombre", Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        try
        {
            await albums.RenameAsync(_albumId, name);
            Name = name.Trim();
        }
        catch (ArgumentException)
        {
            await dialogs.AlertAsync("Álbum", "Nombre no válido (1-60 caracteres).");
        }
    }

    [RelayCommand]
    private async Task DeleteAsync()
    {
        bool ok = await dialogs.ConfirmAsync("Eliminar álbum",
            "Se eliminará el álbum. Tus fotos seguirán en la galería.", "Eliminar");
        if (!ok) return;
        await albums.DeleteAsync(_albumId);
        await Shell.Current.GoToAsync("..");
    }

    private async Task OnPhotoTappedAsync(PhotoItem item)
    {
        const string view = "Ver foto", cover = "Usar como portada", remove = "Quitar del álbum";
        string? choice = await dialogs.ChooseAsync("Foto", view, cover, remove);
        switch (choice)
        {
            case view:
                await Shell.Current.GoToAsync($"{Routes.PhotoDetail}?id={item.Id:D}");
                break;
            case cover:
                await albums.SetCoverAsync(_albumId, item.Id);
                break;
            case remove:
                await albums.RemovePhotoAsync(_albumId, item.Id);
                Photos.Remove(item);
                break;
        }
    }
}
