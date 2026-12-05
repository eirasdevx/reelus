namespace ReelUs.Mobile.Features.Albums;

public partial class AlbumDetailPage : ContentPage
{
    private readonly AlbumDetailViewModel _vm;
    private bool _loadedOnce;

    public AlbumDetailPage(AlbumDetailViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        // Refresh after returning from the photo picker.
        if (_loadedOnce)
        {
            await _vm.LoadAsync();
        }

        _loadedOnce = true;
    }
}
