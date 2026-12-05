using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.SharedAlbums;

/// <summary>
/// Cargar un carrete nuevo. Los mismos ajustes que en la web; el código lo genera Postgres
/// (<c>create_album</c>) y quien lo crea entra como dueño en el mismo movimiento.
/// </summary>
public sealed partial class SharedAlbumCreateViewModel(CarretesClient carretes, IDialogService dialogs) : ViewModelBase
{
    public IReadOnlyList<string> FilmNames { get; } = CarreteRules.WebFilms.Select(f => f.Name).ToList();

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Description { get; set; } = string.Empty;

    [ObservableProperty]
    public partial DateTime? RevealDate { get; set; } = DateTime.Today.AddDays(1);

    [ObservableProperty]
    public partial TimeSpan? RevealTime { get; set; } = new TimeSpan(21, 0, 0);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LimitText))]
    public partial double PhotoLimit { get; set; } = CarreteRules.PhotoLimitDefault;

    public string LimitText => $"{(int)PhotoLimit} disparos por persona";

    [ObservableProperty]
    public partial int FilmIndex { get; set; }

    [ObservableProperty]
    public partial bool WaitForEveryone { get; set; }

    [ObservableProperty]
    public partial bool RequirePhotoToView { get; set; }

    public DateTime MinimumDate => DateTime.Today;

    [RelayCommand]
    private Task CreateAsync() => RunBusyAsync(async () =>
    {
        string name = Name.Trim();
        if (name.Length is 0 or > CarreteRules.NameMax)
        {
            ErrorMessage = $"Ponle un nombre (máximo {CarreteRules.NameMax} caracteres).";
            return;
        }

        if (Description.Trim().Length > CarreteRules.DescriptionMax)
        {
            ErrorMessage = $"La descripción admite hasta {CarreteRules.DescriptionMax} caracteres.";
            return;
        }

        if (RevealDate is not { } day || RevealTime is not { } time)
        {
            ErrorMessage = "Elige el día y la hora del revelado.";
            return;
        }

        var local = day.Date + time;
        var revealAt = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        if (revealAt <= DateTimeOffset.Now.AddMinutes(5))
        {
            ErrorMessage = "La fecha de revelado tiene que ser futura.";
            return;
        }

        int film = Math.Clamp(FilmIndex, 0, CarreteRules.WebFilms.Count - 1);
        var result = await carretes.CreateAlbumAsync(new NewCarrete(
            name,
            Description,
            revealAt,
            (int)Math.Round(PhotoLimit),
            CarreteRules.WebFilms[film].Id,
            AllowIncomplete: !WaitForEveryone,
            RequirePhotoToView));

        if (!result.Ok || result.Value is null)
        {
            ErrorMessage = result.Error;
            return;
        }

        await dialogs.AlertAsync("Carrete cargado", $"Pasa el código {result.Value.Code} a tu gente: sirve en la app y en la web.");
        await Shell.Current.GoToAsync($"../{Routes.SharedAlbumDetail}?id={result.Value.AlbumId:D}");
    });
}
