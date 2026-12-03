using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlassDesk.Services;

/// <summary>
/// 反光预计算：图标加载时一次性生成“翻转 + 渐隐 + 柔化”的小位图，以及主色采样。
/// 渲染线程只做几何变换（ScaleTransform），绝不重采样颜色、也不做实时 BlurEffect。
/// </summary>
internal static class ReflectionFactory
{
    /// <summary>
    /// 生成倒影位图：垂直翻转 + 由上到下 55% → 0% 的 alpha 渐隐 + 一维盒式柔化。
    /// </summary>
    public static ImageSource? CreateReflection(ImageSource? icon, int widthPx, int heightPx, double topOpacity = 0.55)
        => CreateReflectionCore(icon as BitmapSource, widthPx, heightPx, topOpacity);

    private static ImageSource? CreateReflectionCore(BitmapSource? icon, int widthPx, int heightPx, double topOpacity)
    {
        var source = ToBgra32(icon);
        if (source is null || widthPx <= 0 || heightPx <= 0) return null;

        var scaleX = widthPx / (double)source.PixelWidth;
        var scaleY = heightPx / (double)source.PixelHeight;

        // 翻转 + 缩放：直接生成目标尺寸的直通位图
        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(scaleX, -scaleY));
        transform.Children.Add(new TranslateTransform(0, heightPx));

        var flipped = new TransformedBitmap(source, transform);

        var bitmap = new WriteableBitmap(widthPx, heightPx, 96, 96, PixelFormats.Bgra32, null);
        bitmap.Lock();

        try
        {
            var stride = widthPx * 4;
            var pixels = new byte[stride * heightPx];

            var converted = new FormatConvertedBitmap(flipped, PixelFormats.Bgra32, null, 0);
            converted.CopyPixels(pixels, stride, 0);

            // 渐隐：顶部 topOpacity，向下线性衰减到 0
            for (var y = 0; y < heightPx; y++)
            {
                var fade = topOpacity * (1.0 - y / (double)heightPx);
                var row = y * stride;

                for (var x = 0; x < widthPx; x++)
                {
                    var index = row + x * 4;
                    var alpha = pixels[index + 3] * fade;
                    pixels[index + 3] = (byte)(alpha < 0 ? 0 : alpha > 255 ? 255 : alpha);
                }
            }

            BoxBlur(pixels, widthPx, heightPx, 2);

            bitmap.WritePixels(new Int32Rect(0, 0, widthPx, heightPx), pixels, stride, 0);
        }
        finally
        {
            bitmap.Unlock();
        }

        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>主色：取图标缩略图的加权平均色（偏饱和、偏亮的像素权重更高）。</summary>
    public static Color SampleDominantColor(ImageSource? icon)
        => SampleDominantColorCore(icon as BitmapSource);

    private static Color SampleDominantColorCore(BitmapSource? icon)
    {
        var source = ToBgra32(icon);
        if (source is null) return Color.FromRgb(0x7A, 0x9B, 0xF0);

        try
        {
            var small = new TransformedBitmap(source, new ScaleTransform(8.0 / source.PixelWidth, 8.0 / source.PixelHeight));
            var converted = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);

            var width = Math.Max(1, converted.PixelWidth);
            var height = Math.Max(1, converted.PixelHeight);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            converted.CopyPixels(pixels, stride, 0);

            double r = 0, g = 0, b = 0, weight = 0;

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var i = y * stride + x * 4;
                    var a = pixels[i + 3];
                    if (a < 40) continue;

                    var max = Math.Max(pixels[i + 2], Math.Max(pixels[i + 1], pixels[i]));
                    var min = Math.Min(pixels[i + 2], Math.Min(pixels[i + 1], pixels[i]));
                    var saturation = max - min;

                    var w = 0.15 + saturation / 255.0 * 0.85;
                    r += pixels[i + 2] * w;
                    g += pixels[i + 1] * w;
                    b += pixels[i] * w;
                    weight += w;
                }
            }

            if (weight <= 0) return Color.FromRgb(0x7A, 0x9B, 0xF0);

            return Color.FromRgb(
                (byte)Math.Min(255, r / weight),
                (byte)Math.Min(255, g / weight),
                (byte)Math.Min(255, b / weight));
        }
        catch
        {
            return Color.FromRgb(0x7A, 0x9B, 0xF0);
        }
    }

    private static BitmapSource? ToBgra32(BitmapSource? icon)
    {
        if (icon is null) return null;

        try
        {
            return icon.Format == PixelFormats.Bgra32
                ? icon
                : new FormatConvertedBitmap(icon, PixelFormats.Bgra32, null, 0);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>一维盒式模糊（先横后纵），只在小位图上跑一次。</summary>
    private static void BoxBlur(byte[] pixels, int width, int height, int radius)
    {
        if (radius <= 0 || width <= 1 || height <= 1) return;

        var temp = new byte[pixels.Length];

        // 横向
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var r = 0; var g = 0; var b = 0; var a = 0; var count = 0;

                for (var k = -radius; k <= radius; k++)
                {
                    var sx = x + k;
                    if (sx < 0 || sx >= width) continue;

                    var i = (y * width + sx) * 4;
                    b += pixels[i]; g += pixels[i + 1]; r += pixels[i + 2]; a += pixels[i + 3];
                    count++;
                }

                var o = (y * width + x) * 4;
                temp[o] = (byte)(b / count);
                temp[o + 1] = (byte)(g / count);
                temp[o + 2] = (byte)(r / count);
                temp[o + 3] = (byte)(a / count);
            }
        }

        // 纵向
        for (var x = 0; x < width; x++)
        {
            for (var y = 0; y < height; y++)
            {
                var r = 0; var g = 0; var b = 0; var a = 0; var count = 0;

                for (var k = -radius; k <= radius; k++)
                {
                    var sy = y + k;
                    if (sy < 0 || sy >= height) continue;

                    var i = (sy * width + x) * 4;
                    b += temp[i]; g += temp[i + 1]; r += temp[i + 2]; a += temp[i + 3];
                    count++;
                }

                var o = (y * width + x) * 4;
                pixels[o] = (byte)(b / count);
                pixels[o + 1] = (byte)(g / count);
                pixels[o + 2] = (byte)(r / count);
                pixels[o + 3] = (byte)(a / count);
            }
        }
    }
}

