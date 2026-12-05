namespace ReelUs.Mobile.Features.SharedAlbums;

public partial class SharedAlbumsPage : ContentPage
{
    private readonly SharedAlbumsViewModel _vm;

    public SharedAlbumsPage(SharedAlbumsViewModel vm)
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
