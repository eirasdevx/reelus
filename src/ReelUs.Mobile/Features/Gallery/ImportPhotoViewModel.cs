using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Core.Imaging;
using ReelUs.Core.Interfaces;
using ReelUs.Core.Models;
using ReelUs.Core.Validation;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services.Local;

namespace ReelUs.Mobile.Features.Gallery;

public sealed record ImportOption(string Id, string Name);

/// <summary>Device photo → existing filter pipeline → private local library. No remote client.</summary>
public sealed partial class ImportPhotoViewModel : ViewModelBase
{
    private readonly PhotoLibraryService _library;
    private readonly SettingsService _settings;
    private readonly IPhotoProcessor _processor;
    private readonly SemaphoreSlim _previewGate = new(1, 1);
    private CancellationTokenSource? _previewCancellation;
    private byte[]? _source;
    private DateTime _importedAt;
    private int _seed;
    private bool _active = true;

    public ImportPhotoViewModel(PhotoLibraryService library, SettingsService settings, IPhotoProcessor processor)
    {
        _library = library;
        _settings = settings;
        _processor = processor;
        Films = ProfileCatalog.Films.Select(f => new ImportOption(f.Id, f.DisplayName)).ToList();
        Lenses = ProfileCatalog.Lenses.Select(f => new ImportOption(f.Id, f.DisplayName)).ToList();
        Styles = ProfileCatalog.Styles.Select(f => new ImportOption(f.Id, f.DisplayName)).ToList();
        var recipe = settings.LastRecipe;
        Film = Films.First(f => f.Id == recipe.FilmId);
        Lens = Lenses.First(f => f.Id == recipe.LensId);
        Style = Styles.First(f => f.Id == recipe.StyleId);
        Intensity = recipe.Intensity;
    }

    public List<ImportOption> Films { get; }
    public List<ImportOption> Lenses { get; }
    public List<ImportOption> Styles { get; }

    [ObservableProperty] public partial ImportOption? Film { get; set; }
    [ObservableProperty] public partial ImportOption? Lens { get; set; }
    [ObservableProperty] public partial ImportOption? Style { get; set; }
    [ObservableProperty] public partial double Intensity { get; set; } = 1;
    [ObservableProperty] public partial bool PrintDate { get; set; }
    [ObservableProperty] public partial bool HasPhoto { get; set; }
    [ObservableProperty] public partial bool IsPreviewBusy { get; set; }
    [ObservableProperty] public partial ImageSource? Preview { get; set; }

    private PhotoRecipe Recipe => new(Film!.Id, Lens!.Id, Style!.Id, (float)Intensity);
    private DateStampOptions Stamp => new(PrintDate ? DateStampMode.Always : DateStampMode.Never, DateStampFormat.YearMonthDay);

    partial void OnFilmChanged(ImportOption? value) => QueuePreview();
    partial void OnLensChanged(ImportOption? value) => QueuePreview();
    partial void OnStyleChanged(ImportOption? value) => QueuePreview();
    partial void OnIntensityChanged(double value) => QueuePreview();
    partial void OnPrintDateChanged(bool value) => QueuePreview();

    [RelayCommand]
    private Task PickAsync() => RunBusyAsync(async () =>
    {
        try
        {
            var files = await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions
            {
                Title = "Elegir foto del dispositivo",
                SelectionLimit = 1,
                RotateImage = true,
                CompressionQuality = 100,
            });
            var file = files.FirstOrDefault();
            if (file is null || !_active) return;
            using var stream = await file.OpenReadAsync();
            var raw = await AtomicFile.ReadBoundedAsync(stream, ImageLimits.LocalCapture.MaxFileBytes, CancellationToken.None);
            var inspection = ImageInspector.Inspect(raw, ImageLimits.LocalCapture);
            if (!inspection.IsValid)
            {
                ErrorMessage = inspection.Status == ImageInspectionStatus.UnsupportedFormat
                    ? "Este formato no es compatible. Elige una copia JPEG o PNG."
                    : "No se puede abrir esta imagen. Elige una foto válida de hasta 60 MB.";
                return;
            }
            if (!_active) return;
            _source = raw;
            _importedAt = DateTime.Now;
            _seed = Random.Shared.Next();
            Preview = null;
            HasPhoto = true;
            QueuePreview();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is PermissionException or FeatureNotSupportedException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ErrorMessage = "No se pudo abrir la foto. Comprueba el acceso a tus fotos y vuelve a intentarlo.";
        }
    });

    private void QueuePreview()
    {
        if (!_active || _source is null || Film is null || Lens is null || Style is null) return;
        _previewCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _previewCancellation = cancellation;
        IsPreviewBusy = true;
        // Clear the previous recipe's preview so it can never be mistaken for the new result.
        Preview = null;
        _ = RenderPreviewAsync(_source, Recipe, Stamp, _importedAt, _seed, cancellation);
    }

    private async Task RenderPreviewAsync(byte[] source, PhotoRecipe recipe, DateStampOptions stamp,
        DateTime date, int seed, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        bool entered = false;
        try
        {
            await Task.Delay(180, token);
            await _previewGate.WaitAsync(token);
            entered = true;
            var limits = ImageLimits.LocalCapture with { MaxOutputSide = 1200 };
            var photo = await Task.Run(() => _processor.Process(source, recipe, limits, seed, date, stamp, token), token);
            token.ThrowIfCancellationRequested();
            if (!_active) return;
            Preview = ImageSource.FromStream(() => new MemoryStream(photo.Jpeg, writable: false));
            ErrorMessage = null;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ImageRejectedException or InvalidDataException or IOException or ArgumentException)
        {
            if (!token.IsCancellationRequested && _active) ErrorMessage = "No se pudo aplicar el filtro a esta foto. Prueba con otra imagen.";
        }
        finally
        {
            if (entered) _previewGate.Release();
            if (ReferenceEquals(_previewCancellation, cancellation))
            {
                _previewCancellation = null;
                IsPreviewBusy = false;
            }
            cancellation.Dispose();
        }
    }

    [RelayCommand]
    private Task SaveAsync() => RunBusyAsync(async () =>
    {
        if (_source is null || Preview is null || IsPreviewBusy) return;
        try
        {
            var recipe = Recipe;
            using var stream = new MemoryStream(_source, writable: false);
            await _library.SaveImportedAsync(stream, recipe, _importedAt, Stamp, _seed, CancellationToken.None);
            _settings.LastRecipe = recipe;
        }
        catch (Exception ex) when (ex is ImageRejectedException or InvalidDataException or IOException or ArgumentException or UnauthorizedAccessException or SQLite.SQLiteException)
        {
            ErrorMessage = "No se pudo guardar la foto. Comprueba el espacio del dispositivo y vuelve a intentarlo.";
            return;
        }
        if (_active) await Shell.Current.GoToAsync("..");
    });

    public void Activate() => _active = true;

    public void Release()
    {
        _active = false;
        _previewCancellation?.Cancel();
        _source = null;
        HasPhoto = false;
        Preview = null;
    }
}
