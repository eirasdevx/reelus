namespace ReelUs.Mobile.Features.Gallery;

public partial class PhotoDetailPage : ContentPage
{
    public PhotoDetailPage(PhotoDetailViewModel vm)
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
