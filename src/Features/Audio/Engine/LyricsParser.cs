using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PrismShelf.Features.Audio.Engine;

/// <summary>只读解析侧载与内嵌歌词，行时间和逐字时间使用同一时间轴。</summary>
internal static class LyricsParser
{
    private const string Clock = @"([0-9]{1,3}):([0-9]{1,2})(?:[.:]([0-9]{1,3}))?";
    private static readonly Regex Stamp = new(@"\[" + Clock + @"\]", RegexOptions.Compiled);
    private static readonly Regex Word = new("<" + Clock + ">", RegexOptions.Compiled);
    private static readonly Regex Offset = new(@"\[offset:\s*([+-]?[0-9]+)\s*\]", RegexOptions.IgnoreCase);

    static LyricsParser()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>在两兆字节上限内读取歌词；损坏或不可访问的文件返回空列表。</summary>
    internal static IReadOnlyList<AudioLyricLine> Read(string path)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 2 * 1024 * 1024) return [];
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return Parse(Decode(bytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return [];
        }
    }

    private static string Decode(byte[] bytes)
    {
        var data = bytes.AsSpan();
        if (data.StartsWith(Encoding.Unicode.Preamble)) return Encoding.Unicode.GetString(data[2..]);
        if (data.StartsWith(Encoding.BigEndianUnicode.Preamble)) return Encoding.BigEndianUnicode.GetString(data[2..]);
        if (data.StartsWith(Encoding.UTF8.Preamble)) return Encoding.UTF8.GetString(data[3..]);
        if (bytes.Length >= 4 && bytes.Length % 2 == 0)
        {
            if (bytes[1] == 0 && bytes[3] == 0) return Encoding.Unicode.GetString(bytes);
            if (bytes[0] == 0 && bytes[2] == 0) return Encoding.BigEndianUnicode.GetString(bytes);
        }
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 两种旧编码存在交集；优先严格解码，再比较假名和半角乱码特征。
            string? japanese = TryDecode(932, bytes);
            string? chinese = TryDecode(54936, bytes);
            if (japanese is null) return chinese ?? "";
            if (chinese is null) return japanese;
            int score = 0;
            foreach (char c in japanese)
            {
                if (c is >= 'ぁ' and <= 'ヿ') score += 3;
                if (c is >= '｡' and <= 'ﾟ' or >= '\uE000' and <= '\uF8FF') score -= 2;
            }
            return score > 0 ? japanese : chinese;
        }
    }

    private static string? TryDecode(int codePage, byte[] bytes)
    {
        try
        {
            return Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static TimeSpan Time(Match match) => TimeSpan.FromMilliseconds(
        int.Parse(match.Groups[1].Value) * 60000 + int.Parse(match.Groups[2].Value) * 1000 +
        int.Parse(match.Groups[3].Value.PadRight(3, '0')));

    /// <summary>正偏移提前显示；同一时间的多行按原文、罗马音和译文合并。</summary>
    internal static IReadOnlyList<AudioLyricLine> Parse(string text)
    {
        var entries = new List<AudioLyricLine>();
        int.TryParse(Offset.Match(text).Groups[1].Value, out int ms);
        var advance = TimeSpan.FromMilliseconds(ms);
        var plain = new List<string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = Offset.Replace(raw.Trim(), "");
            var stamps = Stamp.Matches(line);
            string content = Stamp.Replace(line, "").Trim();
            string primary = Word.Replace(content, "");
            if (string.IsNullOrWhiteSpace(primary)) continue;
            if (stamps.Count == 0)
            {
                if (!primary.StartsWith('[') && plain.Count < 80) plain.Add(primary);
                continue;
            }
            var words = new List<LyricCue>();
            int removed = 0;
            foreach (Match mark in Word.Matches(content))
            {
                words.Add(new(Time(mark) - advance, mark.Index - removed));
                removed += mark.Length;
            }
            foreach (Match stamp in stamps)
            {
                var start = Time(stamp) - advance;
                entries.Add(new(start, primary) { Cues = words, RepeatShift = start - (Time(stamps[0]) - advance) });
            }
        }
        if (entries.Count == 0)
        {
            return plain.Select((s, i) => new AudioLyricLine(TimeSpan.FromSeconds(i * 6) - advance, s)).ToList();
        }
        return entries.GroupBy(x => Math.Round(x.Time.TotalMilliseconds / 50)).OrderBy(g => g.Key).Select(group =>
        {
            var lines = group.DistinctBy(x => x.Primary).Take(3).ToArray();
            return lines[0] with
            {
                Secondary = lines.Length == 3 ? lines[1].Primary : "",
                Translation = lines.Length >= 2 ? lines[^1].Primary : "",
            };
        }).ToList();
    }
}
