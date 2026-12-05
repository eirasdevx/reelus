using System.Net.Http.Headers;
using System.Net.Http.Json;
using ReelUs.Contracts;
using SkiaSharp;

namespace ReelUs.Tests.Shared;

public static class ApiTestHelpers
{
    public static async Task<AlbumResponse> CreateAlbumAsync(this HttpClient client, string name = "Verano")
    {
        var response = await client.PostAsJsonAsync("/api/v1/albums", new CreateAlbumRequest(name));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AlbumResponse>())!;
    }

    public static async Task<InvitationCreatedResponse> CreateInvitationAsync(this HttpClient owner, Guid albumId, int hours = 72)
    {
        var response = await owner.PostAsJsonAsync($"/api/v1/albums/{albumId}/invitations", new CreateInvitationRequest(hours));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<InvitationCreatedResponse>())!;
    }

    public static async Task JoinAsync(this HttpClient owner, HttpClient member, Guid albumId)
    {
        var invitation = await owner.CreateInvitationAsync(albumId);
        var accept = await member.PostAsJsonAsync("/api/v1/invitations/accept", new AcceptInvitationRequest(invitation.Token));
        accept.EnsureSuccessStatusCode();
    }

    public static Task<HttpResponseMessage> UploadAsync(this HttpClient client, Guid albumId, byte[] content, Guid? idempotencyKey = null, string fileName = "photo.jpg", string contentType = "image/jpeg")
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/albums/{albumId}/photos") { Content = form };
        request.Headers.Add(ApiHeaders.IdempotencyKey, (idempotencyKey ?? Guid.NewGuid()).ToString());
        return client.SendAsync(request);
    }

    public static async Task<PhotoResponse> UploadOkAsync(this HttpClient client, Guid albumId, byte[]? content = null)
    {
        var response = await client.UploadAsync(albumId, content ?? Jpeg());
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Upload failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        return (await response.Content.ReadFromJsonAsync<PhotoResponse>())!;
    }

    public static byte[] Jpeg(int width = 640, int height = 480) => Encode(width, height, SKEncodedImageFormat.Jpeg);

    public static byte[] Png(int width = 320, int height = 200) => Encode(width, height, SKEncodedImageFormat.Png);

    private static byte[] Encode(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(new SKColor(200, 120, 60));
            using var paint = new SKPaint { Color = new SKColor(30, 90, 160) };
            canvas.DrawRect(width / 4f, height / 4f, width / 2f, height / 2f, paint);
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    /// <summary>A valid JPEG with an APP1 Exif/GPS segment injected after SOI.</summary>
    public static byte[] JpegWithGps()
    {
        byte[] jpeg = Jpeg();
        byte[] payload = [.. "Exif\0\0"u8, .. "GPSLatitude=40.4168;GPSLongitude=-3.7038"u8];
        int len = payload.Length + 2;
        return [.. jpeg[..2], 0xFF, 0xE1, (byte)(len >> 8), (byte)(len & 0xFF), .. payload, .. jpeg[2..]];
    }

    /// <summary>
    /// A valid JPEG followed by the standard EICAR antivirus TEST string (not malware).
    /// Assembled at runtime so the test source itself is not flagged by antivirus software.
    /// </summary>
    public static byte[] JpegWithEicarTestString()
    {
        string eicar = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$" + "EICAR-STANDARD-" + "ANTIVIRUS-TEST-FILE!$H+H*";
        return [.. Jpeg(), .. System.Text.Encoding.ASCII.GetBytes(eicar)];
    }

    public static byte[] FakeExecutableAsJpeg()
    {
        var bytes = new byte[2048];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        return bytes;
    }

    public static byte[] PngHeaderClaiming(uint width, uint height)
    {
        var b = new byte[64];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(8), 13);
        "IHDR"u8.CopyTo(b.AsSpan(12));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), height);
        b[24] = 8;
        b[25] = 6;
        return b;
    }

    public static bool ContainsAscii(byte[] haystack, string needle) =>
        haystack.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(needle)) >= 0;
}
