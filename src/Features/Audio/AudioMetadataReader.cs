using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using ATL;

namespace PrismShelf.Features.Audio;

/// <summary>单首音频文件的原始解析结果，供专辑聚合与视图构建使用。</summary>
internal sealed class ParsedAudioFile
{
    public string FilePath { get; init; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Artist { get; set; } = "";
    public string AlbumArtist { get; set; } = "";
    public string Composer { get; set; } = "";
    public string Album { get; set; } = "";
    public string WorkName { get; set; } = "";
    public string Label { get; set; } = "";
    public string CatalogNumber { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
    public string LinerNotes { get; set; } = "";
    public int DiscNumber { get; set; } = 1;
    public int TrackNumber { get; set; }
    public int SampleRate { get; set; }
    public int BitDepth { get; set; }
    public int BitrateKbps { get; set; }
    public double? ReplayGainTrackDb { get; set; }
    public double? ReplayGainTrackPeak { get; set; }
    public string FormatLabel { get; set; } = "AUDIO";
    public TimeSpan Duration { get; set; }
    public byte[]? EmbeddedCover { get; set; }
    public string EmbeddedLyrics { get; set; } = "";
    public IReadOnlyList<AudioLyricLine> Lyrics { get; set; } = [];
}

/// <summary>
/// 基于 <c>ATL.NET</c>（<c>z440.atl.core</c>）的全格式只读音频元数据与歌词解析器。
/// 支持 FLAC、WAV、MP3（含 VBR 精确时长）、M4A/AAC/ALAC、OGG/Opus、WMA、AIFF，
/// 并保留 WAV <c>LIST/INFO</c> 补充解析以确保自定义 WAV 标签与旧测试兼容。
/// </summary>
internal static class AudioMetadataReader
{
    private const int MaxCoverBytes = 8 * 1024 * 1024;
    private const int MaxTextBytes = 2 * 1024 * 1024;

    private static readonly Regex LrcTimestampRegex = new(
        @"\[(?<min>\d{1,3}):(?<sec>\d{1,2})(?:[.:](?<frac>\d{1,3}))?\]",
        RegexOptions.Compiled);

    private static readonly string[] CoverNames = ["cover", "folder", "front", "jacket", "album", "disc"];
    private static readonly string[] CoverExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];

    public static readonly string[] SupportedExtensions =
        [".flac", ".wav", ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".wma", ".alac", ".aiff", ".aif"];

    /// <summary>判断文件扩展名是否属于受支持的音频格式。</summary>
    public static bool IsSupportedAudio(string path) =>
        SupportedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>以只读方式解析单个音频文件及其同名 LRC 歌词，不修改原目录。</summary>
    public static ParsedAudioFile ReadFile(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
        string fallbackAlbum = Path.GetFileName(Path.GetDirectoryName(filePath) ?? "") is { Length: > 0 } dirName
            ? dirName
            : "本地原声辑";

        var result = new ParsedAudioFile
        {
            FilePath = filePath,
            Title = fallbackTitle,
            Album = fallbackAlbum,
            FormatLabel = ext.TrimStart('.').ToUpperInvariant(),
        };

        try
        {
            ReadWithAtl(filePath, result);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 损坏或受限文件保留文件名兜底，避免拖垮整张唱片架扫描。
        }

        if (ext == ".wav")
        {
            SupplementWavListInfo(filePath, result);
        }

        result.FormatLabel = BuildFormatLabel(ext, result.SampleRate, result.BitDepth, result.BitrateKbps);
        ApplyFilenameFallbacks(result, fallbackTitle);
        result.Lyrics = LoadSidecarLyrics(filePath);
        if (result.Lyrics.Count == 0 && !string.IsNullOrWhiteSpace(result.EmbeddedLyrics))
        {
            result.Lyrics = ParseLrc(result.EmbeddedLyrics);
        }
        return result;
    }

    /// <summary>只读加载与音频文件同名的 <c>.lrc</c> 歌词文件。</summary>
    internal static IReadOnlyList<AudioLyricLine> LoadSidecarLyrics(string filePath)
    {
        string lrcPath = Path.ChangeExtension(filePath, ".lrc");
        if (!File.Exists(lrcPath)) return [];
        try
        {
            return ParseLrc(File.ReadAllText(lrcPath, Encoding.UTF8));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>将内嵌封面字节缓存到个人数据目录并返回路径，失败时返回 null。</summary>
    internal static string? SaveCachedCover(string coversDir, string filePath, byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > MaxCoverBytes) return null;
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(filePath))).ToLowerInvariant();
        string target = Path.Combine(coversDir, hash + ".img");
        string temp = target + ".tmp";
        try
        {
            Directory.CreateDirectory(coversDir);
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    /// <summary>从本地封面缓存路径安全解码冻结位图。</summary>
    internal static BitmapSource? LoadCachedCover(string? cachePath)
    {
        if (string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath)) return null;
        try
        {
            var info = new FileInfo(cachePath);
            if (info.Length <= 0 || info.Length > MaxCoverBytes) return null;
            return DecodeCoverBytes(File.ReadAllBytes(cachePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>安全解码内嵌封面字节为冻结的 360px 缩略图，失败则返回 null。</summary>
    public static BitmapSource? DecodeCoverBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0 || bytes.Length > MaxCoverBytes) return null;
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 360;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>从专辑目录查找 cover/folder/front/jacket 等标准封面图并安全解码。</summary>
    public static BitmapSource? LoadFolderCover(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return null;
            var candidates = Directory.EnumerateFiles(directory)
                .Where(f => CoverExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (candidates.Count == 0) return null;
            string? picked = candidates.FirstOrDefault(f =>
                CoverNames.Any(n => string.Equals(Path.GetFileNameWithoutExtension(f), n, StringComparison.OrdinalIgnoreCase)))
                ?? candidates.FirstOrDefault();
            if (picked is null) return null;
            var info = new FileInfo(picked);
            if (info.Length <= 0 || info.Length > MaxCoverBytes) return null;
            return DecodeCoverBytes(File.ReadAllBytes(picked));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>解析 LRC 文本，相同时间戳的连续行自动合并为三语（原文 / 罗马音 / 中文）。</summary>
    public static IReadOnlyList<AudioLyricLine> ParseLrc(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];

        var entries = new List<(TimeSpan Time, string Text)>();
        foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            var matches = LrcTimestampRegex.Matches(line);
            if (matches.Count == 0) continue;
            string content = LrcTimestampRegex.Replace(line, "").Trim();
            if (content.Length == 0) continue;

            foreach (Match m in matches)
            {
                int min = int.Parse(m.Groups["min"].Value);
                int sec = int.Parse(m.Groups["sec"].Value);
                int ms = 0;
                string frac = m.Groups["frac"].Value;
                if (frac.Length == 1) ms = int.Parse(frac) * 100;
                else if (frac.Length == 2) ms = int.Parse(frac) * 10;
                else if (frac.Length >= 3) ms = int.Parse(frac[..3]);
                entries.Add((new TimeSpan(0, 0, min, sec, ms), content));
            }
        }

        if (entries.Count == 0)
        {
            var plain = text.Replace("\r\n", "\n").Split('\n')
                .Select(l => l.Trim())
                .Where(l => l.Length > 0 && !l.StartsWith('['))
                .Take(80)
                .ToList();
            return plain.Select((l, i) => new AudioLyricLine(TimeSpan.FromSeconds(i * 6), l)).ToList();
        }

        var grouped = new List<AudioLyricLine>();
        foreach (var group in entries.GroupBy(e => Math.Round(e.Time.TotalMilliseconds / 50)).OrderBy(g => g.Key))
        {
            var texts = group.Select(x => x.Text).Distinct().ToList();
            var time = group.First().Time;
            if (texts.Count >= 3) grouped.Add(new AudioLyricLine(time, texts[0], texts[1], texts[2]));
            else if (texts.Count == 2) grouped.Add(new AudioLyricLine(time, texts[0], "", texts[1]));
            else grouped.Add(new AudioLyricLine(time, texts[0]));
        }
        return grouped;
    }

    /// <summary>依据流派、标题与目录关键词归纳伴读情绪磁带标签，确保每张唱片均可筛选。</summary>
    public static IReadOnlyList<string> InferMoods(string title, string genre, string folderName, int indexSeed)
    {
        string haystack = $"{title} {genre} {folderName}".ToLowerInvariant();
        var moods = new List<string>();
        if (ContainsAny(haystack, "rain", "雨", "drizzle", "storm", "wet", "黄昏", "暮", "dusk"))
            moods.Add("雨夜独白");
        if (ContainsAny(haystack, "piano", "sakura", "樱", "春", "afternoon", "午后", "school", "放課", "放课", "breeze", "风"))
            moods.Add("樱风午后");
        if (ContainsAny(haystack, "night", "midnight", "夜", "moon", "star", "星", "quiet", "静", "sleep", "read", "书", "library", "ambient", "lofi"))
            moods.Add("深夜阅读");
        if (ContainsAny(haystack, "battle", "rock", "neon", "电", "synth", "燃", "opening", "op", "action", "overture", "guitar"))
            moods.Add("燃系作画");
        if (ContainsAny(haystack, "heal", "calm", "治愈", "日常", "guitar", "folk", "box", "八音盒", "lullaby", "strings", "弦"))
            moods.Add("治愈日常");

        if (moods.Count == 0)
        {
            string[] fallback = ["深夜阅读", "治愈日常", "樱风午后", "雨夜独白"];
            moods.Add(fallback[Math.Abs(indexSeed) % fallback.Length]);
        }
        return moods.Distinct().Take(2).ToList();
    }

    private static void ReadWithAtl(string filePath, ParsedAudioFile target)
    {
        var track = new Track(filePath);
        if (!string.IsNullOrWhiteSpace(track.Title)) target.Title = track.Title.Trim();
        if (!string.IsNullOrWhiteSpace(track.Artist)) target.Artist = track.Artist.Trim();
        if (!string.IsNullOrWhiteSpace(track.Album)) target.Album = track.Album.Trim();
        if (!string.IsNullOrWhiteSpace(track.AlbumArtist)) target.AlbumArtist = track.AlbumArtist.Trim();
        if (!string.IsNullOrWhiteSpace(track.Composer)) target.Composer = track.Composer.Trim();
        else if (!string.IsNullOrWhiteSpace(track.AlbumArtist)) target.Composer = track.AlbumArtist.Trim();

        if (track.TrackNumber is > 0) target.TrackNumber = track.TrackNumber.Value;
        if (track.DiscNumber is > 0) target.DiscNumber = track.DiscNumber.Value;
        if (track.Year is > 0) target.Year = track.Year.Value.ToString(CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(track.Genre)) target.Genre = track.Genre.Trim();
        if (!string.IsNullOrWhiteSpace(track.Publisher)) target.Label = track.Publisher.Trim();
        if (!string.IsNullOrWhiteSpace(track.Comment)) target.LinerNotes = track.Comment.Trim();
        else if (!string.IsNullOrWhiteSpace(track.Description)) target.LinerNotes = track.Description.Trim();

        if (track.DurationMs > 0) target.Duration = TimeSpan.FromMilliseconds(track.DurationMs);
        if (track.SampleRate > 0) target.SampleRate = (int)Math.Round(track.SampleRate);
        if (track.BitDepth > 0) target.BitDepth = track.BitDepth;
        if (track.Bitrate > 0) target.BitrateKbps = track.Bitrate;

        if (track.EmbeddedPictures is { Count: > 0 })
        {
            var pic = track.EmbeddedPictures[0];
            if (pic.PictureData is { Length: > 0 and <= MaxCoverBytes })
            {
                target.EmbeddedCover = pic.PictureData;
            }
        }

        if (track.Lyrics is { UnsynchronizedLyrics.Length: > 0 } lyr)
        {
            target.EmbeddedLyrics = lyr.UnsynchronizedLyrics;
        }

        if (track.AdditionalFields is { Count: > 0 } extra)
        {
            if (string.IsNullOrWhiteSpace(target.AlbumArtist) && TryGetField(extra, "ALBUMARTIST", out var aa))
                target.AlbumArtist = aa;
            if (string.IsNullOrWhiteSpace(target.Composer) && !string.IsNullOrWhiteSpace(target.AlbumArtist))
                target.Composer = target.AlbumArtist;
            if (string.IsNullOrWhiteSpace(target.Label) && TryGetField(extra, "LABEL", "ORGANIZATION", out var lbl))
                target.Label = lbl;
            if (string.IsNullOrWhiteSpace(target.CatalogNumber) && TryGetField(extra, "CATALOGNUMBER", "CATALOG", out var cat))
                target.CatalogNumber = cat;
            if (string.IsNullOrWhiteSpace(target.EmbeddedLyrics) && TryGetField(extra, "LYRICS", "UNSYNCEDLYRICS", out var rawLyr))
                target.EmbeddedLyrics = rawLyr;

            if (TryGetField(extra, "REPLAYGAIN_TRACK_GAIN", "replaygain_track_gain", out var rgGain))
                target.ReplayGainTrackDb = ParseReplayGainDb(rgGain);
            if (TryGetField(extra, "REPLAYGAIN_TRACK_PEAK", "replaygain_track_peak", out var rgPeak))
                target.ReplayGainTrackPeak = ParsePositiveDouble(rgPeak);
        }
    }

    /// <summary>补充读取 WAV <c>LIST/INFO</c> 块，保障自定义标签（IENG/ICOP/ITRK 等）零回归。</summary>
    private static void SupplementWavListInfo(string filePath, ParsedAudioFile target)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> riff = stackalloc byte[12];
            if (!ReadExact(stream, riff) ||
                Encoding.ASCII.GetString(riff[..4]) != "RIFF" ||
                Encoding.ASCII.GetString(riff[8..12]) != "WAVE") return;

            int byteRate = 0;
            long dataSize = 0;
            Span<byte> chunkHeader = stackalloc byte[8];
            Span<byte> fmt = stackalloc byte[16];
            Span<byte> listType = stackalloc byte[4];

            while (stream.Position + 8 <= stream.Length && ReadExact(stream, chunkHeader))
            {
                string id = Encoding.ASCII.GetString(chunkHeader[..4]);
                uint size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..8]);
                long chunkEnd = stream.Position + size + (size & 1);

                if (id == "fmt " && size >= 16 && ReadExact(stream, fmt))
                {
                    int sr = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..8]);
                    byteRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt[8..12]);
                    int bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);
                    if (target.SampleRate <= 0 && sr > 0) target.SampleRate = sr;
                    if (target.BitDepth <= 0 && bits > 0) target.BitDepth = bits;
                }
                else if (id == "data")
                {
                    dataSize = size;
                }
                else if (id == "LIST" && size >= 4 && size <= MaxTextBytes && ReadExact(stream, listType) &&
                    Encoding.ASCII.GetString(listType) == "INFO")
                {
                    byte[] infoBytes = new byte[size - 4];
                    if (ReadExact(stream, infoBytes)) ParseWavInfo(infoBytes, target);
                }

                if (chunkEnd > stream.Length) break;
                stream.Position = chunkEnd;
            }

            if (target.Duration <= TimeSpan.Zero && byteRate > 0 && dataSize > 0)
            {
                target.Duration = TimeSpan.FromSeconds((double)dataSize / byteRate);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private static void ParseWavInfo(byte[] data, ParsedAudioFile target)
    {
        string stem = Path.GetFileNameWithoutExtension(target.FilePath);
        string dirName = Path.GetFileName(Path.GetDirectoryName(target.FilePath) ?? "");
        int pos = 0;
        while (pos + 8 <= data.Length)
        {
            string tag = Encoding.ASCII.GetString(data, pos, 4);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4, 4));
            pos += 8;
            if (size < 0 || pos + size > data.Length) break;
            string value = Encoding.UTF8.GetString(data, pos, size).TrimEnd('\0', ' ');
            pos += size + (size & 1);
            if (string.IsNullOrWhiteSpace(value)) continue;

            switch (tag)
            {
                case "INAM" when string.Equals(target.Title, stem, StringComparison.Ordinal): target.Title = value; break;
                case "IART" when string.IsNullOrWhiteSpace(target.Artist): target.Artist = value; break;
                case "IPRD" when string.IsNullOrWhiteSpace(target.Album) || string.Equals(target.Album, dirName, StringComparison.Ordinal):
                    target.Album = value; break;
                case "ICRD" when string.IsNullOrWhiteSpace(target.Year): target.Year = value.Length >= 4 ? value[..4] : value; break;
                case "IGNR" when string.IsNullOrWhiteSpace(target.Genre): target.Genre = value; break;
                case "ICMT" when string.IsNullOrWhiteSpace(target.LinerNotes): target.LinerNotes = value; break;
                case "ITRK" when target.TrackNumber <= 0: target.TrackNumber = ParseTrackIndex(value); break;
                case "IENG" when string.IsNullOrWhiteSpace(target.Composer): target.Composer = value; break;
                case "ICOP" when string.IsNullOrWhiteSpace(target.Label): target.Label = value; break;
            }
        }
    }

    private static string BuildFormatLabel(string ext, int sampleRate, int bitDepth, int bitrateKbps)
    {
        string fmt = ext.TrimStart('.').ToUpperInvariant();
        if (sampleRate > 0 && bitDepth > 0 && fmt is "FLAC" or "WAV" or "ALAC" or "AIFF" or "AIF")
        {
            string khz = (sampleRate / 1000.0).ToString(sampleRate % 1000 == 0 ? "0" : "0.0", CultureInfo.InvariantCulture);
            return $"{fmt} {bitDepth}/{khz}";
        }
        if (bitrateKbps > 0) return $"{fmt} {bitrateKbps}k";
        return fmt.Length > 0 ? fmt : "AUDIO";
    }

    private static bool TryGetField(IDictionary<string, string> fields, string key1, out string value) =>
        TryGetField(fields, key1, key1, out value);

    private static bool TryGetField(IDictionary<string, string> fields, string key1, string key2, out string value)
    {
        foreach (var kv in fields)
        {
            if ((string.Equals(kv.Key, key1, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(kv.Key, key2, StringComparison.OrdinalIgnoreCase)) &&
                !string.IsNullOrWhiteSpace(kv.Value))
            {
                value = kv.Value.Trim();
                return true;
            }
        }
        value = "";
        return false;
    }

    private static double? ParseReplayGainDb(string raw)
    {
        string cleaned = raw.Replace("dB", "", StringComparison.OrdinalIgnoreCase).Trim();
        return double.TryParse(cleaned, NumberStyles.Float, CultureInfo.InvariantCulture, out double db) &&
            double.IsFinite(db) ? Math.Clamp(db, -24, 18) : null;
    }

    private static double? ParsePositiveDouble(string raw) =>
        double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double val) &&
        double.IsFinite(val) && val > 0 ? val : null;

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(term => text.Contains(term, StringComparison.OrdinalIgnoreCase));

    private static void ApplyFilenameFallbacks(ParsedAudioFile file, string rawStem)
    {
        if (file.TrackNumber <= 0)
        {
            var m = Regex.Match(rawStem, @"^(?<no>\d{1,3})[\s._\-]+(?<rest>.+)$");
            if (m.Success && int.TryParse(m.Groups["no"].Value, out int parsedNo))
            {
                file.TrackNumber = parsedNo;
                if (string.Equals(file.Title, rawStem, StringComparison.Ordinal))
                {
                    file.Title = m.Groups["rest"].Value.Trim();
                }
            }
        }
        if (file.DiscNumber <= 0) file.DiscNumber = 1;
        if (string.IsNullOrWhiteSpace(file.Artist))
            file.Artist = string.IsNullOrWhiteSpace(file.Composer) ? "未知演奏者" : file.Composer;
        if (string.IsNullOrWhiteSpace(file.Composer)) file.Composer = file.Artist;
        if (string.IsNullOrWhiteSpace(file.WorkName)) file.WorkName = file.Album;
        if (string.IsNullOrWhiteSpace(file.Subtitle)) file.Subtitle = file.WorkName;
    }

    private static int ParseTrackIndex(string raw)
    {
        string first = raw.Split('/')[0].Trim();
        return int.TryParse(first, out int n) && n > 0 ? n : 0;
    }

    private static bool ReadExact(Stream stream, Span<byte> buffer)
    {
        int readTotal = 0;
        while (readTotal < buffer.Length)
        {
            int n = stream.Read(buffer[readTotal..]);
            if (n == 0) return false;
            readTotal += n;
        }
        return true;
    }
}
