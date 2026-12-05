using SkiaSharp;
using SmartLost.Contracts.Listings;

namespace SmartLost.ListingsService.Api.Photos;

public static class FocusPhotoRenderer
{
    public static byte[]? Render(byte[] bytes, FocusBox? box = null)
    {
        if (box is not null && !box.IsValid())
        {
            return null;
        }
        using var input = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(input);
        if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
            (long)codec.Info.Width * codec.Info.Height > 16_000_000)
        {
            return null;
        }
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null)
        {
            return null;
        }

        var orientation = PhotoOrientation.From(codec.EncodedOrigin, bitmap.Width, bitmap.Height);
        int uprightWidth = orientation.Width;
        int uprightHeight = orientation.Height;
        int left = box is null ? 0 : (int)((long)uprightWidth * box.Left / 1000);
        int top = box is null ? 0 : (int)((long)uprightHeight * box.Top / 1000);
        int right = box is null ? uprightWidth : (int)((((long)uprightWidth * box.Right) + 999) / 1000);
        int bottom = box is null ? uprightHeight : (int)((((long)uprightHeight * box.Bottom) + 999) / 1000);

        int cropWidth = right - left;
        int cropHeight = bottom - top;
        double scale = Math.Min(Math.Min(1d, 4096d / Math.Max(cropWidth, cropHeight)),
            Math.Sqrt(4_000_000d / ((long)cropWidth * cropHeight)));
        int width = Math.Max(1, (int)(cropWidth * scale));
        int height = Math.Max(1, (int)(cropHeight * scale));
        // Extreme aspect ratios can round one side up to one pixel.
        width = Math.Min(width, 4_000_000 / height);
        float sx = (float)width / cropWidth;
        float sy = (float)height / cropHeight;
        using var output = new SKBitmap(width, height);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.White);
        canvas.Scale(sx, sy);
        canvas.Translate(-left, -top);
        SKMatrix transform = orientation.Transform;
        canvas.Concat(in transform);
        canvas.DrawBitmap(bitmap, 0, 0);
        using SKData? encoded = output.Encode(SKEncodedImageFormat.Jpeg, 92);
        return encoded?.ToArray();
    }
}
