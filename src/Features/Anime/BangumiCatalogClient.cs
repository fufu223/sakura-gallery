using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Anime;

/// <summary>
/// Bangumi 开放 API（<c>api.bgm.tv</c>）只读客户端，支持服务端多维筛选、分页、
/// 磁盘 JSON 缓存与并发节流封面缓存。支持 <c>PRISMSHELF_ANIME_API_BASE</c> 指向离线测试服务。
/// </summary>
internal sealed class BangumiCatalogClient
{
    private const int MaxImageBytes = 6 * 1024 * 1024;
    private const int MaxMemoryImages = 150;
    private const long MaxDiskCacheBytes = 200L * 1024 * 1024;
    private const long TargetDiskCacheBytes = 160L * 1024 * 1024;
    private static readonly TimeSpan MaxDiskCacheAge = TimeSpan.FromDays(14);

    private static readonly string[] WeekdayNames = ["", "一", "二", "三", "四", "五", "六", "日"];
    private static readonly HashSet<string> OriginMetaStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        "原创", "漫画改", "小说改", "游戏改",
    };

    private readonly string apiBase;
    private readonly string cacheDir;
    private readonly object lruLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource Bitmap)>> lruMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, BitmapSource Bitmap)> lruList = new();
    private readonly ConcurrentDictionary<(string Key, int Version), Lazy<Task<BitmapSource?>>> inflightImages = new();
    private readonly SemaphoreSlim imageThrottle = new(6, 6);
    private readonly SemaphoreSlim episodePrefetch = new(1, 1);

    /// <summary>按数据目录及测试服务隔离缓存，并在后台回收超龄文件。</summary>
    public BangumiCatalogClient(string cacheDirectory)
    {
        string? customApi = Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_API_BASE");
        apiBase = !string.IsNullOrWhiteSpace(customApi) ? customApi.TrimEnd('/') : "https://api.bgm.tv";
        // 正式环境沿用旧文件名；自定义服务的放送表和分集不能与正式数据相互覆盖。
        cacheDir = string.IsNullOrWhiteSpace(customApi) ? cacheDirectory : Path.Combine(cacheDirectory, CacheKey(apiBase));
        _ = Task.Run(() => PruneDiskCache(cacheDirectory));
    }

    private static string CacheKey(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..20];

    /// <summary>获取放送表的首个有效快照；无缓存且请求失败时抛出请求异常。</summary>
    public async Task<IReadOnlyList<AnimeSubject>> GetCalendarAsync(CancellationToken token) =>
        (await ReadCalendarAsync(token).ConfigureAwait(false)).Value;

    /// <summary>读取放送表；过期时立即返回有效快照，并在同一刷新预算内后台更新。</summary>
    internal Task<AnimeJsonResult<IReadOnlyList<AnimeSubject>>> ReadCalendarAsync(CancellationToken token) =>
        AnimeJsonCache.ReadAsync(Path.Combine(cacheDir, "calendar.json"), TimeSpan.FromHours(6), ParseCalendar,
            (http, ct) => AnimeJsonCache.FetchAsync(http, $"{apiBase}/calendar", null, ct), token);

    private static IReadOnlyList<AnimeSubject> ParseCalendar(string json)
    {
        var list = new List<AnimeSubject>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new JsonException("放送表格式无效。");
        foreach (var dayNode in doc.RootElement.EnumerateArray())
        {
            int dayId = dayNode.TryGetProperty("weekday", out var wd) && wd.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int d) ? d : 1;
            string dayName = dayId is >= 1 and <= 7 ? WeekdayNames[dayId] : "一";
            if (!dayNode.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) throw new JsonException("缺少放送条目。");

            foreach (var item in items.EnumerateArray())
            {
                list.Add(ParseCalendarItem(item, dayName) ?? throw new JsonException("放送条目缺少编号或标题。"));
            }
        }
        return list;
    }

    /// <summary>取得筛选页的首个有效快照；仅有效空页表示没有匹配结果。</summary>
    public async Task<AnimeCatalogPage> SearchCatalogPageAsync(AnimeCatalogFilter filter, int offset, int limit, CancellationToken token) =>
        (await ReadCatalogPageAsync(filter, offset, limit, token).ConfigureAwait(false)).Value;

    /// <summary>读取独立分页快照；过期时后台校验，同一筛选条件与偏移量共用刷新任务。</summary>
    internal Task<AnimeJsonResult<AnimeCatalogPage>> ReadCatalogPageAsync(
        AnimeCatalogFilter filter, int offset, int limit, CancellationToken token)
    {
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 6, 40);
        string url = SearchUrl(limit, offset);
        string payload = BuildSearchPayload(filter);
        string path = Path.Combine(cacheDir, "search", CacheKey($"{url}|{payload}") + ".json");
        return AnimeJsonCache.ReadAsync(path, TimeSpan.FromMinutes(10), json => ParseSearchPage(json, offset),
            FetchPageAsync, token, timeout: TimeSpan.FromSeconds(15));

        async Task<string> FetchPageAsync(HttpClient http, CancellationToken ct)
        {
            string json = await FetchSearchAsync(http, payload, ct).ConfigureAwait(false);
            // 只对有效空页做地区别名回退，避免把错误页当成「欧美」无结果。
            if (filter.Region == "欧美" && ParseSearchPage(json, offset).Items.Count == 0)
            {
                string fallback = BuildSearchPayload(filter with { Region = "美国" });
                return await FetchSearchAsync(http, fallback, ct).ConfigureAwait(false);
            }
            return json;
        }

        async Task<string> FetchSearchAsync(HttpClient http, string body, CancellationToken ct)
        {
            // 整页慢查询超过首轮预算时，改查两个小窗口，共用原页的截止时间与缓存键。
            TimeSpan? firstTimeout = limit == 20 ? TimeSpan.FromSeconds(6) : null;
            try
            {
                return await AnimeJsonCache.FetchAsync(http, url, body, ct, firstTimeout: firstTimeout).ConfigureAwait(false);
            }
            catch (TimeoutException) when (limit == 20)
            {
                return await FetchSplitPageAsync(http, body, offset, ct).ConfigureAwait(false);
            }
        }
    }

    private string SearchUrl(int limit, int offset) => $"{apiBase}/v0/search/subjects?limit={limit}&offset={offset}";

    private async Task<string> FetchSplitPageAsync(HttpClient http, string payload, int offset, CancellationToken token)
    {
        const int size = 10;
        Task<string> ReadPartAsync(int start) => AnimeJsonCache.FetchAsync(http, SearchUrl(size, start), payload,
            token, retryTransient: false);

        string head = await ReadPartAsync(offset).ConfigureAwait(false);
        using var first = JsonDocument.Parse(head);
        var items = ReadDataArray(first.RootElement);
        int count = items.GetArrayLength();
        int? total = first.RootElement.TryGetProperty("total", out var value) && value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out int n) && n >= 0 ? n : null;
        if (total <= offset + count || count < size && total is null) return head;
        if (count != size) throw new JsonException("目录分页与总条数不一致。");

        // 只有下半页也有效才覆盖原快照，避免暂时的空响应导致后续卡片消失。
        string tail = await ReadPartAsync(offset + size).ConfigureAwait(false);
        using var second = JsonDocument.Parse(tail);
        var rest = ReadDataArray(second.RootElement);
        if (rest.GetArrayLength() > size || rest.GetArrayLength() < size && total > offset + size + rest.GetArrayLength())
        {
            throw new JsonException("目录下半页与总条数不一致。");
        }
        return JsonSerializer.Serialize(new { total, data = items.EnumerateArray().Concat(rest.EnumerateArray()) });
    }

    /// <summary>兼容旧调用签名的单页目录检索。</summary>
    public async Task<IReadOnlyList<AnimeSubject>> SearchCatalogAsync(
        string? query,
        string? genre,
        string? year,
        string? status,
        int limit,
        CancellationToken token)
    {
        var filter = new AnimeCatalogFilter(
            Query: query?.Trim() ?? "",
            Sort: string.IsNullOrWhiteSpace(query) ? "heat" : "match",
            Style: string.IsNullOrWhiteSpace(genre) || genre == "全部" ? "全部风格" : genre,
            Year: string.IsNullOrWhiteSpace(year) || year == "全部" ? "全部年份" : year);
        var page = await SearchCatalogPageAsync(filter, 0, limit, token).ConfigureAwait(false);
        return page.Items;
    }

    private static string BuildSearchPayload(AnimeCatalogFilter filter)
    {
        string keyword = filter.Query?.Trim() ?? "";
        string sort = keyword.Length > 0
            ? "match"
            : filter.Sort switch
            {
                "score" => "score",
                _ => "heat",
            };

        var metaTags = new List<string>();
        var tags = new List<string>();
        var filterNode = new Dictionary<string, object> { ["type"] = new[] { 2 } };

        if (sort == "score")
        {
            filterNode["rank"] = new[] { ">0" };
        }

        string region = filter.Region;
        if (!string.IsNullOrWhiteSpace(region) && region != "全部地区" && region != "全部")
        {
            metaTags.Add(region == "国产" ? "中国" : region);
        }

        if (!string.IsNullOrWhiteSpace(filter.Version) && filter.Version != "全部版本" && filter.Version != "全部")
        {
            metaTags.Add(filter.Version);
        }

        if (!string.IsNullOrWhiteSpace(filter.Style) && filter.Style != "全部风格" && filter.Style != "全部")
        {
            if (OriginMetaStyles.Contains(filter.Style))
            {
                metaTags.Add(filter.Style);
            }
            else
            {
                tags.Add(filter.Style);
            }
        }

        if (metaTags.Count > 0) filterNode["meta_tags"] = metaTags;
        if (tags.Count > 0) filterNode["tag"] = tags;

        if (!string.IsNullOrWhiteSpace(filter.Year) && filter.Year != "全部年份" && filter.Year != "全部")
        {
            if (int.TryParse(filter.Year, out int yr))
            {
                filterNode["air_date"] = new[] { $">={yr}-01-01", $"<={yr}-12-31" };
            }
            else if (filter.Year == "2019-2015")
            {
                filterNode["air_date"] = new[] { ">=2015-01-01", "<=2019-12-31" };
            }
            else if (filter.Year == "更早")
            {
                filterNode["air_date"] = new[] { "<=2014-12-31" };
            }
        }
        else if (keyword.Length == 0 && string.Equals(filter.Sort, "recent", StringComparison.Ordinal))
        {
            filterNode["air_date"] = new[] { ">=2025-01-01" };
        }

        var payload = new Dictionary<string, object>
        {
            ["keyword"] = keyword,
            ["sort"] = sort,
            ["filter"] = filterNode,
        };
        return JsonSerializer.Serialize(payload);
    }

    /// <summary>取得指定番剧的正片与特别篇；过期缓存立即可用，后台刷新留给下次读取。</summary>
    /// <exception cref="HttpRequestException">无可用缓存且网络或数据校验失败。</exception>
    public Task<IReadOnlyList<AnimeEpisode>> GetEpisodesAsync(string subjectId, CancellationToken token) =>
        GetEpisodesAsync(subjectId, token, null);

    /// <summary>取得分集快照，并可在后台刷新成功后接收一次更新。</summary>
    /// <remarks>回调沿用调用方同步上下文。取消只停止本次等待及通知，不打断其他订阅者。</remarks>
    /// <exception cref="HttpRequestException">无可用缓存且网络或数据校验失败。</exception>
    public async Task<IReadOnlyList<AnimeEpisode>> GetEpisodesAsync(string subjectId, CancellationToken token,
        Action<IReadOnlyList<AnimeEpisode>>? onRefreshed)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(subjectId)) return [];
        var result = await ReadEpisodesAsync(subjectId, token);
        token.ThrowIfCancellationRequested();
        if (result.Refresh is not null && onRefreshed is not null)
        {
            _ = NotifyEpisodesAsync(result.Refresh, onRefreshed, token);
        }
        return result.Value;
    }

    private static async Task NotifyEpisodesAsync(Task<IReadOnlyList<AnimeEpisode>> refresh,
        Action<IReadOnlyList<AnimeEpisode>> onRefreshed, CancellationToken token)
    {
        // 即使刷新已经完成，也先让界面应用返回的旧快照，再在下一轮调度中更新。
        await Task.Yield();
        try
        {
            var episodes = await refresh.WaitAsync(token);
            if (!token.IsCancellationRequested) onRefreshed(episodes);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // 刷新失败保留旧分集，取消后不通知已切换的放映室。
        }
    }

    private Task<AnimeJsonResult<IReadOnlyList<AnimeEpisode>>> ReadEpisodesAsync(string subjectId, CancellationToken token)
    {
        string path = Path.Combine(cacheDir, $"ep-{SanitizeFileName(subjectId)}.json");
        string url = $"{apiBase}/v0/episodes?subject_id={Uri.EscapeDataString(subjectId)}&limit=100&offset=0";
        return AnimeJsonCache.ReadAsync(path, TimeSpan.FromHours(12), ParseEpisodes,
            (http, ct) => AnimeJsonCache.FetchAsync(http, url, null, ct), token);
    }

    /// <summary>仅为稳定首屏串行预取前三部，繁忙时不排队；播放器可直接复用同一请求。</summary>
    internal async Task PrefetchEpisodesAsync(IEnumerable<AnimeSubject> items, CancellationToken token)
    {
        try
        {
            await Task.Delay(450, token).ConfigureAwait(false);
            if (!episodePrefetch.Wait(0)) return;
            try
            {
                foreach (var item in items.Where(s => s.Episodes.Count == 0).DistinctBy(s => s.Id).Take(3))
                {
                    token.ThrowIfCancellationRequested();
                    // 共享下载不会随页面取消；占用名额直到这一部真正结束，切页只取消后续作品。
                    var result = await ReadEpisodesAsync(item.Id, CancellationToken.None).ConfigureAwait(false);
                    if (result.Refresh is not null) await result.Refresh.ConfigureAwait(false);
                }
            }
            finally
            {
                episodePrefetch.Release();
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // 网络异常时终止本批预取，不占用前台目录和播放请求的预算。
        }
    }

    private static IReadOnlyList<AnimeEpisode> ParseEpisodes(string json)
    {
        var result = new List<AnimeEpisode>();
        using var doc = JsonDocument.Parse(json);
        var data = ReadDataArray(doc.RootElement);
        int fallback = 1;
        foreach (var ep in data.EnumerateArray())
        {
            if (!ep.TryGetProperty("sort", out _) && !ep.TryGetProperty("ep", out _) && !ep.TryGetProperty("id", out _) &&
                GetString(ep, "name_cn").Length == 0 && GetString(ep, "name").Length == 0)
            {
                throw new JsonException("分集条目无效。");
            }
            int type = ep.TryGetProperty("type", out var tEl) && tEl.ValueKind == JsonValueKind.Number && tEl.TryGetInt32(out int t) ? t : 0;
            if (type is not (0 or 1)) continue;
            int sort = ep.TryGetProperty("sort", out var sEl) && sEl.ValueKind == JsonValueKind.Number && sEl.TryGetDouble(out double sd) ? Math.Max(1, (int)Math.Round(sd)) : fallback;
            string nameCn = GetString(ep, "name_cn");
            string name = GetString(ep, "name");
            bool isSp = type == 1;
            result.Add(new AnimeEpisode(
                Index: sort,
                Label: isSp ? $"SP{sort}" : sort.ToString("00"),
                Title: !string.IsNullOrWhiteSpace(nameCn) ? nameCn : !string.IsNullOrWhiteSpace(name) ? name : $"第 {sort} 集",
                IsSpecial: isSp));
            fallback++;
        }
        return result.OrderBy(e => e.IsSpecial).ThenBy(e => e.Index).ToList();
    }

    /// <summary>委托 <see cref="DandanPlayClient"/> 执行真实两步匹配拉取弹幕，失败静默降级返回空列表。</summary>
    public Task<IReadOnlyList<AnimeDanmakuItem>> FetchDanmakuAsync(
        string title,
        int episode,
        string? customBase,
        string? appId,
        string? appSecret,
        CancellationToken token) =>
        DandanPlayClient.FetchDanmakuAsync(AnimeNetwork.Catalog, customBase, appId, appSecret, title, episode, token);

    /// <summary>同步查询定容 LRU 内存图片缓存（命中时零延迟渲染）。</summary>
    public BitmapSource? TryGetCachedImage(string? url, int decodeWidth = 240)
    {
        string normalized = NormalizeImageUrl(url);
        if (normalized.Length == 0) return null;
        string cacheKey = $"{normalized}@{decodeWidth}";
        lock (lruLock)
        {
            if (lruMap.TryGetValue(cacheKey, out var node))
            {
                lruList.Remove(node);
                lruList.AddFirst(node);
                return node.Value.Bitmap;
            }
        }
        return null;
    }

    /// <summary>
    /// 并发节流加载并缓存海报/剧照图片（定容 LRU 150 张 + 磁盘 + 请求去重）。
    /// 共享下载使用独立超时令牌，调用方取消仅中断自身等待而不传染其他可见卡片。
    /// </summary>
    public async Task<BitmapSource?> LoadImageAsync(string? url, CancellationToken token, int decodeWidth = 240)
    {
        string normalized = NormalizeImageUrl(url);
        if (normalized.Length == 0 || !Uri.TryCreate(normalized, UriKind.Absolute, out _))
        {
            return null;
        }
        if (TryGetCachedImage(normalized, decodeWidth) is { } cached)
        {
            return cached;
        }

        string cacheKey = $"{normalized}@{decodeWidth}";
        // 先发布共享任务再启动读取，避免同步完成的磁盘命中永久留在进行中列表。
        var taskKey = (cacheKey, AnimeNetwork.Version);
        var sharedTask = inflightImages.GetOrAdd(taskKey, _ => new Lazy<Task<BitmapSource?>>(
            () => LoadImageCoreAsync(normalized, taskKey, decodeWidth))).Value;
        try
        {
            return await sharedTask.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<BitmapSource?> LoadImageCoreAsync(string url, (string Key, int Version) taskKey, int decodeWidth)
    {
        using var innerCts = new CancellationTokenSource(AnimeNetwork.Catalog.Timeout);
        var innerToken = innerCts.Token;
        bool acquired = false;
        try
        {
            await imageThrottle.WaitAsync(innerToken).ConfigureAwait(false);
            acquired = true;

            string imgDir = Path.Combine(cacheDir, "img");
            Directory.CreateDirectory(imgDir);
            string hash = CacheKey(url);
            string filePath = Path.Combine(imgDir, $"{hash}.bin");

            byte[]? bytes = null;
            if (File.Exists(filePath))
            {
                bytes = await File.ReadAllBytesAsync(filePath, innerToken).ConfigureAwait(false);
            }
            else
            {
                using var resp = await AnimeNetwork.Catalog.GetAsync(url, innerToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                if (resp.Content.Headers.ContentLength > MaxImageBytes) return null;
                bytes = await resp.Content.ReadAsByteArrayAsync(innerToken).ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > MaxImageBytes) return null;
                await File.WriteAllBytesAsync(filePath, bytes, innerToken).ConfigureAwait(false);
            }

            BitmapSource? bmp = DecodeFrozen(bytes, decodeWidth);
            if (bmp is not null)
            {
                PutLruImage(taskKey.Key, bmp);
            }
            return bmp;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException or OperationCanceledException)
        {
            return null;
        }
        finally
        {
            if (acquired) imageThrottle.Release();
            inflightImages.TryRemove(taskKey, out _);
        }
    }

    private void PutLruImage(string cacheKey, BitmapSource bmp)
    {
        lock (lruLock)
        {
            if (lruMap.TryGetValue(cacheKey, out var existing))
            {
                lruList.Remove(existing);
                existing.Value = (cacheKey, bmp);
                lruList.AddFirst(existing);
                return;
            }
            var node = lruList.AddFirst((cacheKey, bmp));
            lruMap[cacheKey] = node;
            while (lruList.Count > MaxMemoryImages && lruList.Last is { } oldest)
            {
                lruList.RemoveLast();
                lruMap.Remove(oldest.Value.Key);
            }
        }
    }

    private static void PruneDiskCache(string rootDir)
    {
        try
        {
            if (!Directory.Exists(rootDir)) return;
            DateTime cutoff = DateTime.UtcNow - MaxDiskCacheAge;
            var entries = new List<FileInfo>();
            long totalBytes = 0;

            foreach (string file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
            {
                // 跳过播放壳页目录，避免清理正在使用的离线脚本。
                if (file.Contains(Path.DirectorySeparatorChar + "player-shell" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    var info = new FileInfo(file);
                    if (info.LastWriteTimeUtc < cutoff)
                    {
                        info.Delete();
                        continue;
                    }
                    entries.Add(info);
                    totalBytes += info.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }

            if (totalBytes <= MaxDiskCacheBytes) return;
            foreach (FileInfo old in entries.OrderBy(f => f.LastWriteTimeUtc))
            {
                if (totalBytes <= TargetDiskCacheBytes) break;
                try
                {
                    long size = old.Length;
                    old.Delete();
                    totalBytes -= size;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static AnimeSubject? ParseCalendarItem(JsonElement item, string weekday)
    {
        string id = item.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
        string nameCn = GetString(item, "name_cn");
        string name = GetString(item, "name");
        string title = !string.IsNullOrWhiteSpace(nameCn) ? nameCn : name;
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) return null;

        string poster = NormalizeImageUrl(ExtractImageUrl(item, "large") ?? ExtractImageUrl(item, "common") ?? ExtractImageUrl(item, "medium"));
        string still = NormalizeImageUrl(ExtractImageUrl(item, "landscape") ?? poster);
        string airDate = GetString(item, "air_date");
        string year = airDate.Length >= 4 ? airDate[..4] : "新番";
        double score = ReadScore(item);
        int eps = item.TryGetProperty("eps", out var epEl) && epEl.ValueKind == JsonValueKind.Number && epEl.TryGetInt32(out int e) && e > 0 ? e : 0;
        int collectionCount = ReadCollectionCount(item);
        string summary = TrimLead(GetString(item, "summary"));
        string genre = GuessGenre(title + " " + summary);
        string badge = item.TryGetProperty("badge", out var bEl) && bEl.ValueKind == JsonValueKind.String
            ? bEl.GetString() ?? "连载中"
            : $"周{weekday}更新";
        string epSummary = eps > 0 ? $"全{eps}话" : $"周{weekday}更新";

        return new AnimeSubject(
            Id: id,
            Title: title,
            Subtitle: $"{epSummary} · {year}",
            Lead: summary.Length > 0 ? summary : $"周{weekday}更新，来自 Bangumi 开放放送表。",
            Badge: badge,
            Genre: genre,
            Year: year,
            Weekday: weekday,
            Status: "连载中",
            Score: score,
            TotalEpisodes: eps > 0 ? eps : 12,
            PosterUrl: poster,
            StillUrl: still,
            Episodes: [],
            CollectionCount: collectionCount,
            FormatTag: "新番",
            EpisodeSummary: epSummary);
    }

    private static JsonElement ReadDataArray(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Array || (root.TryGetProperty("error", out var error) &&
            error.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)))
        {
            throw new JsonException("目录响应未提供有效列表。");
        }
        return data;
    }

    private static AnimeCatalogPage ParseSearchPage(string json, int offset)
    {
        var list = new List<AnimeSubject>();
        int total = 0;
        bool hasExplicitTotal = false;

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.TryGetProperty("total", out var totEl) && totEl.ValueKind == JsonValueKind.Number && totEl.TryGetInt32(out int totVal) && totVal >= 0)
        {
            total = totVal;
            hasExplicitTotal = true;
        }
        var data = ReadDataArray(doc.RootElement);
        int received = data.GetArrayLength();
        foreach (var item in data.EnumerateArray())
        {
            // 混入已删除或缺少标题的条目时保留其余作品，偏移量仍按服务端返回的槽位推进。
            if (item.ValueKind != JsonValueKind.Object) continue;
            string id = item.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
            string nameCn = GetString(item, "name_cn");
            string name = GetString(item, "name");
            string title = !string.IsNullOrWhiteSpace(nameCn) ? nameCn : name;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

            string poster = NormalizeImageUrl(
                ExtractImageUrl(item, "large") ?? ExtractImageUrl(item, "common") ?? GetString(item, "image"));
            string still = NormalizeImageUrl(ExtractImageUrl(item, "landscape") ?? poster);
            string date = GetString(item, "date");
            string year = date.Length >= 4 ? date[..4] : "动画";
            double score = ReadScore(item);
            int eps = item.TryGetProperty("total_episodes", out var epEl) && epEl.ValueKind == JsonValueKind.Number && epEl.TryGetInt32(out int e) && e > 0 ? e : 0;
            if (eps == 0 && item.TryGetProperty("eps", out var e2El) && e2El.ValueKind == JsonValueKind.Number && e2El.TryGetInt32(out int e2) && e2 > 0)
            {
                eps = e2;
            }
            int collectionCount = ReadCollectionCount(item);
            var metaTags = ReadStringArray(item, "meta_tags");
            string formatTag = PickFormatTag(metaTags);
            string epSummary = eps > 0 ? (formatTag == "剧场版" && eps == 1 ? "剧场版" : $"全{eps}话") : "连载中";
            string subtitle = $"{epSummary} · {year}";
            string heatBadge = FormatHeatBadge(collectionCount, score, eps);
            string summary = TrimLead(GetString(item, "summary"));
            string genre = metaTags.FirstOrDefault(t => t is not ("TV" or "剧场版" or "OVA" or "WEB" or "日本" or "中国" or "美国" or "欧美"))
                ?? GuessGenre(title + " " + summary);

            list.Add(new AnimeSubject(
                Id: id,
                Title: title,
                Subtitle: subtitle,
                Lead: summary.Length > 0 ? summary : $"{year} 年热门动画作品。",
                Badge: heatBadge,
                Genre: genre,
                Year: year,
                Weekday: "一",
                Status: eps > 0 && score > 0 ? "已完结" : "连载中",
                Score: score,
                TotalEpisodes: eps > 0 ? eps : 12,
                PosterUrl: poster,
                StillUrl: still,
                Episodes: [],
                CollectionCount: collectionCount,
                FormatTag: formatTag,
                EpisodeSummary: epSummary,
                Tags: metaTags));
        }

        if (list.Count == 0 && (received > 0 || total > offset))
        {
            throw new JsonException("检索页没有有效条目，保留上次可用快照。");
        }
        int nextOffset = offset + received;
        int finalTotal = hasExplicitTotal ? total : nextOffset;
        return new AnimeCatalogPage(list, finalTotal, offset, nextOffset < finalTotal, nextOffset);
    }

    internal static string FormatHeatBadge(int collectionCount, double score, int eps)
    {
        if (collectionCount >= 10000)
        {
            return $"{collectionCount / 10000.0:0.0}万追番";
        }
        if (collectionCount >= 100)
        {
            return $"{collectionCount}人追番";
        }
        if (score > 0)
        {
            return $"{score:0.0} 分";
        }
        return eps > 0 ? $"全{eps}话" : "新番";
    }

    private static double ReadScore(JsonElement item) =>
        item.TryGetProperty("rating", out var rating) && rating.ValueKind == JsonValueKind.Object &&
        rating.TryGetProperty("score", out var score) && score.ValueKind == JsonValueKind.Number &&
        score.TryGetDouble(out double value) ? value : 0;

    private static int ReadCollectionCount(JsonElement item)
    {
        if (!item.TryGetProperty("collection", out var col) || col.ValueKind != JsonValueKind.Object) return 0;
        int sum = 0;
        foreach (string key in new[] { "wish", "doing", "collect" })
        {
            if (col.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) && n > 0) sum += n;
        }
        return sum;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonElement node, string prop)
    {
        if (!node.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return [];
        var list = new List<string>();
        foreach (var el in arr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.String && el.GetString() is { Length: > 0 } s)
            {
                list.Add(s.Trim());
            }
        }
        return list;
    }

    private static string PickFormatTag(IReadOnlyList<string> metaTags)
    {
        if (metaTags.Contains("剧场版")) return "剧场版";
        if (metaTags.Contains("OVA")) return "OVA";
        if (metaTags.Contains("WEB")) return "WEB";
        if (metaTags.Contains("TV")) return "TV";
        return "";
    }

    private static string NormalizeImageUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string trimmed = raw.Trim();
        if (trimmed.StartsWith("http://lain.bgm.tv/", StringComparison.OrdinalIgnoreCase))
        {
            return "https://" + trimmed[7..];
        }
        return trimmed;
    }

    private static BitmapSource? DecodeFrozen(byte[] bytes, int decodeWidth)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = Math.Clamp(decodeWidth, 120, 1080);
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

    private static string? ExtractImageUrl(JsonElement node, string sizeKey)
    {
        if (node.TryGetProperty("images", out var imgs) && imgs.ValueKind == JsonValueKind.Object)
        {
            if (imgs.TryGetProperty(sizeKey, out var el) && el.ValueKind == JsonValueKind.String)
            {
                return el.GetString();
            }
        }
        return null;
    }

    private static string GetString(JsonElement node, string prop) =>
        node.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString()?.Trim() ?? "" : "";

    private static string TrimLead(string raw)
    {
        string flat = raw.Replace("\r", " ").Replace("\n", " ").Trim();
        return flat.Length > 64 ? flat[..64].TrimEnd() + "…" : flat;
    }

    private static string GuessGenre(string text)
    {
        if (text.Contains("奇幻") || text.Contains("魔法") || text.Contains("异世界")) return "奇幻";
        if (text.Contains("校园") || text.Contains("青春") || text.Contains("乐队")) return "校园";
        if (text.Contains("悬疑") || text.Contains("推理") || text.Contains("赛博")) return "悬疑";
        if (text.Contains("治愈") || text.Contains("日常") || text.Contains("雨")) return "治愈";
        return "精选";
    }

    private static string SanitizeFileName(string raw) =>
        string.Concat(raw.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
}
