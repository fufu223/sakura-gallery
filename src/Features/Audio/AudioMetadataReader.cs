using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Audio;

/// <summary>单首音频文件的原始解析结果，供专辑聚合与视图构建使用。</summary>
internal sealed class ParsedAudioFile
{
    public string FilePath { get; init; } = "";
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Composer { get; set; } = "";
    public string Album { get; set; } = "";
    public string WorkName { get; set; } = "";
    public string Label { get; set; } = "";
    public string CatalogNumber { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
    public string LinerNotes { get; set; } = "";
    public int TrackNumber { get; set; }
    public string FormatLabel { get; set; } = "AUDIO";
    public TimeSpan Duration { get; set; }
    public byte[]? EmbeddedCover { get; set; }
    public string EmbeddedLyrics { get; set; } = "";
    public IReadOnlyList<AudioLyricLine> Lyrics { get; set; } = [];
}

/// <summary>
/// 纯 C# 只读音频元数据与歌词解析器（零外部依赖）。
/// 支持 FLAC（STREAMINFO/VORBIS_COMMENT/PICTURE）、WAV（fmt/data/LIST-INFO）、
/// MP3（ID3v2.3/v2.4）、同名 .lrc 三语歌词与目录封面解码。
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

    public static readonly string[] SupportedExtensions = [".flac", ".wav", ".mp3", ".m4a", ".aac", ".wma", ".ogg"];

    /// <summary>判断文件扩展名是否属于受支持的音频格式。</summary>
    public static bool IsSupportedAudio(string path)
    {
        string ext = Path.GetExtension(path);
        return SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>以只读共享方式解析单个音频文件及其同名 LRC 歌词，不修改原目录。</summary>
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
            using var stream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            switch (ext)
            {
                case ".flac":
                    ReadFlac(stream, result);
                    break;
                case ".wav":
                    ReadWav(stream, result);
                    break;
                case ".mp3":
                    ReadMp3(stream, result);
                    break;
                default:
                    result.FormatLabel = $"{ext.TrimStart('.').ToUpperInvariant()}";
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 损坏或受限文件保留文件名兜底，避免拖垮整张唱片架扫描。
        }

        ApplyFilenameFallbacks(result, fallbackTitle);

        string lrcPath = Path.ChangeExtension(filePath, ".lrc");
        if (File.Exists(lrcPath))
        {
            try
            {
                string lrcText = File.ReadAllText(lrcPath, Encoding.UTF8);
                result.Lyrics = ParseLrc(lrcText);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        if (result.Lyrics.Count == 0 && !string.IsNullOrWhiteSpace(result.EmbeddedLyrics))
        {
            result.Lyrics = ParseLrc(result.EmbeddedLyrics);
        }

        return result;
    }

    /// <summary>安全解码内嵌封面字节为冻结的 360px 缩略图，失败则返回 null。</summary>
    public static BitmapSource? DecodeCoverBytes(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0 || bytes.Length > MaxCoverBytes)
        {
            return null;
        }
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
            if (!Directory.Exists(directory))
            {
                return null;
            }
            var candidates = Directory.EnumerateFiles(directory)
                .Where(f => CoverExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (candidates.Count == 0)
            {
                return null;
            }
            string? picked = candidates.FirstOrDefault(f =>
                CoverNames.Any(n => string.Equals(Path.GetFileNameWithoutExtension(f), n, StringComparison.OrdinalIgnoreCase)))
                ?? candidates.FirstOrDefault();
            if (picked is null)
            {
                return null;
            }
            var info = new FileInfo(picked);
            if (info.Length <= 0 || info.Length > MaxCoverBytes)
            {
                return null;
            }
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
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var entries = new List<(TimeSpan Time, string Text)>();
        foreach (string rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }
            var matches = LrcTimestampRegex.Matches(line);
            if (matches.Count == 0)
            {
                continue;
            }
            string content = LrcTimestampRegex.Replace(line, "").Trim();
            if (content.Length == 0)
            {
                continue;
            }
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
            // 纯文本歌词兜底：按顺序等间隔展示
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
            if (texts.Count >= 3)
            {
                grouped.Add(new AudioLyricLine(time, texts[0], texts[1], texts[2]));
            }
            else if (texts.Count == 2)
            {
                grouped.Add(new AudioLyricLine(time, texts[0], "", texts[1]));
            }
            else
            {
                grouped.Add(new AudioLyricLine(time, texts[0]));
            }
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
        if (string.IsNullOrWhiteSpace(file.Artist))
        {
            file.Artist = string.IsNullOrWhiteSpace(file.Composer) ? "未知演奏者" : file.Composer;
        }
        if (string.IsNullOrWhiteSpace(file.Composer))
        {
            file.Composer = file.Artist;
        }
        if (string.IsNullOrWhiteSpace(file.WorkName))
        {
            file.WorkName = file.Album;
        }
        if (string.IsNullOrWhiteSpace(file.Subtitle))
        {
            file.Subtitle = file.WorkName;
        }
    }

    private static void ReadFlac(Stream stream, ParsedAudioFile target)
    {
        Span<byte> magic = stackalloc byte[4];
        if (!ReadExact(stream, magic) || Encoding.ASCII.GetString(magic) != "fLaC")
        {
            return;
        }

        Span<byte> header = stackalloc byte[4];
        Span<byte> info = stackalloc byte[18];
        while (ReadExact(stream, header))
        {
            bool isLast = (header[0] & 0x80) != 0;
            int blockType = header[0] & 0x7F;
            int length = (header[1] << 16) | (header[2] << 8) | header[3];
            long nextPos = stream.Position + length;

            if (blockType == 0 && length >= 18) // STREAMINFO
            {
                if (ReadExact(stream, info))
                {
                    uint sampleRate = (uint)((info[10] << 12) | (info[11] << 4) | (info[12] >> 4));
                    int bitsPerSample = (((info[12] & 0x01) << 4) | (info[13] >> 4)) + 1;
                    ulong totalSamples = ((ulong)(info[13] & 0x0F) << 32)
                        | ((ulong)info[14] << 24)
                        | ((ulong)info[15] << 16)
                        | ((ulong)info[16] << 8)
                        | info[17];
                    if (sampleRate > 0)
                    {
                        target.Duration = TimeSpan.FromSeconds((double)totalSamples / sampleRate);
                        string khz = (sampleRate / 1000.0).ToString(sampleRate % 1000 == 0 ? "0" : "0.0");
                        target.FormatLabel = $"FLAC {bitsPerSample}bit/{khz}kHz";
                    }
                }
            }
            else if (blockType == 4 && length > 8 && length <= MaxTextBytes) // VORBIS_COMMENT
            {
                byte[] buf = new byte[length];
                if (ReadExact(stream, buf))
                {
                    ParseVorbisComment(buf, target);
                }
            }
            else if (blockType == 6 && length > 32 && length <= MaxCoverBytes && target.EmbeddedCover is null) // PICTURE
            {
                byte[] buf = new byte[length];
                if (ReadExact(stream, buf))
                {
                    target.EmbeddedCover = ExtractFlacPicture(buf);
                }
            }

            if (isLast || nextPos > stream.Length)
            {
                break;
            }
            stream.Position = nextPos;
        }
    }

    private static void ParseVorbisComment(byte[] data, ParsedAudioFile target)
    {
        int pos = 0;
        if (pos + 4 > data.Length) return;
        int vendorLen = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
        pos += 4 + Math.Max(0, vendorLen);
        if (pos + 4 > data.Length) return;
        int count = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
        pos += 4;

        for (int i = 0; i < count && pos + 4 <= data.Length; i++)
        {
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos, 4));
            pos += 4;
            if (len < 0 || pos + len > data.Length) break;
            string entry = Encoding.UTF8.GetString(data, pos, len);
            pos += len;
            int eq = entry.IndexOf('=');
            if (eq <= 0) continue;
            string key = entry[..eq].ToUpperInvariant();
            string val = entry[(eq + 1)..].Trim();
            if (val.Length == 0) continue;

            switch (key)
            {
                case "TITLE": target.Title = val; break;
                case "ARTIST": target.Artist = val; break;
                case "COMPOSER": target.Composer = val; break;
                case "ALBUM": target.Album = val; break;
                case "ALBUMARTIST" when string.IsNullOrWhiteSpace(target.Composer): target.Composer = val; break;
                case "DATE" or "YEAR": target.Year = val.Length >= 4 ? val[..4] : val; break;
                case "ORGANIZATION" or "LABEL" or "PUBLISHER": target.Label = val; break;
                case "CATALOGNUMBER" or "CATALOG": target.CatalogNumber = val; break;
                case "GENRE": target.Genre = val; break;
                case "COMMENT" or "DESCRIPTION": target.LinerNotes = val; break;
                case "LYRICS" or "UNSYNCEDLYRICS": target.EmbeddedLyrics = val; break;
                case "TRACKNUMBER":
                    target.TrackNumber = ParseTrackIndex(val);
                    break;
            }
        }
    }

    private static byte[]? ExtractFlacPicture(byte[] data)
    {
        int pos = 4; // picture type
        if (pos + 4 > data.Length) return null;
        int mimeLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
        pos += 4 + Math.Max(0, mimeLen);
        if (pos + 4 > data.Length) return null;
        int descLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
        pos += 4 + Math.Max(0, descLen) + 16; // width, height, depth, colors
        if (pos + 4 > data.Length) return null;
        int imgLen = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos, 4));
        pos += 4;
        if (imgLen <= 0 || imgLen > MaxCoverBytes || pos + imgLen > data.Length) return null;
        var bytes = new byte[imgLen];
        Buffer.BlockCopy(data, pos, bytes, 0, imgLen);
        return bytes;
    }

    private static void ReadWav(Stream stream, ParsedAudioFile target)
    {
        Span<byte> riff = stackalloc byte[12];
        if (!ReadExact(stream, riff) ||
            Encoding.ASCII.GetString(riff[..4]) != "RIFF" ||
            Encoding.ASCII.GetString(riff[8..12]) != "WAVE")
        {
            return;
        }

        int sampleRate = 44100;
        int bitsPerSample = 16;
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

            if (id == "fmt " && size >= 16)
            {
                if (ReadExact(stream, fmt))
                {
                    sampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..8]);
                    byteRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt[8..12]);
                    bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);
                }
            }
            else if (id == "data")
            {
                dataSize = size;
            }
            else if (id == "LIST" && size >= 4 && size <= MaxTextBytes)
            {
                if (ReadExact(stream, listType) && Encoding.ASCII.GetString(listType) == "INFO")
                {
                    byte[] infoBytes = new byte[size - 4];
                    if (ReadExact(stream, infoBytes))
                    {
                        ParseWavInfo(infoBytes, target);
                    }
                }
            }

            if (chunkEnd > stream.Length)
            {
                break;
            }
            stream.Position = chunkEnd;
        }

        if (byteRate > 0 && dataSize > 0)
        {
            target.Duration = TimeSpan.FromSeconds((double)dataSize / byteRate);
        }
        string khz = (sampleRate / 1000.0).ToString(sampleRate % 1000 == 0 ? "0" : "0.0");
        target.FormatLabel = $"WAV {bitsPerSample}bit/{khz}kHz";
    }

    private static void ParseWavInfo(byte[] data, ParsedAudioFile target)
    {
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
                case "INAM": target.Title = value; break;
                case "IART": target.Artist = value; break;
                case "IPRD": target.Album = value; break;
                case "ICRD": target.Year = value.Length >= 4 ? value[..4] : value; break;
                case "IGNR": target.Genre = value; break;
                case "ICMT": target.LinerNotes = value; break;
                case "ITRK": target.TrackNumber = ParseTrackIndex(value); break;
                case "IENG": target.Composer = value; break;
                case "ICOP": target.Label = value; break;
            }
        }
    }

    private static void ReadMp3(Stream stream, ParsedAudioFile target)
    {
        long fileLength = stream.Length;
        long audioStart = 0;
        target.FormatLabel = "MP3 320kbps";

        Span<byte> hdr = stackalloc byte[10];
        if (ReadExact(stream, hdr) && Encoding.ASCII.GetString(hdr[..3]) == "ID3")
        {
            int major = hdr[3];
            int tagSize = ReadSynchsafe(hdr[6..10]);
            audioStart = Math.Min(fileLength, 10 + tagSize);
            if (tagSize > 0 && tagSize <= MaxCoverBytes + MaxTextBytes)
            {
                byte[] tagData = new byte[tagSize];
                if (ReadExact(stream, tagData))
                {
                    ParseId3v2Frames(tagData, major, target);
                }
            }
        }

        // 用字节数估算兜底时长（播放打开后 MediaPlayer 会自动校正为精确值）。
        long audioBytes = Math.Max(0, fileLength - audioStart);
        if (audioBytes > 0)
        {
            target.Duration = TimeSpan.FromSeconds(audioBytes / 24000.0); // 约按 192 kbps 估算
        }
    }

    private static void ParseId3v2Frames(byte[] data, int majorVersion, ParsedAudioFile target)
    {
        int pos = 0;
        while (pos + 10 <= data.Length)
        {
            string id = Encoding.ASCII.GetString(data, pos, 4);
            if (id[0] == '\0') break;
            int frameSize = majorVersion == 4
                ? ReadSynchsafe(data.AsSpan(pos + 4, 4))
                : (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(pos + 4, 4));
            pos += 10;
            if (frameSize <= 0 || pos + frameSize > data.Length) break;

            var span = data.AsSpan(pos, frameSize);
            pos += frameSize;

            if (id == "APIC" && target.EmbeddedCover is null && span.Length > 8)
            {
                target.EmbeddedCover = ExtractId3Apic(span);
            }
            else if (id == "USLT" && span.Length > 6)
            {
                target.EmbeddedLyrics = DecodeId3Text(span[0], span[4..]);
            }
            else if (id.StartsWith('T') && span.Length > 1)
            {
                string val = DecodeId3Text(span[0], span[1..]).Trim('\0', ' ');
                if (val.Length == 0) continue;
                switch (id)
                {
                    case "TIT2": target.Title = val; break;
                    case "TPE1": target.Artist = val; break;
                    case "TCOM": target.Composer = val; break;
                    case "TPE2" when string.IsNullOrWhiteSpace(target.Composer): target.Composer = val; break;
                    case "TALB": target.Album = val; break;
                    case "TYER" or "TDRC": target.Year = val.Length >= 4 ? val[..4] : val; break;
                    case "TPUB": target.Label = val; break;
                    case "TCON": target.Genre = val; break;
                    case "TRCK": target.TrackNumber = ParseTrackIndex(val); break;
                }
            }
        }
    }

    private static byte[]? ExtractId3Apic(ReadOnlySpan<byte> frame)
    {
        byte enc = frame[0];
        int p = 1;
        while (p < frame.Length && frame[p] != 0) p++;
        p += 2; // null + picture type
        if (p >= frame.Length) return null;

        if (enc is 1 or 2)
        {
            while (p + 1 < frame.Length && (frame[p] != 0 || frame[p + 1] != 0)) p += 2;
            p += 2;
        }
        else
        {
            while (p < frame.Length && frame[p] != 0) p++;
            p += 1;
        }

        if (p >= frame.Length || frame.Length - p > MaxCoverBytes) return null;
        return frame[p..].ToArray();
    }

    private static string DecodeId3Text(byte encoding, ReadOnlySpan<byte> payload) => encoding switch
    {
        1 => Encoding.Unicode.GetString(payload),
        2 => Encoding.BigEndianUnicode.GetString(payload),
        3 => Encoding.UTF8.GetString(payload),
        _ => Encoding.Latin1.GetString(payload),
    };

    private static int ReadSynchsafe(ReadOnlySpan<byte> b) =>
        ((b[0] & 0x7F) << 21) | ((b[1] & 0x7F) << 14) | ((b[2] & 0x7F) << 7) | (b[3] & 0x7F);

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
