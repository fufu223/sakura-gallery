using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismShelf.Features.Series;

/// <summary>宿主在多个系列页之间复用此实例，保留会话关联、未写入的草稿和最近选项。</summary>
/// <remarks>在 WPF 调度线程创建和使用。每个显式 Records 目录独立，未设置目录的会话仅占用内存。</remarks>
public sealed class SeriesSession
{
    private readonly Dictionary<string, SeriesLedger> ledgers = new(StringComparer.OrdinalIgnoreCase);
    internal static SeriesSession Default { get; } = new();
    internal ScanDepth Depth { get; set; } = ScanDepth.Children;

    /// <summary>获取指定记录目录的编辑状态；空路径使用内存会话。</summary>
    internal SeriesLedger GetLedger(string? root)
    {
        string key = string.IsNullOrWhiteSpace(root) ? "" : root;
        if (key.Length > 0)
        {
            try { key = SeriesPaths.DirectoryPath(key); }
            catch (Exception ex) when (SeriesPaths.IsPathFailure(ex)) { /* 保留无效路径，以只读警示和草稿呈现。 */ }
        }
        if (!ledgers.TryGetValue(key, out var ledger)) ledgers.Add(key, ledger = new(key.Length == 0 ? null : key));
        return ledger;
    }
}

internal sealed record SeriesEntry(
    [property: JsonRequired] string Source,
    [property: JsonRequired] string? Target,
    [property: JsonRequired] string[] Ignored);
internal sealed record SeriesDocument([property: JsonRequired] int Version, [property: JsonRequired] SeriesEntry[] Entries);

internal sealed class SeriesLedger(string? root)
{
    private static readonly StringComparer paths = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, SeriesEntry> entries = new(paths);
    private readonly HashSet<string> edits = new(paths);
    private bool loaded;
    private long revision;
    private byte[]? baseline;
    private (string Source, SeriesEntry? Previous)? undo;
    internal string? Problem { get; private set; }
    internal bool SessionOnly => root is null;
    internal bool Dirty => edits.Count > 0;
    internal bool CanUndo => undo.HasValue;
    internal string? LastSource { get; set; }
    internal string? LastTarget { get; set; }

    /// <summary>读取指定源的已确认目标及已忽略候选。</summary>
    internal SeriesEntry ForSource(string source) => entries.GetValueOrDefault(source) ?? new(source, null, []);

    /// <summary>保留前一状态，确认、解除关联或更新忽略清单。</summary>
    internal void Apply(SeriesEntry next)
    {
        undo = (next.Source, entries.GetValueOrDefault(next.Source));
        Set(next.Source, next);
    }

    /// <summary>恢复上一次操作前的关联及忽略清单，返回被恢复的源路径。</summary>
    internal string? Undo()
    {
        if (undo is not { } change) return null;
        Set(change.Source, change.Previous);
        undo = null;
        return change.Source;
    }

    private void Set(string source, SeriesEntry? value)
    {
        if (value is null || (value.Target is null && value.Ignored.Length == 0)) entries.Remove(source);
        else entries[source] = value;
        edits.Add(source);
        revision++;
    }

    /// <summary>后台读取记录。失败时保留本次会话草稿，后续可重试。</summary>
    internal async Task LoadAsync()
    {
        await gate.WaitAsync();
        try { await ReadIfNeededAsync(); }
        finally { gate.Release(); }
    }

    private async Task ReadIfNeededAsync()
    {
        if (loaded || root is null) return;
        try
        {
            var (data, diskEntries) = await Task.Run(() => ReadDocument(root));
            foreach (var entry in diskEntries)
            {
                if (!edits.Contains(entry.Source)) entries[entry.Source] = entry;
            }
            baseline = data;
            loaded = true;
            Problem = null;
        }
        catch (Exception ex) when (ex is JsonException || SeriesPaths.IsPathFailure(ex) || ex is InvalidDataException)
        {
            Problem = $"无法读取系列记录，已保护原文件。{ex.Message}";
        }
    }

    /// <summary>只写显式 Records 目录中的独立文件。写入失败、格式不兼容或外部更改均保留编辑。</summary>
    internal async Task SaveAsync()
    {
        if (root is null) return;
        await gate.WaitAsync();
        try
        {
            await ReadIfNeededAsync();
            if (!loaded || !Dirty) return;
            var snapshot = new SeriesDocument(1, entries.Values.OrderBy(e => e.Source, paths).ToArray());
            long version = revision;
            var expected = baseline;
            baseline = await Task.Run(() => WriteDocument(root, expected, snapshot));
            if (revision == version) edits.Clear();
            Problem = null;
        }
        catch (Exception ex) when (ex is JsonException || SeriesPaths.IsPathFailure(ex) || ex is InvalidDataException)
        {
            Problem = $"系列记录未保存，草稿仍在本次会话。{ex.Message}";
        }
        finally { gate.Release(); }
    }

    private static string GetRecordPath(string directory)
    {
        string full = SeriesPaths.DirectoryPath(directory);
        SeriesPaths.RequireDirectory(full);
        return Path.Combine(full, "studio-series.json");
    }

    private static byte[]? ReadBytes(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new IOException("系列记录必须是普通文件。");
            return File.ReadAllBytes(path);
        }
        catch (FileNotFoundException) { return null; }
    }

    private static (byte[]? Data, SeriesEntry[] Entries) ReadDocument(string directory)
    {
        var data = ReadBytes(GetRecordPath(directory));
        if (data is null) return (null, []);
        var document = JsonSerializer.Deserialize<SeriesDocument>(data, json);
        if (document is not { Version: 1, Entries: not null }) throw new InvalidDataException("无法识别系列记录格式或版本。");
        var sources = new HashSet<string>(paths);
        foreach (var item in document.Entries)
        {
            if (item is null || !IsAbsolute(item.Source) || !sources.Add(item.Source) ||
                (item.Target is not null && !IsAbsolute(item.Target)) || item.Ignored is null || item.Ignored.Any(p => !IsAbsolute(p)))
                throw new InvalidDataException("系列记录包含不完整或重复的关联。");
        }
        return (data, document.Entries);
    }

    private static bool IsAbsolute(string? value) => !string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value);

    private static byte[] WriteDocument(string directory, byte[]? expected, SeriesDocument state)
    {
        string path = GetRecordPath(directory);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(state, json);
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(data);
                stream.Flush(true);
            }
            var current = ReadBytes(path);
            // 即使一次加载成功，下一次保存前也可能已经有其他进程编辑或损坏了原始记录。
            if (expected is null ? current is not null : current is null || !expected.AsSpan().SequenceEqual(current))
                throw new IOException("记录已在其他位置更改，请核对原文件。");
            if (current is null) File.Move(temp, path);
            else File.Replace(temp, path, null);
            return data;
        }
        finally
        {
            if (created && File.Exists(temp)) File.Delete(temp);
        }
    }
}
