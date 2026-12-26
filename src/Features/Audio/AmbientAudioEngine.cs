using System.Buffers.Binary;
using System.IO;
using System.Windows.Media;

namespace PrismShelf.Features.Audio;

/// <summary>单路氛围白噪音通道元数据。</summary>
internal sealed record AmbientChannelMeta(string Key, string Label, string IconKey);

/// <summary>
/// 6 路氛围白噪音本地实时合成与循环混音引擎（参考 Moodist）。
/// 启动按需将 6 秒无缝淡入淡出 16-bit PCM WAV 写入临时缓存目录并用独立 <see cref="MediaPlayer"/> 循环播放。
/// </summary>
internal sealed class AmbientAudioEngine : IDisposable
{
    private const int SampleRate = 22050;
    private const int LoopSeconds = 6;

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

    private readonly Dictionary<string, MediaPlayer> players = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AmbientChannelConfig> configs = new(StringComparer.OrdinalIgnoreCase);
    private readonly string cacheDir;
    private double fadeFactor = 1.0;
    private bool disposed;

    public AmbientAudioEngine()
    {
        cacheDir = Path.Combine(Path.GetTempPath(), "PrismShelf", "ambient");
        foreach (var (key, vol) in DefaultVolumes)
        {
            configs[key] = new AmbientChannelConfig { Enabled = false, Volume = vol };
        }
    }

    /// <summary>当前处于开启状态的氛围声路数。</summary>
    public int ActiveCount => configs.Values.Count(c => c.Enabled && c.Volume > 0);

    /// <summary>读取指定通道的开关与音量快照。</summary>
    public AmbientChannelConfig GetChannel(string key) =>
        configs.TryGetValue(key, out var cfg) ? cfg : new AmbientChannelConfig();

    /// <summary>从持久化设置批量恢复 6 路状态（不自动发声，仅在用户主动切换或开启伴读时起播）。</summary>
    public void LoadConfigs(IDictionary<string, AmbientChannelConfig> saved, bool startPlayers = false)
    {
        foreach (var (key, defVol) in DefaultVolumes)
        {
            if (saved.TryGetValue(key, out var cfg) && cfg is not null)
            {
                configs[key] = new AmbientChannelConfig { Enabled = cfg.Enabled, Volume = Math.Clamp(cfg.Volume, 0, 100) };
            }
            else
            {
                configs[key] = new AmbientChannelConfig { Enabled = false, Volume = defVol };
            }
            if (startPlayers)
            {
                ApplyPlayerState(key);
            }
        }
    }

    /// <summary>导出当前 6 路配置用于原子写入 <c>atelier.json</c>。</summary>
    public Dictionary<string, AmbientChannelConfig> ExportConfigs() =>
        configs.ToDictionary(
            kv => kv.Key,
            kv => new AmbientChannelConfig { Enabled = kv.Value.Enabled, Volume = kv.Value.Volume },
            StringComparer.OrdinalIgnoreCase);

    /// <summary>切换指定氛围声通道开关。</summary>
    public void ToggleChannel(string key)
    {
        if (!configs.TryGetValue(key, out var cfg)) return;
        cfg.Enabled = !cfg.Enabled;
        if (cfg.Enabled && cfg.Volume == 0) cfg.Volume = 40;
        ApplyPlayerState(key);
    }

    /// <summary>调整单路氛围声音量（0..100），大于 0 时自动生效。</summary>
    public void SetChannelVolume(string key, int volume)
    {
        if (!configs.TryGetValue(key, out var cfg)) return;
        cfg.Volume = Math.Clamp(volume, 0, 100);
        cfg.Enabled = cfg.Volume > 0;
        ApplyPlayerState(key);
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
        foreach (var (key, _) in DefaultVolumes)
        {
            int vol = map.GetValueOrDefault(key, 0);
            configs[key].Volume = vol > 0 ? vol : configs[key].Volume;
            configs[key].Enabled = vol > 0;
            ApplyPlayerState(key);
        }
    }

    /// <summary>设置定时休眠平滑淡出系数（0..1）。</summary>
    public void SetFadeFactor(double factor)
    {
        fadeFactor = Math.Clamp(factor, 0, 1);
        foreach (var (key, player) in players)
        {
            if (configs.TryGetValue(key, out var cfg))
            {
                player.Volume = cfg.Enabled ? (cfg.Volume / 100.0) * 0.55 * fadeFactor : 0;
            }
        }
    }

    /// <summary>停止全部氛围声通道并复位开关。</summary>
    public void PauseAll()
    {
        foreach (var player in players.Values)
        {
            try { player.Pause(); } catch (InvalidOperationException) { }
        }
    }

    private void ApplyPlayerState(string key)
    {
        if (disposed || !configs.TryGetValue(key, out var cfg)) return;
        if (!cfg.Enabled || cfg.Volume <= 0)
        {
            if (players.TryGetValue(key, out var existing))
            {
                try { existing.Pause(); } catch (InvalidOperationException) { }
            }
            return;
        }

        try
        {
            string wavPath = EnsureLoopWav(key);
            if (!players.TryGetValue(key, out var player))
            {
                player = new MediaPlayer();
                player.MediaEnded += (s, _) =>
                {
                    if (disposed || s is not MediaPlayer mp) return;
                    if (configs.TryGetValue(key, out var c) && c.Enabled)
                    {
                        mp.Position = TimeSpan.Zero;
                        mp.Play();
                    }
                };
                player.MediaFailed += (_, _) => { };
                player.Open(new Uri(wavPath));
                players[key] = player;
            }
            player.Volume = (cfg.Volume / 100.0) * 0.55 * fadeFactor;
            player.Play();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 无声卡或临时目录受限时静默降级，不影响主UI。
        }
    }

    private string EnsureLoopWav(string key)
    {
        Directory.CreateDirectory(cacheDir);
        string path = Path.Combine(cacheDir, $"{key}-v1.wav");
        if (File.Exists(path) && new FileInfo(path).Length > 1024)
        {
            return path;
        }

        int sampleCount = SampleRate * LoopSeconds;
        var samples = new float[sampleCount];
        var rng = new Random(key.GetHashCode(StringComparison.OrdinalIgnoreCase));
        float lp = 0;
        float lp2 = 0;

        for (int i = 0; i < sampleCount; i++)
        {
            double white = rng.NextDouble() * 2.0 - 1.0;
            float s = key.ToLowerInvariant() switch
            {
                "rain" => (lp = lp * 0.72f + (float)white * 0.28f) * 0.55f + (rng.NextDouble() > 0.996 ? (float)white * 0.45f : 0f),
                "vinyl" => (lp = lp * 0.94f + (float)white * 0.06f) * 0.35f + (rng.NextDouble() > 0.9985 ? (float)(rng.NextDouble() * 0.5 - 0.25) : 0f),
                "study" => (lp = lp * 0.92f + (float)white * 0.08f) * 0.26f + MathF.Sin(2 * MathF.PI * 58f * i / SampleRate) * 0.04f,
                "fire" => (lp = lp * 0.88f + (float)white * 0.12f) * 0.38f + (rng.NextDouble() > 0.993 ? (float)white * 0.75f : 0f),
                "wind" => (lp2 = lp2 * 0.85f + (lp = lp * 0.9f + (float)white * 0.1f) * 0.15f) * (0.4f + 0.3f * MathF.Sin(2 * MathF.PI * i / sampleCount)),
                _ => (lp2 = lp2 * 0.8f + (lp = lp * 0.85f + (float)white * 0.15f) * 0.2f) * 0.34f,
            };
            samples[i] = Math.Clamp(s, -0.95f, 0.95f);
        }

        // 首尾 0.15s 交叉淡化，确保无缝循环无爆音。
        int fadeSamples = (int)(SampleRate * 0.15);
        for (int i = 0; i < fadeSamples; i++)
        {
            float w = (float)i / fadeSamples;
            float head = samples[i];
            float tail = samples[sampleCount - fadeSamples + i];
            samples[i] = tail * (1 - w) + head * w;
        }

        WritePcmWav(path, samples);
        return path;
    }

    private static void WritePcmWav(string path, float[] samples)
    {
        int dataBytes = samples.Length * 2;
        byte[] file = new byte[44 + dataBytes];
        "RIFF"u8.CopyTo(file.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4, 4), (uint)(36 + dataBytes));
        "WAVE"u8.CopyTo(file.AsSpan(8, 4));
        "fmt "u8.CopyTo(file.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(22, 2), 1); // mono
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24, 4), SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28, 4), SampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(32, 2), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(34, 2), 16);
        "data"u8.CopyTo(file.AsSpan(36, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(40, 4), (uint)dataBytes);

        for (int i = 0; i < samples.Length; i++)
        {
            short pcm = (short)Math.Clamp(samples[i] * 32767f, short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(file.AsSpan(44 + i * 2, 2), pcm);
        }
        File.WriteAllBytes(path, file);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var player in players.Values)
        {
            try
            {
                player.Stop();
                player.Close();
            }
            catch (InvalidOperationException)
            {
            }
        }
        players.Clear();
    }
}
