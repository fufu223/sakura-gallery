using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.SceneGallery;

internal static class SceneImages
{
    private static readonly SemaphoreSlim slots = new(3);
    private const string PackPrefix = "pack://application:,,,/";

    /// <summary>在后台只读解码本地路径或打包资源，返回可跨线程显示的图像。</summary>
    /// <param name="location">本地绝对路径或 application pack URI。</param>
    /// <param name="edge">解码的最长边像素，零表示保持原像素。</param>
    /// <param name="token">离开视口、翻图或卸载时取消排队与结果交付。</param>
    internal static async Task<BitmapSource> ReadAsync(string location, int edge, CancellationToken token)
    {
        await slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Decode(location, edge, token), token).ConfigureAwait(false);
        }
        finally
        {
            slots.Release();
        }
    }

    private static BitmapSource Decode(string location, int edge, CancellationToken token)
    {
        using var stream = Open(location);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (edge > 0)
        {
            // 先只读首帧尺寸，竖长图、横幅的缩略图都以长边为限。
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            int width = frame.PixelWidth;
            int height = frame.PixelHeight;
            stream.Position = 0;
            if (Math.Max(width, height) > edge)
            {
                if (width >= height)
                {
                    image.DecodePixelWidth = edge;
                }
                else
                {
                    image.DecodePixelHeight = edge;
                }
            }
        }
        token.ThrowIfCancellationRequested();
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        token.ThrowIfCancellationRequested();
        return image;
    }

    private static Stream Open(string location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            throw new IOException("这张画片缺少图片路径。");
        }
        if (location.StartsWith(PackPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(location, UriKind.Absolute);
            return Application.GetResourceStream(uri)?.Stream ?? throw new FileNotFoundException("未找到应用内的原画资源。");
        }
        if (!Path.IsPathFullyQualified(location))
        {
            throw new IOException("图片来源需要本地绝对路径或应用内资源地址。");
        }
        return new FileStream(location, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }
}
