using ReelUs.Mobile.Controls;
using CommunityToolkit.Maui.Core;
using Microsoft.Extensions.Logging;

namespace ReelUs.Mobile.Features.Camera;

/// <summary>
/// Owns the native camera lifecycle (permission, start/stop, capture, flip) and hands captured
/// streams to the view model. Preview is stopped whenever the page or app is not visible.
/// </summary>
public partial class CameraPage : ContentPage
{
    private readonly CameraViewModel _vm;
    private readonly ILogger<CameraPage> _logger;
    private CancellationTokenSource? _cts;
    private IReadOnlyList<CameraInfo> _cameras = [];
    private Window? _window;
    private bool _previewRunning;
    private IDispatcherTimer? _stampClock;

    public CameraPage(CameraViewModel vm, ILogger<CameraPage> logger)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
        _logger = logger;

        Camera.HandlerChanged += (_, _) =>
        {
            LivePreviewGrade.Prepare(Camera.Handler);
            ApplyLiveGrade();
        };
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CameraViewModel.PreviewMatrix))
            {
                ApplyLiveGrade();
            }
            else if (e.PropertyName == nameof(CameraViewModel.ActiveFilmName))
            {
                ScrollToSelectedFilm(animated: true);
            }
        };
    }

    private void OnPinchUpdated(object? sender, PinchGestureUpdatedEventArgs e)
    {
        // In MAUI e.Scale is relative to the previous event, so it multiplies the current zoom.
        if (e.Status == GestureStatus.Running)
        {
            _vm.PinchZoom(_vm.ZoomFactor, e.Scale);
        }
    }

    /// <summary>La película elegida siempre a la vista en el carrusel (también al volver a la cámara).</summary>
    private void ScrollToSelectedFilm(bool animated)
    {
        int index = _vm.Films.IndexOf(_vm.Films.FirstOrDefault(f => f.IsSelected)!);
        if (index < 0 || index >= FilmStrip.Children.Count || FilmStrip.Children[index] is not Element chip)
        {
            return;
        }

        Dispatcher.Dispatch(async () =>
        {
            try
            {
                await FilmScroll.ScrollToAsync(chip, ScrollToPosition.Center, animated);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Film strip scroll failed");
            }
        });
    }

    /// <summary>Filtro de color nativo sobre la vista previa (Android). Si no se puede, el VM usa el velo.</summary>
    private void ApplyLiveGrade()
    {
        try
        {
            _vm.IsNativeGradeActive = LivePreviewGrade.Apply(Camera.Handler, _vm.PreviewMatrix);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Live preview grade failed; using overlay fallback");
            _vm.IsNativeGradeActive = false;
        }
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SystemBars.EnterDarkScreen();
        _window = Window;
        if (_window is not null)
        {
            _window.Stopped += OnWindowStopped;
            _window.Resumed += OnWindowResumed;
        }

        _vm.RefreshDateStamp(); // el fechador puede haber cambiado en Ajustes
        _stampClock ??= CreateStampClock();
        _stampClock.Start();

        await _vm.LoadLastThumbnailAsync();
        await StartAsync();
        ScrollToSelectedFilm(animated: false);
    }

    protected override void OnDisappearing()
    {
        if (_window is not null)
        {
            _window.Stopped -= OnWindowStopped;
            _window.Resumed -= OnWindowResumed;
        }

        _stampClock?.Stop();
        StopPreview();
        SystemBars.LeaveDarkScreen();
        base.OnDisappearing();
    }

    /// <summary>Mantiene al día la fecha y la hora del fechador en el visor mientras la cámara está abierta.</summary>
    private IDispatcherTimer CreateStampClock()
    {
        var timer = Dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(15);
        timer.Tick += (_, _) => _vm.RefreshDateStamp();
        return timer;
    }

    private void OnWindowStopped(object? sender, EventArgs e) => StopPreview();

    private async void OnWindowResumed(object? sender, EventArgs e) => await StartAsync();

    private async Task StartAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _vm.State = CameraState.Starting;

        try
        {
            // Permission is requested only here, when the camera is actually about to be used.
            var status = await Permissions.CheckStatusAsync<Permissions.Camera>();
            if (status != PermissionStatus.Granted)
            {
                status = await Permissions.RequestAsync<Permissions.Camera>();
            }

            if (status != PermissionStatus.Granted)
            {
                _vm.State = CameraState.PermissionDenied;
                return;
            }

            _cameras = (await Camera.GetAvailableCameras(token)).ToList();
            if (_cameras.Count == 0)
            {
                _vm.State = CameraState.Unavailable;
                return;
            }

            var selected = Camera.SelectedCamera is { } current && _cameras.Contains(current)
                ? current
                : _cameras.FirstOrDefault(c => c.Position == CameraPosition.Rear) ?? _cameras[0];

            Camera.SelectedCamera = selected;
            _vm.ApplyCameraInfo(selected, _cameras.Count);
            _vm.State = CameraState.Ready;
            await Camera.StartCameraPreview(token);
            _previewRunning = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // Busy camera, revoked permission, hardware failure...
            _logger.LogWarning(ex, "Camera start failed");
            _vm.State = CameraState.Unavailable;
        }
    }

    private void StopPreview()
    {
        _cts?.Cancel();
        if (!_previewRunning)
        {
            return;
        }

        try
        {
            Camera.StopCameraPreview();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Stop preview failed");
        }

        _previewRunning = false;
    }

    private async void OnShutterTapped(object? sender, TappedEventArgs e)
    {
        if (_vm.IsBusy || _vm.State != CameraState.Ready || _cts is null)
        {
            return;
        }

        _vm.IsBusy = true;
        _vm.ErrorMessage = null;
        try
        {
            await using var stream = await Camera.CaptureImage(_cts.Token);
            await _vm.SaveCaptureAsync(stream, _cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Capture failed");
            _vm.ErrorMessage = "No se pudo capturar la fotografía.";
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private async void OnFlipClicked(object? sender, EventArgs e)
    {
        if (_cameras.Count < 2 || Camera.SelectedCamera is null || _vm.IsBusy)
        {
            return;
        }

        var target = Camera.SelectedCamera.Position == CameraPosition.Front ? CameraPosition.Rear : CameraPosition.Front;
        var next = _cameras.FirstOrDefault(c => c.Position == target)
            ?? _cameras[(_cameras.ToList().IndexOf(Camera.SelectedCamera) + 1) % _cameras.Count];

        StopPreview();
        Camera.SelectedCamera = next;
        await StartAsync();
    }

    private async void OnRetryClicked(object? sender, EventArgs e) => await StartAsync();
}
