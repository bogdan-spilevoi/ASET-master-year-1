using SkiaSharp;

namespace SmartLost.ListingsService.Api.Photos;

public static class SuggestionThumbnail
{
    private const int MaximumSide = 320;

    public static byte[]? Render(byte[] bytes)
    {
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
            (long)codec.Info.Width * codec.Info.Height > 16_000_000)
        {
            return null;
        }

        using var image = SKBitmap.Decode(codec);
        if (image is null)
        {
            return null;
        }

        double scale = Math.Min(1d, (double)MaximumSide / Math.Max(image.Width, image.Height));
        var size = new SKImageInfo(Math.Max(1, (int)Math.Round(image.Width * scale)),
            Math.Max(1, (int)Math.Round(image.Height * scale)));
        using SKBitmap? thumbnail = image.Resize(size, new SKSamplingOptions(SKFilterMode.Linear));
        using SKData? encoded = thumbnail?.Encode(SKEncodedImageFormat.Png, 90);
        return encoded?.ToArray();
    }
}
