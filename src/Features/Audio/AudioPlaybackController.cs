using System.Windows.Media;
using System.Windows.Threading;

namespace PrismShelf.Features.Audio;

/// <summary>
/// UI 线程原声播放控制器。封装 <see cref="MediaPlayer"/>、A-B 区间循环、定时休眠平滑淡出、
/// 播放队列与 <see cref="AmbientAudioEngine"/> 联动；在无声卡环境下依然安全降级不崩溃。
/// </summary>
internal sealed class AudioPlaybackController : IDisposable
{
    private readonly MediaPlayer player = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Random rng = new();

    private IReadOnlyList<AudioTrack> queue = [];
    private int volume = 76;
    private bool isMuted;
    private DateTimeOffset? sleepDeadline;
    private bool sleepAfterTrack;
    private double fadeFactor = 1.0;
    private bool disposed;

    public AudioPlaybackController()
    {
        Ambient = new AmbientAudioEngine();
        player.MediaOpened += (_, _) =>
        {
            if (player.NaturalDuration.HasTimeSpan && CurrentTrack is not null)
            {
                Duration = player.NaturalDuration.TimeSpan;
            }
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
        player.MediaEnded += (_, _) => HandleMediaEnded();
        player.MediaFailed += (_, e) =>
        {
            StatusMessage?.Invoke(this, $"无法解码当前音轨：{e.ErrorException?.Message ?? "格式不受支持"}");
            IsPlaying = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        };
        timer.Tick += (_, _) => OnTick();
        timer.Start();
    }

    public AmbientAudioEngine Ambient { get; }
    public AudioTrack? CurrentTrack { get; private set; }
    public bool IsPlaying { get; private set; }
    public AudioPlayMode PlayMode { get; set; } = AudioPlayMode.Loop;
    public TimeSpan Position { get; private set; }
    public TimeSpan Duration { get; private set; }
    public TimeSpan? LoopA { get; private set; }
    public TimeSpan? LoopB { get; private set; }
    public bool HasActiveSession => CurrentTrack is not null;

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

    /// <summary>设置当前播放队列（通常为整张原声馆或当前专辑曲目）。</summary>
    public void SetQueue(IReadOnlyList<AudioTrack> tracks) => queue = tracks;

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

        try
        {
            player.Open(new Uri(track.FilePath));
            ApplyVolume();
            player.Play();
            IsPlaying = true;
        }
        catch (Exception ex) when (ex is UriFormatException or InvalidOperationException)
        {
            IsPlaying = false;
            StatusMessage?.Invoke(this, "播放启动失败：" + ex.Message);
        }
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
        try
        {
            if (IsPlaying)
            {
                player.Pause();
                IsPlaying = false;
            }
            else
            {
                ApplyVolume();
                player.Play();
                IsPlaying = true;
            }
        }
        catch (InvalidOperationException)
        {
            IsPlaying = false;
        }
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
        try
        {
            player.Position = clamped;
        }
        catch (InvalidOperationException)
        {
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>循环切换播放模式（列表循环 → 单曲循环 → 随机漫游）。</summary>
    public void CyclePlayMode()
    {
        PlayMode = PlayMode switch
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
        ApplyVolume();
        StatusMessage?.Invoke(this, afterCurrentTrack ? "已设定：本曲结束后休眠" :
            minutes is > 0 ? $"已设定：{minutes} 分钟后平滑淡出休眠" : "已关闭定时休眠");
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void Step(int dir)
    {
        if (queue.Count == 0) return;
        if (PlayMode == AudioPlayMode.Shuffle)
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

    private void HandleMediaEnded()
    {
        if (sleepAfterTrack)
        {
            sleepAfterTrack = false;
            IsPlaying = false;
            Ambient.PauseAll();
            StatusMessage?.Invoke(this, "本曲已结束，原声与氛围声已休眠。");
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }
        if (PlayMode == AudioPlayMode.Single && CurrentTrack is not null)
        {
            Seek(TimeSpan.Zero);
            player.Play();
            return;
        }
        Step(1);
    }

    private void OnTick()
    {
        bool changed = false;
        if (IsPlaying && CurrentTrack is not null)
        {
            try
            {
                Position = player.Position;
                if (player.NaturalDuration.HasTimeSpan && player.NaturalDuration.TimeSpan > TimeSpan.Zero)
                {
                    Duration = player.NaturalDuration.TimeSpan;
                }
            }
            catch (InvalidOperationException)
            {
            }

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
                player.Pause();
                IsPlaying = false;
                Ambient.PauseAll();
                Ambient.SetFadeFactor(1.0);
                ApplyVolume();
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

    private void ApplyVolume()
    {
        player.Volume = isMuted ? 0 : (volume / 100.0) * fadeFactor;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Stop();
        Ambient.Dispose();
        try
        {
            player.Stop();
            player.Close();
        }
        catch (InvalidOperationException)
        {
        }
    }
}
