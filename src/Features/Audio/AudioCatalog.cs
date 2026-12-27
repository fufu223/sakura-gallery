using System.IO;
using System.Text.Json;
using PrismShelf.Core.Diagnostics;
using PrismShelf.Core.Storage;

namespace PrismShelf.Features.Audio;

/// <summary>
/// 本地只读原声目录扫描器。递归枚举受支持音频文件并按专辑聚合为唱片架视图数据，
/// 跳过重解析点与无权限目录，全程不对原目录做任何写操作。
/// </summary>
internal static class AudioCatalog
{
    public static readonly string[] DefaultMoods = ["全部原声", "深夜阅读", "雨夜独白", "樱风午后", "治愈日常", "燃系作画"];

    /// <summary>异步扫描指定本地目录并返回按专辑分组的原声馆藏。</summary>
    /// <param name="directory">只读本地原声根目录。</param>
    /// <param name="progress">可选阶段文案回执。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public static Task<AudioCollection> LoadAsync(
        string directory,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Scan(directory, progress, cancellationToken), cancellationToken);

    private static AudioCollection Scan(
        string directory,
        IProgress<string>? progress,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return AudioCollection.Empty;
        }

        progress?.Report("正在枚举本地原声目录…");
        var files = new List<string>();
        EnumerateAudioFiles(directory, files, token);
        if (files.Count == 0)
        {
            return AudioCollection.Empty;
        }

        string coversDir = Path.Combine(AppDatabase.Shared.DataRootDirectory, "audio-covers");
        Dictionary<string, AudioIndexRow> cachedRows;
        bool dbAvailable = true;
        try
        {
            cachedRows = AppDatabase.Shared.LoadAudioRows(directory);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLogger.Warn("读取原声 SQLite 索引失败，降级为直接扫描", ex);
            cachedRows = new(StringComparer.OrdinalIgnoreCase);
            dbAvailable = false;
        }

        var presentPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var upserts = new List<AudioIndexRow>();
        var coverPaths = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var parsed = new List<ParsedAudioFile>(files.Count);

        for (int i = 0; i < files.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (i == 0 || (i + 1) % 4 == 0 || i == files.Count - 1)
            {
                progress?.Report($"正在解析音频标签与 LRC 歌词（{i + 1} / {files.Count}）…");
            }
            string file = files[i];
            presentPaths.Add(file);

            long size = 0;
            long mtime = 0;
            bool hasStat = false;
            try
            {
                var info = new FileInfo(file);
                size = info.Length;
                mtime = info.LastWriteTimeUtc.Ticks;
                hasStat = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            if (hasStat && cachedRows.TryGetValue(file, out var cached) &&
                cached.Size == size && cached.MtimeUtc == mtime)
            {
                parsed.Add(RestoreFromIndex(cached));
                coverPaths[file] = cached.CoverCachePath;
                continue;
            }

            var meta = AudioMetadataReader.ReadFile(file);
            string? coverPath = meta.EmbeddedCover is { Length: > 0 }
                ? AudioMetadataReader.SaveCachedCover(coversDir, file, meta.EmbeddedCover)
                : null;
            coverPaths[file] = coverPath;
            parsed.Add(meta);
            if (dbAvailable && hasStat)
            {
                upserts.Add(ToIndexRow(meta, size, mtime, coverPath));
            }
        }

        if (dbAvailable)
        {
            var removed = cachedRows.Keys.Where(p => !presentPaths.Contains(p)).ToList();
            if (upserts.Count > 0 || removed.Count > 0)
            {
                try
                {
                    AppDatabase.Shared.SyncAudioRows(upserts, removed);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    AppLogger.Warn("写入原声 SQLite 索引失败", ex);
                }
            }
        }

        var albumGroups = parsed
            .GroupBy(f => $"{Path.GetDirectoryName(f.FilePath)}|{f.Album}", StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.First().Album, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var albums = new List<AudioAlbum>(albumGroups.Count);
        var allTracks = new List<AudioTrack>(parsed.Count);

        for (int a = 0; a < albumGroups.Count; a++)
        {
            token.ThrowIfCancellationRequested();
            var group = albumGroups[a];
            var sortedFiles = group
                .OrderBy(f => f.DiscNumber > 0 ? f.DiscNumber : 1)
                .ThenBy(f => f.TrackNumber > 0 ? f.TrackNumber : int.MaxValue)
                .ThenBy(f => Path.GetFileName(f.FilePath), StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var lead = sortedFiles[0];
            string folder = Path.GetDirectoryName(lead.FilePath) ?? "";
            string albumId = $"alb-{a + 1:000}";
            string code = $"DISC {a + 1:00}";
            string folderName = Path.GetFileName(folder) ?? "";

            var cover = sortedFiles.Select(f =>
                    AudioMetadataReader.DecodeCoverBytes(f.EmbeddedCover)
                    ?? AudioMetadataReader.LoadCachedCover(coverPaths.GetValueOrDefault(f.FilePath)))
                .FirstOrDefault(bmp => bmp is not null)
                ?? AudioMetadataReader.LoadFolderCover(folder);

            string linerNotes = sortedFiles.Select(f => f.LinerNotes).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n))
                ?? TryReadLinerFile(folder)
                ?? $"本地只读目录索引，收录 {sortedFiles.Count} 首音轨。推荐配合「氛围白噪音叠层」与画集/轻小说跨馆伴读。";

            string year = sortedFiles.Select(f => f.Year).FirstOrDefault(y => !string.IsNullOrWhiteSpace(y)) ?? "OST";
            string composer = sortedFiles.Select(f => f.Composer).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? "群星";
            string label = sortedFiles.Select(f => f.Label).FirstOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? "LOCAL ARCHIVE";
            string catalogNo = sortedFiles.Select(f => f.CatalogNumber).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c))
                ?? $"SG-{a + 1:0000}";
            string category = InferCategory(lead.Genre, lead.Album, sortedFiles.Count);
            string obi = string.IsNullOrWhiteSpace(lead.Genre) ? "蒼き原声の記録盤" : lead.Genre;
            var moods = AudioMetadataReader.InferMoods($"{lead.Album} {lead.Title}", lead.Genre, folderName, a);

            var tracks = new List<AudioTrack>(sortedFiles.Count);
            for (int t = 0; t < sortedFiles.Count; t++)
            {
                var pf = sortedFiles[t];
                int sortNo = pf.TrackNumber > 0 ? pf.TrackNumber : t + 1;
                var track = new AudioTrack(
                    FilePath: pf.FilePath,
                    AlbumId: albumId,
                    TrackNumber: sortNo.ToString("00"),
                    TrackSort: sortNo,
                    Title: pf.Title,
                    Subtitle: pf.Subtitle,
                    Artist: pf.Artist,
                    Composer: pf.Composer,
                    AlbumTitle: pf.Album,
                    WorkName: pf.WorkName,
                    FormatLabel: pf.FormatLabel,
                    Duration: pf.Duration > TimeSpan.Zero ? pf.Duration : TimeSpan.FromMinutes(3),
                    Lyrics: pf.Lyrics,
                    Moods: moods,
                    DiscNumber: pf.DiscNumber > 0 ? pf.DiscNumber : 1,
                    SampleRate: pf.SampleRate,
                    BitDepth: pf.BitDepth,
                    BitrateKbps: pf.BitrateKbps,
                    ReplayGainTrackDb: pf.ReplayGainTrackDb,
                    ReplayGainTrackPeak: pf.ReplayGainTrackPeak);
                tracks.Add(track);
                allTracks.Add(track);
            }

            albums.Add(new AudioAlbum(
                Id: albumId,
                Code: code,
                CatalogNumber: catalogNo,
                Title: lead.Album,
                WorkName: lead.WorkName,
                Category: category,
                Year: year,
                Composer: composer,
                Label: label,
                FormatLabel: lead.FormatLabel,
                ObiText: obi,
                LinerNotes: linerNotes,
                Moods: moods,
                Cover: cover,
                Tracks: tracks));
        }

        var composers = albums
            .GroupBy(a => a.Composer, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(a => a.Tracks.Count))
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(g => new AudioComposerEntry(
                Name: g.Key,
                Initial: g.Key.Length > 0 ? g.Key[..1].ToUpperInvariant() : "♪",
                AlbumCount: g.Count(),
                TrackCount: g.Sum(a => a.Tracks.Count),
                RepresentativeWork: g.First().WorkName,
                LabelBadge: g.First().Label.Split(' ')[0],
                FirstAlbumId: g.First().Id))
            .ToList();

        return new AudioCollection(albums, allTracks, composers);
    }

    private static string InferCategory(string genre, string album, int count)
    {
        string text = $"{genre} {album}".ToLowerInvariant();
        if (text.Contains("piano") || text.Contains("钢琴")) return "钢琴改编";
        if (text.Contains("single") || text.Contains("op") || text.Contains("ed") || count <= 2) return "OP·ED 单曲";
        if (text.Contains("character") || text.Contains("角色")) return "角色歌";
        return "OST 原声";
    }

    private static string? TryReadLinerFile(string folder)
    {
        foreach (string name in new[] { "liner.txt", "notes.txt", "README.txt" })
        {
            string candidate = Path.Combine(folder, name);
            if (!File.Exists(candidate)) continue;
            try
            {
                string content = File.ReadAllText(candidate).Trim();
                if (content.Length > 0)
                {
                    return content.Length > 260 ? content[..260] + "…" : content;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
        return null;
    }

    private static ParsedAudioFile RestoreFromIndex(AudioIndexRow row)
    {
        AudioExtraMeta? extra = null;
        if (!string.IsNullOrWhiteSpace(row.ExtraJson))
        {
            try
            {
                extra = JsonSerializer.Deserialize<AudioExtraMeta>(row.ExtraJson);
            }
            catch (JsonException)
            {
            }
        }
        var lyrics = AudioMetadataReader.LoadSidecarLyrics(row.Path);
        if (lyrics.Count == 0 && !string.IsNullOrWhiteSpace(extra?.EmbeddedLyrics))
        {
            lyrics = AudioMetadataReader.ParseLrc(extra.EmbeddedLyrics);
        }
        return new ParsedAudioFile
        {
            FilePath = row.Path,
            Title = row.Title,
            Subtitle = extra?.Subtitle ?? "",
            Artist = row.Artist ?? "",
            AlbumArtist = row.AlbumArtist ?? "",
            Composer = extra?.Composer ?? "",
            Album = row.Album ?? "",
            WorkName = extra?.WorkName ?? "",
            Label = extra?.Label ?? "",
            CatalogNumber = extra?.CatalogNumber ?? "",
            Year = row.Year?.ToString() ?? "",
            Genre = extra?.Genre ?? "",
            LinerNotes = extra?.LinerNotes ?? "",
            DiscNumber = row.DiscNo > 0 ? row.DiscNo : 1,
            TrackNumber = row.TrackNo,
            SampleRate = row.SampleRate,
            BitDepth = row.BitDepth,
            BitrateKbps = row.BitrateKbps,
            ReplayGainTrackDb = row.ReplayGainTrack,
            ReplayGainTrackPeak = extra?.ReplayGainTrackPeak,
            FormatLabel = extra?.FormatLabel ?? Path.GetExtension(row.Path).TrimStart('.').ToUpperInvariant(),
            Duration = row.DurationMs > 0 ? TimeSpan.FromMilliseconds(row.DurationMs) : TimeSpan.Zero,
            EmbeddedLyrics = extra?.EmbeddedLyrics ?? "",
            Lyrics = lyrics,
        };
    }

    private static AudioIndexRow ToIndexRow(ParsedAudioFile file, long size, long mtimeUtcTicks, string? coverCachePath)
    {
        int? year = int.TryParse(file.Year, out int y) ? y : null;
        string extraJson = JsonSerializer.Serialize(new AudioExtraMeta(
            file.Subtitle, file.Composer, file.WorkName, file.Label,
            file.CatalogNumber, file.Genre, file.LinerNotes, file.FormatLabel, file.EmbeddedLyrics,
            file.ReplayGainTrackPeak));
        return new AudioIndexRow(
            file.FilePath,
            size,
            mtimeUtcTicks,
            file.Title,
            file.Artist.Length > 0 ? file.Artist : null,
            file.Album.Length > 0 ? file.Album : null,
            AlbumArtist: file.AlbumArtist.Length > 0 ? file.AlbumArtist : null,
            DiscNo: file.DiscNumber > 0 ? file.DiscNumber : 1,
            TrackNo: file.TrackNumber,
            Year: year,
            DurationMs: file.Duration > TimeSpan.Zero ? (int)Math.Min(int.MaxValue, file.Duration.TotalMilliseconds) : 0,
            SampleRate: file.SampleRate,
            BitDepth: file.BitDepth,
            BitrateKbps: file.BitrateKbps,
            ReplayGainTrack: file.ReplayGainTrackDb,
            CoverCachePath: coverCachePath,
            ExtraJson: extraJson);
    }

    private sealed record AudioExtraMeta(
        string Subtitle,
        string Composer,
        string WorkName,
        string Label,
        string CatalogNumber,
        string Genre,
        string LinerNotes,
        string FormatLabel,
        string EmbeddedLyrics,
        double? ReplayGainTrackPeak = null);

    private static void EnumerateAudioFiles(string directory, List<string> target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                token.ThrowIfCancellationRequested();
                if (AudioMetadataReader.IsSupportedAudio(file))
                {
                    target.Add(file);
                }
            }

            foreach (string sub in Directory.EnumerateDirectories(directory))
            {
                token.ThrowIfCancellationRequested();
                var attr = File.GetAttributes(sub);
                if ((attr & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }
                EnumerateAudioFiles(sub, target, token);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
