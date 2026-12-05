using CommunityToolkit.Mvvm.ComponentModel;
using ReelUs.Core.Imaging;

namespace ReelUs.Mobile.Controls;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotBusy))]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? ErrorMessage { get; set; }

    public bool IsNotBusy => !IsBusy;
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>Runs an operation with a busy flag, preventing re-entrancy (double taps).</summary>
    protected async Task RunBusyAsync(Func<Task> action)
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            await action();
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>A film/lens/style chip.</summary>
public sealed partial class SelectableOption(string id, string name, string description, Action<SelectableOption> onSelected) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public string Description { get; } = description;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Select() => onSelected(this);
}

public static class ProfileNames
{
    public static string Film(string id) => ProfileCatalog.FindFilm(id)?.DisplayName ?? "—";
    public static string Lens(string id) => ProfileCatalog.FindLens(id)?.DisplayName ?? "—";
    public static string Style(string id) => ProfileCatalog.FindStyle(id)?.DisplayName ?? "—";
}
