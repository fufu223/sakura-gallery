using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Features.Anime;

public partial class AnimePlayerView
{
    private const int MaxAutoFailoverAttempts = 3;
    private const int LoadWatchdogSeconds = 8;
    private static readonly TimeSpan StartupBudget = TimeSpan.FromSeconds(20);
    private readonly Stopwatch startupClock = new();
    private readonly Stopwatch openClock = new();
    private readonly Dictionary<(string Id, int Episode), (long Until, AnimeStreamLine Line)> recentLines = [];
    private int sourceRevision;
    private Task? shellInitialization;
    private CancellationTokenSource? mediaCts;
    private bool routePaused;
    private bool resolving;
    private bool startupStopped;
    private bool firstFrame;
    private bool danmakuRequested;
    private string lastFailure = "";

    /// <summary>源站解析或测速完成后通知目录刷新可达数。</summary>
    internal event EventHandler? SourceHealthChanged;

    /// <summary>立即展示选集占位；分集、线路和共享播放内核独立加载，后两者就绪时即可起播。</summary>
    internal async Task OpenAsync(AnimeSubject target, int episodeIndex)
    {
        if (disposed) return;
        if (activeLine is not null) PersistProgress();
        EndSession();
        if (webViewFailed) ReclaimWebViewIfIdle();
        loadCts = new CancellationTokenSource();
        var token = loadCts.Token;
        openClock.Restart();
        routePaused = false;
        subject = target;
        currentEpisode = Math.Max(1, episodeIndex);
        currentPosition = store?.GetAnimeProgress(target.Id) is { } rec && rec.EpisodeIndex == currentEpisode
            ? rec.PositionSeconds : 0;
        currentDuration = 0;
        videoWidth = 0;
        videoHeight = 0;
        lastPersistedSecond = -1;
        availableLines = [];
        failedStreamUrls.Clear();
        ResetAttempts();
        danmakuRequested = false;
        resolving = true;
        UpdateQualityBadge();
        HudTitleText.Text = $"{target.Title} · 第 {currentEpisode:00} 集";
        HudSourceText.Text = "正在检索资源…";
        ContextChanged?.Invoke(this, HudTitleText.Text);
        ShowNotice("正在进入放映室…", "正在准备播放内核并查找本集线路");
        UpdateTabChrome(showSources: true);
        RenderEpisodes(target);
        RenderSourceCards();

        // 让标题与返回入口先完成一次布局，不能让冷启动的壳页资源复制占住点击事件。
        await Dispatcher.Yield(DispatcherPriority.Background);
        if (token.IsCancellationRequested) return;
        var sources = store?.AnimeSettings.Sources.Where(s => s.Enabled).ToArray() ?? [];
        int revision = SourceRevision(sources);
        if (sourceRevision != revision)
        {
            recentLines.Clear();
            sourceRevision = revision;
        }
        if (recentLines.TryGetValue((target.Id, currentEpisode), out var cached) && cached.Until > Environment.TickCount64)
        {
            availableLines = [cached.Line];
            RenderSourceCards();
        }
        try
        {
            // 汇合仅用于收尾和观察异常；壳页或候选任一就绪都会触发选线，不在汇合点起播。
            await Task.WhenAll(RefreshEpisodesAsync(target, token), ResolveAsync(target, currentEpisode, sources, token),
                PrepareShellAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private static int SourceRevision(IEnumerable<AnimeRuleSource> sources)
    {
        var hash = new HashCode();
        hash.Add(AnimeNetwork.Version);
        foreach (var source in sources)
        {
            hash.Add((source.Id, source.Kind, source.ApiUrl, source.RuleJson));
        }
        return hash.ToHashCode();
    }

    private async Task PrepareShellAsync(CancellationToken token)
    {
        // 切集只取消等待者，不重复创建 WebView2，也不让旧集向新壳页派发加载命令。
        shellInitialization ??= EnsureWebViewAsync();
        await shellInitialization.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        if (!webViewReady || webViewFailed) return;
        AppLogger.Info($"番剧播放内核就绪 +{openClock.ElapsedMilliseconds}ms");
        RenderSourceCards();
        OnWebViewShellReady();
        TryStartCandidate();
    }

    private async Task RefreshEpisodesAsync(AnimeSubject target, CancellationToken token)
    {
        if (catalog is null) return;
        void UpdateEpisodes(IReadOnlyList<AnimeEpisode> episodes)
        {
            if (token.IsCancellationRequested || episodes.Count == 0) return;
            subject = target with { Episodes = episodes };
            RenderEpisodes(subject);
        }

        try
        {
            var episodes = await catalog.GetEpisodesAsync(target.Id, token, UpdateEpisodes);
            if (token.IsCancellationRequested) return;
            if (episodes.Count > 0)
            {
                UpdateEpisodes(episodes);
                return;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException or InvalidDataException)
        {
            if (token.IsCancellationRequested) return;
        }
        if (target.Episodes.Count == 0) EpisodesHintText.Text = $"第 {currentEpisode:00} 集 · 暂无分集详情";
    }

    private async Task ResolveAsync(AnimeSubject target, int episode, AnimeRuleSource[] sources, CancellationToken token)
    {
        int completed = 0;
        try
        {
            await foreach (var lines in AnimeSourceEngine.ResolveEpisodeLinesStreamAsync(target, episode, sources, token))
            {
                token.ThrowIfCancellationRequested();
                completed++;
                if (activeLine is null && !startupStopped)
                {
                    HudSourceText.Text = $"检索线路 · {completed}/{sources.Length}";
                }
                if (lines.Count == 0) continue;
                if (availableLines.Count == 0) AppLogger.Info($"番剧首批候选 +{openClock.ElapsedMilliseconds}ms");
                availableLines = availableLines.Concat(lines).Where(IsSourceEnabled)
                    .DistinctBy(l => (l.SourceId, l.StreamUrl)).ToArray();
                RenderSourceCards();
                PushLinesToShell();
                TryStartCandidate();
            }
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                resolving = false;
                if (availableLines.Count == 0) RenderSourceCards();
                SourceHealthChanged?.Invoke(this, EventArgs.Empty);
                TryStartCandidate();
            }
        }
    }

    private bool IsSourceEnabled(AnimeStreamLine line) =>
        store?.AnimeSettings.Sources.Any(s => s.Enabled && s.Id == line.SourceId) == true;

    private void TryStartCandidate()
    {
        if (routePaused || startupStopped || activeLine is not null || !webViewReady || webViewFailed || loadCts is null) return;
        string? preferred = store?.AnimeSettings.PreferredSourceId;
        var next = availableLines.Where(l => IsSourceEnabled(l) && !failedStreamUrls.Contains(l.StreamUrl))
            .Where(l => !l.IsWebPage || !resolving)
            .OrderBy(l => l.IsWebPage).ThenByDescending(l => l.SourceId == preferred).FirstOrDefault();
        if (startupClock.Elapsed >= StartupBudget || autoFailoverCount >= MaxAutoFailoverAttempts || (next is null && !resolving))
        {
            startupStopped = true;
            HudSourceText.Text = "选择线路 ▾";
            ShowNotice(lastFailure.Length == 0 ? "未找到本集可用线路" : "本次自动尝试已结束",
                lastFailure.Length == 0 ? "请检查网络与已启用的源站，或重新检索。" : $"{lastFailure}。可手动选择线路或重新检索。", true);
            return;
        }
        if (next is null)
        {
            ShowNotice("正在查找本集线路…", lastFailure.Length == 0 ? "等待源站返回匹配结果" : $"{lastFailure}，继续查找其他线路");
            return;
        }
        if (lastFailure.Length > 0) autoFailoverCount++;
        SwitchToLine(next, currentPosition, silent: true);
        if (lastFailure.Length > 0) StatusMessage?.Invoke(this, $"{lastFailure}，正在尝试 {next.SourceName}…");
    }

    private void ResetAttempts()
    {
        startupClock.Reset();
        startupStopped = false;
        autoFailoverCount = 0;
        lastFailure = "";
    }

    private void HandleLineFailure(int gen, string reason)
    {
        if (disposed || gen != loadGeneration || activeLine is null || subject is null) return;
        AppLogger.Info($"番剧线路加载失败，已尝试 {autoFailoverCount + 1} 条 +{openClock.ElapsedMilliseconds}ms");
        failedStreamUrls.Add(activeLine.StreamUrl);
        recentLines.Remove((subject.Id, currentEpisode));
        lastFailure = $"{activeLine.SourceName} 加载失败（{reason}）";
        StopLine();
        TryStartCandidate();
    }

    private void ConfirmPlayback()
    {
        if (activeLine is null || subject is null || firstFrame) return;
        firstFrame = true;
        CancelWatchdog();
        ResetAttempts();
        PlaybackStarted?.Invoke(this, EventArgs.Empty);
        AppLogger.Info($"番剧视频首帧 +{openClock.ElapsedMilliseconds}ms");
        if (recentLines.Count >= 32) recentLines.Remove(recentLines.MinBy(p => p.Value.Until).Key);
        recentLines[(subject.Id, currentEpisode)] = (Environment.TickCount64 + 180_000, activeLine);
        if (!danmakuRequested && loadCts is not null)
        {
            danmakuRequested = true;
            _ = LoadDanmakuAsync(subject.Title, currentEpisode, loadCts.Token);
        }
    }

    private async Task LoadDanmakuAsync(string title, int episode, CancellationToken token)
    {
        if (catalog is null || store is null) return;
        var prefs = store.AnimeSettings;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var items = await catalog.FetchDanmakuAsync(title, episode, prefs.DanmakuApiBase, prefs.DanmakuAppId,
                prefs.DanmakuAppSecret, budget.Token);
            if (budget.IsCancellationRequested || items.Count == 0) return;
            PostPlayerMessage(new
            {
                cmd = "danmaku",
                items = items.Select(d => new { t = d.TimeSeconds, text = d.Text, color = d.ColorHex, mode = d.Mode }),
            });
        }
        catch (Exception ex) when (ex is OperationCanceledException or UriFormatException or InvalidOperationException)
        {
            // 可选弹幕服务不可用时不影响视频。
        }
    }

    private void StopLine()
    {
        ++loadGeneration;
        CancelWatchdog();
        mediaCts?.Cancel();
        mediaCts?.Dispose();
        mediaCts = null;
        if (activeLine is not null) PostPlayerMessage(new { cmd = "stop" });
        activeLine = null;
        isPlaying = false;
        firstFrame = false;
        UpdateWebModeDockState(false);
    }

    private void EndSession()
    {
        loadCts?.Cancel();
        loadCts?.Dispose();
        loadCts = null;
        StopLine();
        PostPlayerMessage(new { cmd = "danmaku", items = Array.Empty<object>() });
    }
}
