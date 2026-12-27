using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Audio;

/// <summary>原声循环播放模式。</summary>
internal enum AudioPlayMode
{
    Loop,
    Single,
    Shuffle,
}

internal sealed record LyricCue(TimeSpan Time, int Start);

/// <summary>单行同步歌词，支持日文原文、罗马音与中文译词。</summary>
/// <param name="Time">该行对应的起播时间戳。</param>
/// <param name="Primary">主歌词行（通常为原文）。</param>
/// <param name="Secondary">可选的第二行（如罗马音）。</param>
/// <param name="Translation">可选的中文译词。</param>
internal sealed record AudioLyricLine(TimeSpan Time, string Primary, string Secondary = "", string Translation = "")
{
    internal IReadOnlyList<LyricCue> Cues { get; init; } = [];
    internal TimeSpan RepeatShift { get; init; }
    public string TimeLabel => FormatDuration(Time);

    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }
        int totalSeconds = (int)Math.Round(duration.TotalSeconds);
        return $"{totalSeconds / 60}:{totalSeconds % 60:00}";
    }
}

/// <summary>单首原声曲目的只读索引信息。</summary>
internal sealed record AudioTrack(
    string FilePath,
    string AlbumId,
    string TrackNumber,
    int TrackSort,
    string Title,
    string Subtitle,
    string Artist,
    string Composer,
    string AlbumTitle,
    string WorkName,
    string FormatLabel,
    TimeSpan Duration,
    IReadOnlyList<AudioLyricLine> Lyrics,
    IReadOnlyList<string> Moods,
    int DiscNumber = 1,
    int SampleRate = 0,
    int BitDepth = 0,
    int BitrateKbps = 0,
    double? ReplayGainTrackDb = null,
    double? ReplayGainTrackPeak = null)
{
    public string DurationLabel => AudioLyricLine.FormatDuration(Duration);
}

/// <summary>原声唱片专辑视图模型，聚合同一目录或同名专辑下的曲目。</summary>
internal sealed record AudioAlbum(
    string Id,
    string Code,
    string CatalogNumber,
    string Title,
    string WorkName,
    string Category,
    string Year,
    string Composer,
    string Label,
    string FormatLabel,
    string ObiText,
    string LinerNotes,
    IReadOnlyList<string> Moods,
    BitmapSource? Cover,
    IReadOnlyList<AudioTrack> Tracks)
{
    public string TrackCountLabel => $"{Tracks.Count} 首";
    public string CatalogSummary => $"{CatalogNumber} · {Tracks.Count} 轨";
    public string TypoTitle => Title.Length > 20 ? Title[..20].TrimEnd() + "…" : Title;
}

/// <summary>按作曲家汇总的检索索引条目。</summary>
internal sealed record AudioComposerEntry(
    string Name,
    string Initial,
    int AlbumCount,
    int TrackCount,
    string RepresentativeWork,
    string LabelBadge,
    string FirstAlbumId)
{
    public string Summary => $"{RepresentativeWork} 等 {AlbumCount} 辑 · {TrackCount} 首";
}

/// <summary>一次只读扫描产出的完整原声馆藏。</summary>
internal sealed class AudioCollection
{
    public static readonly AudioCollection Empty = new([], [], []);

    public AudioCollection(
        IReadOnlyList<AudioAlbum> albums,
        IReadOnlyList<AudioTrack> tracks,
        IReadOnlyList<AudioComposerEntry> composers)
    {
        Albums = albums;
        Tracks = tracks;
        byPath = tracks.ToDictionary(t => t.FilePath, StringComparer.OrdinalIgnoreCase);
        Composers = composers;
    }

    public IReadOnlyList<AudioAlbum> Albums { get; }
    public IReadOnlyList<AudioTrack> Tracks { get; }
    public IReadOnlyList<AudioComposerEntry> Composers { get; }

    public AudioAlbum? FindAlbum(string? albumId) =>
        Albums.FirstOrDefault(album => string.Equals(album.Id, albumId, StringComparison.OrdinalIgnoreCase));

    private readonly Dictionary<string, AudioTrack> byPath;

    /// <summary>按本地路径查找曲目，未入库时返回空。</summary>
    public AudioTrack? FindTrack(string? filePath) => filePath is null ? null : byPath.GetValueOrDefault(filePath);

    /// <summary>按保存顺序解析库内条目，不访问外部路径。</summary>
    internal List<AudioTrack> Resolve(IEnumerable<string> paths) => paths.Select(FindTrack).OfType<AudioTrack>().ToList();
}

/// <summary>单路氛围白噪音的开关与音量配置。</summary>
internal sealed class AmbientChannelConfig
{
    public bool Enabled { get; set; }
    public int Volume { get; set; } = 40;
}

/// <summary>歌单以稳定标识关联曲目路径，源目录离线时仍保留顺序。</summary>
internal sealed class AudioPlaylist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public List<string> Paths { get; set; } = [];
    public long CreatedAt { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
}

/// <summary>持久化在 <c>atelier.json</c> 中的原声模块偏好（向后兼容追加字段）。</summary>
internal sealed class AudioPreferences
{
    public string Directory { get; set; } = "";
    public int Volume { get; set; } = 76;
    public bool Muted { get; set; }
    public AudioPlayMode PlayMode { get; set; } = AudioPlayMode.Loop;
    public List<string> FavoritePaths { get; set; } = [];
    public List<AudioPlaylist> Playlists { get; set; } = [];
    public List<string> RecentPaths { get; set; } = [];
    public Dictionary<string, int> LyricOffsetsMs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string>? QueuePaths { get; set; }
    public string? LastTrackPath { get; set; }
    public double LastPositionSeconds { get; set; }
    public string OutputDeviceId { get; set; } = "";
    public bool WasapiExclusive { get; set; }
    public double CrossfadeSeconds { get; set; }
    public bool ReplayGainEnabled { get; set; } = true;
    public bool EqEnabled { get; set; }
    public double[] EqBands { get; set; } = new double[10];
    public Dictionary<string, AmbientChannelConfig> AmbientChannels { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>补全缺失字段、10 段 EQ 与 6 路默认环境声，兼容旧版或不完整的 JSON 存档。</summary>
    public AudioPreferences Normalize()
    {
        Directory ??= "";
        OutputDeviceId ??= "";
        Volume = Math.Clamp(Volume, 0, 100);
        CrossfadeSeconds = double.IsFinite(CrossfadeSeconds) ? Math.Clamp(CrossfadeSeconds, 0, 8) : 0;

        var normalizedEq = new double[10];
        if (EqBands is { Length: > 0 })
        {
            for (int i = 0; i < Math.Min(10, EqBands.Length); i++)
            {
                double v = EqBands[i];
                normalizedEq[i] = double.IsFinite(v) ? Math.Clamp(v, -12, 12) : 0;
            }
        }
        EqBands = normalizedEq;

        Playlists ??= [];
        Playlists.RemoveAll(p => p is null || string.IsNullOrWhiteSpace(p.Name));
        foreach (var list in Playlists) list.Paths ??= [];
        RecentPaths ??= [];
        LyricOffsetsMs ??= new(StringComparer.OrdinalIgnoreCase);
        if (!double.IsFinite(LastPositionSeconds) || LastPositionSeconds is < 0 or > 8640000) LastPositionSeconds = 0;
        FavoritePaths = (FavoritePaths ?? [])
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        AmbientChannels = new Dictionary<string, AmbientChannelConfig>(
            AmbientChannels ?? [],
            StringComparer.OrdinalIgnoreCase);

        foreach (var (key, defaultVolume) in Engine.AmbientMixerProvider.DefaultVolumes)
        {
            if (!AmbientChannels.TryGetValue(key, out var cfg) || cfg is null)
            {
                AmbientChannels[key] = new AmbientChannelConfig { Enabled = false, Volume = defaultVolume };
            }
            else
            {
                cfg.Volume = Math.Clamp(cfg.Volume, 0, 100);
            }
        }
        return this;
    }
}
