namespace ReelUs.Mobile.Features.SharedAlbums;

public partial class SharedAlbumCreatePage : ContentPage
{
    public SharedAlbumCreatePage(SharedAlbumCreateViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
