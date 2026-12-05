using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ReelUs.Api.Infrastructure.Storage;
using ReelUs.Api.Persistence;
using ReelUs.Api.Persistence.Entities;
using ReelUs.Contracts;

namespace ReelUs.Security.Tests;

/// <summary>Malicious-file handling. No real malware is used — only the EICAR test string.</summary>
public class UploadSecurityTests(ReelUsApiFactory factory) : IClassFixture<ReelUsApiFactory>
{
    [Fact] // S17
    public async Task S17_Executable_renamed_as_jpeg_is_rejected()
    {
        var (user, album) = await SetupAsync();
        var response = await user.Client.UploadAsync(album.Id, ApiTestHelpers.FakeExecutableAsJpeg(), fileName: "holiday.jpg", contentType: "image/jpeg");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        await AssertNothingPublishedAsync(album.Id);
    }

    [Theory] // S17 (other active content)
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"/>", "image.svg", "image/svg+xml")]
    [InlineData("<html><script>alert(1)</script></html>", "photo.jpg", "image/jpeg")]
    [InlineData("%PDF-1.7\n1 0 obj", "photo.png", "image/png")]
    public async Task Active_or_document_content_is_rejected(string body, string name, string contentType)
    {
        var (user, album) = await SetupAsync();
        var response = await user.Client.UploadAsync(album.Id, System.Text.Encoding.UTF8.GetBytes(body), fileName: name, contentType: contentType);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact] // S18
    public async Task S18_Corrupt_file_is_rejected()
    {
        var (user, album) = await SetupAsync();
        byte[] jpeg = ApiTestHelpers.Jpeg();
        var truncated = jpeg[..(jpeg.Length / 3)];
        var response = await user.Client.UploadAsync(album.Id, truncated);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await AssertNothingPublishedAsync(album.Id);
    }

    [Fact] // S19
    public async Task S19_File_over_size_limit_is_rejected()
    {
        var (user, album) = await SetupAsync();
        byte[] big = new byte[(15 * 1024 * 1024) + 4096];
        ApiTestHelpers.Jpeg().CopyTo(big, 0);
        var response = await user.Client.UploadAsync(album.Id, big);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact] // S20
    public async Task S20_Image_with_excessive_dimensions_is_rejected_before_decoding()
    {
        var (user, album) = await SetupAsync();
        var response = await user.Client.UploadAsync(album.Id, ApiTestHelpers.PngHeaderClaiming(30_000, 30_000), contentType: "image/png");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        await AssertNothingPublishedAsync(album.Id);
    }

    [Fact] // S21
    public async Task S21_Quarantined_photo_cannot_be_downloaded_or_listed()
    {
        var (user, album) = await SetupAsync();
        var photoId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var storage = scope.ServiceProvider.GetRequiredService<IObjectStorage>();
            string key = StorageKeys.Quarantine(photoId);
            await storage.PutAsync(StorageArea.Quarantine, key, ApiTestHelpers.Jpeg(), "application/octet-stream", CancellationToken.None);
            db.Photos.Add(new SharedPhoto
            {
                Id = photoId, AlbumId = album.Id, UploaderId = user.Id, ClientUploadId = Guid.NewGuid(),
                Status = PhotoStatus.Quarantined, QuarantineKey = key, SizeBytes = 1, CreatedUtc = DateTime.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync($"/api/v1/albums/{album.Id}/photos/{photoId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await user.Client.GetAsync($"/api/v1/albums/{album.Id}/photos/{photoId}/content")).StatusCode);
        var list = await user.Client.GetFromJsonAsync<PagedResponse<PhotoResponse>>($"/api/v1/albums/{album.Id}/photos");
        Assert.DoesNotContain(list!.Items, p => p.Id == photoId);
    }

    [Fact] // S22
    public async Task S22_File_flagged_by_scanner_is_never_published()
    {
        var (user, album) = await SetupAsync();
        var response = await user.Client.UploadAsync(album.Id, ApiTestHelpers.JpegWithEicarTestString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var photo = await db.Photos.SingleAsync(p => p.AlbumId == album.Id);
        Assert.Equal(PhotoStatus.Rejected, photo.Status);
        Assert.Equal("Malware", photo.RejectionReason);
        Assert.Null(photo.ContentKey);
        Assert.Null(photo.QuarantineKey); // quarantine copy removed
        Assert.True(await db.AuditEvents.AnyAsync(e => e.EventType == "upload.malware_detected" && e.ResourceId == album.Id));
        await AssertNothingPublishedAsync(album.Id);
    }

    [Fact] // S28
    public async Task S28_Retried_upload_with_same_key_does_not_duplicate()
    {
        var (user, album) = await SetupAsync();
        var key = Guid.NewGuid();
        byte[] jpeg = ApiTestHelpers.Jpeg();

        var first = await user.Client.UploadAsync(album.Id, jpeg, key);
        var retry = await user.Client.UploadAsync(album.Id, jpeg, key);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        var a = await first.Content.ReadFromJsonAsync<PhotoResponse>();
        var b = await retry.Content.ReadFromJsonAsync<PhotoResponse>();
        Assert.Equal(a!.Id, b!.Id);

        var list = await user.Client.GetFromJsonAsync<PagedResponse<PhotoResponse>>($"/api/v1/albums/{album.Id}/photos");
        Assert.Equal(1, list!.Total);
    }

    [Fact]
    public async Task Rejected_upload_retry_returns_the_same_rejection()
    {
        var (user, album) = await SetupAsync();
        var key = Guid.NewGuid();
        var first = await user.Client.UploadAsync(album.Id, ApiTestHelpers.JpegWithEicarTestString(), key);
        var retry = await user.Client.UploadAsync(album.Id, ApiTestHelpers.JpegWithEicarTestString(), key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, first.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, retry.StatusCode);
    }

    private async Task<(ReelUsApiFactory.TestUser User, AlbumResponse Album)> SetupAsync()
    {
        var user = await factory.CreateUserAsync();
        var album = await user.Client.CreateAlbumAsync();
        return (user, album);
    }

    private async Task AssertNothingPublishedAsync(Guid albumId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Photos.AnyAsync(p => p.AlbumId == albumId && p.Status == PhotoStatus.Published));
        string dir = Path.Combine(factory.StorageRoot, "published-area", "photos", albumId.ToString("N"));
        Assert.True(!Directory.Exists(dir) || Directory.GetFiles(dir).Length == 0);
    }
}
