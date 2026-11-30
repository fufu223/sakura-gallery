using System.IO;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace PrismShelf;

public sealed record Photo(string Id, string FilePath, string Title, string Prompt, string Model,
    DateTime Added, int Width, int Height, string Format, long Bytes)
{
    public int LongEdge => Math.Max(Width, Height);
    public string Pixels => Width > 0 && Height > 0 ? $"{Width} × {Height}" : "尺寸未知";
}
public sealed record Catalog(IReadOnlyList<Photo> Photos, int Missing, string Source);

public static class Library
{
    public static string DefaultRoot
    {
        get
        {
            var dsh = Environment.GetEnvironmentVariable("DSH_HOME");
            return Path.Combine(string.IsNullOrWhiteSpace(dsh) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dsh") : dsh, "dsh-imagegen", "gallery");
        }
    }
    private static readonly HashSet<string> Formats = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp" };

    public static Catalog Load(string root, bool gallery, CancellationToken token = default)
    {
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("找不到素材目录，请选择可用的图片文件夹。");
        return gallery ? LoadGallery(root, token) : LoadFolder(root, token);
    }

    internal static FileStream OpenRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    private static string Text(JsonElement obj, string key) => obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
    private static long Integer(JsonElement obj, string key) => obj.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number && item.TryGetInt64(out var n) ? n : 0;
    private static (int, int) Measure(string path)
    {
        try
        {
            using var stream = OpenRead(path);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            return (frame.PixelWidth, frame.PixelHeight);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return (0, 0); }
    }
    private static Catalog LoadGallery(string root, CancellationToken token)
    {
        using var stream = OpenRead(Path.Combine(root, "index.json"));
        using var doc = JsonDocument.Parse(stream);
        if (!doc.RootElement.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("无法识别画廊索引结构。");
        var result = new List<Photo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int missing = 0;
        foreach (var entry in entries.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array) continue;
            foreach (var image in images.EnumerateArray())
            {
                if (image.ValueKind != JsonValueKind.Object) continue;
                var file = Text(image, "file");
                if (file.Length == 0 || Path.GetFileName(file) != file || !Formats.Contains(Path.GetExtension(file))) { missing++; continue; }
                var info = new FileInfo(Path.Combine(root, "images", file));
                if (!info.Exists) { missing++; continue; }
                if (!seen.Add(file)) continue;
                int w = (int)Math.Clamp(Integer(image, "width"), 0, int.MaxValue), h = (int)Math.Clamp(Integer(image, "height"), 0, int.MaxValue);
                if (w == 0 || h == 0) (w, h) = Measure(info.FullName);
                string prompt = Text(entry, "prompt"), model = Text(image, "model");
                if (prompt.Length == 0) prompt = Text(image, "revisedPrompt");
                var title = Text(entry, "title");
                if (title.Length == 0) title = Summarize(prompt);
                if (title.Length == 0) title = Path.GetFileNameWithoutExtension(file);
                var timestamp = Integer(entry, "createdAt");
                var added = timestamp > 0 && timestamp < 253402300799999L ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp).LocalDateTime : info.LastWriteTime;
                try { result.Add(new("dsh:" + file, info.FullName, title, prompt, model.Length > 0 ? model : Text(entry, "model"), added, w, h, Format(info), info.Length)); }
                catch (FileNotFoundException) { missing++; }
            }
        }
        return new(result, missing, root);
    }
    private static string Summarize(string prompt)
    {
        var lines = prompt.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            foreach (var prefix in new[] { "【场景】", "场景：", "场景:", "Scene:" })
            {
                if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                var scene = line[prefix.Length..].Split(['，', '。', ';', '；'], 2)[0].Trim();
                if (scene.Length > 0) return scene;
            }
        }
        return lines.FirstOrDefault() ?? "";
    }
    private static string Format(FileInfo info) => info.Extension.TrimStart('.').ToUpperInvariant() switch { "JPEG" => "JPG", "TIFF" => "TIF", var ext => ext };
    private static Catalog LoadFolder(string root, CancellationToken token)
    {
        var photos = new List<Photo>(); int missing = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        foreach (string path in Directory.EnumerateFiles(root, "*", options))
        {
            token.ThrowIfCancellationRequested();
            if (!Formats.Contains(Path.GetExtension(path))) continue;
            try
            {
                var info = new FileInfo(path);
                var (w, h) = Measure(path);
                photos.Add(new("file:" + info.FullName.ToUpperInvariant(), info.FullName, Path.GetFileNameWithoutExtension(path), "", "", info.LastWriteTime, w, h, Format(info), info.Length));
            }
            catch (IOException) { missing++; }
            catch (UnauthorizedAccessException) { missing++; }
        }
        return new(photos, missing, root);
    }
}
