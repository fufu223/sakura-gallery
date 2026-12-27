using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using PrismShelf.Atelier;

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
/// 方案 A · 影棚画报橱窗（低信息密度、开源全网目录 + 多源切线播放器）。
/// </summary>
public partial class AnimeShelfView : UserControl
{
    private static readonly string[] Weekdays = ["一", "二", "三", "四", "五", "六", "日"];
    private static readonly string[] Genres = ["全部", "奇幻", "治愈", "校园", "悬疑"];
    private static readonly string[] Years = ["全部", "2025", "2024", "2023"];
    private static readonly string[] Statuses = ["全部", "连载中", "已完结"];

    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    private readonly Dictionary<string, BitmapSource?> imageCache = new(StringComparer.OrdinalIgnoreCase);

    private AtelierStore? store;
    private BangumiCatalogClient? client;
    private AnimeRoute activeRoute = AnimeRoute.Home;
    private IReadOnlyList<AnimeSubject> calendarItems = [];
    private IReadOnlyList<AnimeSubject> catalogItems = [];
    private string activeWeekday = CurrentWeekdayName();
    private string activeGenre = "全部";
    private string activeYear = "全部";
    private string activeStatus = "全部";
    private string searchQuery = "";
    private int heroIndex;
    private bool isLoadedOnce;
    private CancellationTokenSource? loadCts;

    public AnimeShelfView()
    {
        InitializeComponent();
        PlayerView.StatusMessage += (_, msg) => ShowStatus(msg);
        PlayerView.PlaybackStarted += (_, _) => PlaybackStarted?.Invoke(this, EventArgs.Empty);
        PlayerView.ContextChanged += (_, ctx) => PlayerContextChanged?.Invoke(this, ctx);
        statusTimer.Tick += (_, _) =>
        {
            statusTimer.Stop();
            AnimeProgressCapsule.Visibility = Visibility.Collapsed;
        };
    }

    /// <summary>在线规则源数量或状态变化时通知顶栏胶囊更新。</summary>
    public event EventHandler<string>? SourceStatusChanged;

    /// <summary>追番计数变化时通知顶栏徽章更新。</summary>
    public event EventHandler<int>? FollowCountChanged;

    /// <summary>进入或退出在线放映室时通知宿主切换页眉。</summary>
    public event EventHandler<bool>? PlayerModeChanged;

    /// <summary>放映室当前剧集上下文文字变化。</summary>
    public event EventHandler<string>? PlayerContextChanged;

    /// <summary>视频起播时通知宿主窗口自动暂停后台原声。</summary>
    public event EventHandler? PlaybackStarted;

    internal bool IsInPlayer => PlayerView.Visibility == Visibility.Visible;
    internal bool HasDrawerOpen => SourcesDrawerOverlay.Visibility == Visibility.Visible;

    internal void Initialize(AtelierStore atelierStore)
    {
        store = atelierStore;
        // 首次使用且未处于离线测试模式时，自动预置实测可用的开源规则源。
        var prefs = store.AnimeSettings;
        if (!prefs.DefaultSourcesSeeded &&
            prefs.Sources.Count == 0 &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_API_BASE")))
        {
            prefs.Sources.AddRange(AnimeSourceEngine.CreateDefaultOpenSources());
            prefs.DefaultSourcesSeeded = true;
            store.SaveAnimeSettings(prefs);
        }
        else if (prefs.Sources.FirstOrDefault(s =>
                     string.Equals(s.Id, "maccms-lzizy", StringComparison.OrdinalIgnoreCase) &&
                     s.ApiUrl.Contains("lzizy.net", StringComparison.OrdinalIgnoreCase)) is { } legacyLzizy)
        {
            // 温和迁移：原预置 lzizy.net 直链实测返回 404，自动升级为实测可用的豪华资源 MacCMS。
            legacyLzizy.Id = "maccms-hhzy";
            legacyLzizy.Name = "豪华资源（MacCMS）";
            legacyLzizy.ApiUrl = "https://hhzyapi.com/api.php/provide/vod/";
            legacyLzizy.LatencyMs = 0;
            store.SaveAnimeSettings(prefs);
        }
        client = new BangumiCatalogClient(store.GetAnimeCacheDirectory());
        PlayerView.Initialize(store, client);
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

    /// <summary>首次进入番剧路由时惰性拉取 Bangumi 开放目录与放送表。</summary>
    internal async Task EnsureLoadedAsync()
    {
        if (isLoadedOnce || client is null) return;
        isLoadedOnce = true;
        await ReloadCatalogAsync();
    }

    /// <summary>切换浏览子路由（自动退出放映室）。</summary>
    internal void SetRoute(AnimeRoute route)
    {
        if (IsInPlayer) ExitPlayer();
        activeRoute = route;
        HomeRoutePanel.Visibility = route == AnimeRoute.Home ? Visibility.Visible : Visibility.Collapsed;
        CatalogRoutePanel.Visibility = route == AnimeRoute.Catalog ? Visibility.Visible : Visibility.Collapsed;
        ScheduleRoutePanel.Visibility = route == AnimeRoute.Schedule ? Visibility.Visible : Visibility.Collapsed;
        FollowRoutePanel.Visibility = route == AnimeRoute.Follow ? Visibility.Visible : Visibility.Collapsed;
        BrowseScroll.ScrollToVerticalOffset(0);
        RenderAll();
    }

    /// <summary>实时响应顶栏全网搜索关键词。</summary>
    internal async void ApplySearch(string query)
    {
        searchQuery = query?.Trim() ?? "";
        if (searchQuery.Length >= 2 && client is not null)
        {
            try
            {
                var remote = await client.SearchCatalogAsync(searchQuery, activeGenre, activeYear, activeStatus, 20, CancellationToken.None);
                if (remote.Count > 0)
                {
                    catalogItems = remote;
                    _ = PrefetchImagesAsync(remote.Take(12));
                }
            }
            catch (OperationCanceledException)
            {
            }
        }
        RenderAll();
    }

    internal void OpenSourcesDrawer()
    {
        RenderSourcesDrawer();
        SourcesDrawerOverlay.Visibility = Visibility.Visible;
    }

    internal void ExitPlayer()
    {
        PlayerView.LeavePlayer();
        PlayerView.Visibility = Visibility.Collapsed;
        BrowseScroll.Visibility = Visibility.Visible;
        PlayerModeChanged?.Invoke(this, false);
        RenderAll();
    }

    internal bool HandleEscape()
    {
        if (SourcesDrawerOverlay.Visibility == Visibility.Visible)
        {
            SourcesDrawerOverlay.Visibility = Visibility.Collapsed;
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
        var pool = calendarItems.Count > 0 ? calendarItems : catalogItems;
        if (pool.Count == 0) return;
        var pick = pool[(heroIndex + 1) % pool.Count];
        heroIndex = (heroIndex + 1) % pool.Count;
        await OpenPlayerAsync(pick, 1);
    }

    internal void Shutdown()
    {
        loadCts?.Cancel();
        PlayerView.Shutdown();
    }

    private async Task ReloadCatalogAsync()
    {
        if (client is null) return;
        loadCts?.Cancel();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;

        ShowStatus("正在加载 Bangumi 开放番剧目录…", busy: true);
        try
        {
            var calTask = client.GetCalendarAsync(token);
            var catTask = client.SearchCatalogAsync("", null, null, null, 24, token);
            await Task.WhenAll(calTask, catTask);
            if (token.IsCancellationRequested) return;

            calendarItems = await calTask;
            catalogItems = (await catTask).Count > 0 ? await catTask : calendarItems;
            if (calendarItems.Count > 0 && !calendarItems.Any(x => x.Weekday == activeWeekday))
            {
                activeWeekday = calendarItems[0].Weekday;
            }

            AnimeProgressCapsule.Visibility = Visibility.Collapsed;
            RenderAll();
            _ = PrefetchImagesAsync(calendarItems.Concat(catalogItems).DistinctBy(x => x.Id).Take(16));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task PrefetchImagesAsync(IEnumerable<AnimeSubject> subjects)
    {
        if (client is null) return;
        bool updated = false;
        foreach (var s in subjects)
        {
            if (!string.IsNullOrWhiteSpace(s.PosterUrl) && !imageCache.ContainsKey(s.PosterUrl))
            {
                imageCache[s.PosterUrl] = await client.LoadImageAsync(s.PosterUrl, CancellationToken.None);
                updated = true;
            }
            if (!string.IsNullOrWhiteSpace(s.StillUrl) && s.StillUrl != s.PosterUrl && !imageCache.ContainsKey(s.StillUrl))
            {
                imageCache[s.StillUrl] = await client.LoadImageAsync(s.StillUrl, CancellationToken.None);
                updated = true;
            }
        }
        if (updated) RenderAll();
    }

    private void RenderAll()
    {
        var allPool = CombinedPool();
        bool empty = allPool.Count == 0 && activeRoute != AnimeRoute.Follow;
        AnimeEmptyState.Visibility = empty && !IsInPlayer ? Visibility.Visible : Visibility.Collapsed;
        BrowseScroll.Visibility = !empty && !IsInPlayer ? Visibility.Visible : Visibility.Collapsed;

        EmitSourceStatus();
        EmitFollowCount();

        if (allPool.Count == 0 && activeRoute != AnimeRoute.Follow) return;

        RenderHero(allPool);
        RenderWeekdayStrips();
        RenderFilterChips();

        var dayItems = calendarItems.Where(x => x.Weekday == activeWeekday).ToList();
        var updates = (dayItems.Count >= 2 ? dayItems : allPool).Take(4).ToList();
        HomeUpdatesGrid.ItemsSource = updates.Select(ToWideItem).ToList();

        var homePosters = FilterSubjects(allPool).Take(5).ToList();
        HomePosterGrid.ItemsSource = homePosters.Select(ToPosterItem).ToList();

        var catalogList = FilterSubjects(catalogItems.Count > 0 ? catalogItems : allPool);
        CatalogCountText.Text = $"{catalogList.Count} 部";
        CatalogPosterGrid.ItemsSource = catalogList.Select(ToPosterItem).ToList();

        var schedList = dayItems.Count > 0 ? dayItems : allPool.Take(8).ToList();
        SchedulePosterGrid.ItemsSource = schedList.Select(ToPosterItem).ToList();

        var followed = store?.AnimeSettings.FollowedSubjects.Values
            .Select(s => allPool.FirstOrDefault(x => x.Id == s.Id) ?? s.ToSubject())
            .ToList() ?? [];
        FollowCountBadge.Text = $"{followed.Count} 部";
        FollowPosterGrid.ItemsSource = followed.Select(ToPosterItem).ToList();
        FollowEmptyHint.Visibility = followed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RenderHero(IReadOnlyList<AnimeSubject> pool)
    {
        if (pool.Count == 0) return;
        var heroList = pool.Take(3).ToList();
        var hero = heroList[heroIndex % heroList.Count];

        HeroTitleText.Text = hero.Title;
        HeroLeadText.Text = string.IsNullOrWhiteSpace(hero.Lead) ? hero.Subtitle : hero.Lead;
        var still = LookupImage(hero.StillUrl) ?? LookupImage(hero.PosterUrl);
        HeroStillImage.Source = still;
        HeroStillImage.Visibility = still is not null ? Visibility.Visible : Visibility.Collapsed;
        HeroStillFallback.Visibility = still is null ? Visibility.Visible : Visibility.Collapsed;
        HeroStillFallback.Text = hero.Initial;

        bool followed = store?.IsAnimeFollowed(hero.Id) == true;
        HeroFollowBtn.Content = followed ? "已追番" : "追番";
        HeroFollowBtn.Tag = followed ? "active" : null;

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
                Width = active ? 38 : 22,
                Height = 6,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1.5),
            };
            pill.SetResourceReference(Border.BackgroundProperty, active ? "BrandBlue" : "CardSoftBg");
            pill.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
            dot.Content = pill;
            dot.Click += (_, _) =>
            {
                heroIndex = captured;
                RenderHero(pool);
            };
            HeroDotsPanel.Children.Add(dot);
        }
    }

    private void RenderWeekdayStrips()
    {
        HomeWeekdayStrip.Children.Clear();
        ScheduleWeekdayStrip.Children.Clear();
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
                    Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                    Padding = new Thickness(9, 3, 9, 3),
                    FontSize = 11.5,
                    Margin = new Thickness(5, 0, 0, 0),
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(btn, $"AtelierAnimeDay_{day}");
                btn.Click += (_, _) =>
                {
                    activeWeekday = captured;
                    RenderAll();
                };
                strip.Children.Add(btn);
            }
        }
    }

    private void RenderFilterChips()
    {
        BuildChipGroup(HomeGenreStrip, Genres, activeGenre, v => activeGenre = v, new Thickness(5, 0, 0, 0));
        BuildChipGroup(CatalogGenreWrap, Genres, activeGenre, v => activeGenre = v, new Thickness(0, 0, 6, 6));
        BuildChipGroup(CatalogYearWrap, Years, activeYear, v => activeYear = v, new Thickness(0, 0, 6, 6));
        BuildChipGroup(CatalogStatusWrap, Statuses, activeStatus, v => activeStatus = v, new Thickness(0, 0, 6, 6));
    }

    private void BuildChipGroup(Panel host, string[] values, string current, Action<string> onPick, Thickness margin)
    {
        host.Children.Clear();
        foreach (string val in values)
        {
            string captured = val;
            var btn = new Button
            {
                Content = val,
                Tag = string.Equals(current, val, StringComparison.OrdinalIgnoreCase) ? "active" : null,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 11.5,
                Margin = margin,
            };
            btn.Click += (_, _) =>
            {
                onPick(captured);
                RenderAll();
            };
            host.Children.Add(btn);
        }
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
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10),
            };
            card.SetResourceReference(Border.BackgroundProperty, "CardSoftBg");
            card.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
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
                RenderSourcesDrawer();
            };
            actions.Children.Add(toggle);
            actions.Children.Add(del);
            DockPanel.SetDock(actions, Dock.Right);
            dock.Children.Add(actions);

            var info = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
            titleRow.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(captured.Enabled && captured.LatencyMs < 150 ? Color.FromRgb(0x10, 0xB9, 0x81) : Color.FromRgb(0x94, 0xA3, 0xB8)),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var nameText = new TextBlock { Text = captured.Name, FontSize = 12.5, FontWeight = FontWeights.Bold };
            nameText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
            titleRow.Children.Add(nameText);
            info.Children.Add(titleRow);

            var meta = new TextBlock
            {
                Text = $"{captured.KindLabel} · {(captured.LatencyMs > 0 && captured.LatencyMs < 999 ? $"{captured.LatencyMs}ms" : "待测速")}",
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
        if (client is not null && subject.Episodes.Count == 0)
        {
            var eps = await client.GetEpisodesAsync(subject.Id, CancellationToken.None);
            if (eps.Count > 0) subject = subject with { Episodes = eps };
        }
        BrowseScroll.Visibility = Visibility.Collapsed;
        AnimeEmptyState.Visibility = Visibility.Collapsed;
        PlayerView.Visibility = Visibility.Visible;
        PlayerModeChanged?.Invoke(this, true);
        await PlayerView.OpenAsync(subject, ep);
    }

    private IReadOnlyList<AnimeSubject> CombinedPool() =>
        calendarItems.Concat(catalogItems).DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ToList();

    private List<AnimeSubject> FilterSubjects(IReadOnlyList<AnimeSubject> source) =>
        source
            .Where(s => activeGenre == "全部" || string.Equals(s.Genre, activeGenre, StringComparison.OrdinalIgnoreCase))
            .Where(s => activeYear == "全部" || string.Equals(s.Year, activeYear, StringComparison.OrdinalIgnoreCase))
            .Where(s => activeStatus == "全部" || string.Equals(s.Status, activeStatus, StringComparison.OrdinalIgnoreCase))
            .Where(s => searchQuery.Length == 0 ||
                s.Title.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
                s.Subtitle.Contains(searchQuery, StringComparison.OrdinalIgnoreCase))
            .ToList();

    private BitmapSource? LookupImage(string? url) =>
        !string.IsNullOrWhiteSpace(url) && imageCache.TryGetValue(url, out var bmp) ? bmp : null;

    private AnimePosterCardItem ToPosterItem(AnimeSubject s) =>
        new(s.Id, s.Title, s.Subtitle, s.Badge, s.Initial, LookupImage(s.PosterUrl), s);

    private AnimeWideCardItem ToWideItem(AnimeSubject s)
    {
        var rec = store?.GetAnimeProgress(s.Id);
        double frac = rec is not null ? rec.Fraction : 0;
        int nextEp = rec is not null ? Math.Clamp(rec.EpisodeIndex, 1, Math.Max(1, s.TotalEpisodes)) : 1;
        return new(s.Id, s.Title, rec is not null ? $"看到第 {rec.EpisodeIndex} 集" : s.Badge, frac, s.Initial,
            LookupImage(s.StillUrl) ?? LookupImage(s.PosterUrl), nextEp, s);
    }

    private void EmitSourceStatus()
    {
        int online = store?.AnimeSettings.Sources.Count(s => s.Enabled) ?? 0;
        SourceStatusChanged?.Invoke(this, online > 0 ? $"{online} 源站在线" : "未接源站");
    }

    private void EmitFollowCount() =>
        FollowCountChanged?.Invoke(this, store?.AnimeSettings.FollowedSubjects.Count ?? 0);

    private void ShowStatus(string text, bool busy = false)
    {
        statusTimer.Stop();
        AnimeProgressText.Text = text;
        AnimeProgressCapsule.Visibility = Visibility.Visible;
        AnimeProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (!busy) statusTimer.Start();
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

    // ================= 交互事件 =================
    private async void HeroWatchClick(object sender, RoutedEventArgs e)
    {
        var pool = CombinedPool();
        if (pool.Count == 0) return;
        var hero = pool[heroIndex % Math.Min(3, pool.Count)];
        int ep = store?.GetAnimeProgress(hero.Id)?.EpisodeIndex ?? 1;
        await OpenPlayerAsync(hero, ep);
    }

    private void HeroFollowClick(object sender, RoutedEventArgs e)
    {
        var pool = CombinedPool();
        if (pool.Count == 0 || store is null) return;
        var hero = pool[heroIndex % Math.Min(3, pool.Count)];
        bool now = store.ToggleAnimeFollow(hero);
        ShowStatus(now ? $"已追番《{hero.Title}》" : "已取消追番");
        RenderAll();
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

    private async void RetryLoadClick(object sender, RoutedEventArgs e) => await ReloadCatalogAsync();
    private void OpenSourcesClick(object sender, RoutedEventArgs e) => OpenSourcesDrawer();
    private void CloseSourcesClick(object sender, RoutedEventArgs e) => SourcesDrawerOverlay.Visibility = Visibility.Collapsed;
    private void DrawerBackdropClick(object sender, MouseButtonEventArgs e) => SourcesDrawerOverlay.Visibility = Visibility.Collapsed;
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
        await AnimeSourceEngine.PingAllAsync(store.AnimeSettings.Sources, CancellationToken.None);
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
