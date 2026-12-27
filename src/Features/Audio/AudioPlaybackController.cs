using System.Windows;
using System.Windows.Threading;
using PrismShelf.Features.Audio.Engine;

namespace PrismShelf.Features.Audio;

/// <summary>
/// UI 线程原声播放控制器。封装 <see cref="NAudioEngine"/>（48kHz 无缝播控、10 段 EQ、
/// ReplayGain、WASAPI 设备切换与 6 路内存氛围混音）、A-B 区间循环与定时休眠平滑淡出；
/// 无物理声卡时通过虚拟时钟安全降级。
/// </summary>
internal sealed class AudioPlaybackController : IDisposable
{
    private readonly NAudioEngine engine = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    private readonly Random rng = new();

    private IReadOnlyList<AudioTrack> queue = [];
    private int volume = 76;
    private bool isMuted;
    private AudioPlayMode playMode = AudioPlayMode.Loop;
    private DateTimeOffset? sleepDeadline;
    private bool sleepAfterTrack;
    private double fadeFactor = 1.0;
    private bool disposed;

    public AudioPlaybackController()
    {
        engine.StatusMessage += (_, msg) => dispatcher.BeginInvoke(() =>
        {
            if (!disposed) StatusMessage?.Invoke(this, msg);
        });
        engine.Ambient.StateChanged += (_, _) =>
        {
            engine.EnsureAmbientOutput();
        };
        engine.Queue.ResolveNextTrackPath = ResolveNextTrackPath;
        engine.Queue.TrackTransitioned += (nextPath, actualDur) =>
            dispatcher.BeginInvoke(() => OnGaplessTransitioned(nextPath, actualDur));
        engine.Queue.QueueEnded += () =>
            dispatcher.BeginInvoke(OnQueueEnded);

        ApplyVolume();
        timer.Tick += (_, _) => OnTick();
    }

    public AmbientMixerProvider Ambient => engine.Ambient;
    public AudioTrack? CurrentTrack { get; private set; }
    public bool IsPlaying { get; private set; }
    public TimeSpan Position { get; private set; }
    public TimeSpan Duration { get; private set; }
    public TimeSpan? LoopA { get; private set; }
    public TimeSpan? LoopB { get; private set; }
    public bool HasActiveSession => CurrentTrack is not null;

    public AudioPlayMode PlayMode
    {
        get => playMode;
        set
        {
            playMode = value;
            engine.Queue.InvalidatePreload();
        }
    }

    public string OutputDeviceId => engine.OutputDeviceId;
    public bool WasapiExclusive => engine.WasapiExclusive;
    public double CrossfadeSeconds => engine.Queue.CrossfadeSeconds;
    public bool ReplayGainEnabled => engine.ReplayGain.Enabled;
    public bool EqEnabled => engine.Equalizer.Enabled;
    public double[] EqBands => engine.Equalizer.GetBands();

    public int Volume
    {
        get => volume;
        set
        {
            volume = Math.Clamp(value, 0, 100);
            if (volume > 0) isMuted = false;
            ApplyVolume();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsMuted
    {
        get => isMuted;
        set
        {
            isMuted = value;
            ApplyVolume();
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string SleepLabel
    {
        get
        {
            if (sleepAfterTrack) return "本曲结束";
            if (sleepDeadline is not { } end) return "";
            var remain = end - DateTimeOffset.UtcNow;
            if (remain <= TimeSpan.Zero) return "";
            return remain.TotalMinutes >= 1 ? $"{Math.Ceiling(remain.TotalMinutes):0}m" : $"{Math.Ceiling(remain.TotalSeconds):0}s";
        }
    }

    public event EventHandler? StateChanged;
    public event EventHandler<string>? StatusMessage;

    public IReadOnlyList<AudioOutputDeviceInfo> ListOutputDevices() => NAudioEngine.ListOutputDevices();

    /// <summary>从 <c>atelier.json</c> 恢复音频引擎偏好（音量、输出设备、EQ、交叉淡入与 ReplayGain）。</summary>
    public void ApplyPreferences(AudioPreferences prefs)
    {
        volume = Math.Clamp(prefs.Volume, 0, 100);
        isMuted = prefs.Muted;
        playMode = prefs.PlayMode;
        engine.Queue.CrossfadeSeconds = prefs.CrossfadeSeconds;
        engine.ReplayGain.Enabled = prefs.ReplayGainEnabled;
        engine.Equalizer.SetAllBands(prefs.EqBands);
        engine.Equalizer.Enabled = prefs.EqEnabled;
        engine.SetOutputDevice(prefs.OutputDeviceId, prefs.WasapiExclusive);
        engine.Ambient.LoadConfigs(prefs.AmbientChannels, startPlayers: false);
        ApplyVolume();
    }

    public void SetOutputDevice(string? deviceId, bool exclusive)
    {
        engine.SetOutputDevice(deviceId, exclusive);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetCrossfade(double seconds)
    {
        engine.Queue.CrossfadeSeconds = Math.Clamp(seconds, 0, 8);
        engine.Queue.InvalidatePreload();
    }

    public void SetReplayGain(bool enabled)
    {
        engine.ReplayGain.Enabled = enabled;
    }

    public void SetEqEnabled(bool enabled)
    {
        engine.Equalizer.Enabled = enabled;
    }

    public void SetEqBand(int index, double gainDb)
    {
        engine.Equalizer.SetBand(index, gainDb);
    }

    public void SetEqAllBands(IReadOnlyList<double> bands)
    {
        engine.Equalizer.SetAllBands(bands);
    }

    /// <summary>设置当前播放队列（通常为整张原声馆或当前专辑曲目）。</summary>
    public void SetQueue(IReadOnlyList<AudioTrack> tracks)
    {
        queue = tracks;
        engine.Queue.InvalidatePreload();
    }

    /// <summary>播放指定专辑的首轨；若正在播放该专辑则切换暂停/继续。</summary>
    public void PlayAlbum(AudioAlbum album)
    {
        if (album.Tracks.Count == 0) return;
        if (CurrentTrack is not null && string.Equals(CurrentTrack.AlbumId, album.Id, StringComparison.OrdinalIgnoreCase))
        {
            TogglePlay();
            return;
        }
        PlayTrack(album.Tracks[0]);
    }

    /// <summary>准备并定位到指定曲目与断点，但保持暂停待播（用于启动断点续播恢复）。</summary>
    internal void PrepareTrack(AudioTrack track, TimeSpan position)
    {
        if (disposed) return;
        CurrentTrack = track;
        Duration = track.Duration > TimeSpan.Zero ? track.Duration : TimeSpan.FromMinutes(3);
        TimeSpan clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
        Position = clamped;
        LoopA = null;
        LoopB = null;
        IsPlaying = false;
        if (engine.LoadTrack(track, clamped, out var actualDur, out _) && actualDur > TimeSpan.Zero)
        {
            Duration = actualDur;
            if (Position > Duration) Position = Duration;
        }
        ApplyVolume();
        SyncTimer();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>立即加载并播放指定曲目。</summary>
    public void PlayTrack(AudioTrack track)
    {
        if (disposed) return;
        CurrentTrack = track;
        Position = TimeSpan.Zero;
        Duration = track.Duration > TimeSpan.Zero ? track.Duration : TimeSpan.FromMinutes(3);
        LoopA = null;
        LoopB = null;
        fadeFactor = 1.0;
        Ambient.SetFadeFactor(1.0);

        if (!engine.LoadTrack(track, TimeSpan.Zero, out var actualDur, out string? error))
        {
            IsPlaying = false;
            StatusMessage?.Invoke(this, $"无法解码当前音轨：{error ?? "格式不受支持"}");
            SyncTimer();
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (actualDur > TimeSpan.Zero) Duration = actualDur;
        ApplyVolume();
        engine.Play();
        IsPlaying = true;
        SyncTimer();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>切换当前曲目的播放与暂停状态。</summary>
    public void TogglePlay()
    {
        if (disposed) return;
        if (CurrentTrack is null)
        {
            if (queue.Count > 0) PlayTrack(queue[0]);
            return;
        }
        if (IsPlaying) Pause();
        else Resume();
    }

    public void Pause()
    {
        if (disposed || !IsPlaying) return;
        engine.Pause();
        IsPlaying = false;
        Position = engine.Position;
        SyncTimer();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Resume()
    {
        if (disposed || CurrentTrack is null) return;
        if (!engine.Queue.HasStream)
        {
            PlayTrack(CurrentTrack);
            return;
        }
        ApplyVolume();
        engine.Play();
        IsPlaying = true;
        SyncTimer();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>切到上一首曲目。</summary>
    public void Previous() => Step(-1);

    /// <summary>切到下一首曲目。</summary>
    public void Next() => Step(1);

    /// <summary>随机漫游至队列中的另一首曲目。</summary>
    public void PlayRandom()
    {
        if (queue.Count == 0) return;
        if (queue.Count == 1)
        {
            PlayTrack(queue[0]);
            return;
        }
        int curIdx = CurrentTrack is null ? -1 : FindQueueIndex(CurrentTrack.FilePath);
        int nextIdx = curIdx;
        for (int tries = 0; tries < 5 && nextIdx == curIdx; tries++)
        {
            nextIdx = rng.Next(queue.Count);
        }
        PlayTrack(queue[nextIdx]);
    }

    /// <summary>跳转到指定时间位置。</summary>
    public void Seek(TimeSpan position)
    {
        if (CurrentTrack is null) return;
        var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
        Position = clamped;
        engine.Seek(clamped);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>循环切换播放模式（列表循环 → 单曲循环 → 随机漫游）。</summary>
    public void CyclePlayMode()
    {
        PlayMode = playMode switch
        {
            AudioPlayMode.Loop => AudioPlayMode.Single,
            AudioPlayMode.Single => AudioPlayMode.Shuffle,
            _ => AudioPlayMode.Loop,
        };
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>三段式 A-B 区间循环打点：设 A → 设 B → 清除。</summary>
    public void CycleAbLoop()
    {
        if (CurrentTrack is null) return;
        if (LoopA is null)
        {
            LoopA = Position;
            StatusMessage?.Invoke(this, $"已设循环起点 A = {AudioLyricLine.FormatDuration(LoopA.Value)}");
        }
        else if (LoopB is null)
        {
            var end = Position > LoopA.Value + TimeSpan.FromSeconds(2)
                ? Position
                : TimeSpan.FromSeconds(Math.Min(Duration.TotalSeconds, LoopA.Value.TotalSeconds + 15));
            LoopB = end;
            StatusMessage?.Invoke(this, $"A-B 循环：{AudioLyricLine.FormatDuration(LoopA.Value)} ~ {AudioLyricLine.FormatDuration(LoopB.Value)}");
        }
        else
        {
            LoopA = null;
            LoopB = null;
            StatusMessage?.Invoke(this, "已清除 A-B 区间循环");
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>设定定时休眠，支持倒计时分钟或本曲结束停止（结束前 10 秒平滑淡出）。</summary>
    public void SetSleepTimer(int? minutes, bool afterCurrentTrack = false)
    {
        sleepAfterTrack = afterCurrentTrack;
        sleepDeadline = minutes is > 0 ? DateTimeOffset.UtcNow.AddMinutes(minutes.Value) : null;
        fadeFactor = 1.0;
        Ambient.SetFadeFactor(1.0);
        engine.Queue.InvalidatePreload();
        ApplyVolume();
        StatusMessage?.Invoke(this, afterCurrentTrack ? "已设定：本曲结束后休眠" :
            minutes is > 0 ? $"已设定：{minutes} 分钟后平滑淡出休眠" : "已关闭定时休眠");
        SyncTimer();
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private string? ResolveNextTrackPath(string fromPath)
    {
        if (sleepAfterTrack || queue.Count == 0) return null;
        if (playMode == AudioPlayMode.Single) return fromPath;
        if (playMode == AudioPlayMode.Shuffle && queue.Count > 1)
        {
            int cur = FindQueueIndex(fromPath);
            int idx = cur;
            for (int t = 0; t < 5 && idx == cur; t++) idx = rng.Next(queue.Count);
            return queue[idx].FilePath;
        }
        int curIdx = FindQueueIndex(fromPath);
        int nextIdx = (curIdx + 1) % queue.Count;
        return queue[nextIdx].FilePath;
    }

    private void OnGaplessTransitioned(string nextPath, TimeSpan actualDuration)
    {
        if (disposed) return;
        var nextTrack = queue.FirstOrDefault(t => string.Equals(t.FilePath, nextPath, StringComparison.OrdinalIgnoreCase));
        if (nextTrack is not null)
        {
            CurrentTrack = nextTrack;
            engine.ReplayGain.SetTrackGain(nextTrack.ReplayGainTrackDb, nextTrack.ReplayGainTrackPeak);
        }
        Duration = actualDuration > TimeSpan.Zero ? actualDuration : (nextTrack?.Duration ?? Duration);
        Position = engine.Position;
        LoopA = null;
        LoopB = null;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnQueueEnded()
    {
        if (disposed) return;
        if (sleepAfterTrack)
        {
            sleepAfterTrack = false;
            IsPlaying = false;
            engine.Pause();
            Ambient.PauseAll();
            SyncTimer();
            StatusMessage?.Invoke(this, "本曲已结束，原声与氛围声已休眠。");
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (playMode == AudioPlayMode.Single && CurrentTrack is not null)
        {
            Seek(TimeSpan.Zero);
            Resume();
            return;
        }
        Step(1);
    }

    private void Step(int dir)
    {
        if (queue.Count == 0) return;
        if (playMode == AudioPlayMode.Shuffle)
        {
            PlayRandom();
            return;
        }
        int idx = CurrentTrack is null ? 0 : FindQueueIndex(CurrentTrack.FilePath);
        int nextIdx = (idx + dir + queue.Count) % queue.Count;
        PlayTrack(queue[nextIdx]);
    }

    private int FindQueueIndex(string filePath)
    {
        for (int i = 0; i < queue.Count; i++)
        {
            if (string.Equals(queue[i].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return 0;
    }

    private void OnTick()
    {
        bool changed = false;
        if (IsPlaying && CurrentTrack is not null)
        {
            Position = engine.Position;
            var dur = engine.Duration;
            if (dur > TimeSpan.Zero) Duration = dur;

            if (LoopA is { } a && LoopB is { } b && Position >= b)
            {
                Seek(a);
            }
            changed = true;
        }

        if (sleepDeadline is { } deadline)
        {
            var remain = deadline - DateTimeOffset.UtcNow;
            if (remain <= TimeSpan.Zero)
            {
                sleepDeadline = null;
                fadeFactor = 1.0;
                IsPlaying = false;
                engine.Pause();
                Ambient.PauseAll();
                Ambient.SetFadeFactor(1.0);
                ApplyVolume();
                SyncTimer();
                StatusMessage?.Invoke(this, "定时休眠已触发，晚安。");
                changed = true;
            }
            else if (remain.TotalSeconds <= 10)
            {
                fadeFactor = Math.Clamp(remain.TotalSeconds / 10.0, 0, 1);
                Ambient.SetFadeFactor(fadeFactor);
                ApplyVolume();
                changed = true;
            }
        }

        if (changed)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void SyncTimer()
    {
        bool shouldTick = !disposed && (IsPlaying || sleepDeadline is not null);
        if (shouldTick)
        {
            if (!timer.IsEnabled) timer.Start();
        }
        else if (timer.IsEnabled)
        {
            timer.Stop();
        }
    }

    private void ApplyVolume()
    {
        engine.Volume.Volume01 = volume / 100f;
        engine.Volume.Muted = isMuted;
        engine.Volume.FadeFactor = (float)fadeFactor;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        engine.Dispose();
    }
}
