using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using SkiaSharp;
using SmartLost.BuildingBlocks.AspNetCore.Authentication;
using SmartLost.ListingsService.Application.Dtos;
using SmartLost.ListingsService.Domain.Entities;
using SmartLost.ListingsService.Domain.Enums;
using SmartLost.ListingsService.Infrastructure.Persistence;
using Xunit;

namespace SmartLost.ListingsService.UnitTests;

public sealed class DraftUploadTests
{
    [Fact]
    public async Task BrowserWritesRequireSameOriginAndCurrentCookieOwner()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        var owner = Guid.NewGuid();
        var token = new JwtSecurityToken("AuthService", "AuthService", [new Claim("sub", owner.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.SigningKey)), SecurityAlgorithms.HmacSha256));
        string jwt = new JwtSecurityTokenHandler().WriteToken(token);
        using var bitmap = new SKBitmap(2, 2);
        using SKData image = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        byte[] bytes = image.ToArray();

        using HttpResponseMessage noOptIn = await Upload("http://localhost", owner, browserMode: false);
        using HttpResponseMessage otherOrigin = await Upload("http://other.example", owner, browserMode: true);
        using HttpResponseMessage staleTab = await Upload("http://localhost", Guid.NewGuid(), browserMode: true);
        Assert.Equal(HttpStatusCode.Unauthorized, noOptIn.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, otherOrigin.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, staleTab.StatusCode);

        using HttpResponseMessage accepted = await Upload("http://localhost", owner, browserMode: true);
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        await using ListingsDbContext db = factory.CreateDbContext();
        Assert.Equal(owner, (await db.Listings.SingleAsync()).AuthorId);

        async Task<HttpResponseMessage> Upload(string origin, Guid expectedOwner, bool browserMode)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "/api/listings/drafts")
            {
                Content = Form("Lost", bytes)
            };
            request.Headers.Add("Origin", origin);
            request.Headers.Add("Cookie", $"{BrowserSessionTransport.AccessCookieName}={jwt}");
            request.Headers.Add(BrowserSessionTransport.UserHeaderName, expectedOwner.ToString());
            if (browserMode)
            {
                request.Headers.Add(BrowserSessionTransport.HeaderName, "browser");
            }
            return await client.SendAsync(request);
        }
    }

    [Theory]
    [InlineData("Found", SKEncodedImageFormat.Png, "image/png")]
    [InlineData("Lost", SKEncodedImageFormat.Jpeg, "image/jpeg")]
    public async Task OwnerCanUploadAndOnlyInternalReaderCanRetrieveExactRevision(string type, SKEncodedImageFormat format, string mediaType)
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        var owner = Guid.NewGuid();
        using var bitmap = new SKBitmap(2, 2);
        using SKData image = bitmap.Encode(format, 90);
        byte[] bytes = format == SKEncodedImageFormat.Jpeg ? AddJpegExif(image.ToArray()) : image.ToArray();
        const string Route = "/api/listings/drafts";
        using HttpResponseMessage anonymous = await client.PostAsync(Route, Form(type, bytes));
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        var token = new JwtSecurityToken("AuthService", "AuthService", [new Claim("sub", owner.ToString())],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(factory.SigningKey)), SecurityAlgorithms.HmacSha256));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
        using HttpResponseMessage invalid = await client.PostAsync(Route, Form(type, [1, 2, 3]));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using HttpResponseMessage empty = await client.PostAsync(Route, Form(type, []));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        using HttpResponseMessage response = await client.PostAsync(Route, Form(type, bytes));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        DraftCreatedDto draft = (await response.Content.ReadFromJsonAsync<DraftCreatedDto>())!;
        using ListingsDbContext db = factory.CreateDbContext();
        Listing saved = await db.Listings.SingleAsync();
        Assert.Equal(owner, saved.AuthorId);
        Assert.Equal(type, saved.Type.ToString());
        Assert.Equal(ListingState.Draft, saved.State);
        Assert.Equal(draft.ListingId, saved.Id);
        string path = $"/internal/listings/{draft.ListingId}/photos/{draft.PhotoId}/revisions/";
        async Task<HttpContext> Read(int port, int revision, string key) => await factory.Server.SendAsync(context =>
        {
            context.Connection.LocalPort = port;
            context.Request.Path = path + revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
            context.Request.Headers["X-Listings-Photo-Key"] = key;
        });
        Assert.Equal(404, (await Read(8080, 1, factory.PhotoReadKey)).Response.StatusCode);
        Assert.Equal(401, (await Read(8082, 1, "incorrect")).Response.StatusCode);
        Assert.Equal(404, (await Read(8082, 2, factory.PhotoReadKey)).Response.StatusCode);
        HttpContext download = await Read(8082, draft.PhotoRevision, factory.PhotoReadKey);
        Assert.Equal(200, download.Response.StatusCode);
        Assert.Equal(mediaType, download.Response.ContentType);
        using var content = new MemoryStream();
        await download.Response.Body.CopyToAsync(content);
        Assert.Equal(bytes, content.ToArray());
    }

    [Theory]
    [InlineData(SKEncodedImageFormat.Jpeg, "image/jpeg")]
    [InlineData(SKEncodedImageFormat.Png, "image/png")]
    public async Task PublicPhotoFollowsListingVisibilityAndProvidesASmallerBoardImage(SKEncodedImageFormat format, string mediaType)
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        using var bitmap = new SKBitmap(960, 640);
        bitmap.Erase(SKColors.Transparent);
        using SKData encoded = bitmap.Encode(format, 90);
        byte[] bytes = format == SKEncodedImageFormat.Png ? AddPngText(encoded.ToArray()) : encoded.ToArray();
        Listing listing = AddDraftWithPhoto(db, mediaType, bytes);
        await db.SaveChangesAsync();
        string url = $"/api/listings/{listing.Id}/photo";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + "?preview=true")).StatusCode);

        Publish(listing);
        await db.SaveChangesAsync();
        using HttpResponseMessage full = await client.GetAsync(url);
        full.EnsureSuccessStatusCode();
        Assert.Equal(mediaType, full.Content.Headers.ContentType?.MediaType);
        byte[] fullBytes = await full.Content.ReadAsByteArrayAsync();
        using var display = SKBitmap.Decode(fullBytes);
        Assert.NotNull(display);
        Assert.Equal((960, 640), (display.Width, display.Height));
        if (format == SKEncodedImageFormat.Png)
        {
            Assert.Equal(0, display.GetPixel(0, 0).Alpha);
            Assert.Equal(-1, fullBytes.AsSpan().IndexOf("private test metadata"u8));
        }
        using HttpResponseMessage preview = await client.GetAsync(url + "?preview=true");
        preview.EnsureSuccessStatusCode();
        Assert.Equal("image/jpeg", preview.Content.Headers.ContentType?.MediaType);
        using var thumbnail = SKBitmap.Decode(await preview.Content.ReadAsByteArrayAsync());
        Assert.Equal(480, thumbnail.Width);
        Assert.Equal(320, thumbnail.Height);

        listing.Withdraw(listing.AuthorId, listing.Revision);
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(url + "?preview=true")).StatusCode);
    }

    [Theory]
    [InlineData(false, SKEncodedOrigin.TopLeft, "RBGY")]
    [InlineData(false, SKEncodedOrigin.TopRight, "BRYG")]
    [InlineData(false, SKEncodedOrigin.BottomRight, "YGBR")]
    [InlineData(false, SKEncodedOrigin.BottomLeft, "GYRB")]
    [InlineData(false, SKEncodedOrigin.LeftTop, "RGBY")]
    [InlineData(false, SKEncodedOrigin.RightTop, "GRYB")]
    [InlineData(false, SKEncodedOrigin.RightBottom, "YBGR")]
    [InlineData(false, SKEncodedOrigin.LeftBottom, "BYRG")]
    [InlineData(true, SKEncodedOrigin.RightTop, "GRYB")]
    public async Task PublicJpegRemovesStoredExifAndKeepsTheImageUpright(bool preview, SKEncodedOrigin origin, string quadrants)
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        using var bitmap = new SKBitmap(80, 40);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Red);
            using var paint = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(40, 0, 40, 20, paint);
            paint.Color = SKColors.Lime;
            canvas.DrawRect(0, 20, 40, 20, paint);
            paint.Color = SKColors.Yellow;
            canvas.DrawRect(40, 20, 40, 20, paint);
        }
        using SKData encoded = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        byte[] original = AddJpegExif(encoded.ToArray(), origin);
        using var originalData = SKData.CreateCopy(original);
        using var originalCodec = SKCodec.Create(originalData);
        Assert.Equal(origin, originalCodec.EncodedOrigin);
        Listing listing = AddDraftWithPhoto(db, "image/jpeg", original);
        Publish(listing);
        await db.SaveChangesAsync();

        string url = $"/api/listings/{listing.Id}/photo" + (preview ? "?preview=true" : "");
        using HttpResponseMessage response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        Assert.Equal("image/jpeg", response.Content.Headers.ContentType?.MediaType);
        byte[] display = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(-1, display.AsSpan().IndexOf("Exif\0\0"u8));
        using var displayData = SKData.CreateCopy(display);
        using var codec = SKCodec.Create(displayData);
        Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
        Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);
        using var upright = SKBitmap.Decode(codec);
        Assert.Equal(origin >= SKEncodedOrigin.LeftTop ? (40, 80) : (80, 40), (upright.Width, upright.Height));
        int x = upright.Width / 4;
        int y = upright.Height / 4;
        Assert.Equal(quadrants[0], PixelColor(upright.GetPixel(x, y)));
        Assert.Equal(quadrants[1], PixelColor(upright.GetPixel(3 * x, y)));
        Assert.Equal(quadrants[2], PixelColor(upright.GetPixel(x, 3 * y)));
        Assert.Equal(quadrants[3], PixelColor(upright.GetPixel(3 * x, 3 * y)));
    }

    [Fact]
    public async Task PublicPhotoDoesNotReturnAnUnreadableStoredPayload()
    {
        using ListingsApiFactory factory = new(seed: false);
        using HttpClient client = factory.CreateClient();
        using ListingsDbContext db = factory.CreateDbContext();
        Listing listing = AddDraftWithPhoto(db, "image/jpeg", [0xff, 0xd8]);
        Publish(listing);
        await db.SaveChangesAsync();

        string url = $"/api/listings/{listing.Id}/photo";
        using HttpResponseMessage full = await client.GetAsync(url);
        using HttpResponseMessage preview = await client.GetAsync(url + "?preview=true");
        Assert.Equal(HttpStatusCode.NotFound, full.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, preview.StatusCode);
    }

    private static char PixelColor(SKColor color)
    {
        return (color.Red > 200, color.Green > 200, color.Blue > 200) switch
        {
            (true, false, false) => 'R',
            (false, true, false) => 'G',
            (false, false, true) => 'B',
            (true, true, false) => 'Y',
            _ => '?'
        };
    }

    private static Listing AddDraftWithPhoto(ListingsDbContext db, string mediaType, byte[] bytes)
    {
        var owner = Guid.NewGuid();
        var listing = Listing.CreateDraft(owner, SmartLost.Contracts.Listings.ListingType.Lost);
        listing.ReplacePhoto(owner, listing.Revision, Photo.Create("test/photo", mediaType, bytes.Length));
        new DraftPhotoStore(db).Add(listing, bytes);
        return listing;
    }

    private static void Publish(Listing listing)
    {
        Guid owner = listing.AuthorId;
        listing.UpdateDetails(owner, listing.Revision, "Backpack", "Blue", "Campus", new DateOnly(2025, 1, 1), DateTime.UtcNow);
        listing.AddCategory(owner, listing.Revision, Category.Create("bags"));
        listing.Publish(owner, listing.Revision, DateTime.UtcNow);
    }

    private static byte[] AddJpegExif(byte[] jpeg, SKEncodedOrigin origin = SKEncodedOrigin.RightTop)
    {
        byte[] exif =
        [
            0xff, 0xe1, 0, 148, 69, 120, 105, 102, 0, 0,
            73, 73, 42, 0, 8, 0, 0, 0, 2, 0,
            // Orientation and the offset of the GPS directory in the TIFF payload.
            18, 1, 3, 0, 1, 0, 0, 0, (byte)origin, 0, 0, 0,
            37, 136, 4, 0, 1, 0, 0, 0, 38, 0, 0, 0, 0, 0, 0, 0,
            // GPS directory with latitude N and longitude E, followed by six rational numbers.
            4, 0,
            1, 0, 2, 0, 2, 0, 0, 0, 78, 0, 0, 0,
            2, 0, 5, 0, 3, 0, 0, 0, 92, 0, 0, 0,
            3, 0, 2, 0, 2, 0, 0, 0, 69, 0, 0, 0,
            4, 0, 5, 0, 3, 0, 0, 0, 116, 0, 0, 0, 0, 0, 0, 0,
            47, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0,
            27, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0
        ];
        return [.. jpeg.AsSpan(0, 2), .. exif, .. jpeg.AsSpan(2)];
    }

    private static byte[] AddPngText(byte[] png)
    {
        // A tEXt chunk with a precomputed CRC, inserted after the PNG signature and IHDR chunk.
        return
        [
            .. png.AsSpan(0, 33),
            0, 0, 0, 29, .. "tEXtComment\0private test metadata"u8, 84, 255, 145, 71,
            .. png.AsSpan(33)
        ];
    }

    private static MultipartFormDataContent Form(string type, byte[] bytes)
    {
        return new MultipartFormDataContent
        {
            { new StringContent(type), "type" },
            { new ByteArrayContent(bytes), "photo", "photo" }
        };
    }
}
