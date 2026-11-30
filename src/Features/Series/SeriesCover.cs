using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Series;

/// <summary>为屏幕内的作品卡异步读取同目录的封面图，缩略图脱离文件流后在 UI 线程显示。</summary>
public sealed class SeriesCover : Image
{
    /// <summary>来自当前扫描结果的绝对封面路径；空值保留下层的媒介图标。</summary>
    public static readonly DependencyProperty CoverPathProperty = DependencyProperty.Register(
        nameof(CoverPath), typeof(string), typeof(SeriesCover), new PropertyMetadata(null, OnPathChanged));

    private static readonly SemaphoreSlim slots = new(2);
    private CancellationTokenSource? request;

    /// <summary>设置或获取当前项目在用户媒体目录内的封面路径。</summary>
    public string? CoverPath
    {
        get => (string?)GetValue(CoverPathProperty);
        set => SetValue(CoverPathProperty, value);
    }

    /// <summary>在控件进入或离开视觉树时开始或取消读取。</summary>
    public SeriesCover()
    {
        Loaded += async (_, _) => await RefreshAsync();
        Unloaded += (_, _) => { request?.Cancel(); Source = null; };
    }

    private static async void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var cover = (SeriesCover)d;
        if (cover.IsLoaded) await cover.RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        request?.Cancel();
        Source = null;
        if (CoverPath is not { Length: > 0 } path) return;
        using var current = new CancellationTokenSource();
        request = current;
        var token = current.Token;
        try
        {
            await slots.WaitAsync(token);
            try
            {
                var image = await Task.Run(() => Decode(path), token);
                if (!token.IsCancellationRequested) Source = image;
            }
            finally { slots.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (SeriesPaths.IsPathFailure(ex) || ex is FormatException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // 目录离线或封面损坏时，作品仍可参与手动关联。
        }
        finally { if (request == current) request = null; }
    }

    private static BitmapSource? Decode(string path)
    {
        SeriesPaths.RequireDirectory(Path.GetDirectoryName(path)!);
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (frame.PixelWidth >= frame.PixelHeight) image.DecodePixelWidth = Math.Min(520, frame.PixelWidth);
        else image.DecodePixelHeight = Math.Min(520, frame.PixelHeight);
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
