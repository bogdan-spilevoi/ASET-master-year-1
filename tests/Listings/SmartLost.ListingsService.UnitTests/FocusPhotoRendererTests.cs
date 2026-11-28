using SkiaSharp;
using SmartLost.Contracts.Listings;
using SmartLost.ListingsService.Api.Photos;
using Xunit;

namespace SmartLost.ListingsService.UnitTests;

public sealed class FocusPhotoRendererTests
{
    [Fact]
    public void ExifRotationUsesThePreviewCoordinatesForCroppingTheOriginal()
    {
        using var raw = new SKBitmap(80, 40);
        using (var canvas = new SKCanvas(raw))
        {
            canvas.Clear(SKColors.Red);
            using var blue = new SKPaint
            {
                Color = SKColors.Blue
            };
            canvas.DrawRect(40, 0, 40, 40, blue);
        }
        using SKData encoded = raw.Encode(SKEncodedImageFormat.Jpeg, 100);
        byte[] jpeg = encoded.ToArray();
        // EXIF orientation 6 rotates the encoded photo 90 degrees clockwise.
        byte[] exif =
        [
            0xff, 0xe1, 0, 34, 69, 120, 105, 102, 0, 0,
            73, 73, 42, 0, 8, 0, 0, 0, 1, 0,
            18, 1, 3, 0, 1, 0, 0, 0, 6, 0, 0, 0, 0, 0, 0, 0
        ];
        byte[] photo = [.. jpeg.AsSpan(0, 2), .. exif, .. jpeg.AsSpan(2)];
        using var preview = SKBitmap.Decode(FocusPhotoRenderer.Render(photo)!);
        using var crop = SKBitmap.Decode(FocusPhotoRenderer.Render(photo, new FocusBox(0, 500, 1000, 1000))!);

        Assert.Equal((40, 80), (preview.Width, preview.Height));
        Assert.Equal((40, 40), (crop.Width, crop.Height));
        Assert.True(preview.GetPixel(20, 20).Red > 200);
        Assert.True(preview.GetPixel(20, 60).Blue > 200);
        Assert.True(crop.GetPixel(20, 20).Blue > 200);
        Assert.Null(FocusPhotoRenderer.Render(photo, new FocusBox(-1, 0, 50, 50)));
        Assert.Null(FocusPhotoRenderer.Render([0, 1, 2]));
    }
}
