using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Anime;

/// <summary>
/// Bangumi 开放 API（<c>api.bgm.tv</c>）只读客户端，带本地磁盘与内存封面缓存。
/// 支持通过环境变量 <c>PRISMSHELF_ANIME_API_BASE</c> 指向离线测试服务。
/// </summary>
internal sealed class BangumiCatalogClient
{
    private const int MaxResponseBytes = 8 * 1024 * 1024;
    private const int MaxImageBytes = 6 * 1024 * 1024;

    private static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    private static readonly string[] WeekdayNames = ["", "一", "二", "三", "四", "五", "六", "日"];

    private readonly string apiBase;
    private readonly string danmakuBase;
    private readonly string cacheDir;
    private readonly ConcurrentDictionary<string, BitmapSource> memoryImages = new(StringComparer.OrdinalIgnoreCase);

    static BangumiCatalogClient()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("SakuraGallery/5.0 (https://github.com/sakura-gallery)");
    }

    public BangumiCatalogClient(string cacheDirectory)
    {
        cacheDir = cacheDirectory;
        string? customApi = Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_API_BASE");
        apiBase = !string.IsNullOrWhiteSpace(customApi) ? customApi.TrimEnd('/') : "https://api.bgm.tv";
        string? customDm = Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_DANMAKU_BASE");
        danmakuBase = !string.IsNullOrWhiteSpace(customDm) ? customDm.TrimEnd('/') : "https://api.dandanplay.net";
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

    /// <summary>按关键词、类型、年份与状态检索全网番剧目录。</summary>
    public async Task<IReadOnlyList<AnimeSubject>> SearchCatalogAsync(
        string? query,
        string? genre,
        string? year,
        string? status,
        int limit,
        CancellationToken token)
    {
        string url = $"{apiBase}/v0/search/subjects?limit={Math.Clamp(limit, 6, 40)}&offset=0";
        var tags = new List<string>();
        if (!string.IsNullOrWhiteSpace(genre) && genre != "全部") tags.Add(genre);
        if (!string.IsNullOrWhiteSpace(status) && status != "全部") tags.Add(status);

        var filter = new Dictionary<string, object> { ["type"] = new[] { 2 } };
        if (tags.Count > 0) filter["tag"] = tags;
        if (!string.IsNullOrWhiteSpace(year) && year != "全部" && int.TryParse(year, out int yr))
        {
            filter["air_date"] = new[] { $">={yr}-01-01", $"<={yr}-12-31" };
        }

        var payload = new Dictionary<string, object>
        {
            ["keyword"] = query?.Trim() ?? "",
            ["sort"] = string.IsNullOrWhiteSpace(query) ? "rank" : "match",
            ["filter"] = filter,
        };

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
            };
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return [];
            string body = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return ParseSearchResults(body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (token.IsCancellationRequested) throw;
            return [];
        }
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
                if (type is not (0 or 1)) continue; // 0=本篇, 1=SP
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

    /// <summary>拉取轻量弹幕（兼容弹弹play 开放格式或测试端点），失败静默降级返回空列表。</summary>
    public async Task<IReadOnlyList<AnimeDanmakuItem>> FetchDanmakuAsync(string title, int episode, CancellationToken token)
    {
        try
        {
            string url = $"{danmakuBase}/api/v2/comment/search?keyword={Uri.EscapeDataString(title)}&ep={episode}";
            using var resp = await Http.GetAsync(url, token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return [];
            string json = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("comments", out var comments) || comments.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<AnimeDanmakuItem>();
            foreach (var c in comments.EnumerateArray().Take(200))
            {
                string text = GetString(c, "m");
                if (string.IsNullOrWhiteSpace(text)) continue;
                double time = 0;
                string p = GetString(c, "p");
                if (!string.IsNullOrWhiteSpace(p))
                {
                    string[] parts = p.Split(',');
                    if (parts.Length > 0) double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out time);
                }
                else if (c.TryGetProperty("t", out var tEl) && tEl.TryGetDouble(out double td))
                {
                    time = td;
                }
                string color = GetString(c, "color");
                list.Add(new AnimeDanmakuItem(time, text, string.IsNullOrWhiteSpace(color) ? "#FFFFFF" : color));
            }
            return list;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return [];
        }
    }

    /// <summary>加载并缓存海报/剧照图片（内存 + 磁盘缓存），失败返回 null 由纯排版海报兜底。</summary>
    public async Task<BitmapSource?> LoadImageAsync(string? url, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out _)) return null;
        if (memoryImages.TryGetValue(url, out var cached)) return cached;

        try
        {
            string imgDir = Path.Combine(cacheDir, "img");
            Directory.CreateDirectory(imgDir);
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..20];
            string filePath = Path.Combine(imgDir, $"{hash}.bin");

            byte[]? bytes = null;
            if (File.Exists(filePath))
            {
                bytes = await File.ReadAllBytesAsync(filePath, token).ConfigureAwait(false);
            }
            else
            {
                using var resp = await Http.GetAsync(url, token).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) return null;
                if (resp.Content.Headers.ContentLength > MaxImageBytes) return null;
                bytes = await resp.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                if (bytes.Length == 0 || bytes.Length > MaxImageBytes) return null;
                await File.WriteAllBytesAsync(filePath, bytes, token).ConfigureAwait(false);
            }

            var bmp = DecodeFrozen(bytes);
            if (bmp is not null)
            {
                memoryImages[url] = bmp;
            }
            return bmp;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
        {
            return null;
        }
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

        string poster = ExtractImageUrl(item, "large") ?? ExtractImageUrl(item, "common") ?? "";
        string still = ExtractImageUrl(item, "landscape") ?? poster;
        string airDate = GetString(item, "air_date");
        string year = airDate.Length >= 4 ? airDate[..4] : "新番";
        double score = item.TryGetProperty("rating", out var r) && r.TryGetProperty("score", out var sc) && sc.TryGetDouble(out double sd) ? sd : 0;
        int eps = item.TryGetProperty("eps", out var epEl) && epEl.TryGetInt32(out int e) && e > 0 ? e : 12;
        string summary = TrimLead(GetString(item, "summary"));
        string genre = GuessGenre(title + " " + summary);
        string badge = item.TryGetProperty("badge", out var bEl) && bEl.ValueKind == JsonValueKind.String
            ? bEl.GetString() ?? "连载中"
            : $"周{weekday}更新";

        return new AnimeSubject(
            Id: id,
            Title: title,
            Subtitle: $"{genre} · {year}",
            Lead: summary.Length > 0 ? summary : $"周{weekday}更新，来自 Bangumi 开放目录。",
            Badge: badge,
            Genre: genre,
            Year: year,
            Weekday: weekday,
            Status: "连载中",
            Score: score,
            TotalEpisodes: eps,
            PosterUrl: poster,
            StillUrl: still,
            Episodes: []);
    }

    private static IReadOnlyList<AnimeSubject> ParseSearchResults(string json)
    {
        var list = new List<AnimeSubject>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
            foreach (var item in data.EnumerateArray())
            {
                string id = item.TryGetProperty("id", out var idEl) ? idEl.ToString() : "";
                string nameCn = GetString(item, "name_cn");
                string name = GetString(item, "name");
                string title = !string.IsNullOrWhiteSpace(nameCn) ? nameCn : name;
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

                string poster = GetString(item, "image");
                if (string.IsNullOrWhiteSpace(poster)) poster = ExtractImageUrl(item, "large") ?? ExtractImageUrl(item, "common") ?? "";
                string still = ExtractImageUrl(item, "landscape") ?? poster;
                string date = GetString(item, "date");
                string year = date.Length >= 4 ? date[..4] : "动画";
                double score = item.TryGetProperty("rating", out var r) && r.TryGetProperty("score", out var sc) && sc.TryGetDouble(out double sd) ? sd : 0;
                int eps = item.TryGetProperty("total_episodes", out var epEl) && epEl.TryGetInt32(out int e) && e > 0 ? e : 12;
                string summary = TrimLead(GetString(item, "summary"));
                string genre = GuessGenre(title + " " + summary);
                string badge = score > 0 ? $"{score:0.0} 分" : $"{eps} 集";

                list.Add(new AnimeSubject(
                    Id: id,
                    Title: title,
                    Subtitle: $"{genre} · {year}",
                    Lead: summary.Length > 0 ? summary : $"{year} 年动画作品。",
                    Badge: badge,
                    Genre: genre,
                    Year: year,
                    Weekday: "一",
                    Status: eps > 0 && score > 0 ? "已完结" : "连载中",
                    Score: score,
                    TotalEpisodes: eps,
                    PosterUrl: poster,
                    StillUrl: still,
                    Episodes: []));
            }
        }
        catch (JsonException)
        {
        }
        return list;
    }

    private static BitmapSource? DecodeFrozen(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 420;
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
        return flat.Length > 28 ? flat[..28].TrimEnd() + "…" : flat;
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
