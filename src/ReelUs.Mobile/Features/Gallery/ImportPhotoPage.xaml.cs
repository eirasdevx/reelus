namespace ReelUs.Mobile.Features.Gallery;

public partial class ImportPhotoPage : ContentPage
{
    private readonly ImportPhotoViewModel _vm;

    public ImportPhotoPage(ImportPhotoViewModel vm)
    {
        InitializeComponent();
        BindingContext = _vm = vm;
    }

    protected override void OnNavigatedTo(NavigatedToEventArgs args)
    {
        base.OnNavigatedTo(args);
        _vm.Activate();
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        _vm.Release();
    }

    protected override bool OnBackButtonPressed() => _vm.IsBusy || base.OnBackButtonPressed();
}
