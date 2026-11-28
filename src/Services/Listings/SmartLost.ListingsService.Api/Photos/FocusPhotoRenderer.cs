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

        int w = bitmap.Width;
        int h = bitmap.Height;
        SKEncodedOrigin origin = codec.EncodedOrigin;
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int uprightWidth = swap ? h : w;
        int uprightHeight = swap ? w : h;
        int left = box is null ? 0 : (int)((long)uprightWidth * box.Left / 1000);
        int top = box is null ? 0 : (int)((long)uprightHeight * box.Top / 1000);
        int right = box is null ? uprightWidth : (int)((((long)uprightWidth * box.Right) + 999) / 1000);
        int bottom = box is null ? uprightHeight : (int)((((long)uprightHeight * box.Bottom) + 999) / 1000);

        // Use the same coordinate transform for the preview and for slicing the original pixels.
        (float a, float b, float x, float c, float d, float y) = origin switch
        {
            SKEncodedOrigin.TopRight => (-1, 0, w, 0, 1, 0),
            SKEncodedOrigin.BottomRight => (-1, 0, w, 0, -1, h),
            SKEncodedOrigin.BottomLeft => (1, 0, 0, 0, -1, h),
            SKEncodedOrigin.LeftTop => (0, 1, 0, 1, 0, 0),
            SKEncodedOrigin.RightTop => (0, -1, h, 1, 0, 0),
            SKEncodedOrigin.RightBottom => (0, -1, h, -1, 0, w),
            SKEncodedOrigin.LeftBottom => (0, 1, 0, -1, 0, w),
            _ => (1, 0, 0, 0, 1, 0)
        };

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
        var transform = new SKMatrix
        {
            ScaleX = a * sx,
            SkewX = b * sx,
            TransX = (x - left) * sx,
            SkewY = c * sy,
            ScaleY = d * sy,
            TransY = (y - top) * sy,
            Persp2 = 1
        };
        canvas.Concat(in transform);
        canvas.DrawBitmap(bitmap, 0, 0);
        using SKData? encoded = output.Encode(SKEncodedImageFormat.Jpeg, 92);
        return encoded?.ToArray();
    }
}
