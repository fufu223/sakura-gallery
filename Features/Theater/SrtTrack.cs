using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace PrismShelf.Features.Theater;

/// <summary>按绝对播放时间检索外挂 SRT 文本，区间左闭右开，支持重叠对白。</summary>
internal sealed class SrtTrack
{
    private readonly record struct Cue(TimeSpan Start, TimeSpan End, string Text);
    private readonly Cue[] cues;
    private readonly TimeSpan[] latestEnds;
    private int lastFirst = -1;
    private int lastEnd = -1;
    private string lastText = "";

    private SrtTrack(Cue[] cues)
    {
        this.cues = cues;
        latestEnds = new TimeSpan[cues.Length];
        TimeSpan end = TimeSpan.Zero;
        for (int i = 0; i < cues.Length; i++)
        {
            if (cues[i].End > end)
            {
                end = cues[i].End;
            }
            latestEnds[i] = end;
        }
    }

    /// <summary>读取 UTF-8 或携带字节序标记的 Unicode SRT；没有有效片段时报告格式错误。</summary>
    internal static SrtTrack Load(string file)
    {
        using FileStream stream = File.OpenRead(file);
        if (stream.Length > 4 * 1024 * 1024)
        {
            throw new InvalidDataException("字幕文件超过 4 MiB。");
        }
        using StreamReader reader = new(stream, new UTF8Encoding(false, true), true);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>解析有序或乱序的 SRT 时间段，跳过单个无效片段。</summary>
    internal static SrtTrack Parse(string source)
    {
        List<Cue> entries = [];
        string clean = source.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        foreach (string block in Regex.Split(clean, @"\n[ \t]*\n"))
        {
            string[] lines = block.Trim().Split('\n');
            int n = lines.Length > 0 && int.TryParse(lines[0], out _) ? 1 : 0;
            if (n + 1 >= lines.Length)
            {
                continue;
            }
            string[] times = lines[n].Split("-->", 2, StringSplitOptions.TrimEntries);
            if (times.Length != 2 || !TryTime(times[0], out TimeSpan start) ||
                !TryTime(times[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), out TimeSpan end) || end <= start)
            {
                continue;
            }
            string text = string.Join('\n', lines.Skip(n + 1)).Trim();
            text = Regex.Replace(text, @"</?(?:i|b|u)>", "", RegexOptions.IgnoreCase);
            if (text.Length > 0)
            {
                entries.Add(new Cue(start, end, text));
            }
        }
        if (entries.Count == 0)
        {
            throw new InvalidDataException("未找到有效的 SRT 时间段。");
        }
        return new SrtTrack(entries.OrderBy(cue => cue.Start).ToArray());
    }

    private static bool TryTime(string? text, out TimeSpan time) => TimeSpan.TryParseExact(text?.Trim().Replace('.', ','),
        [@"hh\:mm\:ss\,fff", @"h\:mm\:ss\,fff"], CultureInfo.InvariantCulture, out time);

    /// <summary>返回当前所有有效对白，未命中时返回空字符串。</summary>
    internal string At(TimeSpan time)
    {
        int low = 0;
        int high = cues.Length;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (cues[mid].Start <= time)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }
        int end = low;
        int first = end;
        while (first > 0 && latestEnds[first - 1] > time)
        {
            first--;
        }
        if (first == end)
        {
            return "";
        }
        if (end - first == 1 && first == lastFirst && end == lastEnd)
        {
            return lastText;
        }
        lastFirst = first;
        lastEnd = end;
        lastText = end - first == 1 ? cues[first].Text : string.Join('\n', cues[first..end].Where(cue => cue.End > time).Select(cue => cue.Text));
        return lastText;
    }
}
