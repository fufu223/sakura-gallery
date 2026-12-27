using NAudio.Dsp;
using NAudio.Wave;

namespace PrismShelf.Features.Audio.Engine;

/// <summary>ReplayGain 增益节点（含防削波峰值上限保护）。</summary>
internal sealed class ReplayGainSampleProvider : ISampleProvider
{
    private readonly ISampleProvider source;
    private volatile bool enabled = true;
    private float linearGain = 1.0f;

    public ReplayGainSampleProvider(ISampleProvider source)
    {
        this.source = source;
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public bool Enabled
    {
        get => enabled;
        set => enabled = value;
    }

    /// <summary>根据当前曲目 ReplayGain dB 与峰值系数更新线性增益。</summary>
    public void SetTrackGain(double? gainDb, double? peak)
    {
        if (gainDb is not { } db || !double.IsFinite(db))
        {
            Volatile.Write(ref linearGain, 1.0f);
            return;
        }
        float gain = MathF.Pow(10f, (float)Math.Clamp(db, -24, 18) / 20f);
        if (peak is > 0 && double.IsFinite(peak.Value))
        {
            gain = MathF.Min(gain, 1.0f / (float)peak.Value);
        }
        Volatile.Write(ref linearGain, Math.Clamp(gain, 0.05f, 4.0f));
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        if (!enabled) return read;
        float gain = Volatile.Read(ref linearGain);
        if (MathF.Abs(gain - 1.0f) < 0.0005f) return read;
        for (int i = offset; i < offset + read; i++)
        {
            buffer[i] *= gain;
        }
        return read;
    }
}

/// <summary>
/// 10 段参量峰值均衡器（31Hz–16kHz，Q=1.4，±12dB），左右声道独立滤波器状态，
/// 参数变更时原子重建替换滤波器数组，避免音频回调线程加锁或卡顿。
/// </summary>
internal sealed class Equalizer10BandSampleProvider : ISampleProvider
{
    public static readonly float[] CenterFrequencies =
        [31f, 62f, 125f, 250f, 500f, 1000f, 2000f, 4000f, 8000f, 16000f];

    public static readonly string[] BandLabels =
        ["31", "62", "125", "250", "500", "1k", "2k", "4k", "8k", "16k"];

    private const float DefaultQ = 1.4f;

    private readonly ISampleProvider source;
    private readonly int sampleRate;
    private readonly double[] bands = new double[10];
    private volatile bool enabled;
    private volatile FilterBank? activeBank;

    private sealed class FilterBank
    {
        public readonly BiQuadFilter[] Left;
        public readonly BiQuadFilter[] Right;

        public FilterBank(BiQuadFilter[] left, BiQuadFilter[] right)
        {
            Left = left;
            Right = right;
        }
    }

    public Equalizer10BandSampleProvider(ISampleProvider source)
    {
        this.source = source;
        sampleRate = source.WaveFormat.SampleRate;
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public bool Enabled
    {
        get => enabled;
        set
        {
            enabled = value;
            RebuildBank();
        }
    }

    public double[] GetBands()
    {
        lock (bands)
        {
            return (double[])bands.Clone();
        }
    }

    public void SetBand(int index, double gainDb)
    {
        if (index < 0 || index >= 10) return;
        lock (bands)
        {
            bands[index] = double.IsFinite(gainDb) ? Math.Clamp(gainDb, -12, 12) : 0;
        }
        RebuildBank();
    }

    public void SetAllBands(IReadOnlyList<double> gains)
    {
        lock (bands)
        {
            for (int i = 0; i < 10; i++)
            {
                double v = i < gains.Count ? gains[i] : 0;
                bands[i] = double.IsFinite(v) ? Math.Clamp(v, -12, 12) : 0;
            }
        }
        RebuildBank();
    }

    private void RebuildBank()
    {
        if (!enabled)
        {
            activeBank = null;
            return;
        }
        var left = new List<BiQuadFilter>(10);
        var right = new List<BiQuadFilter>(10);
        lock (bands)
        {
            for (int i = 0; i < 10; i++)
            {
                float db = (float)bands[i];
                if (MathF.Abs(db) < 0.05f) continue;
                left.Add(BiQuadFilter.PeakingEQ(sampleRate, CenterFrequencies[i], DefaultQ, db));
                right.Add(BiQuadFilter.PeakingEQ(sampleRate, CenterFrequencies[i], DefaultQ, db));
            }
        }
        activeBank = left.Count == 0 ? null : new FilterBank([.. left], [.. right]);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        var bank = activeBank;
        if (!enabled || bank is null) return read;

        var fl = bank.Left;
        var fr = bank.Right;
        int n = fl.Length;
        int end = offset + read;
        for (int i = offset; i + 1 < end; i += 2)
        {
            float l = buffer[i];
            float r = buffer[i + 1];
            for (int b = 0; b < n; b++)
            {
                l = fl[b].Transform(l);
                r = fr[b].Transform(r);
            }
            buffer[i] = l;
            buffer[i + 1] = r;
        }
        return read;
    }
}

/// <summary>对数音量曲线（<c>pow(v, 2.5)</c>）与 50ms 线性淡入淡出防 DC 爆音节点。</summary>
internal sealed class LogVolumeSampleProvider : ISampleProvider
{
    private const int RampFrames = 2400; // 50ms @ 48kHz
    private const float RampStep = 1.0f / RampFrames;

    private readonly ISampleProvider source;
    private float targetGain = 0.5f;
    private float currentGain = 0.0f;
    private float volume01 = 0.76f;
    private float fadeFactor = 1.0f;
    private bool muted;
    private bool gateOpen;

    public LogVolumeSampleProvider(ISampleProvider source)
    {
        this.source = source;
        UpdateTarget();
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public float Volume01
    {
        get => volume01;
        set
        {
            volume01 = Math.Clamp(value, 0f, 1f);
            UpdateTarget();
        }
    }

    public bool Muted
    {
        get => muted;
        set
        {
            muted = value;
            UpdateTarget();
        }
    }

    public float FadeFactor
    {
        get => fadeFactor;
        set
        {
            fadeFactor = Math.Clamp(value, 0f, 1f);
            UpdateTarget();
        }
    }

    public bool GateOpen
    {
        get => gateOpen;
        set
        {
            gateOpen = value;
            UpdateTarget();
        }
    }

    /// <summary>淡出是否已收敛至静音（用于安全暂停输出设备）。</summary>
    public bool IsSilent => !gateOpen && Volatile.Read(ref currentGain) <= 0.0001f;

    /// <summary>强制将当前增益瞬时归零，下一次 Read 将执行 50ms 淡入。</summary>
    public void ResetRamp() => Volatile.Write(ref currentGain, 0f);

    private void UpdateTarget()
    {
        float curve = muted || !gateOpen ? 0f : MathF.Pow(volume01, 2.5f) * fadeFactor;
        Volatile.Write(ref targetGain, curve);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        float target = Volatile.Read(ref targetGain);
        float cur = Volatile.Read(ref currentGain);

        if (cur <= 0.00001f && target <= 0.00001f)
        {
            Array.Clear(buffer, offset, read);
            return read;
        }

        int end = offset + read;
        for (int i = offset; i + 1 < end; i += 2)
        {
            if (cur < target) cur = MathF.Min(target, cur + RampStep);
            else if (cur > target) cur = MathF.Max(target, cur - RampStep);
            buffer[i] *= cur;
            buffer[i + 1] *= cur;
        }
        Volatile.Write(ref currentGain, cur);
        return read;
    }
}

/// <summary>软削波限制器（<c>tanh</c> 膝点 &gt; 0.92），防止音乐与多路氛围混音叠加失真爆音。</summary>
internal sealed class SoftClipLimiterSampleProvider : ISampleProvider
{
    private const float Threshold = 0.92f;
    private const float Range = 1.0f - Threshold;

    private readonly ISampleProvider source;

    public SoftClipLimiterSampleProvider(ISampleProvider source)
    {
        this.source = source;
    }

    public WaveFormat WaveFormat => source.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = source.Read(buffer, offset, count);
        int end = offset + read;
        for (int i = offset; i < end; i++)
        {
            float s = buffer[i];
            float abs = MathF.Abs(s);
            if (abs > Threshold)
            {
                float excess = (abs - Threshold) / Range;
                float limited = Threshold + Range * MathF.Tanh(excess);
                buffer[i] = MathF.CopySign(limited, s);
            }
            else if (!float.IsFinite(s))
            {
                buffer[i] = 0f;
            }
        }
        return read;
    }
}
