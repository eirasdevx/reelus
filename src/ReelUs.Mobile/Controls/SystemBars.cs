namespace ReelUs.Mobile.Controls;

/// <summary>
/// Colour of the status/navigation bar icons. Since .NET 10 the app draws edge to edge, so the
/// bars are transparent over our own background: on the light palette the icons must be dark or
/// they vanish, and on always-dark screens (camera, photo viewer) they must be light whatever
/// the theme. Android only; elsewhere the system handles it.
/// </summary>
public static class SystemBars
{
    private static int _darkScreens;

    /// <summary>Call from OnAppearing of a screen that is always dark (camera, photo viewer).</summary>
    public static void EnterDarkScreen()
    {
        _darkScreens++;
        Apply(darkIcons: false);
    }

    /// <summary>Call from OnDisappearing of the same screen.</summary>
    public static void LeaveDarkScreen()
    {
        _darkScreens = Math.Max(0, _darkScreens - 1);
        ApplyForTheme();
    }

    /// <summary>Icons follow the palette, unless an always-dark screen is showing.</summary>
    public static void ApplyForTheme() => Apply(darkIcons: App.IsLightPalette && _darkScreens == 0);

    private static void Apply(bool darkIcons)
    {
#if ANDROID
        MainThread.BeginInvokeOnMainThread(() =>
        {
            var window = Platform.CurrentActivity?.Window;
            if (window?.DecorView is not { } decor)
            {
                return;
            }

            var controller = AndroidX.Core.View.WindowCompat.GetInsetsController(window, decor);
            controller.AppearanceLightStatusBars = darkIcons;
            controller.AppearanceLightNavigationBars = darkIcons;
        });
#else
        _ = darkIcons;
#endif
    }
}
