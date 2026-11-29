using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PrismShelf.Features.Series;

internal enum MediaKind { Novel, Music, Video, Series }
internal enum ScanDepth { Direct, Children, Recursive }

internal sealed record MediaItem(MediaKind Kind, string Path, string Title, string TypeLabel,
    string? Year, string FolderKey, string FileKey, string? PlaybackPath)
{
    public string Caption => Year is null ? TypeLabel : $"{TypeLabel} · {Year}";
    public string? CoverPath { get; init; }
    public string ShelfLabel => Kind == MediaKind.Music ? "原声" : "文库";
}

internal sealed record CatalogResult(List<MediaItem> Sources, List<MediaItem> Targets, List<string> Warnings);

internal static class SeriesCatalog
{
    private static readonly HashSet<string> videos = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".ts", ".m2ts", ".flv", ".mpg", ".mpeg" };
    private static readonly HashSet<string> books = new(StringComparer.OrdinalIgnoreCase) { ".epub", ".txt", ".pdf" };
    private static readonly HashSet<string> music = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".aiff", ".ape" };
    private static readonly HashSet<string> commonNames = new(StringComparer.OrdinalIgnoreCase)
        { "anime", "video", "videos", "番剧", "动画", "动漫", "小说", "轻小说", "文库", "novel", "novels", "books", "epub", "audio", "music", "音乐", "原声", "ost", "bgm", "soundtrack" };
    private static readonly Regex yearPattern = new(@"(?<![\dx×])(?:19\d{2}|20\d{2})(?![\dx×p])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex mediaMarks = new(@"(?:原声(?:音乐|带)?|轻小说|第[\d零一二三四五六七八九十百]+[季部册卷話话集章]|\b(?:original\s+soundtrack|soundtrack|ost|bgm|ep(?:isode)?|vol(?:ume)?|track|season|disc|cd|s\d+e)\s*[._-]?\s*\d*\b|\b(?:2160|1080|720)p\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>只在指定根目录内按深度读取名称，取消时丢弃这一次扫描。</summary>
    internal static CatalogResult Scan(string? animeRoot, string? novelRoot, string? musicRoot, ScanDepth depth, CancellationToken token)
    {
        var result = new CatalogResult([], [], []);
        ScanRoot(novelRoot, MediaKind.Novel, "小说", books, depth, result, token);
        ScanRoot(musicRoot, MediaKind.Music, "原声", music, depth, result, token);
        ScanRoot(animeRoot, MediaKind.Video, "视频", videos, depth, result, token);
        result.Sources.Sort(CompareItems);
        result.Targets.Sort(CompareItems);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static int CompareItems(MediaItem left, MediaItem right)
    {
        int kind = left.Kind.CompareTo(right.Kind);
        if (kind != 0) return kind;
        int title = StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title);
        return title == 0 ? StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path) : title;
    }

    private static void ScanRoot(string? root, MediaKind kind, string label, HashSet<string> extensions,
        ScanDepth depth, CatalogResult result, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(root)) return;
        int inaccessible = 0;
        try
        {
            root = SeriesPaths.DirectoryPath(root);
            SeriesPaths.RequireDirectory(root);
            var queue = new Stack<(string Path, int Level)>();
            queue.Push((root, 0));
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            while (queue.TryPop(out var entry))
            {
                token.ThrowIfCancellationRequested();
                var directory = new DirectoryInfo(entry.Path);
                var folderKey = NameKey(directory.Name);
                string? folderYear = FindYear(directory.Name);
                string? firstVideo = null;
                var covers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var media = kind == MediaKind.Video ? result.Targets : result.Sources;
                int firstItem = media.Count;
                int episodeCount = 0;
                try
                {
                    if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    foreach (var child in directory.EnumerateFileSystemInfos("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        if (child is DirectoryInfo)
                        {
                            if (depth == ScanDepth.Recursive || (depth == ScanDepth.Children && entry.Level == 0))
                                queue.Push((child.FullName, entry.Level + 1));
                            continue;
                        }
                        string title = Path.GetFileNameWithoutExtension(child.Name);
                        if (child.Extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png")
                        {
                            if (!covers.TryGetValue(title, out var previous) || StringComparer.OrdinalIgnoreCase.Compare(child.FullName, previous) < 0)
                                covers[title] = child.FullName;
                            continue;
                        }
                        if (!extensions.Contains(child.Extension)) continue;
                        string path = child.FullName;
                        var item = new MediaItem(kind, path, title, $"{label} · {child.Extension.TrimStart('.').ToUpperInvariant()}",
                            FindYear(title) ?? folderYear, folderKey, NameKey(title), kind == MediaKind.Video ? path : null);
                        if (kind == MediaKind.Video)
                        {
                            result.Targets.Add(item);
                            episodeCount++;
                            if (firstVideo is null || StringComparer.OrdinalIgnoreCase.Compare(path, firstVideo) < 0) firstVideo = path;
                        }
                        else result.Sources.Add(item);
                    }
                }
                catch (Exception ex) when (SeriesPaths.IsPathFailure(ex))
                {
                    inaccessible++;
                }
                string? folderArt = covers.GetValueOrDefault("poster") ?? covers.GetValueOrDefault("cover") ?? covers.GetValueOrDefault("folder");
                for (int i = firstItem; i < media.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    var item = media[i];
                    media[i] = item with { CoverPath = covers.GetValueOrDefault(item.Title) ?? folderArt };
                }
                // 单集归属最近的实目录，不把装着多部番剧的库根误当作一个系列。
                if (entry.Level > 0 && firstVideo is not null)
                    result.Targets.Add(new(MediaKind.Series, directory.FullName, directory.Name, $"系列 · {episodeCount} 个视频",
                        folderYear, folderKey, "", firstVideo) { CoverPath = covers.GetValueOrDefault(directory.Name) ?? folderArt ?? covers.GetValueOrDefault(Path.GetFileNameWithoutExtension(firstVideo)) });
            }
        }
        catch (Exception ex) when (SeriesPaths.IsPathFailure(ex))
        {
            result.Warnings.Add($"{label}目录不可读取（{ex.Message}）");
        }
        if (inaccessible > 0) result.Warnings.Add($"{label}库有 {inaccessible} 个目录未能完整读取");
    }

    private static string? FindYear(string text) => yearPattern.Match(text) is { Success: true } match ? match.Value : null;

    private static string NameKey(string text)
    {
        text = text.Normalize(NormalizationForm.FormKC);
        text = mediaMarks.Replace(yearPattern.Replace(text, " "), " ");
        string key = string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        return key.Length == 0 || key.All(char.IsDigit) || commonNames.Contains(key) ? "" : key;
    }

    /// <summary>按当前源的最近目录名和文件名评分，返回零时仍允许手动选择。</summary>
    internal static (int Score, string? Reason) Match(MediaItem source, MediaItem target)
    {
        var folderScore = Math.Max(Score(source.FolderKey, target.FolderKey), Score(source.FolderKey, target.FileKey));
        var fileScore = Math.Max(Score(source.FileKey, target.FolderKey), Score(source.FileKey, target.FileKey));
        int score = Math.Max(folderScore, fileScore);
        if (score == 0) return (0, null);
        return (score + (target.Kind == MediaKind.Series ? 1 : 0), folderScore >= fileScore ? "目录名相近" : "文件名相近");
    }

    private static int Score(string a, string b)
    {
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 4;
        if (a.Length < 2 || b.Length < 2) return 0;
        return a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal) ? 2 : 0;
    }
}

internal static class SeriesPaths
{
    /// <summary>规范化显式指定的绝对目录，拒绝从进程工作目录推断用户的来源。</summary>
    internal static string DirectoryPath(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new IOException("请选择绝对目录路径。");
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>验证实际存在的目录及祖先，遇到重解析点停止访问。</summary>
    internal static void RequireDirectory(string fullPath)
    {
        for (DirectoryInfo? item = new(fullPath); item is not null; item = item.Parent)
        {
            var attributes = File.GetAttributes(item.FullName);
            if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("目录包含重解析点或已失效。");
        }
    }

    /// <summary>判断目录枚举和本地记录访问可恢复的错误。</summary>
    internal static bool IsPathFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or System.Security.SecurityException;
}
