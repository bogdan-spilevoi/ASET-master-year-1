using SkiaSharp;
using SmartLost.ListingsService.Application.Dtos;

namespace SmartLost.ListingsService.Api.Photos;

internal static class PublicListingPhotoRenderer
{
    private const int MaximumPixels = 16_000_000;
    private const int PreviewMaximumEdge = 480;

    public static PhotoContentDto? Render(byte[] bytes, bool preview)
    {
        using var input = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(input);
        if (codec is null || codec.EncodedFormat is not (SKEncodedImageFormat.Jpeg or SKEncodedImageFormat.Png) ||
            codec.Info.Width <= 0 || codec.Info.Height <= 0 || (long)codec.Info.Width * codec.Info.Height > MaximumPixels)
        {
            return null;
        }

        // Decode to pixels in a standard color space so the new file cannot carry uploaded metadata.
        using var colorSpace = SKColorSpace.CreateSrgb();
        var pixelInfo = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul, colorSpace);
        using var pixels = new SKBitmap(pixelInfo);
        IntPtr pixelBuffer = pixels.GetPixels();
        if (pixelBuffer == IntPtr.Zero || codec.GetPixels(pixelInfo, pixelBuffer) != SKCodecResult.Success)
        {
            return null;
        }

        if (!preview && codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
        {
            return Encode(pixels, codec.EncodedFormat, 95);
        }

        var orientation = PhotoOrientation.From(codec.EncodedOrigin, pixels.Width, pixels.Height);
        double scale = preview ? Math.Min(1d, (double)PreviewMaximumEdge / Math.Max(orientation.Width, orientation.Height)) : 1d;
        int width = Math.Max(1, (int)Math.Round(orientation.Width * scale));
        int height = Math.Max(1, (int)Math.Round(orientation.Height * scale));
        SKEncodedImageFormat format = preview ? SKEncodedImageFormat.Jpeg : codec.EncodedFormat;

        using var output = new SKBitmap(pixelInfo.WithSize(width, height));
        using var canvas = new SKCanvas(output);
        canvas.Clear(format == SKEncodedImageFormat.Jpeg ? SKColors.White : SKColors.Transparent);
        canvas.Scale((float)width / orientation.Width, (float)height / orientation.Height);
        SKMatrix transform = orientation.Transform;
        canvas.Concat(in transform);
        using var image = SKImage.FromBitmap(pixels);
        canvas.DrawImage(image, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        return Encode(output, format, preview ? 80 : 95);
    }

    private static PhotoContentDto? Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality)
    {
        using SKData? encoded = bitmap.Encode(format, quality);
        return encoded is null ? null : new PhotoContentDto(format == SKEncodedImageFormat.Png ? "image/png" : "image/jpeg", encoded.ToArray());
    }
}
