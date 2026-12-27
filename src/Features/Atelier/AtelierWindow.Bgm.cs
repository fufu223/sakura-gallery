using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PrismShelf.Features.Audio;

namespace PrismShelf.Atelier;

public partial class AtelierWindow
{
    private BgmShelfView? bgmView;
    private bool bgmCompanionDismissed;
    private GalleryRoute bgmReturnRoute = GalleryRoute.Novel;

    private DrawingImage? thumbPlayIcon;
    private DrawingImage? thumbPauseIcon;

    private void InitializeBgmModule()
    {
        // 冷启动仅绑定伴读胶囊与任务栏图标，原声视图首次切入时才惰性创建。
        BgmCompPrevIcon.Data = AtelierIcons.SkipPrev;
        BgmCompPlayIcon.Data = AtelierIcons.Play;
        BgmCompNextIcon.Data = AtelierIcons.SkipNext;
        BgmCompExpandIcon.Data = AtelierIcons.NavMusic;
        BgmCompCloseIcon.Data = AtelierIcons.CloseCross;

        thumbPlayIcon = BuildThumbIcon(AtelierIcons.Play);
        thumbPauseIcon = BuildThumbIcon(AtelierIcons.Pause);
        if (TaskbarPrevBtn is not null) TaskbarPrevBtn.ImageSource = BuildThumbIcon(AtelierIcons.SkipPrev);
        if (TaskbarPlayBtn is not null) TaskbarPlayBtn.ImageSource = thumbPlayIcon;
        if (TaskbarNextBtn is not null) TaskbarNextBtn.ImageSource = BuildThumbIcon(AtelierIcons.SkipNext);

        UpdateBgmDrawerStatus();
    }

    private static DrawingImage BuildThumbIcon(Geometry geometry)
    {
        var drawing = new GeometryDrawing(
            Brushes.White,
            new Pen(Brushes.White, 1.2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round },
            geometry);
        var image = new DrawingImage(drawing);
        image.Freeze();
        return image;
    }

    private BgmShelfView EnsureBgmView()
    {
        if (bgmView is not null)
        {
            return bgmView;
        }
        var view = new BgmShelfView();
        view.Initialize(store);
        view.AttachWindowHost(this);
        view.SyncThemeResources(Resources);
        view.SummaryChanged += (_, text) =>
        {
            if (BgmSummaryText is not null)
            {
                BgmSummaryText.Text = text;
            }
        };
        view.FavoriteCountChanged += (_, count) =>
        {
            if (BgmFavCountText is not null)
            {
                BgmFavCountText.Text = count.ToString();
            }
        };
        view.CompanionRequested += (_, _) =>
        {
            bgmCompanionDismissed = false;
            SwitchRoute(bgmReturnRoute == GalleryRoute.Audio ? GalleryRoute.Novel : bgmReturnRoute);
        };
        view.PlaybackChanged += (_, _) => UpdateBgmCompanionPill();
        bgmView = view;
        BgmViewHost.Content = view;
        return view;
    }

    private void RailAudioClick(object sender, RoutedEventArgs e)
    {
        if (currentRoute != GalleryRoute.Audio)
        {
            bgmReturnRoute = currentRoute;
        }
        SwitchRoute(GalleryRoute.Audio);
    }

    private void BgmTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        BgmShelfTab.Tag = ReferenceEquals(btn, BgmShelfTab) ? "active" : null;
        BgmAlbumsTab.Tag = ReferenceEquals(btn, BgmAlbumsTab) ? "active" : null;
        BgmFavoritesTab.Tag = ReferenceEquals(btn, BgmFavoritesTab) ? "active" : null;
        BgmComposersTab.Tag = ReferenceEquals(btn, BgmComposersTab) ? "active" : null;

        BgmRoute target = btn == BgmAlbumsTab ? BgmRoute.Albums
            : btn == BgmFavoritesTab ? BgmRoute.Favorites
            : btn == BgmComposersTab ? BgmRoute.Composers
            : BgmRoute.Shelf;
        EnsureBgmView().SetRoute(target);
    }

    private void BgmSearchChanged(object sender, TextChangedEventArgs e) =>
        bgmView?.ApplySearch(BgmSearchBox.Text);

    private void BgmImportBtnClick(object sender, RoutedEventArgs e)
    {
        EnsureBgmView().PromptPickFolder();
        UpdateBgmDrawerStatus();
    }

    private void DrawerAudioOpenClick(object sender, RoutedEventArgs e)
    {
        CloseDrawer();
        SwitchRoute(GalleryRoute.Audio);
    }

    private void DrawerAudioPickClick(object sender, RoutedEventArgs e)
    {
        CloseDrawer();
        SwitchRoute(GalleryRoute.Audio);
        EnsureBgmView().PromptPickFolder();
        UpdateBgmDrawerStatus();
    }

    private void SetBgmHeader(bool visible)
    {
        BgmHeader.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        BgmHeaderTools.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            RouteTabs.Visibility = Visibility.Collapsed;
            SearchCapsuleHost.Visibility = Visibility.Collapsed;
            HeaderStatusBtn.Visibility = Visibility.Collapsed;
            NovelHeader.Visibility = Visibility.Collapsed;
            NovelHeaderTools.Visibility = Visibility.Collapsed;
        }
        UpdateBgmCompanionPill();
    }

    private async void ShowBgmRoute()
    {
        ExhibitionView.Visibility = Visibility.Collapsed;
        CollectionsView.Visibility = Visibility.Collapsed;
        FavoritesView.Visibility = Visibility.Collapsed;
        ExploreView.Visibility = Visibility.Collapsed;
        NovelShelfControl.Visibility = Visibility.Collapsed;
        NovelReaderHost.Content = null;
        EmptyStage.Visibility = Visibility.Collapsed;
        SetNovelHeader(false);
        SetBgmHeader(true);
        var view = EnsureBgmView();
        BgmViewHost.Visibility = Visibility.Visible;
        view.Visibility = Visibility.Visible;
        bgmCompanionDismissed = false;
        UpdateBgmDrawerStatus();
        await view.EnsureLoadedAsync();
        UpdateBgmCompanionPill();
    }

    /// <summary>刷新底部非阻塞跨馆伴读灵动胶囊：仅在画集 / 文库路由且原声存在活跃会话时显现。</summary>
    private void UpdateBgmCompanionPill()
    {
        if (BgmCompanionPill is null) return;
        bool hasActive = bgmView is not null && bgmView.HasActivePlayback && bgmView.CurrentTrack is not null;
        if (TaskbarPrevBtn is not null) TaskbarPrevBtn.IsEnabled = hasActive;
        if (TaskbarNextBtn is not null) TaskbarNextBtn.IsEnabled = hasActive;
        if (TaskbarPlayBtn is not null)
        {
            TaskbarPlayBtn.IsEnabled = hasActive;
            bool playing = hasActive && bgmView!.IsCurrentlyPlaying;
            TaskbarPlayBtn.ImageSource = playing ? thumbPauseIcon : thumbPlayIcon;
            TaskbarPlayBtn.Description = playing ? "暂停" : "播放";
        }

        bool shouldShow = hasActive
            && currentRoute != GalleryRoute.Audio
            && currentRoute != GalleryRoute.Anime
            && !bgmCompanionDismissed;

        BgmCompanionPill.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        if (!shouldShow || bgmView?.CurrentTrack is not { } track) return;

        BgmCompTitle.Text = track.Title;
        int amb = bgmView.ActiveAmbientCount;
        BgmCompMeta.Text = amb > 0
            ? $"{track.Composer} · {bgmView.PlaybackPositionText} · {amb} 路氛围"
            : $"{track.Composer} · {bgmView.PlaybackPositionText}";
        BgmCompCover.Source = bgmView.CurrentAlbum?.Cover;
        BgmCompPlayIcon.Data = bgmView.IsCurrentlyPlaying ? AtelierIcons.Pause : AtelierIcons.Play;
    }

    private void UpdateBgmDrawerStatus()
    {
        string dir = store.AudioDirectory;
        DrawerView.SetAudioPath(string.IsNullOrWhiteSpace(dir)
            ? "尚未选择原声目录（点击进入唱片馆选择）"
            : Path.GetFileName(dir.TrimEnd('\\', '/')) is { Length: > 0 } name ? $"{name} · 只读索引" : dir);
    }

    private void BgmCompPrevClick(object sender, RoutedEventArgs e) => bgmView?.PlayPrevious();
    private void BgmCompPlayClick(object sender, RoutedEventArgs e) => bgmView?.TogglePlay();
    private void BgmCompNextClick(object sender, RoutedEventArgs e) => bgmView?.PlayNext();
    private void TaskbarPrevClick(object sender, EventArgs e) => bgmView?.PlayPrevious();
    private void TaskbarPlayClick(object sender, EventArgs e) => bgmView?.TogglePlay();
    private void TaskbarNextClick(object sender, EventArgs e) => bgmView?.PlayNext();
    private void BgmCompLyricsClick(object sender, RoutedEventArgs e)
    {
        SwitchRoute(GalleryRoute.Audio);
        EnsureBgmView().OpenLyricsSheet();
    }
    private void BgmCompExpandClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Audio);
    private void BgmCompCloseClick(object sender, RoutedEventArgs e)
    {
        bgmCompanionDismissed = true;
        UpdateBgmCompanionPill();
    }
}
