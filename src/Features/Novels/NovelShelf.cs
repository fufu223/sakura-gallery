using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using PrismShelf.Core.Diagnostics;
using PrismShelf.Core.Storage;

namespace PrismShelf.Features.Novels;

/// <summary>书架上一本书的展示信息。</summary>
/// <param name="File">EPUB 完整路径。</param>
/// <param name="Title">书名，取书脊标题，缺失时用文件名。</param>
/// <param name="Meta">作者与章数的组合说明。</param>
/// <param name="Initial">无封面卡片的占位字。</param>
/// <param name="Cover">已冻结的封面位图，可为空。</param>
public sealed record NovelShelfEntry(string File, string Title, string Meta, string Initial, BitmapSource? Cover)
{
    /// <summary>卡片底部的阅读状态。</summary>
    public string StateLabel { get; init; } = "开始阅读";

    /// <summary>书脊的实际章节数，读取失败时为零。</summary>
    public int ChapterCount { get; init; }

    /// <summary>根据当前章及章内位置计算的整书进度，范围为 0 到 1。</summary>
    public double ReadFraction { get; init; }

    /// <summary>最近阅读条上的徽标，标识该书是否为最新记录。</summary>
    public string RecentBadge { get; init; } = "最近阅读";

    /// <summary>在书海和珍藏中显示同一个收藏编辑入口。</summary>
    public bool Favorite { get; init; }

    /// <summary>收藏所属的用户分组，空字符串对应未分组。</summary>
    public string Group { get; init; } = "";

    /// <summary>标记珍藏墙的大封面布局。</summary>
    public bool OnFavoriteWall { get; init; }

    /// <summary>作者名称，缺失时为「佚名」。</summary>
    public string Author { get; init; } = "佚名";

    /// <summary>卡片或目录表中的两位序号标签（如 01）。</summary>
    public string IndexLabel { get; init; } = "01";

    /// <summary>文件内容 SHA-256 小写十六进制摘要；读取失败时为空字符串。</summary>
    public string ContentHash { get; init; } = "";

    /// <summary>本地缩略封面缓存路径，可为空。</summary>
    public string? CoverCachePath { get; init; }

    /// <summary>进度与珍藏状态使用的稳定存储键，优先按内容哈希跨路径合并。</summary>
    public string StoreKey => ContentHash.Length > 0 ? $"sha256:{ContentHash}" : File;

    /// <summary>封面左上角等宽章数贴纸文案。</summary>
    public string ChapterBadge => ChapterCount > 0 ? $"{ChapterCount} CH" : "EPUB";

    /// <summary>底部进度百分比文案，未读时显示「未开封」。</summary>
    public string ProgressText => HasProgress ? $"{ReadFraction:P0}" : "未开封";

    /// <summary>是否已产生阅读进度。</summary>
    public bool HasProgress => ReadFraction > 0;

    /// <summary>目录表分组印章文案。</summary>
    public string GroupDisplay => Favorite ? (Group.Length > 0 ? Group : "未分组") : "书海";

    /// <summary>是否为最新阅读记录。</summary>
    public bool IsLastRead => RecentBadge == "上次阅读";

    /// <summary>卡片的可访问标识，沿用原书架入口。</summary>
    public string BookAutomationId => OnFavoriteWall ? "AtelierNovelFavoriteBook" : "AtelierNovelBook";
}

/// <summary>扫描 EPUB 书架目录，供文库页与艺术室共用。调用方负责在后台线程执行。</summary>
public static class NovelShelf
{
    private const int maxBooks = 2000;
    private const int coverDecodeWidth = 260;
    private const int coverJpegQuality = 86;

    /// <summary>列出目录下所有 EPUB。单本损坏时仍按文件名列出，不中断整个书架。</summary>
    /// <param name="folder">书架根目录。</param>
    /// <param name="token">取消令牌。</param>
    internal static List<NovelShelfEntry> Scan(string folder, CancellationToken token) =>
        ScanMerged(folder, "", "", token);

    /// <summary>并行扫描托管目录与自选只读目录，按内容哈希去重并复用磁盘元数据与封面缓存。</summary>
    /// <param name="managedFolder">应用托管 EPUB 目录（优先保留）。</param>
    /// <param name="externalFolder">用户自选只读 EPUB 目录，可为空。</param>
    /// <param name="cacheRoot">书架缓存根目录（通常为 <c>&lt;dataRoot&gt;\novels</c>），为空时不读写磁盘缓存。</param>
    /// <param name="token">取消令牌。</param>
    internal static List<NovelShelfEntry> ScanMerged(string managedFolder, string externalFolder, string cacheRoot, CancellationToken token)
    {
        bool useCache = !string.IsNullOrWhiteSpace(cacheRoot);
        string coversDir = useCache ? Path.Combine(cacheRoot, "covers") : "";
        bool dbAvailable = useCache;
        Dictionary<string, CachedBookMeta> oldCache = new(StringComparer.OrdinalIgnoreCase);

        if (useCache)
        {
            try
            {
                foreach (var kv in AppDatabase.Shared.LoadNovelRowsByPath())
                {
                    oldCache[kv.Key] = new CachedBookMeta(
                        kv.Value.Size,
                        kv.Value.MtimeUtc,
                        kv.Value.ContentHash,
                        kv.Value.Title,
                        kv.Value.Author ?? "佚名",
                        kv.Value.ChapterCount,
                        !string.IsNullOrWhiteSpace(kv.Value.CoverCachePath));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLogger.Warn("读取轻小说 SQLite 索引失败，降级为直接扫描", ex);
                dbAvailable = false;
            }
        }

        var paths = CollectPaths(managedFolder, externalFolder, token);
        if (paths.Count == 0)
        {
            if (dbAvailable && oldCache.Count > 0)
            {
                var staleHashes = oldCache.Values.Select(v => v.ContentHash).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                try
                {
                    AppDatabase.Shared.SyncNovelRows([], staleHashes);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    AppLogger.Warn("清理轻小说 SQLite 索引失败", ex);
                }
            }
            return [];
        }

        var nextCache = new ConcurrentDictionary<string, CachedBookMeta>(StringComparer.OrdinalIgnoreCase);
        var scanned = new NovelShelfEntry[paths.Count];
        var upserts = new ConcurrentBag<NovelIndexRow>();
        int dirtyFlag = 0;

        var options = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6),
        };

        Parallel.For(0, paths.Count, options, index =>
        {
            string path = paths[index];
            var (entry, meta, updated) = LoadEntry(path, oldCache, coversDir, useCache, token);
            scanned[index] = entry;
            if (meta is not null)
            {
                nextCache[path] = meta;
                if (updated && dbAvailable && meta.ContentHash.Length > 0)
                {
                    upserts.Add(new NovelIndexRow(
                        meta.ContentHash,
                        path,
                        meta.Size,
                        meta.LastWriteUtcTicks,
                        meta.Title,
                        meta.Author,
                        meta.ChapterCount,
                        TotalChars: 0,
                        CoverCachePath: meta.HasCover ? Path.Combine(coversDir, $"{meta.ContentHash}.jpg") : null,
                        AddedAt: DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                }
            }
            if (updated)
            {
                Interlocked.Exchange(ref dirtyFlag, 1);
            }
        });

        if (dbAvailable)
        {
            var aliveHashes = new HashSet<string>(
                nextCache.Values.Select(v => v.ContentHash).Where(h => h.Length > 0),
                StringComparer.OrdinalIgnoreCase);
            var removedHashes = oldCache.Values
                .Select(v => v.ContentHash)
                .Where(h => h.Length > 0 && !aliveHashes.Contains(h))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (!upserts.IsEmpty || removedHashes.Count > 0)
            {
                try
                {
                    AppDatabase.Shared.SyncNovelRows(upserts.ToList(), removedHashes);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    AppLogger.Warn("写入轻小说 SQLite 索引失败", ex);
                }
            }
        }

        // 托管目录排在前面，按内容哈希（无哈希时按路径）去重。
        var unique = new List<NovelShelfEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in scanned)
        {
            string key = entry.ContentHash.Length > 0 ? $"sha256:{entry.ContentHash}" : entry.File;
            if (seen.Add(key))
            {
                unique.Add(entry);
            }
        }

        // 同名但内容哈希不同的书在副标题补上文件名以区分版本/卷次。
        var titleCounts = unique.GroupBy(e => e.Title, StringComparer.CurrentCulture)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.CurrentCulture);
        for (int i = 0; i < unique.Count; i++)
        {
            var entry = unique[i];
            if (titleCounts.TryGetValue(entry.Title, out int count) && count > 1)
            {
                string stem = Path.GetFileNameWithoutExtension(entry.File);
                if (!string.IsNullOrWhiteSpace(stem))
                {
                    unique[i] = entry with { Meta = $"{entry.Meta} · {stem}" };
                }
            }
        }

        return unique.OrderBy(item => item.Title, StringComparer.CurrentCulture).ToList();
    }

    private static List<string> CollectPaths(string managedFolder, string externalFolder, CancellationToken token)
    {
        var paths = new List<string>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string folder in new[] { managedFolder, externalFolder })
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                continue;
            }
            try
            {
                foreach (string file in Directory.EnumerateFiles(folder, "*.epub", SearchOption.TopDirectoryOnly))
                {
                    token.ThrowIfCancellationRequested();
                    if (paths.Count >= maxBooks)
                    {
                        return paths;
                    }
                    if (seenPaths.Add(file))
                    {
                        paths.Add(file);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 单目录不可读时跳过，不中断另一目录。
            }
        }
        return paths;
    }

    private static (NovelShelfEntry Entry, CachedBookMeta? Meta, bool Updated) LoadEntry(
        string path,
        Dictionary<string, CachedBookMeta> oldCache,
        string coversDir,
        bool useCache,
        CancellationToken token)
    {
        string fallback = Path.GetFileNameWithoutExtension(path);
        long size = 0;
        long ticks = 0;
        bool hasStat = false;
        try
        {
            var info = new FileInfo(path);
            size = info.Length;
            ticks = info.LastWriteTimeUtc.Ticks;
            hasStat = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        if (useCache && hasStat && oldCache.TryGetValue(path, out var cached) &&
            cached.Size == size && cached.LastWriteUtcTicks == ticks && cached.ChapterCount > 0)
        {
            string? coverPath = cached.HasCover && cached.ContentHash.Length > 0
                ? Path.Combine(coversDir, $"{cached.ContentHash}.jpg")
                : null;
            BitmapSource? cover = null;
            bool coverOk = !cached.HasCover;
            if (coverPath is not null && File.Exists(coverPath))
            {
                cover = LoadCachedCover(coverPath);
                coverOk = cover is not null;
            }
            if (coverOk)
            {
                string cachedTitle = string.IsNullOrWhiteSpace(cached.Title) ? fallback : cached.Title;
                string cachedAuthor = string.IsNullOrWhiteSpace(cached.Author) ? "佚名" : cached.Author;
                var entry = new NovelShelfEntry(path, cachedTitle, $"{cachedAuthor} · {cached.ChapterCount} 章", First(cachedTitle), cover)
                {
                    Author = cachedAuthor,
                    ChapterCount = cached.ChapterCount,
                    ContentHash = cached.ContentHash,
                    CoverCachePath = coverPath,
                };
                return (entry, cached, false);
            }
        }

        string contentHash = "";
        if (IsSha256Hex(fallback))
        {
            contentHash = fallback;
        }
        else
        {
            contentHash = ComputeSha256(path, token);
        }

        try
        {
            var book = Reading.EpubBook.Open(new Reading.ShelfFile(path, fallback), token);
            string title = string.IsNullOrWhiteSpace(book.Title) ? fallback : book.Title;
            string author = string.IsNullOrWhiteSpace(book.Author) ? "佚名" : book.Author;
            string? coverPath = null;
            BitmapSource? cover = book.Cover;
            bool hasCover = cover is not null;

            if (useCache && hasCover && contentHash.Length > 0)
            {
                coverPath = SaveCachedCover(coversDir, contentHash, cover!);
            }

            var meta = hasStat
                ? new CachedBookMeta(size, ticks, contentHash, title, author, book.Chapters.Count, hasCover)
                : null;
            var entry = new NovelShelfEntry(path, title, $"{author} · {book.Chapters.Count} 章", First(title), cover)
            {
                Author = author,
                ChapterCount = book.Chapters.Count,
                ContentHash = contentHash,
                CoverCachePath = coverPath,
            };
            return (entry, meta, meta is not null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            // 单本损坏不挡书架。
            var entry = new NovelShelfEntry(path, fallback, "无法读取书脊", First(fallback), null)
            {
                Author = "未知作者",
                ContentHash = contentHash,
            };
            return (entry, null, false);
        }
    }

    private static bool IsSha256Hex(string text)
    {
        if (text.Length != 64)
        {
            return false;
        }
        foreach (char c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }
        return true;
    }

    private static string ComputeSha256(string path, CancellationToken token)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            using var sha = SHA256.Create();
            byte[] buffer = new byte[65536];
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                token.ThrowIfCancellationRequested();
                sha.TransformBlock(buffer, 0, read, null, 0);
            }
            sha.TransformFinalBlock([], 0, 0);
            return Convert.ToHexString(sha.Hash!).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static BitmapSource? LoadCachedCover(string coverPath)
    {
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = coverDecodeWidth;
            bitmap.UriSource = new Uri(coverPath, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static string? SaveCachedCover(string coversDir, string contentHash, BitmapSource cover)
    {
        string target = Path.Combine(coversDir, $"{contentHash}.jpg");
        string temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            Directory.CreateDirectory(coversDir);
            var encoder = new JpegBitmapEncoder { QualityLevel = coverJpegQuality };
            encoder.Frames.Add(BitmapFrame.Create(cover));
            using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                encoder.Save(output);
            }
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
            return null;
        }
    }

    private static string First(string title) => title.Trim() is { Length: > 0 } text ? text[..1] : "书";

    private sealed record CachedBookMeta(
        long Size,
        long LastWriteUtcTicks,
        string ContentHash,
        string Title,
        string Author,
        int ChapterCount,
        bool HasCover);
}
