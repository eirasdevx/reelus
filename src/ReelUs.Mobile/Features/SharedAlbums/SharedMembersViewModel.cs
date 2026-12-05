using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ReelUs.Mobile.Controls;
using ReelUs.Mobile.Services;
using ReelUs.Mobile.Services.Remote;

namespace ReelUs.Mobile.Features.SharedAlbums;

/// <summary>Una persona del carrete y cuántos disparos lleva (lo que se mira para saber quién falta).</summary>
public sealed class MemberItem(MemberRow member, bool isOwner, bool isMe, int shots, int limit)
{
    public string DisplayName { get; } = isMe ? $"{member.Name} (tú)" : member.Name;
    public string RoleText { get; } = isOwner ? "Creó el carrete" : "Dentro";
    public string Shots { get; } = $"{shots}/{limit}";
    public bool HasNotShot { get; } = shots == 0;
}

/// <summary>
/// La gente del carrete. Se entra SOLO con el código de 6 (igual que en la web): no hay
/// invitaciones personales ni expulsiones; el código se comparte desde aquí.
/// </summary>
public sealed partial class SharedMembersViewModel(CarretesClient carretes) : ViewModelBase, IQueryAttributable
{
    private Guid _albumId;

    public ObservableCollection<MemberItem> Members { get; } = [];

    [ObservableProperty]
    public partial string Code { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool CanShare { get; set; }

    public async void ApplyQueryAttributes(IDictionary<string, object> query)
    {
        if (!Routes.TryGetGuid(query, "id", out _albumId))
        {
            await Shell.Current.GoToAsync("..");
            return;
        }

        await LoadAsync();
    }

    [RelayCommand]
    public Task LoadAsync() => RunBusyAsync(async () =>
    {
        var album = await carretes.GetAlbumAsync(_albumId);
        if (!album.Ok || album.Value is null)
        {
            ErrorMessage = album.Error;
            return;
        }

        var a = album.Value;
        Name = a.Name;
        Code = a.Code;
        CanShare = !a.IsDeleted;
        Members.Clear();
        foreach (var m in a.Members ?? [])
        {
            Members.Add(new MemberItem(m, m.Uid == a.OwnerId, m.Uid == carretes.MyId, a.CountFor(m.Uid), a.PhotoLimit));
        }
    });

    [RelayCommand]
    private Task ShareCodeAsync() => MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareTextRequest
    {
        Title = "Carrete compartido",
        Text = $"Únete a mi carrete «{Name}». Código: {Code}\nEntra con ese código desde la app ReelUs o desde la web.",
    }));
}
