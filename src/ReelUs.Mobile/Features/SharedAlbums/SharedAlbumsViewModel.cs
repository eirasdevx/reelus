using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.SharedAlbums;

/// <summary>Estado de un carrete, con los mismos rótulos que la web.</summary>
public enum CarreteState
{
    Loaded,
    Waiting,
    Revealed,
    Deleted,
}

public sealed partial class SharedAlbumItem(AlbumRow album, Guid me, Func<SharedAlbumItem, Task> onTap)
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    public Guid Id { get; } = album.Id;
    public string Name { get; } = album.Name;
    public string Code { get; } = $"#{album.Code}";
    public CarreteState State { get; } = StateOf(album, DateTimeOffset.UtcNow);

    public string Badge => State switch
    {
        CarreteState.Deleted => "ELIMINADO",
        CarreteState.Revealed => "REVELADO",
        CarreteState.Waiting => "ESPERANDO",
        _ => "EN EL BOTE",
    };

    public bool IsRevealed => State == CarreteState.Revealed;
    public bool IsWaiting => State == CarreteState.Waiting;
    public bool IsDeleted => State == CarreteState.Deleted;
    public bool IsLoaded => State == CarreteState.Loaded;
    public bool IsAlive => State != CarreteState.Deleted;

    public string Meta { get; } =
        $"{(album.Members?.Count ?? 0)} {((album.Members?.Count ?? 0) == 1 ? "persona" : "personas")} · {album.PhotoTotal ?? 0} disparos · {CarreteRules.FilmName(album.Film)}";

    public int Mine { get; } = album.CountFor(me);
    public int Limit { get; } = album.PhotoLimit;
    public double Progress => Limit > 0 ? Math.Min(1, (double)Mine / Limit) : 0;
    public bool IsSpent => Mine >= Limit;
    public string Remaining => IsSpent ? "GASTADO" : $"{Limit - Mine} DISPAROS";

    public string RevealText { get; } = album.IsDeleted
        ? "Quien lo creó lo eliminó. Ya no se puede entrar."
        : DateTimeOffset.UtcNow < album.RevealAt
            ? $"Se revela el {album.RevealAt.ToLocalTime().ToString("d 'de' MMMM, HH:mm", Es)}"
            : album.IsRevealed(DateTimeOffset.UtcNow)
                ? "Ya se puede ver"
                : $"Falta que {Names(album.MissingMembers())} dispare{(album.MissingMembers().Count == 1 ? string.Empty : "n")}";

    public static CarreteState StateOf(AlbumRow album, DateTimeOffset now) =>
        album.IsDeleted ? CarreteState.Deleted
        : album.IsRevealed(now) ? CarreteState.Revealed
        : album.DatePassed(now) ? CarreteState.Waiting
        : CarreteState.Loaded;

    public static string Names(IReadOnlyList<MemberRow> members) => members.Count switch
    {
        0 => string.Empty,
        1 => members[0].Name,
        _ => string.Join(", ", members.Take(members.Count - 1).Select(m => m.Name)) + " y " + members[^1].Name,
    };

    [RelayCommand]
    private Task Tap() => onTap(this);
}

public sealed partial class SharedAlbumsViewModel(CarretesClient carretes, AuthService auth, IDialogService dialogs) : ViewModelBase
{
    private const int PageSize = 20;
    private bool _purged;

    public ObservableCollection<SharedAlbumItem> Albums { get; } = [];

    [ObservableProperty]
    public partial bool IsOffline { get; set; }

    [ObservableProperty]
    public partial bool HasMore { get; set; }

    [ObservableProperty]
    public partial string Greeting { get; set; } = "Tus carretes";

    [RelayCommand]
    public Task LoadAsync() => RunBusyAsync(async () =>
    {
        if (!auth.IsSignedIn)
        {
            await Shell.Current.GoToAsync(Routes.Login);
            return;
        }

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            IsOffline = true;
            return;
        }

        IsOffline = false;
        if (!await EnsureProfileAsync()) return;

        // Las lápidas caducadas se limpian una vez por sesión, como en la web (sin cron).
        if (!_purged)
        {
            _purged = true;
            _ = carretes.PurgeDeletedAlbumsAsync();
        }

        var result = await carretes.ListAlbumsAsync(0, PageSize);
        IsOffline = !result.Ok && result.Status is null;
        if (!result.Ok || result.Value is null)
        {
            ErrorMessage = result.Error;
            return;
        }

        Albums.Clear();
        foreach (var album in result.Value)
        {
            Albums.Add(new SharedAlbumItem(album, carretes.MyId, OpenAsync));
        }

        HasMore = result.Value.Count == PageSize;
    });

    [RelayCommand]
    private Task MoreAsync() => RunBusyAsync(async () =>
    {
        var result = await carretes.ListAlbumsAsync(Albums.Count, PageSize);
        if (!result.Ok || result.Value is null)
        {
            ErrorMessage = result.Error;
            return;
        }

        // Un carrete nuevo entra POR ARRIBA y desplaza la página: se descartan repetidos por id.
        var known = Albums.Select(a => a.Id).ToHashSet();
        foreach (var album in result.Value.Where(a => !known.Contains(a.Id)))
        {
            Albums.Add(new SharedAlbumItem(album, carretes.MyId, OpenAsync));
        }

        HasMore = result.Value.Count == PageSize;
    });

    [RelayCommand]
    private static Task CreateAsync() => Shell.Current.GoToAsync(Routes.SharedAlbumCreate);

    [RelayCommand]
    private async Task JoinAsync()
    {
        string? code = await dialogs.PromptAsync("Unirme a un carrete", "Escribe el código de 6 que te han pasado", maxLength: 8);
        if (string.IsNullOrWhiteSpace(code)) return;

        var result = await carretes.JoinAlbumAsync(code);
        if (!result.Ok)
        {
            await dialogs.AlertAsync("Unirme", result.Error ?? "No se pudo entrar en el carrete.");
            return;
        }

        await LoadAsync();
        await Shell.Current.GoToAsync($"{Routes.SharedAlbumDetail}?id={result.Value:D}");
    }

    /// <summary>Sin nombre no se puede aparecer en un carrete: se pide una vez, como en la web.</summary>
    private async Task<bool> EnsureProfileAsync()
    {
        var profile = await carretes.EnsureProfileAsync();
        if (!profile.Ok)
        {
            ErrorMessage = profile.Error;
            return false;
        }

        if (profile.Value is { } existing)
        {
            Greeting = $"Hola, {existing.Name}";
            return true;
        }

        string? name = await dialogs.PromptAsync("¿Cómo te llamas?", "Es el nombre que verá la gente de tus carretes", maxLength: CarreteRules.ProfileNameMax);
        if (string.IsNullOrWhiteSpace(name)) return false;

        var saved = await carretes.SaveProfileAsync(name);
        if (!saved.Ok)
        {
            ErrorMessage = saved.Error;
            return false;
        }

        Greeting = $"Hola, {saved.Value!.Name}";
        return true;
    }

    private static Task OpenAsync(SharedAlbumItem item) => Shell.Current.GoToAsync($"{Routes.SharedAlbumDetail}?id={item.Id:D}");
}
