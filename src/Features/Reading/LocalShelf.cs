using System.IO;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Reading;

internal sealed record ShelfFile(string? Path, string Name);

internal static class LocalShelf
{
    /// <summary>限制源像素和显示长边，立即复制位图，使调用方随后可以关闭流。</summary>
    internal static BitmapSource Decode(Stream stream, int longEdge)
    {
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        int width = frame.PixelWidth;
        int height = frame.PixelHeight;
        if (width <= 0 || height <= 0 || (long)width * height > 48000000)
        {
            throw new InvalidDataException("图片尺寸超出阅读范围。");
        }
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (Math.Max(width, height) > longEdge)
        {
            if (width >= height)
            {
                bitmap.DecodePixelWidth = longEdge;
            }
            else
            {
                bitmap.DecodePixelHeight = longEdge;
            }
        }
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }
}
