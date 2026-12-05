using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services.Local;

namespace ReelUs.Mobile.Features.Gallery;

/// <summary>Grid item for a local photo. Tapping invokes the owner's callback.</summary>
public sealed partial class PhotoItem(Guid id, string thumbnailPath, string caption, Func<PhotoItem, Task> onTap) : ObservableObject
{
    public Guid Id { get; } = id;
    public string ThumbnailPath { get; } = thumbnailPath;
    public string Caption { get; } = caption;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    [RelayCommand]
    private Task Tap() => onTap(this);
}

public sealed partial class GalleryViewModel : ViewModelBase
{
    private readonly PhotoLibraryService _library;

    public GalleryViewModel(PhotoLibraryService library)
    {
        _library = library;
        _library.LibraryChanged += (_, _) => MainThread.BeginInvokeOnMainThread(async () => await LoadAsync());
    }

    public ObservableCollection<PhotoItem> Photos { get; } = [];

    [RelayCommand]
    public async Task LoadAsync()
    {
        var photos = await _library.GetAllAsync();
        Photos.Clear();
        foreach (var photo in photos)
        {
            Photos.Add(new PhotoItem(photo.Guid, _library.GetThumbnailPath(photo), ProfileNames.Film(photo.FilmId), OpenAsync));
        }
    }

    [RelayCommand]
    private static Task ImportAsync() => Shell.Current.GoToAsync(Routes.ImportPhoto);

    private static Task OpenAsync(PhotoItem item) =>
        Shell.Current.GoToAsync($"{Routes.PhotoDetail}?id={item.Id:D}");
}
