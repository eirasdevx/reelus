using ReelUs.Mobile.Features.Albums;
using ReelUs.Mobile.Features.Authentication;
using ReelUs.Mobile.Features.Gallery;
using ReelUs.Mobile.Features.SharedAlbums;

namespace ReelUs.Mobile;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();

        Routing.RegisterRoute(Routes.PhotoDetail, typeof(PhotoDetailPage));
        Routing.RegisterRoute(Routes.ImportPhoto, typeof(ImportPhotoPage));
        Routing.RegisterRoute(Routes.AlbumDetail, typeof(AlbumDetailPage));
        Routing.RegisterRoute(Routes.PhotoPicker, typeof(PhotoPickerPage));
        Routing.RegisterRoute(Routes.SharedAlbums, typeof(SharedAlbumsPage));
        Routing.RegisterRoute(Routes.SharedAlbumDetail, typeof(SharedAlbumDetailPage));
        Routing.RegisterRoute(Routes.SharedAlbumCreate, typeof(SharedAlbumCreatePage));
        Routing.RegisterRoute(Routes.SharedMembers, typeof(SharedMembersPage));
        Routing.RegisterRoute(Routes.SharedPhoto, typeof(SharedPhotoPage));
        Routing.RegisterRoute(Routes.Login, typeof(LoginPage));
        Routing.RegisterRoute(Routes.Register, typeof(RegisterPage));
        Routing.RegisterRoute(Routes.VerifyEmail, typeof(VerifyEmailPage));
        Routing.RegisterRoute(Routes.ResetPassword, typeof(ResetPasswordPage));
    }
}

public static class Routes
{
    public const string Gallery = "//gallery";
    public const string Albums = "//albums";
    public const string Profile = "//profile";
    public const string PhotoDetail = "photo";
    public const string ImportPhoto = "importphoto";
    public const string AlbumDetail = "album";
    public const string PhotoPicker = "pickphotos";
    public const string SharedAlbums = "shared";
    public const string SharedAlbumDetail = "sharedalbum";
    public const string SharedAlbumCreate = "sharedalbumnew";
    public const string SharedMembers = "sharedmembers";
    public const string SharedPhoto = "sharedphoto";
    public const string Login = "login";
    public const string Register = "register";
    public const string VerifyEmail = "verifyemail";
    public const string ResetPassword = "resetpassword";

    /// <summary>Parses navigation parameters strictly: only GUIDs are accepted as identifiers.</summary>
    public static bool TryGetGuid(IDictionary<string, object> query, string key, out Guid value)
    {
        value = Guid.Empty;
        return query.TryGetValue(key, out var raw)
            && raw is string s
            && Guid.TryParse(s, out value)
            && value != Guid.Empty;
    }
}
