using System.IO;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Features.Audio.Engine;

/// <summary>
/// 统一 48kHz / 2ch / IEEE Float 的无缝队列采样源。
/// 在后台线程提前 ≤ 5s 预加载下一首音轨，音频回调内零磁盘 I/O 与零异常抛出；
/// 支持无间隙 EOF 切换与余弦等功率交叉淡入淡出（0–8s）。
/// </summary>
internal sealed class GaplessQueueSampleProvider : ISampleProvider, IDisposable
{
    public const int TargetSampleRate = 48000;
    public const int TargetChannels = 2;

    private sealed class TrackStream : IDisposable
    {
        public string FilePath { get; }
        public WaveStream Reader { get; }
        public ISampleProvider Samples { get; }
        public TimeSpan Duration { get; }
        public long TotalFrames { get; }
        public long FramesRead;

        public TrackStream(string filePath, WaveStream reader, ISampleProvider samples)
        {
            FilePath = filePath;
            Reader = reader;
            Samples = samples;
            Duration = reader.TotalTime;
            TotalFrames = Math.Max(0, (long)Math.Round(Duration.TotalSeconds * TargetSampleRate));
        }

        public TimeSpan Position
        {
            get
            {
                double byFrames = (double)Volatile.Read(ref FramesRead) / TargetSampleRate;
                return TimeSpan.FromSeconds(Math.Clamp(byFrames, 0, Math.Max(0.1, Duration.TotalSeconds)));
            }
        }

        public void Seek(TimeSpan position)
        {
            var clamped = position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
            Reader.CurrentTime = clamped;
            Volatile.Write(ref FramesRead, (long)Math.Round(clamped.TotalSeconds * TargetSampleRate));
        }

        public void Dispose() => Reader.Dispose();
    }

    private sealed class DownmixToStereoProvider : ISampleProvider
    {
        private readonly ISampleProvider source;
        private readonly int srcChannels;
        private float[] scratch = [];

        public DownmixToStereoProvider(ISampleProvider source)
        {
            this.source = source;
            srcChannels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            int needed = frames * srcChannels;
            if (scratch.Length < needed) scratch = new float[needed];
            int read = source.Read(scratch, 0, needed);
            int readFrames = read / srcChannels;
            for (int f = 0; f < readFrames; f++)
            {
                int baseIdx = f * srcChannels;
                float l = scratch[baseIdx];
                float r = srcChannels > 1 ? scratch[baseIdx + 1] : l;
                if (srcChannels > 2)
                {
                    float sum = 0;
                    for (int c = 2; c < srcChannels; c++) sum += scratch[baseIdx + c];
                    float extra = sum / srcChannels;
                    l = Math.Clamp(l + extra, -1f, 1f);
                    r = Math.Clamp(r + extra, -1f, 1f);
                }
                buffer[offset + f * 2] = l;
                buffer[offset + f * 2 + 1] = r;
            }
            return readFrames * 2;
        }
    }

    private readonly object gate = new();
    private TrackStream? current;
    private TrackStream? next;
    private string? nextRequestedForPath;
    private bool preloadInFlight;
    private volatile bool isPlaying;
    private double crossfadeSeconds;
    private float[] crossfadeScratch = new float[4096];
    private bool disposed;

    public GaplessQueueSampleProvider()
    {
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(TargetSampleRate, TargetChannels);
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>请求下一首待预加载曲目路径（在后台线程调用）。</summary>
    public Func<string, string?>? ResolveNextTrackPath { get; set; }

    /// <summary>当发生无间隙/交叉淡入切换至新曲目时触发（后台线程）。</summary>
    public event Action<string, TimeSpan>? TrackTransitioned;

    /// <summary>当前曲目播毕且无下一首时触发（后台线程）。</summary>
    public event Action? QueueEnded;

    public double CrossfadeSeconds
    {
        get => Volatile.Read(ref crossfadeSeconds);
        set => Volatile.Write(ref crossfadeSeconds, double.IsFinite(value) ? Math.Clamp(value, 0, 8) : 0);
    }

    public bool IsPlaying
    {
        get => isPlaying;
        set => isPlaying = value;
    }

    public string? CurrentFilePath
    {
        get { lock (gate) return current?.FilePath; }
    }

    public TimeSpan Position
    {
        get { lock (gate) return current?.Position ?? TimeSpan.Zero; }
    }

    public TimeSpan Duration
    {
        get { lock (gate) return current?.Duration ?? TimeSpan.Zero; }
    }

    public bool HasStream
    {
        get { lock (gate) return current is not null; }
    }

    /// <summary>加载指定音频文件为当前流（在非音频线程调用）。</summary>
    public bool Load(string filePath, TimeSpan? startPosition, out TimeSpan actualDuration, out string? error)
    {
        actualDuration = TimeSpan.Zero;
        error = null;
        TrackStream? opened;
        try
        {
            opened = OpenTrackStream(filePath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error = ex.Message;
            AppLogger.Warn($"无法打开音频流: {filePath}", ex);
            return false;
        }

        if (startPosition is { } pos && pos > TimeSpan.Zero)
        {
            opened.Seek(pos);
        }
        actualDuration = opened.Duration;

        TrackStream? oldCur;
        TrackStream? oldNext;
        lock (gate)
        {
            oldCur = current;
            oldNext = next;
            current = opened;
            next = null;
            nextRequestedForPath = null;
        }
        oldCur?.Dispose();
        oldNext?.Dispose();
        return true;
    }

    public void Unload()
    {
        isPlaying = false;
        TrackStream? oldCur;
        TrackStream? oldNext;
        lock (gate)
        {
            oldCur = current;
            oldNext = next;
            current = null;
            next = null;
            nextRequestedForPath = null;
        }
        oldCur?.Dispose();
        oldNext?.Dispose();
    }

    public void Seek(TimeSpan position)
    {
        lock (gate)
        {
            current?.Seek(position);
        }
    }

    /// <summary>作废已预加载的下一首（例如用户切换循环模式/队列/休眠设定）。</summary>
    public void InvalidatePreload()
    {
        TrackStream? oldNext;
        lock (gate)
        {
            oldNext = next;
            next = null;
            nextRequestedForPath = null;
        }
        oldNext?.Dispose();
    }

    public int Read(float[] buffer, int offset, int count)
    {
        Array.Clear(buffer, offset, count);
        if (disposed || !isPlaying) return count;

        string? transitionedTo = null;
        TimeSpan transitionedDuration = TimeSpan.Zero;
        bool ended = false;
        string? preloadSourcePath = null;

        lock (gate)
        {
            if (current is null) return count;

            double xfadeSec = Volatile.Read(ref crossfadeSeconds);
            long preloadThreshold = (long)((Math.Max(5.0, xfadeSec + 3.0)) * TargetSampleRate);
            long remainFrames = current.TotalFrames - current.FramesRead;

            if (next is null && !preloadInFlight && current.TotalFrames > 0 && remainFrames <= preloadThreshold &&
                !string.Equals(nextRequestedForPath, current.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                preloadInFlight = true;
                nextRequestedForPath = current.FilePath;
                preloadSourcePath = current.FilePath;
            }

            long xfadeFrames = xfadeSec > 0.05 ? (long)(xfadeSec * TargetSampleRate) : 0;
            if (xfadeFrames > 0 && next is not null && current.TotalFrames > xfadeFrames && remainFrames <= xfadeFrames)
            {
                ReadCrossfaded(buffer, offset, count, xfadeFrames, ref transitionedTo, ref transitionedDuration);
            }
            else
            {
                ReadGapless(buffer, offset, count, ref transitionedTo, ref transitionedDuration, ref ended);
            }
        }

        if (preloadSourcePath is not null)
        {
            StartPreload(preloadSourcePath);
        }
        if (transitionedTo is not null)
        {
            string path = transitionedTo;
            TimeSpan dur = transitionedDuration;
            Task.Run(() => TrackTransitioned?.Invoke(path, dur));
        }
        else if (ended)
        {
            Task.Run(() => QueueEnded?.Invoke());
        }
        return count;
    }

    private void ReadGapless(
        float[] buffer,
        int offset,
        int count,
        ref string? transitionedTo,
        ref TimeSpan transitionedDuration,
        ref bool ended)
    {
        int written = 0;
        while (written < count && current is not null)
        {
            int read = SafeRead(current.Samples, buffer, offset + written, count - written);
            if (read > 0)
            {
                current.FramesRead += read / TargetChannels;
                written += read;
                continue;
            }

            if (next is not null)
            {
                PromoteNext(ref transitionedTo, ref transitionedDuration);
                continue;
            }

            isPlaying = false;
            ended = true;
            break;
        }
    }

    private void ReadCrossfaded(
        float[] buffer,
        int offset,
        int count,
        long xfadeFrames,
        ref string? transitionedTo,
        ref TimeSpan transitionedDuration)
    {
        if (crossfadeScratch.Length < count) crossfadeScratch = new float[count];
        var cur = current!;
        var nxt = next!;

        int readCur = SafeRead(cur.Samples, buffer, offset, count);
        int readNxt = SafeRead(nxt.Samples, crossfadeScratch, 0, count);
        int frames = Math.Max(readCur, readNxt) / TargetChannels;
        long startRemain = Math.Max(0, cur.TotalFrames - cur.FramesRead);

        for (int f = 0; f < frames; f++)
        {
            long remainAtFrame = Math.Max(0, startRemain - f);
            float t = 1.0f - Math.Clamp((float)remainAtFrame / xfadeFrames, 0f, 1f);
            float angle = t * (MathF.PI * 0.5f);
            float gainOut = MathF.Cos(angle);
            float gainIn = MathF.Sin(angle);

            int bi = offset + f * 2;
            int si = f * 2;
            float cl = si < readCur ? buffer[bi] : 0f;
            float cr = si + 1 < readCur ? buffer[bi + 1] : 0f;
            float nl = si < readNxt ? crossfadeScratch[si] : 0f;
            float nr = si + 1 < readNxt ? crossfadeScratch[si + 1] : 0f;
            buffer[bi] = cl * gainOut + nl * gainIn;
            buffer[bi + 1] = cr * gainOut + nr * gainIn;
        }

        cur.FramesRead += readCur / TargetChannels;
        nxt.FramesRead += readNxt / TargetChannels;

        if (readCur == 0 || cur.FramesRead >= cur.TotalFrames)
        {
            PromoteNext(ref transitionedTo, ref transitionedDuration);
        }
    }

    private void PromoteNext(ref string? transitionedTo, ref TimeSpan transitionedDuration)
    {
        var old = current;
        current = next;
        next = null;
        nextRequestedForPath = null;
        transitionedTo = current?.FilePath;
        transitionedDuration = current?.Duration ?? TimeSpan.Zero;
        if (old is not null) Task.Run(old.Dispose);
    }

    private static int SafeRead(ISampleProvider provider, float[] buffer, int offset, int count)
    {
        try
        {
            return provider.Read(buffer, offset, count);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private void StartPreload(string fromPath)
    {
        Task.Run(() =>
        {
            TrackStream? opened = null;
            try
            {
                string? nextPath = ResolveNextTrackPath?.Invoke(fromPath);
                if (!string.IsNullOrWhiteSpace(nextPath) && File.Exists(nextPath))
                {
                    opened = OpenTrackStream(nextPath);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLogger.Warn("预加载下一首音轨失败", ex);
                opened?.Dispose();
                opened = null;
            }

            bool discard = false;
            lock (gate)
            {
                preloadInFlight = false;
                // 预加载期间重新排序、切歌或清空后，不允许旧请求覆盖新的顺序。
                if (disposed || nextRequestedForPath != fromPath || current?.FilePath != fromPath)
                {
                    discard = true;
                }
                else
                {
                    next?.Dispose();
                    next = opened;
                }
            }
            if (discard) opened?.Dispose();
        });
    }

    private static TrackStream OpenTrackStream(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        WaveStream reader = ext switch
        {
            ".ogg" => new VorbisWaveReader(filePath),
            ".wav" or ".mp3" or ".aiff" or ".aif" => new AudioFileReader(filePath),
            _ => OpenWithFallback(filePath),
        };

        ISampleProvider samples = reader is ISampleProvider sp ? sp : reader.ToSampleProvider();
        if (samples.WaveFormat.Channels == 1)
        {
            samples = new MonoToStereoSampleProvider(samples);
        }
        else if (samples.WaveFormat.Channels > 2)
        {
            samples = new DownmixToStereoProvider(samples);
        }
        if (samples.WaveFormat.SampleRate != TargetSampleRate)
        {
            samples = new WdlResamplingSampleProvider(samples, TargetSampleRate);
        }
        return new TrackStream(filePath, reader, samples);
    }

    private static WaveStream OpenWithFallback(string filePath)
    {
        try
        {
            return new MediaFoundationReader(filePath);
        }
        catch (Exception)
        {
            return new AudioFileReader(filePath);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Unload();
    }
}
