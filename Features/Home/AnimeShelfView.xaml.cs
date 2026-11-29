using System.Windows;
using System.Windows.Controls;

namespace PrismShelf.Features.Home;

/// <summary>从本机视频索引展示海报、作品详情与逐集断点。导航和播放交给宿主。</summary>
public partial class AnimeShelfView : UserControl
{
    private const int PostersPerPage = 12;
    private const int EpisodesPerPage = 3;
    private readonly IReadOnlyList<ShelfShow> shows;
    private readonly string? root;
    private IReadOnlyList<ShelfShow> filtered = [];
    private ShelfShow? selectedShow;
    private int selectedEpisode;
    private int posterPageIndex;
    private int episodePageIndex;
    private bool followingOnly;
    private bool requestedShotStart;

    private sealed record Card(int Index, string Id, string Title, string Caption, string? Cover, string? File,
        bool IsSelected = false, double SampleProgress = 0, bool ShowBar = false)
    {
        public string AccessibleName => $"{Title}，{Caption}";
        public string Tooltip => File ?? AccessibleName;
        public Visibility SampleBar => ShowBar ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>展示本地番剧与内置样片。调用方在界面线程传入本轮索引快照。</summary>
    /// <param name="videos">已索引的本地视频绝对路径。</param>
    /// <param name="getProgress">按视频路径读取断点，null 表示内置样片。无记录时返回零。</param>
    /// <param name="animeRoot">已选的本地目录，可用于区分根目录散片和系列子目录。</param>
    /// <param name="lastVideo">最近播放的本地视频绝对路径，如有则优先显示该集。</param>
    public AnimeShelfView(IReadOnlyList<string> videos, Func<string?, TimeSpan> getProgress, string? animeRoot = null, string? lastVideo = null)
    {
        ArgumentNullException.ThrowIfNull(videos);
        ArgumentNullException.ThrowIfNull(getProgress);
        InitializeComponent();
        Posters.Tag = new Size(238, 269);
        root = animeRoot;
        shows = AnimeShelfCatalog.Create(videos, getProgress, animeRoot, lastVideo);
        followingOnly = shows.Any(show => show.Following);
        RenderShelf();
    }

    /// <summary>请求宿主从真实断点播放本集，null 表示内置样片。</summary>
    public event Action<string?>? VideoRequested;
    /// <summary>主动选择样片中的一镜后，请求从该镜的起始时刻放映。</summary>
    public event Action<TimeSpan>? SampleShotRequested;
    /// <summary>请求宿主打开番剧路径设置。</summary>
    public event Action? PathsRequested;
    /// <summary>请求宿主打开作品关联页。</summary>
    public event Action? SeriesRequested;

    private void RenderShelf()
    {
        selectedShow = null;
        requestedShotStart = false;
        Details.Visibility = Back.Visibility = Visibility.Collapsed;
        ShelfPanel.Visibility = Following.Visibility = All.Visibility = ShelfSeries.Visibility = Visibility.Visible;
        Following.Tag = followingOnly ? "active" : null;
        All.Tag = followingOnly ? null : "active";
        filtered = followingOnly ? shows.Where(show => show.Following).ToArray() : shows;
        string origin = root ?? (shows.Count == 1 ? "尚未选择番剧目录" : "本地番剧");
        SourceCaption.Text = followingOnly ? $"有播放断点的作品 · {filtered.Count} 部" : root != null && shows.Count == 1 ? $"此目录暂无可播放的视频 · {root}" : origin;
        SourceCaption.ToolTip = SourceCaption.Text;
        EmptyHint.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Posters.ItemsSource = filtered.Skip(posterPageIndex * PostersPerPage).Take(PostersPerPage).Select((show, offset) =>
        {
            int index = posterPageIndex * PostersPerPage + offset;
            var episode = show.Featured;
            return new Card(index, "AnimePoster" + index, show.Title, show.Caption, Cover(episode), episode.File,
                SampleProgress: episode.Progress.TotalSeconds, ShowBar: show.IsSample);
        }).ToArray();
        SetPaging(PosterPaging, PosterPage, PosterPrev, PosterNext, posterPageIndex, filtered.Count, PostersPerPage);
    }

    private void ShowDetails(ShelfShow show)
    {
        selectedShow = show;
        selectedEpisode = show.Current;
        episodePageIndex = selectedEpisode / EpisodesPerPage;
        requestedShotStart = false;
        Back.Visibility = Details.Visibility = Visibility.Visible;
        ShelfPanel.Visibility = ShelfSeries.Visibility = All.Visibility = Following.Visibility = Visibility.Collapsed;
        ShowTitle.Text = show.Title;
        ShowTitle.ToolTip = show.Title;
        EpisodeLabel.Text = show.IsSample ? "样片分镜 · 18 秒" : $"分集 · {show.Episodes.Count} 集";
        RenderSelection();
        Scroller.ScrollToTop();
        Play.Focus();
    }

    private void RenderSelection()
    {
        if (selectedShow is not { } show)
        {
            return;
        }
        var episode = show.Episodes[selectedEpisode];
        BannerArt.Show(Cover(episode), episode.File, 1200);
        string status = show.IsSample ? episode.Position : episode.Progress > TimeSpan.Zero ? "断点 " + ShelfTime.Clock(episode.Progress) : "从片头开始";
        if (show.IsSample && !requestedShotStart && episode.Progress > TimeSpan.Zero)
        {
            status = $"断点 {ShelfTime.Clock(episode.Progress)} / 00:18";
        }
        SelectedCaption.Text = $"{episode.Caption}　·　{status}";
        SelectedCaption.ToolTip = episode.File ?? SelectedCaption.Text;
        Play.Content = requestedShotStart ? $"▶　播放分镜 {episode.Shot + 1}" : episode.Progress > TimeSpan.Zero ? "▶　继续放映" : "▶　开始放映";
        RenderEpisodes();
    }

    private void RenderEpisodes()
    {
        if (selectedShow is not { } show)
        {
            return;
        }
        Episodes.ItemsSource = show.Episodes.Skip(episodePageIndex * EpisodesPerPage).Take(EpisodesPerPage).Select((episode, offset) =>
        {
            int index = episodePageIndex * EpisodesPerPage + offset;
            return new Card(index, "AnimeEpisode" + index, episode.Caption, episode.Position, Cover(episode), episode.File, index == selectedEpisode);
        }).ToArray();
        SetPaging(EpisodePaging, EpisodePage, EpisodePrev, EpisodeNext, episodePageIndex, show.Episodes.Count, EpisodesPerPage);
    }

    private static void SetPaging(FrameworkElement panel, TextBlock text, Button previous, Button next, int page, int count, int perPage)
    {
        int pages = (count + perPage - 1) / perPage;
        panel.Visibility = pages > 1 ? Visibility.Visible : Visibility.Collapsed;
        text.Text = $"{page + 1} / {pages}";
        previous.IsEnabled = page > 0;
        next.IsEnabled = page + 1 < pages;
    }

    private static string? Cover(ShelfEpisode episode) => episode.Shot < 0 ? null : StudioHome.Frame(episode.Shot + 1);

    private void LoadCardArt(object sender, RoutedEventArgs e)
    {
        if (sender is ShelfArtwork { DataContext: Card card } artwork)
        {
            artwork.Show(card.Cover, card.File, 480);
        }
    }

    private void PickPoster(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Card card })
        {
            ShowDetails(filtered[card.Index]);
        }
    }

    private void PickEpisode(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Card card } && selectedShow is { } show)
        {
            selectedEpisode = card.Index;
            requestedShotStart = show.IsSample;
            RenderSelection();
            Play.Focus();
        }
    }

    private void PlaySelected(object sender, RoutedEventArgs e)
    {
        if (selectedShow is not { } show)
        {
            return;
        }
        var episode = show.Episodes[selectedEpisode];
        if (requestedShotStart && SampleShotRequested != null)
        {
            SampleShotRequested.Invoke(TimeSpan.FromSeconds(episode.Shot * 6));
        }
        else
        {
            VideoRequested?.Invoke(episode.File);
        }
    }

    private void BackToShelf(object sender, RoutedEventArgs e)
    {
        RenderShelf();
        Scroller.ScrollToTop();
        All.Focus();
    }

    private void ShowFollowing(object sender, RoutedEventArgs e) => ChangeFilter(true);
    private void ShowAll(object sender, RoutedEventArgs e) => ChangeFilter(false);

    private void ChangeFilter(bool following)
    {
        followingOnly = following;
        posterPageIndex = 0;
        RenderShelf();
    }

    private void PreviousPosters(object sender, RoutedEventArgs e)
    {
        posterPageIndex--;
        RenderShelf();
        Scroller.ScrollToTop();
    }

    private void NextPosters(object sender, RoutedEventArgs e)
    {
        posterPageIndex++;
        RenderShelf();
        Scroller.ScrollToTop();
    }

    private void PreviousEpisodes(object sender, RoutedEventArgs e)
    {
        episodePageIndex--;
        RenderEpisodes();
    }

    private void NextEpisodes(object sender, RoutedEventArgs e)
    {
        episodePageIndex++;
        RenderEpisodes();
    }

    private void OpenPaths(object sender, RoutedEventArgs e) => PathsRequested?.Invoke();
    private void OpenSeries(object sender, RoutedEventArgs e) => SeriesRequested?.Invoke();

    private void ResizeShelf(object sender, SizeChangedEventArgs e)
    {
        if (Body == null)
        {
            return;
        }
        double width = e.NewSize.Width;
        bool compact = width < 960 || e.NewSize.Height < 560;
        double side = compact ? 18 : 42;
        Body.Margin = new Thickness(side, compact ? 9 : 18, side, 14);
        double available = Math.Max(90, Math.Min(1520, width - 2 * side - 10));
        int columns = Math.Max(1, (int)Math.Floor(available / (compact ? 190 : 250)));
        double posterWidth = Math.Max(78, Math.Min(285, available / columns) - 15);
        Posters.Tag = new Size(posterWidth, Math.Round(posterWidth * 1.13));
        int episodeColumns = available < 470 ? 1 : available < 600 ? 2 : 3;
        Episodes.Tag = Math.Max(60, Math.Min(350, available / episodeColumns) - 9);
        bool stacked = width < 710;
        ImageColumn.Width = new GridLength(stacked ? 1 : 1.75, GridUnitType.Star);
        ActionColumn.Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(ActionPanel, stacked ? 0 : 1);
        Grid.SetRow(ActionPanel, stacked ? 1 : 0);
        ActionPanel.Margin = stacked ? new Thickness(0, 10, 0, 0) : new Thickness(compact ? 16 : 28, 0, 0, 0);
        Banner.Height = Math.Clamp(available * (stacked ? .36 : .25), 140, 370);
        ShowTitle.FontSize = compact ? 27 : 40;
    }
}
