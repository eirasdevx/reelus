using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Local;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.Settings;

public sealed partial class ProfileViewModel : ViewModelBase
{
    private readonly AuthService _auth;
    private readonly CarretesClient _carretes;
    private readonly SettingsService _settings;
    private readonly AppPaths _paths;
    private readonly IDialogService _dialogs;

    public ProfileViewModel(AuthService auth, CarretesClient carretes, SettingsService settings, AppPaths paths, IDialogService dialogs)
    {
        _auth = auth;
        _carretes = carretes;
        _settings = settings;
        _paths = paths;
        _dialogs = dialogs;
        _keepOriginals = settings.KeepOriginals;

        ThemeOptions =
        [
            new(SettingsService.ThemeAuto, "Automático", "Sigue al sistema", SelectTheme),
            new(SettingsService.ThemeLight, "Claro", "La desechable", SelectTheme),
            new(SettingsService.ThemeDark, "Oscuro", "Laboratorio", SelectTheme),
        ];
        string theme = settings.Theme;
        foreach (var option in ThemeOptions)
        {
            option.IsSelected = option.Id == theme;
        }

        _auth.SessionChanged += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await RefreshAsync());
    }

    public string Version => $"ReelUs {AppInfo.Current.VersionString} · EIRAS DEVX";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSignedOut))]
    public partial bool IsSignedIn { get; set; }

    public bool IsSignedOut => !IsSignedIn;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    /// <summary>Aspecto: automático, claro (la desechable) u oscuro (laboratorio).</summary>
    public IReadOnlyList<SelectableOption> ThemeOptions { get; }

    private void SelectTheme(SelectableOption selected)
    {
        foreach (var option in ThemeOptions)
        {
            option.IsSelected = ReferenceEquals(option, selected);
        }

        _settings.Theme = selected.Id;
        (Application.Current as App)?.ApplyThemePreference(selected.Id);
    }

    private bool _keepOriginals;

    public bool KeepOriginals
    {
        get => _keepOriginals;
        set
        {
            if (SetProperty(ref _keepOriginals, value))
            {
                _settings.KeepOriginals = value;
            }
        }
    }


    [RelayCommand]
    public async Task RefreshAsync()
    {
        IsSignedIn = _auth.IsSignedIn;
        if (!IsSignedIn)
        {
            DisplayName = Email = string.Empty;
            return;
        }

        var me = await _carretes.EnsureProfileAsync();
        if (me.Ok)
        {
            DisplayName = me.Value?.Name ?? "Sin nombre todavía";
            Email = await _carretes.GetAccountEmailAsync() ?? string.Empty;
        }
        else
        {
            IsSignedIn = _auth.IsSignedIn;
            Email = string.Empty;
            DisplayName = IsSignedIn ? "Sin conexión" : string.Empty;
        }
    }

    [RelayCommand]
    private static Task SignInAsync() => Shell.Current.GoToAsync(Routes.Login);

    [RelayCommand]
    private static Task SharedAlbumsAsync() => Shell.Current.GoToAsync(Routes.SharedAlbums);

    /// <summary>El mismo nombre que se ve en la web: vive en `profiles` de Supabase.</summary>
    [RelayCommand]
    private async Task EditNameAsync()
    {
        string? name = await _dialogs.PromptAsync("Nombre visible", "Así te verá la gente de tus carretes", DisplayName, CarreteRules.ProfileNameMax);
        if (string.IsNullOrWhiteSpace(name)) return;
        var result = await _carretes.SaveProfileAsync(name);
        if (result.Ok && result.Value is not null) DisplayName = result.Value.Name;
        else await _dialogs.AlertAsync("Perfil", result.Error ?? "No se pudo actualizar.");
    }

    [RelayCommand]
    private async Task SignOutAsync()
    {
        await _auth.LogoutAsync();
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        foreach (var file in Directory.EnumerateFiles(_paths.SharedCache))
        {
            AtomicFile.TryDelete(file);
        }

        await _dialogs.AlertAsync("Caché", "Se han borrado las copias temporales de fotos compartidas.");
    }
}
