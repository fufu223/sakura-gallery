using System.IO;
using System.Windows;
using System.Windows.Controls;
using PrismShelf.Features.Audio;

namespace PrismShelf.Atelier;

public partial class AtelierWindow
{
    private bool bgmCompanionDismissed;
    private GalleryRoute bgmReturnRoute = GalleryRoute.Novel;

    private void InitializeBgmModule()
    {
        BgmView.Initialize(store);
        BgmView.SummaryChanged += (_, text) =>
        {
            if (BgmSummaryText is not null)
            {
                BgmSummaryText.Text = text;
            }
        };
        BgmView.FavoriteCountChanged += (_, count) =>
        {
            if (BgmFavCountText is not null)
            {
                BgmFavCountText.Text = count.ToString();
            }
        };
        BgmView.CompanionRequested += (_, _) =>
        {
            bgmCompanionDismissed = false;
            SwitchRoute(bgmReturnRoute == GalleryRoute.Audio ? GalleryRoute.Novel : bgmReturnRoute);
        };
        BgmView.PlaybackChanged += (_, _) => UpdateBgmCompanionPill();

        BgmCompPrevIcon.Data = AtelierIcons.SkipPrev;
        BgmCompPlayIcon.Data = AtelierIcons.Play;
        BgmCompNextIcon.Data = AtelierIcons.SkipNext;
        BgmCompExpandIcon.Data = AtelierIcons.NavMusic;
        BgmCompCloseIcon.Data = AtelierIcons.CloseCross;
        UpdateBgmDrawerStatus();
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
        BgmView.SetRoute(target);
    }

    private void BgmSearchChanged(object sender, TextChangedEventArgs e) =>
        BgmView.ApplySearch(BgmSearchBox.Text);

    private void BgmImportBtnClick(object sender, RoutedEventArgs e)
    {
        BgmView.PromptPickFolder();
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
        BgmView.PromptPickFolder();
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
        ExhibitionList.Visibility = Visibility.Collapsed;
        CollectionsView.Visibility = Visibility.Collapsed;
        FavoritesView.Visibility = Visibility.Collapsed;
        ExploreView.Visibility = Visibility.Collapsed;
        NovelView.Visibility = Visibility.Collapsed;
        NovelReaderHost.Content = null;
        EmptyStage.Visibility = Visibility.Collapsed;
        SetNovelHeader(false);
        SetBgmHeader(true);
        BgmView.Visibility = Visibility.Visible;
        bgmCompanionDismissed = false;
        UpdateBgmDrawerStatus();
        await BgmView.EnsureLoadedAsync();
        UpdateBgmCompanionPill();
    }

    /// <summary>刷新底部非阻塞跨馆伴读灵动胶囊：仅在画集 / 文库路由且原声存在活跃会话时显现。</summary>
    private void UpdateBgmCompanionPill()
    {
        if (BgmCompanionPill is null) return;
        bool shouldShow = currentRoute != GalleryRoute.Audio
            && currentRoute != GalleryRoute.Anime
            && !bgmCompanionDismissed
            && BgmView.HasActivePlayback
            && BgmView.CurrentTrack is not null;

        BgmCompanionPill.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        if (!shouldShow || BgmView.CurrentTrack is not { } track) return;

        BgmCompTitle.Text = track.Title;
        int amb = BgmView.ActiveAmbientCount;
        BgmCompMeta.Text = amb > 0
            ? $"{track.Composer} · {BgmView.PlaybackPositionText} · {amb} 路氛围"
            : $"{track.Composer} · {BgmView.PlaybackPositionText}";
        BgmCompCover.Source = BgmView.CurrentAlbum?.Cover;
        BgmCompPlayIcon.Data = BgmView.IsCurrentlyPlaying ? AtelierIcons.Pause : AtelierIcons.Play;
    }

    private void UpdateBgmDrawerStatus()
    {
        if (DrawerAudioPath is null) return;
        string dir = store.AudioDirectory;
        DrawerAudioPath.Text = string.IsNullOrWhiteSpace(dir)
            ? "尚未选择原声目录（点击进入唱片馆选择）"
            : Path.GetFileName(dir.TrimEnd('\\', '/')) is { Length: > 0 } name ? $"{name} · 只读索引" : dir;
    }

    private void BgmCompPrevClick(object sender, RoutedEventArgs e) => BgmView.PlayPrevious();
    private void BgmCompPlayClick(object sender, RoutedEventArgs e) => BgmView.TogglePlay();
    private void BgmCompNextClick(object sender, RoutedEventArgs e) => BgmView.PlayNext();
    private void BgmCompLyricsClick(object sender, RoutedEventArgs e)
    {
        SwitchRoute(GalleryRoute.Audio);
        BgmView.OpenLyricsSheet();
    }
    private void BgmCompExpandClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Audio);
    private void BgmCompCloseClick(object sender, RoutedEventArgs e)
    {
        bgmCompanionDismissed = true;
        UpdateBgmCompanionPill();
    }
}
