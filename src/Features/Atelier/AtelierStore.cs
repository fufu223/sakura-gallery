using System.IO;
using System.Text.Json;
using PrismShelf.Core.Diagnostics;
using PrismShelf.Core.Platform;
using PrismShelf.Features.Anime;
using PrismShelf.Features.Audio;
using PrismShelf.Features.Novels;

namespace PrismShelf.Atelier;

/// <summary>
/// 画集原型的本地轻量状态存储，模拟后端数据库中的收藏、自定义展架、来源目录与外观偏好。
/// 持久化至 <c>%LOCALAPPDATA%\PrismShelf\atelier.json</c>（或 <c>PRISMSHELF_DATA</c>），绝不写入原始图片目录。
/// </summary>
internal sealed class AtelierStore
{
    public static readonly IReadOnlyList<string> DefaultShelfNames = ["本命精选", "壁纸候选", "构图灵感"];

    private readonly object ioLock = new();
    private readonly string path;
    private readonly bool persistWrites;
    private readonly HashSet<string> favoriteSet = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> audioFavoriteSet = new(StringComparer.OrdinalIgnoreCase);
    private AtelierState data;

    /// <summary>若启动读取遇到配置损坏或读写异常，存放面向用户的中文提示。</summary>
    internal string? CorruptionNotice { get; private set; }

    public AtelierStore(bool persistWrites = true)
    {
        this.persistWrites = persistWrites;
        path = ResolvePath();
        data = Read();
        RebuildFavoriteSets();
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

    /// <summary>获取已保存的主窗口位置与最大化状态。</summary>
    internal WindowPlacement? WindowPlacement => data.WindowPlacement;

    /// <summary>保存主窗口位置与最大化状态。</summary>
    internal bool SaveWindowPlacement(WindowPlacement placement)
    {
        lock (ioLock)
        {
            data.WindowPlacement = placement;
            return TrySave();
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

    /// <summary>托管 EPUB 目录与自选只读目录分开，随本机数据根目录隔离。</summary>
    internal string ManagedNovelDirectory => Path.Combine(Path.GetDirectoryName(path)!, "novels", "epub");

    /// <summary>轻小说元数据与缩略封面缓存根目录，随本机数据根目录隔离。</summary>
    internal string NovelCacheDirectory => Path.Combine(Path.GetDirectoryName(path)!, "novels");

    /// <summary>读取该 EPUB 的续读位置，优先匹配内容哈希键，不存在时兼容旧路径与旧章索引。</summary>
    internal NovelReadingPosition GetNovelPosition(string file, string? contentKey = null)
    {
        if (!string.IsNullOrEmpty(contentKey) && data.NovelPositions.TryGetValue(contentKey, out var keyed))
        {
            return keyed;
        }
        return data.NovelPositions.GetValueOrDefault(file) ?? new(data.NovelChapters.GetValueOrDefault(file), 0);
    }

    /// <summary>仅当 EPUB 已读过时返回 true，供书架呈现续读标记。</summary>
    internal bool HasNovelProgress(string file, string? contentKey = null) =>
        (!string.IsNullOrEmpty(contentKey) && (data.NovelPositions.ContainsKey(contentKey) || data.NovelChapters.ContainsKey(contentKey))) ||
        data.NovelPositions.ContainsKey(file) || data.NovelChapters.ContainsKey(file);

    /// <summary>记录该 EPUB 的阅读位置。优先写入内容哈希键并清理旧路径键；写入失败时仍在当前窗口保留。</summary>
    internal bool SetNovelPosition(string file, NovelReadingPosition position, string? contentKey = null)
    {
        string targetKey = !string.IsNullOrEmpty(contentKey) ? contentKey : file;
        data.NovelPositions[targetKey] = position;
        data.NovelLastRead[targetKey] = DateTimeOffset.UtcNow;
        data.NovelChapters.Remove(targetKey);
        if (!string.Equals(targetKey, file, StringComparison.OrdinalIgnoreCase))
        {
            data.NovelPositions.Remove(file);
            data.NovelLastRead.Remove(file);
            data.NovelChapters.Remove(file);
        }
        return TrySave();
    }

    /// <summary>返回最近一次成功显示的阅读位置的记录时间。旧存档没有时间时排在末尾。</summary>
    internal DateTimeOffset GetNovelLastRead(string path, string? contentKey = null)
    {
        if (!string.IsNullOrEmpty(contentKey) && data.NovelLastRead.TryGetValue(contentKey, out var keyed))
        {
            return keyed;
        }
        return data.NovelLastRead.GetValueOrDefault(path);
    }

    /// <summary>查询此本地 EPUB 是否在珍藏中。</summary>
    internal bool IsNovelFavorite(string path, string? contentKey = null) =>
        (!string.IsNullOrEmpty(contentKey) && data.NovelFavorites.ContainsKey(contentKey)) ||
        data.NovelFavorites.ContainsKey(path);

    /// <summary>取得用户给这本书设置的分组，空字符串表示未分组。</summary>
    internal string GetNovelFavoriteGroup(string path, string? contentKey = null)
    {
        if (!string.IsNullOrEmpty(contentKey) && data.NovelFavorites.TryGetValue(contentKey, out var keyed))
        {
            return keyed ?? "";
        }
        return data.NovelFavorites.GetValueOrDefault(path) ?? "";
    }

    /// <summary>保存珍藏成员和分组。优先写入内容哈希键并清理旧路径键；写入失败时返回 false。</summary>
    internal bool SetNovelFavorite(string path, bool favorite, string? group = null, string? contentKey = null)
    {
        string targetKey = !string.IsNullOrEmpty(contentKey) ? contentKey : path;
        if (favorite)
        {
            data.NovelFavorites[targetKey] = group?.Trim() ?? "";
            if (!string.Equals(targetKey, path, StringComparison.OrdinalIgnoreCase))
            {
                data.NovelFavorites.Remove(path);
            }
        }
        else
        {
            data.NovelFavorites.Remove(targetKey);
            if (!string.Equals(targetKey, path, StringComparison.OrdinalIgnoreCase))
            {
                data.NovelFavorites.Remove(path);
            }
        }
        return TrySave();
    }

    /// <summary>书架使用的画集原图路径，null 表示内置壁纸。</summary>
    internal string? NovelWallpaperPath => data.NovelWallpaperPath;

    /// <summary>由用户在画集详情设置过的原图路径，按最近设置顺序排列。</summary>
    internal IReadOnlyList<string> NovelWallpaperHistory => data.NovelWallpaperHistory;

    /// <summary>选择书架壁纸。来自画集详情的选择会加入历史，写入失败时在本次会话生效。</summary>
    internal bool SelectNovelWallpaper(string? file, bool fromGallery = false)
    {
        if (fromGallery && file != null)
        {
            data.NovelWallpaperHistory.RemoveAll(existing => string.Equals(existing, file, StringComparison.OrdinalIgnoreCase));
            data.NovelWallpaperHistory.Insert(0, file);
        }
        data.NovelWallpaperPath = file;
        return TrySave();
    }

    /// <summary>获取独立于艺术室外观的阅读偏好。</summary>
    internal NovelReaderSettings NovelSettings => data.NovelSettings ?? new();

    /// <summary>保存阅读偏好；返回 false 表示仅在当前窗口生效。</summary>
    internal bool SetNovelSettings(NovelReaderSettings settings)
    {
        data.NovelSettings = settings;
        return TrySave();
    }

    /// <summary>获取原声唱片馆所选的只读本地目录，未选择时返回空字符串。</summary>
    internal string AudioDirectory => data.Audio?.Directory ?? "";

    /// <summary>获取原声唱片馆偏好；旧版存档缺少 <c>Audio</c> 节点时按默认值初始化。</summary>
    internal AudioPreferences AudioSettings => data.Audio ??= new AudioPreferences().Normalize();

    /// <summary>记录原声唱片馆只读目录；写入失败时仍保留当前会话状态并返回 false。</summary>
    internal bool SelectAudioDirectory(string directory)
    {
        AudioSettings.Directory = directory?.Trim() ?? "";
        return TrySave();
    }

    /// <summary>查询曲目是否已加入原声珍藏歌单（O(1)）。</summary>
    internal bool IsAudioFavorite(string filePath) => audioFavoriteSet.Contains(filePath);

    /// <summary>切换曲目珍藏状态，返回切换后的收藏结果。</summary>
    internal bool ToggleAudioFavorite(string filePath)
    {
        var prefs = AudioSettings;
        int idx = prefs.FavoritePaths.FindIndex(p => string.Equals(p, filePath, StringComparison.OrdinalIgnoreCase));
        bool nowFavorite;
        if (idx >= 0)
        {
            prefs.FavoritePaths.RemoveAt(idx);
            audioFavoriteSet.Remove(filePath);
            nowFavorite = false;
        }
        else
        {
            prefs.FavoritePaths.Insert(0, filePath);
            audioFavoriteSet.Add(filePath);
            nowFavorite = true;
        }
        TrySave();
        return nowFavorite;
    }

    /// <summary>持久化原声音量、播放模式、最近曲目与氛围混音参数；失败时保留会话内状态。</summary>
    internal bool SaveAudioSettings(AudioPreferences settings)
    {
        data.Audio = settings.Normalize();
        RebuildAudioFavoriteSet();
        return TrySave();
    }

    /// <summary>获取在线番剧偏好；旧版存档缺少 <c>Anime</c> 节点时按默认值初始化。</summary>
    internal AnimePreferences AnimeSettings => data.Anime ??= new AnimePreferences().Normalize();

    /// <summary>保存番剧规则源订阅、弹幕/倍速与偏好设置。</summary>
    internal bool SaveAnimeSettings(AnimePreferences settings)
    {
        data.Anime = settings.Normalize();
        return TrySave();
    }

    /// <summary>查询番剧是否已在我的追番列表中。</summary>
    internal bool IsAnimeFollowed(string subjectId) =>
        AnimeSettings.FollowedSubjects.ContainsKey(subjectId);

    /// <summary>切换番剧追番状态并返回切换后结果。</summary>
    internal bool ToggleAnimeFollow(AnimeSubject subject) => ToggleAnimeFollow(subject, out _);

    /// <summary>切换番剧追番状态；取消追番时输出原摘要以便提供撤销操作。</summary>
    internal bool ToggleAnimeFollow(AnimeSubject subject, out AnimeSubjectSummary? removedSummary)
    {
        var prefs = AnimeSettings;
        bool nowFollowed;
        if (prefs.FollowedSubjects.TryGetValue(subject.Id, out var existing))
        {
            removedSummary = existing;
            prefs.FollowedSubjects.Remove(subject.Id);
            nowFollowed = false;
        }
        else
        {
            removedSummary = null;
            prefs.FollowedSubjects[subject.Id] = AnimeSubjectSummary.FromSubject(subject);
            nowFollowed = true;
        }
        TrySave();
        return nowFollowed;
    }

    /// <summary>恢复此前被取消追番的作品摘要（保留原状态与时间）。</summary>
    internal void RestoreAnimeFollow(AnimeSubjectSummary summary)
    {
        if (string.IsNullOrWhiteSpace(summary.Id)) return;
        var prefs = AnimeSettings;
        summary.FollowStatus = AnimeSubjectSummary.NormalizeFollowStatus(summary.FollowStatus);
        prefs.FollowedSubjects[summary.Id] = summary;
        TrySave();
    }

    /// <summary>更新已追番作品的观看状态（watching / wish / done）。</summary>
    internal string SetAnimeFollowStatus(string subjectId, string status)
    {
        string normalized = AnimeSubjectSummary.NormalizeFollowStatus(status);
        var prefs = AnimeSettings;
        if (prefs.FollowedSubjects.TryGetValue(subjectId, out var existing))
        {
            existing.FollowStatus = normalized;
            TrySave();
        }
        return normalized;
    }

    /// <summary>获取番剧上次在线观看断点。</summary>
    internal AnimeWatchRecord? GetAnimeProgress(string subjectId) =>
        AnimeSettings.WatchHistory.GetValueOrDefault(subjectId);

    /// <summary>记录在线观看断点与偏好源站。</summary>
    internal bool SaveAnimeProgress(AnimeWatchRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.SubjectId)) return false;
        var prefs = AnimeSettings;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        prefs.WatchHistory[record.SubjectId] = record;
        if (!string.IsNullOrWhiteSpace(record.SourceId))
        {
            prefs.PreferredSourceId = record.SourceId;
        }
        return TrySave();
    }

    /// <summary>番剧元数据与海报缓存目录，随 <c>PRISMSHELF_DATA</c> 隔离。</summary>
    internal string GetAnimeCacheDirectory() => Path.Combine(Path.GetDirectoryName(path)!, "anime-cache");

    /// <summary>WebView2 运行时数据目录，随 <c>PRISMSHELF_DATA</c> 隔离。</summary>
    internal string GetWebView2DataDirectory() => Path.Combine(Path.GetDirectoryName(path)!, "webview2-data");

    /// <summary>番剧高清截图输出目录：隔离模式下写入 <c>PRISMSHELF_DATA\anime-snapshots</c>，日常写入系统图片目录。</summary>
    internal string GetAnimeSnapshotsDirectory()
    {
        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PRISMSHELF_DATA")))
        {
            return Path.Combine(Path.GetDirectoryName(path)!, "anime-snapshots");
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "映集截图");
    }

    public IReadOnlyList<string> FavoritePaths => data.Favorites;

    /// <summary>全部展架名称（含内置 3 个默认展架与用户新建的自定义展架）。</summary>
    public IReadOnlyList<string> ShelfNames => data.CustomShelves ?? [.. DefaultShelfNames];

    /// <summary>新增自定义展架；空名、保留名「全部珍藏」或重复名时返回 false。</summary>
    public bool AddCustomShelf(string name)
    {
        string trimmed = name?.Trim() ?? "";
        if (trimmed.Length == 0 || string.Equals(trimmed, "全部珍藏", StringComparison.Ordinal)) return false;
        data.CustomShelves ??= [.. DefaultShelfNames];
        if (data.CustomShelves.Any(s => string.Equals(s, trimmed, StringComparison.OrdinalIgnoreCase))) return false;
        data.CustomShelves.Add(trimmed);
        return TrySave();
    }

    /// <summary>删除自定义展架（内置 3 个展架不可删除），并清理其成员归属而不取消收藏。</summary>
    public bool DeleteCustomShelf(string name)
    {
        if (DefaultShelfNames.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase))) return false;
        data.CustomShelves ??= [.. DefaultShelfNames];
        int removed = data.CustomShelves.RemoveAll(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return false;
        if (data.MultiShelves is not null)
        {
            foreach (var list in data.MultiShelves.Values)
            {
                list.RemoveAll(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase));
            }
        }
        foreach (string key in data.Shelves.Keys.ToList())
        {
            if (string.Equals(data.Shelves[key], name, StringComparison.OrdinalIgnoreCase))
            {
                data.Shelves[key] = GetShelves(key).FirstOrDefault() ?? DefaultShelfNames[0];
            }
        }
        return TrySave();
    }

    /// <summary>获取单幅画作所属的全部展架列表。</summary>
    public IReadOnlyList<string> GetShelves(string filePath)
    {
        if (data.MultiShelves is not null && data.MultiShelves.TryGetValue(filePath, out var list) && list.Count > 0)
        {
            return list;
        }
        if (data.Shelves.TryGetValue(filePath, out string? legacy) && !string.IsNullOrWhiteSpace(legacy))
        {
            return [legacy];
        }
        return [];
    }

    /// <summary>查询单幅画作是否归属于指定展架。</summary>
    public bool IsInShelf(string filePath, string shelf) =>
        GetShelves(filePath).Any(s => string.Equals(s, shelf, StringComparison.OrdinalIgnoreCase));

    /// <summary>切换单幅画作在指定展架的归属（支持多展架并存），加入展架时自动收藏。</summary>
    public bool ToggleShelfMembership(string filePath, string shelf)
    {
        data.MultiShelves ??= new(StringComparer.OrdinalIgnoreCase);
        if (!data.MultiShelves.TryGetValue(filePath, out var list))
        {
            list = GetShelves(filePath).ToList();
            data.MultiShelves[filePath] = list;
        }
        int idx = list.FindIndex(s => string.Equals(s, shelf, StringComparison.OrdinalIgnoreCase));
        bool added;
        if (idx >= 0)
        {
            list.RemoveAt(idx);
            added = false;
        }
        else
        {
            list.Add(shelf);
            added = true;
            if (favoriteSet.Add(filePath)) data.Favorites.Insert(0, filePath);
        }
        data.Shelves[filePath] = list.FirstOrDefault() ?? "";
        if (string.IsNullOrEmpty(data.Shelves[filePath])) data.Shelves.Remove(filePath);
        data.Seeded = true;
        Save();
        return added;
    }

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
            favoriteSet.Add(file);
            data.Shelves[file] = DefaultShelfNames[i % DefaultShelfNames.Count];
            data.MultiShelves ??= new(StringComparer.OrdinalIgnoreCase);
            data.MultiShelves[file] = [data.Shelves[file]];
        }

        data.Seeded = true;
        Save();
    }

    public bool IsFavorite(string filePath) => favoriteSet.Contains(filePath);

    /// <summary>切换收藏状态，新收藏默认放入指定展架。</summary>
    public bool ToggleFavorite(string filePath, string defaultShelf = "本命精选")
    {
        int index = data.Favorites.FindIndex(f => string.Equals(f, filePath, StringComparison.OrdinalIgnoreCase));
        bool nowFavorite;
        if (index >= 0)
        {
            data.Favorites.RemoveAt(index);
            favoriteSet.Remove(filePath);
            data.Shelves.Remove(filePath);
            data.MultiShelves?.Remove(filePath);
            nowFavorite = false;
        }
        else
        {
            data.Favorites.Insert(0, filePath);
            favoriteSet.Add(filePath);
            data.Shelves[filePath] = defaultShelf;
            data.MultiShelves ??= new(StringComparer.OrdinalIgnoreCase);
            data.MultiShelves[filePath] = [defaultShelf];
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
        if (favoriteSet.Add(filePath)) data.Favorites.Insert(0, filePath);
        data.Shelves[filePath] = shelf;
        data.MultiShelves ??= new(StringComparer.OrdinalIgnoreCase);
        data.MultiShelves[filePath] = [shelf];
        data.Seeded = true;
        Save();
    }

    private void RebuildFavoriteSets()
    {
        favoriteSet.Clear();
        foreach (string f in data.Favorites)
        {
            if (!string.IsNullOrWhiteSpace(f)) favoriteSet.Add(f);
        }
        RebuildAudioFavoriteSet();
    }

    private void RebuildAudioFavoriteSet()
    {
        audioFavoriteSet.Clear();
        if (data.Audio?.FavoritePaths is null) return;
        foreach (string f in data.Audio.FavoritePaths)
        {
            if (!string.IsNullOrWhiteSpace(f)) audioFavoriteSet.Add(f);
        }
    }

    public void Save() => TrySave();

    private bool TrySave()
    {
        if (!persistWrites)
        {
            return false;
        }
        lock (ioLock)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string backup = path + ".bak";
            try
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temporary, JsonSerializer.Serialize(data));
                if (File.Exists(path))
                {
                    try
                    {
                        File.Copy(path, backup, overwrite: true);
                    }
                    catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException)
                    {
                        AppLogger.Warn("轮转 atelier.json.bak 备份失败，继续原子写入主配置", backupError);
                    }
                }
                File.Move(temporary, path, overwrite: true);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warn($"写入配置失败：{path}", error);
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
    }

    private AtelierState Read()
    {
        try
        {
            if (!File.Exists(path)) return new();
            var loaded = JsonSerializer.Deserialize<AtelierState>(File.ReadAllText(path)) ?? new();
            return NormalizeLoadedState(loaded);
        }
        catch (JsonException error)
        {
            string quarantinePath = QuarantineCorruptFile();
            AppLogger.Error($"配置文件 JSON 损坏，已隔离至 {quarantinePath}", error);
            if (TryRestoreBackup(out AtelierState? restored) && restored is not null)
            {
                CorruptionNotice = $"检测到配置文件损坏，已将原文件隔离保留至 {Path.GetFileName(quarantinePath)}，并从最近备份自动恢复。";
                return restored;
            }

            CorruptionNotice = $"检测到配置文件损坏，已将原文件隔离保留至 {Path.GetFileName(quarantinePath)}，暂以默认设置启动（不会覆盖原文件）。";
            return new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error($"读取配置文件失败：{path}", error);
            CorruptionNotice = $"无法读取配置文件（{error.Message}），暂以默认设置启动。";
            return new();
        }
    }

    private static AtelierState NormalizeLoadedState(AtelierState loaded)
    {
        if (loaded.SchemaVersion <= 0) loaded.SchemaVersion = 1;
        loaded.Favorites ??= [];
        loaded.Shelves = new Dictionary<string, string>(loaded.Shelves ?? [], StringComparer.OrdinalIgnoreCase);
        loaded.CustomShelves = (loaded.CustomShelves ?? [.. DefaultShelfNames])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (string def in DefaultShelfNames)
        {
            if (!loaded.CustomShelves.Any(s => string.Equals(s, def, StringComparison.OrdinalIgnoreCase)))
            {
                loaded.CustomShelves.Add(def);
            }
        }
        var multi = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (loaded.MultiShelves is not null)
        {
            foreach (var (k, list) in loaded.MultiShelves)
            {
                multi[k] = (list ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
        foreach (var (k, shelf) in loaded.Shelves)
        {
            if (string.IsNullOrWhiteSpace(shelf)) continue;
            if (!multi.TryGetValue(k, out var existing))
            {
                multi[k] = [shelf];
            }
            else if (!existing.Any(s => string.Equals(s, shelf, StringComparison.OrdinalIgnoreCase)))
            {
                existing.Insert(0, shelf);
            }
        }
        loaded.MultiShelves = multi;
        loaded.NovelChapters = new Dictionary<string, int>(loaded.NovelChapters ?? [], StringComparer.OrdinalIgnoreCase);
        loaded.NovelPositions = new Dictionary<string, NovelReadingPosition>(loaded.NovelPositions ?? [], StringComparer.OrdinalIgnoreCase);
        loaded.NovelFavorites = new Dictionary<string, string>(loaded.NovelFavorites ?? [], StringComparer.OrdinalIgnoreCase);
        loaded.NovelLastRead = new Dictionary<string, DateTimeOffset>(loaded.NovelLastRead ?? [], StringComparer.OrdinalIgnoreCase);
        loaded.NovelWallpaperHistory = (loaded.NovelWallpaperHistory ?? [])
            .Where(file => !string.IsNullOrWhiteSpace(file) && Path.IsPathFullyQualified(file))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!loaded.NovelWallpaperHistory.Contains(loaded.NovelWallpaperPath ?? "", StringComparer.OrdinalIgnoreCase))
        {
            loaded.NovelWallpaperPath = null;
        }
        loaded.Audio = (loaded.Audio ?? new AudioPreferences()).Normalize();
        loaded.Anime = (loaded.Anime ?? new AnimePreferences()).Normalize();
        return loaded;
    }

    private string QuarantineCorruptFile()
    {
        string dir = Path.GetDirectoryName(path)!;
        string timestamp = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss");
        string candidate = Path.Combine(dir, $"atelier.corrupt.{timestamp}.json");
        if (File.Exists(candidate))
        {
            candidate = Path.Combine(dir, $"atelier.corrupt.{timestamp}-{Guid.NewGuid().ToString("N")[..6]}.json");
        }
        try
        {
            File.Move(path, candidate);
            return candidate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Error($"无法将损坏配置文件移动至隔离路径：{candidate}", ex);
            return path;
        }
    }

    private bool TryRestoreBackup(out AtelierState? restored)
    {
        string backup = path + ".bak";
        restored = null;
        if (!File.Exists(backup))
        {
            return false;
        }
        try
        {
            var loaded = JsonSerializer.Deserialize<AtelierState>(File.ReadAllText(backup));
            if (loaded is null)
            {
                return false;
            }
            restored = NormalizeLoadedState(loaded);
            AppLogger.Info($"已从备份 {backup} 恢复配置状态");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            AppLogger.Warn($"尝试从 {backup} 恢复配置失败", ex);
            return false;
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
        public int SchemaVersion { get; set; } = 1;
        public WindowPlacement? WindowPlacement { get; set; }
        public string Directory { get; set; } = "";
        public bool IncludeAllRatings { get; set; }
        public bool LightTheme { get; set; } = true;
        public bool CelWallMode { get; set; }
        public string? NovelDirectory { get; set; }
        public string? NovelWallpaperPath { get; set; }
        public List<string> NovelWallpaperHistory { get; set; } = [];
        public Dictionary<string, int> NovelChapters { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, NovelReadingPosition> NovelPositions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> NovelFavorites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, DateTimeOffset> NovelLastRead { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public NovelReaderSettings? NovelSettings { get; set; }
        public AudioPreferences? Audio { get; set; }
        public AnimePreferences? Anime { get; set; }
        public bool Seeded { get; set; }
        public List<string> Favorites { get; set; } = [];
        public Dictionary<string, string> Shelves { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string>? CustomShelves { get; set; }
        public Dictionary<string, List<string>>? MultiShelves { get; set; }
    }
}
