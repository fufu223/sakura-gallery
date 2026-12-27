using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using PrismShelf.Atelier;

namespace PrismShelf.Features.Anime;

/// <summary>选集格轻量绑定项。</summary>
internal sealed record AnimeEpisodeButtonItem(int Index, string Label, string Title, string? ActiveTag);

/// <summary>
/// 嵌入式在线多源放映室。内嵌微软官方 WebView2 + 离线 <c>hls.min.js</c>，
/// 支持 HLS (.m3u8) / MP4 硬解播放、多源多线路同进度无缝切换、倍速、跳过 OP 与轻量弹幕。
/// </summary>
public partial class AnimePlayerView : UserControl
{
    private const int MaxAutoFailoverAttempts = 8;
    private const int LoadWatchdogSeconds = 10;
    private static readonly double[] SpeedSteps = [1.0, 1.25, 1.5, 2.0];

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
    private bool webViewReady;
    private bool webViewFailed;
    private bool disposed;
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

    /// <summary>同步主窗口当前晴空 / 星夜外观资源。</summary>
    internal void SyncThemeResources(ResourceDictionary hostResources)
    {
        foreach (string key in new[]
        {
            "CardBg", "CardSoftBg", "CelBorderBrush", "CelShadowBrush", "InkPrimary", "InkSecondary",
            "InkMuted", "BrandBlue", "BrandInk", "BrandTint", "SakuraPink", "CelYellow", "CelYellowInk", "Hairline",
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
        DanmakuToggleBtn.Content = danmakuEnabled ? "弹幕：开" : "弹幕：关";
        SpeedBtn.Content = $"倍速 {playbackSpeed:0.##}x";
        UpdateTabChrome(showSources: true);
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
        lastPersistedSecond = -1;
        failedStreamUrls.Clear();
        CancelWatchdog();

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

    /// <summary>刷新当前源站测速与线路显示。</summary>
    internal void RefreshSourceList() => RenderSourceCards();

    /// <summary>关闭播放器时保存断点并暂停播放。</summary>
    internal void LeavePlayer()
    {
        loadCts?.Cancel();
        CancelWatchdog();
        PersistProgress();
        if (webViewReady && !webViewFailed)
        {
            PostPlayerMessage(new { cmd = "pause" });
        }
        isPlaying = false;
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
        if (activeLine is not null && dispatchedLoadId != loadGeneration)
        {
            DispatchLoadMessage(activeLine, loadGeneration, currentPosition);
            StartLoadWatchdog(loadGeneration, activeLine);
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

        HudSourceText.Text = $"{line.SourceName} · {line.QualityLabel} · {line.LatencyMs}ms ▾";
        HudLatencyDot.Fill = new SolidColorBrush(LatencyColor(line.LatencyMs));
        RenderSourceCards();
        PlaybackStarted?.Invoke(this, EventArgs.Empty);

        if (webViewReady && !webViewFailed)
        {
            string body = line.IsWebPage
                ? "正在加载源站网页播放器…"
                : "正在连接开源直链并缓冲首帧，超时将自动切换备用线路";
            ShowNotice($"正在加载 {line.SourceName} · {line.LineName}…", body, showRetry: false);
            DispatchLoadMessage(line, gen, resumePosition);
            StartLoadWatchdog(gen, line);
            isPlaying = false;
            PlayPauseBtn.Content = "播放";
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
                if (activeLine is not null && dispatchedLoadId != loadGeneration)
                {
                    DispatchLoadMessage(activeLine, loadGeneration, currentPosition);
                    StartLoadWatchdog(loadGeneration, activeLine);
                }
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
                    PlayerNoticeOverlay.Visibility = Visibility.Collapsed;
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
                    PlayPauseBtn.Content = "暂停";
                    break;
                case "progress":
                    currentPosition = root.TryGetProperty("time", out var tEl) && tEl.TryGetDouble(out double t) ? t : currentPosition;
                    double prevDur = currentDuration;
                    currentDuration = root.TryGetProperty("duration", out var dEl) && dEl.TryGetDouble(out double d) && d > 0 ? d : currentDuration;
                    isPlaying = root.TryGetProperty("playing", out var pEl) && pEl.ValueKind == JsonValueKind.True;
                    PlayPauseBtn.Content = isPlaying ? "暂停" : "播放";
                    if (currentDuration > 0 || currentPosition > 0.1)
                    {
                        CancelWatchdog();
                        PlayerNoticeOverlay.Visibility = Visibility.Collapsed;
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
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(11, 10, 11, 10),
                Margin = new Thickness(0, 0, 0, 10),
            };
            card.SetResourceReference(Border.BackgroundProperty, isActiveSource ? "BrandTint" : "CardSoftBg");
            card.SetResourceReference(Border.BorderBrushProperty, isActiveSource ? "BrandBlue" : "CelBorderBrush");

            var stack = new StackPanel();
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var msText = new TextBlock
            {
                Text = first.LatencyMs >= 999 ? "超时" : $"{first.LatencyMs} ms",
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
            var nameText = new TextBlock { Text = first.SourceName, FontSize = 12.5, FontWeight = FontWeights.Bold };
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
        PlayerNoticeOverlay.Visibility = Visibility.Visible;
    }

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
        ms < 70 ? Color.FromRgb(0x10, 0xB9, 0x81) :
        ms < 120 ? Color.FromRgb(0xF5, 0x9E, 0x0B) :
        Color.FromRgb(0xFF, 0x3B, 0x7F);

    private static string FormatTime(double seconds)
    {
        int s = Math.Max(0, (int)Math.Round(seconds));
        return $"{s / 60}:{s % 60:00}";
    }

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
  html, body { margin:0; padding:0; width:100%; height:100%; background:#070910; overflow:hidden; font-family:"Microsoft YaHei UI",sans-serif; }
  video { width:100%; height:100%; object-fit:contain; background:#070910; }
  #dm { position:absolute; inset:48px 0 60px 0; pointer-events:none; overflow:hidden; }
  .dm-item { position:absolute; white-space:nowrap; font-size:18px; font-weight:700; text-shadow:0 1px 4px rgba(0,0,0,0.92); will-change:transform; }
  iframe { width:100%; height:100%; border:none; background:#070910; display:none; }
</style>
<script src="hls.min.js"></script>
</head>
<body>
  <video id="v" controls autoplay playsinline referrerpolicy="no-referrer"></video>
  <iframe id="web" allowfullscreen allow="autoplay; fullscreen; encrypted-media" referrerpolicy="no-referrer"></iframe>
  <div id="dm"></div>
  <script>
    const v = document.getElementById('v');
    const web = document.getElementById('web');
    const dmBox = document.getElementById('dm');
    let hls = null, dmItems = [], dmOn = true, dmShown = new Set();
    let activeLoadId = 0, lastProgressSent = 0, mediaRecoveredOnce = false, isWebMode = false;

    function send(obj){ if(window.chrome && window.chrome.webview) window.chrome.webview.postMessage(obj); }

    v.addEventListener('playing', () => {
      if(isWebMode) return;
      send({ evt:'playing', loadId:activeLoadId, duration:isFinite(v.duration) ? v.duration : 0 });
    });
    v.addEventListener('canplay', () => {
      if(isWebMode || v.readyState < 2) return;
      send({ evt:'playing', loadId:activeLoadId, duration:isFinite(v.duration) ? v.duration : 0 });
    });
    v.addEventListener('waiting', () => {
      if(isWebMode) return;
      send({ evt:'buffering', loadId:activeLoadId });
    });
    v.addEventListener('timeupdate', () => {
      if(isWebMode) return;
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
      const code = v.error ? v.error.code : 0;
      send({ evt:'error', loadId:activeLoadId, reason:`VIDEO_ERR_${code}` });
    });

    function spawnDm(text, color){
      const el = document.createElement('span');
      el.className = 'dm-item';
      el.textContent = text;
      el.style.color = color;
      el.style.top = (6 + (Math.random()*70)) + '%';
      el.style.left = '100%';
      dmBox.appendChild(el);
      const w = dmBox.clientWidth || 900;
      const anim = el.animate([{ transform:'translateX(0)' }, { transform:`translateX(-${w + 480}px)` }], { duration:7200, easing:'linear' });
      anim.onfinish = () => el.remove();
    }

    function safePlay(){
      const p = v.play();
      if(p && p.catch){
        p.catch(() => {
          v.muted = true;
          v.play().catch(()=>{});
        });
      }
    }

    function loadStream(msg){
      activeLoadId = msg.loadId || 0;
      mediaRecoveredOnce = false;
      lastProgressSent = 0;
      dmShown.clear();
      if(hls){ hls.destroy(); hls = null; }
      web.onload = null;

      if(msg.isWebPage){
        isWebMode = true;
        v.pause(); v.removeAttribute('src'); v.load(); v.style.display='none';
        web.style.display='block';
        const thisLoadId = activeLoadId;
        web.onload = () => {
          if(thisLoadId !== activeLoadId) return;
          send({ evt:'playing', loadId:thisLoadId, isWebPage:true });
        };
        web.src = msg.url;
        return;
      }

      isWebMode = false;
      web.style.display='none'; web.src='about:blank';
      v.style.display='block';
      v.muted = false;
      v.pause(); v.removeAttribute('src'); v.load();
      send({ evt:'loading', loadId:activeLoadId, detail:'正在连接视频流…' });

      const thisLoadId = activeLoadId;
      const resumeAt = msg.resumeAt || 0;
      const start = () => {
        if(thisLoadId !== activeLoadId) return;
        if(resumeAt > 0.5) { try { v.currentTime = resumeAt; } catch(e){} }
        v.playbackRate = msg.speed || 1.0;
        safePlay();
      };

      if(msg.url.toLowerCase().includes('.m3u8') && window.Hls && Hls.isSupported()){
        hls = new Hls({
          enableWorker: true,
          lowLatencyMode: false,
          manifestLoadingTimeOut: 9000,
          manifestLoadingMaxRetry: 1,
          levelLoadingTimeOut: 9000,
          levelLoadingMaxRetry: 1,
          fragLoadingTimeOut: 12000,
          fragLoadingMaxRetry: 2,
        });
        hls.on(Hls.Events.MANIFEST_PARSED, start);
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
        hls.loadSource(msg.url);
        hls.attachMedia(v);
      } else {
        v.src = msg.url;
        v.addEventListener('loadedmetadata', start, { once:true });
      }
    }

    if(window.chrome && window.chrome.webview){
      window.chrome.webview.addEventListener('message', e => {
        const m = e.data;
        if(!m || !m.cmd) return;
        if(m.cmd === 'load') loadStream(m);
        else if(m.cmd === 'toggle') { if(v.paused) safePlay(); else v.pause(); }
        else if(m.cmd === 'pause') { v.pause(); }
        else if(m.cmd === 'skip') { v.currentTime = Math.min(isFinite(v.duration) ? v.duration : 9999, (v.currentTime||0) + (m.sec||85)); }
        else if(m.cmd === 'speed') { v.playbackRate = m.value || 1.0; }
        else if(m.cmd === 'danmaku') { dmItems = m.items || []; dmShown.clear(); }
        else if(m.cmd === 'danmakuToggle') { dmOn = !!m.enabled; if(!dmOn) dmBox.innerHTML=''; }
      });
    }

    send({ evt:'ready', hasHls: !!(window.Hls && Hls.isSupported()), secure: window.isSecureContext });
  </script>
</body>
</html>
""";

    private void TabEpisodesClick(object sender, RoutedEventArgs e) => UpdateTabChrome(showSources: false);
    private void TabSourcesClick(object sender, RoutedEventArgs e) => UpdateTabChrome(showSources: true);
    private void OpenSourcesTabClick(object sender, RoutedEventArgs e) => UpdateTabChrome(showSources: true);
    private void PlayPauseClick(object sender, RoutedEventArgs e) => PostPlayerMessage(new { cmd = "toggle" });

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
        StatusMessage?.Invoke(this, "已完成全源站延迟测速");
    }
}
