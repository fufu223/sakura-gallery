using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PrismShelf.Features.Home;

public partial class StudioHome : UserControl
{
    /// <summary>请求宿主打开当前主作品。</summary>
    public event Action? PrimaryRequested;
    /// <summary>请求宿主打开画集或指定的留影。</summary>
    public event Action? GalleryRequested;
    /// <summary>请求宿主打开文库。</summary>
    public event Action? ReaderRequested;
    /// <summary>请求宿主打开路径与存储设置。</summary>
    public event Action? PathsRequested;

    /// <summary>用宿主提供的作品文案和封面展示首页，可用于图片来源。</summary>
    public StudioHome(string title, string label, string detail, string action, string cover, string? galleryCover, bool hasBooks)
    {
        InitializeComponent();
        WorkTitle.Text = title;
        WorkTitle.ToolTip = title;
        Kicker.Text = label;
        ResumeText.Text = detail;
        EdgeCaption.Text = label;
        Primary.Content = action;
        MissingArt.Text = "作品封面";
        Art.Show(cover, null, 1600);
        GalleryArt.Show(galleryCover ?? Frame(1), null, 460);
        GalleryTitle.Text = galleryCover == null ? "查看分镜原画" : "打开我的画集";
        if (hasBooks)
        {
            BookTitle.Text = "进入我的书架";
        }
        AutomationProperties.SetName(ReadCard, BookTitle.Text);
        AutomationProperties.SetName(GalleryCard, GalleryTitle.Text);
    }

    /// <summary>展示本集的真实断点与可用封套，空视频使用三镜十八秒的内置样片。</summary>
    /// <param name="video">已索引的视频绝对路径，null 表示样片。</param>
    /// <param name="progress">宿主读取的本集播放时刻，零表示从片头开始。</param>
    /// <param name="savedStill">本集已保存的留影；缺失时尝试同目录封套。</param>
    /// <param name="galleryCover">画集入口预览，可为空。</param>
    /// <param name="hasBooks">是否已索引到本地书籍。</param>
    public static StudioHome ForVideo(string? video, TimeSpan progress, string? savedStill, string? galleryCover, bool hasBooks)
    {
        bool sample = video == null;
        TimeSpan time = ShelfTime.Normalize(progress, sample);
        int shot = ShelfTime.Shot(time);
        string title = sample ? "雨停之前" : Path.GetFileNameWithoutExtension(video)!;
        string label = sample ? "雨停在这一秒。" : "从这一帧开始。";
        string action = time > TimeSpan.Zero ? "▶　继续放映" : "▶　开始放映";
        string detail = sample ? $"{ShelfTime.Clock(time)} / 00:18" : time > TimeSpan.Zero ? $"播放断点　{ShelfTime.Clock(time)}" : "从片头开始";
        string? cover = sample ? Frame(shot + 1) : savedStill;
        var home = new StudioHome(title, label, detail, action, cover ?? "", galleryCover, hasBooks);
        home.Art.Show(cover, video, 1600);
        home.MissingArt.Text = sample ? "原创分镜" : "本地番剧";
        home.EdgeCaption.Text = sample ? $"分镜 {shot + 1} · {ShelfTime.Clock(time)}" : time > TimeSpan.Zero ? $"断点 · {ShelfTime.Clock(time)}" : "本地视频 · 片头";
        if (sample)
        {
            home.Progress.Value = time.TotalSeconds;
            home.Progress.Visibility = Visibility.Visible;
            home.Kicker.ToolTip = "原创分镜样片 · 三镜 / 18 秒";
        }
        return home;
    }

    /// <summary>将画集卡切换为指定的真实留影，宿主应将 GalleryRequested 指向同一画片。</summary>
    public void SetGalleryStill(string file)
    {
        GalleryArt.Show(file, null, 460);
        GalleryTitle.Text = "查看我的留影";
        AutomationProperties.SetName(GalleryCard, GalleryTitle.Text);
    }

    /// <summary>返回随包原创分镜的资源地址，编号从 1 起。</summary>
    public static string Frame(int index) => $"pack://application:,,,/Assets/Frames/rain-{index}.jpg";

    private void ResizePage(object sender, SizeChangedEventArgs e)
    {
        if (PageBody == null)
        {
            return;
        }
        double width = e.NewSize.Width;
        bool stacked = width < 735;
        bool compact = width < 1050 || e.NewSize.Height < 590;
        double side = compact ? 21 : 48;
        PageBody.Margin = new Thickness(side, compact ? 6 : 17, side, compact ? 6 : 16);
        PageBody.MinHeight = Math.Max(0, e.NewSize.Height - PageBody.Margin.Top - PageBody.Margin.Bottom);
        PlateColumn.Width = new GridLength(stacked ? 1 : 1.58, GridUnitType.Star);
        CopyColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(HeroText, stacked ? 1 : 0);
        Grid.SetColumn(HeroText, stacked ? 0 : 1);
        HeroText.Margin = stacked ? new Thickness(8, 10, 8, 0) : new Thickness(compact ? 13 : 32, 0, 6, 0);
        WorkTitle.FontSize = compact ? 34 : Math.Clamp(width * 0.042, 45, 64);
        WorkTitle.MaxHeight = WorkTitle.FontSize * 2.9;
        Film.Height = stacked ? Math.Clamp((width - 74) * .53, 155, 280) : Math.Clamp(Math.Min(width * .335, e.NewSize.Height * .65), 188, 575);
        Film.Margin = compact ? new Thickness(8, 12, 12, 10) : new Thickness(12, 18, 20, 18);
        ReadCard.Height = GalleryCard.Height = compact ? 69 : Math.Clamp(width * .075, 88, 124);
        bool oneCardPerRow = width < 550;
        Grid.SetColumnSpan(ReadCard, oneCardPerRow ? 2 : 1);
        Grid.SetColumnSpan(GalleryCard, oneCardPerRow ? 2 : 1);
        Grid.SetColumn(GalleryCard, oneCardPerRow ? 0 : 1);
        Grid.SetRow(GalleryCard, oneCardPerRow ? 1 : 0);
        ReadCard.Margin = oneCardPerRow ? new Thickness(0, 0, 0, 7) : new Thickness(0, 0, 8, 0);
        GalleryCard.Margin = oneCardPerRow ? new Thickness(0) : new Thickness(8, 0, 0, 0);
    }

    private void EnterPrimary(object sender, RoutedEventArgs e) => PrimaryRequested?.Invoke();
    private void OpenGallery(object sender, RoutedEventArgs e) => GalleryRequested?.Invoke();
    private void OpenReader(object sender, RoutedEventArgs e) => ReaderRequested?.Invoke();
    private void OpenPaths(object sender, RoutedEventArgs e) => PathsRequested?.Invoke();
}

internal static class ShelfTime
{
    /// <summary>保护资源镜号的边界，本地视频的未知总时长保持未知。</summary>
    internal static TimeSpan Normalize(TimeSpan time, bool sample) => TimeSpan.FromTicks(
        Math.Clamp(time.Ticks, 0, sample ? TimeSpan.FromSeconds(18).Ticks : TimeSpan.MaxValue.Ticks));

    /// <summary>样片每镜六秒，片尾仍显示第三镜。</summary>
    internal static int Shot(TimeSpan time) => (int)(Math.Clamp(time.TotalSeconds, 0, 17.999) / 6);

    /// <summary>将实际时刻显示为分钟与秒，超过一小时也保留完整分钟。</summary>
    internal static string Clock(TimeSpan time) => $"{(long)time.TotalMinutes:00}:{time.Seconds:00}";
}
