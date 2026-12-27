using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using PrismShelf.Atelier;

namespace PrismShelf.Features.Anime;

/// <summary>选集格轻量绑定项。</summary>
internal sealed record AnimeEpisodeButtonItem(int Index, string Label, string Title, string? ActiveTag);

/// <summary>
/// 嵌入式在线多源放映室：
/// 播放器前端资产外置至 <c>src/Assets/Player/</c>，WebView2 按需创建并在切离空闲 5 分钟后回收释放内存，
/// 代理流量由 <see cref="AnimeProxyServer"/> 流式防 SSRF 处理，弹幕经 <see cref="DandanPlayClient"/> 拉取。
/// </summary>
public partial class AnimePlayerView : UserControl
{
    private const int MaxAutoFailoverAttempts = 8;
    private const int LoadWatchdogSeconds = 12;
    private static readonly double[] SpeedSteps = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
    private static readonly (string Key, string Label)[] UpscaleModes =
    [
        ("off", "关"),
        ("cas", "锐化 CAS"),
        ("anime_balanced", "动漫·均衡"),
        ("anime_ultra", "动漫·极致"),
    ];

    private WebView2? webView;
    private AtelierStore? store;
    private BangumiCatalogClient? catalog;
    private AnimeSubject? subject;
    private int currentEpisode = 1;
    private IReadOnlyList<AnimeStreamLine> availableLines = [];
    private AnimeStreamLine? activeLine;
    private double currentPosition;
    private double currentDuration;
    private int lastPersistedSecond = -1;
    private bool isPlaying;
    private bool danmakuEnabled = true;
    private double playbackSpeed = 1.0;
    private string upscaleMode = "off";
    private string aspectMode = "contain";
    private int videoWidth;
    private int videoHeight;
    private bool webViewReady;
    private bool webViewFailed;
    private bool disposed;
    private bool isCinemaFullscreen;
    private bool isOverlaySuspended;
    private bool isNoticeVisible;
    private bool isWebPageMode;
    private int autoFailoverCount;
    private int loadGeneration;
    private int dispatchedLoadId;
    private readonly HashSet<string> failedStreamUrls = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource<bool>? shellReadyTcs;
    private CancellationTokenSource? loadCts;
    private CancellationTokenSource? watchdogCts;

    public AnimePlayerView()
    {
        InitializeComponent();
    }

    /// <summary>请求显示 Toast 状态回执。</summary>
    public event EventHandler<string>? StatusMessage;

    /// <summary>成功开始播放某集时通知宿主协同暂停后台原声。</summary>
    public event EventHandler? PlaybackStarted;

    /// <summary>进入放映室且剧集标题更新时通知宿主刷新页眉上下文。</summary>
    public event EventHandler<string>? ContextChanged;

    /// <summary>切换影院全屏模式时通知宿主隐藏/恢复导轨与顶栏。</summary>
    public event EventHandler<bool>? CinemaFullscreenChanged;

    /// <summary>用户在放映室右侧面板点击追番/取消追番时通知外层统一处理与同步。</summary>
    public event EventHandler<FrameworkElement?>? FollowToggleRequested;

    internal bool IsCinemaFullscreen => isCinemaFullscreen;
    internal AnimeSubject? CurrentSubject => subject;

    /// <summary>更新放映室右侧追番按钮的显示态。</summary>
    internal void UpdateFollowState(bool followed)
    {
        SideFollowBtn.Content = followed ? "已追番" : "追番";
        SideFollowBtn.Tag = followed ? "active" : null;
        SideFollowBtn.ToolTip = followed ? "已追番 · 点击取消追番" : "点击追番";
    }

    /// <summary>抽屉或弹窗覆盖放映室时临时隐藏 WebView2 HWND，保留播放实例与缓冲不中断。</summary>
    internal void SetOverlaySuspended(bool suspended, string? hint = null)
    {
        isOverlaySuspended = suspended;
        if (!string.IsNullOrWhiteSpace(hint))
        {
            PlayerSuspendText.Text = hint;
        }
        SyncStageLayerVisibility();
    }

    /// <summary>在播放画面可见时优先投递播放器内 OSD 提示，避免顶层悬浮胶囊遮挡 HUD。</summary>
    internal bool TryShowInPlayerOsd(string text)
    {
        if (!webViewReady || webViewFailed || PlayerWebViewHost.Visibility != Visibility.Visible)
        {
            return false;
        }
        PostPlayerMessage(new { cmd = "toast", text });
        return true;
    }

    /// <summary>切离番剧路由时立即暂停视频并保存观看断点，杜绝后台音轨泄漏。</summary>
    internal void PauseAndSaveForRouteSwitch()
    {
        if (isPlaying && webViewReady && !webViewFailed)
        {
            PostPlayerMessage(new { cmd = "pause" });
            isPlaying = false;
            if (!isWebPageMode) PlayPauseBtn.Content = "播放";
        }
        PersistProgress();
    }

    /// <summary>离开番剧馆空闲超时后销毁 WebView2 进程释放内存，下次进入时自动重建。</summary>
    internal void ReclaimWebViewIfIdle()
    {
        if (webView is null || isPlaying)
        {
            return;
        }
        PersistProgress();
        CancelWatchdog();
        try
        {
            PlayerWebViewHost.Content = null;
            PlayerWebViewHost.Visibility = Visibility.Collapsed;
            webView.Dispose();
        }
        catch (Exception)
        {
        }
        webView = null;
        webViewReady = false;
        webViewFailed = false;
        dispatchedLoadId = 0;
        shellReadyTcs = null;
    }

    private void SyncStageLayerVisibility()
    {
        if (isNoticeVisible)
        {
            PlayerNoticeOverlay.Visibility = Visibility.Visible;
            PlayerSuspendOverlay.Visibility = Visibility.Collapsed;
            PlayerWebViewHost.Visibility = Visibility.Collapsed;
        }
        else if (isOverlaySuspended)
        {
            PlayerNoticeOverlay.Visibility = Visibility.Collapsed;
            PlayerSuspendOverlay.Visibility = Visibility.Visible;
            PlayerWebViewHost.Visibility = Visibility.Collapsed;
        }
        else if (webViewReady && !webViewFailed && activeLine is not null)
        {
            PlayerNoticeOverlay.Visibility = Visibility.Collapsed;
            PlayerSuspendOverlay.Visibility = Visibility.Collapsed;
            PlayerWebViewHost.Visibility = Visibility.Visible;
        }
        else
        {
            PlayerNoticeOverlay.Visibility = Visibility.Visible;
            PlayerSuspendOverlay.Visibility = Visibility.Collapsed;
            PlayerWebViewHost.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateWebModeDockState(bool webMode)
    {
        isWebPageMode = webMode;
        bool enableNative = !webMode;
        string? tip = webMode ? "当前为源站网页播放器，请直接操作画面内控件" : null;
        PlayPauseBtn.IsEnabled = enableNative;
        SkipOpBtn.IsEnabled = enableNative;
        SeekBackBtn.IsEnabled = enableNative;
        SeekForwardBtn.IsEnabled = enableNative;
        UpscaleBtn.IsEnabled = enableNative;
        SnapshotBtn.IsEnabled = enableNative;
        DanmakuToggleBtn.IsEnabled = enableNative;
        SpeedBtn.IsEnabled = enableNative;

        PlayPauseBtn.ToolTip = tip;
        SkipOpBtn.ToolTip = tip;
        SeekBackBtn.ToolTip = tip;
        SeekForwardBtn.ToolTip = tip;
        UpscaleBtn.ToolTip = webMode ? tip : "WebGL2 实时 GPU 超分辨率与锐化";
        SnapshotBtn.ToolTip = webMode ? tip : "保存当前帧无损 PNG 截图 (S)";
        DanmakuToggleBtn.ToolTip = tip;
        SpeedBtn.ToolTip = tip;
        PlayPauseBtn.Content = webMode ? "网页播放中" : isPlaying ? "暂停" : "播放";
    }

    /// <summary>同步主窗口当前晴空 / 星夜外观资源。</summary>
    internal void SyncThemeResources(ResourceDictionary hostResources)
    {
        foreach (string key in new[]
        {
            "CanvasBg", "CanvasDotBrush", "CardBg", "CardSoftBg", "CelBorderBrush", "CelShadowBrush",
            "InkPrimary", "InkSecondary", "InkMuted", "HoverSurface", "InputBg", "DrawerBg",
            "BrandBlue", "BrandInk", "BrandTint", "SakuraPink", "SakuraSoft", "CelYellow", "CelYellowInk",
            "Hairline", "IslandBg", "IslandBorder", "IslandBarBg", "IslandBarFill",
        })
        {
            if (hostResources.Contains(key))
            {
                Resources[key] = hostResources[key];
            }
        }
        UpdateTabChrome(SourcesPanel.Visibility == Visibility.Visible);
    }

    internal void Initialize(AtelierStore atelierStore, BangumiCatalogClient client)
    {
        store = atelierStore;
        catalog = client;
        var prefs = store.AnimeSettings;
        danmakuEnabled = prefs.DanmakuEnabled;
        playbackSpeed = prefs.PlaybackSpeed;
        upscaleMode = prefs.UpscaleMode;
        aspectMode = prefs.AspectMode;
        DanmakuToggleBtn.Content = danmakuEnabled ? "弹幕：开" : "弹幕：关";
        SpeedBtn.Content = $"倍速 {playbackSpeed:0.##}x";
        UpdateUpscaleButton();
        UpdateTabChrome(showSources: true);
    }

    /// <summary>切换或退出影院全屏模式（隐藏右侧选集栏并通知宿主收起导轨/顶栏）。</summary>
    internal void SetCinemaFullscreen(bool enabled)
    {
        if (isCinemaFullscreen == enabled) return;
        isCinemaFullscreen = enabled;
        RightPanelColumn.Width = enabled ? new GridLength(0) : new GridLength(312);
        RightPanelSpacer.Width = enabled ? new GridLength(0) : new GridLength(16);
        RightPanelBorder.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        PlayerRootGrid.Margin = enabled ? new Thickness(0) : new Thickness(18, 14, 18, 16);
        StageBorder.CornerRadius = enabled ? new CornerRadius(0) : new CornerRadius(14);
        StageBorder.BorderThickness = enabled ? new Thickness(0) : new Thickness(1);
        FullscreenBtnText.Text = enabled ? "退出全屏" : "全屏";
        PostPlayerMessage(new { cmd = "fullscreenState", active = enabled });
        CinemaFullscreenChanged?.Invoke(this, enabled);
    }

    /// <summary>打开指定番剧与集数，并发聚合开源多源线路并自动起播最快可用源。</summary>
    internal async Task OpenAsync(AnimeSubject target, int episodeIndex)
    {
        loadCts?.Cancel();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;

        subject = target;
        currentEpisode = Math.Max(1, episodeIndex);
        currentPosition = store?.GetAnimeProgress(target.Id) is { } rec && rec.EpisodeIndex == currentEpisode
            ? rec.PositionSeconds
            : 0;
        currentDuration = 0;
        videoWidth = 0;
        videoHeight = 0;
        lastPersistedSecond = -1;
        failedStreamUrls.Clear();
        CancelWatchdog();
        UpdateQualityBadge();

        HudTitleText.Text = $"{target.Title} · 第 {currentEpisode:00} 集";
        ContextChanged?.Invoke(this, HudTitleText.Text);
        ShowNotice("正在聚合开源播放线路…", "并发检索已启用的 MacCMS 与 Kazumi 规则源", showRetry: false);
        UpdateTabChrome(showSources: true);
        RenderEpisodes(target);

        try
        {
            await EnsureWebViewAsync();
            if (token.IsCancellationRequested) return;

            var sources = store?.AnimeSettings.Sources ?? [];
            availableLines = await AnimeSourceEngine.ResolveEpisodeLinesAsync(target, currentEpisode, sources, token);
            if (token.IsCancellationRequested) return;

            RenderSourceCards();
            PushLinesToShell();
            if (availableLines.Count == 0)
            {
                HudSourceText.Text = "暂无可用线路 ▾";
                ShowNotice("当前未找到可用在线线路", "请点击右上角「源站在线」订阅 MacCMS / Kazumi 规则源，或切换其他番剧。");
                return;
            }

            string? preferred = store?.AnimeSettings.PreferredSourceId;
            autoFailoverCount = 0;
            var picked = availableLines.FirstOrDefault(l => !l.IsWebPage && string.Equals(l.SourceId, preferred, StringComparison.OrdinalIgnoreCase))
                ?? availableLines.FirstOrDefault(l => !l.IsWebPage)
                ?? availableLines[0];
            await SwitchToLineAsync(picked, resumePosition: currentPosition, silent: true);

            if (catalog is not null)
            {
                var prefs = store?.AnimeSettings;
                var danmaku = await catalog.FetchDanmakuAsync(
                    target.Title,
                    currentEpisode,
                    prefs?.DanmakuApiBase,
                    prefs?.DanmakuAppId,
                    prefs?.DanmakuAppSecret,
                    token);
                if (!token.IsCancellationRequested && danmaku.Count > 0)
                {
                    PostPlayerMessage(new
                    {
                        cmd = "danmaku",
                        items = danmaku.Select(d => new { t = d.TimeSeconds, text = d.Text, color = d.ColorHex, mode = d.Mode }),
                    });
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    internal void RefreshSourceList() => RenderSourceCards();

    /// <summary>关闭播放器时退出全屏、保存断点、销毁媒体缓冲并暂停播放。</summary>
    internal void LeavePlayer()
    {
        if (isCinemaFullscreen) SetCinemaFullscreen(false);
        loadCts?.Cancel();
        CancelWatchdog();
        PersistProgress();
        if (webViewReady && !webViewFailed)
        {
            PostPlayerMessage(new { cmd = "stop" });
        }
        isOverlaySuspended = false;
        isNoticeVisible = false;
        PlayerSuspendOverlay.Visibility = Visibility.Collapsed;
        PlayerWebViewHost.Visibility = Visibility.Collapsed;
        isPlaying = false;
        UpdateWebModeDockState(false);
    }

    internal void Shutdown()
    {
        if (disposed) return;
        disposed = true;
        loadCts?.Cancel();
        CancelWatchdog();
        PersistProgress();
        try
        {
            PlayerWebViewHost.Content = null;
            webView?.Dispose();
            webView = null;
        }
        catch (Exception)
        {
        }
    }

    private async Task EnsureWebViewAsync()
    {
        if (webViewReady || webViewFailed || store is null) return;
        try
        {
            string shellDir = Path.Combine(store.GetAnimeCacheDirectory(), "player-shell");
            WritePlayerShellFiles(shellDir);

            string dataDir = store.GetWebView2DataDirectory();
            Directory.CreateDirectory(dataDir);

            if (webView is null)
            {
                webView = new WebView2
                {
                    DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 9, 12, 18),
                };
                webView.NavigationCompleted += (_, _) => OnWebViewShellReady();
                PlayerWebViewHost.Content = webView;
            }

            // WebView2 为 HwndHost，必须在 EnsureCoreWebView2Async 前置可见并完成布局，否则会永久挂起。
            PlayerWebViewHost.Visibility = Visibility.Visible;
            PlayerNoticeOverlay.Visibility = Visibility.Collapsed;
            PlayerWebViewHost.UpdateLayout();

            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDir, options: options);
            Task ensureTask = webView.EnsureCoreWebView2Async(env);
            if (await Task.WhenAny(ensureTask, Task.Delay(10000)) != ensureTask)
            {
                webViewFailed = true;
                PrismShelf.Core.Diagnostics.AppLogger.Error("WebView2 EnsureCoreWebView2Async 超时（10s）");
                ShowNotice("播放内核响应超时", "WebView2 初始化超时，请重试或切换其他番剧。", showRetry: false);
                return;
            }
            await ensureTask;

            var core = webView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            // 安全沙箱：禁止弹出新窗口与顶层离开 player.local。
            core.NewWindowRequested += (_, args) => args.Handled = true;
            core.NavigationStarting += (_, args) =>
            {
                if (!args.Uri.StartsWith(AnimeProxyServer.PlayerOrigin + "/", StringComparison.OrdinalIgnoreCase))
                {
                    args.Cancel = true;
                }
            };

            shellReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.WebMessageReceived += (_, e) => HandleWebMessage(e.WebMessageAsJson);
            core.AddWebResourceRequestedFilter(AnimeProxyServer.PlayerOrigin + "/hls-proxy*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter(AnimeProxyServer.PlayerOrigin + "/media-proxy*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.SetVirtualHostNameToFolderMapping("player.local", shellDir, CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate(AnimeProxyServer.PlayerOrigin + "/player.html");

            var completed = await Task.WhenAny(shellReadyTcs.Task, Task.Delay(6000));
            if (completed != shellReadyTcs.Task || !shellReadyTcs.Task.Result)
            {
                webViewFailed = true;
                PrismShelf.Core.Diagnostics.AppLogger.Error("WebView2 player.local 壳页 ready 信号超时（6s）");
                ShowNotice("播放内核响应超时", "无法加载本地播放壳页（player.local），请稍后重试或切换其他番剧。", showRetry: false);
                return;
            }
            webViewReady = true;
            SyncStageLayerVisibility();
        }
        catch (Exception ex)
        {
            webViewFailed = true;
            PrismShelf.Core.Diagnostics.AppLogger.Error("WebView2 初始化失败", ex);
            ShowNotice("播放内核初始化失败", $"当前环境无法启动 WebView2（{ex.Message}），仍可正常切源管理。", showRetry: false);
        }
    }

    private void OnWebViewShellReady()
    {
        if (!webViewReady || webViewFailed) return;
        PostPlayerMessage(new { cmd = "danmakuToggle", enabled = danmakuEnabled });
        PostPlayerMessage(new { cmd = "speed", value = playbackSpeed });
        PostPlayerMessage(new { cmd = "upscale", mode = upscaleMode });
        PostPlayerMessage(new { cmd = "aspect", mode = aspectMode });
        PushLinesToShell();
        if (activeLine is not null && dispatchedLoadId != loadGeneration)
        {
            DispatchLoadMessage(activeLine, loadGeneration, currentPosition);
            StartLoadWatchdog(loadGeneration, activeLine);
        }
    }

    private void PushLinesToShell()
    {
        if (!webViewReady || webViewFailed) return;
        var list = availableLines.Select((l, idx) => new
        {
            index = idx,
            label = $"{l.SourceName} · {l.LineName}",
            quality = l.QualityLabel,
            latency = l.LatencyMs > 0 ? $"{l.LatencyMs}ms" : "",
            active = activeLine is not null
                && string.Equals(activeLine.SourceId, l.SourceId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(activeLine.LineName, l.LineName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(activeLine.StreamUrl, l.StreamUrl, StringComparison.OrdinalIgnoreCase),
        }).ToList();
        PostPlayerMessage(new { cmd = "lines", items = list });
    }

    private async void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (sender is not CoreWebView2 core) return;
        var deferral = e.GetDeferral();
        try
        {
            await AnimeProxyServer.HandleAsync(core, e, Dispatcher, activeLine?.Headers);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private Task SwitchToLineAsync(AnimeStreamLine line, double resumePosition, bool silent = false)
    {
        activeLine = line;
        currentPosition = resumePosition;
        currentDuration = 0;
        lastPersistedSecond = -1;
        int gen = ++loadGeneration;
        CancelWatchdog();

        string latLabel = line.LatencyMs > 0 ? $" · {line.LatencyMs}ms" : "";
        HudSourceText.Text = $"{line.SourceName} · {line.QualityLabel}{latLabel} ▾";
        HudLatencyDot.Fill = new SolidColorBrush(LatencyColor(line.LatencyMs));
        RenderSourceCards();
        PushLinesToShell();
        PlaybackStarted?.Invoke(this, EventArgs.Empty);

        if (webViewReady && !webViewFailed)
        {
            isNoticeVisible = false;
            SyncStageLayerVisibility();
            DispatchLoadMessage(line, gen, resumePosition);
            StartLoadWatchdog(gen, line);
            isPlaying = false;
            UpdateWebModeDockState(line.IsWebPage);
        }
        if (!silent)
        {
            StatusMessage?.Invoke(this, $"已切换至 {line.SourceName} · {line.LineName}（保留进度 {FormatTime(resumePosition)}）");
        }
        PersistProgress();
        return Task.CompletedTask;
    }

    private void DispatchLoadMessage(AnimeStreamLine line, int gen, double resumePosition)
    {
        dispatchedLoadId = gen;
        PostPlayerMessage(new
        {
            cmd = "load",
            loadId = gen,
            url = line.StreamUrl,
            isWebPage = line.IsWebPage,
            resumeAt = Math.Max(0, resumePosition),
            speed = playbackSpeed,
            danmaku = danmakuEnabled,
            upscale = upscaleMode,
            aspect = aspectMode,
        });
    }

    private void StartLoadWatchdog(int gen, AnimeStreamLine line)
    {
        CancelWatchdog();
        var cts = new CancellationTokenSource();
        watchdogCts = cts;
        _ = RunLoadWatchdogAsync(gen, line, cts.Token);
    }

    private async Task RunLoadWatchdogAsync(int gen, AnimeStreamLine line, CancellationToken token)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(LoadWatchdogSeconds), token);
            if (!token.IsCancellationRequested && gen == loadGeneration && activeLine?.StreamUrl == line.StreamUrl)
            {
                HandleLineFailure(gen, $"缓冲超时 ({LoadWatchdogSeconds}s)");
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void CancelWatchdog()
    {
        try
        {
            watchdogCts?.Cancel();
            watchdogCts?.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
        watchdogCts = null;
    }

    private void HandleWebMessage(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            string evt = root.TryGetProperty("evt", out var eEl) ? eEl.GetString() ?? "" : "";
            int msgLoadId = root.TryGetProperty("loadId", out var idEl) && idEl.TryGetInt32(out int id) ? id : 0;

            if (evt == "ready")
            {
                shellReadyTcs?.TrySetResult(true);
                PostPlayerMessage(new { cmd = "upscale", mode = upscaleMode });
                PostPlayerMessage(new { cmd = "aspect", mode = aspectMode });
                PushLinesToShell();
                if (activeLine is not null && dispatchedLoadId != loadGeneration)
                {
                    DispatchLoadMessage(activeLine, loadGeneration, currentPosition);
                    StartLoadWatchdog(loadGeneration, activeLine);
                }
                return;
            }
            if (evt == "toggleFullscreen") { SetCinemaFullscreen(!isCinemaFullscreen); return; }
            if (evt == "exitFullscreen") { if (isCinemaFullscreen) SetCinemaFullscreen(false); return; }
            if (evt == "nextEpisode") { NextEpisodeClick(this, new RoutedEventArgs()); return; }
            if (evt == "switchLine" && root.TryGetProperty("index", out var liEl) && liEl.TryGetInt32(out int li))
            {
                if (li >= 0 && li < availableLines.Count)
                {
                    var picked = availableLines[li];
                    failedStreamUrls.Remove(picked.StreamUrl);
                    autoFailoverCount = 0;
                    _ = SwitchToLineAsync(picked, resumePosition: currentPosition);
                }
                return;
            }
            if (evt == "upscaleChanged" && root.TryGetProperty("mode", out var umEl))
            {
                ApplyUpscalePreference(umEl.GetString() ?? "off", pushToShell: false);
                return;
            }
            if (evt == "aspectChanged" && root.TryGetProperty("mode", out var amEl))
            {
                aspectMode = amEl.GetString() ?? "contain";
                if (store is not null)
                {
                    var prefs = store.AnimeSettings;
                    prefs.AspectMode = aspectMode;
                    store.SaveAnimeSettings(prefs);
                }
                return;
            }
            if (evt == "speedChanged" && root.TryGetProperty("value", out var spEl) && spEl.TryGetDouble(out double sp))
            {
                playbackSpeed = Math.Clamp(sp, 0.5, 3.0);
                SpeedBtn.Content = $"倍速 {playbackSpeed:0.##}x";
                if (store is not null)
                {
                    var prefs = store.AnimeSettings;
                    prefs.PlaybackSpeed = playbackSpeed;
                    store.SaveAnimeSettings(prefs);
                }
                return;
            }
            if (evt == "danmakuChanged" && root.TryGetProperty("enabled", out var dmEl))
            {
                danmakuEnabled = dmEl.ValueKind == JsonValueKind.True;
                DanmakuToggleBtn.Content = danmakuEnabled ? "弹幕：开" : "弹幕：关";
                if (store is not null)
                {
                    var prefs = store.AnimeSettings;
                    prefs.DanmakuEnabled = danmakuEnabled;
                    store.SaveAnimeSettings(prefs);
                }
                return;
            }
            if (evt == "snapshot") { SaveSnapshotFromMessage(root); return; }
            if (evt == "snapshotFailed")
            {
                string why = root.TryGetProperty("reason", out var rfEl) ? rfEl.GetString() ?? "未知原因" : "未知原因";
                StatusMessage?.Invoke(this, $"截图失败：{why}");
                return;
            }
            if (evt == "meta")
            {
                if (root.TryGetProperty("width", out var wEl) && wEl.TryGetInt32(out int vw)) videoWidth = vw;
                if (root.TryGetProperty("height", out var hEl) && hEl.TryGetInt32(out int vh)) videoHeight = vh;
                UpdateQualityBadge();
                return;
            }

            if (msgLoadId > 0 && msgLoadId != loadGeneration) return;

            switch (evt)
            {
                case "playing":
                    CancelWatchdog();
                    isNoticeVisible = false;
                    SyncStageLayerVisibility();
                    if (root.TryGetProperty("width", out var pwEl) && pwEl.TryGetInt32(out int pw) && pw > 0) videoWidth = pw;
                    if (root.TryGetProperty("height", out var phEl) && phEl.TryGetInt32(out int ph) && ph > 0) videoHeight = ph;
                    UpdateQualityBadge();
                    if (root.TryGetProperty("duration", out var pdEl) && pdEl.TryGetDouble(out double pd) && pd > 0)
                    {
                        bool firstDuration = currentDuration <= 0;
                        currentDuration = pd;
                        if (firstDuration)
                        {
                            PersistProgress();
                            lastPersistedSecond = (int)currentPosition;
                        }
                    }
                    isPlaying = true;
                    if (!isWebPageMode) PlayPauseBtn.Content = "暂停";
                    break;
                case "progress":
                    currentPosition = root.TryGetProperty("time", out var tEl) && tEl.TryGetDouble(out double t) ? t : currentPosition;
                    double prevDur = currentDuration;
                    currentDuration = root.TryGetProperty("duration", out var dEl) && dEl.TryGetDouble(out double d) && d > 0 ? d : currentDuration;
                    isPlaying = root.TryGetProperty("playing", out var pEl) && pEl.ValueKind == JsonValueKind.True;
                    if (!isWebPageMode) PlayPauseBtn.Content = isPlaying ? "暂停" : "播放";
                    if (currentDuration > 0 || currentPosition > 0.1)
                    {
                        CancelWatchdog();
                        isNoticeVisible = false;
                        SyncStageLayerVisibility();
                    }
                    int curSec = (int)currentPosition;
                    if ((prevDur <= 0 && currentDuration > 0) || Math.Abs(curSec - lastPersistedSecond) >= 5)
                    {
                        lastPersistedSecond = curSec;
                        PersistProgress();
                    }
                    break;
                case "ended":
                    CancelWatchdog();
                    PersistProgress();
                    NextEpisodeClick(this, new RoutedEventArgs());
                    break;
                case "error":
                    string reason = root.TryGetProperty("reason", out var rEl) ? rEl.GetString() ?? "未知播放错误" : "未知播放错误";
                    HandleLineFailure(msgLoadId > 0 ? msgLoadId : loadGeneration, reason);
                    break;
            }
        }
        catch (JsonException)
        {
        }
    }

    private void SaveSnapshotFromMessage(JsonElement root)
    {
        if (store is null) return;
        string dataUrl = root.TryGetProperty("dataUrl", out var duEl) ? duEl.GetString() ?? "" : "";
        int comma = dataUrl.IndexOf(',');
        if (comma < 0)
        {
            StatusMessage?.Invoke(this, "截图失败：未获取到有效图像数据");
            return;
        }
        int w = root.TryGetProperty("width", out var wEl) && wEl.TryGetInt32(out int wi) ? wi : 0;
        int h = root.TryGetProperty("height", out var hEl) && hEl.TryGetInt32(out int hi) ? hi : 0;
        double ts = root.TryGetProperty("time", out var tEl) && tEl.TryGetDouble(out double ti) ? ti : currentPosition;
        string upTag = root.TryGetProperty("upscale", out var uEl) ? uEl.GetString() ?? "off" : "off";

        try
        {
            byte[] png = Convert.FromBase64String(dataUrl[(comma + 1)..]);
            string dir = store.GetAnimeSnapshotsDirectory();
            Directory.CreateDirectory(dir);
            string safeTitle = SanitizeName(subject?.Title ?? "番剧");
            string timeTag = $"{Math.Max(0, (int)ts) / 60:00}m{Math.Max(0, (int)ts) % 60:00}s";
            string suffix = upTag != "off" ? $"_{upTag}" : "";
            string fileName = $"{safeTitle}_EP{currentEpisode:00}_{timeTag}{suffix}_{DateTime.Now:yyyyMMdd_HHmmss}.png";
            File.WriteAllBytes(Path.Combine(dir, fileName), png);
            StatusMessage?.Invoke(this, $"已保存高清截图（{w}×{h}）：{fileName}");
            PostPlayerMessage(new { cmd = "toast", text = $"截图已保存 {w}×{h}" });
        }
        catch (Exception ex)
        {
            StatusMessage?.Invoke(this, $"截图保存失败：{ex.Message}");
        }
    }

    private void UpdateQualityBadge()
    {
        string upLabel = UpscaleModes.FirstOrDefault(m => m.Key == upscaleMode).Label ?? "关";
        if (videoWidth > 0 && videoHeight > 0)
        {
            HudQualityText.Text = upscaleMode == "off"
                ? $"{videoWidth}×{videoHeight} · 原画"
                : $"{videoWidth}×{videoHeight} · 超分 {upLabel}";
            HudQualityPill.Visibility = Visibility.Visible;
        }
        else if (upscaleMode != "off")
        {
            HudQualityText.Text = $"超分 {upLabel}";
            HudQualityPill.Visibility = Visibility.Visible;
        }
        else
        {
            HudQualityPill.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateUpscaleButton()
    {
        string label = UpscaleModes.FirstOrDefault(m => m.Key == upscaleMode).Label ?? "关";
        UpscaleBtn.Content = $"超分：{label}";
    }

    private void ApplyUpscalePreference(string mode, bool pushToShell)
    {
        if (!UpscaleModes.Any(m => m.Key == mode)) mode = "off";
        upscaleMode = mode;
        UpdateUpscaleButton();
        UpdateQualityBadge();
        if (pushToShell) PostPlayerMessage(new { cmd = "upscale", mode = upscaleMode });
        if (store is not null)
        {
            var prefs = store.AnimeSettings;
            prefs.UpscaleMode = upscaleMode;
            store.SaveAnimeSettings(prefs);
        }
    }

    private async void HandleLineFailure(int gen, string reason)
    {
        if (disposed || gen != loadGeneration || activeLine is null) return;
        CancelWatchdog();
        failedStreamUrls.Add(activeLine.StreamUrl);

        var next = availableLines.FirstOrDefault(l => !l.IsWebPage && !failedStreamUrls.Contains(l.StreamUrl))
            ?? availableLines.FirstOrDefault(l => !failedStreamUrls.Contains(l.StreamUrl));
        if (autoFailoverCount >= MaxAutoFailoverAttempts || next is null)
        {
            isPlaying = false;
            PlayPauseBtn.Content = "播放";
            ShowNotice("所有可用线路均加载失败", $"最后错误：{reason}。请点击右侧「切换资源」选择其他源站，或点击下方重新加载。", showRetry: true);
            StatusMessage?.Invoke(this, $"当前线路加载失败（{reason}），请在右侧切换其他源站。");
            return;
        }
        autoFailoverCount++;
        StatusMessage?.Invoke(this, $"{activeLine.SourceName} 失败（{reason}），自动切换至 {next.SourceName} · {next.LineName}…");
        await SwitchToLineAsync(next, resumePosition: currentPosition, silent: true);
    }

    private void PostPlayerMessage(object payload)
    {
        if (!webViewReady || webViewFailed || webView is null) return;
        try
        {
            webView.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
        }
        catch (Exception)
        {
        }
    }

    private void RenderEpisodes(AnimeSubject target)
    {
        var items = new List<AnimeEpisodeButtonItem>();
        if (target.Episodes.Count > 0)
        {
            foreach (var ep in target.Episodes)
            {
                items.Add(new AnimeEpisodeButtonItem(ep.Index, ep.Label, ep.Title, ep.Index == currentEpisode && !ep.IsSpecial ? "active" : null));
            }
        }
        else
        {
            int total = Math.Max(1, target.TotalEpisodes);
            for (int i = 1; i <= total; i++)
            {
                items.Add(new AnimeEpisodeButtonItem(i, i.ToString("00"), $"第 {i} 集", i == currentEpisode ? "active" : null));
            }
        }
        EpisodesHintText.Text = $"共 {items.Count} 集 · 当前第 {currentEpisode:00} 集";
        EpisodesGrid.ItemsSource = items;
    }

    private void RenderSourceCards()
    {
        SourceCardsHost.Children.Clear();
        NoSourcesHint.Visibility = availableLines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var group in availableLines.GroupBy(l => l.SourceId, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            bool isActiveSource = activeLine is not null && string.Equals(activeLine.SourceId, first.SourceId, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(11, 10, 11, 10),
                Margin = new Thickness(0, 0, 0, 10),
            };
            card.SetResourceReference(Border.BackgroundProperty, isActiveSource ? "BrandTint" : "CardSoftBg");
            card.SetResourceReference(Border.BorderBrushProperty, isActiveSource ? "BrandBlue" : "Hairline");

            var stack = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var msText = new TextBlock
            {
                Text = first.LatencyMs < 0 ? "超时" : first.LatencyMs == 0 ? "待测速" : $"{first.LatencyMs} ms",
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(LatencyColor(first.LatencyMs)),
            };
            DockPanel.SetDock(msText, Dock.Right);
            head.Children.Add(msText);

            var namePanel = new StackPanel { Orientation = Orientation.Horizontal };
            namePanel.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(LatencyColor(first.LatencyMs)),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var nameText = new TextBlock { Text = first.SourceName, FontSize = 12.5, FontWeight = FontWeights.SemiBold };
            nameText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
            namePanel.Children.Add(nameText);
            head.Children.Add(namePanel);
            stack.Children.Add(head);

            var linesWrap = new WrapPanel();
            foreach (var line in group)
            {
                var captured = line;
                bool lineActive = activeLine is not null &&
                    string.Equals(activeLine.SourceId, line.SourceId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(activeLine.LineName, line.LineName, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(activeLine.StreamUrl, line.StreamUrl, StringComparison.OrdinalIgnoreCase);

                var btn = new Button
                {
                    Content = line.LineName,
                    Tag = lineActive ? "active" : null,
                    Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                    Padding = new Thickness(9, 4, 9, 4),
                    FontSize = 11,
                    Margin = new Thickness(0, 0, 6, 6),
                };
                System.Windows.Automation.AutomationProperties.SetAutomationId(btn, "AtelierAnimeSourceLine");
                btn.Click += async (_, _) =>
                {
                    failedStreamUrls.Remove(captured.StreamUrl);
                    autoFailoverCount = 0;
                    await SwitchToLineAsync(captured, resumePosition: currentPosition);
                };
                linesWrap.Children.Add(btn);
            }
            stack.Children.Add(linesWrap);
            card.Child = stack;
            SourceCardsHost.Children.Add(card);
        }
    }

    private void UpdateTabChrome(bool showSources)
    {
        SourcesPanel.Visibility = showSources ? Visibility.Visible : Visibility.Collapsed;
        EpisodesPanel.Visibility = showSources ? Visibility.Collapsed : Visibility.Visible;
        TabSourcesBorder.SetResourceReference(Border.BackgroundProperty, showSources ? "BrandBlue" : "CardSoftBg");
        TabSourcesText.SetResourceReference(TextBlock.ForegroundProperty, showSources ? "BrandInk" : "InkSecondary");
        TabEpisodesBorder.SetResourceReference(Border.BackgroundProperty, showSources ? "CardSoftBg" : "BrandBlue");
        TabEpisodesText.SetResourceReference(TextBlock.ForegroundProperty, showSources ? "InkSecondary" : "BrandInk");
    }

    private void ShowNotice(string title, string body, bool showRetry = false)
    {
        PlayerNoticeTitle.Text = title;
        PlayerNoticeBody.Text = body;
        PlayerRetryBtn.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
        PlayerLoadingFufu.Visibility = showRetry ? Visibility.Collapsed : Visibility.Visible;
        isNoticeVisible = true;
        SyncStageLayerVisibility();
    }

    private void SideFollowClick(object sender, RoutedEventArgs e) =>
        FollowToggleRequested?.Invoke(this, sender as FrameworkElement);

    private async void RetryCurrentLineClick(object sender, RoutedEventArgs e)
    {
        if (activeLine is null) return;
        failedStreamUrls.Remove(activeLine.StreamUrl);
        autoFailoverCount = 0;
        await SwitchToLineAsync(activeLine, resumePosition: currentPosition, silent: true);
    }

    private void PersistProgress()
    {
        if (store is null || subject is null) return;
        store.SaveAnimeProgress(new AnimeWatchRecord
        {
            SubjectId = subject.Id,
            Title = subject.Title,
            PosterUrl = subject.PosterUrl,
            StillUrl = subject.StillUrl,
            EpisodeIndex = currentEpisode,
            TotalEpisodes = subject.TotalEpisodes,
            PositionSeconds = currentPosition,
            DurationSeconds = currentDuration,
            SourceId = activeLine?.SourceId,
            LineName = activeLine?.LineName,
        });
    }

    private static Color LatencyColor(int ms) =>
        ms < 0 ? Color.FromRgb(0xEF, 0x44, 0x44) :
        ms == 0 ? Color.FromRgb(0x94, 0xA3, 0xB8) :
        ms < 600 ? Color.FromRgb(0x10, 0xB9, 0x81) :
        ms < 1800 ? Color.FromRgb(0xF5, 0x9E, 0x0B) :
        Color.FromRgb(0xFB, 0x71, 0x85);

    private static string FormatTime(double seconds)
    {
        int s = Math.Max(0, (int)Math.Round(seconds));
        return $"{s / 60}:{s % 60:00}";
    }

    private static string SanitizeName(string raw) =>
        string.Concat(raw.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)).Trim();

    private static void WritePlayerShellFiles(string shellDir)
    {
        Directory.CreateDirectory(shellDir);
        foreach (string name in new[] { "hls.min.js", "player.html", "player.css", "player.js" })
        {
            string dest = Path.Combine(shellDir, name);
            var info = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/Player/{name}"));
            if (info?.Stream is null) continue;
            using var fs = File.Create(dest);
            info.Stream.CopyTo(fs);
        }
    }

    private void TabEpisodesClick(object sender, RoutedEventArgs e) => UpdateTabChrome(showSources: false);
    private void TabSourcesClick(object sender, RoutedEventArgs e) => UpdateTabChrome(showSources: true);
    private void OpenSourcesTabClick(object sender, RoutedEventArgs e) => UpdateTabChrome(showSources: true);
    private void PlayPauseClick(object sender, RoutedEventArgs e) => PostPlayerMessage(new { cmd = "toggle" });
    private void SeekBackClick(object sender, RoutedEventArgs e) => PostPlayerMessage(new { cmd = "seek", sec = -10 });
    private void SeekForwardClick(object sender, RoutedEventArgs e) => PostPlayerMessage(new { cmd = "seek", sec = 10 });
    private void SnapshotClick(object sender, RoutedEventArgs e) => PostPlayerMessage(new { cmd = "snapshot" });
    private void ToggleFullscreenClick(object sender, RoutedEventArgs e) => SetCinemaFullscreen(!isCinemaFullscreen);

    private void CycleUpscaleClick(object sender, RoutedEventArgs e)
    {
        int idx = Array.FindIndex(UpscaleModes, m => m.Key == upscaleMode);
        var next = UpscaleModes[(idx + 1) % UpscaleModes.Length];
        ApplyUpscalePreference(next.Key, pushToShell: true);
        StatusMessage?.Invoke(this, $"超分模式：{next.Label}");
    }

    private void SkipOpClick(object sender, RoutedEventArgs e)
    {
        int sec = store?.AnimeSettings.SkipIntroSeconds ?? 85;
        PostPlayerMessage(new { cmd = "skip", sec });
        StatusMessage?.Invoke(this, $"已跳过片头 +{sec}s");
    }

    private void ToggleDanmakuClick(object sender, RoutedEventArgs e)
    {
        danmakuEnabled = !danmakuEnabled;
        DanmakuToggleBtn.Content = danmakuEnabled ? "弹幕：开" : "弹幕：关";
        PostPlayerMessage(new { cmd = "danmakuToggle", enabled = danmakuEnabled });
        if (store is not null)
        {
            var prefs = store.AnimeSettings;
            prefs.DanmakuEnabled = danmakuEnabled;
            store.SaveAnimeSettings(prefs);
        }
    }

    private void CycleSpeedClick(object sender, RoutedEventArgs e)
    {
        int idx = Array.IndexOf(SpeedSteps, playbackSpeed);
        playbackSpeed = SpeedSteps[(idx + 1) % SpeedSteps.Length];
        SpeedBtn.Content = $"倍速 {playbackSpeed:0.##}x";
        PostPlayerMessage(new { cmd = "speed", value = playbackSpeed });
        if (store is not null)
        {
            var prefs = store.AnimeSettings;
            prefs.PlaybackSpeed = playbackSpeed;
            store.SaveAnimeSettings(prefs);
        }
    }

    private async void EpisodeBtnClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AnimeEpisodeButtonItem item } || subject is null) return;
        await OpenAsync(subject, item.Index);
    }

    private async void NextEpisodeClick(object sender, RoutedEventArgs e)
    {
        if (subject is null) return;
        int next = Math.Min(Math.Max(1, subject.TotalEpisodes), currentEpisode + 1);
        if (next != currentEpisode)
        {
            await OpenAsync(subject, next);
        }
    }

    private async void PingSourcesClick(object sender, RoutedEventArgs e)
    {
        if (store is null) return;
        var sources = store.AnimeSettings.Sources;
        await AnimeSourceEngine.PingAllAsync(sources, CancellationToken.None);
        store.SaveAnimeSettings(store.AnimeSettings);
        if (subject is not null)
        {
            availableLines = await AnimeSourceEngine.ResolveEpisodeLinesAsync(subject, currentEpisode, sources, CancellationToken.None);
        }
        RenderSourceCards();
        PushLinesToShell();
        StatusMessage?.Invoke(this, "已完成全源站延迟测速");
    }
}
