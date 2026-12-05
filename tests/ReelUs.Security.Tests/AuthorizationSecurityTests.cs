using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReelUs.Api.Persistence;
using ReelUs.Contracts;

namespace ReelUs.Security.Tests;

/// <summary>BOLA/IDOR, role and mass-assignment tests with two users (A and B).</summary>
public class AuthorizationSecurityTests(ReelUsApiFactory factory) : IClassFixture<ReelUsApiFactory>
{
    [Fact] // S5
    public async Task S05_User_A_cannot_read_user_B_albums()
    {
        var a = await factory.CreateUserAsync("A");
        var b = await factory.CreateUserAsync("B");
        var albumB = await b.Client.CreateAlbumAsync("Privado de B");

        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/v1/albums/{albumB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/v1/albums/{albumB.Id}/photos")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/v1/albums/{albumB.Id}/members")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.PatchAsJsonAsync($"/api/v1/albums/{albumB.Id}", new UpdateAlbumRequest("pwned"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.DeleteAsync($"/api/v1/albums/{albumB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.PostAsJsonAsync($"/api/v1/albums/{albumB.Id}/invitations", new CreateInvitationRequest(24))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.UploadAsync(albumB.Id, ApiTestHelpers.Jpeg())).StatusCode);

        // Existing-but-foreign and non-existent albums are indistinguishable.
        var missing = await a.Client.GetAsync($"/api/v1/albums/{Guid.NewGuid()}");
        var foreign = await a.Client.GetAsync($"/api/v1/albums/{albumB.Id}");
        Assert.Equal(missing.StatusCode, foreign.StatusCode);
        Assert.Equal(await missing.Content.ReadAsStringAsync().ContinueWith(t => Normalize(t.Result)), Normalize(await foreign.Content.ReadAsStringAsync()));

        var list = await a.Client.GetFromJsonAsync<List<AlbumResponse>>("/api/v1/albums");
        Assert.DoesNotContain(list!, x => x.Id == albumB.Id);
    }

    [Fact] // S6
    public async Task S06_User_A_cannot_download_user_B_photos()
    {
        var a = await factory.CreateUserAsync();
        var b = await factory.CreateUserAsync();
        var albumB = await b.Client.CreateAlbumAsync();
        var photo = await b.Client.UploadOkAsync(albumB.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/v1/albums/{albumB.Id}/photos/{photo.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/v1/albums/{albumB.Id}/photos/{photo.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/api/v1/albums/{albumB.Id}/photos/{photo.Id}/content?variant=thumbnail")).StatusCode);
    }

    [Fact] // S7
    public async Task S07_User_A_cannot_delete_user_B_photos()
    {
        var a = await factory.CreateUserAsync();
        var b = await factory.CreateUserAsync();
        var albumB = await b.Client.CreateAlbumAsync();
        var photo = await b.Client.UploadOkAsync(albumB.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await a.Client.DeleteAsync($"/api/v1/albums/{albumB.Id}/photos/{photo.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.Client.GetAsync($"/api/v1/albums/{albumB.Id}/photos/{photo.Id}/content")).StatusCode);
    }

    [Fact] // S8
    public async Task S08_Member_cannot_modify_album_permissions()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var other = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        await owner.Client.JoinAsync(member.Client, album.Id);
        await owner.Client.JoinAsync(other.Client, album.Id);
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.DeleteAsync($"/api/v1/albums/{album.Id}/members/{other.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.DeleteAsync($"/api/v1/albums/{album.Id}/members/{owner.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.PostAsJsonAsync($"/api/v1/albums/{album.Id}/invitations", new CreateInvitationRequest(24))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.GetAsync($"/api/v1/albums/{album.Id}/invitations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.DeleteAsync($"/api/v1/albums/{album.Id}/invitations/{invitation.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.PatchAsJsonAsync($"/api/v1/albums/{album.Id}", new UpdateAlbumRequest("x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.Client.DeleteAsync($"/api/v1/albums/{album.Id}")).StatusCode);
    }

    [Fact] // S9
    public async Task S09_Member_cannot_become_owner_by_manipulating_requests()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var invitation = await owner.Client.CreateInvitationAsync(album.Id);

        // Extra "role" in the accept payload is refused outright.
        var forged = await member.Client.PostAsJsonAsync("/api/v1/invitations/accept", new { token = invitation.Token, role = "Owner" });
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        var accept = await member.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token));
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        // Owner can't be changed via PATCH, and members can't PATCH at all.
        var patch = await member.Client.PatchAsJsonAsync($"/api/v1/albums/{album.Id}", new { name = "x", ownerId = member.Id });
        Assert.Equal(HttpStatusCode.BadRequest, patch.StatusCode);

        var asSeen = await member.Client.GetFromJsonAsync<AlbumResponse>($"/api/v1/albums/{album.Id}");
        Assert.Equal(AlbumRole.Member, asSeen!.MyRole);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(owner.Id, await db.Albums.Where(x => x.Id == album.Id).Select(x => x.OwnerId).SingleAsync());
    }

    [Fact] // S10
    public async Task S10_Member_cannot_delete_other_members_photos()
    {
        var owner = await factory.CreateUserAsync();
        var m1 = await factory.CreateUserAsync();
        var m2 = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        await owner.Client.JoinAsync(m1.Client, album.Id);
        await owner.Client.JoinAsync(m2.Client, album.Id);

        var ownersPhoto = await owner.Client.UploadOkAsync(album.Id);
        var m2Photo = await m2.Client.UploadOkAsync(album.Id);

        Assert.Equal(HttpStatusCode.Forbidden, (await m1.Client.DeleteAsync($"/api/v1/albums/{album.Id}/photos/{m2Photo.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await m1.Client.DeleteAsync($"/api/v1/albums/{album.Id}/photos/{ownersPhoto.Id}")).StatusCode);
    }

    [Fact] // S15
    public async Task S15_Sql_injection_in_album_data_is_stored_as_plain_text()
    {
        var user = await factory.CreateUserAsync();
        const string payload = "x'); DROP TABLE \"SharedAlbums\"; --";
        var album = await user.Client.CreateAlbumAsync(payload);
        var fetched = await user.Client.GetFromJsonAsync<AlbumResponse>($"/api/v1/albums/{album.Id}");
        Assert.Equal(payload, fetched!.Name);

        // Table still exists and works.
        Assert.NotEmpty((await user.Client.GetFromJsonAsync<List<AlbumResponse>>("/api/v1/albums"))!);

        // Injection attempt through the invitation token: 43 chars incl. quotes.
        string evil = "' OR '1'='1' --" + new string('a', 28);
        var accept = await user.Client.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(evil));
        Assert.Equal(HttpStatusCode.NotFound, accept.StatusCode);
    }

    [Fact] // S16
    public async Task S16_Manipulated_routes_do_not_reach_the_file_system()
    {
        var user = await factory.CreateUserAsync();
        var album = await user.Client.CreateAlbumAsync();
        var photo = await user.Client.UploadOkAsync(album.Id);

        string[] paths =
        [
            $"/api/v1/albums/{album.Id}/photos/..%2F..%2F..%2Fetc%2Fpasswd/content",
            $"/api/v1/albums/..%2F..%2F/photos/{photo.Id}/content",
            $"/api/v1/albums/{album.Id}/photos/{photo.Id}/content?variant=../../../appsettings.json",
            $"/api/v1/albums/{album.Id}/photos/{photo.Id}/content?variant=..%5C..%5Cweb.config",
        ];

        foreach (var path in paths)
        {
            var response = await user.Client.GetAsync(path);
            Assert.True(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.BadRequest, $"{path} → {(int)response.StatusCode}");
            Assert.NotEqual("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        }

        Assert.False(ReelUs.Api.Infrastructure.Storage.StorageKeys.IsValid("photos/../../secrets.json"));
        Assert.False(ReelUs.Api.Infrastructure.Storage.StorageKeys.IsValid("quarantine/..\\x.bin"));
    }

    [Fact] // S24
    public async Task S24_DTOs_reject_privileged_properties()
    {
        var user = await factory.CreateUserAsync();
        var create = await user.Client.PostAsJsonAsync("/api/v1/albums", new { name = "x", ownerId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);

        var profile = await user.Client.PatchAsJsonAsync("/api/v1/users/me", new { displayName = "x", emailConfirmed = true, id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, profile.StatusCode);

        var album = await user.Client.CreateAlbumAsync();
        var invitation = await user.Client.PostAsJsonAsync($"/api/v1/albums/{album.Id}/invitations", new { expiresInHours = 24, albumId = Guid.NewGuid(), tokenHash = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, invitation.StatusCode);
    }

    [Fact] // S26
    public async Task S26_Photo_cannot_be_fetched_through_another_album_id()
    {
        var user = await factory.CreateUserAsync();
        var albumA = await user.Client.CreateAlbumAsync("A");
        var albumB = await user.Client.CreateAlbumAsync("B");
        var photoInA = await user.Client.UploadOkAsync(albumA.Id);

        // The user is a member of both albums, but the photo does not belong to B.
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync($"/api/v1/albums/{albumB.Id}/photos/{photoInA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync($"/api/v1/albums/{albumB.Id}/photos/{photoInA.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.DeleteAsync($"/api/v1/albums/{albumB.Id}/photos/{photoInA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await user.Client.GetAsync($"/api/v1/albums/{albumA.Id}/photos/{photoInA.Id}/content")).StatusCode);
    }

    [Fact] // S27
    public async Task S27_Expelled_member_loses_access()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        await owner.Client.JoinAsync(member.Client, album.Id);
        var photo = await owner.Client.UploadOkAsync(album.Id);
        Assert.Equal(HttpStatusCode.OK, (await member.Client.GetAsync($"/api/v1/albums/{album.Id}/photos/{photo.Id}/content")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/v1/albums/{album.Id}/members/{member.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync($"/api/v1/albums/{album.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync($"/api/v1/albums/{album.Id}/photos/{photo.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.UploadAsync(album.Id, ApiTestHelpers.Jpeg())).StatusCode);
    }

    [Fact]
    public async Task Owner_cannot_be_expelled_or_leave()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Client.DeleteAsync($"/api/v1/albums/{album.Id}/members/{owner.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await owner.Client.PostAsync($"/api/v1/albums/{album.Id}/leave", null)).StatusCode);
    }

    private static string Normalize(string problemJson) =>
        System.Text.RegularExpressions.Regex.Replace(problemJson, "\"traceId\":\"[^\"]*\"", string.Empty);
}
