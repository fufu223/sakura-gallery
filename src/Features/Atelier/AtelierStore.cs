using System.IO;
using System.Text.Json;

namespace PrismShelf.Atelier;

/// <summary>
/// 画集原型的本地轻量状态存储，模拟后端数据库中的收藏、自定义展架、来源目录与外观偏好。
/// 持久化至 <c>%LOCALAPPDATA%\PrismShelf\atelier.json</c>（或 <c>PRISMSHELF_DATA</c>），绝不写入原始图片目录。
/// </summary>
internal sealed class AtelierStore
{
    public static readonly IReadOnlyList<string> DefaultShelfNames = ["本命精选", "壁纸候选", "构图灵感"];

    private readonly string path;
    private readonly bool persistWrites;
    private AtelierState data;

    public AtelierStore(bool persistWrites = true)
    {
        this.persistWrites = persistWrites;
        path = ResolvePath();
        data = Read();
    }

    public string Directory
    {
        get => data.Directory;
        set
        {
            data.Directory = value;
            Save();
        }
    }

    public bool IncludeAllRatings
    {
        get => data.IncludeAllRatings;
        set
        {
            data.IncludeAllRatings = value;
            Save();
        }
    }

    public bool LightTheme
    {
        get => data.LightTheme;
        set
        {
            data.LightTheme = value;
            Save();
        }
    }

    public bool CelWallMode
    {
        get => data.CelWallMode;
        set
        {
            data.CelWallMode = value;
            Save();
        }
    }

    /// <summary>获取轻小说文库所选的本地目录，未选择时返回空字符串。</summary>
    internal string NovelDirectory => data.NovelDirectory ?? "";

    /// <summary>记录文库目录。返回 false 时，目录仅在当前窗口生效。</summary>
    internal bool SelectNovelDirectory(string directory)
    {
        data.NovelDirectory = directory;
        return TrySave();
    }

    /// <summary>读取该 EPUB 最后打开的零基章节，首次阅读时返回零。</summary>
    internal int GetNovelChapter(string file) => data.NovelChapters.GetValueOrDefault(file);

    /// <summary>保存该 EPUB 的零基章节。返回 false 时，本次进度仍在当前窗口可用。</summary>
    internal bool SetNovelChapter(string file, int chapter)
    {
        data.NovelChapters[file] = chapter;
        return TrySave();
    }

    public IReadOnlyList<string> FavoritePaths => data.Favorites;

    /// <summary>首次使用且收藏为空时，从当前画集挑选不同章节的精选作品预置三个个人展架。</summary>
    public void EnsureSeeded(AtelierCollection collection)
    {
        if (data.Seeded || data.Favorites.Count > 0 || collection.Chapters.Count == 0) return;
        var picks = collection.Featured.Select(f => f.Piece).ToList();
        if (picks.Count < 8)
        {
            foreach (var p in collection.AllPieces)
            {
                if (picks.All(x => !string.Equals(x.FilePath, p.FilePath, StringComparison.OrdinalIgnoreCase)))
                {
                    picks.Add(p);
                    if (picks.Count >= 8) break;
                }
            }
        }

        for (int i = 0; i < picks.Count && i < 8; i++)
        {
            string file = picks[i].FilePath;
            data.Favorites.Add(file);
            data.Shelves[file] = DefaultShelfNames[i % DefaultShelfNames.Count];
        }

        data.Seeded = true;
        Save();
    }

    public bool IsFavorite(string filePath) =>
        data.Favorites.Contains(filePath, StringComparer.OrdinalIgnoreCase);

    /// <summary>切换收藏状态，新收藏默认放入指定展架。</summary>
    public bool ToggleFavorite(string filePath, string defaultShelf = "本命精选")
    {
        int index = data.Favorites.FindIndex(f => string.Equals(f, filePath, StringComparison.OrdinalIgnoreCase));
        bool nowFavorite;
        if (index >= 0)
        {
            data.Favorites.RemoveAt(index);
            data.Shelves.Remove(filePath);
            nowFavorite = false;
        }
        else
        {
            data.Favorites.Insert(0, filePath);
            data.Shelves[filePath] = defaultShelf;
            nowFavorite = true;
        }

        data.Seeded = true;
        Save();
        return nowFavorite;
    }

    public string GetShelf(string filePath) =>
        data.Shelves.TryGetValue(filePath, out string? shelf) && !string.IsNullOrWhiteSpace(shelf)
            ? shelf
            : DefaultShelfNames[0];

    public void SetShelf(string filePath, string shelf)
    {
        if (!IsFavorite(filePath)) data.Favorites.Insert(0, filePath);
        data.Shelves[filePath] = shelf;
        data.Seeded = true;
        Save();
    }

    public void Save() => TrySave();

    private bool TrySave()
    {
        if (!persistWrites)
        {
            return false;
        }
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(data));
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
            return false;
        }
    }

    private AtelierState Read()
    {
        try
        {
            if (!File.Exists(path)) return new();
            var loaded = JsonSerializer.Deserialize<AtelierState>(File.ReadAllText(path)) ?? new();
            loaded.Favorites ??= [];
            loaded.Shelves = new Dictionary<string, string>(loaded.Shelves ?? [], StringComparer.OrdinalIgnoreCase);
            loaded.NovelChapters = new Dictionary<string, int>(loaded.NovelChapters ?? [], StringComparer.OrdinalIgnoreCase);
            return loaded;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    private static string ResolvePath()
    {
        string? isolated = Environment.GetEnvironmentVariable("PRISMSHELF_DATA");
        string root = !string.IsNullOrWhiteSpace(isolated)
            ? isolated
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismShelf");
        return Path.Combine(root, "atelier.json");
    }

    private sealed class AtelierState
    {
        public string Directory { get; set; } = "";
        public bool IncludeAllRatings { get; set; }
        public bool LightTheme { get; set; } = true;
        public bool CelWallMode { get; set; }
        public string? NovelDirectory { get; set; }
        public Dictionary<string, int> NovelChapters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Seeded { get; set; }
        public List<string> Favorites { get; set; } = [];
        public Dictionary<string, string> Shelves { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }
}
