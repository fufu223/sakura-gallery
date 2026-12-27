using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Features.Audio.Engine;

/// <summary>系统音频输出设备条目。</summary>
internal sealed record AudioOutputDeviceInfo(string Id, string FriendlyName);

/// <summary>
/// 映集统一音频引擎（48kHz / 2ch / IEEE Float）。
/// 单图串联：GaplessQueue → ReplayGain → 10段EQ → 对数音量+50ms淡入淡出 → MixingSampleProvider(+Ambient) → SoftClipLimiter → WasapiOut。
/// 支持 Shared/Exclusive 输出设备热切换且无物理声卡时自动降级为虚拟时钟，确保零崩溃。
/// </summary>
internal sealed class NAudioEngine : IDisposable
{
    private readonly MixingSampleProvider mixer;
    private readonly SoftClipLimiterSampleProvider limiter;
    private readonly object deviceGate = new();
    private readonly Stopwatch virtualClock = new();

    private WasapiOut? wasapi;
    private string outputDeviceId = "";
    private bool wasapiExclusive;
    private bool usingVirtualClock;
    private TimeSpan virtualBasePosition = TimeSpan.Zero;
    private TimeSpan virtualDuration = TimeSpan.Zero;
    private bool isPlaying;
    private bool disposed;

    public NAudioEngine()
    {
        Queue = new GaplessQueueSampleProvider();
        ReplayGain = new ReplayGainSampleProvider(Queue);
        Equalizer = new Equalizer10BandSampleProvider(ReplayGain);
        Volume = new LogVolumeSampleProvider(Equalizer);
        Ambient = new AmbientMixerProvider();

        mixer = new MixingSampleProvider(WaveFormat.CreateIeeeFloatWaveFormat(
            GaplessQueueSampleProvider.TargetSampleRate,
            GaplessQueueSampleProvider.TargetChannels))
        {
            ReadFully = true,
        };
        mixer.AddMixerInput(Volume);
        mixer.AddMixerInput(Ambient);
        limiter = new SoftClipLimiterSampleProvider(mixer);
    }

    public GaplessQueueSampleProvider Queue { get; }
    public ReplayGainSampleProvider ReplayGain { get; }
    public Equalizer10BandSampleProvider Equalizer { get; }
    public LogVolumeSampleProvider Volume { get; }
    public AmbientMixerProvider Ambient { get; }

    public string OutputDeviceId => outputDeviceId;
    public bool WasapiExclusive => wasapiExclusive;
    public bool IsPlaying => isPlaying;

    public event EventHandler<string>? StatusMessage;

    public TimeSpan Position
    {
        get
        {
            if (usingVirtualClock)
            {
                var pos = virtualBasePosition + virtualClock.Elapsed;
                return pos > virtualDuration ? virtualDuration : pos;
            }
            return Queue.Position;
        }
    }

    public TimeSpan Duration => usingVirtualClock ? virtualDuration : Queue.Duration;

    /// <summary>枚举当前活动的 Windows 音频输出端点。</summary>
    public static IReadOnlyList<AudioOutputDeviceInfo> ListOutputDevices()
    {
        var list = new List<AudioOutputDeviceInfo>
        {
            new("", "系统默认输出设备"),
        };
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    list.Add(new AudioOutputDeviceInfo(dev.ID, dev.FriendlyName));
                }
                finally
                {
                    dev.Dispose();
                }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
        {
            AppLogger.Warn("枚举音频输出设备失败", ex);
        }
        return list;
    }

    /// <summary>加载音轨（不自动起播）。</summary>
    public bool LoadTrack(AudioTrack track, TimeSpan? startPosition, out TimeSpan actualDuration, out string? error)
    {
        ReplayGain.SetTrackGain(track.ReplayGainTrackDb, track.ReplayGainTrackPeak);
        bool ok = Queue.Load(track.FilePath, startPosition, out actualDuration, out error);
        if (ok)
        {
            virtualDuration = actualDuration > TimeSpan.Zero ? actualDuration : track.Duration;
            virtualBasePosition = startPosition ?? TimeSpan.Zero;
            virtualClock.Reset();
        }
        return ok;
    }

    public void Play()
    {
        if (disposed) return;
        isPlaying = true;
        Queue.IsPlaying = true;
        Volume.ResetRamp();
        Volume.GateOpen = true;
        EnsureOutputStarted();
        if (usingVirtualClock)
        {
            virtualClock.Start();
        }
    }

    public void Pause()
    {
        isPlaying = false;
        Volume.GateOpen = false;
        Queue.IsPlaying = false;
        if (usingVirtualClock)
        {
            virtualBasePosition += virtualClock.Elapsed;
            virtualClock.Reset();
        }
        if (Ambient.ActiveCount == 0)
        {
            StopOutputIfIdle();
        }
    }

    public void Seek(TimeSpan position)
    {
        TimeSpan dur = Duration;
        TimeSpan clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position > dur ? dur : position;
        Queue.Seek(clamped);
        virtualBasePosition = clamped;
        if (usingVirtualClock && isPlaying) virtualClock.Restart();
        else virtualClock.Reset();
        if (isPlaying) Volume.ResetRamp();
    }

    /// <summary>热切换输出设备或共享/独占模式，主混音图与播放进度保持不中断。</summary>
    public void SetOutputDevice(string? deviceId, bool exclusive)
    {
        outputDeviceId = deviceId?.Trim() ?? "";
        wasapiExclusive = exclusive;
        lock (deviceGate)
        {
            DisposeWasapiLocked();
            if (isPlaying || Ambient.ActiveCount > 0)
            {
                EnsureOutputStartedLocked();
            }
        }
    }

    /// <summary>当存在氛围声通道开启时确保输出设备处于运行态。</summary>
    public void EnsureAmbientOutput()
    {
        if (disposed) return;
        if (Ambient.ActiveCount > 0)
        {
            EnsureOutputStarted();
        }
        else if (!isPlaying)
        {
            StopOutputIfIdle();
        }
    }

    private void EnsureOutputStarted()
    {
        lock (deviceGate)
        {
            EnsureOutputStartedLocked();
        }
    }

    private void EnsureOutputStartedLocked()
    {
        if (disposed) return;
        if (wasapi is not null)
        {
            if (wasapi.PlaybackState != PlaybackState.Playing)
            {
                try { wasapi.Play(); }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or MmException)
                {
                    AppLogger.Warn("恢复 WasapiOut 失败，切换虚拟时钟", ex);
                    DisposeWasapiLocked();
                    usingVirtualClock = true;
                }
            }
            return;
        }

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            MMDevice? device = null;
            if (!string.IsNullOrWhiteSpace(outputDeviceId))
            {
                try { device = enumerator.GetDevice(outputDeviceId); }
                catch (COMException) { device = null; }
            }
            device ??= enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);

            var shareMode = wasapiExclusive ? AudioClientShareMode.Exclusive : AudioClientShareMode.Shared;
            int latency = wasapiExclusive ? 50 : 120;
            WasapiOut output;
            try
            {
                output = new WasapiOut(device, shareMode, useEventSync: true, latency);
                output.Init(limiter);
            }
            catch (Exception ex) when (wasapiExclusive && ex is COMException or UnauthorizedAccessException or NotSupportedException or MmException)
            {
                AppLogger.Warn("WASAPI 独占模式初始化失败，自动降级共享模式", ex);
                wasapiExclusive = false;
                StatusMessage?.Invoke(this, "独占模式不可用，已自动切换为共享模式");
                output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, 120);
                output.Init(limiter);
            }

            output.Play();
            wasapi = output;
            usingVirtualClock = false;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or MmException or NotSupportedException)
        {
            AppLogger.Warn("无可用音频输出端点，启用虚拟时钟静默降级", ex);
            DisposeWasapiLocked();
            usingVirtualClock = true;
            if (isPlaying) virtualClock.Start();
        }
    }

    private void StopOutputIfIdle()
    {
        lock (deviceGate)
        {
            if (isPlaying || Ambient.ActiveCount > 0) return;
            DisposeWasapiLocked();
        }
    }

    private void DisposeWasapiLocked()
    {
        if (wasapi is null) return;
        try
        {
            wasapi.Stop();
            wasapi.Dispose();
        }
        catch (Exception)
        {
        }
        wasapi = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        isPlaying = false;
        virtualClock.Stop();
        lock (deviceGate)
        {
            DisposeWasapiLocked();
        }
        Queue.Dispose();
        Ambient.Dispose();
    }
}
