using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Local;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.Gallery;

public sealed partial class PhotoDetailViewModel(
    PhotoLibraryService library,
    AlbumService albums,
    ExportService exporter,
    AuthService auth,
    CarretesClient carretes,
    IDialogService dialogs) : ViewModelBase, IQueryAttributable
{
    private LocalPhoto? _photo;

    [ObservableProperty]
    public partial string? ImagePath { get; set; }

    [ObservableProperty]
    public partial string Details { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Taken { get; set; } = string.Empty;

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!Routes.TryGetGuid(query, "id", out var id))
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        _photo = await library.GetAsync(id);
        if (_photo is null)
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        ImagePath = library.GetPhotoPath(_photo);
        Taken = _photo.CreatedUtc.ToLocalTime().ToString("f", CultureInfo.CurrentCulture);
        Details = $"{ProfileNames.Film(_photo.FilmId)} · {ProfileNames.Lens(_photo.LensId)} · {ProfileNames.Style(_photo.StyleId)}\n"
            + $"Intensidad {Math.Round(_photo.Intensity * 100)} % · {_photo.Width}×{_photo.Height}"
            + (_photo.HasOriginal ? " · Original conservado" : string.Empty);
    }

    [RelayCommand]
    private Task ShareAsync() => RunBusyAsync(async () =>
    {
        if (_photo is null) return;
        await ExportService.ShareAsync(library.GetPhotoPath(_photo), "ReelUs");
    });

    [RelayCommand]
    private Task ExportAsync() => RunBusyAsync(async () =>
    {
        if (_photo is null) return;
        try
        {
            var result = await exporter.ExportAsync(library.GetPhotoPath(_photo), $"ReelUs_{_photo.Id}.jpg");
            if (result == ExportResult.SavedToDevice)
            {
                await dialogs.AlertAsync("Exportada", "La foto se ha guardado en Imágenes/ReelUs.");
            }
        }
        catch (IOException)
        {
            await dialogs.AlertAsync("Exportar", "Esta foto ya se había exportado o no hay espacio disponible.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException)
        {
            await dialogs.AlertAsync("Exportar", "No se pudo exportar la foto.");
        }
    });

    [RelayCommand]
    private async Task DeleteAsync()
    {
        if (_photo is null) return;
        bool confirmed = await dialogs.ConfirmAsync(
            "Eliminar foto",
            "Se eliminará de este dispositivo y de todos tus álbumes locales. Las copias ya compartidas no se ven afectadas.",
            "Eliminar");
        if (!confirmed) return;

        await library.DeleteAsync(_photo.Guid);
        await Shell.Current.GoToAsync("..");
    }

    [RelayCommand]
    private Task AddToAlbumAsync() => RunBusyAsync(async () =>
    {
        if (_photo is null) return;
        var list = await albums.GetAlbumsAsync();
        const string newAlbum = "＋ Nuevo álbum";
        var options = list.Select(a => a.Album.Name).Append(newAlbum).ToArray();
        string? choice = await dialogs.ChooseAsync("Añadir a álbum", options);
        if (choice is null) return;

        LocalAlbum? target;
        if (choice == newAlbum)
        {
            string? name = await dialogs.PromptAsync("Nuevo álbum", "Nombre del álbum");
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                target = await albums.CreateAsync(name);
            }
            catch (ArgumentException)
            {
                await dialogs.AlertAsync("Álbum", "Nombre no válido (1-60 caracteres).");
                return;
            }
        }
        else
        {
            int index = Array.IndexOf(options, choice);
            target = index >= 0 && index < list.Count ? list[index].Album : null;
        }

        if (target is not null)
        {
            await albums.AddPhotosAsync(Guid.ParseExact(target.Id, "N"), [_photo.Guid]);
            await dialogs.AlertAsync("Álbum", $"Añadida a «{target.Name}».");
        }
    });

    /// <summary>Decisión explícita, foto a foto: nunca se sube nada automáticamente.</summary>
    [RelayCommand]
    private Task ShareToAlbumAsync() => RunBusyAsync(async () =>
    {
        if (_photo is null) return;
        if (!auth.IsSignedIn)
        {
            await dialogs.AlertAsync("Carretes compartidos", "Inicia sesión en Perfil para compartir con tu gente.");
            return;
        }

        var albumsResult = await carretes.ListAlbumsAsync(0, 50);
        if (!albumsResult.Ok || albumsResult.Value is null)
        {
            await dialogs.AlertAsync("Carretes compartidos", albumsResult.Error ?? "No disponible.");
            return;
        }

        // Solo carretes vivos donde aún te quedan disparos; el servidor vuelve a comprobarlo todo.
        var open = albumsResult.Value
            .Where(a => !a.IsDeleted && a.CountFor(carretes.MyId) < a.PhotoLimit)
            .ToList();
        if (open.Count == 0)
        {
            await dialogs.AlertAsync("Carretes compartidos", "No tienes ningún carrete con disparos libres.");
            return;
        }

        var names = open.Select(a => $"{a.Name} · #{a.Code}").ToArray();
        string? choice = await dialogs.ChooseAsync("Subir a…", names);
        int index = choice is null ? -1 : Array.IndexOf(names, choice);
        if (index < 0) return;

        var album = open[index];
        bool confirm = await dialogs.ConfirmAsync("Subir al carrete",
            $"La versión procesada (sin ubicación ni metadatos) cuenta como un disparo en «{album.Name}» y la verá su gente al revelarse.", "Subir");
        if (!confirm) return;

        var upload = await carretes.UploadPhotoAsync(
            album.Id, _photo.Guid, library.GetPhotoPath(_photo), library.GetThumbnailPath(_photo),
            _photo.FilmId, new DateTimeOffset(DateTime.SpecifyKind(_photo.CreatedUtc, DateTimeKind.Utc)));
        await dialogs.AlertAsync("Carrete", upload.Ok
            ? (upload.Value!.Duplicate ? "Esta foto ya estaba en el carrete." : "Foto subida al carrete.")
            : upload.Error ?? "No se pudo subir. Tu foto local sigue intacta.");
    });
}
