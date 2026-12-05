using System.Collections.ObjectModel;
using CommunityToolkit.Maui.Core;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using ReelUs.Core.Imaging;
using ReelUs.Core.Models;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services.Local;

namespace ReelUs.Mobile.Features.Camera;

public enum CameraState
{
    Starting,
    Ready,
    PermissionDenied,
    Unavailable,
}

/// <summary>A zoom preset pill over the viewfinder (1×, 2×…).</summary>
public sealed partial class ZoomOption(double value, Action<ZoomOption> onSelected) : ObservableObject
{
    public double Value { get; } = value;
    public string Label { get; } = value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "×";

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private void Select() => onSelected(this);
}

public sealed partial class CameraViewModel : ViewModelBase
{
    private readonly PhotoLibraryService _library;
    private readonly SettingsService _settings;
    private readonly ILogger<CameraViewModel> _logger;

    public CameraViewModel(PhotoLibraryService library, SettingsService settings, ILogger<CameraViewModel> logger)
    {
        _library = library;
        _settings = settings;
        _logger = logger;

        Films = new(ProfileCatalog.Films.Select(f => new SelectableOption(f.Id, f.DisplayName, f.Description, SelectFilm)));
        Lenses = new(ProfileCatalog.Lenses.Select(l => new SelectableOption(l.Id, l.DisplayName, l.Description, SelectLens)));
        Styles = new(ProfileCatalog.Styles.Select(s => new SelectableOption(s.Id, s.DisplayName, s.Description, SelectStyle)));

        var recipe = settings.LastRecipe;
        Select(Films, recipe.FilmId);
        Select(Lenses, recipe.LensId);
        Select(Styles, recipe.StyleId);
        Intensity = recipe.Intensity;

        // Fecha en la foto: cuándo se imprime y con qué formato (la etiqueta es el propio formato con la fecha de hoy).
        DateStampModes =
        [
            new(SettingsService.DateStampFilm, "Carrete", "Solo si el carrete lleva fecha", SelectDateStampMode),
            new(SettingsService.DateStampAlways, "Sí", "En todas las fotos", SelectDateStampMode),
            new(SettingsService.DateStampNever, "No", "Sin fecha", SelectDateStampMode),
        ];
        var today = DateTime.Now;
        DateStampFormatOptions = new(DateStampFormats.All.Select(f =>
            new SelectableOption(f.Id, DateStampFormats.Format(today, f.Format), f.Name, SelectDateStampFormat)));

        var stamp = settings.DateStamp;
        Select(DateStampModes, SettingsService.IdOf(stamp.Mode));
        Select(DateStampFormatOptions, DateStampFormats.IdOf(stamp.Format));
        IsDateStampOn = stamp.Mode != DateStampMode.Never;

        UpdateLook();
    }

    /// <summary>Fecha en la foto: según el carrete, sí o no.</summary>
    public ObservableCollection<SelectableOption> DateStampModes { get; }

    /// <summary>Formatos de la fecha; solo se ofrecen si la fecha puede imprimirse.</summary>
    public ObservableCollection<SelectableOption> DateStampFormatOptions { get; }

    [ObservableProperty]
    public partial bool IsDateStampOn { get; set; }

    private void SelectDateStampMode(SelectableOption option)
    {
        Select(DateStampModes, option.Id);
        IsDateStampOn = option.Id != SettingsService.DateStampNever;
        SaveDateStamp();
    }

    private void SelectDateStampFormat(SelectableOption option)
    {
        Select(DateStampFormatOptions, option.Id);
        SaveDateStamp();
    }

    private void SaveDateStamp()
    {
        var mode = SettingsService.ModeFromId(DateStampModes.FirstOrDefault(o => o.IsSelected)?.Id);
        var format = DateStampFormats.FromId(DateStampFormatOptions.FirstOrDefault(o => o.IsSelected)?.Id);
        _settings.DateStamp = new DateStampOptions(mode, format);
        OnPropertyChanged(nameof(SettingsSummary));
        RefreshDateStamp();
    }

    // ---- Vista previa en vivo -------------------------------------------------------------
    // El visor enseña la receta mientras encuadras: el color con la misma matriz que el
    // revelado (RecipeLook) y viñeta, fuga de luz y fecha dibujadas encima. El grano NO se
    // pinta en el visor: es tan fino que en pantalla solo serían motas falsas; está en la foto.
    // Lo que no se puede simular
    // en vivo (geometría del ojo de pez, halo del soft focus) se avisa en PreviewHint.

    /// <summary>Colour matrix (4x5, translations 0..1) for the native preview filter.</summary>
    [ObservableProperty]
    public partial float[]? PreviewMatrix { get; set; }

    [ObservableProperty]
    public partial float PreviewVignette { get; set; }

    [ObservableProperty]
    public partial float PreviewLightLeak { get; set; }

    /// <summary>Date the film will print, or null if it has no date stamp.</summary>
    [ObservableProperty]
    public partial string? PreviewDateStamp { get; set; }

    /// <summary>Tone wash used only when the platform cannot grade the preview natively.</summary>
    [ObservableProperty]
    public partial Color? PreviewTone { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewHint))]
    public partial string? PreviewHint { get; set; }

    public bool HasPreviewHint => !string.IsNullOrEmpty(PreviewHint);

    /// <summary>Set by the page once the native colour filter is actually applied.</summary>
    [ObservableProperty]
    public partial bool IsNativeGradeActive { get; set; }

    partial void OnIsNativeGradeActiveChanged(bool value) => UpdateLook();

    /// <summary>
    /// Vuelve a leer el ajuste del fechador y pone la fecha/hora actual en el visor.
    /// La página lo llama al aparecer y cada poco; no toca el revelado.
    /// </summary>
    public void RefreshDateStamp()
    {
        if (!Films.Any(f => f.IsSelected) || !Lenses.Any(l => l.IsSelected) || !Styles.Any(s => s.IsSelected))
        {
            return;
        }

        var recipe = CurrentRecipe;
        if (recipe.IsValid)
        {
            PreviewDateStamp = RecipeLook.From(recipe, _settings.DateStamp).DateStampText(DateTime.Now);
        }
    }

    private void UpdateLook()
    {
        if (!Films.Any(f => f.IsSelected) || !Lenses.Any(l => l.IsSelected) || !Styles.Any(s => s.IsSelected))
        {
            return;
        }

        var recipe = CurrentRecipe;
        if (!recipe.IsValid)
        {
            return;
        }

        var look = RecipeLook.From(recipe, _settings.DateStamp);
        float[] matrix = look.ColorMatrix4x5;
        bool isNeutral = matrix.SequenceEqual(ColorMatrix.Identity.ToSkiaArray());

        PreviewMatrix = matrix;
        PreviewVignette = look.Vignette;
        PreviewLightLeak = look.LightLeak;
        PreviewDateStamp = look.DateStampText(DateTime.Now);

        // Sin filtro nativo: un velo del tono que da la matriz a un gris medio. Aproximado,
        // pero deja ver si la película es cálida, fría o desvaída.
        if (!IsNativeGradeActive && !isNeutral)
        {
            var (r, g, b) = look.Color.Apply(0.5f, 0.5f, 0.5f);
            PreviewTone = new Color(r, g, b, 0.22f);
        }
        else
        {
            PreviewTone = null;
        }

        var hints = new List<string>(2);
        if (!IsNativeGradeActive && !isNeutral)
        {
            hints.Add("Color aproximado");
        }

        if (look.HasLensEffect)
        {
            hints.Add($"{look.Lens.DisplayName} al revelar");
        }

        PreviewHint = hints.Count == 0 ? null : string.Join(" · ", hints);
    }

    public ObservableCollection<SelectableOption> Films { get; }
    public ObservableCollection<SelectableOption> Lenses { get; }
    public ObservableCollection<SelectableOption> Styles { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReady), nameof(IsPermissionDenied), nameof(IsUnavailable))]
    public partial CameraState State { get; set; } = CameraState.Starting;

    public bool IsReady => State == CameraState.Ready;
    public bool IsPermissionDenied => State == CameraState.PermissionDenied;
    public bool IsUnavailable => State == CameraState.Unavailable;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IntensityLabel))]
    public partial double Intensity { get; set; }

    public string IntensityLabel => $"{Math.Round(Intensity * 100)} %";

    /// <summary>Objetivo, estilo e intensidad viven en un panel que se abre con el botón FX.</summary>
    [ObservableProperty]
    public partial bool ShowSettings { get; set; }

    [RelayCommand]
    private void ToggleSettings() => ShowSettings = !ShowSettings;

    /// <summary>"Fisheye · Retro · 80 %" en el botón FX cuando algo no es el valor por defecto.</summary>
    public string SettingsSummary
    {
        get
        {
            var parts = new List<string>(3);
            var lens = Lenses.FirstOrDefault(l => l.IsSelected);
            var style = Styles.FirstOrDefault(s => s.IsSelected);
            if (lens is not null && lens.Id != ProfileCatalog.DefaultLens.Id) parts.Add(lens.Name);
            if (style is not null && style.Id != ProfileCatalog.DefaultStyle.Id) parts.Add(style.Name);
            if (Intensity < 0.995) parts.Add(IntensityLabel);
            var stampMode = DateStampModes?.FirstOrDefault(m => m.IsSelected);
            if (stampMode?.Id == SettingsService.DateStampAlways) parts.Add("Fecha");
            return parts.Count == 0 ? "AJUSTES" : string.Join(" · ", parts);
        }
    }

    public ObservableCollection<ZoomOption> ZoomOptions { get; } = [];

    public bool HasZoomOptions => ZoomOptions.Count > 1;

    private void SelectZoom(ZoomOption option) => ZoomFactor = Math.Clamp(option.Value, MinZoom, MaxZoom);

    partial void OnZoomFactorChanged(double value)
    {
        foreach (var option in ZoomOptions)
        {
            option.IsSelected = Math.Abs(option.Value - value) < 0.05;
        }
    }

    /// <summary>Pellizco sobre el visor: multiplica el zoom actual, dentro de los límites de la cámara.</summary>
    public void PinchZoom(double startZoom, double scale)
    {
        if (!IsZoomSupported) return;
        ZoomFactor = Math.Clamp(startZoom * scale, MinZoom, MaxZoom);
    }

    [ObservableProperty]
    public partial string? LastThumbnailPath { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlashIcon))]
    public partial CameraFlashMode FlashMode { get; set; } = CameraFlashMode.Off;

    public string FlashIcon => FlashMode switch
    {
        CameraFlashMode.On => "ic_flash_on.png",
        CameraFlashMode.Auto => "ic_flash_auto.png",
        _ => "ic_flash_off.png",
    };

    [ObservableProperty]
    public partial bool IsFlashSupported { get; set; }

    [ObservableProperty]
    public partial bool IsZoomSupported { get; set; }

    [ObservableProperty]
    public partial double MinZoom { get; set; } = 1;

    [ObservableProperty]
    public partial double MaxZoom { get; set; } = 1.0001;

    [ObservableProperty]
    public partial double ZoomFactor { get; set; } = 1;

    [ObservableProperty]
    public partial bool CanFlip { get; set; }

    [ObservableProperty]
    public partial string ActiveFilmName { get; set; } = string.Empty;

    /// <summary>"DIGITAL · Compacta digital de los 2000…" under the film picker.</summary>
    [ObservableProperty]
    public partial string ActiveFilmCaption { get; set; } = string.Empty;

    public PhotoRecipe CurrentRecipe => new(
        Films.First(f => f.IsSelected).Id,
        Lenses.First(l => l.IsSelected).Id,
        Styles.First(s => s.IsSelected).Id,
        (float)Math.Clamp(Intensity, 0, 1));

    public void ApplyCameraInfo(CameraInfo info, int cameraCount)
    {
        IsFlashSupported = info.IsFlashSupported;
        if (!IsFlashSupported)
        {
            FlashMode = CameraFlashMode.Off;
        }

        MinZoom = Math.Max(1, info.MinimumZoomFactor);
        MaxZoom = Math.Max(MinZoom + 0.0001, info.MaximumZoomFactor);
        IsZoomSupported = info.MaximumZoomFactor > info.MinimumZoomFactor + 0.01;

        ZoomOptions.Clear();
        // Tres como mucho: caben centradas sin tapar la fecha impresa (esquina inferior derecha).
        // Para valores intermedios, pellizco.
        double far = MaxZoom >= 5 ? 5 : 3;
        foreach (double preset in new[] { MinZoom, 2, far }.Distinct().Where(z => z >= MinZoom && z <= MaxZoom + 0.001))
        {
            ZoomOptions.Add(new ZoomOption(preset, SelectZoom));
        }

        OnPropertyChanged(nameof(HasZoomOptions));
        ZoomFactor = MinZoom;
        OnZoomFactorChanged(ZoomFactor);
        CanFlip = cameraCount > 1;
    }

    public async Task LoadLastThumbnailAsync()
    {
        var latest = await _library.GetLatestAsync();
        LastThumbnailPath = latest is null ? null : _library.GetThumbnailPath(latest);
    }

    /// <summary>Processing is CPU-bound and runs off the UI thread inside the library service.</summary>
    public async Task SaveCaptureAsync(Stream capture, CancellationToken cancellationToken)
    {
        var recipe = CurrentRecipe;
        _settings.LastRecipe = recipe;
        try
        {
            var photo = await _library.SaveCaptureAsync(capture, recipe, cancellationToken);
            LastThumbnailPath = _library.GetThumbnailPath(photo);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ImageRejectedException or InvalidDataException or IOException or ArgumentException)
        {
            _logger.LogWarning(ex, "Capture could not be processed");
            ErrorMessage = "No se pudo procesar la fotografía. Inténtalo de nuevo.";
        }
    }

    private void SelectFilm(SelectableOption option)
    {
        Select(Films, option.Id);
        Persist();
    }

    private void SelectLens(SelectableOption option)
    {
        Select(Lenses, option.Id);
        Persist();
    }

    private void SelectStyle(SelectableOption option)
    {
        Select(Styles, option.Id);
        Persist();
    }

    [RelayCommand]
    private void CycleFlash()
    {
        if (!IsFlashSupported)
        {
            return;
        }

        FlashMode = FlashMode switch
        {
            CameraFlashMode.Off => CameraFlashMode.Auto,
            CameraFlashMode.Auto => CameraFlashMode.On,
            _ => CameraFlashMode.Off,
        };
    }

    [RelayCommand]
    private static Task OpenGalleryAsync() => Shell.Current.GoToAsync(Routes.Gallery);

    [RelayCommand]
    private static void OpenSettings() => AppInfo.Current.ShowSettingsUI();

    partial void OnIntensityChanged(double value) => Persist();

    private void Persist()
    {
        OnPropertyChanged(nameof(SettingsSummary));
        if (Films.Any(f => f.IsSelected) && Lenses.Any(l => l.IsSelected) && Styles.Any(s => s.IsSelected))
        {
            _settings.LastRecipe = CurrentRecipe;
            ActiveFilmName = Films.First(f => f.IsSelected).Name;
        }

        UpdateLook();
    }

    private void Select(ObservableCollection<SelectableOption> options, string id)
    {
        var target = options.FirstOrDefault(o => o.Id == id) ?? options[0];
        foreach (var option in options)
        {
            option.IsSelected = ReferenceEquals(option, target);
        }

        if (ReferenceEquals(options, Films))
        {
            ActiveFilmName = target.Name;
            var film = ProfileCatalog.FindFilm(target.Id);
            ActiveFilmCaption = film is null ? string.Empty : $"{film.Category.ToUpperInvariant()} · {film.Description}";
        }
    }
}
