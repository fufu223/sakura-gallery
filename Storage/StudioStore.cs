using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Media.Imaging;

namespace PrismShelf.Storage;

/// <summary>用户亲选的读取位置与保存目录。null 表示未注册。</summary>
public sealed record StudioPaths
{
    public string? Anime { get; init; }
    public string? Novel { get; init; }
    public string? Gallery { get; init; }
    public string? Music { get; init; }
    /// <summary>只读工作台 index.json 的完整文件路径。</summary>
    public string? Index { get; init; }
    public string? Stills { get; init; }
    public string? Pages { get; init; }
    public string? Records { get; init; }
}

/// <summary>一张已保存的无损留影，带有绝对图片路径、可空原片键与播放时刻。</summary>
public sealed record StudioStill(string File, string? Source, TimeSpan At);

/// <summary>协调本机路径引导、显式选择的个人记录和带溯源的 PNG 输出。供界面线程调用。</summary>
public sealed class StudioStore
{
    private const string RecordsName = "studio-records.json";
    private const string StillMetadata = "/tEXt/{str=StudioStill}";
    private const string ChapterMetadata = "/tEXt/{str=StudioChapter}";
    private static readonly StringComparer Keys = StringComparer.OrdinalIgnoreCase;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private readonly string bootstrap;
    private StudioPaths? registered;
    private RecordsData records = RecordsData.Empty();
    private List<StudioStill> stills = [];
    private string? pathWarning;
    private string? recordsWarning;
    private string? stillsWarning;

    /// <summary>从最小引导配置恢复选择。首次打开只读磁盘，不创建目录或默认记录。</summary>
    public StudioStore()
    {
        string? isolated = Environment.GetEnvironmentVariable("PRISMSHELF_DATA");
        string data = string.IsNullOrWhiteSpace(isolated)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PrismShelf")
            : isolated;
        bootstrap = Path.Combine(Path.GetFullPath(data), "studio-paths.json");
        try
        {
            registered = ReadJson<StudioPaths>(bootstrap);
            Paths = Normalize(registered ?? new());
            ValidateBoundaries(Paths);
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            Paths = new();
            pathWarning = $"无法读取路径配置，原文件已保留。{error.Message}";
            return;
        }

        if (Paths.Records is { } folder)
        {
            try
            {
                records = LoadRecords(folder);
            }
            catch (Exception error) when (IsRecoverable(error))
            {
                recordsWarning = $"个人记录暂时只读。{error.Message}";
            }
        }
        (stills, stillsWarning) = LoadStills(Paths.Stills);
    }

    /// <summary>上一次成功应用的设置，与设置页草稿独立。</summary>
    public StudioPaths Paths { get; private set; } = new();

    /// <summary>当前留影目录中的作品，最新在前。</summary>
    public IReadOnlyList<StudioStill> Stills => stills.AsReadOnly();

    /// <summary>读取失败或恢复降级的可展示原因，正常时为 null。</summary>
    public string? Warning
    {
        get
        {
            string warnings = string.Join(Environment.NewLine, new[] { pathWarning, recordsWarning, stillsWarning }.OfType<string>());
            return warnings.Length == 0 ? null : warnings;
        }
    }

    /// <summary>校验并应用草稿。新注册的记录目录接收本次会话的收藏、进度和手记。</summary>
    /// <remarks>目录冲突、缺失、已有资料损坏或写入失败会抛出异常，保留已应用设置供重试。</remarks>
    public void ApplyPaths(StudioPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        StudioPaths next = Normalize(paths);
        ValidateBoundaries(next);
        foreach (string directory in ReadRoots(next).Concat(WriteRoots(next)))
        {
            RequireDirectory(directory);
        }
        if (next.Index is not null && !File.Exists(next.Index))
        {
            throw new FileNotFoundException("找不到选择的工作台 index.json。", next.Index);
        }

        using var registrationLock = LockDocument(bootstrap);
        // 即使此前成功读过，也要防止另一窗口或外部工具修改后的文件被旧草稿覆盖。
        StudioPaths? current = ReadJson<StudioPaths>(bootstrap);
        if (pathWarning is not null && current is not null)
        {
            throw new InvalidDataException("原路径配置读取失败。请先备份并修复原文件，再重新打开藏馆。");
        }
        if (pathWarning is null && current != registered)
        {
            throw new IOException("路径配置已被其他窗口修改，请重新打开后再应用。");
        }

        string? recordFile = next.Records is null ? null : Path.Combine(next.Records, RecordsName);
        using var recordsLock = recordFile is null ? null : LockDocument(recordFile);
        RecordsData nextRecords = next.Records is null
            ? (Paths.Records is null ? records : RecordsData.Empty())
            : LoadRecords(next.Records);
        bool migrateSession = Paths.Records is null && recordFile is not null && !records.IsEmpty;
        if (migrateSession)
        {
            nextRecords.Merge(records);
        }
        var recovered = LoadStills(next.Stills);
        StudioPaths? selection = next == new StudioPaths() ? null : next;
        if (current != selection)
        {
            SaveSelection(selection);
        }
        if (migrateSession)
        {
            try
            {
                WriteJson(recordFile!, nextRecords);
            }
            catch
            {
                // 两个文件可能分属不同卷。记录写入失败时恢复路径引导，保留会话草稿供重试。
                SaveSelection(current);
                throw;
            }
        }
        registered = selection;
        Paths = next;
        records = nextRecords;
        (stills, stillsWarning) = recovered;
        pathWarning = null;
        recordsWarning = null;
    }

    /// <summary>在选定留影目录原子保存真实帧及原片溯源，成功后立即加入留影列表。</summary>
    /// <remarks>必须在 frame 所属线程调用或传入冻结的图像。目录未选或编码、写入失败时可用原帧重试。</remarks>
    public StudioStill SaveStill(BitmapSource frame, string? source, TimeSpan at)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentOutOfRangeException.ThrowIfLessThan(at, TimeSpan.Zero);
        string folder = RequireOutput(Paths.Stills, "番剧留影");
        var origin = new StillOrigin(source, at);
        string file = SavePng(frame, folder, "prism-still", JsonMetadata(StillMetadata, origin));
        var still = new StudioStill(file, source, at);
        stills.Insert(0, still);
        return still;
    }

    /// <summary>在选定彩页目录无损保存插图并返回绝对文件路径，失败时抛出异常供重试。</summary>
    public string SaveIllustration(BitmapSource image, string chapterLabel)
    {
        ArgumentNullException.ThrowIfNull(image);
        string folder = RequireOutput(Paths.Pages, "小说彩页");
        char[] invalid = Path.GetInvalidFileNameChars();
        string label = new((chapterLabel ?? "").Where(character => !invalid.Contains(character)).Take(32).ToArray());
        var metadata = JsonMetadata(ChapterMetadata, chapterLabel ?? "");
        return SavePng(image, folder, "prism-page" + (label.Length == 0 ? "" : "-" + label), metadata);
    }

    /// <summary>从 PNG 读取完整的章节定位标签。普通图片、文件缺失或溯源损坏时返回 null。</summary>
    public string? GetIllustrationChapter(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || !Keys.Equals(Path.GetExtension(file), ".png"))
        {
            return null;
        }
        try
        {
            return ReadMetadata<string>(file, ChapterMetadata);
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            return null;
        }
    }

    /// <summary>切换作品收藏，记录目录未选时只影响本次会话。保存失败保留原状态。</summary>
    public void ToggleFavorite(string imageKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageKey);
        ChangeRecords(data =>
        {
            if (!data.Favorites.Remove(imageKey))
            {
                data.Favorites.Add(imageKey);
            }
        });
    }

    /// <summary>查询给定作品键是否已收藏。</summary>
    public bool IsFavorite(string imageKey) => records.Favorites.Contains(imageKey);

    /// <summary>保存素材播放位置。未选记录目录时仅在会话内生效，空来源忽略。</summary>
    public void SetProgress(string? source, TimeSpan position)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return;
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(position, TimeSpan.Zero);
        ChangeRecords(data => data.Progress[source] = position.Ticks);
    }

    /// <summary>读取素材进度；空来源或无记录时从零开始。</summary>
    public TimeSpan GetProgress(string? source) => source is not null && records.Progress.TryGetValue(source, out long ticks)
        ? TimeSpan.FromTicks(ticks) : TimeSpan.Zero;

    /// <summary>取得作品手记或宿主记忆的字符串，未保存时返回空串。</summary>
    public string GetNote(string key) => records.Notes.GetValueOrDefault(key, "");

    /// <summary>按键保存手记，空串移除。未选记录目录时只修改会话。</summary>
    public void SetNote(string key, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(text);
        ChangeRecords(data =>
        {
            if (text.Length == 0)
            {
                data.Notes.Remove(key);
            }
            else
            {
                data.Notes[key] = text;
            }
        });
    }

    /// <summary>取得画片的标签快照，未打标时返回空列表。</summary>
    public IReadOnlyList<string> GetTags(string key) => records.Tags.TryGetValue(key, out var tags)
        ? tags.Order(StringComparer.CurrentCultureIgnoreCase).ToArray() : [];

    /// <summary>一次保存多张画片的新增标签，忽略大小写和重复项。</summary>
    /// <returns>每张画片在本次写入中新增加的标签，供选择性撤销。</returns>
    public IReadOnlyDictionary<string, string[]> AddTags(IReadOnlyList<string> keys, IReadOnlyList<string> tags)
    {
        string[] targets = keys.Where(key => !string.IsNullOrWhiteSpace(key)).Distinct(Keys).ToArray();
        string[] labels = tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct(Keys).ToArray();
        Dictionary<string, string[]> added = new(Keys);
        if (targets.Length == 0 || labels.Length == 0)
        {
            return added;
        }
        ChangeRecords(data =>
        {
            foreach (string key in targets)
            {
                if (!data.Tags.TryGetValue(key, out var existing))
                {
                    existing = data.Tags[key] = new(Keys);
                }
                var delta = labels.Where(existing.Add).ToArray();
                if (delta.Length > 0)
                {
                    added.Add(key, delta);
                }
            }
        });
        return added;
    }

    /// <summary>从最新记录中只移除指定批次实际新增的标签，保留其他窗口或后续批次的其他标签。</summary>
    public void UndoTags(IReadOnlyDictionary<string, string[]> added)
    {
        ChangeRecords(data =>
        {
            foreach (var (key, delta) in added)
            {
                if (data.Tags.TryGetValue(key, out var existing))
                {
                    existing.ExceptWith(delta);
                    if (existing.Count == 0)
                    {
                        data.Tags.Remove(key);
                    }
                }
            }
        });
    }

    private void ChangeRecords(Action<RecordsData> change)
    {
        if (Paths.Records is not { } folder)
        {
            change(records);
            return;
        }
        try
        {
            RequireOutput(folder, "个人记录");
            string file = Path.Combine(folder, RecordsName);
            using var recordsLock = LockDocument(file);
            // 在锁内重读，既保留另一实例的最新记录，也不覆盖在本次会话中损坏的 JSON。
            RecordsData latest = LoadRecords(folder);
            change(latest);
            WriteJson(file, latest);
            records = latest;
            recordsWarning = null;
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            recordsWarning = $"个人记录未保存。{error.Message}";
            throw;
        }
    }

    private static RecordsData LoadRecords(string folder)
    {
        RequireDirectory(folder);
        string file = Path.Combine(folder, RecordsName);
        RecordsData? saved = ReadJson<RecordsData>(file);
        if (saved is null)
        {
            return RecordsData.Empty();
        }
        if (saved.Favorites is null || saved.Favorites.Any(string.IsNullOrWhiteSpace)
            || saved.Progress is null || saved.Progress.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value < 0)
            || saved.Notes is null || saved.Notes.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null)
            || saved.Tags is null || saved.Tags.Any(pair => string.IsNullOrWhiteSpace(pair.Key) || pair.Value is null || pair.Value.Any(string.IsNullOrWhiteSpace)))
        {
            throw new InvalidDataException("个人记录格式无效，原文件已保留。");
        }
        var data = RecordsData.Empty();
        data.Merge(saved);
        return data;
    }

    private sealed class RecordsData
    {
        public required HashSet<string> Favorites { get; init; }
        public required Dictionary<string, long> Progress { get; init; }
        public required Dictionary<string, string> Notes { get; init; }
        public Dictionary<string, HashSet<string>> Tags { get; init; } = new(Keys);
        [JsonIgnore] public bool IsEmpty => Favorites.Count == 0 && Progress.Count == 0 && Notes.Count == 0 && Tags.Count == 0;

        public static RecordsData Empty() => new() { Favorites = new(Keys), Progress = new(Keys), Notes = new(Keys) };

        public void Merge(RecordsData other)
        {
            Favorites.UnionWith(other.Favorites);
            foreach (var pair in other.Progress)
            {
                Progress[pair.Key] = pair.Value;
            }
            foreach (var pair in other.Notes)
            {
                Notes[pair.Key] = pair.Value;
            }
            foreach (var (key, labels) in other.Tags)
            {
                if (!Tags.TryGetValue(key, out var existing))
                {
                    existing = Tags[key] = new(Keys);
                }
                existing.UnionWith(labels);
            }
        }
    }

    private sealed record StillOrigin(string? Source, TimeSpan At);

    private static (List<StudioStill>, string?) LoadStills(string? folder)
    {
        List<StudioStill> result = [];
        if (folder is null)
        {
            return (result, null);
        }
        int unavailable = 0;
        try
        {
            RequireDirectory(folder);
            foreach (string file in Directory.EnumerateFiles(folder, "prism-still-*.png").OrderDescending(Keys))
            {
                try
                {
                    var origin = ReadMetadata<StillOrigin>(file, StillMetadata);
                    if (origin is null || origin.At < TimeSpan.Zero)
                    {
                        throw new InvalidDataException("留影溯源无效。");
                    }
                    result.Add(new(file, origin.Source, origin.At));
                }
                catch (Exception error) when (IsRecoverable(error))
                {
                    unavailable++;
                }
            }
        }
        catch (Exception error) when (IsRecoverable(error))
        {
            return (result, $"无法读取留影目录。{error.Message}");
        }
        return (result, unavailable == 0 ? null : $"有 {unavailable} 张留影暂时无法读取，原图已保留。");
    }

    private static BitmapMetadata JsonMetadata<T>(string query, T value)
    {
        // PNG 文本块使用 Latin-1；以 Base64 包装 UTF-8 JSON，中文路径与完整章标均可无损恢复。
        var metadata = new BitmapMetadata("png");
        metadata.SetQuery(query, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)));
        return metadata;
    }

    private static T? ReadMetadata<T>(string file, string query) where T : class
    {
        EnsureNoLink(file);
        using var stream = File.OpenRead(file);
        var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        return decoder.Frames[0].Metadata is BitmapMetadata meta && meta.GetQuery(query) is string encoded
            ? JsonSerializer.Deserialize<T>(Convert.FromBase64String(encoded)) : null;
    }

    private static string SavePng(BitmapSource image, string folder, string stem, BitmapMetadata metadata)
    {
        string file = Path.Combine(folder, $"{stem}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.png");
        AtomicWrite(file, stream =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image, null, metadata, null));
            encoder.Save(stream);
        }, replace: false);
        return file;
    }

    private string RequireOutput(string? folder, string label)
    {
        if (folder is null)
        {
            throw new InvalidOperationException($"请先在「保存路径」选择{label}目录，再重试。");
        }
        // 启动后路径也可能变成联接点，需要在每次写入前重新核对。
        ValidateBoundaries(Paths);
        RequireDirectory(folder);
        return folder;
    }

    private static StudioPaths Normalize(StudioPaths paths) => new()
    {
        Anime = FullPath(paths.Anime), Novel = FullPath(paths.Novel), Gallery = FullPath(paths.Gallery),
        Music = FullPath(paths.Music), Index = FullPath(paths.Index), Stills = FullPath(paths.Stills),
        Pages = FullPath(paths.Pages), Records = FullPath(paths.Records)
    };

    private static string? FullPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        if (!Path.IsPathFullyQualified(value) || value.StartsWith(@"\\?\", StringComparison.Ordinal)
            || value.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new InvalidDataException("请选择完整的本地或共享路径。");
        }
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
    }

    private static IEnumerable<string> ReadRoots(StudioPaths p) => new[]
        { p.Anime, p.Novel, p.Gallery, p.Music, p.Index is null ? null : Path.GetDirectoryName(p.Index) }.OfType<string>();

    private static IEnumerable<string> WriteRoots(StudioPaths p) => new[] { p.Stills, p.Pages, p.Records }.OfType<string>();

    private void ValidateBoundaries(StudioPaths paths)
    {
        if (paths.Index is { } index && !Keys.Equals(Path.GetFileName(index), "index.json"))
        {
            throw new InvalidDataException("请选择工作台的 index.json 文件。");
        }
        string[] sources = ReadRoots(paths).ToArray();
        string[] targets = WriteRoots(paths).ToArray();
        foreach (string location in sources.Concat(targets).Append(paths.Index).OfType<string>().Distinct(Keys))
        {
            EnsureNoLink(location);
        }
        if (sources.Any(source => ContainsPath(source, bootstrap)))
        {
            throw new InvalidDataException("该读取目录包含应用的路径配置，请选择更具体的素材目录。");
        }
        for (int i = 0; i < targets.Length; i++)
        {
            foreach (string other in sources.Concat(targets.Take(i)))
            {
                if (ContainsPath(other, targets[i]) || ContainsPath(targets[i], other))
                {
                    throw new InvalidDataException($"保存目录须与读取目录、其他保存目录相互独立。冲突位置：{targets[i]} 与 {other}");
                }
            }
        }
    }

    private static bool ContainsPath(string root, string path)
    {
        string relative = Path.GetRelativePath(root, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void RequireDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new DirectoryNotFoundException($"目录不存在或无法访问：{path}");
        }
    }

    private static void EnsureNoLink(string path)
    {
        for (string? current = path; current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException($"此位置包含链接或联接点，无法确认读写边界：{current}");
                }
            }
            catch (FileNotFoundException)
            {
                // 离线素材路径仍可恢复；执行具体操作时再检查所需目录是否可用。
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    private static T? ReadJson<T>(string file) where T : class
    {
        EnsureNoLink(file);
        try
        {
            using var stream = File.OpenRead(file);
            return JsonSerializer.Deserialize<T>(stream, JsonOptions)
                ?? throw new InvalidDataException($"资料为空：{file}");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    private void SaveSelection(StudioPaths? paths)
    {
        if (paths is null)
        {
            // 清除注册项只移除引导文件，保存在用户目录中的资料不受影响。
            File.Delete(bootstrap);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(bootstrap)!);
        WriteJson(bootstrap, paths);
    }

    private static void WriteJson<T>(string file, T data) =>
        AtomicWrite(file, stream => JsonSerializer.Serialize(stream, data, JsonOptions), replace: true);

    private static void AtomicWrite(string file, Action<FileStream> write, bool replace)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(file)!, $".prism-{Guid.NewGuid():N}.tmp");
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            try
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            catch
            {
                stream.Dispose();
                File.Delete(temporary);
                throw;
            }
        }
        try
        {
            File.Move(temporary, file, replace);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static IDisposable LockDocument(string path)
    {
        string id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));
        var mutex = new Mutex(false, "Local\\PrismShelf-" + id);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
            {
                throw new IOException("另一窗口正在保存，请稍后重试。");
            }
        }
        catch (AbandonedMutexException)
        {
            // 前一进程已退出。文件按同目录重命名提交，持锁后仍须校验原文档。
        }
        catch
        {
            mutex.Dispose();
            throw;
        }
        return new DocumentLock(mutex);
    }

    private sealed class DocumentLock(Mutex mutex) : IDisposable
    {
        public void Dispose()
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
        }
    }

    private static bool IsRecoverable(Exception error) => error is IOException or UnauthorizedAccessException
        or JsonException or InvalidDataException or ArgumentException or FormatException or InvalidOperationException
        or NotSupportedException or System.Runtime.InteropServices.COMException or System.Security.SecurityException;
}
