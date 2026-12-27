using System.ComponentModel;
using System.Runtime.CompilerServices;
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

/// <summary>番剧索引服务端查询条件。</summary>
internal sealed record AnimeCatalogFilter(
    string Query = "",
    string Sort = "heat",
    string Region = "全部地区",
    string Style = "全部风格",
    string Version = "全部版本",
    string Year = "全部年份")
{
    public static readonly AnimeCatalogFilter Default = new();
}

/// <summary>番剧索引分页返回结果。</summary>
internal sealed record AnimeCatalogPage(
    IReadOnlyList<AnimeSubject> Items,
    int Total,
    int Offset,
    bool HasMore,
    int NextOffset);

/// <summary>在线番剧条目视图模型（支持热度追番人数、格式标签与分集摘要）。</summary>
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
    IReadOnlyList<AnimeEpisode> Episodes,
    int CollectionCount = 0,
    string FormatTag = "",
    string EpisodeSummary = "",
    IReadOnlyList<string>? Tags = null)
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
    public int CollectionCount { get; set; }
    public string FormatTag { get; set; } = "";
    public string EpisodeSummary { get; set; } = "";
    public string FollowStatus { get; set; } = "watching";
    public DateTimeOffset FollowedAt { get; set; } = DateTimeOffset.UtcNow;

    public AnimeSubject ToSubject() => new(
        Id, Title, Subtitle, "", Badge, Genre, Year, "一", Status, Score, Math.Max(1, TotalEpisodes),
        PosterUrl, string.IsNullOrWhiteSpace(StillUrl) ? PosterUrl : StillUrl, [],
        CollectionCount, FormatTag, EpisodeSummary);

    public static AnimeSubjectSummary FromSubject(AnimeSubject s, string followStatus = "watching") => new()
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
        CollectionCount = s.CollectionCount,
        FormatTag = s.FormatTag,
        EpisodeSummary = s.EpisodeSummary,
        FollowStatus = NormalizeFollowStatus(followStatus),
        FollowedAt = DateTimeOffset.UtcNow,
    };

    public static string NormalizeFollowStatus(string? status) =>
        status is ("watching" or "wish" or "done") ? status : "watching";

    public static string FormatFollowStatusLabel(string? status) => status switch
    {
        "wish" => "想看",
        "done" => "已看完",
        _ => "在看",
    };

    public static string NextFollowStatus(string? status) => status switch
    {
        "watching" => "wish",
        "wish" => "done",
        _ => "watching",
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

/// <summary>轻量滚动/固定弹幕条目（mode: 1=滚动, 4=底部, 5=顶部）。</summary>
internal sealed record AnimeDanmakuItem(
    double TimeSeconds,
    string Text,
    string ColorHex = "#FFFFFF",
    int Mode = 1);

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

/// <summary>供 B 站式 3:4 海报墙绑定的轻量可观察视图项（支持单卡渐进式封面刷新）。</summary>
internal sealed class AnimePosterCardItem : INotifyPropertyChanged
{
    private BitmapSource? cover;
    private bool isFollowed;
    private string followStatus = "watching";
    private string watchProgressText = "";
    private double watchFraction;

    public AnimePosterCardItem(
        string id,
        string title,
        string subtitle,
        string heatBadge,
        string cornerBadge,
        string cornerBadgeKind,
        string initial,
        BitmapSource? cover,
        AnimeSubject subject,
        bool isFollowed = false,
        string followStatus = "watching",
        string watchProgressText = "",
        double watchFraction = 0,
        bool showStatusChip = false)
    {
        Id = id;
        Title = title;
        Subtitle = subtitle;
        HeatBadge = heatBadge;
        CornerBadge = cornerBadge;
        CornerBadgeKind = cornerBadgeKind;
        Initial = initial;
        this.cover = cover;
        Subject = subject;
        this.isFollowed = isFollowed;
        this.followStatus = AnimeSubjectSummary.NormalizeFollowStatus(followStatus);
        this.watchProgressText = watchProgressText;
        this.watchFraction = Math.Clamp(watchFraction, 0, 1);
        ShowStatusChip = showStatusChip;
    }

    public string Id { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string HeatBadge { get; }
    public string Badge => HeatBadge;
    public string CornerBadge { get; }
    public string CornerBadgeKind { get; }
    public bool HasCornerBadge => !string.IsNullOrWhiteSpace(CornerBadge);
    public string Initial { get; }
    public AnimeSubject Subject { get; }
    public bool ShowStatusChip { get; }

    public bool IsFollowed
    {
        get => isFollowed;
        set
        {
            if (isFollowed == value) return;
            isFollowed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FollowToolTip));
        }
    }

    public string FollowToolTip => isFollowed ? "已追番 · 点击取消追番" : "点击追番";

    public string FollowStatus
    {
        get => followStatus;
        set
        {
            string normalized = AnimeSubjectSummary.NormalizeFollowStatus(value);
            if (followStatus == normalized) return;
            followStatus = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FollowStatusLabel));
        }
    }

    public string FollowStatusLabel => AnimeSubjectSummary.FormatFollowStatusLabel(followStatus);

    public string WatchProgressText
    {
        get => watchProgressText;
        set
        {
            if (watchProgressText == value) return;
            watchProgressText = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasWatchProgress));
        }
    }

    public double WatchFraction
    {
        get => watchFraction;
        set
        {
            double clamped = Math.Clamp(value, 0, 1);
            if (Math.Abs(watchFraction - clamped) < 0.001) return;
            watchFraction = clamped;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasWatchProgress));
        }
    }

    public bool HasWatchProgress => watchFraction > 0 || !string.IsNullOrWhiteSpace(watchProgressText);

    public BitmapSource? Cover
    {
        get => cover;
        set
        {
            if (ReferenceEquals(cover, value)) return;
            cover = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasCover));
        }
    }

    public bool HasCover => cover is not null;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>供首页宽幅更新带 / 继续观看绑定的轻量可观察视图项（支持单卡渐进式剧照刷新）。</summary>
internal sealed class AnimeWideCardItem : INotifyPropertyChanged
{
    private BitmapSource? still;
    private bool isFollowed;

    public AnimeWideCardItem(
        string id,
        string title,
        string episodeLabel,
        string scoreBadge,
        double progressFraction,
        string initial,
        BitmapSource? still,
        int targetEpisode,
        AnimeSubject subject,
        bool isFollowed = false)
    {
        Id = id;
        Title = title;
        EpisodeLabel = episodeLabel;
        ScoreBadge = scoreBadge;
        ProgressFraction = progressFraction;
        Initial = initial;
        this.still = still;
        TargetEpisode = targetEpisode;
        Subject = subject;
        this.isFollowed = isFollowed;
    }

    public string Id { get; }
    public string Title { get; }
    public string EpisodeLabel { get; }
    public string ScoreBadge { get; }
    public bool HasScoreBadge => !string.IsNullOrWhiteSpace(ScoreBadge);
    public double ProgressFraction { get; }
    public string Initial { get; }
    public int TargetEpisode { get; }
    public AnimeSubject Subject { get; }

    public bool IsFollowed
    {
        get => isFollowed;
        set
        {
            if (isFollowed == value) return;
            isFollowed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FollowToolTip));
        }
    }

    public string FollowToolTip => isFollowed ? "已追番 · 点击取消追番" : "点击追番";

    public BitmapSource? Still
    {
        get => still;
        set
        {
            if (ReferenceEquals(still, value)) return;
            still = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasStill));
        }
    }

    public bool HasStill => still is not null;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>持久化于 <c>atelier.json</c> 的在线番剧偏好（向后兼容追加字段）。</summary>
internal sealed class AnimePreferences
{
    public AnimeNetworkOptions Network { get; set; } = new();
    public List<AnimeRuleSource> Sources { get; set; } = [];
    public bool DefaultSourcesSeeded { get; set; }
    public int DefaultSourcesVersion { get; set; }
    public Dictionary<string, AnimeSubjectSummary> FollowedSubjects { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AnimeWatchRecord> WatchHistory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool DanmakuEnabled { get; set; } = true;
    public double PlaybackSpeed { get; set; } = 1.0;
    public int SkipIntroSeconds { get; set; } = 85;
    public string UpscaleMode { get; set; } = "off";
    public string AspectMode { get; set; } = "contain";
    public string? PreferredSourceId { get; set; }
    public string DanmakuApiBase { get; set; } = "";
    public string DanmakuAppId { get; set; } = "";
    public string DanmakuAppSecret { get; set; } = "";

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
        UpscaleMode = UpscaleMode is ("off" or "cas" or "anime_balanced" or "anime_ultra") ? UpscaleMode : "off";
        AspectMode = AspectMode is ("contain" or "cover" or "16:9" or "4:3") ? AspectMode : "contain";
        return this;
    }
}
