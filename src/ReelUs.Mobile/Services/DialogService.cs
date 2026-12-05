namespace ReelUs.Mobile.Services;

public interface IDialogService
{
    Task AlertAsync(string title, string message);
    Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Cancelar");
    Task<string?> PromptAsync(string title, string message, string? initialValue = null, int maxLength = 60);
    Task<string?> ChooseAsync(string title, params string[] options);
}

public sealed class DialogService : IDialogService
{
    private static Page? CurrentPage => Shell.Current?.CurrentPage ?? Application.Current?.Windows.FirstOrDefault()?.Page;

    public Task AlertAsync(string title, string message) =>
        MainThread.InvokeOnMainThreadAsync(() => CurrentPage?.DisplayAlertAsync(title, message, "Aceptar") ?? Task.CompletedTask);

    public Task<bool> ConfirmAsync(string title, string message, string accept, string cancel = "Cancelar") =>
        MainThread.InvokeOnMainThreadAsync(() => CurrentPage?.DisplayAlertAsync(title, message, accept, cancel) ?? Task.FromResult(false));

    public Task<string?> PromptAsync(string title, string message, string? initialValue = null, int maxLength = 60) =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var page = CurrentPage;
            if (page is null)
            {
                return null;
            }

            return (string?)await page.DisplayPromptAsync(title, message, "Aceptar", "Cancelar", maxLength: maxLength, initialValue: initialValue ?? string.Empty);
        });

    public Task<string?> ChooseAsync(string title, params string[] options) =>
        MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var page = CurrentPage;
            if (page is null)
            {
                return null;
            }

            string? choice = await page.DisplayActionSheetAsync(title, "Cancelar", null, options);
            return options.Contains(choice) ? choice : null;
        });
}
