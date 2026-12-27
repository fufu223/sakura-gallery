using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using PrismShelf.Core.Diagnostics;
using PrismShelf.Core.Storage;

namespace PrismShelf.Atelier;

/// <summary>画集原型中的一幅作品。尺寸来自清单或图片文件头，不解码像素。</summary>
internal sealed record AtelierPiece(
    string FilePath,
    int Width,
    int Height,
    string Author,
    IReadOnlyList<string> Tags,
    int Score,
    string Group)
{
    /// <summary>宽高比。尺寸未知时按 3:2 排版。</summary>
    public double Aspect => Width <= 0 || Height <= 0 ? 1.5 : (double)Width / Height;

    /// <summary>画片编号贴纸：取文件名中下划线前的 postId，缺失时截取文件名前 10 个字符。</summary>
    public string PostId
    {
        get
        {
            string stem = Path.GetFileNameWithoutExtension(FilePath);
            int cut = stem.IndexOf('_');
            string id = cut > 0 ? stem[..cut] : stem;
            return id.Length > 10 ? id[..10] : id;
        }
    }
}

/// <summary>按来源编成的一章，供典藏目录与章节详情使用。</summary>
internal sealed class AtelierChapter
{
    public required int Number { get; init; }
    public required string Title { get; init; }
    public required string Kind { get; init; }
    public required string Byline { get; init; }
    public required IReadOnlyList<AtelierPiece> Pieces { get; init; }

    /// <summary>两位编号。</summary>
    public string Numeral => Number.ToString("00");
}

/// <summary>封面轮换条目，关联推荐作品与其所属章节。</summary>
internal sealed record AtelierFeatured(AtelierPiece Piece, AtelierChapter Chapter);

/// <summary>策展视觉主题桶，用于画集展厅顶部的主题卡片切换与图片墙筛选。</summary>
internal sealed record AtelierThemeBucket(
    string Id,
    string Title,
    string Subtitle,
    string AccentHex,
    AtelierPiece Cover,
    IReadOnlyList<AtelierPiece> Pieces);

/// <summary>画师概览，用于灵感探索路由的画师横向索引。</summary>
internal sealed record AtelierArtistSummary(string Name, AtelierPiece Avatar, IReadOnlyList<AtelierPiece> Pieces);

/// <summary>高频视觉标签统计。</summary>
internal sealed record AtelierTagSummary(string Tag, string Label, int Count);

/// <summary>画集扫描结果，包含章节、精选轮换、策展主题、画师与标签索引。</summary>
internal sealed record AtelierCollection(
    IReadOnlyList<AtelierChapter> Chapters,
    IReadOnlyList<AtelierFeatured> Featured,
    IReadOnlyList<AtelierThemeBucket> Themes,
    IReadOnlyList<AtelierArtistSummary> Artists,
    IReadOnlyList<AtelierTagSummary> TopTags,
    IReadOnlyList<AtelierPiece> AllPieces)
{
    public static AtelierCollection Empty { get; } = new([], [], [], [], [], []);
    public int PieceCount => AllPieces.Count;

    /// <summary>按标题、画师或标签筛选章节，不重新扫描磁盘。</summary>
    public IReadOnlyList<AtelierChapter> FilterChapters(string query, string? kind = null)
    {
        string q = query.Trim();
        return Chapters
            .Where(c =>
                (string.IsNullOrEmpty(kind) || kind == "全部" || string.Equals(c.Kind, kind, StringComparison.OrdinalIgnoreCase)) &&
                (q.Length == 0 ||
                 c.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 c.Kind.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 c.Byline.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                 c.Pieces.Any(p => p.Author.Contains(q, StringComparison.OrdinalIgnoreCase))))
            .ToList();
    }
}

/// <summary>
/// 只读扫描本地图片目录。存在 <c>manifest.jsonl</c> 的子树以清单为准，
/// 清单外的文件与不在允许分级内的作品都不展示；没有清单的目录按文件夹成章。
/// </summary>
internal static class AtelierCatalog
{
    private const int MinChapter = 4;
    private const string LooseGroup = "\u0000loose";
    private static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".avif", ".heic"];

    private static readonly HashSet<string> ScenicTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "sky", "clouds", "flowers", "cherry_blossoms", "stars", "starry_sky",
        "japanese_clothes", "wings", "water", "night", "sunset", "moon", "scenery", "landscape", "rain", "snow",
    };

    private static readonly HashSet<string> HeroPenaltyTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "swimsuit", "bikini", "underwear", "panties", "cleavage", "bra",
    };

    private static readonly HashSet<string> IgnoredExploreTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "tagme", "favorite", "game_cg", "breasts", "cleavage", "thighhighs", "underwear", "bikini",
        "swimsuit", "panties", "nipples", "nude", "ass", "pussy",
    };

    private static readonly (string Id, string Title, string Subtitle, string Accent, string[] Tags)[] ThemeSpecs =
    [
        ("sky", "星海苍穹", "SKY & CLOUDS", "#38BDF8", ["sky", "clouds", "sunset", "stars", "starry_sky", "moon"]),
        ("blossoms", "花语樱季", "FLORA & SAKURA", "#FB7299", ["cherry_blossoms", "flowers", "petals", "sakura"]),
        ("oriental", "和风幻想", "WA & TOUHOU", "#F472B6", ["japanese_clothes", "kimono", "touhou", "shrine_maiden"]),
        ("night", "夜色流光", "NOCTURNE", "#8B74FF", ["night", "stars", "moon", "lantern", "dark"]),
        ("campus", "学园物语", "SCHOOL DAYS", "#60A5FA", ["school_uniform", "uniform", "school", "classroom"]),
        ("fantasy", "幻想羽翼", "FANTASY", "#A78BFA", ["wings", "magic", "weapon", "angel", "sword"]),
        ("water", "水色清夏", "AQUA & BREEZE", "#22D3EE", ["water", "ocean", "sea", "rain", "snow"]),
        ("mono", "黑白线稿", "MONOCHROME", "#94A3B8", ["monochrome", "sketch", "lineart", "greyscale"]),
    ];

    /// <summary>默认只展示全年龄评级与无分级图片。</summary>
    public static IReadOnlySet<string> DefaultRatings { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "s" };

    /// <summary>包含全部分级（s / q / e）与无分级图片。</summary>
    public static IReadOnlySet<string> AllRatings { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "s", "q", "e" };

    /// <summary>在后台线程读取目录并编章（利用 <c>prism.db</c> 增量缓存与并行图片头解码）。</summary>
    /// <param name="root">图片根目录，只读访问。</param>
    /// <param name="ratings">允许展示的清单分级，例如 <c>s</c>。没有分级的文件不受限制。</param>
    /// <returns>目录不存在时返回空集合。</returns>
    /// <exception cref="OperationCanceledException">令牌取消时抛出。</exception>
    public static Task<AtelierCollection> LoadAsync(string root, IReadOnlySet<string> ratings, CancellationToken token) =>
        LoadAsync(root, ratings, token, progress: null);

    /// <summary>在后台线程读取目录并编章，可选阶段进度回调。</summary>
    public static Task<AtelierCollection> LoadAsync(
        string root,
        IReadOnlySet<string> ratings,
        CancellationToken token,
        IProgress<string>? progress) =>
        Task.Run(() => Load(root, ratings, token, progress), token);

    private static AtelierCollection Load(
        string root,
        IReadOnlySet<string> ratings,
        CancellationToken token,
        IProgress<string>? progress)
    {
        if (!Directory.Exists(root)) return AtelierCollection.Empty;
        root = Path.GetFullPath(root);

        Dictionary<string, GalleryIndexRow> cachedRows;
        bool dbAvailable = true;
        try
        {
            cachedRows = AppDatabase.Shared.LoadGalleryRows(root);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLogger.Warn("读取画集 SQLite 索引失败，降级为直接扫描", ex);
            cachedRows = new(StringComparer.OrdinalIgnoreCase);
            dbAvailable = false;
        }

        var manifestRoots = new List<string>();
        var listed = new Dictionary<string, AtelierPiece?>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string manifest in SafeEnumerate(root, "manifest.jsonl"))
        {
            token.ThrowIfCancellationRequested();
            string folder = Path.GetDirectoryName(manifest)!;
            manifestRoots.Add(folder.TrimEnd('\\') + "\\");
            ReadManifest(manifest, folder, ratings, listed, seen, token);
        }

        var pieces = new List<AtelierPiece>();
        var uncachedFiles = new List<(string File, long Size, long MtimeUtc)>();
        var presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var upserts = new ConcurrentBag<GalleryIndexRow>();

        foreach (string file in SafeEnumerate(root, "*"))
        {
            token.ThrowIfCancellationRequested();
            if (!Extensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
            presentPaths.Add(file);

            if (listed.TryGetValue(file, out var known))
            {
                if (known is not null)
                {
                    pieces.Add(known);
                    if (dbAvailable && TryStat(file, out long sz, out long mt) &&
                        (!cachedRows.TryGetValue(file, out var row) || row.Size != sz || row.MtimeUtc != mt))
                    {
                        upserts.Add(ToIndexRow(known, sz, mt));
                    }
                }
                continue;
            }

            // 清单所在子树视为已整理数据集，清单外的文件来源与分级未知，不展示。
            if (manifestRoots.Any(m => file.StartsWith(m, StringComparison.OrdinalIgnoreCase))) continue;

            if (TryStat(file, out long size, out long mtime))
            {
                if (cachedRows.TryGetValue(file, out var cached) &&
                    cached.Size == size && cached.MtimeUtc == mtime &&
                    cached.Width > 0 && cached.Height > 0)
                {
                    pieces.Add(new AtelierPiece(file, cached.Width, cached.Height, "", [], 0, FolderGroup(root, file)));
                    continue;
                }
                uncachedFiles.Add((file, size, mtime));
            }
            else
            {
                uncachedFiles.Add((file, 0, 0));
            }
        }

        if (uncachedFiles.Count > 0)
        {
            var decoded = new ConcurrentBag<AtelierPiece>();
            int total = uncachedFiles.Count;
            int done = 0;
            int step = Math.Max(1, Math.Min(64, total / 20));
            var options = new ParallelOptions
            {
                CancellationToken = token,
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
            };
            Parallel.ForEach(uncachedFiles, options, item =>
            {
                if (ReadHeader(item.File) is { } piece)
                {
                    var grouped = piece with { Group = FolderGroup(root, item.File) };
                    decoded.Add(grouped);
                    if (dbAvailable && item.Size > 0)
                    {
                        upserts.Add(ToIndexRow(grouped, item.Size, item.MtimeUtc));
                    }
                }
                int current = Interlocked.Increment(ref done);
                if (progress is not null && (current == 1 || current % step == 0 || current == total))
                {
                    progress.Report($"已扫描 {current} / {total} 幅…");
                }
            });
            pieces.AddRange(decoded);
        }

        if (dbAvailable)
        {
            var removed = cachedRows.Keys.Where(p => !presentPaths.Contains(p)).ToList();
            if (!upserts.IsEmpty || removed.Count > 0)
            {
                try
                {
                    AppDatabase.Shared.SyncGalleryRows(upserts.ToList(), removed);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    AppLogger.Warn("写入画集 SQLite 索引失败", ex);
                }
            }
        }

        return Compose(pieces);
    }

    private static bool TryStat(string path, out long size, out long mtimeUtcTicks)
    {
        try
        {
            var info = new FileInfo(path);
            size = info.Length;
            mtimeUtcTicks = info.LastWriteTimeUtc.Ticks;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            size = 0;
            mtimeUtcTicks = 0;
            return false;
        }
    }

    private static GalleryIndexRow ToIndexRow(AtelierPiece piece, long size, long mtimeUtcTicks) =>
        new(
            piece.FilePath,
            size,
            mtimeUtcTicks,
            piece.Width,
            piece.Height,
            Path.GetExtension(piece.FilePath).TrimStart('.').ToLowerInvariant(),
            DominantRgb: null,
            Phash: null,
            ExifJson: null,
            PngPrompt: null,
            Score: piece.Score,
            TagsJson: piece.Tags.Count > 0 ? JsonSerializer.Serialize(piece.Tags) : null,
            Author: piece.Author.Length > 0 ? piece.Author : null,
            Series: piece.Group == LooseGroup ? null : piece.Group);

    private static void ReadManifest(
        string manifest,
        string folder,
        IReadOnlySet<string> ratings,
        Dictionary<string, AtelierPiece?> listed,
        HashSet<string> seen,
        CancellationToken token)
    {
        IEnumerable<string> lines;
        try
        {
            lines = File.ReadLines(manifest);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        foreach (string line in lines)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                using var doc = JsonDocument.Parse(line);
                var e = doc.RootElement;
                string file = Text(e, "file");
                if (file.Length == 0) continue;
                string path = Path.GetFullPath(Path.Combine(folder, Text(e, "rel_dir"), file));
                string md5 = Text(e, "md5");
                string rating = Text(e, "rating");
                bool allowed = rating.Length == 0 || ratings.Contains(rating);
                // 同一张图可能同时出现在多个池或多个数据集，按 md5 只保留第一次出现。
                bool duplicate = md5.Length > 0 && !seen.Add(md5);
                string group = Text(e, "pool_name");
                listed[path] = !allowed || duplicate
                    ? null
                    : new AtelierPiece(
                        path,
                        Number(e, "width"),
                        Number(e, "height"),
                        Text(e, "author"),
                        Text(e, "tags").Split(' ', StringSplitOptions.RemoveEmptyEntries),
                        Number(e, "score"),
                        group.Length == 0 ? LooseGroup : group);
            }
            catch (JsonException)
            {
                // 单行损坏只跳过该行，其余记录照常展示。
            }
        }
    }

    private static AtelierPiece? ReadHeader(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            var frame = decoder.Frames[0];
            return new AtelierPiece(file, frame.PixelWidth, frame.PixelHeight, "", [], 0, LooseGroup);
        }
        catch (Exception error) when (error is NotSupportedException or FileFormatException)
        {
            if (AtelierImageMeta.TryReadSizeViaSkia(file, out int w, out int h))
            {
                return new AtelierPiece(file, w, h, "", [], 0, LooseGroup);
            }
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static AtelierCollection Compose(List<AtelierPiece> pieces)
    {
        var groups = pieces.GroupBy(p => p.Group).ToList();
        var loose = groups.Where(g => g.Key == LooseGroup || g.Count() < MinChapter).SelectMany(g => g).ToList();
        var ordered = groups
            .Where(g => g.Key != LooseGroup && g.Count() >= MinChapter)
            .Select(Ranked)
            .OrderByDescending(g => g.Take(7).Sum(p => p.Score))
            .ThenByDescending(g => g.Count)
            .ToList();
        if (loose.Count > 0) ordered.Add(Ranked(loose));

        var chapters = new List<AtelierChapter>();
        foreach (var list in ordered)
        {
            string raw = list[0].Group;
            bool isLoose = ReferenceEquals(list, ordered[^1]) && loose.Count > 0;
            var (title, kind) = isLoose ? (groups.Count == 1 && raw != LooseGroup ? Describe(raw).Title : "Loose Leaves", "散页") : Describe(raw);
            chapters.Add(new AtelierChapter
            {
                Number = chapters.Count + 1,
                Title = title,
                Kind = kind,
                Byline = Byline(list),
                Pieces = list,
            });
        }

        var allPieces = Ranked(pieces);
        var featured = PickFeatured(chapters);
        var themes = BuildThemes(allPieces, featured);
        var artists = BuildArtists(allPieces);
        var topTags = BuildTopTags(allPieces);
        return new AtelierCollection(chapters, featured, themes, artists, topTags, allPieces);
    }

    internal static IReadOnlyList<AtelierFeatured> PickFeatured(IReadOnlyList<AtelierChapter> chapters)
    {
        var candidates = new List<(AtelierFeatured Item, int Rank)>();
        foreach (var chapter in chapters)
        {
            var best = chapter.Pieces
                .Select(p => (Piece: p, Rank: ScenicRank(p)))
                .OrderByDescending(x => x.Rank)
                .FirstOrDefault();
            if (best.Piece is not null) candidates.Add((new AtelierFeatured(best.Piece, chapter), best.Rank));
        }

        return candidates
            .OrderByDescending(x => x.Rank)
            .Take(5)
            .Select(x => x.Item)
            .ToList();
    }

    private static int ScenicRank(AtelierPiece piece)
    {
        int rank = Math.Min(piece.Score, 120) * 2;
        rank += piece.Width >= 1600 ? 110 : piece.Width >= 1200 ? 45 : -40;
        rank += piece.Aspect >= 1.35 ? 28 : piece.Aspect < 1.0 ? -36 : 0;
        foreach (string tag in piece.Tags)
        {
            if (ScenicTags.Contains(tag)) rank += 22;
            if (HeroPenaltyTags.Contains(tag) ||
                tag.Contains("bikini", StringComparison.OrdinalIgnoreCase) ||
                tag.Contains("swimsuit", StringComparison.OrdinalIgnoreCase) ||
                tag.Contains("lingerie", StringComparison.OrdinalIgnoreCase))
            {
                rank -= 90;
            }
        }

        return rank;
    }

    private static IReadOnlyList<AtelierThemeBucket> BuildThemes(IReadOnlyList<AtelierPiece> allPieces, IReadOnlyList<AtelierFeatured> featured)
    {
        int minCount = allPieces.Count <= 12 ? 2 : 4;
        var usedCovers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (featured.Count > 0) usedCovers.Add(featured[0].Piece.FilePath);
        var themes = new List<AtelierThemeBucket>();

        foreach (var spec in ThemeSpecs)
        {
            var tagSet = new HashSet<string>(spec.Tags, StringComparer.OrdinalIgnoreCase);
            var matched = allPieces
                .Where(p => p.Tags.Any(tagSet.Contains))
                .OrderByDescending(ScenicRank)
                .ToList();
            if (matched.Count < minCount) continue;
            var cover = matched.FirstOrDefault(p => p.Aspect >= 1.25 && !usedCovers.Contains(p.FilePath))
                ?? matched.FirstOrDefault(p => !usedCovers.Contains(p.FilePath))
                ?? matched[0];
            usedCovers.Add(cover.FilePath);
            themes.Add(new AtelierThemeBucket(spec.Id, spec.Title, spec.Subtitle, spec.Accent, cover, matched));
        }

        return themes;
    }

    private static IReadOnlyList<AtelierArtistSummary> BuildArtists(IReadOnlyList<AtelierPiece> allPieces) =>
        allPieces
            .Where(p => p.Author.Length > 0)
            .GroupBy(p => p.Author, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(24)
            .Select(g =>
            {
                var list = Ranked(g);
                var avatar = list.FirstOrDefault(p => p.Aspect >= 1.1) ?? list[0];
                return new AtelierArtistSummary(g.First().Author, avatar, list);
            })
            .ToList();

    private static IReadOnlyList<AtelierTagSummary> BuildTopTags(IReadOnlyList<AtelierPiece> allPieces)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in allPieces)
        {
            foreach (string tag in piece.Tags)
            {
                if (tag.Length < 3 || IgnoredExploreTags.Contains(tag)) continue;
                counts[tag] = counts.TryGetValue(tag, out int c) ? c + 1 : 1;
            }
        }

        return counts
            .OrderByDescending(kv => kv.Value)
            .Take(28)
            .Select(kv => new AtelierTagSummary(kv.Key, kv.Key.Replace('_', ' '), kv.Value))
            .ToList();
    }

    private static List<AtelierPiece> Ranked(IEnumerable<AtelierPiece> group) =>
        group.OrderByDescending(p => p.Score).ThenBy(p => p.FilePath, StringComparer.OrdinalIgnoreCase).ToList();

    private static string Byline(IReadOnlyList<AtelierPiece> list)
    {
        var authors = list.Where(p => p.Author.Length > 0).GroupBy(p => p.Author).OrderByDescending(g => g.Count()).ToList();
        if (authors.Count == 0) return $"{list.Count} 幅";
        if (authors[0].Count() * 2 >= list.Count) return $"{authors[0].Key} · {list.Count} 幅";
        return $"{authors.Count} 位画师 · {list.Count} 幅";
    }

    /// <summary>把清单池名或文件夹名整理成章节标题与类别签。</summary>
    internal static (string Title, string Kind) Describe(string raw)
    {
        string text = raw.Replace('_', ' ').Trim();
        string kind = text switch
        {
            _ when Regex.IsMatch(text, @"\bH?CG\b", RegexOptions.IgnoreCase) => "Game CG",
            _ when text.Contains("wallpaper", StringComparison.OrdinalIgnoreCase) => "Wallpapers",
            _ when text.Contains("sketch", StringComparison.OrdinalIgnoreCase) => "Sketches",
            _ when text.Contains("contest", StringComparison.OrdinalIgnoreCase) => "Contest",
            _ when Regex.IsMatch(text, @"fans? book|artbook|art works", RegexOptions.IgnoreCase) => "Artbook",
            _ => "Collection",
        };
        string title = Regex.Replace(text, @"\s*[\(\[]?\bH?CG\b(\s*(set|collection))?[\)\]]?", "", RegexOptions.IgnoreCase);
        title = Regex.Replace(title, @"\s{2,}", " ").Trim(' ', '-', '_', ',');
        return (title.Length == 0 ? text : title, kind);
    }

    private static string FolderGroup(string root, string file)
    {
        string? folder = Path.GetDirectoryName(file);
        if (folder is null || string.Equals(folder.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return LooseGroup;
        return Path.GetFileName(folder);
    }

    private static IEnumerable<string> SafeEnumerate(string root, string pattern) =>
        Directory.EnumerateFiles(root, pattern, new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" :
        e.TryGetProperty(name, out v) && v.ValueKind == JsonValueKind.Number ? v.GetRawText() : "";

    private static int Number(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
}
