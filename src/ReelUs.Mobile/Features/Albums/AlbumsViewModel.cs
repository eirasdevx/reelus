using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Features.SharedAlbums;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Local;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.Albums;

public enum CarreteKind
{
    Local,
    Shared,
}

/// <summary>Un carrete del panel, local o compartido, ya con todo lo que pinta la tarjeta.</summary>
public sealed partial class CarreteItem
{
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");
    private static readonly Color LocalColor = Color.FromArgb("#D0342C");
    private static readonly Color LoadedColor = Color.FromArgb("#F2B705");
    private static readonly Color WaitingColor = Color.FromArgb("#E08A1E");

    private readonly Func<CarreteItem, Task> _onTap;

    private CarreteItem(Func<CarreteItem, Task> onTap) => _onTap = onTap;

    public required Guid Id { get; init; }
    public required CarreteKind Kind { get; init; }
    public required string Name { get; init; }

    /// <summary>"LOCAL" o "COMPARTIDO · #ABC123".</summary>
    public required string KindLabel { get; init; }

    /// <summary>EN EL BOTE / ESPERANDO / REVELADO / ELIMINADO / EN TU MÓVIL.</summary>
    public required string Badge { get; init; }

    /// <summary>Línea principal: cuándo se revela, qué falta…</summary>
    public required string Detail { get; init; }

    public required string Meta { get; init; }
    public required Color CanisterColor { get; init; }
    public required string CanisterLabel { get; init; }
    public required string Exposures { get; init; }
    public bool IsDeveloped { get; init; }
    public bool IsDimmed { get; init; }
    public double Progress { get; init; }
    public bool ShowProgress { get; init; }
    public string? CoverPath { get; init; }
    public bool HasCover => !string.IsNullOrEmpty(CoverPath);
    public DateTimeOffset SortKey { get; init; }

    public bool IsLocal => Kind == CarreteKind.Local;
    public bool IsShared => Kind == CarreteKind.Shared;

    [RelayCommand]
    private Task Tap() => _onTap(this);

    public static CarreteItem FromLocal(LocalAlbumSummary a, Func<CarreteItem, Task> onTap) => new(onTap)
    {
        Id = Guid.ParseExact(a.Album.Id, "N"),
        Kind = CarreteKind.Local,
        Name = a.Album.Name,
        KindLabel = "LOCAL · SOLO EN ESTE MÓVIL",
        Badge = "REVELADO",
        Detail = a.PhotoCount == 0 ? "Vacío: añade fotos de tu galería" : "Tus fotos, ya reveladas",
        Meta = a.PhotoCount == 1 ? "1 foto" : $"{a.PhotoCount} fotos",
        CanisterColor = LocalColor,
        CanisterLabel = "LOCAL",
        Exposures = a.PhotoCount.ToString(CultureInfo.InvariantCulture),
        IsDeveloped = a.PhotoCount > 0,
        CoverPath = a.CoverThumbnailPath,
        SortKey = DateTimeOffset.MinValue,
    };

    public static CarreteItem FromShared(AlbumRow album, Guid me, Func<CarreteItem, Task> onTap)
    {
        var now = DateTimeOffset.UtcNow;
        var state = SharedAlbumItem.StateOf(album, now);
        int mine = album.CountFor(me);
        int left = Math.Max(0, album.PhotoLimit - mine);
        int people = album.Members?.Count ?? 0;

        string detail = state switch
        {
            CarreteState.Deleted => "Quien lo creó lo eliminó",
            CarreteState.Revealed => "Revelado: ya se puede ver",
            CarreteState.Waiting => $"Falta que {SharedAlbumItem.Names(album.MissingMembers())} dispare{(album.MissingMembers().Count == 1 ? string.Empty : "n")}",
            _ => $"Se revela {Countdown(album.RevealAt, now)}",
        };

        return new CarreteItem(onTap)
        {
            Id = album.Id,
            Kind = CarreteKind.Shared,
            Name = album.Name,
            KindLabel = $"COMPARTIDO · #{album.Code}",
            Badge = state switch
            {
                CarreteState.Deleted => "ELIMINADO",
                CarreteState.Revealed => "REVELADO",
                CarreteState.Waiting => "ESPERANDO",
                _ => "EN EL BOTE",
            },
            Detail = detail,
            Meta = $"{people} {(people == 1 ? "persona" : "personas")} · {album.PhotoTotal ?? 0} disparos · {CarreteRules.FilmName(album.Film)}",
            CanisterColor = state == CarreteState.Waiting ? WaitingColor : LoadedColor,
            CanisterLabel = "REELUS",
            // Antes de revelar, el bote cuenta los disparos que te quedan; después, los del carrete.
            Exposures = state == CarreteState.Revealed
                ? (album.PhotoTotal ?? 0).ToString(CultureInfo.InvariantCulture)
                : left.ToString(CultureInfo.InvariantCulture),
            IsDeveloped = state == CarreteState.Revealed,
            IsDimmed = state == CarreteState.Deleted,
            Progress = album.PhotoLimit > 0 ? Math.Min(1, (double)mine / album.PhotoLimit) : 0,
            ShowProgress = state == CarreteState.Loaded,
            SortKey = album.CreatedAt,
        };
    }

    private static string Countdown(DateTimeOffset revealAt, DateTimeOffset now)
    {
        var span = revealAt - now;
        if (span.TotalHours < 1) return $"en {Math.Max(1, (int)span.TotalMinutes)} min";
        if (span.TotalHours < 24) return $"en {(int)span.TotalHours} h";
        if (span.TotalDays < 7) return $"en {(int)span.TotalDays} días · {revealAt.ToLocalTime().ToString("dddd HH:mm", Es)}";
        return $"el {revealAt.ToLocalTime().ToString("d 'de' MMMM", Es)}";
    }
}

/// <summary>
/// El panel de carretes: los álbumes locales y los carretes compartidos del Supabase de la web,
/// juntos. Lo local carga siempre y sin red; lo compartido solo con sesión y conexión.
/// </summary>
public sealed partial class AlbumsViewModel : ViewModelBase
{
    private const int SharedPageSize = 50;
    private readonly AlbumService _albums;
    private readonly AuthService _auth;
    private readonly CarretesClient _carretes;
    private readonly IDialogService _dialogs;
    private List<CarreteItem> _all = [];
    private bool _purged;

    public AlbumsViewModel(AlbumService albums, AuthService auth, CarretesClient carretes, IDialogService dialogs)
    {
        _albums = albums;
        _auth = auth;
        _carretes = carretes;
        _dialogs = dialogs;
        _albums.AlbumsChanged += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await LoadAsync());
    }

    public ObservableCollection<CarreteItem> Carretes { get; } = [];

    /// <summary>"all", "local" o "shared".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll), nameof(IsFilterLocal), nameof(IsFilterShared))]
    public partial string Filter { get; set; } = "all";

    public bool IsFilterAll => Filter == "all";
    public bool IsFilterLocal => Filter == "local";
    public bool IsFilterShared => Filter == "shared";

    [ObservableProperty]
    public partial string Summary { get; set; } = string.Empty;

    /// <summary>Aviso sobre lo compartido (sin sesión, sin red…); null si todo va bien.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSharedNotice))]
    public partial string? SharedNotice { get; set; }

    public bool HasSharedNotice => !string.IsNullOrEmpty(SharedNotice);

    [ObservableProperty]
    public partial bool CanSignIn { get; set; }

    [RelayCommand]
    public Task LoadAsync() => RunBusyAsync(async () =>
    {
        var items = new List<CarreteItem>();

        foreach (var local in await _albums.GetAlbumsAsync())
        {
            items.Add(CarreteItem.FromLocal(local, OpenAsync));
        }

        items.AddRange(await LoadSharedAsync());

        // Primero lo que está en el bote (lo vivo), luego revelados, eliminados al final.
        _all = items
            .OrderBy(i => i.IsDimmed)
            .ThenBy(i => i.IsDeveloped)
            .ThenByDescending(i => i.SortKey)
            .ToList();
        ApplyFilter();
    });

    private async Task<IEnumerable<CarreteItem>> LoadSharedAsync()
    {
        SharedNotice = null;
        CanSignIn = false;

        if (!_auth.IsConfigured)
        {
            return [];
        }

        if (!_auth.IsSignedIn)
        {
            SharedNotice = "Inicia sesión para ver aquí también los carretes compartidos con tu gente.";
            CanSignIn = true;
            return [];
        }

        if (Connectivity.Current.NetworkAccess != NetworkAccess.Internet)
        {
            SharedNotice = "Sin conexión: solo se ven tus carretes locales.";
            return [];
        }

        if (!_purged)
        {
            _purged = true;
            _ = _carretes.PurgeDeletedAlbumsAsync();
        }

        var result = await _carretes.ListAlbumsAsync(0, SharedPageSize);
        if (!result.Ok || result.Value is null)
        {
            SharedNotice = result.Error ?? "No se pudieron cargar los carretes compartidos.";
            return [];
        }

        return result.Value.Select(a => CarreteItem.FromShared(a, _carretes.MyId, OpenAsync)).ToList();
    }

    [RelayCommand]
    private void SetFilter(string filter)
    {
        Filter = filter is "local" or "shared" ? filter : "all";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        Carretes.Clear();
        foreach (var item in _all.Where(i => Filter switch
                 {
                     "local" => i.IsLocal,
                     "shared" => i.IsShared,
                     _ => true,
                 }))
        {
            Carretes.Add(item);
        }

        int loaded = _all.Count(i => i.IsShared && !i.IsDeveloped && !i.IsDimmed);
        int local = _all.Count(i => i.IsLocal);
        int shared = _all.Count(i => i.IsShared);
        Summary = $"{local} {(local == 1 ? "local" : "locales")} · {shared} {(shared == 1 ? "compartido" : "compartidos")}"
            + (loaded > 0 ? $" · {loaded} sin revelar" : string.Empty);
    }

    [RelayCommand]
    private async Task CreateAsync()
    {
        const string local = "Local (solo en este móvil)";
        const string shared = "Compartido (con código para tu gente)";
        string? choice = await _dialogs.ChooseAsync("Nuevo carrete", local, shared);

        if (choice == local)
        {
            string? name = await _dialogs.PromptAsync("Nuevo carrete local", "Nombre (privado, solo en este dispositivo)");
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                await _albums.CreateAsync(name);
            }
            catch (ArgumentException)
            {
                await _dialogs.AlertAsync("Carrete", "Nombre no válido (1-60 caracteres, sin caracteres de control).");
            }
        }
        else if (choice == shared && await EnsureSharedReadyAsync())
        {
            await Shell.Current.GoToAsync(Routes.SharedAlbumCreate);
        }
    }

    [RelayCommand]
    private async Task JoinAsync()
    {
        if (!await EnsureSharedReadyAsync()) return;

        string? code = await _dialogs.PromptAsync("Unirme a un carrete", "Escribe el código de 6 que te han pasado", maxLength: 8);
        if (string.IsNullOrWhiteSpace(code)) return;

        var result = await _carretes.JoinAlbumAsync(code);
        if (!result.Ok)
        {
            await _dialogs.AlertAsync("Unirme", result.Error ?? "No se pudo entrar en el carrete.");
            return;
        }

        await Shell.Current.GoToAsync($"{Routes.SharedAlbumDetail}?id={result.Value:D}");
    }

    [RelayCommand]
    private static Task SignIn() => Shell.Current.GoToAsync(Routes.Login);

    /// <summary>Lo compartido necesita servidor, sesión y nombre visible (se pide una vez, como en la web).</summary>
    private async Task<bool> EnsureSharedReadyAsync()
    {
        if (!_auth.IsConfigured)
        {
            await _dialogs.AlertAsync("Carretes compartidos", AuthService.NotConfigured().Error!);
            return false;
        }

        if (!_auth.IsSignedIn)
        {
            await Shell.Current.GoToAsync(Routes.Login);
            return false;
        }

        var profile = await _carretes.EnsureProfileAsync();
        if (!profile.Ok)
        {
            await _dialogs.AlertAsync("Carretes compartidos", profile.Error ?? "No se pudo cargar tu perfil.");
            return false;
        }

        if (profile.Value is not null) return true;

        string? name = await _dialogs.PromptAsync("¿Cómo te llamas?", "Es el nombre que verá la gente de tus carretes", maxLength: CarreteRules.ProfileNameMax);
        if (string.IsNullOrWhiteSpace(name)) return false;

        var saved = await _carretes.SaveProfileAsync(name);
        if (!saved.Ok)
        {
            await _dialogs.AlertAsync("Carretes compartidos", saved.Error ?? "No se pudo guardar tu nombre.");
            return false;
        }

        return true;
    }

    private static Task OpenAsync(CarreteItem item) => item.IsLocal
        ? Shell.Current.GoToAsync($"{Routes.AlbumDetail}?id={item.Id:D}")
        : Shell.Current.GoToAsync($"{Routes.SharedAlbumDetail}?id={item.Id:D}");
}
