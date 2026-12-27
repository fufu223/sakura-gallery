using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using PrismShelf.Atelier;

namespace PrismShelf.Features.Anime;

/// <summary>选集格轻量绑定项。</summary>
internal sealed record AnimeEpisodeButtonItem(int Index, string Label, string Title, string? ActiveTag);

/// <summary>
/// 新一代嵌入式在线多源放映室（对标 B 站 / 动漫共和国体验）。
/// 基于微软官方 WebView2 + 离线 <c>hls.min.js</c> + 自定义浮动控制引擎 + GPU WebGL2 超分辨率着色器，
/// 支持同源 HLS/MP4 CORS 代理、±10s/±5s 快进快退、长按 → 2× 倍速、无损高清截图、分辨率切换、画面比例、弹幕设置与影院全屏。
/// </summary>
public partial class AnimePlayerView : UserControl
{
    private const int MaxAutoFailoverAttempts = 8;
    private const int LoadWatchdogSeconds = 12;
    private const string HlsProxyPrefix = "https://player.local/hls-proxy?url=";
    private const string MediaProxyPrefix = "https://player.local/media-proxy?url=";
    private static readonly double[] SpeedSteps = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];
    private static readonly (string Key, string Label)[] UpscaleModes =
    [
        ("off", "关"),
        ("cas", "锐化 CAS"),
        ("anime_balanced", "动漫·均衡"),
        ("anime_ultra", "动漫·极致"),
    ];

    private static readonly HttpClient ProxyHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = true,
    })
    {
        Timeout = TimeSpan.FromSeconds(18),
    };

    static AnimePlayerView()
    {
        ProxyHttp.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
    }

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
        PlayerWebView.NavigationCompleted += (_, _) => OnWebViewShellReady();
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
        if (!webViewReady || webViewFailed || PlayerWebView.Visibility != Visibility.Visible)
        {
            return false;
        }
        PostPlayerMessage(new { cmd = "toast", text });
        return true;
    }

    private void SyncStageLayerVisibility()
    {
        if (isNoticeVisible)
        {
            PlayerNoticeOverlay.Visibility = Visibility.Visible;
            PlayerSuspendOverlay.Visibility = Visibility.Collapsed;
            PlayerWebView.Visibility = Visibility.Collapsed;
        }
        else if (isOverlaySuspended)
        {
            PlayerNoticeOverlay.Visibility = Visibility.Collapsed;
            PlayerSuspendOverlay.Visibility = Visibility.Visible;
            PlayerWebView.Visibility = Visibility.Collapsed;
        }
        else if (webViewReady && !webViewFailed && activeLine is not null)
        {
            PlayerNoticeOverlay.Visibility = Visibility.Collapsed;
            PlayerSuspendOverlay.Visibility = Visibility.Collapsed;
            PlayerWebView.Visibility = Visibility.Visible;
        }
        else
        {
            PlayerNoticeOverlay.Visibility = Visibility.Visible;
            PlayerSuspendOverlay.Visibility = Visibility.Collapsed;
            PlayerWebView.Visibility = Visibility.Collapsed;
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

        if (webMode)
        {
            PlayPauseBtn.Content = "网页播放中";
        }
        else
        {
            PlayPauseBtn.Content = isPlaying ? "暂停" : "播放";
        }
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
                var danmaku = await catalog.FetchDanmakuAsync(target.Title, currentEpisode, token);
                if (!token.IsCancellationRequested && danmaku.Count > 0)
                {
                    PostPlayerMessage(new { cmd = "danmaku", items = danmaku.Select(d => new { t = d.TimeSeconds, text = d.Text, color = d.ColorHex }) });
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
        PlayerWebView.Visibility = Visibility.Collapsed;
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
            PlayerWebView.Dispose();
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
            var options = new CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required");
            var env = await CoreWebView2Environment.CreateAsync(userDataFolder: dataDir, options: options);
            await PlayerWebView.EnsureCoreWebView2Async(env);

            var core = PlayerWebView.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            shellReadyTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            core.WebMessageReceived += (_, e) => HandleWebMessage(e.WebMessageAsJson);
            core.AddWebResourceRequestedFilter("https://player.local/hls-proxy*", CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter("https://player.local/media-proxy*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += OnWebResourceRequested;
            core.SetVirtualHostNameToFolderMapping("player.local", shellDir, CoreWebView2HostResourceAccessKind.Allow);
            core.Navigate("https://player.local/player.html");

            var completed = await Task.WhenAny(shellReadyTcs.Task, Task.Delay(6000));
            if (completed != shellReadyTcs.Task || !shellReadyTcs.Task.Result)
            {
                webViewFailed = true;
                ShowNotice("播放内核响应超时", "无法加载本地播放壳页（player.local），请稍后重试或切换其他番剧。", showRetry: false);
                return;
            }
            webViewReady = true;
        }
        catch (Exception ex)
        {
            webViewFailed = true;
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
        string requestUri = e.Request.Uri;
        bool isHlsProxy = requestUri.StartsWith("https://player.local/hls-proxy", StringComparison.OrdinalIgnoreCase);
        bool isMediaProxy = requestUri.StartsWith("https://player.local/media-proxy", StringComparison.OrdinalIgnoreCase);
        if (!isHlsProxy && !isMediaProxy) return;

        var deferral = e.GetDeferral();
        try
        {
            var targetUrl = ExtractProxyTargetUrl(requestUri);
            if (targetUrl is null)
            {
                await RespondAsync(core, e, new MemoryStream(Encoding.UTF8.GetBytes("Invalid proxy url")), 400, "Bad Request",
                    "Content-Type: text/plain\r\nAccess-Control-Allow-Origin: *");
                return;
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, targetUrl);
            if (isMediaProxy)
            {
                try
                {
                    if (e.Request.Headers.Contains("Range"))
                    {
                        string rangeVal = e.Request.Headers.GetHeader("Range");
                        if (!string.IsNullOrWhiteSpace(rangeVal))
                        {
                            req.Headers.TryAddWithoutValidation("Range", rangeVal);
                        }
                    }
                }
                catch (Exception)
                {
                }
            }

            using var resp = await ProxyHttp.SendAsync(req, isMediaProxy ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead).ConfigureAwait(false);
            string contentType = resp.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

            if (isMediaProxy)
            {
                byte[] mediaBytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                var headerLines = new List<string>
                {
                    $"Content-Type: {contentType}",
                    "Access-Control-Allow-Origin: *",
                    "Access-Control-Expose-Headers: Content-Range, Content-Length, Accept-Ranges",
                    "Accept-Ranges: bytes",
                    $"Content-Length: {mediaBytes.Length}",
                };
                if (resp.Content.Headers.ContentRange is { } cr)
                {
                    headerLines.Add($"Content-Range: {cr}");
                }
                await RespondAsync(core, e, new MemoryStream(mediaBytes, writable: false), (int)resp.StatusCode,
                    string.IsNullOrWhiteSpace(resp.ReasonPhrase) ? "OK" : resp.ReasonPhrase,
                    string.Join("\r\n", headerLines));
                return;
            }

            byte[] rawBytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            bool isM3u8 = targetUrl.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
                || contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase)
                || (rawBytes.Length >= 7 && Encoding.ASCII.GetString(rawBytes, 0, 7) == "#EXTM3U");

            Stream bodyStream;
            if (resp.IsSuccessStatusCode && isM3u8)
            {
                string rewritten = RewriteM3u8Playlist(Encoding.UTF8.GetString(rawBytes), resp.RequestMessage?.RequestUri ?? targetUrl);
                bodyStream = new MemoryStream(Encoding.UTF8.GetBytes(rewritten), writable: false);
                contentType = "application/vnd.apple.mpegurl; charset=utf-8";
            }
            else
            {
                bodyStream = new MemoryStream(rawBytes, writable: false);
            }

            string headers = $"Content-Type: {contentType}\r\nAccess-Control-Allow-Origin: *\r\nCache-Control: no-cache";
            await RespondAsync(core, e, bodyStream, (int)resp.StatusCode,
                string.IsNullOrWhiteSpace(resp.ReasonPhrase) ? "OK" : resp.ReasonPhrase, headers);
        }
        catch (Exception ex)
        {
            await RespondAsync(core, e, new MemoryStream(Encoding.UTF8.GetBytes(ex.Message), writable: false),
                502, "Bad Gateway", "Content-Type: text/plain\r\nAccess-Control-Allow-Origin: *");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private Task RespondAsync(CoreWebView2 core, CoreWebView2WebResourceRequestedEventArgs e, Stream stream, int statusCode, string reason, string headers) =>
        Dispatcher.InvokeAsync(() =>
        {
            try
            {
                e.Response = core.Environment.CreateWebResourceResponse(stream, statusCode, reason, headers);
            }
            catch (Exception)
            {
                stream.Dispose();
            }
        }).Task;

    private static Uri? ExtractProxyTargetUrl(string requestUri)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var parsed)) return null;
        string query = parsed.Query.TrimStart('?');
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            if (!string.Equals(pair[..eq], "url", StringComparison.OrdinalIgnoreCase)) continue;
            string val = Uri.UnescapeDataString(pair[(eq + 1)..]);
            if (Uri.TryCreate(val, UriKind.Absolute, out var target) && target.Scheme is ("http" or "https"))
            {
                return target;
            }
        }
        return null;
    }

    private static string RewriteM3u8Playlist(string playlist, Uri baseUri)
    {
        var sb = new StringBuilder(playlist.Length + 512);
        foreach (string rawLine in playlist.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                sb.AppendLine();
                continue;
            }
            if (trimmed.StartsWith('#'))
            {
                string rewrittenTag = Regex.Replace(line, "URI=\"([^\"]+)\"", match =>
                {
                    string raw = match.Groups[1].Value;
                    if (Uri.TryCreate(baseUri, raw, out var abs) && abs.Scheme is ("http" or "https"))
                    {
                        return $"URI=\"{HlsProxyPrefix}{Uri.EscapeDataString(abs.AbsoluteUri)}\"";
                    }
                    return match.Value;
                });
                sb.AppendLine(rewrittenTag);
                continue;
            }
            if (Uri.TryCreate(baseUri, trimmed, out var segUri) && segUri.Scheme is ("http" or "https"))
            {
                sb.Append(HlsProxyPrefix).AppendLine(Uri.EscapeDataString(segUri.AbsoluteUri));
            }
            else
            {
                sb.AppendLine(line);
            }
        }
        return sb.ToString();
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

            if (evt == "toggleFullscreen")
            {
                SetCinemaFullscreen(!isCinemaFullscreen);
                return;
            }
            if (evt == "exitFullscreen")
            {
                if (isCinemaFullscreen) SetCinemaFullscreen(false);
                return;
            }
            if (evt == "nextEpisode")
            {
                NextEpisodeClick(this, new RoutedEventArgs());
                return;
            }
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
            if (evt == "snapshot")
            {
                SaveSnapshotFromMessage(root);
                return;
            }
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

            if (msgLoadId > 0 && msgLoadId != loadGeneration)
            {
                return;
            }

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
            string fullPath = Path.Combine(dir, fileName);
            File.WriteAllBytes(fullPath, png);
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
        if (pushToShell)
        {
            PostPlayerMessage(new { cmd = "upscale", mode = upscaleMode });
        }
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
        if (!webViewReady || webViewFailed) return;
        try
        {
            string json = JsonSerializer.Serialize(payload);
            PlayerWebView.CoreWebView2?.PostWebMessageAsJson(json);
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
        string hlsPath = Path.Combine(shellDir, "hls.min.js");
        if (!File.Exists(hlsPath) || new FileInfo(hlsPath).Length == 0)
        {
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Player/hls.min.js"));
            if (info?.Stream is not null)
            {
                using var fs = File.Create(hlsPath);
                info.Stream.CopyTo(fs);
            }
        }

        string htmlPath = Path.Combine(shellDir, "player.html");
        File.WriteAllText(htmlPath, BuildPlayerShellHtml(), new UTF8Encoding(false));
    }

    private static string BuildPlayerShellHtml() => """
<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="UTF-8" />
<meta name="referrer" content="no-referrer" />
<style>
  * { box-sizing:border-box; user-select:none; }
  html, body { margin:0; padding:0; width:100%; height:100%; background:#070910; overflow:hidden; font-family:"Microsoft YaHei UI",system-ui,sans-serif; color:#F4F6FB; }
  #stage { position:relative; width:100%; height:100%; background:#070910; overflow:hidden; }
  #v, #glCanvas { position:absolute; inset:0; width:100%; height:100%; object-fit:contain; background:#070910; }
  #glCanvas { display:none; pointer-events:none; }
  iframe#web { position:absolute; inset:0; width:100%; height:100%; border:none; background:#070910; display:none; z-index:4; }
  #dm { position:absolute; inset:20px 0 64px 0; pointer-events:none; overflow:hidden; z-index:8; }
  .dm-item { position:absolute; white-space:nowrap; font-size:20px; font-weight:700; text-shadow:0 1px 4px rgba(0,0,0,0.92), 0 0 2px rgba(0,0,0,0.8); will-change:transform; }
  #loader { position:absolute; inset:0; display:none; flex-direction:column; align-items:center; justify-content:center; background:#090C12; color:#E8EEF8; z-index:20; gap:12px; pointer-events:none; }
  .spin { width:34px; height:34px; border:3px solid rgba(255,255,255,0.16); border-top-color:#FB7299; border-radius:50%; animation:sp 0.8s linear infinite; }
  @keyframes sp { to { transform:rotate(360deg); } }
  #loader-msg { font-size:13px; color:#A8B4C9; }
  #osd { position:absolute; left:50%; top:50%; transform:translate(-50%,-50%) scale(0.95); background:rgba(12,15,24,0.82); backdrop-filter:blur(10px); border:1px solid rgba(255,255,255,0.14); color:#fff; padding:9px 18px; border-radius:20px; font-size:14px; font-weight:600; opacity:0; pointer-events:none; transition:opacity .16s ease, transform .16s ease; z-index:30; }
  #osd.show { opacity:1; transform:translate(-50%,-50%) scale(1); }
  #speedHold { position:absolute; top:20px; left:50%; transform:translateX(-50%); background:rgba(12,15,24,0.84); border:1px solid rgba(251,114,153,0.45); color:#FFD6E3; padding:5px 14px; border-radius:16px; font-size:12.5px; font-weight:700; display:none; z-index:30; pointer-events:none; }
  #controls { position:absolute; left:0; right:0; bottom:0; padding:26px 14px 10px 14px; background:linear-gradient(to top, rgba(6,8,14,0.92) 0%, rgba(6,8,14,0.52) 55%, rgba(6,8,14,0) 100%); z-index:25; transition:opacity .22s ease, transform .22s ease; }
  #controls.hidden { opacity:0; transform:translateY(8px); pointer-events:none; }
  #progWrap { position:relative; height:16px; display:flex; align-items:center; cursor:pointer; margin-bottom:4px; }
  #progTrack { position:relative; width:100%; height:4px; background:rgba(255,255,255,0.22); border-radius:2px; transition:height .12s ease; }
  #progWrap:hover #progTrack { height:6px; }
  #progBuf { position:absolute; left:0; top:0; bottom:0; background:rgba(255,255,255,0.34); border-radius:2px; width:0%; }
  #progFill { position:absolute; left:0; top:0; bottom:0; background:linear-gradient(90deg, #FB7299 0%, #5C89FF 100%); border-radius:2px; width:0%; }
  #progKnob { position:absolute; top:50%; left:0%; width:12px; height:12px; border-radius:50%; background:#fff; box-shadow:0 0 6px rgba(0,0,0,0.65); transform:translate(-50%,-50%) scale(0); transition:transform .12s ease; }
  #progWrap:hover #progKnob { transform:translate(-50%,-50%) scale(1); }
  #progTip { position:absolute; bottom:18px; transform:translateX(-50%); background:rgba(10,13,20,0.92); color:#fff; font-size:11px; padding:2px 6px; border-radius:4px; display:none; pointer-events:none; font-family:Consolas,monospace; }
  #bar { display:flex; align-items:center; justify-content:space-between; gap:8px; height:34px; }
  .grp { display:flex; align-items:center; gap:4px; min-width:0; }
  .ctl { position:relative; background:transparent; border:none; color:#F2F5FA; height:30px; min-width:30px; padding:0 7px; border-radius:6px; cursor:pointer; display:inline-flex; align-items:center; justify-content:center; gap:4px; font-family:"Microsoft YaHei UI","Segoe UI",system-ui,sans-serif; font-size:12px; font-weight:600; line-height:1; white-space:nowrap; flex-shrink:0; vertical-align:middle; transition:background .15s, color .15s, transform .24s cubic-bezier(.34,1.56,.64,1); }
  .ctl:hover { background:rgba(255,255,255,0.14); color:#fff; }
  .ctl:active { transform:scale(1.08, 0.86); transition-duration:.06s; }
  .fufu-loader { width:62px; height:62px; animation:fufuHop 1.05s cubic-bezier(.37,0,.63,1) infinite; transform-origin:50% 92%; }
  .fufu-tail-l { transform-origin:24px 28px; animation:tailSwingL 1.05s ease-in-out infinite; }
  .fufu-tail-r { transform-origin:76px 28px; animation:tailSwingR 1.05s ease-in-out infinite; }
  @keyframes fufuHop { 0%,100% { transform:translateY(0) scale(1.05,0.92); } 45% { transform:translateY(-10px) scale(0.96,1.06); } 75% { transform:translateY(0) scale(1.08,0.90); } }
  @keyframes tailSwingL { 0%,100% { transform:rotate(8deg); } 50% { transform:rotate(-10deg); } }
  @keyframes tailSwingR { 0%,100% { transform:rotate(-8deg); } 50% { transform:rotate(10deg); } }
  .ctl.active { color:#FB7299; }
  .ctl svg { width:18px; height:18px; fill:currentColor; display:block; flex-shrink:0; }
  .ctl-time { display:inline-flex; align-items:center; height:30px; font-family:Consolas,monospace; font-size:11.5px; line-height:1; font-variant-numeric:tabular-nums; color:#D7DFEE; padding:0 6px; white-space:nowrap; flex-shrink:0; }
  .volWrap { display:inline-flex; align-items:center; gap:4px; flex-shrink:0; }
  #volSlider { -webkit-appearance:none; appearance:none; width:58px; height:4px; margin:0; display:block; border-radius:2px; background:linear-gradient(90deg, #FB7299 100%, rgba(255,255,255,0.28) 100%); outline:none; cursor:pointer; }
  #volSlider::-webkit-slider-thumb { -webkit-appearance:none; appearance:none; width:11px; height:11px; border-radius:50%; background:#FB7299; border:2px solid #FFFFFF; box-shadow:0 1px 4px rgba(0,0,0,0.45); cursor:pointer; }
  .menu { position:absolute; bottom:38px; right:0; min-width:148px; max-width:min(260px, calc(100vw - 24px)); max-height:calc(100vh - 96px); overflow-y:auto; background:rgba(14,18,28,0.95); backdrop-filter:blur(12px); border:1px solid rgba(255,255,255,0.14); border-radius:10px; padding:6px; display:none; flex-direction:column; gap:2px; box-shadow:0 10px 28px rgba(0,0,0,0.55); z-index:40; }
  .menu.open { display:flex; }
  .m-item { background:transparent; border:none; color:#D7DFEE; text-align:left; font-family:"Microsoft YaHei UI","Segoe UI",system-ui,sans-serif; font-size:12px; line-height:1.25; padding:6px 10px; border-radius:6px; cursor:pointer; white-space:nowrap; display:flex; align-items:center; justify-content:space-between; gap:12px; }
  .m-item > span:first-child { overflow:hidden; text-overflow:ellipsis; }
  .m-item:hover { background:rgba(255,255,255,0.12); color:#fff; }
  .m-item.active { background:rgba(251,114,153,0.18); color:#FF8FB0; font-weight:700; }
  .m-title { font-size:10.5px; color:#8D9BB5; padding:3px 10px; font-weight:600; }
  .m-row { padding:5px 10px; display:flex; align-items:center; justify-content:space-between; gap:8px; font-size:11.5px; color:#D7DFEE; }
  .m-row input[type=range] { width:84px; accent-color:#FB7299; }
  @media (max-width: 680px) {
    #controls { padding:20px 10px 8px 10px; }
    #bar { gap:4px; }
    .grp { gap:2px; }
    .ctl { padding:0 5px; font-size:11.5px; min-width:26px; height:28px; }
    .ctl-time { font-size:11px; padding:0 4px; height:28px; }
  }
  @media (max-width: 600px) {
    #volSlider { display:none; }
  }
</style>
<script src="hls.min.js"></script>
</head>
<body>
<div id="stage">
  <video id="v" autoplay playsinline crossorigin="anonymous" referrerpolicy="no-referrer"></video>
  <canvas id="glCanvas"></canvas>
  <iframe id="web" allowfullscreen allow="autoplay; fullscreen; encrypted-media" referrerpolicy="no-referrer"></iframe>
  <div id="dm"></div>
  <div id="loader">
    <svg class="fufu-loader" viewBox="0 0 100 100" fill="none">
      <g class="fufu-tail-l"><path d="M24 24 C10 28 6 58 12 78 C20 74 28 54 28 32 Z" fill="#39C5BB" stroke="#1E5250" stroke-width="2.5"/></g>
      <g class="fufu-tail-r"><path d="M76 24 C90 28 94 58 88 78 C80 74 72 54 72 32 Z" fill="#39C5BB" stroke="#1E5250" stroke-width="2.5"/></g>
      <ellipse cx="50" cy="48" rx="28" ry="26" fill="#39C5BB" stroke="#1E5250" stroke-width="2.5"/>
      <rect x="38" y="68" width="24" height="18" rx="7" fill="#EBF1F7" stroke="#2C2538" stroke-width="2.4"/>
      <polygon points="48,70 52,70 54,81 50,85 46,81" fill="#39C5BB"/>
      <ellipse cx="50" cy="52" rx="23" ry="19" fill="#FFF2E8" stroke="#2C2538" stroke-width="2.4"/>
      <ellipse cx="40" cy="51" rx="5.5" ry="6.8" fill="#1D4B54"/><circle cx="38.5" cy="48.5" r="2.1" fill="#FFF"/>
      <ellipse cx="60" cy="51" rx="5.5" ry="6.8" fill="#1D4B54"/><circle cx="58.5" cy="48.5" r="2.1" fill="#FFF"/>
      <ellipse cx="33" cy="58" rx="4.5" ry="2.4" fill="#FF9AB3" opacity="0.7"/>
      <ellipse cx="67" cy="58" rx="4.5" ry="2.4" fill="#FF9AB3" opacity="0.7"/>
      <path d="M46 60 Q48 63 50 60.5 Q52 63 54 60" stroke="#9D5B6B" stroke-width="1.8" stroke-linecap="round"/>
      <path d="M26 42 Q28 22 50 20 Q72 22 74 42 Q66 36 58 43 Q50 35 42 43 Q34 36 26 42 Z" fill="#46DFD4" stroke="#1E5250" stroke-width="2.4"/>
      <rect x="20" y="21" width="10" height="10" rx="2.5" transform="rotate(-18 25 26)" fill="#232A38" stroke="#FF4D79" stroke-width="2.1"/>
      <rect x="70" y="21" width="10" height="10" rx="2.5" transform="rotate(18 75 26)" fill="#232A38" stroke="#FF4D79" stroke-width="2.1"/>
    </svg>
    <div id="loader-msg">正在连接播放线路…</div>
  </div>
  <div id="speedHold">▶▶ 2.0x 倍速快进中</div>
  <div id="osd"></div>

  <div id="controls">
    <div id="progWrap">
      <div id="progTrack">
        <div id="progBuf"></div>
        <div id="progFill"></div>
        <div id="progKnob"></div>
      </div>
      <div id="progTip">00:00</div>
    </div>
    <div id="bar">
      <div class="grp">
        <button class="ctl" id="playBtn" title="播放 / 暂停 (Space)">
          <svg id="playIcon" viewBox="0 0 24 24"><path d="M8 5v14l11-7z"/></svg>
        </button>
        <button class="ctl" id="rewBtn" title="快退 10 秒 (←)">
          <svg viewBox="0 0 24 24"><path d="M12 5V2L7 6l5 4V7c3.31 0 6 2.69 6 6s-2.69 6-6 6-6-2.69-6-6H4c0 4.42 3.58 8 8 8s8-3.58 8-8-3.58-8-8-8z"/><text x="12" y="16" font-size="7.5" font-weight="700" text-anchor="middle" font-family="Segoe UI,sans-serif">10</text></svg>
        </button>
        <button class="ctl" id="fwdBtn" title="快进 10 秒 (→ / 长按2x)">
          <svg viewBox="0 0 24 24"><path d="M12 5V2l5 4-5 4V7c-3.31 0-6 2.69-6 6s2.69 6 6 6 6-2.69 6-6h2c0 4.42-3.58 8-8 8s-8-3.58-8-8 3.58-8 8-8z"/><text x="12" y="16" font-size="7.5" font-weight="700" text-anchor="middle" font-family="Segoe UI,sans-serif">10</text></svg>
        </button>
        <button class="ctl" id="nextBtn" title="下一集 (N)">
          <svg viewBox="0 0 24 24"><path d="M6 18l8.5-6L6 6v12zM16 6v12h2V6h-2z"/></svg>
        </button>
        <span class="ctl-time" id="timeText">00:00 / 00:00</span>
      </div>

      <div class="grp">
        <div style="position:relative;">
          <button class="ctl" id="qualityBtn">自动</button>
          <div class="menu" id="qualityMenu"></div>
        </div>
        <div style="position:relative;">
          <button class="ctl" id="upscaleBtn">超分</button>
          <div class="menu" id="upscaleMenu">
            <div class="m-title">GPU WebGL2 超分辨率</div>
            <button class="m-item" data-up="off">关闭（原画）</button>
            <button class="m-item" data-up="cas">锐化（AMD CAS）</button>
            <button class="m-item" data-up="anime_balanced">动漫超分 · 均衡</button>
            <button class="m-item" data-up="anime_ultra">动漫超分 · 极致</button>
          </div>
        </div>
        <div style="position:relative;">
          <button class="ctl" id="speedBtn">倍速</button>
          <div class="menu" id="speedMenu">
            <button class="m-item" data-sp="0.5">0.5x</button>
            <button class="m-item" data-sp="0.75">0.75x</button>
            <button class="m-item" data-sp="1">1.0x 正常</button>
            <button class="m-item" data-sp="1.25">1.25x</button>
            <button class="m-item" data-sp="1.5">1.5x</button>
            <button class="m-item" data-sp="2">2.0x</button>
          </div>
        </div>
        <div style="position:relative;">
          <button class="ctl" id="aspectBtn">比例</button>
          <div class="menu" id="aspectMenu">
            <button class="m-item" data-asp="contain">自适应</button>
            <button class="m-item" data-asp="cover">铺满无黑边</button>
            <button class="m-item" data-asp="16:9">16:9</button>
            <button class="m-item" data-asp="4:3">4:3</button>
          </div>
        </div>
        <div style="position:relative;">
          <button class="ctl active" id="dmBtn">弹幕</button>
          <div class="menu" id="dmMenu" style="min-width:190px;">
            <div class="m-title">弹幕设置</div>
            <button class="m-item" id="dmToggleItem">弹幕显示：开</button>
            <div class="m-row"><span>不透明度</span><input id="dmOpacity" type="range" min="30" max="100" value="90"/></div>
            <div class="m-row"><span>字号</span><input id="dmFont" type="range" min="14" max="28" value="20"/></div>
            <div class="m-row"><span>区域</span><span style="display:flex;gap:4px;">
              <button class="m-item" style="padding:2px 6px;" data-area="28">1/4</button>
              <button class="m-item active" style="padding:2px 6px;" data-area="52">半屏</button>
              <button class="m-item" style="padding:2px 6px;" data-area="88">全屏</button>
            </span></div>
          </div>
        </div>
        <button class="ctl" id="shotBtn" title="高清截图 (S)">
          <svg viewBox="0 0 24 24"><path d="M9 3L7.17 5H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2h-3.17L15 3H9zm3 15c-2.76 0-5-2.24-5-5s2.24-5 5-5 5 2.24 5 5-2.24 5-5 5z"/></svg>
        </button>
        <div class="volWrap">
          <button class="ctl" id="muteBtn" title="静音">
            <svg id="volIcon" viewBox="0 0 24 24"><path d="M3 9v6h4l5 5V4L7 9H3zm13.5 3c0-1.77-1.02-3.29-2.5-4.03v8.05c1.48-.73 2.5-2.25 2.5-4.02z"/></svg>
          </button>
          <input id="volSlider" type="range" min="0" max="100" value="100"/>
        </div>
        <button class="ctl" id="fsBtn" title="影院全屏 (F)">
          <svg id="fsIcon" viewBox="0 0 24 24"><path d="M7 14H5v5h5v-2H7v-3zm-2-4h2V7h3V5H5v5zm12 7h-3v2h5v-5h-2v3zM14 5v2h3v3h2V5h-5z"/></svg>
        </button>
      </div>
    </div>
  </div>
</div>

<script>
const stage = document.getElementById('stage');
const v = document.getElementById('v');
const glCanvas = document.getElementById('glCanvas');
const web = document.getElementById('web');
const dmBox = document.getElementById('dm');
const loader = document.getElementById('loader');
const loaderMsg = document.getElementById('loader-msg');
const osd = document.getElementById('osd');
const speedHoldBadge = document.getElementById('speedHold');
const controls = document.getElementById('controls');
const progWrap = document.getElementById('progWrap');
const progBuf = document.getElementById('progBuf');
const progFill = document.getElementById('progFill');
const progKnob = document.getElementById('progKnob');
const progTip = document.getElementById('progTip');
const playBtn = document.getElementById('playBtn');
const playIcon = document.getElementById('playIcon');
const timeText = document.getElementById('timeText');
const qualityBtn = document.getElementById('qualityBtn');
const qualityMenu = document.getElementById('qualityMenu');
const upscaleBtn = document.getElementById('upscaleBtn');
const upscaleMenu = document.getElementById('upscaleMenu');
const speedBtn = document.getElementById('speedBtn');
const speedMenu = document.getElementById('speedMenu');
const aspectBtn = document.getElementById('aspectBtn');
const aspectMenu = document.getElementById('aspectMenu');
const dmBtn = document.getElementById('dmBtn');
const dmMenu = document.getElementById('dmMenu');
const dmToggleItem = document.getElementById('dmToggleItem');
const dmOpacity = document.getElementById('dmOpacity');
const dmFont = document.getElementById('dmFont');
const muteBtn = document.getElementById('muteBtn');
const volSlider = document.getElementById('volSlider');
const fsBtn = document.getElementById('fsBtn');

let hls = null, dmItems = [], dmOn = true, dmShown = new Set(), dmAlpha = 0.9, dmFontSize = 20, dmAreaPct = 52;
let activeLoadId = 0, lastProgressSent = 0, mediaRecoveredOnce = false, isWebMode = false;
let currentLines = [], currentRawUrl = '', triedMediaProxy = false;
let upscaleMode = 'off', aspectMode = 'contain', userSpeed = 1.0;
let osdTimer = null, hideTimer = null, scrubbing = false;
let holdTimer = null, holdingRight = false;
let gl = null, glProg = null, glTex = null, glPosBuf = null, glUniforms = {}, glFailed = false, glLoopActive = false;

function send(obj){ if(window.chrome && window.chrome.webview) window.chrome.webview.postMessage(obj); }
function fmt(s){ s = Math.max(0, Math.floor(s||0)); return String(Math.floor(s/60)).padStart(2,'0') + ':' + String(s%60).padStart(2,'0'); }
function showLoader(text){ loaderMsg.textContent = text || '正在连接播放线路…'; loader.style.display = 'flex'; }
function hideLoader(){ loader.style.display = 'none'; }
function showOsd(text){
  clearTimeout(osdTimer);
  osd.textContent = text;
  osd.classList.add('show');
  osdTimer = setTimeout(() => osd.classList.remove('show'), 1100);
}
function closeMenus(){ [qualityMenu, upscaleMenu, speedMenu, aspectMenu, dmMenu].forEach(m => m.classList.remove('open')); }
function toggleMenu(menu){
  const was = menu.classList.contains('open');
  closeMenus();
  if(!was) menu.classList.add('open');
}
function wakeControls(){
  controls.classList.remove('hidden');
  clearTimeout(hideTimer);
  if(!v.paused && !isWebMode){
    hideTimer = setTimeout(() => {
      if(!document.querySelector('.menu.open') && !scrubbing) controls.classList.add('hidden');
    }, 2600);
  }
}

// ============ WebGL2 超分辨率着色器（AMD CAS + Anime4K 边缘线条增强） ============
const VS_SRC = `#version 300 es
in vec2 a_pos;
out vec2 v_uv;
void main() {
  v_uv = a_pos * 0.5 + 0.5;
  v_uv.y = 1.0 - v_uv.y;
  gl_Position = vec4(a_pos, 0.0, 1.0);
}`;

const FS_SRC = `#version 300 es
precision highp float;
in vec2 v_uv;
out vec4 fragColor;
uniform sampler2D u_tex;
uniform vec2 u_texSize;
uniform int u_mode; // 1=CAS, 2=anime_balanced, 3=anime_ultra

float luma(vec3 c) { return dot(c, vec3(0.299, 0.587, 0.114)); }

vec3 sampleCAS(vec2 uv, vec2 px, float sharpness) {
  vec3 a = texture(u_tex, uv + vec2(-px.x, -px.y)).rgb;
  vec3 b = texture(u_tex, uv + vec2(0.0, -px.y)).rgb;
  vec3 c = texture(u_tex, uv + vec2(px.x, -px.y)).rgb;
  vec3 d = texture(u_tex, uv + vec2(-px.x, 0.0)).rgb;
  vec3 e = texture(u_tex, uv).rgb;
  vec3 f = texture(u_tex, uv + vec2(px.x, 0.0)).rgb;
  vec3 g = texture(u_tex, uv + vec2(-px.x, px.y)).rgb;
  vec3 h = texture(u_tex, uv + vec2(0.0, px.y)).rgb;
  vec3 i = texture(u_tex, uv + vec2(px.x, px.y)).rgb;

  vec3 mn = min(min(min(d, e), min(f, b)), h);
  vec3 mn2 = min(mn, min(min(a, c), min(g, i)));
  mn += mn2;
  vec3 mx = max(max(max(d, e), max(f, b)), h);
  vec3 mx2 = max(mx, max(max(a, c), max(g, i)));
  mx += mx2;

  vec3 rcpM = 1.0 / max(mx, vec3(1e-5));
  vec3 amp = clamp(min(mn, 2.0 - mx) * rcpM, 0.0, 1.0);
  amp = sqrt(amp);
  float peak = -1.0 / mix(8.0, 5.0, sharpness);
  vec3 w = amp * peak;
  vec3 rcpW = 1.0 / (1.0 + 4.0 * w);
  return clamp((b*w + d*w + f*w + h*w + e) * rcpW, 0.0, 1.0);
}

void main() {
  vec2 px = 1.0 / max(u_texSize, vec2(1.0));
  if (u_mode == 1) {
    fragColor = vec4(sampleCAS(v_uv, px, 0.65), 1.0);
    return;
  }
  float sharp = (u_mode == 3) ? 0.92 : 0.72;
  vec3 base = sampleCAS(v_uv, px, sharp);

  // Sobel 梯度检测 + 线条收细（针对动画赛璐璐描边优化）
  float tl = luma(texture(u_tex, v_uv + vec2(-px.x, -px.y)).rgb);
  float tc = luma(texture(u_tex, v_uv + vec2(0.0, -px.y)).rgb);
  float tr = luma(texture(u_tex, v_uv + vec2(px.x, -px.y)).rgb);
  float ml = luma(texture(u_tex, v_uv + vec2(-px.x, 0.0)).rgb);
  float mr = luma(texture(u_tex, v_uv + vec2(px.x, 0.0)).rgb);
  float bl = luma(texture(u_tex, v_uv + vec2(-px.x, px.y)).rgb);
  float bc = luma(texture(u_tex, v_uv + vec2(0.0, px.y)).rgb);
  float br = luma(texture(u_tex, v_uv + vec2(px.x, px.y)).rgb);

  float gx = -tl - 2.0*ml - bl + tr + 2.0*mr + br;
  float gy = -tl - 2.0*tc - tr + bl + 2.0*bc + br;
  float edge = clamp(length(vec2(gx, gy)), 0.0, 1.0);

  // 极致档追加轻微去噪平滑平坦色块并强化边缘对比
  float darken = (u_mode == 3) ? 0.16 : 0.09;
  float lc = luma(base);
  vec3 lineRefined = base - vec3(edge * darken * (1.0 - lc));
  if (u_mode == 3) {
    float sat = 1.07;
    lineRefined = mix(vec3(luma(lineRefined)), lineRefined, sat);
  }
  fragColor = vec4(clamp(lineRefined, 0.0, 1.0), 1.0);
}`;

function initWebGL(){
  if(gl || glFailed) return !!gl;
  try {
    gl = glCanvas.getContext('webgl2', { antialias: false, alpha: false, preserveDrawingBuffer: false });
    if(!gl){ glFailed = true; return false; }
    const compile = (type, src) => {
      const sh = gl.createShader(type);
      gl.shaderSource(sh, src);
      gl.compileShader(sh);
      if(!gl.getShaderParameter(sh, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(sh) || 'shader compile error');
      return sh;
    };
    const vs = compile(gl.VERTEX_SHADER, VS_SRC);
    const fs = compile(gl.FRAGMENT_SHADER, FS_SRC);
    glProg = gl.createProgram();
    gl.attachShader(glProg, vs);
    gl.attachShader(glProg, fs);
    gl.linkProgram(glProg);
    if(!gl.getProgramParameter(glProg, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(glProg) || 'link error');

    glPosBuf = gl.createBuffer();
    gl.bindBuffer(gl.ARRAY_BUFFER, glPosBuf);
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1,-1, 1,-1, -1,1, 1,1]), gl.STATIC_DRAW);
    const loc = gl.getAttribLocation(glProg, 'a_pos');
    gl.enableVertexAttribArray(loc);
    gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);

    glTex = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, glTex);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);

    glUniforms.tex = gl.getUniformLocation(glProg, 'u_tex');
    glUniforms.texSize = gl.getUniformLocation(glProg, 'u_texSize');
    glUniforms.mode = gl.getUniformLocation(glProg, 'u_mode');
    return true;
  } catch(err){
    gl = null;
    glFailed = true;
    showOsd('当前显卡不支持 WebGL2 超分，已回退原画');
    return false;
  }
}

function renderWebGLFrame(){
  if(upscaleMode === 'off' || isWebMode || !gl || v.readyState < 2 || v.videoWidth <= 0) return false;
  const scale = upscaleMode === 'anime_ultra' ? Math.min(2.0, 3840 / v.videoWidth) : 1.0;
  const cw = Math.max(1, Math.round(v.videoWidth * Math.max(1.0, scale)));
  const ch = Math.max(1, Math.round(v.videoHeight * Math.max(1.0, scale)));
  if(glCanvas.width !== cw || glCanvas.height !== ch){
    glCanvas.width = cw;
    glCanvas.height = ch;
  }
  try {
    gl.viewport(0, 0, cw, ch);
    gl.useProgram(glProg);
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, glTex);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, v);
    gl.uniform1i(glUniforms.tex, 0);
    gl.uniform2f(glUniforms.texSize, v.videoWidth, v.videoHeight);
    gl.uniform1i(glUniforms.mode, upscaleMode === 'cas' ? 1 : upscaleMode === 'anime_balanced' ? 2 : 3);
    gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
    return true;
  } catch(err){
    // 若直链 MP4 因缺少 CORS 头导致纹理污染，自动回退同源代理重试
    if(!triedMediaProxy && currentRawUrl && !currentRawUrl.includes('.m3u8')){
      triedMediaProxy = true;
      const t = v.currentTime || 0;
      v.src = `https://player.local/media-proxy?url=${encodeURIComponent(currentRawUrl)}`;
      v.addEventListener('loadedmetadata', () => { if(t > 0.5) v.currentTime = t; safePlay(); }, { once:true });
      showOsd('已切换同源代理以启用超分与截图');
      return false;
    }
    setUpscaleMode('off', false);
    showOsd('视频源限制跨域着色，已自动恢复原画');
    return false;
  }
}

function scheduleVideoLoop(){
  if(glLoopActive || upscaleMode === 'off' || isWebMode) return;
  glLoopActive = true;
  const tick = () => {
    if(upscaleMode === 'off' || isWebMode){ glLoopActive = false; return; }
    renderWebGLFrame();
    if(v.requestVideoFrameCallback){
      v.requestVideoFrameCallback(tick);
    } else if(!v.paused){
      requestAnimationFrame(tick);
    } else {
      glLoopActive = false;
    }
  };
  if(v.requestVideoFrameCallback) v.requestVideoFrameCallback(tick);
  else requestAnimationFrame(tick);
}

function applyAspectMode(mode, notify){
  aspectMode = mode || 'contain';
  const fit = aspectMode === 'cover' ? 'cover' : (aspectMode === '16:9' || aspectMode === '4:3') ? 'fill' : 'contain';
  v.style.objectFit = fit;
  glCanvas.style.objectFit = fit;
  if(aspectMode === '16:9'){
    v.style.aspectRatio = '16 / 9'; glCanvas.style.aspectRatio = '16 / 9';
    v.style.margin = 'auto'; glCanvas.style.margin = 'auto';
    v.style.maxHeight = '100%'; v.style.maxWidth = '100%';
    glCanvas.style.maxHeight = '100%'; glCanvas.style.maxWidth = '100%';
  } else if(aspectMode === '4:3'){
    v.style.aspectRatio = '4 / 3'; glCanvas.style.aspectRatio = '4 / 3';
    v.style.margin = 'auto'; glCanvas.style.margin = 'auto';
    v.style.maxHeight = '100%'; v.style.maxWidth = '100%';
    glCanvas.style.maxHeight = '100%'; glCanvas.style.maxWidth = '100%';
  } else {
    v.style.aspectRatio = ''; glCanvas.style.aspectRatio = '';
  }
  const map = { contain:'比例', cover:'铺满', '16:9':'16:9', '4:3':'4:3' };
  aspectBtn.textContent = map[aspectMode] || '比例';
  aspectMenu.querySelectorAll('.m-item').forEach(b => b.classList.toggle('active', b.dataset.asp === aspectMode));
  if(notify){ send({ evt:'aspectChanged', mode:aspectMode }); showOsd(`画面比例：${aspectMode === 'contain' ? '自适应' : aspectMode === 'cover' ? '铺满无黑边' : aspectMode}`); }
}

function setUpscaleMode(mode, notify){
  if(mode !== 'off' && !initWebGL()) mode = 'off';
  upscaleMode = mode || 'off';
  const labels = { off:'超分', cas:'CAS', anime_balanced:'均衡', anime_ultra:'极致' };
  upscaleBtn.textContent = labels[upscaleMode] || '超分';
  upscaleBtn.classList.toggle('active', upscaleMode !== 'off');
  upscaleMenu.querySelectorAll('.m-item').forEach(b => b.classList.toggle('active', b.dataset.up === upscaleMode));
  if(upscaleMode === 'off' || isWebMode){
    glCanvas.style.display = 'none';
    v.style.opacity = '1';
  } else {
    glCanvas.style.display = 'block';
    v.style.opacity = '0';
    renderWebGLFrame();
    scheduleVideoLoop();
  }
  if(notify){
    send({ evt:'upscaleChanged', mode:upscaleMode });
    const fullLabels = { off:'关闭（原画）', cas:'锐化 AMD CAS', anime_balanced:'动漫超分·均衡', anime_ultra:'动漫超分·极致' };
    showOsd(`超分：${fullLabels[upscaleMode]}`);
  }
}

function captureSnapshot(){
  if(isWebMode || v.readyState < 2 || v.videoWidth <= 0){
    send({ evt:'snapshotFailed', reason:'当前没有可截取的视频画面' });
    return;
  }
  try {
    let dataUrl = '', w = v.videoWidth, h = v.videoHeight;
    if(upscaleMode !== 'off' && gl && renderWebGLFrame()){
      w = glCanvas.width; h = glCanvas.height;
      dataUrl = glCanvas.toDataURL('image/png');
    } else {
      const c = document.createElement('canvas');
      c.width = w; c.height = h;
      const ctx = c.getContext('2d');
      ctx.drawImage(v, 0, 0, w, h);
      dataUrl = c.toDataURL('image/png');
    }
    send({ evt:'snapshot', dataUrl, width:w, height:h, time:v.currentTime||0, upscale:upscaleMode });
  } catch(err){
    send({ evt:'snapshotFailed', reason: String(err && err.message || err) });
  }
}

function renderQualityMenu(){
  let html = '';
  if(hls && hls.levels && hls.levels.length > 0){
    html += `<div class="m-title">视频分辨率</div>`;
    const cur = hls.currentLevel;
    html += `<button class="m-item ${hls.autoLevelEnabled ? 'active':''}" data-lvl="-1">自动选择</button>`;
    hls.levels.forEach((lv, i) => {
      const name = lv.height ? `${lv.height}P` : `轨道 ${i+1}`;
      const br = lv.bitrate ? `<span>${(lv.bitrate/1e6).toFixed(1)}Mbps</span>` : '';
      html += `<button class="m-item ${!hls.autoLevelEnabled && cur===i ? 'active':''}" data-lvl="${i}"><span>${name}</span>${br}</button>`;
    });
  } else if(v.videoHeight > 0){
    html += `<div class="m-title">当前分辨率</div><div class="m-row"><span>${v.videoWidth}×${v.videoHeight} 原画</span></div>`;
  }
  if(currentLines.length > 0){
    html += `<div class="m-title" style="margin-top:4px;">快捷切换线路</div>`;
    currentLines.forEach(l => {
      html += `<button class="m-item ${l.active ? 'active':''}" data-line="${l.index}"><span>${l.label}</span><span style="opacity:.7;">${l.latency}</span></button>`;
    });
  }
  qualityMenu.innerHTML = html || `<div class="m-row">暂无可选分辨率</div>`;
  qualityMenu.querySelectorAll('[data-lvl]').forEach(b => {
    b.onclick = () => {
      const lv = parseInt(b.dataset.lvl, 10);
      if(hls){ hls.currentLevel = lv; }
      renderQualityMenu();
      closeMenus();
      showOsd(lv < 0 ? '清晰度：自动' : `清晰度：${hls.levels[lv].height}P`);
    };
  });
  qualityMenu.querySelectorAll('[data-line]').forEach(b => {
    b.onclick = () => {
      send({ evt:'switchLine', index: parseInt(b.dataset.line, 10) });
      closeMenus();
    };
  });
  if(v.videoHeight > 0) qualityBtn.textContent = v.videoHeight >= 1000 ? '1080P' : `${v.videoHeight}P`;
}

function updatePlayIcon(){
  playIcon.innerHTML = v.paused
    ? '<path d="M8 5v14l11-7z"/>'
    : '<path d="M6 19h4V5H6v14zm8-14v14h4V5h-4z"/>';
}

function updateProgressUI(){
  const dur = isFinite(v.duration) && v.duration > 0 ? v.duration : 0;
  const cur = v.currentTime || 0;
  const pct = dur > 0 ? Math.min(100, (cur/dur)*100) : 0;
  progFill.style.width = pct + '%';
  progKnob.style.left = pct + '%';
  timeText.textContent = `${fmt(cur)} / ${fmt(dur)}`;
  if(v.buffered && v.buffered.length > 0 && dur > 0){
    const end = v.buffered.end(v.buffered.length - 1);
    progBuf.style.width = Math.min(100, (end/dur)*100) + '%';
  }
}

function seekBy(sec){
  if(isWebMode) return;
  const dur = isFinite(v.duration) ? v.duration : 99999;
  v.currentTime = Math.max(0, Math.min(dur, (v.currentTime || 0) + sec));
  updateProgressUI();
  showOsd(sec > 0 ? `快进 +${sec}s` : `快退 ${sec}s`);
  wakeControls();
}

function setSpeed(sp, notify){
  userSpeed = sp || 1.0;
  v.playbackRate = userSpeed;
  speedBtn.textContent = userSpeed === 1 ? '倍速' : `${userSpeed}x`;
  speedMenu.querySelectorAll('.m-item').forEach(b => b.classList.toggle('active', parseFloat(b.dataset.sp) === userSpeed));
  if(notify){ send({ evt:'speedChanged', value:userSpeed }); showOsd(`倍速：${userSpeed}x`); }
}

function spawnDm(text, color){
  const el = document.createElement('span');
  el.className = 'dm-item';
  el.textContent = text;
  el.style.color = color;
  el.style.opacity = String(dmAlpha);
  el.style.fontSize = dmFontSize + 'px';
  el.style.top = (4 + (Math.random() * dmAreaPct)) + '%';
  el.style.left = '100%';
  dmBox.appendChild(el);
  const w = dmBox.clientWidth || 900;
  const anim = el.animate([{ transform:'translateX(0)' }, { transform:`translateX(-${w + 520}px)` }], { duration:7600, easing:'linear' });
  anim.onfinish = () => el.remove();
}

function updateVolTrack(){
  const pct = Math.max(0, Math.min(100, parseInt(volSlider.value, 10) || 0));
  volSlider.style.background = `linear-gradient(90deg, #FB7299 ${pct}%, rgba(255,255,255,0.28) ${pct}%)`;
}

function safePlay(){
  const p = v.play();
  if(p && p.catch){
    p.catch(() => {
      v.muted = true;
      volSlider.value = '0';
      updateVolTrack();
      v.play().catch(()=>{});
    });
  }
}

function loadStream(msg){
  activeLoadId = msg.loadId || 0;
  mediaRecoveredOnce = false;
  lastProgressSent = 0;
  triedMediaProxy = false;
  currentRawUrl = msg.url || '';
  dmShown.clear();
  if(hls){ hls.destroy(); hls = null; }
  web.onload = null;

  if(msg.isWebPage){
    isWebMode = true;
    glCanvas.style.display = 'none';
    controls.style.display = 'none';
    closeMenus();
    showLoader('正在载入源站网页播放器…');
    v.pause(); v.removeAttribute('src'); v.load(); v.style.display='none';
    web.style.display='block';
    const thisLoadId = activeLoadId;
    web.onload = () => {
      if(thisLoadId !== activeLoadId) return;
      hideLoader();
      send({ evt:'playing', loadId:thisLoadId, isWebPage:true });
    };
    web.src = msg.url;
    return;
  }

  isWebMode = false;
  controls.style.display = '';
  web.style.display='none'; web.src='about:blank';
  v.style.display='block';
  v.muted = false;
  v.pause(); v.removeAttribute('src'); v.load();
  showLoader('正在缓冲视频首帧…');
  send({ evt:'loading', loadId:activeLoadId, detail:'正在连接视频流…' });
  if(msg.upscale) setUpscaleMode(msg.upscale, false);
  if(msg.aspect) applyAspectMode(msg.aspect, false);

  const thisLoadId = activeLoadId;
  const resumeAt = msg.resumeAt || 0;
  const start = () => {
    if(thisLoadId !== activeLoadId) return;
    if(resumeAt > 0.5) { try { v.currentTime = resumeAt; } catch(e){} }
    setSpeed(msg.speed || 1.0, false);
    safePlay();
    renderQualityMenu();
  };

  const lower = (msg.url || '').toLowerCase();
  if(lower.includes('.m3u8') && window.Hls && Hls.isSupported()){
    const isLocal = lower.startsWith('http://127.0.0.1') || lower.startsWith('https://player.local');
    const hlsUrl = isLocal ? msg.url : (`https://player.local/hls-proxy?url=${encodeURIComponent(msg.url)}`);
    hls = new Hls({
      enableWorker: true,
      lowLatencyMode: false,
      manifestLoadingTimeOut: 12000,
      manifestLoadingMaxRetry: 1,
      levelLoadingTimeOut: 12000,
      levelLoadingMaxRetry: 1,
      fragLoadingTimeOut: 14000,
      fragLoadingMaxRetry: 2,
    });
    hls.on(Hls.Events.MANIFEST_PARSED, start);
    hls.on(Hls.Events.LEVEL_SWITCHED, () => renderQualityMenu());
    hls.on(Hls.Events.ERROR, (_, d) => {
      if(thisLoadId !== activeLoadId) return;
      if(!d.fatal) return;
      if(d.type === Hls.ErrorTypes.MEDIA_ERROR && !mediaRecoveredOnce){
        mediaRecoveredOnce = true;
        hls.recoverMediaError();
        return;
      }
      const status = d.response && d.response.code ? ` (HTTP ${d.response.code})` : '';
      send({ evt:'error', loadId:thisLoadId, reason:`${d.type}:${d.details}${status}` });
    });
    hls.loadSource(hlsUrl);
    hls.attachMedia(v);
  } else {
    v.src = msg.url;
    v.addEventListener('loadedmetadata', start, { once:true });
  }
}

function stopMedia(){
  activeLoadId++;
  if(hls){ hls.destroy(); hls = null; }
  web.onload = null;
  web.src = 'about:blank';
  web.style.display = 'none';
  glCanvas.style.display = 'none';
  v.pause();
  v.removeAttribute('src');
  v.load();
  dmBox.innerHTML = '';
  hideLoader();
}

// ============ 视频事件 ============
v.addEventListener('playing', () => {
  if(isWebMode) return;
  hideLoader();
  updatePlayIcon();
  renderQualityMenu();
  scheduleVideoLoop();
  send({ evt:'playing', loadId:activeLoadId, duration:isFinite(v.duration) ? v.duration : 0, width:v.videoWidth||0, height:v.videoHeight||0 });
  wakeControls();
});
v.addEventListener('pause', () => { updatePlayIcon(); wakeControls(); });
v.addEventListener('canplay', () => {
  if(isWebMode || v.readyState < 2) return;
  hideLoader();
  send({ evt:'meta', width:v.videoWidth||0, height:v.videoHeight||0 });
  send({ evt:'playing', loadId:activeLoadId, duration:isFinite(v.duration) ? v.duration : 0, width:v.videoWidth||0, height:v.videoHeight||0 });
});
v.addEventListener('waiting', () => { if(!isWebMode) showLoader('正在缓冲…'); });
v.addEventListener('timeupdate', () => {
  if(isWebMode) return;
  updateProgressUI();
  const nowMs = Date.now();
  if(nowMs - lastProgressSent >= 900){
    lastProgressSent = nowMs;
    send({ evt:'progress', loadId:activeLoadId, time:v.currentTime||0, duration:isFinite(v.duration) ? v.duration : 0, playing:!v.paused });
  }
  if(!dmOn || !dmItems.length) return;
  const now = v.currentTime;
  for(let i=0;i<dmItems.length;i++){
    const item = dmItems[i];
    if(!dmShown.has(i) && Math.abs(item.t - now) < 0.6){
      dmShown.add(i);
      spawnDm(item.text, item.color || '#FFFFFF');
    }
  }
});
v.addEventListener('ended', () => { if(!isWebMode) send({ evt:'ended', loadId:activeLoadId }); });
v.addEventListener('error', () => {
  if(isWebMode) return;
  if(!triedMediaProxy && currentRawUrl && !currentRawUrl.includes('.m3u8')){
    triedMediaProxy = true;
    v.src = `https://player.local/media-proxy?url=${encodeURIComponent(currentRawUrl)}`;
    v.addEventListener('loadedmetadata', () => safePlay(), { once:true });
    return;
  }
  const code = v.error ? v.error.code : 0;
  send({ evt:'error', loadId:activeLoadId, reason:`VIDEO_ERR_${code}` });
});

// ============ 控件交互与快捷键 ============
stage.addEventListener('mousemove', wakeControls);
stage.addEventListener('click', e => {
  if(e.target === v || e.target === glCanvas || e.target === stage){
    closeMenus();
    if(!isWebMode){ if(v.paused) safePlay(); else v.pause(); }
  }
});
stage.addEventListener('dblclick', e => {
  if(e.target === v || e.target === glCanvas || e.target === stage) send({ evt:'toggleFullscreen' });
});

playBtn.onclick = () => { if(v.paused) safePlay(); else v.pause(); };
document.getElementById('rewBtn').onclick = () => seekBy(-10);
document.getElementById('fwdBtn').onclick = () => seekBy(10);
document.getElementById('nextBtn').onclick = () => send({ evt:'nextEpisode' });
qualityBtn.onclick = () => { renderQualityMenu(); toggleMenu(qualityMenu); };
upscaleBtn.onclick = () => toggleMenu(upscaleMenu);
speedBtn.onclick = () => toggleMenu(speedMenu);
aspectBtn.onclick = () => toggleMenu(aspectMenu);
dmBtn.onclick = () => toggleMenu(dmMenu);
document.getElementById('shotBtn').onclick = captureSnapshot;
fsBtn.onclick = () => send({ evt:'toggleFullscreen' });

upscaleMenu.querySelectorAll('[data-up]').forEach(b => b.onclick = () => { setUpscaleMode(b.dataset.up, true); closeMenus(); });
speedMenu.querySelectorAll('[data-sp]').forEach(b => b.onclick = () => { setSpeed(parseFloat(b.dataset.sp), true); closeMenus(); });
aspectMenu.querySelectorAll('[data-asp]').forEach(b => b.onclick = () => { applyAspectMode(b.dataset.asp, true); closeMenus(); });
dmToggleItem.onclick = () => {
  dmOn = !dmOn;
  dmBtn.classList.toggle('active', dmOn);
  dmToggleItem.textContent = `弹幕显示：${dmOn ? '开' : '关'}`;
  if(!dmOn) dmBox.innerHTML = '';
  send({ evt:'danmakuChanged', enabled:dmOn });
};
dmOpacity.oninput = () => { dmAlpha = parseInt(dmOpacity.value, 10) / 100; };
dmFont.oninput = () => { dmFontSize = parseInt(dmFont.value, 10); };
dmMenu.querySelectorAll('[data-area]').forEach(b => b.onclick = () => {
  dmAreaPct = parseInt(b.dataset.area, 10);
  dmMenu.querySelectorAll('[data-area]').forEach(x => x.classList.toggle('active', x === b));
});

muteBtn.onclick = () => { v.muted = !v.muted; volSlider.value = v.muted ? '0' : String(Math.round(v.volume * 100)); updateVolTrack(); showOsd(v.muted ? '已静音' : `音量 ${Math.round(v.volume*100)}%`); };
volSlider.oninput = () => { v.volume = parseInt(volSlider.value, 10) / 100; v.muted = v.volume === 0; updateVolTrack(); };

function scrubTo(clientX){
  const rect = progWrap.getBoundingClientRect();
  const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
  if(isFinite(v.duration) && v.duration > 0){
    v.currentTime = ratio * v.duration;
    updateProgressUI();
  }
}
progWrap.addEventListener('mousedown', e => { scrubbing = true; scrubTo(e.clientX); });
window.addEventListener('mousemove', e => {
  if(scrubbing) scrubTo(e.clientX);
  if(e.target === progWrap || progWrap.contains(e.target)){
    const rect = progWrap.getBoundingClientRect();
    const ratio = Math.max(0, Math.min(1, (e.clientX - rect.left) / Math.max(1, rect.width)));
    progTip.style.left = (ratio * 100) + '%';
    progTip.textContent = fmt((v.duration||0) * ratio);
    progTip.style.display = 'block';
  } else {
    progTip.style.display = 'none';
  }
});
window.addEventListener('mouseup', () => { scrubbing = false; });

window.addEventListener('keydown', e => {
  if(e.code === 'Space'){ e.preventDefault(); if(v.paused) safePlay(); else v.pause(); }
  else if(e.code === 'ArrowLeft'){ e.preventDefault(); seekBy(e.shiftKey ? -15 : -5); }
  else if(e.code === 'ArrowRight'){
    e.preventDefault();
    if(e.repeat) return;
    if(e.shiftKey){ seekBy(15); return; }
    holdingRight = false;
    clearTimeout(holdTimer);
    holdTimer = setTimeout(() => {
      holdingRight = true;
      v.playbackRate = 2.0;
      speedHoldBadge.style.display = 'block';
    }, 320);
  }
  else if(e.code === 'ArrowUp'){ e.preventDefault(); v.muted=false; v.volume = Math.min(1, v.volume + 0.1); volSlider.value = String(Math.round(v.volume*100)); updateVolTrack(); showOsd(`音量 ${Math.round(v.volume*100)}%`); }
  else if(e.code === 'ArrowDown'){ e.preventDefault(); v.volume = Math.max(0, v.volume - 0.1); volSlider.value = String(Math.round(v.volume*100)); updateVolTrack(); showOsd(`音量 ${Math.round(v.volume*100)}%`); }
  else if(e.key === 's' || e.key === 'S'){ captureSnapshot(); }
  else if(e.key === 'f' || e.key === 'F'){ send({ evt:'toggleFullscreen' }); }
  else if(e.key === 'd' || e.key === 'D'){ dmToggleItem.click(); }
  else if(e.key === 'n' || e.key === 'N'){ send({ evt:'nextEpisode' }); }
  else if(e.key === 'Escape'){ send({ evt:'exitFullscreen' }); }
});
window.addEventListener('keyup', e => {
  if(e.code === 'ArrowRight'){
    clearTimeout(holdTimer);
    if(holdingRight){
      holdingRight = false;
      v.playbackRate = userSpeed;
      speedHoldBadge.style.display = 'none';
    } else if(!e.shiftKey){
      seekBy(5);
    }
  }
});

if(window.chrome && window.chrome.webview){
  window.chrome.webview.addEventListener('message', e => {
    const m = e.data;
    if(!m || !m.cmd) return;
    if(m.cmd === 'load') loadStream(m);
    else if(m.cmd === 'stop') stopMedia();
    else if(m.cmd === 'toggle') { if(v.paused) safePlay(); else v.pause(); }
    else if(m.cmd === 'pause') { v.pause(); }
    else if(m.cmd === 'skip') { seekBy(m.sec || 85); }
    else if(m.cmd === 'seek') { seekBy(m.sec || 10); }
    else if(m.cmd === 'speed') { setSpeed(m.value || 1.0, false); }
    else if(m.cmd === 'upscale') { setUpscaleMode(m.mode || 'off', false); }
    else if(m.cmd === 'aspect') { applyAspectMode(m.mode || 'contain', false); }
    else if(m.cmd === 'snapshot') { captureSnapshot(); }
    else if(m.cmd === 'lines') { currentLines = m.items || []; renderQualityMenu(); }
    else if(m.cmd === 'toast') { showOsd(m.text || ''); }
    else if(m.cmd === 'danmaku') { dmItems = m.items || []; dmShown.clear(); }
    else if(m.cmd === 'danmakuToggle') {
      dmOn = !!m.enabled;
      dmBtn.classList.toggle('active', dmOn);
      dmToggleItem.textContent = `弹幕显示：${dmOn ? '开' : '关'}`;
      if(!dmOn) dmBox.innerHTML='';
    }
  });
}

setSpeed(1.0, false);
applyAspectMode('contain', false);
updateVolTrack();
send({ evt:'ready', hasHls: !!(window.Hls && Hls.isSupported()), secure: window.isSecureContext });
</script>
</body>
</html>
""";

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
