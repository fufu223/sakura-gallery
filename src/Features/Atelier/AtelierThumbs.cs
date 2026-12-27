using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace PrismShelf.Atelier;

/// <summary>
/// 画集原型的缩略图来源。解码在后台线程进行，结果冻结后交回界面线程；
/// 按 <c>360 / 720 / 1280</c> 三档生成 JPEG 副本写入个人数据目录的 <c>atelier-thumbs</c>，
/// 支持并发请求去重与 2 GiB 磁盘 LRU 清理，原图目录保持只读。
/// </summary>
internal static class AtelierThumbs
{
    /// <summary>行内小图的长边像素。</summary>
    public const int Small = 360;

    /// <summary>中等展格与焦点的长边像素。</summary>
    public const int Medium = 720;

    /// <summary>封面、镶嵌大图与鉴赏预载的长边像素。</summary>
    public const int Large = 1280;

    private const long MemoryBudget = 320L * 1024 * 1024;
    private const long DiskBudgetBytes = 2L * 1024 * 1024 * 1024;
    private const long DiskTargetBytes = 1600L * 1024 * 1024;
    private const int PruneIntervalWrites = 250;

    private static readonly SemaphoreSlim Slots = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    private static readonly ConcurrentDictionary<string, Task<BitmapSource>> InFlight = new(StringComparer.Ordinal);
    private static readonly object Gate = new();
    private static readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Image)>> Memory = new();
    private static readonly LinkedList<(string Key, BitmapSource Image)> Recent = new();
    private static long memoryBytes;
    private static int writeCount;
    private static int pruningFlag;

    private static readonly string CacheFolder = Path.Combine(
        Environment.GetEnvironmentVariable("PRISMSHELF_DATA") is { Length: > 0 } isolated
            ? isolated
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismShelf"),
        "atelier-thumbs");

    /// <summary>按实际槽位 DIP 尺寸与 DPI 缩放选择缩略图档位（360 / 720 / 1280）。</summary>
    public static int TierFor(double dipWidth, double dipHeight, double dpiScale = 1.0)
    {
        double px = Math.Max(dipWidth, dipHeight) * Math.Clamp(dpiScale, 1.0, 2.5);
        return px <= 400 ? Small : px <= 820 ? Medium : Large;
    }

    /// <summary>取得指定长边档位的缩略图，命中内存或磁盘副本时不读原图；同图同档位并发请求自动去重。</summary>
    /// <exception cref="OperationCanceledException">仅当前调用方令牌取消时抛出，不会中断其他共享等待者。</exception>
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

        token.ThrowIfCancellationRequested();
        var shared = InFlight.GetOrAdd(key, _ => ProduceSharedAsync(piece, edge, key));
        return await shared.WaitAsync(token);
    }

    /// <summary>为沉浸鉴赏读取原图，长边超过 <paramref name="maxEdge"/> 时缩小解码。不写磁盘副本。</summary>
    public static Task<BitmapSource> FullAsync(AtelierPiece piece, int maxEdge, CancellationToken token) =>
        Task.Run(() => Decode(piece.FilePath, piece, maxEdge), token);

    /// <summary>清理过期临时文件并在缓存总字节超过阈值时按最近活跃时间淘汰旧副本。</summary>
    internal static void PruneDiskCache(long? maxBytesOverride = null, long? targetBytesOverride = null)
    {
        if (Interlocked.CompareExchange(ref pruningFlag, 1, 0) != 0) return;
        try
        {
            if (!Directory.Exists(CacheFolder)) return;
            long maxBytes = maxBytesOverride ?? DiskBudgetBytes;
            long targetBytes = targetBytesOverride ?? DiskTargetBytes;
            var staleTmpBefore = DateTime.UtcNow.AddHours(-1);
            var files = new List<(string Path, long Length, DateTime LastWriteUtc)>();
            long totalBytes = 0;

            foreach (string file in Directory.EnumerateFiles(CacheFolder, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var info = new FileInfo(file);
                    if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        if (info.LastWriteTimeUtc < staleTmpBefore) TryDelete(file);
                        continue;
                    }
                    if (!file.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add((file, info.Length, info.LastWriteTimeUtc));
                    totalBytes += info.Length;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                }
            }

            if (totalBytes <= maxBytes) return;
            files.Sort(static (a, b) => a.LastWriteUtc.CompareTo(b.LastWriteUtc));
            foreach (var entry in files)
            {
                if (totalBytes <= targetBytes) break;
                if (TryDelete(entry.Path))
                {
                    totalBytes -= entry.Length;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            Interlocked.Exchange(ref pruningFlag, 0);
        }
    }

    private static async Task<BitmapSource> ProduceSharedAsync(AtelierPiece piece, int edge, string key)
    {
        await Slots.WaitAsync().ConfigureAwait(false);
        try
        {
            var image = await Task.Run(() => Produce(piece, edge)).ConfigureAwait(false);
            Remember(key, image);
            return image;
        }
        finally
        {
            InFlight.TryRemove(key, out _);
            Slots.Release();
        }
    }

    private static BitmapSource Produce(AtelierPiece piece, int edge)
    {
        var info = new FileInfo(piece.FilePath);
        string name = Hash($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{edge}") + ".jpg";
        string cached = Path.Combine(CacheFolder, name[..2], name);
        if (File.Exists(cached))
        {
            try
            {
                var decoded = Decode(cached, null, 0);
                TouchIfStale(cached);
                return decoded;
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

    private static void TouchIfStale(string path)
    {
        try
        {
            var now = DateTime.UtcNow;
            if (now - File.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(24))
            {
                File.SetLastWriteTimeUtc(path, now);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static BitmapSource Decode(string path, AtelierPiece? piece, int edge)
    {
        try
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
        catch (Exception error) when (error is NotSupportedException or FileFormatException)
        {
            return AtelierImageMeta.DecodeViaSkia(path, edge);
        }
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
            int writes = Interlocked.Increment(ref writeCount);
            if (writes == 1 || writes % PruneIntervalWrites == 0)
            {
                _ = Task.Run(() => PruneDiskCache());
            }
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

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
