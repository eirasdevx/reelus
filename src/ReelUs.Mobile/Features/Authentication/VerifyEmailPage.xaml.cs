namespace ReelUs.Mobile.Features.Authentication;

public partial class VerifyEmailPage : ContentPage
{
    public VerifyEmailPage(VerifyEmailViewModel vm)
    {
        InitializeComponent();
        BindingContext = vm;
    }
}
