namespace ReelUs.Mobile.Features.SharedAlbums;

public partial class SharedMembersPage : ContentPage
{
    public SharedMembersPage(SharedMembersViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
