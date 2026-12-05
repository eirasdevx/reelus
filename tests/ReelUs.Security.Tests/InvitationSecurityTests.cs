using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReelUs.Api.Persistence;
using ReelUs.Contracts;

namespace ReelUs.Security.Tests;

public class InvitationSecurityTests(ReelUsApiFactory factory) : IClassFixture<ReelUsApiFactory>
{
    [Fact] // S11
    public async Task S11_Expired_invitation_is_rejected()
    {
        var owner = await factory.CreateUserAsync();
        var guest = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id, hours: 1);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Invitations.Where(i => i.Id == invitation.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.ExpiresUtc, DateTime.UtcNow.AddMinutes(-1)));
        }

        var accept = await guest.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token));
        Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await guest.Client.GetAsync($"/api/v1/albums/{album.Id}")).StatusCode);
    }

    [Fact] // S12
    public async Task S12_Revoked_invitation_is_rejected()
    {
        var owner = await factory.CreateUserAsync();
        var guest = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);
        await owner.Client.DeleteAsync($"/api/v1/albums/{album.Id}/invitations/{invitation.Id}");

        var accept = await guest.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token));
        Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
    }

    [Fact] // S13
    public async Task S13_Used_invitation_cannot_be_reused()
    {
        var owner = await factory.CreateUserAsync();
        var first = await factory.CreateUserAsync();
        var second = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);

        Assert.Equal(HttpStatusCode.OK, (await first.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await second.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token))).StatusCode);
    }

    [Fact] // S14
    public async Task S14_Concurrent_acceptance_consumes_invitation_exactly_once()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);
        var guests = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => factory.CreateUserAsync()));

        var responses = await Task.WhenAll(guests.Select(g =>
            g.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var members = await owner.Client.GetFromJsonAsync<List<MemberResponse>>($"/api/v1/albums/{album.Id}/members");
        Assert.Equal(2, members!.Count);
    }

    [Fact]
    public async Task Invitation_is_invalid_when_creator_is_no_longer_owner()
    {
        var owner = await factory.CreateUserAsync();
        var guest = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.AlbumMembers.Where(m => m.AlbumId == album.Id && m.UserId == owner.Id)
                .ExecuteUpdateAsync(u => u.SetProperty(m => m.Role, AlbumRole.Member));
        }

        var accept = await guest.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token));
        Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
    }

    [Fact]
    public async Task Invitation_cannot_be_revoked_through_another_album()
    {
        var owner = await factory.CreateUserAsync();
        var attacker = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);
        var attackerAlbum = await attacker.Client.CreateAlbumAsync();

        var revoke = await attacker.Client.DeleteAsync($"/api/v1/albums/{attackerAlbum.Id}/invitations/{invitation.Id}");
        Assert.Equal(HttpStatusCode.NotFound, revoke.StatusCode);

        var list = await owner.Client.GetFromJsonAsync<List<InvitationResponse>>($"/api/v1/albums/{album.Id}/invitations");
        Assert.Equal(InvitationStatus.Active, Assert.Single(list!).Status);
    }

    [Fact]
    public async Task Album_id_is_not_an_access_code()
    {
        var owner = await factory.CreateUserAsync();
        var guest = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        // Using the album id (or anything 43-char-ish derived from it) as token must fail.
        string fake = (album.Id.ToString("N") + album.Id.ToString("N"))[..43];
        var accept = await guest.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(fake));
        Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
    }
}
