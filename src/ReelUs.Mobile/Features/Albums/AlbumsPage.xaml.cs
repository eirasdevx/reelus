namespace ReelUs.Mobile.Features.Albums;

public partial class AlbumsPage : ContentPage
{
    private readonly AlbumsViewModel _vm;

    public AlbumsPage(AlbumsViewModel vm)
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
