using Microsoft.Extensions.Logging;
using ReelUs.Mobile.Resources.Styles;
using ReelUs.Mobile.Services.Local;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile;

public partial class App : Application
{
    private readonly PhotoLibraryService _library;
    private readonly AuthService _auth;
    private readonly ILogger<App> _logger;

    public App(PhotoLibraryService library, AuthService auth, SettingsService settings, ILogger<App> logger)
    {
        InitializeComponent();
        _library = library;
        _auth = auth;
        _logger = logger;

        // RequestedTheme ya tiene en cuenta la preferencia (UserAppTheme); el argumento del evento
        // trae el del sistema aunque el usuario haya fijado claro u oscuro.
        RequestedThemeChanged += (_, _) => ApplyPalette(RequestedTheme);
        ApplyThemePreference(settings.Theme);
    }

    /// <summary>True cuando la paleta activa es la clara.</summary>
    public static bool IsLightPalette { get; private set; }

    /// <summary>Aplica la preferencia guardada ("auto", "claro" u "oscuro") y repinta la paleta.</summary>
    public void ApplyThemePreference(string preference)
    {
        UserAppTheme = preference switch
        {
            SettingsService.ThemeLight => AppTheme.Light,
            SettingsService.ThemeDark => AppTheme.Dark,
            _ => AppTheme.Unspecified,
        };
        ApplyPalette(RequestedTheme);
    }

    /// <summary>
    /// Intercambia el diccionario de colores. Todo lo que lee los tokens con
    /// DynamicResource se repinta en caliente, sin recrear páginas.
    /// </summary>
    private void ApplyPalette(AppTheme theme)
    {
        bool light = theme == AppTheme.Light;
        IsLightPalette = light;
        Controls.SystemBars.ApplyForTheme();

        var merged = Resources.MergedDictionaries;
        var current = merged.FirstOrDefault(d => d is LightTheme or DarkTheme);
        if (current is not null && (current is LightTheme) == light)
        {
            return;
        }

        // Mismo sitio que el anterior (entre Colors y Styles): el orden decide qué clave gana
        // si dos diccionarios la definen, y los estilos deben seguir resolviéndose igual.
        ResourceDictionary next = light ? new LightTheme() : new DarkTheme();
        if (merged is IList<ResourceDictionary> list && current is not null)
        {
            list[list.IndexOf(current)] = next;
            return;
        }

        if (current is not null)
        {
            merged.Remove(current);
        }

        merged.Add(next);
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new AppShell()) { Title = "ReelUs" };

        // Al arrancar aún no hay Activity cuando se aplica el tema: los iconos de las barras se
        // ajustan en cuanto existe y cada vez que la app vuelve a primer plano.
        window.Created += (_, _) => Controls.SystemBars.ApplyForTheme();
        window.Resumed += (_, _) => Controls.SystemBars.ApplyForTheme();

        // Startup work runs in the background: neither connectivity nor storage may block launch.
        _ = Task.Run(async () =>
        {
            try
            {
                await _library.ReconcileAsync().ConfigureAwait(false);
                await _auth.InitializeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Background startup task failed");
            }
        });

        return window;
    }
}
