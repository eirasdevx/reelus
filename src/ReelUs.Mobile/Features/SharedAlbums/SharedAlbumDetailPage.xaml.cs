namespace ReelUs.Mobile.Features.SharedAlbums;

public partial class SharedAlbumDetailPage : ContentPage
{
    private readonly SharedAlbumDetailViewModel _vm;
    private bool _loadedOnce;

    public SharedAlbumDetailPage(SharedAlbumDetailViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_loadedOnce)
        {
            await _vm.LoadAsync();
        }

        _loadedOnce = true;
    }
}
