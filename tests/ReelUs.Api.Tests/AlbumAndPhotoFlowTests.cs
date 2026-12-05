using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Contracts;
using ReelUs.Core.Imaging;

namespace ReelUs.Api.Tests;

public class AlbumAndPhotoFlowTests(ReelUsApiFactory factory) : IClassFixture<ReelUsApiFactory>
{
    [Fact]
    public async Task Owner_creates_album_invites_member_and_both_share_photos()
    {
        var owner = await factory.CreateUserAsync("Owner");
        var friend = await factory.CreateUserAsync("Friend");

        var album = await owner.Client.CreateAlbumAsync("Viaje a Lugo");
        Assert.Equal(AlbumRole.Owner, album.MyRole);

        await owner.Client.JoinAsync(friend.Client, album.Id);

        var friendAlbums = await friend.Client.GetFromJsonAsync<List<AlbumResponse>>("/api/v1/albums");
        var shared = Assert.Single(friendAlbums!);
        Assert.Equal(AlbumRole.Member, shared.MyRole);
        Assert.Equal("Owner", shared.OwnerDisplayName);

        var p1 = await owner.Client.UploadOkAsync(album.Id);
        var p2 = await friend.Client.UploadOkAsync(album.Id, ApiTestHelpers.Png());

        var list = await friend.Client.GetFromJsonAsync<PagedResponse<PhotoResponse>>($"/api/v1/albums/{album.Id}/photos");
        Assert.Equal(2, list!.Total);
        Assert.Contains(list.Items, p => p.Id == p2.Id && p.IsMine);
        Assert.Contains(list.Items, p => p.Id == p1.Id && !p.IsMine);

        var members = await friend.Client.GetFromJsonAsync<List<MemberResponse>>($"/api/v1/albums/{album.Id}/members");
        Assert.Equal(2, members!.Count);
        // Other members' emails are never exposed.
        string raw = await (await friend.Client.GetAsync($"/api/v1/albums/{album.Id}/members")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(owner.Email, raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Uploaded_photos_are_reencoded_jpeg_without_gps_and_with_safe_headers()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var photo = await owner.Client.UploadOkAsync(album.Id, ApiTestHelpers.JpegWithGps());

        var response = await owner.Client.GetAsync($"/api/v1/albums/{album.Id}/photos/{photo.Id}/content");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Contains("sandbox", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);

        byte[] bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(ImageFormatKind.Jpeg, ImageInspector.DetectFormat(bytes));
        Assert.False(ApiTestHelpers.ContainsAscii(bytes, "GPSLatitude"));
        Assert.False(ApiTestHelpers.ContainsAscii(bytes, "Exif"));

        var thumb = await owner.Client.GetAsync($"/api/v1/albums/{album.Id}/photos/{photo.Id}/content?variant=thumbnail");
        var thumbInfo = ImageInspector.Inspect(await thumb.Content.ReadAsByteArrayAsync(), ImageLimits.RemoteUpload);
        Assert.True(Math.Max(thumbInfo.Width, thumbInfo.Height) <= 512);
    }

    [Fact]
    public async Task Png_upload_is_converted_to_jpeg()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var photo = await owner.Client.UploadOkAsync(album.Id, ApiTestHelpers.Png(300, 200));
        Assert.Equal((300, 200), (photo.Width, photo.Height));
        var bytes = await owner.Client.GetByteArrayAsync($"/api/v1/albums/{album.Id}/photos/{photo.Id}/content");
        Assert.Equal(ImageFormatKind.Jpeg, ImageInspector.DetectFormat(bytes));
    }

    [Fact]
    public async Task Member_deletes_own_photo_and_owner_deletes_any_photo()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        await owner.Client.JoinAsync(member.Client, album.Id);

        var mine = await member.Client.UploadOkAsync(album.Id);
        var another = await member.Client.UploadOkAsync(album.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.DeleteAsync($"/api/v1/albums/{album.Id}/photos/{mine.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/v1/albums/{album.Id}/photos/{another.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.GetAsync($"/api/v1/albums/{album.Id}/photos/{another.Id}/content")).StatusCode);
    }

    [Fact]
    public async Task Owner_cannot_leave_member_can_leave_and_owner_can_rename_and_delete()
    {
        var owner = await factory.CreateUserAsync();
        var member = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        await owner.Client.JoinAsync(member.Client, album.Id);

        Assert.Equal(HttpStatusCode.Conflict, (await owner.Client.PostAsync($"/api/v1/albums/{album.Id}/leave", null)).StatusCode);

        var rename = await owner.Client.PatchAsJsonAsync($"/api/v1/albums/{album.Id}", new UpdateAlbumRequest("Nuevo nombre"));
        Assert.Equal("Nuevo nombre", (await rename.Content.ReadFromJsonAsync<AlbumResponse>())!.Name);

        Assert.Equal(HttpStatusCode.NoContent, (await member.Client.PostAsync($"/api/v1/albums/{album.Id}/leave", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.GetAsync($"/api/v1/albums/{album.Id}")).StatusCode);

        await owner.Client.UploadOkAsync(album.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/v1/albums/{album.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.Client.GetAsync($"/api/v1/albums/{album.Id}")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Photos.AnyAsync(p => p.AlbumId == album.Id));
    }

    [Fact]
    public async Task Revoked_and_listed_invitations_have_correct_status()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var inv = await owner.Client.CreateInvitationAsync(album.Id);
        Assert.Equal(43, inv.Token.Length);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.Client.DeleteAsync($"/api/v1/albums/{album.Id}/invitations/{inv.Id}")).StatusCode);
        var list = await owner.Client.GetFromJsonAsync<List<InvitationResponse>>($"/api/v1/albums/{album.Id}/invitations");
        Assert.Equal(InvitationStatus.Revoked, Assert.Single(list!).Status);

        // The raw token is never stored — only its SHA-256.
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.Invitations.SingleAsync(i => i.Id == inv.Id);
        Assert.NotEqual(inv.Token, stored.TokenHash);
        Assert.Equal(64, stored.TokenHash.Length);
    }

    [Fact]
    public async Task Album_quota_is_enforced()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Simulate a nearly full user quota (2 GiB default).
        db.Photos.Add(new SharedPhoto
        {
            Id = Guid.NewGuid(), AlbumId = album.Id, UploaderId = owner.Id, ClientUploadId = Guid.NewGuid(),
            Status = PhotoStatus.Published, SizeBytes = 2L * 1024 * 1024 * 1024, CreatedUtc = DateTime.UtcNow,
        });
        await db.SaveChangesAsync();

        var response = await owner.Client.UploadAsync(album.Id, ApiTestHelpers.Jpeg());
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Missing_idempotency_key_is_rejected()
    {
        var owner = await factory.CreateUserAsync();
        var album = await owner.Client.CreateAlbumAsync();
        var form = new MultipartFormDataContent { { new ByteArrayContent(ApiTestHelpers.Jpeg()), "file", "a.jpg" } };
        var response = await owner.Client.PostAsync($"/api/v1/albums/{album.Id}/photos", form);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Health_live_is_public_and_ready_is_internal_only()
    {
        using var anon = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/health/live")).StatusCode);
        // TestServer requests have no remote IP → treated as external → hidden.
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/health/ready")).StatusCode);
    }
}
