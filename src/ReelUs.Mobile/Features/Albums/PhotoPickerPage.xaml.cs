namespace ReelUs.Mobile.Features.Albums;

public partial class PhotoPickerPage : ContentPage
{
    public PhotoPickerPage(PhotoPickerViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
