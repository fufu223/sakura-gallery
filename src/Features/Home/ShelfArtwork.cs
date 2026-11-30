using System.IO;
using System.Windows;
using System.Windows.Controls;
using PrismShelf.Features.SceneGallery;

namespace PrismShelf.Features.Home;

/// <summary>只在控件挂载时读取分镜、留影或同目录封套，切换作品会丢弃旧图。</summary>
public sealed class ShelfArtwork : Image
{
    private string? address;
    private string? video;
    private int edge = 640;
    private CancellationTokenSource? request;

    /// <summary>创建可在页面卸载时取消读取的图片。</summary>
    public ShelfArtwork()
    {
        Loaded += (_, _) => _ = RefreshAsync();
        Unloaded += (_, _) => request?.Cancel();
    }

    /// <summary>先读取指定图片，再尝试本集同名图和所在目录的公共封套。</summary>
    /// <param name="preferred">应用内资源或用户选定的本地绝对图片路径，可为空。</param>
    /// <param name="videoFile">视频绝对路径，可为空。只查找其所在目录。</param>
    /// <param name="maxEdge">解码最长边的像素上限。</param>
    internal void Show(string? preferred, string? videoFile, int maxEdge)
    {
        if (preferred == address && videoFile == video && maxEdge == edge)
        {
            return;
        }
        address = preferred;
        video = videoFile;
        edge = maxEdge;
        Source = null;
        if (IsLoaded)
        {
            _ = RefreshAsync();
        }
    }

    private async Task RefreshAsync()
    {
        request?.Cancel();
        using var current = new CancellationTokenSource();
        request = current;
        string? file = video;
        int size = edge;
        try
        {
            if (address != null && await TryLoadAsync(address, size, current.Token))
            {
                return;
            }
            if (!string.IsNullOrEmpty(file))
            {
                var covers = await Task.Run(() => FindCovers(file, current.Token), current.Token);
                foreach (string cover in covers)
                {
                    if (await TryLoadAsync(cover, size, current.Token))
                    {
                        return;
                    }
                }
            }
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested)
        {
            // 页面已离开或控件已被复用于另一作品。
        }
        finally
        {
            if (ReferenceEquals(request, current))
            {
                request = null;
            }
        }
    }

    private async Task<bool> TryLoadAsync(string location, int size, CancellationToken token)
    {
        try
        {
            var image = await SceneImages.ReadAsync(location, size, token);
            token.ThrowIfCancellationRequested();
            Source = image;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException or FormatException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static List<string> FindCovers(string file, CancellationToken token)
    {
        List<string> covers = [];
        string? directory = Path.GetDirectoryName(file);
        if (string.IsNullOrEmpty(directory))
        {
            return covers;
        }
        string[] names = [Path.GetFileNameWithoutExtension(file), "cover", "poster", "folder", Path.GetFileName(directory)];
        string[] extensions = [".jpg", ".png", ".jpeg", ".webp", ".bmp"];
        foreach (string name in names.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (string extension in extensions)
            {
                token.ThrowIfCancellationRequested();
                string candidate = Path.Combine(directory, name + extension);
                if (File.Exists(candidate))
                {
                    covers.Add(candidate);
                }
            }
        }
        return covers;
    }
}
