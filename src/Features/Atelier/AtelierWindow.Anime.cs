using System.Windows;
using System.Windows.Controls;
using PrismShelf.Features.Anime;

namespace PrismShelf.Atelier;

public partial class AtelierWindow
{
    private void InitializeAnimeModule()
    {
        AnimeView.Initialize(store);
        AnimeView.SourceStatusChanged += (_, text) =>
        {
            if (AnimeSourceText is not null)
            {
                AnimeSourceText.Text = text;
            }
            UpdateAnimeDrawerStatus();
        };
        AnimeView.FollowCountChangedWithAnim += (_, payload) =>
        {
            if (AnimeFollowCountText is not null)
            {
                AnimeFollowCountText.Text = payload.Count.ToString();
                if (payload.Animate && AnimeFollowCountText.Parent is FrameworkElement pill)
                {
                    PrismShelf.Atelier.Motion.FufuMotion.PopBadge(pill);
                }
            }
        };
        AnimeView.PlayerModeChanged += (_, inPlayer) =>
        {
            AnimeTabsRow.Visibility = inPlayer ? Visibility.Collapsed : Visibility.Visible;
            AnimePlayerHeaderRow.Visibility = inPlayer ? Visibility.Visible : Visibility.Collapsed;
        };
        AnimeView.PlayerContextChanged += (_, context) =>
        {
            if (AnimePlayerContextText is not null)
            {
                AnimePlayerContextText.Text = context;
            }
        };
        AnimeView.RouteChanged += (_, route) =>
        {
            AnimeHomeTab.Tag = route == AnimeRoute.Home ? "active" : null;
            AnimeCatalogTab.Tag = route == AnimeRoute.Catalog ? "active" : null;
            AnimeScheduleTab.Tag = route == AnimeRoute.Schedule ? "active" : null;
            AnimeFollowTab.Tag = route == AnimeRoute.Follow ? "active" : null;
        };
        AnimeView.SearchCleared += (_, _) =>
        {
            if (AnimeSearchBox is not null && AnimeSearchBox.Text.Length > 0)
            {
                AnimeSearchBox.Text = "";
            }
        };
        AnimeView.PlayerFollowStateChanged += (_, followed) =>
        {
            if (AnimePlayerFollowBtn is null) return;
            AnimePlayerFollowBtn.Content = followed ? "已追番" : "追番";
            AnimePlayerFollowBtn.Tag = followed ? "active" : null;
        };
        AnimeView.CinemaFullscreenChanged += (_, fullscreen) => ApplyAnimeCinemaChrome(fullscreen);
        // 跨馆音频协同：番剧开播时自动静默暂停后台原声，避免双声道打架。
        AnimeView.PlaybackStarted += (_, _) =>
        {
            if (BgmView.IsCurrentlyPlaying)
            {
                BgmView.TogglePlay();
            }
        };
        UpdateAnimeDrawerStatus();
    }

    private void RailAnimeClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Anime);

    private void AnimeTabClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        AnimeHomeTab.Tag = ReferenceEquals(btn, AnimeHomeTab) ? "active" : null;
        AnimeCatalogTab.Tag = ReferenceEquals(btn, AnimeCatalogTab) ? "active" : null;
        AnimeScheduleTab.Tag = ReferenceEquals(btn, AnimeScheduleTab) ? "active" : null;
        AnimeFollowTab.Tag = ReferenceEquals(btn, AnimeFollowTab) ? "active" : null;

        AnimeRoute target = btn == AnimeCatalogTab ? AnimeRoute.Catalog
            : btn == AnimeScheduleTab ? AnimeRoute.Schedule
            : btn == AnimeFollowTab ? AnimeRoute.Follow
            : AnimeRoute.Home;
        AnimeView.SetRoute(target);
    }

    private void AnimeBackClick(object sender, RoutedEventArgs e) => AnimeView.ExitPlayer();
    private void AnimePlayerFollowClick(object sender, RoutedEventArgs e) => AnimeView.ToggleCurrentPlayerFollow(sender as FrameworkElement);
    private void AnimeSourcePillClick(object sender, RoutedEventArgs e) => AnimeView.OpenSourcesDrawer();
    private void AnimeSearchChanged(object sender, TextChangedEventArgs e) => AnimeView.ApplySearch(AnimeSearchBox.Text);

    private void DrawerAnimeOpenClick(object sender, RoutedEventArgs e)
    {
        CloseDrawer();
        SwitchRoute(GalleryRoute.Anime);
    }

    private void DrawerAnimeSourcesClick(object sender, RoutedEventArgs e)
    {
        CloseDrawer();
        SwitchRoute(GalleryRoute.Anime);
        AnimeView.OpenSourcesDrawer();
    }

    private void SetAnimeHeader(bool visible)
    {
        AnimeHeader.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        AnimeHeaderTools.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible)
        {
            RouteTabs.Visibility = Visibility.Collapsed;
            SearchCapsuleHost.Visibility = Visibility.Collapsed;
            HeaderStatusBtn.Visibility = Visibility.Collapsed;
            NovelHeader.Visibility = Visibility.Collapsed;
            NovelHeaderTools.Visibility = Visibility.Collapsed;
            BgmHeader.Visibility = Visibility.Collapsed;
            BgmHeaderTools.Visibility = Visibility.Collapsed;
        }
    }

    private async void ShowAnimeRoute()
    {
        ExhibitionList.Visibility = Visibility.Collapsed;
        CollectionsView.Visibility = Visibility.Collapsed;
        FavoritesView.Visibility = Visibility.Collapsed;
        ExploreView.Visibility = Visibility.Collapsed;
        NovelView.Visibility = Visibility.Collapsed;
        NovelReaderHost.Content = null;
        BgmView.Visibility = Visibility.Collapsed;
        EmptyStage.Visibility = Visibility.Collapsed;
        SetNovelHeader(false);
        SetBgmHeader(false);
        SetAnimeHeader(true);
        AnimeView.Visibility = Visibility.Visible;
        UpdateBgmCompanionPill();
        UpdateAnimeDrawerStatus();
        await AnimeView.EnsureLoadedAsync();
    }

    private void UpdateAnimeDrawerStatus()
    {
        if (DrawerAnimeStatus is null) return;
        int count = store.AnimeSettings.Sources.Count(s => s.Enabled);
        DrawerAnimeStatus.Text = count > 0
            ? $"已启用 {count} 个开源规则源（MacCMS / Kazumi）"
            : "Bangumi 目录已就绪 · 尚未订阅在线规则源";
    }

    private void ApplyAnimeCinemaChrome(bool fullscreen)
    {
        RailColumn.Width = fullscreen ? new GridLength(0) : new GridLength(82);
        MainRail.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
        HeaderRow.Height = fullscreen ? new GridLength(0) : new GridLength(54);
        TopHeaderBar.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
    }
}
