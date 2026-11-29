using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Reading;

internal sealed record ShelfFile(string? Path, string Name)
{
    internal static readonly ShelfFile Sample = new(null, "雨棚下 · 原创试读");
}

internal sealed record Lyric(TimeSpan Time, string Text);

internal static partial class LocalShelf
{
    private static readonly HashSet<string> audioFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".aif", ".aiff"
    };

    /// <summary>递归列出所选库里的真实文件，跳过隐藏目录与重解析点。调用方负责在后台执行。</summary>
    internal static List<ShelfFile> Scan(string? root, bool audio, CancellationToken token)
    {
        var result = new List<ShelfFile>();
        if (string.IsNullOrWhiteSpace(root))
        {
            return result;
        }
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };
        foreach (string path in Directory.EnumerateFiles(Path.GetFullPath(root), "*", options))
        {
            token.ThrowIfCancellationRequested();
            string extension = Path.GetExtension(path);
            if (audio ? audioFormats.Contains(extension) : extension.Equals(".epub", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new ShelfFile(path, Path.GetFileNameWithoutExtension(path)));
            }
        }
        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));
        return result;
    }

    /// <summary>读取同名 LRC，支持一行多个时间标签、毫秒偏移以及带 BOM 的 Unicode 文件。</summary>
    internal static IReadOnlyList<Lyric> ReadLyrics(string track, CancellationToken token)
    {
        var file = new FileInfo(Path.ChangeExtension(track, ".lrc"));
        if (!file.Exists || file.Length > 512 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return [];
        }
        using var stream = file.OpenRead();
        using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
        var cues = new List<Lyric>();
        int offset = 0;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            string meta = line.Trim();
            if (meta.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && meta.EndsWith(']'))
            {
                int.TryParse(meta[8..^1], NumberStyles.Integer, CultureInfo.InvariantCulture, out offset);
            }
            var tags = TimeTags().Matches(line);
            if (tags.Count == 0)
            {
                continue;
            }
            string text = line[(tags[^1].Index + tags[^1].Length)..].Trim();
            foreach (Match tag in tags)
            {
                int minutes = int.Parse(tag.Groups[1].Value, CultureInfo.InvariantCulture);
                double seconds = double.Parse(tag.Groups[2].Value.Replace(':', '.'), CultureInfo.InvariantCulture);
                cues.Add(new Lyric(TimeSpan.FromSeconds(minutes * 60 + seconds), text));
            }
        }
        return cues.OrderBy(cue => cue.Time)
            .Select(cue => cue with { Time = cue.Time - TimeSpan.FromMilliseconds(offset) }).ToList();
    }

    [GeneratedRegex(@"\[(\d{1,4}):([0-5]\d(?:[.:]\d{1,3})?)\]", RegexOptions.CultureInvariant)]
    private static partial Regex TimeTags();

    /// <summary>查找同曲名或 cover/folder 封面。只返回已完整载入且可跨线程使用的位图。</summary>
    internal static BitmapSource? ReadCover(string track, CancellationToken token)
    {
        string directory = Path.GetDirectoryName(track)!;
        foreach (string stem in new[] { Path.GetFileNameWithoutExtension(track), "cover", "folder" })
        {
            foreach (string extension in new[] { ".jpg", ".png", ".jpeg" })
            {
                token.ThrowIfCancellationRequested();
                var info = new FileInfo(Path.Combine(directory, stem + extension));
                if (!info.Exists || info.Length > 12 * 1024 * 1024 || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    continue;
                }
                try
                {
                    using var stream = info.OpenRead();
                    return Decode(stream, 1000);
                }
                catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                {
                    // 一张损坏的同名封面不妨碍使用专辑封面或播放音轨。
                }
            }
        }
        return null;
    }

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
