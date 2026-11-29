using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PrismShelf.Features.Theater;

/// <summary>在 WPF 界面线程放映本地视频或原创动态分镜，并将留影交给宿主保存。</summary>
public partial class TheaterView : UserControl, IDisposable
{
    private static readonly Geometry StartIcon = Geometry.Parse("M1,0 L13,7 1,14 Z");
    private static readonly Geometry PauseIcon = Geometry.Parse("M1,0 H5 V14 H1 Z M9,0 H13 V14 H9 Z");
    private readonly string? videoPath;
    private readonly Stopwatch elapsed = new();
    private readonly DispatcherTimer pulse;
    private readonly List<TimeSpan> markers = [];
    private readonly Dictionary<TimeSpan, ImageSource> pictures = [];
    private (TimeSpan At, BitmapSource Frame)? lastCapture;
    private long openedAt;
    private Uri? videoUri;
    private RainReel? reel;
    private TimeSpan duration;
    private TimeSpan anchor;
    private TimeSpan displayed;
    private bool ready;
    private bool started;
    private bool wantsPlayback = true;
    private bool disposed;
    private bool updatingRail;

    /// <summary>提供冻结的当前画面及片内时间；宿主成功写入后可调用 AddMark。</summary>
    public event Action<BitmapSource, TimeSpan>? CaptureRequested;

    /// <summary>请求宿主打开指定时间的已有留影。</summary>
    public event Action<TimeSpan>? MarkOpened;

    /// <summary>请求宿主离开放映台，由宿主保存断点和处理导航。</summary>
    public event Action? ExitRequested;

    /// <summary>在指定位置准备放映，首次装载后开始播放。</summary>
    /// <param name="videoPath">本地视频路径，空值或空白表示原创分镜样片。</param>
    /// <param name="start">片内开始时间，超出时长时限制在片内。</param>
    /// <param name="marks">宿主持有的本片留影时刻。</param>
    public TheaterView(string? videoPath, TimeSpan start, IReadOnlyList<TimeSpan> marks)
    {
        this.videoPath = string.IsNullOrWhiteSpace(videoPath) ? null : videoPath;
        anchor = start < TimeSpan.Zero ? TimeSpan.Zero : start;
        displayed = anchor;
        markers.AddRange(marks.Where(time => time >= TimeSpan.Zero).Distinct().Order());
        InitializeComponent();
        pulse = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1000.0 / 30)
        };
        pulse.Tick += Tick;
        SourceKind.Text = this.videoPath == null ? "原创动态分镜样片" : "本地视频 · 系统解码";
        FilmTitle.Text = this.videoPath == null ? "雨停之前" : Path.GetFileNameWithoutExtension(this.videoPath);
        MessageDetail.Text = this.videoPath == null ? "正在装载分镜素材…" : "正在读取本地视频…";
        SubtitleStatus.Text = "可打开外挂 SRT 字幕，或在视频旁放置同名 SRT 文件。";
        ClearSubtitle.IsEnabled = false;
        Loaded += ViewLoaded;
        Unloaded += ViewUnloaded;
        RefreshControls();
    }

    /// <summary>返回片内播放头位置，包括打开媒体前请求的开始时刻。</summary>
    public TimeSpan Position => ready && videoUri != null && wantsPlayback ? Clamp(Film.Position) : displayed;

    private void ViewLoaded(object sender, RoutedEventArgs e)
    {
        if (disposed)
        {
            return;
        }
        Focus();
        if (started)
        {
            return;
        }
        started = true;
        try
        {
            if (videoPath == null)
            {
                reel = new RainReel();
                Activate(RainReel.Length);
            }
            else if (File.Exists(videoPath))
            {
                videoUri = new Uri(Path.GetFullPath(videoPath), UriKind.Absolute);
                Film.Visibility = Visibility.Visible;
                Film.Source = videoUri;
                Film.Play();
                // 先解码首帧。即使宿主在 MediaOpened 前已暂停，也能得到可停驻的画面。
                Film.Pause();
                openedAt = Stopwatch.GetTimestamp();
                pulse.Start();
            }
            else
            {
                Fail("找不到本地影片", "文件可能已移动或删除。返回并重新选择视频目录。");
            }
        }
        catch (Exception error) when (error is IOException or NotSupportedException or FormatException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            Fail(videoPath == null ? "样片素材无法打开" : "影片无法打开", error.Message);
        }
    }

    private void ViewUnloaded(object sender, RoutedEventArgs e)
    {
        PausePlayback();
        HidePreview();
    }

    private void FilmOpened(object sender, RoutedEventArgs e)
    {
        if (disposed || videoUri == null || Film.Source == null)
        {
            return;
        }
        if (Film.NaturalVideoWidth <= 0 || Film.NaturalVideoHeight <= 0 ||
            !Film.NaturalDuration.HasTimeSpan || Film.NaturalDuration.TimeSpan <= TimeSpan.Zero)
        {
            Fail("无法放映此文件", "系统未读到可定位的视频轨。请检查文件是否完整，或使用系统支持的视频编码。");
            return;
        }
        Activate(Film.NaturalDuration.TimeSpan);
        string? sidecar = Path.ChangeExtension(videoPath, ".srt");
        if (sidecar != null && File.Exists(sidecar))
        {
            LoadSubtitle(sidecar);
        }
    }

    private void Activate(TimeSpan length)
    {
        ready = true;
        duration = length;
        openedAt = 0;
        pulse.Stop();
        MessagePanel.Visibility = Visibility.Collapsed;
        Timeline.Maximum = length.TotalSeconds;
        Seek(anchor);
        if (wantsPlayback && displayed < duration)
        {
            ResumePlayback();
        }
        else
        {
            PausePlayback();
        }
        LayoutMarks();
    }

    private void FilmFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (!disposed && videoUri != null && Film.Source != null)
        {
            Fail("系统无法解码此影片", "请检查文件是否完整以及 Windows 解码器是否支持此编码。" + e.ErrorException?.Message);
        }
    }

    private void Fail(string title, string detail)
    {
        ready = false;
        wantsPlayback = false;
        openedAt = 0;
        pulse.Stop();
        elapsed.Reset();
        HidePreview();
        Film.Close();
        Film.Source = null;
        Film.Visibility = Visibility.Collapsed;
        MessageTitle.Text = title;
        MessageDetail.Text = detail;
        MessagePanel.Visibility = Visibility.Visible;
        RefreshControls();
    }

    private void FilmEnded(object sender, RoutedEventArgs e)
    {
        if (ready && !disposed)
        {
            StopAtEnd();
        }
    }

    private void StopAtEnd()
    {
        PausePlayback();
        displayed = duration;
        anchor = duration;
        PaintHead();
        RefreshControls();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (!ready)
        {
            if (openedAt != 0 && Stopwatch.GetElapsedTime(openedAt) >= TimeSpan.FromSeconds(20))
            {
                Fail("打开影片超时", "Windows 未能及时打开此文件。请检查文件状态与系统解码器，再次进入放映台。");
            }
            return;
        }
        displayed = ReadClock();
        if (displayed >= duration)
        {
            StopAtEnd();
            return;
        }
        PaintHead();
    }

    private TimeSpan ReadClock() => Clamp(reel != null ? anchor + elapsed.Elapsed : Film.Position);

    private TimeSpan Clamp(TimeSpan at) => TimeSpan.FromTicks(Math.Clamp(at.Ticks, 0, duration.Ticks));

    /// <summary>暂停在当前画面。媒体打开之前调用时，会以暂停状态就绪。</summary>
    public void PausePlayback()
    {
        if (disposed)
        {
            return;
        }
        if (ready && wantsPlayback)
        {
            if (videoUri != null)
            {
                Film.Pause();
            }
            displayed = ReadClock();
            anchor = displayed;
            elapsed.Reset();
            pulse.Stop();
            PaintHead();
        }
        wantsPlayback = false;
        RefreshControls();
    }

    /// <summary>从当前时刻续播，位于片尾时从头重播。</summary>
    public void ResumePlayback()
    {
        if (disposed)
        {
            return;
        }
        wantsPlayback = true;
        if (ready)
        {
            if (displayed >= duration)
            {
                Seek(TimeSpan.Zero);
            }
            if (reel != null)
            {
                elapsed.Start();
            }
            else
            {
                Film.Play();
            }
            pulse.Start();
        }
        RefreshControls();
    }

    /// <summary>将播放头定位到给定片内时刻，保留暂停状态并限制到有效范围。</summary>
    public void Seek(TimeSpan time)
    {
        if (disposed)
        {
            return;
        }
        anchor = ready ? Clamp(time) : TimeSpan.FromTicks(Math.Max(0, time.Ticks));
        displayed = anchor;
        elapsed.Reset();
        if (ready)
        {
            if (reel != null && wantsPlayback)
            {
                elapsed.Start();
            }
            else if (videoUri != null)
            {
                Film.Position = displayed;
            }
            if (displayed == duration)
            {
                wantsPlayback = false;
                elapsed.Reset();
                pulse.Stop();
                if (videoUri != null)
                {
                    Film.Pause();
                }
            }
            PaintHead();
        }
        RefreshControls();
    }

    private void PaintHead()
    {
        if (reel != null)
        {
            Sample.Source = reel.Frame(displayed);
        }
        updatingRail = true;
        Timeline.Value = displayed.TotalSeconds;
        updatingRail = false;
        PositionLabel.Text = Clock(displayed);
        LayoutHead();
        PaintSubtitle();
    }

    private void RefreshControls()
    {
        RefreshVolume();
        bool playing = ready && wantsPlayback;
        PlayIcon.Data = playing ? PauseIcon : StartIcon;
        string action = playing ? "暂停" : ready && displayed == duration ? "重播" : "播放";
        AutomationProperties.SetName(PlayButton, action);
        PlayButton.IsEnabled = ready;
        CaptureButton.IsEnabled = ready;
        Timeline.IsEnabled = ready;
        PositionLabel.Text = Clock(displayed);
        DurationLabel.Text = ready ? Clock(duration) : "--:--";
        StatusLabel.Text = !ready ? "" : displayed == duration ? "放映结束 · 可从头重播" : "Space 播放 / 暂停    ← → 跳转 5 秒    S 留影";
    }

    /// <summary>使用十分之一秒显示精度；超过一小时的媒介保留小时位。</summary>
    internal static string Clock(TimeSpan time) => time.TotalHours >= 1
        ? ((int)time.TotalHours).ToString(CultureInfo.InvariantCulture) + time.ToString(@"\:mm\:ss\.f", CultureInfo.InvariantCulture)
        : time.ToString(@"mm\:ss\.f", CultureInfo.InvariantCulture);

    /// <summary>登记宿主已保存的留影时刻，并将入口画到时间轴上。</summary>
    public void AddMark(TimeSpan time)
    {
        if (disposed || time < TimeSpan.Zero)
        {
            return;
        }
        if (lastCapture is { } recent && Math.Abs((time - recent.At).TotalMilliseconds) < 1 && !pictures.ContainsKey(time))
        {
            pictures[time] = recent.Frame;
        }
        bool added = !markers.Contains(time);
        if (added)
        {
            markers.Add(time);
            markers.Sort();
        }
        LayoutMarks(added ? time : null);
    }

    /// <summary>使用已存留影的实际画面创建或补全时间轴画片，包括恢复的本地视频留影。</summary>
    /// <param name="time">宿主记录的片内时刻。</param>
    /// <param name="thumbnail">对应 PNG 解码的画面或 CaptureRequested 提供的帧，组件仅保留小图。</param>
    public void AddMark(TimeSpan time, BitmapSource thumbnail)
    {
        if (disposed || time < TimeSpan.Zero)
        {
            return;
        }
        pictures[time] = lastCapture is { } recent && recent.At == time ? recent.Frame : MakeThumbnail(thumbnail);
        AddMark(time);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (disposed)
        {
            return;
        }
        PausePlayback();
        disposed = true;
        pulse.Stop();
        pulse.Tick -= Tick;
        Loaded -= ViewLoaded;
        Unloaded -= ViewUnloaded;
        HidePreview();
        Film.Close();
        Film.Source = null;
        Sample.Source = null;
        MarkLayer.Children.Clear();
        pictures.Clear();
        EpisodeRows.Children.Clear();
        openEpisode = null;
        episodeFiles = [];
        subtitle = null;
        lastCapture = null;
        reel = null;
        CaptureRequested = null;
        MarkOpened = null;
        ExitRequested = null;
    }
}
