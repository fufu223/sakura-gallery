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
/// 内存/磁盘 JSON 缓存与并发节流封面缓存。支持 <c>PRISMSHELF_ANIME_API_BASE</c> 指向离线测试服务。
/// </summary>
internal sealed class BangumiCatalogClient
{
    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private const int MaxImageBytes = 6 * 1024 * 1024;
    private const int MaxMemoryImages = 150;
    private const long MaxDiskCacheBytes = 200L * 1024 * 1024;
    private const long TargetDiskCacheBytes = 160L * 1024 * 1024;
    private static readonly TimeSpan MaxDiskCacheAge = TimeSpan.FromDays(14);

    private static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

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
    private readonly ConcurrentDictionary<string, Task<BitmapSource?>> inflightImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim imageThrottle = new(6, 6);

    static BangumiCatalogClient()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("SakuraGallery/5.0 (https://github.com/sakura-gallery)");
    }

    public BangumiCatalogClient(string cacheDirectory)
    {
        cacheDir = cacheDirectory;
        string? customApi = Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_API_BASE");
        apiBase = !string.IsNullOrWhiteSpace(customApi) ? customApi.TrimEnd('/') : "https://api.bgm.tv";
        _ = Task.Run(() => PruneDiskCache(cacheDir));
    }

    /// <summary>获取周一至周日每日放送番剧列表（失败时返回空列表或缓存）。</summary>
    public async Task<IReadOnlyList<AnimeSubject>> GetCalendarAsync(CancellationToken token)
    {
        string cacheFile = Path.Combine(cacheDir, "calendar.json");
        string json = await FetchJsonWithCacheAsync($"{apiBase}/calendar", cacheFile, TimeSpan.FromHours(6), token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        var list = new List<AnimeSubject>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            foreach (var dayNode in doc.RootElement.EnumerateArray())
            {
                int dayId = dayNode.TryGetProperty("weekday", out var wd) && wd.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out int d) ? d : 1;
                string dayName = dayId is >= 1 and <= 7 ? WeekdayNames[dayId] : "一";
                if (!dayNode.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) continue;

                foreach (var item in items.EnumerateArray())
                {
                    var subject = ParseCalendarItem(item, dayName);
                    if (subject is not null) list.Add(subject);
                }
            }
        }
        catch (JsonException)
        {
        }
        return list;
    }

    /// <summary>按 B 站式多维筛选与排序分页检索全网番剧目录。</summary>
    public async Task<AnimeCatalogPage> SearchCatalogPageAsync(
        AnimeCatalogFilter filter,
        int offset,
        int limit,
        CancellationToken token)
    {
        int safeLimit = Math.Clamp(limit, 6, 40);
        int safeOffset = Math.Max(0, offset);
        var page = await ExecuteSearchPageAsync(filter, regionOverride: null, safeOffset, safeLimit, token).ConfigureAwait(false);

        // Bangumi 对欧美地区常标记为「美国」，首屏返回 0 条时自动回退重试一次。
        if (page.Items.Count == 0 && safeOffset == 0 && string.Equals(filter.Region, "欧美", StringComparison.Ordinal))
        {
            page = await ExecuteSearchPageAsync(filter, regionOverride: "美国", safeOffset, safeLimit, token).ConfigureAwait(false);
        }
        return page;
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

    private async Task<AnimeCatalogPage> ExecuteSearchPageAsync(
        AnimeCatalogFilter filter,
        string? regionOverride,
        int offset,
        int limit,
        CancellationToken token)
    {
        string url = $"{apiBase}/v0/search/subjects?limit={limit}&offset={offset}";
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

        string region = regionOverride ?? filter.Region;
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
        string payloadJson = JsonSerializer.Serialize(payload);
        string cacheKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{url}|{payloadJson}")))[..20];
        string cacheFile = Path.Combine(cacheDir, "search", $"{cacheKey}.json");

        string body = await PostJsonWithCacheAsync(url, payloadJson, cacheFile, TimeSpan.FromMinutes(10), token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
        {
            return new AnimeCatalogPage([], 0, offset, false);
        }

        return ParseSearchPage(body, offset);
    }

    /// <summary>获取指定番剧的正片与 OVA/SP 分集列表。</summary>
    public async Task<IReadOnlyList<AnimeEpisode>> GetEpisodesAsync(string subjectId, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(subjectId)) return [];
        string cacheFile = Path.Combine(cacheDir, $"ep-{SanitizeFileName(subjectId)}.json");
        string json = await FetchJsonWithCacheAsync(
            $"{apiBase}/v0/episodes?subject_id={Uri.EscapeDataString(subjectId)}&limit=100&offset=0",
            cacheFile,
            TimeSpan.FromHours(12),
            token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return [];

        var result = new List<AnimeEpisode>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
            int fallback = 1;
            foreach (var ep in data.EnumerateArray())
            {
                int type = ep.TryGetProperty("type", out var tEl) && tEl.TryGetInt32(out int t) ? t : 0;
                if (type is not (0 or 1)) continue;
                int sort = ep.TryGetProperty("sort", out var sEl) && sEl.TryGetDouble(out double sd) ? Math.Max(1, (int)Math.Round(sd)) : fallback;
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
        }
        catch (JsonException)
        {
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
        DandanPlayClient.FetchDanmakuAsync(Http, customBase, appId, appSecret, title, episode, token);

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
        Task<BitmapSource?> sharedTask = inflightImages.GetOrAdd(cacheKey, _ => LoadImageCoreAsync(normalized, cacheKey, decodeWidth));
        try
        {
            return await sharedTask.WaitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<BitmapSource?> LoadImageCoreAsync(string url, string cacheKey, int decodeWidth)
    {
        using var innerCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var innerToken = innerCts.Token;
        bool acquired = false;
        try
        {
            await imageThrottle.WaitAsync(innerToken).ConfigureAwait(false);
            acquired = true;

            string imgDir = Path.Combine(cacheDir, "img");
            Directory.CreateDirectory(imgDir);
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..20];
            string filePath = Path.Combine(imgDir, $"{hash}.bin");

            byte[]? bytes = null;
            if (File.Exists(filePath))
            {
                bytes = await File.ReadAllBytesAsync(filePath, innerToken).ConfigureAwait(false);
            }
            else
            {
                using var resp = await Http.GetAsync(url, innerToken).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                if (resp.Content.Headers.ContentLength > MaxImageBytes) return null;
                bytes = await resp.Content.ReadAsByteArrayAsync(innerToken).ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > MaxImageBytes) return null;
                await File.WriteAllBytesAsync(filePath, bytes, innerToken).ConfigureAwait(false);
            }

            BitmapSource? bmp = DecodeFrozen(bytes, decodeWidth);
            if (bmp is not null)
            {
                PutLruImage(cacheKey, bmp);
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
            inflightImages.TryRemove(cacheKey, out _);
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

    private async Task<string> PostJsonWithCacheAsync(string url, string payloadJson, string cacheFile, TimeSpan ttl, CancellationToken token)
    {
        try
        {
            if (File.Exists(cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < ttl)
            {
                string cached = await File.ReadAllTextAsync(cacheFile, token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(cached)) return cached;
            }
        }
        catch (IOException)
        {
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payloadJson, Encoding.UTF8, "application/json"),
                };
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
                if (resp.IsSuccessStatusCode)
                {
                    string body = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    if (body.Length > 0 && body.Length <= MaxResponseBytes)
                    {
                        try
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                            await File.WriteAllTextAsync(cacheFile, body, Encoding.UTF8, token).ConfigureAwait(false);
                        }
                        catch (IOException)
                        {
                        }
                        return body;
                    }
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                if (token.IsCancellationRequested) throw;
                if (attempt == 0)
                {
                    await Task.Delay(260, token).ConfigureAwait(false);
                }
            }
        }

        if (File.Exists(cacheFile))
        {
            try { return await File.ReadAllTextAsync(cacheFile, token).ConfigureAwait(false); } catch (IOException) { }
        }
        return "";
    }

    private async Task<string> FetchJsonWithCacheAsync(string url, string cacheFile, TimeSpan ttl, CancellationToken token)
    {
        try
        {
            if (File.Exists(cacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) < ttl)
            {
                return await File.ReadAllTextAsync(cacheFile, token).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
        }

        try
        {
            using var resp = await Http.GetAsync(url, token).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                string body = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (body.Length > 0 && body.Length <= MaxResponseBytes)
                {
                    try
                    {
                        Directory.CreateDirectory(cacheDir);
                        await File.WriteAllTextAsync(cacheFile, body, Encoding.UTF8, token).ConfigureAwait(false);
                    }
                    catch (IOException)
                    {
                    }
                    return body;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            if (token.IsCancellationRequested) throw;
        }

        if (File.Exists(cacheFile))
        {
            try { return await File.ReadAllTextAsync(cacheFile, token).ConfigureAwait(false); } catch (IOException) { }
        }
        return "";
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
        double score = item.TryGetProperty("rating", out var r) && r.TryGetProperty("score", out var sc) && sc.TryGetDouble(out double sd) ? sd : 0;
        int eps = item.TryGetProperty("eps", out var epEl) && epEl.TryGetInt32(out int e) && e > 0 ? e : 0;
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

    private static AnimeCatalogPage ParseSearchPage(string json, int offset)
    {
        var list = new List<AnimeSubject>();
        int total = 0;
        bool hasExplicitTotal = false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("total", out var totEl) && totEl.TryGetInt32(out int totVal) && totVal >= 0)
            {
                total = totVal;
                hasExplicitTotal = true;
            }
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            {
                return new AnimeCatalogPage([], 0, offset, false);
            }

            foreach (var item in data.EnumerateArray())
            {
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
                double score = item.TryGetProperty("rating", out var r) && r.TryGetProperty("score", out var sc) && sc.TryGetDouble(out double sd) ? sd : 0;
                int eps = item.TryGetProperty("total_episodes", out var epEl) && epEl.TryGetInt32(out int e) && e > 0 ? e : 0;
                if (eps == 0 && item.TryGetProperty("eps", out var e2El) && e2El.TryGetInt32(out int e2) && e2 > 0)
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
        }
        catch (JsonException)
        {
        }

        int finalTotal = hasExplicitTotal ? total : offset + list.Count;
        bool hasMore = hasExplicitTotal && list.Count > 0 && offset + list.Count < total;
        return new AnimeCatalogPage(list, finalTotal, offset, hasMore);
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

    private static int ReadCollectionCount(JsonElement item)
    {
        if (!item.TryGetProperty("collection", out var col) || col.ValueKind != JsonValueKind.Object) return 0;
        int sum = 0;
        foreach (string key in new[] { "wish", "doing", "collect" })
        {
            if (col.TryGetProperty(key, out var v) && v.TryGetInt32(out int n) && n > 0) sum += n;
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
