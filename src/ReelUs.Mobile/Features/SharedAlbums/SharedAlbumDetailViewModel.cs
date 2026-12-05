using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.SharedAlbums;

public sealed partial class SharedPhotoItem(PhotoRow photo, int frame, string uploader, bool isMine, Func<SharedPhotoItem, Task> onTap) : ObservableObject
{
    public Guid Id { get; } = photo.Id;
    public string StoragePath { get; } = photo.StoragePath;
    public string Uploader { get; } = uploader;
    public bool IsMine { get; } = isMine;

    /// <summary>Número de fotograma: orden de llegada al servidor, como en la tira de la web.</summary>
    public string Frame { get; } = frame.ToString("00", System.Globalization.CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocked))]
    public partial string? ThumbnailPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocked))]
    public partial bool Loaded { get; set; }

    /// <summary>Ya se preguntó y la RLS no deja verla (aún no revelado): se pinta el dorso.</summary>
    public bool IsLocked => Loaded && ThumbnailPath is null;

    [RelayCommand]
    private Task Tap() => onTap(this);
}

public sealed partial class SharedAlbumDetailViewModel(CarretesClient carretes, IDialogService dialogs) : ViewModelBase, IQueryAttributable
{
    private const int PageSize = 40;
    private Guid _albumId;
    private AlbumRow? _album;

    public ObservableCollection<SharedPhotoItem> Photos { get; } = [];

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Subtitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Badge { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RevealText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Remaining { get; set; } = string.Empty;

    [ObservableProperty]
    public partial double Progress { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReveal), nameof(CanManage), nameof(CanShoot))]
    public partial bool IsOwner { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReveal), nameof(CanManage), nameof(CanShoot), nameof(IsAlive))]
    public partial bool IsDeleted { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanReveal))]
    public partial bool IsRevealed { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanShoot))]
    public partial bool IsSpent { get; set; }

    [ObservableProperty]
    public partial bool HasMore { get; set; }

    public bool IsAlive => !IsDeleted;
    public bool CanReveal => IsOwner && !IsDeleted && !IsRevealed;
    public bool CanManage => IsOwner && !IsDeleted;
    public bool CanShoot => !IsDeleted && !IsSpent;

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
    public Task LoadAsync() => RunBusyAsync(async () =>
    {
        if (_albumId == Guid.Empty) return;
        var album = await carretes.GetAlbumAsync(_albumId);
        if (!album.Ok || album.Value is null)
        {
            ErrorMessage = album.Error;
            if (album.Status is System.Net.HttpStatusCode.NotFound)
            {
                await dialogs.AlertAsync("Carrete", album.Error ?? "Este carrete ya no está disponible para ti.");
                await Shell.Current.GoToAsync("..");
            }

            return;
        }

        Apply(album.Value);
        Photos.Clear();
        if (!IsDeleted)
        {
            await LoadPageAsync(0);
        }
    });

    [RelayCommand]
    private Task MoreAsync() => RunBusyAsync(() => LoadPageAsync(Photos.Count));

    private void Apply(AlbumRow a)
    {
        _album = a;
        var item = new SharedAlbumItem(a, carretes.MyId, _ => Task.CompletedTask);
        Name = a.Name;
        Code = a.Code;
        IsOwner = a.OwnerId == carretes.MyId;
        IsDeleted = item.IsDeleted;
        IsRevealed = item.IsRevealed;
        IsSpent = item.IsSpent;
        Badge = item.Badge;
        RevealText = item.RevealText;
        Remaining = item.Remaining;
        Progress = item.Progress;
        Subtitle = $"De {a.OwnerName ?? "—"} · {item.Meta}";
    }

    private async Task LoadPageAsync(int offset)
    {
        var page = await carretes.GetPhotosAsync(_albumId, offset, PageSize);
        if (!page.Ok || page.Value is null)
        {
            ErrorMessage = page.Error;
            return;
        }

        var names = (_album?.Members ?? []).ToDictionary(m => m.Uid, m => m.Name);
        var added = new List<SharedPhotoItem>();
        int frame = offset;
        foreach (var p in page.Value)
        {
            var item = new SharedPhotoItem(p, ++frame, names.GetValueOrDefault(p.UserId, "—"), p.UserId == carretes.MyId, OpenPhotoAsync);
            Photos.Add(item);
            added.Add(item);
        }

        HasMore = page.Value.Count == PageSize;
        _ = LoadThumbnailsAsync(added);
    }

    /// <summary>
    /// Se firman miniatura y foto de golpe. Lo que la RLS no deja ver (fotos ajenas antes del
    /// revelado) simplemente no vuelve firmado y se queda boca abajo.
    /// </summary>
    private async Task LoadThumbnailsAsync(IReadOnlyList<SharedPhotoItem> items)
    {
        var wanted = items.SelectMany(i => new[] { CarretesClient.ThumbPathFor(i.StoragePath), i.StoragePath }).ToList();
        var signed = new Dictionary<string, Uri>(StringComparer.Ordinal);
        foreach (var chunk in wanted.Chunk(100))
        {
            foreach (var pair in await carretes.SignAsync(chunk))
            {
                signed[pair.Key] = pair.Value;
            }
        }

        foreach (var item in items)
        {
            string? local = null;
            string thumb = CarretesClient.ThumbPathFor(item.StoragePath);
            if (signed.TryGetValue(thumb, out var thumbUrl))
            {
                local = await carretes.DownloadAsync(thumb, thumbUrl);
            }

            if (local is null && signed.TryGetValue(item.StoragePath, out var fullUrl))
            {
                local = await carretes.DownloadAsync(item.StoragePath, fullUrl);
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                item.ThumbnailPath = local;
                item.Loaded = true;
            });
        }
    }

    [RelayCommand]
    private Task AddPhotosAsync() => Shell.Current.GoToAsync($"{Routes.PhotoPicker}?sharedAlbumId={_albumId:D}");

    [RelayCommand]
    private Task PeopleAsync() => Shell.Current.GoToAsync($"{Routes.SharedMembers}?id={_albumId:D}");

    /// <summary>El código es lo que se pasa para entrar; vale igual en la web y en la app.</summary>
    [RelayCommand]
    private Task ShareCodeAsync() => MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareTextRequest
    {
        Title = "Carrete compartido",
        Text = $"Únete a mi carrete «{Name}». Código: {Code}\nEntra con ese código desde la app ReelUs o desde la web.",
    }));

    [RelayCommand]
    private async Task RevealAsync()
    {
        bool ok = await dialogs.ConfirmAsync("Revelar ahora",
            "Todo el mundo podrá ver las fotos ya, sin esperar a la fecha ni a quien falte. No se puede deshacer.", "Revelar");
        if (!ok) return;
        var result = await carretes.RevealAlbumAsync(_albumId);
        if (result.Ok) await LoadAsync();
        else await dialogs.AlertAsync("Revelar", result.Error ?? "No se pudo revelar.");
    }

    [RelayCommand]
    private async Task RenameAsync()
    {
        string? name = await dialogs.PromptAsync("Renombrar carrete", "Nuevo nombre", Name, CarreteRules.NameMax);
        if (string.IsNullOrWhiteSpace(name)) return;
        var result = await carretes.RenameAlbumAsync(_albumId, name);
        if (result.Ok) await LoadAsync();
        else await dialogs.AlertAsync("Carrete", result.Error ?? "No se pudo renombrar.");
    }

    [RelayCommand]
    private Task DeleteAsync() => RunBusyAsync(async () =>
    {
        if (_album is null) return;
        bool ok = await dialogs.ConfirmAsync("Eliminar carrete",
            "Se borran todas las fotos del carrete para todo el mundo, en la app y en la web. Las fotos de tu galería no se tocan.", "Eliminar");
        if (!ok) return;
        var result = await carretes.DeleteAlbumAsync(_album);
        if (result.Ok) await Shell.Current.GoToAsync("..");
        else await dialogs.AlertAsync("Eliminar", (result.Error ?? "No se pudo eliminar.") + " Puedes reintentarlo.");
    });

    /// <summary>Quitar de la lista un carrete ya eliminado (forget_album).</summary>
    [RelayCommand]
    private async Task ForgetAsync()
    {
        var result = await carretes.ForgetAlbumAsync(_albumId);
        if (result.Ok) await Shell.Current.GoToAsync("..");
        else await dialogs.AlertAsync("Carrete", result.Error ?? "No se pudo quitar.");
    }

    private async Task OpenPhotoAsync(SharedPhotoItem item)
    {
        if (!item.Loaded) return;
        if (item.ThumbnailPath is null)
        {
            await dialogs.AlertAsync("Por revelar", "Esta foto se verá cuando se revele el carrete.");
            return;
        }

        await Shell.Current.GoToAsync(
            $"{Routes.SharedPhoto}?albumId={_albumId:D}&photoId={item.Id:D}&path={Uri.EscapeDataString(item.StoragePath)}&by={Uri.EscapeDataString(item.Uploader)}");
    }
}
