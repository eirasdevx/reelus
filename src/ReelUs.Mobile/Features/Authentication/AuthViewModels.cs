using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.Authentication;

// Cuentas de Supabase Auth: las MISMAS que en la web. Confirmar el correo y elegir contraseña
// nueva se hace con el enlace del correo, que abre la web; después se entra aquí con normalidad.

internal static partial class AuthInput
{
    public const int EmailMax = 254;
    public const int PasswordMax = 128;

    public static bool IsEmail(string? value) =>
        value is { Length: > 3 and <= EmailMax } && EmailPattern().IsMatch(value.Trim());

    [GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();
}

public sealed partial class LoginViewModel(AuthService auth) : ViewModelBase
{
    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [RelayCommand]
    private Task LoginAsync() => RunBusyAsync(async () =>
    {
        if (!AuthInput.IsEmail(Email) || string.IsNullOrEmpty(Password))
        {
            ErrorMessage = "Introduce tu email y contraseña.";
            return;
        }

        var result = await auth.LoginAsync(Email, Password);
        Password = string.Empty; // la contraseña no se queda en memoria más de lo necesario
        if (!result.Ok)
        {
            ErrorMessage = result.Error;
            return;
        }

        await Shell.Current.GoToAsync("..");
    });

    [RelayCommand]
    private static Task RegisterAsync() => Shell.Current.GoToAsync(Routes.Register);

    [RelayCommand]
    private Task VerifyAsync() => Shell.Current.GoToAsync($"{Routes.VerifyEmail}?email={Uri.EscapeDataString(Email.Trim())}");

    [RelayCommand]
    private Task ForgotAsync() => Shell.Current.GoToAsync($"{Routes.ResetPassword}?email={Uri.EscapeDataString(Email.Trim())}");
}

public sealed partial class RegisterViewModel(AuthService auth, IDialogService dialogs) : ViewModelBase
{
    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Password { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ConfirmPassword { get; set; } = string.Empty;

    [RelayCommand]
    private Task RegisterAsync() => RunBusyAsync(async () =>
    {
        string name = DisplayName.Trim();
        if (!AuthInput.IsEmail(Email) || name.Length is < 2 or > CarreteRules.ProfileNameMax)
        {
            ErrorMessage = $"Escribe un email válido y un nombre de 2 a {CarreteRules.ProfileNameMax} caracteres.";
            return;
        }

        if (Password.Length < CarreteRules.PasswordMin)
        {
            ErrorMessage = $"La contraseña debe tener al menos {CarreteRules.PasswordMin} caracteres.";
            return;
        }

        if (Password != ConfirmPassword)
        {
            ErrorMessage = "Las contraseñas no coinciden.";
            return;
        }

        var (outcome, error) = await auth.RegisterAsync(Email, Password, name);
        Password = ConfirmPassword = string.Empty;
        switch (outcome)
        {
            case RegisterOutcome.SignedIn:
                await Shell.Current.GoToAsync("../..");
                break;
            case RegisterOutcome.ConfirmEmail:
                await dialogs.AlertAsync("Revisa tu correo",
                    "Te hemos enviado un enlace para confirmar la cuenta. Ábrelo y después entra aquí con tu correo y contraseña.");
                await Shell.Current.GoToAsync("..");
                break;
            default:
                ErrorMessage = error;
                break;
        }
    });
}

/// <summary>Reenviar el correo de confirmación (el enlace se abre en la web).</summary>
public sealed partial class VerifyEmailViewModel(AuthService auth, IDialogService dialogs) : ViewModelBase, IQueryAttributable
{
    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("email", out var e) && e is string email)
        {
            email = Uri.UnescapeDataString(email);
            if (AuthInput.IsEmail(email)) Email = email;
        }
    }

    [RelayCommand]
    private Task ResendAsync() => RunBusyAsync(async () =>
    {
        if (!AuthInput.IsEmail(Email))
        {
            ErrorMessage = "Introduce el email con el que te registraste.";
            return;
        }

        var result = await auth.ResendConfirmationAsync(Email);
        if (!result.Ok)
        {
            ErrorMessage = result.Error;
            return;
        }

        await dialogs.AlertAsync("Correo enviado", "Si hay una cuenta pendiente con ese email, le acaba de llegar el enlace. Mira también en spam.");
        await Shell.Current.GoToAsync("..");
    });
}

/// <summary>
/// Recuperar contraseña. Se responde igual exista o no la cuenta: decir "ese correo no está
/// registrado" delataría qué direcciones tienen cuenta.
/// </summary>
public sealed partial class ResetPasswordViewModel(AuthService auth, IDialogService dialogs) : ViewModelBase, IQueryAttributable
{
    [ObservableProperty]
    public partial string Email { get; set; } = string.Empty;

    public void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (query.TryGetValue("email", out var e) && e is string email)
        {
            email = Uri.UnescapeDataString(email);
            if (AuthInput.IsEmail(email)) Email = email;
        }
    }

    [RelayCommand]
    private Task RequestAsync() => RunBusyAsync(async () =>
    {
        if (!AuthInput.IsEmail(Email))
        {
            ErrorMessage = "Introduce tu email.";
            return;
        }

        var result = await auth.RequestPasswordResetAsync(Email);
        if (!result.Ok)
        {
            ErrorMessage = result.Error;
            return;
        }

        await dialogs.AlertAsync("Mira tu correo",
            "Si hay una cuenta con ese email, le acaba de llegar un enlace para elegir contraseña nueva. Caduca en una hora y solo sirve una vez.");
        await Shell.Current.GoToAsync("..");
    });
}
