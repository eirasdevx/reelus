namespace ReelUs.Mobile.Features.SharedAlbums;

public partial class SharedPhotoPage : ContentPage
{
    public SharedPhotoPage(SharedPhotoViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }

    // Visor de foto siempre oscuro: iconos claros en la barra de estado también en tema claro.
    protected override void OnAppearing()
    {
        base.OnAppearing();
        Controls.SystemBars.EnterDarkScreen();
    }

    protected override void OnDisappearing()
    {
        Controls.SystemBars.LeaveDarkScreen();
        base.OnDisappearing();
    }
}
