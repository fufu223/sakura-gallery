using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Anime;

/// <summary>开源规则源协议类型。</summary>
internal enum AnimeRuleKind
{
    MacCms,
    Kazumi,
}

/// <summary>单集元数据（来自 Bangumi 开放 API 或规则源回退）。</summary>
internal sealed record AnimeEpisode(
    int Index,
    string Label,
    string Title,
    bool IsSpecial);

/// <summary>在线番剧条目视图模型（遵循方案 A 低信息密度呈现）。</summary>
internal sealed record AnimeSubject(
    string Id,
    string Title,
    string Subtitle,
    string Lead,
    string Badge,
    string Genre,
    string Year,
    string Weekday,
    string Status,
    double Score,
    int TotalEpisodes,
    string PosterUrl,
    string StillUrl,
    IReadOnlyList<AnimeEpisode> Episodes)
{
    public string Initial => Title.Length > 0 ? Title[..1] : "番";
    public string ScoreLabel => Score > 0 ? Score.ToString("0.0") : "";
}

/// <summary>供追番持久化的轻量番剧摘要，确保离线重启仍能展示我的追番。</summary>
internal sealed class AnimeSubjectSummary
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Badge { get; set; } = "";
    public string Genre { get; set; } = "";
    public string Year { get; set; } = "";
    public string Status { get; set; } = "";
    public double Score { get; set; }
    public int TotalEpisodes { get; set; }
    public string PosterUrl { get; set; } = "";
    public string StillUrl { get; set; } = "";

    public AnimeSubject ToSubject() => new(
        Id, Title, Subtitle, "", Badge, Genre, Year, "一", Status, Score, Math.Max(1, TotalEpisodes),
        PosterUrl, string.IsNullOrWhiteSpace(StillUrl) ? PosterUrl : StillUrl, []);

    public static AnimeSubjectSummary FromSubject(AnimeSubject s) => new()
    {
        Id = s.Id,
        Title = s.Title,
        Subtitle = s.Subtitle,
        Badge = s.Badge,
        Genre = s.Genre,
        Year = s.Year,
        Status = s.Status,
        Score = s.Score,
        TotalEpisodes = s.TotalEpisodes,
        PosterUrl = s.PosterUrl,
        StillUrl = s.StillUrl,
    };
}

/// <summary>可插拔开源规则源配置（支持 MacCMS v10 JSON API 与 Kazumi 社区规则 JSON）。</summary>
internal sealed class AnimeRuleSource
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public AnimeRuleKind Kind { get; set; } = AnimeRuleKind.MacCms;
    public string ApiUrl { get; set; } = "";
    public string RuleJson { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public int LatencyMs { get; set; }

    public string KindLabel => Kind == AnimeRuleKind.Kazumi ? "Kazumi 规则" : "MacCMS JSON";
}

/// <summary>单条解析出的可播放资源线路。</summary>
internal sealed record AnimeStreamLine(
    string SourceId,
    string SourceName,
    string LineName,
    string StreamUrl,
    string QualityLabel,
    int LatencyMs,
    bool IsWebPage = false,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>轻量滚动弹幕条目。</summary>
internal sealed record AnimeDanmakuItem(
    double TimeSeconds,
    string Text,
    string ColorHex = "#FFFFFF");

/// <summary>单部番剧的在线观看断点与偏好源记录。</summary>
internal sealed class AnimeWatchRecord
{
    public string SubjectId { get; set; } = "";
    public string Title { get; set; } = "";
    public string PosterUrl { get; set; } = "";
    public string StillUrl { get; set; } = "";
    public int EpisodeIndex { get; set; } = 1;
    public int TotalEpisodes { get; set; } = 12;
    public double PositionSeconds { get; set; }
    public double DurationSeconds { get; set; }
    public string? SourceId { get; set; }
    public string? LineName { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public double Fraction => TotalEpisodes > 0 ? Math.Clamp((double)EpisodeIndex / TotalEpisodes, 0, 1) : 0;
}

/// <summary>供海报墙绑定的轻量视图项（携带已解码封面）。</summary>
internal sealed record AnimePosterCardItem(
    string Id,
    string Title,
    string Subtitle,
    string Badge,
    string Initial,
    BitmapSource? Cover,
    AnimeSubject Subject);

/// <summary>供首页宽幅更新带 / 继续观看绑定的轻量视图项。</summary>
internal sealed record AnimeWideCardItem(
    string Id,
    string Title,
    string EpisodeLabel,
    double ProgressFraction,
    string Initial,
    BitmapSource? Still,
    int TargetEpisode,
    AnimeSubject Subject);

/// <summary>持久化于 <c>atelier.json</c> 的在线番剧偏好（向后兼容追加字段）。</summary>
internal sealed class AnimePreferences
{
    public List<AnimeRuleSource> Sources { get; set; } = [];
    public bool DefaultSourcesSeeded { get; set; }
    public Dictionary<string, AnimeSubjectSummary> FollowedSubjects { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AnimeWatchRecord> WatchHistory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DanmakuEnabled { get; set; } = true;
    public double PlaybackSpeed { get; set; } = 1.0;
    public int SkipIntroSeconds { get; set; } = 85;
    public string? PreferredSourceId { get; set; }

    /// <summary>补全缺失字段并裁剪非法数值，兼容旧版 JSON 存档。</summary>
    public AnimePreferences Normalize()
    {
        Sources = (Sources ?? [])
            .Where(s => s is not null && !string.IsNullOrWhiteSpace(s.Name))
            .ToList();
        FollowedSubjects = new Dictionary<string, AnimeSubjectSummary>(
            FollowedSubjects ?? [], StringComparer.OrdinalIgnoreCase);
        WatchHistory = new Dictionary<string, AnimeWatchRecord>(
            WatchHistory ?? [], StringComparer.OrdinalIgnoreCase);
        PlaybackSpeed = PlaybackSpeed is >= 0.5 and <= 3.0 ? PlaybackSpeed : 1.0;
        SkipIntroSeconds = Math.Clamp(SkipIntroSeconds, 10, 180);
        return this;
    }
}
