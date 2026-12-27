using NAudio.Wave;

namespace PrismShelf.Features.Audio.Engine;

/// <summary>单路氛围白噪音通道元数据。</summary>
internal sealed record AmbientChannelMeta(string Key, string Label, string IconKey);

/// <summary>
/// 6 路氛围白噪音内存无缝循环混音源（零临时 WAV 文件、零独立 MediaPlayer）。
/// 首次开启通道时在后台合成 12.5s @ 48kHz 立体声缓冲，并对首尾 0.5s 做 Hann 窗交叉重叠
/// 裁切为精确 12.0s 闭环，经指数平滑（alpha=0.002）直混入 NAudio 主混音图。
/// </summary>
internal sealed class AmbientMixerProvider : ISampleProvider, IDisposable
{
    private const int SampleRate = GaplessQueueSampleProvider.TargetSampleRate;
    private const int ChannelsCount = GaplessQueueSampleProvider.TargetChannels;
    private const int LoopFrames = 12 * SampleRate;         // 576,000 stereo frames (12.0s)
    private const int OverlapFrames = SampleRate / 2;       // 24,000 frames (0.5s Hann)
    private const int RawFrames = LoopFrames + OverlapFrames;
    private const float GainSmoothAlpha = 0.002f;

    public static readonly IReadOnlyList<AmbientChannelMeta> Channels =
    [
        new("rain", "细雨敲窗", "Rain"),
        new("vinyl", "黑胶底噪", "Disc"),
        new("study", "深夜书房", "NavNovel"),
        new("fire", "壁炉柴火", "Flame"),
        new("wind", "樱风树影", "Wind"),
        new("cafe", "咖啡馆低语", "Coffee"),
    ];

    public static readonly (string Key, int DefaultVolume)[] DefaultVolumes =
    [
        ("rain", 52),
        ("vinyl", 28),
        ("study", 40),
        ("fire", 35),
        ("wind", 30),
        ("cafe", 25),
    ];

    private sealed class ChannelState
    {
        public string Key { get; }
        public bool Enabled;
        public int Volume;
        public float[]? LoopStereo;
        public int FramePos;
        public float CurrentGain;
        public float TargetGain;
        public bool Generating;

        public ChannelState(string key, int defaultVolume)
        {
            Key = key;
            Volume = defaultVolume;
        }
    }

    private readonly Dictionary<string, ChannelState> states = new(StringComparer.OrdinalIgnoreCase);
    private readonly ChannelState[] orderedStates;
    private float fadeFactor = 1.0f;
    private volatile bool disposed;

    public AmbientMixerProvider()
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, ChannelsCount);
        var list = new List<ChannelState>(DefaultVolumes.Length);
        foreach (var (key, vol) in DefaultVolumes)
        {
            var st = new ChannelState(key, vol);
            states[key] = st;
            list.Add(st);
        }
        orderedStates = [.. list];
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>通道开关或音量发生变化时触发（含休眠定时器 <see cref="PauseAll"/> 归零）。</summary>
    public event EventHandler? StateChanged;

    /// <summary>当前处于开启状态的氛围声路数。</summary>
    public int ActiveCount => orderedStates.Count(s => s.Enabled && s.Volume > 0);

    public AmbientChannelConfig GetChannel(string key) =>
        states.TryGetValue(key, out var s)
            ? new AmbientChannelConfig { Enabled = s.Enabled, Volume = s.Volume }
            : new AmbientChannelConfig();

    /// <summary>从持久化设置批量恢复 6 路状态。</summary>
    public void LoadConfigs(IDictionary<string, AmbientChannelConfig> saved, bool startPlayers = false)
    {
        foreach (var (key, defVol) in DefaultVolumes)
        {
            var s = states[key];
            if (saved.TryGetValue(key, out var cfg) && cfg is not null)
            {
                s.Volume = Math.Clamp(cfg.Volume, 0, 100);
                s.Enabled = startPlayers && cfg.Enabled && s.Volume > 0;
            }
            else
            {
                s.Volume = defVol;
                s.Enabled = false;
            }
            UpdateTargetGain(s);
            if (s.Enabled) EnsureSynthesized(s);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>导出当前 6 路配置用于原子写入 <c>atelier.json</c>。</summary>
    public Dictionary<string, AmbientChannelConfig> ExportConfigs() =>
        orderedStates.ToDictionary(
            s => s.Key,
            s => new AmbientChannelConfig { Enabled = s.Enabled, Volume = s.Volume },
            StringComparer.OrdinalIgnoreCase);

    /// <summary>切换指定氛围声通道开关。</summary>
    public void ToggleChannel(string key)
    {
        if (!states.TryGetValue(key, out var s)) return;
        s.Enabled = !s.Enabled;
        if (s.Enabled && s.Volume == 0) s.Volume = 40;
        UpdateTargetGain(s);
        if (s.Enabled) EnsureSynthesized(s);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>调整单路氛围声音量（0..100），大于 0 时自动开启。</summary>
    public void SetChannelVolume(string key, int volume)
    {
        if (!states.TryGetValue(key, out var s)) return;
        s.Volume = Math.Clamp(volume, 0, 100);
        s.Enabled = s.Volume > 0;
        UpdateTargetGain(s);
        if (s.Enabled) EnsureSynthesized(s);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>一键套用伴读预设（read / gallery / focus）。</summary>
    public void ApplyPreset(string presetKey)
    {
        Dictionary<string, int> map = presetKey switch
        {
            "read" => new() { ["rain"] = 58, ["vinyl"] = 24, ["study"] = 30 },
            "gallery" => new() { ["vinyl"] = 18, ["wind"] = 42, ["cafe"] = 28 },
            "focus" => new() { ["rain"] = 40, ["study"] = 48, ["fire"] = 32 },
            _ => new(),
        };
        foreach (var s in orderedStates)
        {
            int vol = map.GetValueOrDefault(s.Key, 0);
            if (vol > 0) s.Volume = vol;
            s.Enabled = vol > 0;
            UpdateTargetGain(s);
            if (s.Enabled) EnsureSynthesized(s);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>设置定时休眠平滑淡出系数（0..1）。</summary>
    public void SetFadeFactor(double factor)
    {
        Volatile.Write(ref fadeFactor, (float)Math.Clamp(factor, 0, 1));
        foreach (var s in orderedStates)
        {
            UpdateTargetGain(s);
        }
    }

    /// <summary>关闭全部氛围声通道并同步复位 <c>Enabled=false</c>，触发 UI 状态刷新。</summary>
    public void PauseAll()
    {
        foreach (var s in orderedStates)
        {
            s.Enabled = false;
            Volatile.Write(ref s.TargetGain, 0f);
        }
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        Array.Clear(buffer, offset, count);
        if (disposed) return count;

        int frames = count / 2;
        foreach (var s in orderedStates)
        {
            float target = Volatile.Read(ref s.TargetGain);
            float cur = s.CurrentGain;
            var loop = Volatile.Read(ref s.LoopStereo);
            if (loop is null || (target <= 0.00001f && cur <= 0.00001f))
            {
                s.CurrentGain = 0f;
                continue;
            }

            int pos = s.FramePos;
            for (int f = 0; f < frames; f++)
            {
                cur += (target - cur) * GainSmoothAlpha;
                int si = pos * 2;
                int di = offset + f * 2;
                buffer[di] += loop[si] * cur;
                buffer[di + 1] += loop[si + 1] * cur;
                pos++;
                if (pos >= LoopFrames) pos = 0;
            }
            s.FramePos = pos;
            s.CurrentGain = cur;
        }
        return count;
    }

    private void UpdateTargetGain(ChannelState s)
    {
        float fade = Volatile.Read(ref fadeFactor);
        float target = s.Enabled && s.Volume > 0 ? (s.Volume / 100f) * 0.55f * fade : 0f;
        Volatile.Write(ref s.TargetGain, target);
    }

    private void EnsureSynthesized(ChannelState s)
    {
        if (Volatile.Read(ref s.LoopStereo) is not null || s.Generating || disposed) return;
        s.Generating = true;
        Task.Run(() =>
        {
            try
            {
                var buffer = SynthesizeLoop(s.Key);
                if (!disposed)
                {
                    Volatile.Write(ref s.LoopStereo, buffer);
                }
            }
            finally
            {
                s.Generating = false;
            }
        });
    }

    private static float[] SynthesizeLoop(string key)
    {
        var raw = new float[RawFrames * 2];
        var rng = new Random(key.GetHashCode(StringComparison.OrdinalIgnoreCase) ^ 0x5A17);
        float lpL = 0, lpR = 0, lp2L = 0, lp2R = 0;
        string k = key.ToLowerInvariant();

        for (int i = 0; i < RawFrames; i++)
        {
            float wL = (float)(rng.NextDouble() * 2.0 - 1.0);
            float wR = (float)(rng.NextDouble() * 2.0 - 1.0);
            float l, r;

            switch (k)
            {
                case "rain":
                    lpL = lpL * 0.80f + wL * 0.20f;
                    lpR = lpR * 0.80f + wR * 0.20f;
                    l = lpL * 0.52f + (rng.NextDouble() > 0.997 ? wL * 0.36f : 0f);
                    r = lpR * 0.52f + (rng.NextDouble() > 0.997 ? wR * 0.36f : 0f);
                    break;
                case "vinyl":
                    lpL = lpL * 0.95f + wL * 0.05f;
                    lpR = lpR * 0.95f + wR * 0.05f;
                    float pop = rng.NextDouble() > 0.9992 ? (float)(rng.NextDouble() * 0.45 - 0.225) : 0f;
                    l = lpL * 0.32f + pop;
                    r = lpR * 0.32f + pop * 0.8f;
                    break;
                case "study":
                    lpL = lpL * 0.94f + wL * 0.06f;
                    lpR = lpR * 0.94f + wR * 0.06f;
                    float hum = MathF.Sin(2f * MathF.PI * 58f * i / SampleRate) * 0.03f;
                    l = lpL * 0.28f + hum;
                    r = lpR * 0.28f + hum;
                    break;
                case "fire":
                    lpL = lpL * 0.91f + wL * 0.09f;
                    lpR = lpR * 0.91f + wR * 0.09f;
                    l = lpL * 0.36f + (rng.NextDouble() > 0.996 ? wL * 0.60f : 0f);
                    r = lpR * 0.36f + (rng.NextDouble() > 0.996 ? wR * 0.60f : 0f);
                    break;
                case "wind":
                    float sway = 0.42f + 0.28f * MathF.Sin(2f * MathF.PI * i / LoopFrames);
                    lpL = lpL * 0.93f + wL * 0.07f;
                    lpR = lpR * 0.93f + wR * 0.07f;
                    lp2L = lp2L * 0.90f + lpL * 0.10f;
                    lp2R = lp2R * 0.90f + lpR * 0.10f;
                    l = lp2L * sway;
                    r = lp2R * (sway + 0.06f * MathF.Cos(2f * MathF.PI * i / LoopFrames));
                    break;
                default: // cafe
                    lpL = lpL * 0.89f + wL * 0.11f;
                    lpR = lpR * 0.89f + wR * 0.11f;
                    lp2L = lp2L * 0.84f + lpL * 0.16f;
                    lp2R = lp2R * 0.84f + lpR * 0.16f;
                    l = lp2L * 0.36f;
                    r = lp2R * 0.36f;
                    break;
            }

            raw[i * 2] = Math.Clamp(l, -0.9f, 0.9f);
            raw[i * 2 + 1] = Math.Clamp(r, -0.9f, 0.9f);
        }

        // Hann 窗 0.5s 交叉重叠 [12.0s..12.5s] 到 [0..0.5s] 并裁切为精确 12.0s 闭环。
        var loop = new float[LoopFrames * 2];
        Buffer.BlockCopy(raw, 0, loop, 0, loop.Length * sizeof(float));
        for (int i = 0; i < OverlapFrames; i++)
        {
            float w = 0.5f * (1f - MathF.Cos(MathF.PI * i / (OverlapFrames - 1)));
            int tailIdx = (LoopFrames + i) * 2;
            int headIdx = i * 2;
            loop[headIdx] = raw[tailIdx] * (1f - w) + raw[headIdx] * w;
            loop[headIdx + 1] = raw[tailIdx + 1] * (1f - w) + raw[headIdx + 1] * w;
        }
        return loop;
    }

    public void Dispose()
    {
        disposed = true;
    }
}
