using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using PrismShelf.Atelier;
using PrismShelf.Atelier.Motion;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Features.Anime;

/// <summary>在线番剧馆四个浏览子路由。</summary>
internal enum AnimeRoute
{
    Home,
    Catalog,
    Schedule,
    Follow,
}

/// <summary>
/// 在线番剧放映馆（对标 B 站番剧索引体验）：3:4 零黑边圆角海报墙、多行服务端真实筛选、
/// 自动分页与无限滚动、并发渐进式逐卡封面刷新、去抖全网搜索。
/// </summary>
public partial class AnimeShelfView : UserControl
{
    public static readonly DependencyProperty PosterColumnsProperty =
        DependencyProperty.Register(nameof(PosterColumns), typeof(int), typeof(AnimeShelfView), new PropertyMetadata(6));

    public static readonly DependencyProperty PosterCardHeightProperty =
        DependencyProperty.Register(nameof(PosterCardHeight), typeof(double), typeof(AnimeShelfView), new PropertyMetadata(236.0));

    private static readonly string[] Weekdays = ["一", "二", "三", "四", "五", "六", "日"];
    private static readonly (string Label, string Key)[] SortOptions =
    [
        ("最多追番", "heat"),
        ("最高评分", "score"),
        ("最近开播", "recent"),
    ];
    private static readonly string[] Regions = ["全部地区", "日本", "国产", "欧美"];
    private static readonly string[] Styles =
    [
        "全部风格", "原创", "漫画改", "小说改", "游戏改",
        "奇幻", "战斗", "搞笑", "日常", "科幻", "治愈", "校园", "悬疑",
        "恋爱", "冒险", "推理", "机战", "音乐", "催泪", "异世界", "热血", "青春",
    ];
    private static readonly string[] Versions = ["全部版本", "TV", "剧场版", "OVA", "WEB"];
    private static readonly string[] Years = ["全部年份", "2026", "2025", "2024", "2023", "2022", "2021", "2020", "2019-2015", "更早"];

    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly DispatcherTimer searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(320) };
    private readonly DispatcherTimer idleReclaimTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly ObservableCollection<AnimePosterCardItem> catalogCards = [];
    private readonly ObservableCollection<AnimePosterCardItem> homePosterCards = [];
    private readonly ObservableCollection<AnimeWideCardItem> homeWideCards = [];
    private readonly ObservableCollection<AnimePosterCardItem> scheduleCards = [];
    private readonly ObservableCollection<AnimePosterCardItem> followCards = [];

    private AtelierStore? store;
    private BangumiCatalogClient? client;
    private AnimeRoute activeRoute = AnimeRoute.Home;
    private IReadOnlyList<AnimeSubject> calendarItems = [];
    private IReadOnlyList<AnimeSubject> homeFeaturedItems = [];
    private readonly List<AnimeCatalogPage> catalogPages = [];
    private AnimeCatalogPage? homePage;
    private bool calendarPending;
    private bool homePending;
    private bool calendarFailed;
    private bool homeFailed;
    private AnimeCatalogFilter? displayedFilter;
    private readonly HashSet<int> stalePageOffsets = [];
    private bool retryingCachedPages;
    private bool catalogFailed;
    private bool moreFailed;
    private int heroImageVersion;

    private string activeWeekday = CurrentWeekdayName();
    private string activeSort = "heat";
    private string activeRegion = "全部地区";
    private string activeStyle = "全部风格";
    private string activeVersion = "全部版本";
    private string activeYear = "全部年份";
    private string activeFollowFilter = "all";
    private AnimeSubjectSummary? lastUnfollowed;
    private string searchQuery = "";
    private string pendingSearch = "";
    private int catalogTotal;
    private bool catalogHasMore;
    private bool isLoadingCatalog;
    private bool isLoadingMore;
    private bool moreFiltersOpen;
    private int heroIndex;
    private bool isLoadedOnce;
    private bool externalOverlayOpen;
    private CancellationTokenSource? loadCts;
    private CancellationTokenSource? catalogCts;

    public AnimeShelfView()
    {
        InitializeComponent();
        HomeUpdatesGrid.ItemsSource = homeWideCards;
        HomePosterGrid.ItemsSource = homePosterCards;
        CatalogPosterGrid.ItemsSource = catalogCards;
        SchedulePosterGrid.ItemsSource = scheduleCards;
        FollowPosterGrid.ItemsSource = followCards;

        PlayerView.SourceHealthChanged += (_, _) => EmitSourceStatus();
        PlayerView.StatusMessage += (_, msg) => ShowStatus(msg);
        PlayerView.PlaybackStarted += (_, _) => PlaybackStarted?.Invoke(this, EventArgs.Empty);
        PlayerView.ContextChanged += (_, ctx) => PlayerContextChanged?.Invoke(this, ctx);
        PlayerView.CinemaFullscreenChanged += (_, fs) => CinemaFullscreenChanged?.Invoke(this, fs);
        PlayerView.FollowToggleRequested += (_, btn) => ToggleCurrentPlayerFollow(btn);
        statusTimer.Tick += (_, _) =>
        {
            statusTimer.Stop();
            AnimeUndoBtn.Visibility = Visibility.Collapsed;
            AnimeProgressCapsule.Visibility = Visibility.Collapsed;
        };
        searchDebounce.Tick += async (_, _) =>
        {
            searchDebounce.Stop();
            await RunSearchAsync(pendingSearch);
        };
        idleReclaimTimer.Tick += (_, _) =>
        {
            idleReclaimTimer.Stop();
            PlayerView.ReclaimWebViewIfIdle();
        };
    }

    public int PosterColumns
    {
        get => (int)GetValue(PosterColumnsProperty);
        set => SetValue(PosterColumnsProperty, value);
    }

    public double PosterCardHeight
    {
        get => (double)GetValue(PosterCardHeightProperty);
        set => SetValue(PosterCardHeightProperty, value);
    }

    /// <summary>在线规则源数量或状态变化时通知顶栏胶囊更新。</summary>
    public event EventHandler<string>? SourceStatusChanged;

    /// <summary>追番计数变化时通知顶栏徽章更新。</summary>
    public event EventHandler<int>? FollowCountChanged;

    /// <summary>进入或退出在线放映室时通知宿主切换页眉。</summary>
    public event EventHandler<bool>? PlayerModeChanged;

    /// <summary>放映室当前剧集上下文文字变化。</summary>
    public event EventHandler<string>? PlayerContextChanged;

    /// <summary>内部自动切换子路由（如搜索时跳转「全部番剧」）时通知顶栏同步高亮。</summary>
    internal event EventHandler<AnimeRoute>? RouteChanged;

    /// <summary>进入或退出影院全屏模式时通知宿主隐藏/恢复导轨与顶栏。</summary>
    public event EventHandler<bool>? CinemaFullscreenChanged;

    /// <summary>视频起播时通知宿主窗口自动暂停后台原声。</summary>
    public event EventHandler? PlaybackStarted;

    /// <summary>内部清空搜索词时通知顶栏同步清空输入框。</summary>
    internal event EventHandler? SearchCleared;

    /// <summary>当前放映室作品追番状态变化时通知顶栏按钮同步。</summary>
    internal event EventHandler<bool>? PlayerFollowStateChanged;

    internal bool IsInPlayer => PlayerView.Visibility == Visibility.Visible;
    internal bool HasDrawerOpen => SourcesDrawerOverlay.Visibility == Visibility.Visible;

    /// <summary>通知番剧视图宿主层抽屉是否展开，以临时隐藏 WebView2 HWND 避免遮挡。</summary>
    internal void SetExternalOverlayOpen(bool open)
    {
        externalOverlayOpen = open;
        SyncPlayerOverlaySuspension();
    }

    /// <summary>切换当前放映室作品的追番状态。</summary>
    internal void ToggleCurrentPlayerFollow(FrameworkElement? triggerElement = null)
    {
        if (PlayerView.CurrentSubject is not { } current) return;
        ToggleFollowSubject(current, triggerElement);
    }

    private void ToggleFollowSubject(AnimeSubject target, FrameworkElement? triggerElement)
    {
        if (store is null) return;
        bool nowFollowed = store.ToggleAnimeFollow(target, out var removed);
        if (!nowFollowed && removed is not null)
        {
            lastUnfollowed = removed;
            ShowStatus($"已取消追番《{target.Title}》", busy: false, showUndo: true);
        }
        else
        {
            lastUnfollowed = null;
            ShowStatus($"已追番《{target.Title}》");
        }

        if (triggerElement is not null)
        {
            FufuMotion.EmitAt(triggerElement, nowFollowed ? FufuBurstKind.Follow : FufuBurstKind.Unfollow);
        }

        SyncFollowStateAcrossCollections(target.Id, nowFollowed, nowFollowed ? "watching" : null);
        EmitFollowCount(animate: true);
        RenderHero();
        RenderFollowRoute();
        if (PlayerView.CurrentSubject?.Id == target.Id)
        {
            PlayerView.UpdateFollowState(nowFollowed);
            PlayerFollowStateChanged?.Invoke(this, nowFollowed);
        }
    }

    private void SyncFollowStateAcrossCollections(string subjectId, bool isFollowed, string? status)
    {
        foreach (var card in homePosterCards.Concat(catalogCards).Concat(scheduleCards).Concat(followCards))
        {
            if (string.Equals(card.Id, subjectId, StringComparison.OrdinalIgnoreCase))
            {
                card.IsFollowed = isFollowed;
                if (status is not null) card.FollowStatus = status;
            }
        }
        foreach (var wide in homeWideCards)
        {
            if (string.Equals(wide.Id, subjectId, StringComparison.OrdinalIgnoreCase))
            {
                wide.IsFollowed = isFollowed;
            }
        }
    }

    private void SyncPlayerOverlaySuspension()
    {
        if (HasDrawerOpen)
        {
            PlayerView.SetOverlaySuspended(true, "正在管理开源规则源 · 关闭抽屉后立即恢复画面");
        }
        else if (externalOverlayOpen)
        {
            PlayerView.SetOverlaySuspended(true, "收藏空间已展开 · 关闭后立即恢复画面");
        }
        else
        {
            PlayerView.SetOverlaySuspended(false);
        }
    }

    /// <summary>先应用网络偏好，非测试环境按需迁移并保存规则源，再初始化目录与播放器。</summary>
    internal void Initialize(AtelierStore atelierStore)
    {
        store = atelierStore;
        var prefs = store.AnimeSettings;
        InitializeAnimeNetwork(prefs);
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_API_BASE")) &&
            AnimeSourceEngine.MigrateSources(prefs))
        {
            store.SaveAnimeSettings(prefs);
        }
        client = new BangumiCatalogClient(store.GetAnimeCacheDirectory());
        PlayerView.Initialize(store, client);
        RenderFilterBars();
        EmitSourceStatus();
        EmitFollowCount();
    }

    /// <summary>同步主窗口晴空 / 星夜外观资源。</summary>
    internal void SyncThemeResources(ResourceDictionary hostResources)
    {
        foreach (string key in new[]
        {
            "CanvasBg", "CanvasDotBrush", "CardBg", "CardSoftBg", "CelBorderBrush", "CelShadowBrush",
            "InkPrimary", "InkSecondary", "InkMuted", "BrandBlue", "BrandInk", "BrandTint",
            "SakuraPink", "SakuraSoft", "CelYellow", "CelYellowInk", "IslandBg", "IslandBorder",
            "IslandBarBg", "IslandBarFill", "Hairline", "DrawerBg", "InputBg", "HoverSurface",
        })
        {
            if (hostResources.Contains(key))
            {
                Resources[key] = hostResources[key];
            }
        }
        PlayerView.SyncThemeResources(hostResources);
    }

    /// <summary>首次进入时并行加载放送表和热门首屏，各自到达即可浏览，后续页不阻塞首屏。</summary>
    internal async Task EnsureLoadedAsync()
    {
        if (isLoadedOnce || client is null) return;
        isLoadedOnce = true;
        await ReloadAllAsync();
    }

    /// <summary>切离番剧路由时立即暂停视频保存断点，并启动 5 分钟 WebView2 空闲回收计时。</summary>
    internal void OnRouteDeactivated()
    {
        PlayerView.PauseAndSaveForRouteSwitch();
        idleReclaimTimer.Stop();
        idleReclaimTimer.Start();
    }

    /// <summary>重新进入番剧路由时取消空闲回收计时。</summary>
    internal void OnRouteActivated()
    {
        idleReclaimTimer.Stop();
        PlayerView.ResumeRoute();
    }

    /// <summary>切换浏览子路由（自动退出放映室）。</summary>
    internal void SetRoute(AnimeRoute route)
    {
        if (IsInPlayer) ExitPlayer();
        activeRoute = route;
        UpdateBrowseVisibility();
        HomeRoutePanel.Visibility = route == AnimeRoute.Home ? Visibility.Visible : Visibility.Collapsed;
        ScheduleRoutePanel.Visibility = route == AnimeRoute.Schedule ? Visibility.Visible : Visibility.Collapsed;
        FollowRoutePanel.Visibility = route == AnimeRoute.Follow ? Visibility.Visible : Visibility.Collapsed;
        BrowseScroll.ScrollToVerticalOffset(0);
        UpdateResponsiveGridMetrics();
        if (route == AnimeRoute.Follow) RenderFollowRoute();
        else if (route == AnimeRoute.Schedule) RenderScheduleRoute();
        else if (route == AnimeRoute.Catalog && !isLoadingCatalog && !searchDebounce.IsEnabled && searchQuery.Length == 0)
        {
            // 推荐页的首次请求可能已失败。再次进入目录时用当前连接重试，不要求用户先点页脚。
            if (catalogFailed) _ = ReloadCatalogAsync();
            else PrefetchSecondPage();
        }
    }

    /// <summary>实时响应顶栏全网搜索关键词（320ms 去抖，直查 Bangumi 开放库）。</summary>
    internal void ApplySearch(string query)
    {
        string normalized = query?.Trim() ?? "";
        if (normalized.Length == 0 && searchQuery.Length == 0 && pendingSearch.Length == 0)
        {
            return;
        }
        // 输入变化即失效，不能等去抖计时结束才阻断旧分页与后台刷新。
        catalogCts?.Cancel();
        catalogCts?.Dispose();
        catalogCts = null;
        pendingSearch = normalized;
        searchDebounce.Stop();
        searchDebounce.Start();
    }

    internal void OpenSourcesDrawer()
    {
        EmitSourceStatus();
        RenderSourcesDrawer();
        SourcesDrawerOverlay.Visibility = Visibility.Visible;
        SyncPlayerOverlaySuspension();
    }

    internal void ExitPlayer()
    {
        PlayerView.LeavePlayer();
        PlayerView.Visibility = Visibility.Collapsed;
        UpdateBrowseVisibility();
        PlayerModeChanged?.Invoke(this, false);
        RenderFollowRoute();
    }

    /// <summary>仅当开源规则源抽屉打开时关闭并返回 true。</summary>
    internal bool CloseDrawerIfOpen()
    {
        if (SourcesDrawerOverlay.Visibility == Visibility.Visible)
        {
            SourcesDrawerOverlay.Visibility = Visibility.Collapsed;
            SyncPlayerOverlaySuspension();
            return true;
        }
        return false;
    }

    internal bool HandleEscape()
    {
        if (CloseDrawerIfOpen())
        {
            return true;
        }
        if (IsInPlayer && PlayerView.IsCinemaFullscreen)
        {
            PlayerView.SetCinemaFullscreen(false);
            return true;
        }
        if (IsInPlayer)
        {
            ExitPlayer();
            return true;
        }
        return false;
    }

    internal async void WatchRandomEpisode()
    {
        var pool = homeFeaturedItems.Count > 0 ? homeFeaturedItems : calendarItems;
        if (pool.Count == 0) return;
        heroIndex = (heroIndex + 1) % pool.Count;
        await OpenPlayerAsync(pool[heroIndex], 1);
    }

    internal void Shutdown()
    {
        searchDebounce.Stop();
        idleReclaimTimer.Stop();
        loadCts?.Cancel();
        loadCts?.Dispose();
        catalogCts?.Cancel();
        catalogCts?.Dispose();
        loadCts = catalogCts = null;
        PlayerView.Shutdown();
    }

    private void UpdateBrowseVisibility()
    {
        bool browse = !IsInPlayer;
        bool schedule = activeRoute == AnimeRoute.Schedule;
        bool home = activeRoute == AnimeRoute.Home;
        bool missing = (home && homeFeaturedItems.Count == 0) || (schedule && calendarItems.Count == 0);
        bool loading = calendarPending || (home && homePending);
        bool failed = calendarFailed || (home && homeFailed);
        AnimeLoadingOverlay.Visibility = browse && missing && loading ? Visibility.Visible : Visibility.Collapsed;
        AnimeEmptyState.Visibility = browse && missing && !loading ? Visibility.Visible : Visibility.Collapsed;
        EmptyHintText.Text = failed ? "目录服务连接失败，请检查网络设置后重试。" : "当前暂无番剧，稍后可重试加载。";
        BrowseScroll.Visibility = browse && !missing && activeRoute != AnimeRoute.Catalog ? Visibility.Visible : Visibility.Collapsed;
        CatalogRoutePanel.Visibility = browse && activeRoute == AnimeRoute.Catalog ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task ReloadAllAsync()
    {
        if (client is null) return;
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        calendarPending = homePending = true;
        calendarFailed = homeFailed = false;
        UpdateBrowseVisibility();
        if (activeRoute == AnimeRoute.Follow) RenderFollowRoute();
        EmitSourceStatus();
        EmitFollowCount();

        // 推荐与默认目录共用首次读取，但筛选或搜索只取消目录的等待，不影响推荐。
        var first = client.ReadCatalogPageAsync(AnimeCatalogFilter.Default, 0, 20, token);
        var calendar = LoadHomeSectionAsync(client.ReadCalendarAsync(token), true, items => calendarItems = items, token);
        var featured = LoadHomeSectionAsync(first, false, page => homePage = page, token);
        if (BuildCurrentFilter() == AnimeCatalogFilter.Default && !searchDebounce.IsEnabled)
        {
            _ = ReloadCatalogAsync(first);
        }
        // 首个可展示分区到达即可结束前台等待；另一分区仍独立处理成功、失败和取消。
        var ready = await Task.WhenAny(calendar, featured);
        await ready;
        if (!token.IsCancellationRequested && homeFeaturedItems.Count == 0)
        {
            await (ready == calendar ? featured : calendar);
        }
    }

    private async Task LoadHomeSectionAsync<T>(Task<AnimeJsonResult<T>> read, bool calendar, Action<T> apply, CancellationToken token) where T : class
    {
        try
        {
            var result = await read;
            if (token.IsCancellationRequested) return;
            ApplySnapshot(result.Value);
            if (result.Refresh is not null) _ = RefreshAsync(result.Refresh);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (HttpRequestException)
        {
            if (!token.IsCancellationRequested) ApplySnapshot(null);
        }

        async Task RefreshAsync(Task<T> refresh)
        {
            try
            {
                var value = await refresh.WaitAsync(token);
                if (!token.IsCancellationRequested) ApplySnapshot(value);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (HttpRequestException)
            {
                if (!token.IsCancellationRequested) ApplySnapshot(null);
            }
        }

        void ApplySnapshot(T? value)
        {
            bool failed = value is null;
            if (value is not null) apply(value);
            if (calendar)
            {
                calendarPending = false;
                calendarFailed = failed;
                if (calendarItems.Count > 0 && !calendarItems.Any(x => x.Weekday == activeWeekday))
                {
                    activeWeekday = calendarItems[0].Weekday;
                }
            }
            else
            {
                homePending = false;
                homeFailed = failed;
            }
            homeFeaturedItems = homePage is { Items.Count: > 0 } ? homePage.Items : calendarItems;
            AnimeSourceEngine.SetHealthProbe(homeFeaturedItems.FirstOrDefault()?.Title);
            UpdateBrowseVisibility();
            UpdateResponsiveGridMetrics();
            RenderHero();
            RenderWeekdayStrips();
            RenderHomeRoutes();
            if (activeRoute == AnimeRoute.Schedule) RenderScheduleRoute();
            if (activeRoute == AnimeRoute.Follow) RenderFollowRoute();
            if (!calendar && !failed && activeRoute == AnimeRoute.Home && !IsInPlayer && client is not null)
            {
                _ = client.PrefetchEpisodesAsync(homeFeaturedItems, token);
            }
        }
    }

    private async Task RunSearchAsync(string query)
    {
        searchQuery = query;
        UpdateSearchBanner();
        if (query.Length > 0 && !IsInPlayer && activeRoute != AnimeRoute.Catalog)
        {
            SetRoute(AnimeRoute.Catalog);
            RouteChanged?.Invoke(this, AnimeRoute.Catalog);
        }
        await ReloadCatalogAsync();
    }

    private async Task ReloadCatalogAsync(Task<AnimeJsonResult<AnimeCatalogPage>>? first = null)
    {
        if (client is null) return;
        catalogCts?.Cancel();
        catalogCts?.Dispose();
        catalogCts = new CancellationTokenSource();
        var token = catalogCts.Token;
        var filter = BuildCurrentFilter();
        isLoadingCatalog = true;
        isLoadingMore = catalogHasMore = catalogFailed = moreFailed = false;
        retryingCachedPages = false;
        if (displayedFilter != filter)
        {
            // 不让上一组条件的卡片冒充新结果。同条件重试则保留列表、滚动位置及后续分页。
            displayedFilter = filter;
            catalogPages.Clear();
            catalogCards.Clear();
            stalePageOffsets.Clear();
            catalogTotal = 0;
        }
        if (catalogPages.Count == 0) CatalogCountText.Text = "加载中…";
        UpdateCatalogFooter();
        try
        {
            var result = first is null ? await client.ReadCatalogPageAsync(filter, 0, 20, token) : await first.WaitAsync(token);
            if (token.IsCancellationRequested) return;
            if (catalogPages.Count == 0)
            {
                AppendCatalogPage(result, token);
            }
            else
            {
                ApplyCatalogPage(0, result.Value, token);
                if (result.Refresh is not null) _ = RefreshCatalogPageAsync(0, result.Value, result.Refresh, token);
            }
            if (activeRoute == AnimeRoute.Catalog && !IsInPlayer)
            {
                _ = client.PrefetchEpisodesAsync(result.Value.Items, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (HttpRequestException ex)
        {
            if (token.IsCancellationRequested) return;
            LogCatalogFailure(0, ex);
            catalogFailed = catalogPages.Count == 0;
            if (!catalogFailed)
            {
                stalePageOffsets.Add(0);
                catalogHasMore = catalogPages[^1].HasMore;
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                isLoadingCatalog = false;
                UpdateCatalogFooter();
            }
        }
        if (!token.IsCancellationRequested) PrefetchSecondPage();
    }

    private void PrefetchSecondPage()
    {
        if (!IsInPlayer && activeRoute == AnimeRoute.Catalog && catalogPages.Count == 1 && !moreFailed &&
            displayedFilter is { Query.Length: 0, Year: "全部年份", Style: "全部风格" })
        {
            _ = LoadMoreCatalogAsync(prefetch: true);
        }
    }

    private async Task LoadMoreCatalogAsync(bool prefetch = false)
    {
        if (client is null || catalogCts is null || isLoadingCatalog || isLoadingMore || !catalogHasMore) return;
        var token = catalogCts.Token;
        if (token.IsCancellationRequested) return;
        var previous = catalogPages[^1];
        // 跨页作品可能重复，偏移量必须取服务端页边界，不能使用去重后的卡片数。
        int offset = previous.NextOffset;
        bool IsCurrent() => !token.IsCancellationRequested && catalogHasMore &&
            catalogPages[^1].NextOffset == offset;
        isLoadingMore = true;
        moreFailed = false;
        UpdateCatalogFooter();
        try
        {
            var result = await client.ReadCatalogPageAsync(BuildCurrentFilter(), offset, 20, token);
            if (!IsCurrent()) return;
            AppendCatalogPage(result, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (HttpRequestException ex)
        {
            if (!IsCurrent()) return;
            LogCatalogFailure(offset, ex);
            // 预取未命中不是用户翻页失败，滚动到底或主动加载时仍可从同一偏移量继续。
            moreFailed = !prefetch;
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                isLoadingMore = false;
                UpdateCatalogFooter();
            }
        }
    }

    private void AppendCatalogPage(AnimeJsonResult<AnimeCatalogPage> result, CancellationToken token)
    {
        int index = catalogPages.Count;
        catalogPages.Add(result.Value);
        RenderCatalogPages(token);
        if (result.Refresh is not null) _ = RefreshCatalogPageAsync(index, result.Value, result.Refresh, token);
    }

    private async Task RefreshCatalogPageAsync(int index, AnimeCatalogPage snapshot, Task<AnimeCatalogPage> refresh, CancellationToken token)
    {
        bool IsCurrent() => !token.IsCancellationRequested && index < catalogPages.Count && ReferenceEquals(catalogPages[index], snapshot);
        try
        {
            var page = await refresh.WaitAsync(token);
            if (!IsCurrent()) return;
            ApplyCatalogPage(index, page, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (HttpRequestException ex)
        {
            if (!IsCurrent()) return;
            LogCatalogFailure(snapshot.Offset, ex);
            stalePageOffsets.Add(snapshot.Offset);
            UpdateCatalogFooter();
        }
    }

    private static void LogCatalogFailure(int offset, HttpRequestException error)
    {
        // 仅记录分页位置和错误类别，日志不含用户搜索词及网络凭据。
        string reason = error.StatusCode is { } code ? $"HTTP {(int)code}" :
            error.InnerException is OperationCanceledException ? "超时" : error.InnerException?.GetType().Name ?? error.HttpRequestError.ToString();
        AppLogger.Warn($"番剧目录请求失败：偏移 {offset}，{reason}");
    }

    private void ApplyCatalogPage(int index, AnimeCatalogPage page, CancellationToken token)
    {
        var previous = catalogPages[index];
        catalogPages[index] = page;
        stalePageOffsets.Remove(page.Offset);
        if (!page.HasMore || page.NextOffset != previous.NextOffset)
        {
            // 仅在服务端页边界改变时重建后续分页；过滤掉坏条目不会影响其他页。
            catalogPages.RemoveRange(index + 1, catalogPages.Count - index - 1);
            stalePageOffsets.RemoveWhere(offset => offset > page.Offset);
            moreFailed = false;
        }
        RenderCatalogPages(token);
    }

    private async void RetryCachedPagesClick(object sender, RoutedEventArgs e)
    {
        if (catalogCts is null || client is null || displayedFilter is not { } filter || retryingCachedPages) return;
        var token = catalogCts.Token;
        retryingCachedPages = true;
        UpdateCatalogFooter();
        try
        {
            // 按原顺序串行刷新失败的页，不重新下载其余页，也不阻塞加载下一页。
            foreach (int offset in stalePageOffsets.Order().ToArray())
            {
                if (token.IsCancellationRequested) return;
                int index = catalogPages.FindIndex(p => p.Offset == offset);
                if (index < 0) continue;
                var snapshot = catalogPages[index];
                await RefreshCatalogPageAsync(index, snapshot, ReadLatestAsync(offset), token);
                if (stalePageOffsets.Contains(offset)) break;
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                retryingCachedPages = false;
                UpdateCatalogFooter();
            }
        }

        async Task<AnimeCatalogPage> ReadLatestAsync(int offset)
        {
            var result = await client.ReadCatalogPageAsync(filter, offset, 20, token);
            return result.Refresh is null ? result.Value : await result.Refresh.WaitAsync(token);
        }
    }

    private AnimeCatalogFilter BuildCurrentFilter()
    {
        // 搜索关键词时忽略残留筛选条件，避免类似「2025」导致搜不到《葬送的芙莉莲》正片。
        if (searchQuery.Length > 0)
        {
            return new AnimeCatalogFilter(Query: searchQuery, Sort: "match");
        }
        return new AnimeCatalogFilter(
            Query: "",
            Sort: activeSort,
            Region: activeRegion,
            Style: activeStyle,
            Version: activeVersion,
            Year: activeYear);
    }

    private void RenderHomeRoutes()
    {
        // 今日新番放送：最多展示 8 部（2 行 × 4 列）
        var updates = calendarItems.Where(x => x.Weekday == activeWeekday).Take(8);
        homeWideCards.Clear();
        foreach (var item in updates) homeWideCards.Add(ToWideItem(item));
        _ = LoadWideCoversAsync(homeWideCards.ToList(), loadCts?.Token ?? CancellationToken.None);

        // 热门番剧推荐：18 部自适应 3:4 海报墙
        var popular = homeFeaturedItems.Take(18).ToList();
        homePosterCards.Clear();
        foreach (var item in popular) homePosterCards.Add(ToPosterItem(item));
        HomeTotalHint.Text = homePage is { Total: > 0 } ? $"全网索引 {homePage.Total:N0} 部" : "";
        if (homeFailed && !homePending)
        {
            var retry = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("推荐未更新，点击重试"));
            retry.Click += RetryLoadClick;
            HomeTotalHint.Inlines.Clear();
            HomeTotalHint.Inlines.Add(retry);
        }
        _ = LoadPosterCoversAsync(homePosterCards.ToList(), loadCts?.Token ?? CancellationToken.None);
    }

    private void RenderCatalogPages(CancellationToken token)
    {
        // 刷新只替换有变化的槽位；追加页不重置虚拟列表、滚动位置和已加载的封面。
        var changed = new List<AnimePosterCardItem>();
        int i = 0;
        foreach (var item in catalogPages.SelectMany(p => p.Items).DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (i == catalogCards.Count || !ReferenceEquals(catalogCards[i].Subject, item))
            {
                var card = ToPosterItem(item);
                if (i == catalogCards.Count) catalogCards.Add(card);
                else catalogCards[i] = card;
                changed.Add(card);
            }
            i++;
        }
        while (catalogCards.Count > i) catalogCards.RemoveAt(catalogCards.Count - 1);
        catalogTotal = catalogPages[0].Total;
        catalogHasMore = catalogPages[^1].HasMore;
        UpdateCatalogCounts();
        UpdateCatalogFooter();
        _ = LoadPosterCoversAsync(changed, token);
    }

    private void RenderScheduleRoute()
    {
        var dayItems = calendarItems.Where(x => x.Weekday == activeWeekday).ToList();
        scheduleCards.Clear();
        foreach (var item in dayItems) scheduleCards.Add(ToPosterItem(item));
        _ = LoadPosterCoversAsync(scheduleCards.ToList(), loadCts?.Token ?? CancellationToken.None);
    }

    private void RenderFollowRoute()
    {
        var pool = homeFeaturedItems.Concat(calendarItems).DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList();
        var allSummaries = store?.AnimeSettings.FollowedSubjects.Values
            .OrderByDescending(s => s.FollowedAt)
            .ToList() ?? [];

        RenderFollowStatusFilters(allSummaries);

        var filtered = activeFollowFilter == "all"
            ? allSummaries
            : allSummaries.Where(s => string.Equals(AnimeSubjectSummary.NormalizeFollowStatus(s.FollowStatus), activeFollowFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        FollowCountBadge.Text = activeFollowFilter == "all"
            ? $"{allSummaries.Count} 部"
            : $"{filtered.Count} / {allSummaries.Count} 部";

        followCards.Clear();
        foreach (var summary in filtered)
        {
            var subject = pool.FirstOrDefault(x => x.Id == summary.Id) ?? summary.ToSubject();
            followCards.Add(ToPosterItem(subject, showStatusChip: true, summaryOverride: summary));
        }
        FollowEmptyHint.Text = allSummaries.Count == 0
            ? "还没有追番作品，点击海报左上角爱心、首页或放映室的「追番」即可加入。"
            : "当前分组下还没有番剧，点击卡片底部标签即可切换状态。";
        FollowEmptyHint.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _ = LoadPosterCoversAsync(followCards.ToList(), CancellationToken.None);
    }

    private void RenderFollowStatusFilters(IReadOnlyList<AnimeSubjectSummary> allSummaries)
    {
        FollowStatusFilterRow.Children.Clear();
        int cntWatching = allSummaries.Count(s => AnimeSubjectSummary.NormalizeFollowStatus(s.FollowStatus) == "watching");
        int cntWish = allSummaries.Count(s => AnimeSubjectSummary.NormalizeFollowStatus(s.FollowStatus) == "wish");
        int cntDone = allSummaries.Count(s => AnimeSubjectSummary.NormalizeFollowStatus(s.FollowStatus) == "done");

        var chipStyle = (Style)Resources["BiliFilterChip"];
        foreach (var (key, label) in new (string Key, string Label)[]
        {
            ("all", $"全部 {allSummaries.Count}"),
            ("watching", $"在看 {cntWatching}"),
            ("wish", $"想看 {cntWish}"),
            ("done", $"已看完 {cntDone}"),
        })
        {
            string captured = key;
            var btn = new Button
            {
                Content = label,
                Tag = activeFollowFilter == key ? "active" : null,
                Style = chipStyle,
                FontSize = 11.5,
                Padding = new Thickness(9, 3, 9, 3),
                Margin = new Thickness(0, 0, 4, 0),
            };
            AutomationProperties.SetAutomationId(btn, $"AtelierAnimeFollowFilter_{key}");
            btn.Click += (_, _) =>
            {
                activeFollowFilter = captured;
                RenderFollowRoute();
            };
            FollowStatusFilterRow.Children.Add(btn);
        }
    }

    private void RenderHero()
    {
        heroImageVersion++;
        var pool = homeFeaturedItems.Count > 0 ? homeFeaturedItems : calendarItems;
        if (pool.Count == 0) return;
        var heroList = pool.Where(s => !string.IsNullOrWhiteSpace(s.StillUrl) || !string.IsNullOrWhiteSpace(s.PosterUrl)).Take(4).ToList();
        if (heroList.Count == 0) heroList = pool.Take(4).ToList();
        var hero = heroList[heroIndex % heroList.Count];

        HeroTitleText.Text = hero.Title;
        HeroLeadText.Text = string.IsNullOrWhiteSpace(hero.Lead) ? hero.Subtitle : hero.Lead;
        HeroBadgeText.Text = hero.Score >= 8.5 ? $"高分 {hero.Score:0.0}" : "本季热播";
        HeroMetaText.Text = !string.IsNullOrWhiteSpace(hero.Badge) && !hero.Subtitle.Contains(hero.Badge, StringComparison.Ordinal)
            ? $"{hero.Subtitle} · {hero.Badge}"
            : hero.Subtitle;

        string? heroUrl = !string.IsNullOrWhiteSpace(hero.StillUrl) ? hero.StillUrl : hero.PosterUrl;
        var cached = client?.TryGetCachedImage(heroUrl, decodeWidth: 720);
        HeroStillImage.Source = cached;
        HeroStillImage.Visibility = cached is not null ? Visibility.Visible : Visibility.Collapsed;
        HeroStillFallback.Visibility = cached is null ? Visibility.Visible : Visibility.Collapsed;
        HeroStillFallback.Text = hero.Initial;
        if (cached is null && client is not null && !string.IsNullOrWhiteSpace(heroUrl))
        {
            _ = LoadHeroImageAsync(heroUrl, heroImageVersion, loadCts?.Token ?? CancellationToken.None);
        }

        bool followed = store?.IsAnimeFollowed(hero.Id) == true;
        HeroFollowBtn.Tag = followed ? "active" : null;
        HeroFollowBtn.ToolTip = followed ? "已追番 · 点击取消追番" : "点击追番";

        HeroDotsPanel.Children.Clear();
        for (int i = 0; i < heroList.Count; i++)
        {
            int captured = i;
            bool active = (heroIndex % heroList.Count) == i;
            var dot = new Button
            {
                Style = (Style)Application.Current.MainWindow.Resources["BareButton"],
                Margin = new Thickness(0, 0, 6, 0),
                Cursor = Cursors.Hand,
            };
            var pill = new Border
            {
                Width = active ? 32 : 16,
                Height = 5,
                CornerRadius = new CornerRadius(2.5),
            };
            pill.SetResourceReference(Border.BackgroundProperty, active ? "SakuraPink" : "CardSoftBg");
            dot.Content = pill;
            dot.Click += (_, _) =>
            {
                heroIndex = captured;
                RenderHero();
            };
            HeroDotsPanel.Children.Add(dot);
        }
    }

    private async Task LoadHeroImageAsync(string url, int version, CancellationToken token)
    {
        if (client is null) return;
        var bmp = await client.LoadImageAsync(url, token, decodeWidth: 720);
        // 同一作品也可能在刷新后更换剧照，不能仅凭作品编号回写。
        if (bmp is null || token.IsCancellationRequested || version != heroImageVersion) return;
        HeroStillImage.Source = bmp;
        HeroStillImage.Visibility = Visibility.Visible;
        HeroStillFallback.Visibility = Visibility.Collapsed;
    }

    private async Task LoadPosterCoversAsync(IReadOnlyList<AnimePosterCardItem> cards, CancellationToken token)
    {
        if (client is null || cards.Count == 0) return;
        var tasks = cards.Select(async card =>
        {
            if (card.Cover is not null || string.IsNullOrWhiteSpace(card.Subject.PosterUrl)) return;
            var bmp = await client.LoadImageAsync(card.Subject.PosterUrl, token, decodeWidth: 240);
            if (bmp is null || token.IsCancellationRequested) return;
            await Dispatcher.InvokeAsync(() => card.Cover = bmp, DispatcherPriority.Background);
        });
        await Task.WhenAll(tasks);
    }

    private async Task LoadWideCoversAsync(IReadOnlyList<AnimeWideCardItem> cards, CancellationToken token)
    {
        if (client is null || cards.Count == 0) return;
        var tasks = cards.Select(async card =>
        {
            string url = !string.IsNullOrWhiteSpace(card.Subject.StillUrl) ? card.Subject.StillUrl : card.Subject.PosterUrl;
            if (card.Still is not null || string.IsNullOrWhiteSpace(url)) return;
            var bmp = await client.LoadImageAsync(url, token, decodeWidth: 720);
            if (bmp is null || token.IsCancellationRequested) return;
            await Dispatcher.InvokeAsync(() => card.Still = bmp, DispatcherPriority.Background);
        });
        await Task.WhenAll(tasks);
    }

    private void RenderWeekdayStrips()
    {
        HomeWeekdayStrip.Children.Clear();
        ScheduleWeekdayStrip.Children.Clear();
        if (calendarFailed && !calendarPending)
        {
            foreach (var strip in new[] { HomeWeekdayStrip, ScheduleWeekdayStrip })
            {
                var retry = new Button { Content = "重试放送表", Style = (Style)Resources["BiliFilterChip"] };
                retry.Click += RetryLoadClick;
                strip.Children.Add(retry);
            }
        }
        foreach (string day in Weekdays)
        {
            string captured = day;
            bool active = activeWeekday == day;
            foreach (var strip in new[] { HomeWeekdayStrip, ScheduleWeekdayStrip })
            {
                var btn = new Button
                {
                    Content = $"周{day}",
                    Tag = active ? "active" : null,
                    Style = (Style)Resources["BiliFilterChip"],
                    Padding = new Thickness(9, 3, 9, 3),
                    FontSize = 11.5,
                    Margin = new Thickness(3, 0, 0, 0),
                };
                AutomationProperties.SetAutomationId(btn, $"AtelierAnimeDay_{day}");
                btn.Click += (_, _) =>
                {
                    activeWeekday = captured;
                    RenderWeekdayStrips();
                    RenderHomeRoutes();
                    RenderScheduleRoute();
                };
                strip.Children.Add(btn);
            }
        }
    }

    private void RenderFilterBars()
    {
        BuildFilterRow(CatalogSortRow, SortOptions.Select(x => (x.Label, x.Key)).ToList(), activeSort, "Sort", async val =>
        {
            activeSort = val;
            ClearSearchState();
            RenderFilterBars();
            await ReloadCatalogAsync();
        });

        BuildFilterRow(CatalogRegionRow, Regions.Select(x => (x, x)).ToList(), activeRegion, "Region", async val =>
        {
            activeRegion = val;
            ClearSearchState();
            RenderFilterBars();
            await ReloadCatalogAsync();
        });

        BuildFilterRow(CatalogStyleRow, Styles.Select(x => (x, x)).ToList(), activeStyle, "Style", async val =>
        {
            activeStyle = val;
            ClearSearchState();
            RenderFilterBars();
            await ReloadCatalogAsync();
        });

        BuildFilterRow(CatalogVersionRow, Versions.Select(x => (x, x)).ToList(), activeVersion, "Version", async val =>
        {
            activeVersion = val;
            ClearSearchState();
            RenderFilterBars();
            await ReloadCatalogAsync();
        });

        BuildFilterRow(CatalogYearRow, Years.Select(x => (x, x)).ToList(), activeYear, "Year", async val =>
        {
            activeYear = val;
            ClearSearchState();
            RenderFilterBars();
            await ReloadCatalogAsync();
        });
    }

    private void BuildFilterRow(
        Panel host,
        IReadOnlyList<(string Label, string Key)> options,
        string activeKey,
        string groupId,
        Func<string, Task> onSelect)
    {
        host.Children.Clear();
        var chipStyle = (Style)Resources["BiliFilterChip"];
        foreach (var (label, key) in options)
        {
            string captured = key;
            var btn = new Button
            {
                Content = label,
                Tag = string.Equals(activeKey, key, StringComparison.OrdinalIgnoreCase) ? "active" : null,
                Style = chipStyle,
            };
            AutomationProperties.SetAutomationId(btn, $"AnimeFilter_{groupId}_{key}");
            btn.Click += async (_, _) => await onSelect(captured);
            host.Children.Add(btn);
        }
    }

    private void UpdateCatalogCounts()
    {
        CatalogCountText.Text = catalogTotal > catalogCards.Count
            ? $"共 {catalogTotal:N0} 部 · 已展 {catalogCards.Count}"
            : $"{catalogCards.Count} 部";
    }

    private void UpdateCatalogFooter()
    {
        CatalogEmptyHint.Visibility = Visibility.Collapsed;
        RetryCachedPagesBtn.Visibility = stalePageOffsets.Count > 0 && !isLoadingCatalog ? Visibility.Visible : Visibility.Collapsed;
        RetryCachedPagesBtn.IsEnabled = !retryingCachedPages;
        RetryCachedPagesBtn.Content = retryingCachedPages ? "正在更新缓存…" : "部分内容来自缓存 · 点击更新";
        LoadMoreBtn.Content = "加载更多番剧";
        if ((catalogFailed || moreFailed) && !isLoadingCatalog && !isLoadingMore)
        {
            LoadMoreBtn.Content = moreFailed ? "重试加载下一页" : "目录暂不可用，请检查网络或代理后重试";
            LoadMoreBtn.Visibility = Visibility.Visible;
            CatalogEndText.Visibility = Visibility.Collapsed;
            if (catalogCards.Count == 0) CatalogCountText.Text = "网络异常";
            return;
        }
        if (isLoadingCatalog)
        {
            LoadMoreBtn.Visibility = Visibility.Collapsed;
            CatalogEndText.Text = "正在加载番剧目录…";
            CatalogEndText.Visibility = Visibility.Visible;
            return;
        }
        if (isLoadingMore)
        {
            LoadMoreBtn.Visibility = Visibility.Collapsed;
            CatalogEndText.Text = "正在加载更多…";
            CatalogEndText.Visibility = Visibility.Visible;
            return;
        }
        if (catalogHasMore)
        {
            LoadMoreBtn.Visibility = Visibility.Visible;
            CatalogEndText.Visibility = Visibility.Collapsed;
        }
        else if (catalogCards.Count > 0)
        {
            LoadMoreBtn.Visibility = Visibility.Collapsed;
            CatalogEndText.Text = $"已展示全部 {catalogCards.Count} 部";
            CatalogEndText.Visibility = Visibility.Visible;
        }
        else
        {
            CatalogEmptyHint.Visibility = Visibility.Visible;
            LoadMoreBtn.Visibility = Visibility.Collapsed;
            CatalogEndText.Visibility = Visibility.Collapsed;
        }
    }

    private void ClearSearchState()
    {
        bool hadSearch = searchQuery.Length > 0 || pendingSearch.Length > 0;
        searchQuery = "";
        pendingSearch = "";
        searchDebounce.Stop();
        UpdateSearchBanner();
        if (hadSearch) SearchCleared?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateSearchBanner()
    {
        bool hasQuery = searchQuery.Length > 0;
        SearchBanner.Visibility = hasQuery ? Visibility.Visible : Visibility.Collapsed;
        SearchBannerText.Text = hasQuery ? $"搜索「{searchQuery}」的结果（已自动忽略年份/地区限制）" : "";
    }

    private void UpdateResponsiveGridMetrics()
    {
        double avail = BrowseScroll.ViewportWidth > 200 ? BrowseScroll.ViewportWidth - 34 : 1140;
        int cols = avail >= 1420 ? 7 : avail >= 1060 ? 6 : avail >= 860 ? 5 : 4;
        PosterColumns = cols;
        double cardW = Math.Max(120, (avail / cols) - 14);
        PosterCardHeight = Math.Round(cardW * 4.0 / 3.0);
    }

    private void RenderSourcesDrawer()
    {
        SourcesListHost.Children.Clear();
        var sources = store?.AnimeSettings.Sources ?? [];
        SourcesEmptyHint.Visibility = sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var src in sources)
        {
            var captured = src;
            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10),
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardSoftBg");
            card.SetResourceReference(Border.BorderBrushProperty, "Hairline");
            var dock = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var toggle = new Button
            {
                Content = src.Enabled ? "已启用" : "已停用",
                Tag = src.Enabled ? "active" : null,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 0),
            };
            toggle.Click += (_, _) =>
            {
                captured.Enabled = !captured.Enabled;
                store?.SaveAnimeSettings(store.AnimeSettings);
                EmitSourceStatus();
                PlayerView.RefreshSourceList();
                RenderSourcesDrawer();
            };
            var del = new Button
            {
                Content = "移除",
                Style = (Style)Application.Current.MainWindow.Resources["GhostTagChip"],
                Padding = new Thickness(7, 3, 7, 3),
                FontSize = 11,
            };
            del.Click += (_, _) =>
            {
                var prefs = store!.AnimeSettings;
                prefs.Sources.RemoveAll(s => s.Id == captured.Id);
                store.SaveAnimeSettings(prefs);
                EmitSourceStatus();
                PlayerView.RefreshSourceList();
                RenderSourcesDrawer();
            };
            actions.Children.Add(toggle);
            actions.Children.Add(del);
            DockPanel.SetDock(actions, Dock.Right);
            dock.Children.Add(actions);

            var info = new StackPanel { Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new Grid();
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var dotColor = !captured.Enabled || captured.LatencyMs == 0 ? Color.FromRgb(0x94, 0xA3, 0xB8)
                : captured.LatencyMs < 0 ? Color.FromRgb(0xEF, 0x44, 0x44)
                : captured.LatencyMs < 600 ? Color.FromRgb(0x10, 0xB9, 0x81)
                : captured.LatencyMs < 1800 ? Color.FromRgb(0xF5, 0x9E, 0x0B)
                : Color.FromRgb(0xFB, 0x71, 0x85);
            var dot = new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(dotColor),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(dot, 0);
            titleRow.Children.Add(dot);
            var nameText = new TextBlock
            {
                Text = captured.Name,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = captured.Name,
            };
            nameText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
            Grid.SetColumn(nameText, 1);
            titleRow.Children.Add(nameText);
            info.Children.Add(titleRow);

            var meta = new TextBlock
            {
                Text = $"{captured.KindLabel} · {(captured.LatencyMs > 0 ? $"{captured.LatencyMs}ms" : captured.LatencyMs < 0 ? "请求或解析失败" : "待测速")}",
                FontSize = 11,
                Margin = new Thickness(0, 3, 0, 0),
            };
            meta.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            info.Children.Add(meta);
            dock.Children.Add(info);
            card.Child = dock;
            SourcesListHost.Children.Add(card);
        }
    }

    private async Task OpenPlayerAsync(AnimeSubject subject, int ep)
    {
        PlayerView.Visibility = Visibility.Visible;
        UpdateBrowseVisibility();
        ClearUndoIfEnteringPlayer();
        PlayerModeChanged?.Invoke(this, true);
        bool isFollowedNow = store?.IsAnimeFollowed(subject.Id) == true;
        PlayerView.UpdateFollowState(isFollowedNow);
        PlayerFollowStateChanged?.Invoke(this, isFollowedNow);
        SyncPlayerOverlaySuspension();
        await PlayerView.OpenAsync(subject, ep);
    }

    private AnimePosterCardItem ToPosterItem(AnimeSubject s, bool showStatusChip = false, AnimeSubjectSummary? summaryOverride = null)
    {
        var (cornerText, cornerKind) = PickCornerBadge(s);
        string heat = !string.IsNullOrWhiteSpace(s.Badge) ? s.Badge : BangumiCatalogClient.FormatHeatBadge(s.CollectionCount, s.Score, s.TotalEpisodes);
        var rec = store?.GetAnimeProgress(s.Id);
        bool followed = summaryOverride is not null || store?.IsAnimeFollowed(s.Id) == true;
        string status = summaryOverride?.FollowStatus
            ?? (store?.AnimeSettings.FollowedSubjects.TryGetValue(s.Id, out var fs) == true ? fs.FollowStatus : "watching");
        string progressText = rec is not null ? $"看到第 {rec.EpisodeIndex:00} 集" : "";
        double frac = rec is not null ? rec.Fraction : 0;
        string subtitle = showStatusChip && !string.IsNullOrWhiteSpace(progressText)
            ? $"{progressText} / {Math.Max(1, s.TotalEpisodes)} 话"
            : !string.IsNullOrWhiteSpace(s.EpisodeSummary) ? $"{s.EpisodeSummary} · {s.Year}" : s.Subtitle;

        return new AnimePosterCardItem(
            s.Id, s.Title, subtitle, heat, cornerText, cornerKind, s.Initial,
            client?.TryGetCachedImage(s.PosterUrl, decodeWidth: 240), s,
            isFollowed: followed,
            followStatus: status,
            watchProgressText: progressText,
            watchFraction: frac,
            showStatusChip: showStatusChip);
    }

    private AnimeWideCardItem ToWideItem(AnimeSubject s)
    {
        var rec = store?.GetAnimeProgress(s.Id);
        double frac = rec is not null ? rec.Fraction : 0;
        int nextEp = rec is not null ? Math.Clamp(rec.EpisodeIndex, 1, Math.Max(1, s.TotalEpisodes)) : 1;
        string url = !string.IsNullOrWhiteSpace(s.StillUrl) ? s.StillUrl : s.PosterUrl;
        bool followed = store?.IsAnimeFollowed(s.Id) == true;
        return new AnimeWideCardItem(
            s.Id, s.Title, rec is not null ? $"看到第 {rec.EpisodeIndex} 集" : s.Badge,
            s.Score > 0 ? $"{s.Score:0.0} 分" : "",
            frac, s.Initial, client?.TryGetCachedImage(url, decodeWidth: 720), nextEp, s, followed);
    }

    private static (string Text, string Kind) PickCornerBadge(AnimeSubject s)
    {
        if (s.Score >= 8.8) return ($"{s.Score:0.0} 神作", "pink");
        if (string.Equals(s.FormatTag, "剧场版", StringComparison.Ordinal)) return ("剧场版", "amber");
        if (s.Score >= 8.2) return ($"{s.Score:0.0} 高分", "blue");
        if (string.Equals(s.FormatTag, "新番", StringComparison.Ordinal) || s.Year == "2026") return ("新番", "teal");
        return ("", "");
    }

    private void EmitSourceStatus()
    {
        if (store is null) return;
        SourceStatusChanged?.Invoke(this, AnimeSourceEngine.DescribeHealth(store.AnimeSettings.Sources));
    }

    /// <summary>追番计数变化时通知顶栏徽章更新（可选弹簧跳动）。</summary>
    public event EventHandler<(int Count, bool Animate)>? FollowCountChangedWithAnim;

    private void EmitFollowCount(bool animate = false)
    {
        int count = store?.AnimeSettings.FollowedSubjects.Count ?? 0;
        FollowCountChanged?.Invoke(this, count);
        FollowCountChangedWithAnim?.Invoke(this, (count, animate));
    }

    private void ShowStatus(string text, bool busy = false, bool showUndo = false)
    {
        statusTimer.Stop();
        // 放映室画面可见且非加载态、无撤销操作时，优先投递播放器内 OSD，避免顶层悬浮胶囊遮挡 HUD。
        if (IsInPlayer && !HasDrawerOpen && !externalOverlayOpen && !busy && !showUndo && PlayerView.TryShowInPlayerOsd(text))
        {
            AnimeProgressCapsule.Visibility = Visibility.Collapsed;
            return;
        }
        bool placeBottom = IsInPlayer || HasDrawerOpen || showUndo;
        AnimeProgressCapsule.VerticalAlignment = placeBottom ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        AnimeProgressCapsule.Margin = placeBottom ? new Thickness(0, 0, 0, 20) : new Thickness(0, 14, 0, 0);
        AnimeProgressText.Text = text;
        // 首次全屏 Fufu 加载占位已可见时，不再同时弹出顶部小胶囊，避免双 Fufu 重复。
        if (busy && AnimeLoadingOverlay.Visibility == Visibility.Visible)
        {
            AnimeProgressCapsule.Visibility = Visibility.Collapsed;
            return;
        }
        CapsuleFufuSpinner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        AnimeUndoBtn.Visibility = showUndo ? Visibility.Visible : Visibility.Collapsed;
        AnimeProgressCapsule.Visibility = Visibility.Visible;
        AnimeProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (!busy)
        {
            statusTimer.Interval = TimeSpan.FromSeconds(showUndo ? 4.8 : 3.2);
            statusTimer.Start();
        }
    }

    private static string CurrentWeekdayName() => DateTime.Now.DayOfWeek switch
    {
        DayOfWeek.Monday => "一",
        DayOfWeek.Tuesday => "二",
        DayOfWeek.Wednesday => "三",
        DayOfWeek.Thursday => "四",
        DayOfWeek.Friday => "五",
        DayOfWeek.Saturday => "六",
        _ => "日",
    };

    // ================= 真圆角裁切（彻底消除黑边与直角溢出） =================
    private void PosterFrameSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement el && e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            var clip = new RectangleGeometry(new Rect(e.NewSize), 8, 8);
            clip.Freeze();
            el.Clip = clip;
        }
    }

    private void WideFrameSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement el && e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            var clip = new RectangleGeometry(new Rect(0, 0, e.NewSize.Width, e.NewSize.Height + 10), 10, 10);
            clip.Freeze();
            el.Clip = clip;
        }
    }

    private void HeroFrameSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is FrameworkElement el && e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            var clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
            clip.Freeze();
            el.Clip = clip;
        }
    }

    private void BrowseViewportSizeChanged(object sender, SizeChangedEventArgs e) => UpdateResponsiveGridMetrics();

    private void BrowseScrollChanged(object sender, ScrollChangedEventArgs e)
    {
    }

    private async void CatalogScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (IsInPlayer || activeRoute != AnimeRoute.Catalog || catalogFailed || moreFailed || !catalogHasMore || isLoadingMore || isLoadingCatalog) return;
        if (e.ExtentHeight > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - 360)
        {
            await LoadMoreCatalogAsync();
        }
    }

    // ================= 交互事件 =================
    private async void HeroWatchClick(object sender, RoutedEventArgs e)
    {
        var pool = homeFeaturedItems.Count > 0 ? homeFeaturedItems : calendarItems;
        var heroList = pool.Where(s => !string.IsNullOrWhiteSpace(s.StillUrl) || !string.IsNullOrWhiteSpace(s.PosterUrl)).Take(4).ToList();
        if (heroList.Count == 0) heroList = pool.Take(4).ToList();
        if (heroList.Count == 0) return;
        var hero = heroList[heroIndex % heroList.Count];
        int ep = store?.GetAnimeProgress(hero.Id)?.EpisodeIndex ?? 1;
        await OpenPlayerAsync(hero, ep);
    }

    private void HeroFollowClick(object sender, RoutedEventArgs e)
    {
        var pool = homeFeaturedItems.Count > 0 ? homeFeaturedItems : calendarItems;
        var heroList = pool.Where(s => !string.IsNullOrWhiteSpace(s.StillUrl) || !string.IsNullOrWhiteSpace(s.PosterUrl)).Take(4).ToList();
        if (heroList.Count == 0) heroList = pool.Take(4).ToList();
        if (heroList.Count == 0) return;
        var hero = heroList[heroIndex % heroList.Count];
        ToggleFollowSubject(hero, sender as FrameworkElement);
    }

    private void CardFollowClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: AnimePosterCardItem item }) return;
        ToggleFollowSubject(item.Subject, sender as FrameworkElement);
    }

    private void WideFollowClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: AnimeWideCardItem item }) return;
        ToggleFollowSubject(item.Subject, sender as FrameworkElement);
    }

    private void CardStatusCycleClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (store is null || sender is not FrameworkElement { DataContext: AnimePosterCardItem item }) return;
        string nextStatus = AnimeSubjectSummary.NextFollowStatus(item.FollowStatus);
        store.SetAnimeFollowStatus(item.Id, nextStatus);
        SyncFollowStateAcrossCollections(item.Id, isFollowed: true, nextStatus);
        FufuMotion.EmitAt(sender as FrameworkElement, FufuBurstKind.Sparkle);
        RenderFollowRoute();
        ShowStatus($"《{item.Title}》已标为「{AnimeSubjectSummary.FormatFollowStatusLabel(nextStatus)}」");
    }

    private void UndoUnfollowClick(object sender, RoutedEventArgs e)
    {
        if (store is null || lastUnfollowed is not { } restored) return;
        store.RestoreAnimeFollow(restored);
        lastUnfollowed = null;
        AnimeUndoBtn.Visibility = Visibility.Collapsed;
        SyncFollowStateAcrossCollections(restored.Id, isFollowed: true, restored.FollowStatus);
        EmitFollowCount(animate: true);
        RenderHero();
        RenderFollowRoute();
        if (PlayerView.CurrentSubject?.Id == restored.Id)
        {
            PlayerView.UpdateFollowState(true);
            PlayerFollowStateChanged?.Invoke(this, true);
        }
        FufuMotion.EmitAt(sender as FrameworkElement, FufuBurstKind.Follow);
        ShowStatus($"已恢复追番《{restored.Title}》");
    }

    private void ClearUndoIfEnteringPlayer()
    {
        if (AnimeProgressCapsule.Visibility == Visibility.Visible && AnimeUndoBtn.Visibility == Visibility.Collapsed)
        {
            statusTimer.Stop();
            AnimeProgressCapsule.Visibility = Visibility.Collapsed;
        }
    }

    private void ViewAllCatalogClick(object sender, RoutedEventArgs e)
    {
        SetRoute(AnimeRoute.Catalog);
        RouteChanged?.Invoke(this, AnimeRoute.Catalog);
    }

    private void ToggleMoreFiltersClick(object sender, RoutedEventArgs e)
    {
        moreFiltersOpen = !moreFiltersOpen;
        MoreFiltersPanel.Visibility = moreFiltersOpen ? Visibility.Visible : Visibility.Collapsed;
        MoreFiltersBtn.Content = moreFiltersOpen ? "收起筛选 ▴" : "更多筛选 ▾";
        MoreFiltersBtn.Tag = moreFiltersOpen ? "active" : null;
    }

    private async void ClearSearchClick(object sender, RoutedEventArgs e)
    {
        ClearSearchState();
        await ReloadCatalogAsync();
    }

    private async void LoadMoreClick(object sender, RoutedEventArgs e)
    {
        if (catalogFailed) await ReloadCatalogAsync();
        else await LoadMoreCatalogAsync();
    }

    private async void PosterCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AnimePosterCardItem item }) return;
        int ep = store?.GetAnimeProgress(item.Id)?.EpisodeIndex ?? 1;
        await OpenPlayerAsync(item.Subject, ep);
    }

    private async void WideCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AnimeWideCardItem item }) return;
        await OpenPlayerAsync(item.Subject, item.TargetEpisode);
    }

    private async void RetryLoadClick(object sender, RoutedEventArgs e) => await ReloadAllAsync();
    private void OpenSourcesClick(object sender, RoutedEventArgs e) => OpenSourcesDrawer();
    private void CloseSourcesClick(object sender, RoutedEventArgs e)
    {
        SourcesDrawerOverlay.Visibility = Visibility.Collapsed;
        SyncPlayerOverlaySuspension();
    }

    private void DrawerBackdropClick(object sender, MouseButtonEventArgs e)
    {
        SourcesDrawerOverlay.Visibility = Visibility.Collapsed;
        SyncPlayerOverlaySuspension();
    }
    private void StopBubble(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private async void AddRuleSourceClick(object sender, RoutedEventArgs e)
    {
        string url = RuleUrlInput.Text.Trim();
        if (url.Length == 0 || store is null) return;
        ShowStatus("正在识别并订阅规则源…", busy: true);
        try
        {
            var added = await AnimeSourceEngine.SubscribeFromUrlAsync(url, CancellationToken.None);
            var prefs = store.AnimeSettings;
            foreach (var src in added)
            {
                prefs.Sources.RemoveAll(existing => string.Equals(existing.ApiUrl, src.ApiUrl, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.Name, src.Name, StringComparison.OrdinalIgnoreCase));
                prefs.Sources.Add(src);
            }
            store.SaveAnimeSettings(prefs);
            RuleUrlInput.Clear();
            EmitSourceStatus();
            RenderSourcesDrawer();
            PlayerView.RefreshSourceList();
            ShowStatus($"已订阅 {added.Count} 个开源规则源");
        }
        catch (Exception ex)
        {
            ShowStatus("订阅失败：" + ex.Message);
        }
    }

    private async void PingAllSourcesClick(object sender, RoutedEventArgs e)
    {
        if (store is null) return;
        await AnimeSourceEngine.PingAllAsync(store.AnimeSettings.Sources.ToArray(), CancellationToken.None);
        store.SaveAnimeSettings(store.AnimeSettings);
        EmitSourceStatus();
        RenderSourcesDrawer();
        ShowStatus("已完成全源站测速");
    }

    private async void SyncCommunitySourcesClick(object sender, RoutedEventArgs e)
    {
        if (store is null) return;
        ShowStatus("正在同步 Predidit/KazumiRules 开源规则…", busy: true);
        try
        {
            var fetched = await AnimeSourceEngine.SubscribeFromUrlAsync(AnimeSourceEngine.OfficialKazumiIndexUrl, CancellationToken.None);
            var prefs = store.AnimeSettings;
            int added = 0;
            foreach (var src in fetched)
            {
                if (prefs.Sources.Any(existing => string.Equals(existing.Name.Split('（')[0], src.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                prefs.Sources.Add(src);
                added++;
            }
            prefs.DefaultSourcesSeeded = true;
            store.SaveAnimeSettings(prefs);
            EmitSourceStatus();
            RenderSourcesDrawer();
            PlayerView.RefreshSourceList();
            ShowStatus(added > 0 ? $"已新增 {added} 个社区 API 规则源" : "社区活跃 API 规则已是最新");
        }
        catch (Exception ex)
        {
            ShowStatus("同步失败：" + ex.Message);
        }
    }
}
