namespace ReelUs.Mobile.Features.Gallery;

public partial class GalleryPage : ContentPage
{
    private readonly GalleryViewModel _vm;

    public GalleryPage(GalleryViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await _vm.LoadAsync();
    }
}
