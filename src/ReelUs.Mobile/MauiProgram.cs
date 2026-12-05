using CommunityToolkit.Maui;
using Microsoft.Extensions.Logging;
using ReelUs.Core.Imaging;
using ReelUs.Core.Interfaces;
using ReelUs.Mobile.Features.Albums;
using ReelUs.Mobile.Features.Authentication;
using ReelUs.Mobile.Features.Camera;
using ReelUs.Mobile.Features.Gallery;
using ReelUs.Mobile.Features.Settings;
using ReelUs.Mobile.Features.SharedAlbums;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Local;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkitCamera()
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

        // Los campos van dentro de un Border "Field" (filo y radio propios, como en
        // Carretazo): se quita el subrayado/borde nativo para no pintar dos marcos.
        Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping("ReelUsFieldChrome", (handler, _) =>
        {
#if ANDROID
            handler.PlatformView.BackgroundTintList =
                Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent);
#elif WINDOWS
            handler.PlatformView.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
#endif
        });

#if DEBUG
        builder.Logging.AddDebug();
        builder.Logging.SetMinimumLevel(LogLevel.Debug);
#else
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
#endif
        // Never log HTTP headers (Authorization) from the client.
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.Warning);

        var services = builder.Services;

        // Core
        services.AddSingleton<IPhotoProcessor, PhotoProcessor>();

        // Local (offline-first)
        services.AddSingleton<AppPaths>();
        services.AddSingleton<LocalDatabase>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<PhotoLibraryService>();
        services.AddSingleton<AlbumService>();
        services.AddSingleton<ExportService>();
        services.AddSingleton<IDialogService, DialogService>();

        // Remote
        var apiOptions = ApiOptions.CreateDefault();
        services.AddSingleton(apiOptions);
        services.AddSingleton<TokenStore>();
        services.AddSingleton<AuthService>();
        services.AddTransient<SupabaseKeyHandler>();
        services.AddTransient<AuthenticatedHttpHandler>();
        services.AddHttpClient(AuthService.AnonymousClient, c => ConfigureClient(c, apiOptions, TimeSpan.FromSeconds(30)))
            .AddHttpMessageHandler<SupabaseKeyHandler>();
        services.AddHttpClient(CarretesClient.AuthenticatedClient, c => ConfigureClient(c, apiOptions, TimeSpan.FromSeconds(120)))
            .AddHttpMessageHandler<SupabaseKeyHandler>()
            .AddHttpMessageHandler<AuthenticatedHttpHandler>();
        services.AddSingleton<CarretesClient>();

        // Pages + view models
        services.AddTransient<CameraPage>().AddTransient<CameraViewModel>();
        services.AddTransient<GalleryPage>().AddTransient<GalleryViewModel>();
        services.AddTransient<ImportPhotoPage>().AddTransient<ImportPhotoViewModel>();
        services.AddTransient<PhotoDetailPage>().AddTransient<PhotoDetailViewModel>();
        services.AddTransient<AlbumsPage>().AddTransient<AlbumsViewModel>();
        services.AddTransient<AlbumDetailPage>().AddTransient<AlbumDetailViewModel>();
        services.AddTransient<PhotoPickerPage>().AddTransient<PhotoPickerViewModel>();
        services.AddTransient<SharedAlbumsPage>().AddTransient<SharedAlbumsViewModel>();
        services.AddTransient<SharedAlbumDetailPage>().AddTransient<SharedAlbumDetailViewModel>();
        services.AddTransient<SharedAlbumCreatePage>().AddTransient<SharedAlbumCreateViewModel>();
        services.AddTransient<SharedMembersPage>().AddTransient<SharedMembersViewModel>();
        services.AddTransient<SharedPhotoPage>().AddTransient<SharedPhotoViewModel>();
        services.AddTransient<LoginPage>().AddTransient<LoginViewModel>();
        services.AddTransient<RegisterPage>().AddTransient<RegisterViewModel>();
        services.AddTransient<VerifyEmailPage>().AddTransient<VerifyEmailViewModel>();
        services.AddTransient<ResetPasswordPage>().AddTransient<ResetPasswordViewModel>();
        services.AddTransient<ProfilePage>().AddTransient<ProfileViewModel>();

        return builder.Build();
    }

    private static void ConfigureClient(HttpClient client, ApiOptions options, TimeSpan timeout)
    {
        // TLS validation is left to the OS defaults. It is NEVER relaxed.
        client.BaseAddress = options.BaseUri;
        client.Timeout = timeout;
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        client.DefaultRequestVersion = System.Net.HttpVersion.Version20;
    }
}
