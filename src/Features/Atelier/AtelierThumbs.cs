using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace PrismShelf.Atelier;

/// <summary>
/// 画集原型的缩略图来源。解码在后台线程进行，结果冻结后交回界面线程；
/// 每个尺寸档的 JPEG 副本写入个人数据目录的 <c>atelier-thumbs</c>，原图目录保持只读。
/// </summary>
internal static class AtelierThumbs
{
    /// <summary>行内小图的长边像素。</summary>
    public const int Small = 560;

    /// <summary>封面与镶嵌主图的长边像素。</summary>
    public const int Large = 1600;

    private const long MemoryBudget = 320L * 1024 * 1024;
    private static readonly SemaphoreSlim Slots = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    private static readonly object Gate = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image)>> Memory = new();
    private static readonly LinkedList<(string Key, BitmapSource Image)> Recent = new();
    private static long memoryBytes;
    private static readonly string CacheFolder = Path.Combine(
        Environment.GetEnvironmentVariable("PRISMSHELF_DATA") is { Length: > 0 } isolated
            ? isolated
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismShelf"),
        "atelier-thumbs");

    /// <summary>取得指定长边档位的缩略图，命中内存或磁盘副本时不读原图。</summary>
    /// <exception cref="OperationCanceledException">令牌取消时抛出。</exception>
    /// <remarks>原图损坏时异常向调用方传播，调用方保留占位底色。</remarks>
    public static async Task<BitmapSource> GetAsync(AtelierPiece piece, int edge, CancellationToken token)
    {
        string key = $"{piece.FilePath}|{edge}";
        lock (Gate)
        {
            if (Memory.TryGetValue(key, out var node))
            {
                Recent.Remove(node);
                Recent.AddFirst(node);
                return node.Value.Image;
            }
        }

        await Slots.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var image = await Task.Run(() => Produce(piece, edge), token);
            Remember(key, image);
            return image;
        }
        finally
        {
            Slots.Release();
        }
    }

    /// <summary>为沉浸鉴赏读取原图，长边超过 <paramref name="maxEdge"/> 时缩小解码。不写磁盘副本。</summary>
    public static Task<BitmapSource> FullAsync(AtelierPiece piece, int maxEdge, CancellationToken token) =>
        Task.Run(() => Decode(piece.FilePath, piece, maxEdge), token);

    private static BitmapSource Produce(AtelierPiece piece, int edge)
    {
        var info = new FileInfo(piece.FilePath);
        string name = Hash($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{edge}") + ".jpg";
        string cached = Path.Combine(CacheFolder, name[..2], name);
        if (File.Exists(cached))
        {
            try
            {
                return Decode(cached, null, 0);
            }
            catch (Exception error) when (error is IOException or NotSupportedException or FileFormatException)
            {
                // 副本写到一半或被外部损坏时删掉重建，原图不受影响。
                TryDelete(cached);
            }
        }

        var image = Decode(piece.FilePath, piece, edge);
        TryWrite(cached, image);
        return image;
    }

    private static BitmapSource Decode(string path, AtelierPiece? piece, int edge)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (piece is not null && edge > 0 && Math.Max(piece.Width, piece.Height) is var longEdge && (longEdge == 0 || longEdge > edge))
        {
            if (piece.Height > piece.Width) image.DecodePixelHeight = edge;
            else image.DecodePixelWidth = edge;
        }

        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static void TryWrite(string path, BitmapSource image)
    {
        string temp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(temp)) encoder.Save(stream);
            File.Move(temp, path, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            // 写副本失败只影响下次启动速度，本次已解码的图照常显示。
            TryDelete(temp);
        }
    }

    private static void Remember(string key, BitmapSource image)
    {
        lock (Gate)
        {
            if (Memory.ContainsKey(key)) return;
            var node = Recent.AddFirst((key, image));
            Memory[key] = node;
            memoryBytes += Cost(image);
            while (memoryBytes > MemoryBudget && Recent.Last is { } last && last != node)
            {
                Recent.RemoveLast();
                Memory.Remove(last.Value.Key);
                memoryBytes -= Cost(last.Value.Image);
            }
        }
    }

    private static long Cost(BitmapSource image) => (long)image.PixelWidth * image.PixelHeight * 4;

    private static string Hash(string text) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
