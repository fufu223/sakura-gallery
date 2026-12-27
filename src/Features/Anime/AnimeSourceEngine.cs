using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrismShelf.Features.Anime;

/// <summary>
/// 开源可插拔规则源引擎。完整支持：
/// 1) <b>MacCMS v10 JSON API</b>（<c>?ac=detail&amp;wd=</c>）；
/// 2) <b>Kazumi 社区规则 JSON（API v9/v10 模式）</b>（<c>searchApiConfig</c> + <c>chapterApiConfig</c>）及仓库 <c>index.json</c> 批量订阅。
/// 所有源站并发解析且彼此隔离，直链 <c>.mp4</c> / <c>.m3u8</c> 自动排在网页直达线路之前。
/// </summary>
internal static class AnimeSourceEngine
{
    /// <summary>官方开源 Kazumi 社区规则仓库索引地址。</summary>
    public const string OfficialKazumiIndexUrl = "https://raw.githubusercontent.com/Predidit/KazumiRules/main/index.json";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
    })
    {
        Timeout = TimeSpan.FromSeconds(10),
    };

    static AnimeSourceEngine()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
    }

    /// <summary>预置 8 个实测可用的开源规则源（覆盖 MP4 直链与 1080P HLS），避免首次打开无源或单一源站缺集。</summary>
    public static List<AnimeRuleSource> CreateDefaultOpenSources() =>
    [
        new AnimeRuleSource
        {
            Id = "kazumi-giri",
            Name = "giriGiriLove（直链 MP4）",
            Kind = AnimeRuleKind.Kazumi,
            ApiUrl = "https://ani.girigirilove.com",
            Enabled = true,
            RuleJson = """
            {
              "api": "9",
              "type": "anime",
              "name": "giriGiriLove",
              "baseURL": "https://ani.girigirilove.com",
              "searchMode": "api",
              "chapterMode": "api",
              "searchApiConfig": {
                "request": {
                  "method": "GET",
                  "url": "https://m3u8.girigirilove.com/api.php/Vod/get_list",
                  "query": { "vod_name": "@keyword", "offset": "0", "limit": "24" }
                },
                "listPath": "$.info.rows[*]",
                "namePath": "$.vod_name",
                "sourcePath": "$.vod_id"
              },
              "chapterApiConfig": {
                "request": {
                  "method": "GET",
                  "url": "https://m3u8.girigirilove.com/api.php/Vod/get_detail",
                  "query": { "vod_id": "@source" }
                },
                "format": "delimited",
                "roadNamesPath": "$.info.vod_play_from",
                "roadEpisodesPath": "$.info.vod_play_url",
                "roadSeparator": "$$$",
                "episodeSeparator": "#",
                "fieldSeparator": "$"
              }
            }
            """,
        },
        new AnimeRuleSource
        {
            Id = "kazumi-cyfz",
            Name = "次元城 cyfz（直链 M3U8）",
            Kind = AnimeRuleKind.Kazumi,
            ApiUrl = "https://www.cyfz.org",
            Enabled = true,
            RuleJson = """
            {
              "api": "10",
              "type": "anime",
              "name": "cyfz",
              "baseURL": "https://www.cyfz.org",
              "searchMode": "api",
              "chapterMode": "api",
              "searchApiConfig": {
                "request": {
                  "method": "GET",
                  "url": "https://www.cyfz.org/index.php/ajax/suggest",
                  "query": { "mid": "1", "wd": "@keyword", "limit": "30" }
                },
                "listPath": "$.list[*]",
                "namePath": "$.name",
                "sourcePath": "$.id"
              },
              "chapterApiConfig": {
                "request": {
                  "method": "GET",
                  "url": "https://www.cyfz.org/api.php/app/video_detail",
                  "query": { "id": "@source" }
                },
                "format": "delimited",
                "roadNamesPath": "$.data.vod_play_from",
                "roadEpisodesPath": "$.data.vod_play_url",
                "roadSeparator": "$$$",
                "episodeSeparator": "#",
                "fieldSeparator": "$"
              }
            }
            """,
        },
        new AnimeRuleSource
        {
            Id = "maccms-modu",
            Name = "魔都动漫（高码率 1080P）",
            Kind = AnimeRuleKind.MacCms,
            ApiUrl = "https://www.mdzyapi.com/api.php/provide/vod/",
            Enabled = true,
        },
        new AnimeRuleSource
        {
            Id = "maccms-ffzy",
            Name = "非凡资源（1080P HLS）",
            Kind = AnimeRuleKind.MacCms,
            ApiUrl = "https://cj.ffzyapi.com/api.php/provide/vod/",
            Enabled = true,
        },
        new AnimeRuleSource
        {
            Id = "maccms-hongniu",
            Name = "红牛资源（HLS）",
            Kind = AnimeRuleKind.MacCms,
            ApiUrl = "https://www.hongniuzy2.com/api.php/provide/vod/",
            Enabled = true,
        },
        new AnimeRuleSource
        {
            Id = "maccms-jinying",
            Name = "金鹰资源（HLS）",
            Kind = AnimeRuleKind.MacCms,
            ApiUrl = "https://jyzyapi.com/provide/vod/",
            Enabled = true,
        },
        new AnimeRuleSource
        {
            Id = "maccms-taopian",
            Name = "淘片资源（HLS）",
            Kind = AnimeRuleKind.MacCms,
            ApiUrl = "https://taopianapi.com/cjapi/mc/vod/json/m3u8.html",
            Enabled = true,
        },
        new AnimeRuleSource
        {
            Id = "maccms-1080zy",
            Name = "优质资源（1080P HLS）",
            Kind = AnimeRuleKind.MacCms,
            ApiUrl = "https://api.1080zyku.com/inc/apijson.php",
            Enabled = true,
        },
    ];

    /// <summary>从用户粘贴的 URL 识别并订阅 MacCMS JSON 源、单条 Kazumi 规则或官方仓库 <c>index.json</c>。</summary>
    public static async Task<IReadOnlyList<AnimeRuleSource>> SubscribeFromUrlAsync(string rawUrl, CancellationToken token)
    {
        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            throw new InvalidOperationException("请输入有效的 http/https 开源规则 JSON 或 MacCMS API 地址。");
        }

        string body = await Http.GetStringAsync(uri, token).ConfigureAwait(false);
        string trimmed = body.TrimStart();

        if (trimmed.StartsWith('['))
        {
            using var arrDoc = JsonDocument.Parse(trimmed);
            if (arrDoc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            // 检测是否为 Predidit/KazumiRules 的 index.json 索引（仅含 name / version / deprecated，不含 baseURL）
            bool looksLikeIndex = arrDoc.RootElement.GetArrayLength() > 0 &&
                arrDoc.RootElement[0].ValueKind == JsonValueKind.Object &&
                arrDoc.RootElement[0].TryGetProperty("name", out _) &&
                !arrDoc.RootElement[0].TryGetProperty("baseURL", out _) &&
                !arrDoc.RootElement[0].TryGetProperty("apiUrl", out _);

            if (looksLikeIndex)
            {
                return await FetchKazumiIndexRulesAsync(uri, arrDoc.RootElement, token).ConfigureAwait(false);
            }

            return ParseKazumiList(trimmed);
        }

        using var doc = JsonDocument.Parse(trimmed);
        var root = doc.RootElement;
        if (root.TryGetProperty("list", out _) || root.TryGetProperty("code", out _))
        {
            return
            [
                new AnimeRuleSource
                {
                    Name = uri.Host,
                    Kind = AnimeRuleKind.MacCms,
                    ApiUrl = uri.AbsoluteUri.Split('?')[0],
                    Enabled = true,
                },
            ];
        }

        if (root.TryGetProperty("searchURL", out _) || root.TryGetProperty("baseURL", out _) || root.TryGetProperty("searchApiConfig", out _))
        {
            var single = ParseKazumiObject(root);
            if (single is not null) return [single];
        }

        if (root.TryGetProperty("sources", out var sourcesEl) && sourcesEl.ValueKind == JsonValueKind.Array)
        {
            return ParseKazumiList(sourcesEl.GetRawText());
        }

        throw new InvalidOperationException("未能识别该链接协议（请使用 MacCMS JSON API、Kazumi 规则 JSON 或仓库 index.json）。");
    }

    /// <summary>并发查询所有已启用源站并汇总指定番剧单集的多条可播放线路（直链优先，其次延迟升序）。</summary>
    public static async Task<IReadOnlyList<AnimeStreamLine>> ResolveEpisodeLinesAsync(
        AnimeSubject subject,
        int episodeIndex,
        IReadOnlyList<AnimeRuleSource> sources,
        CancellationToken token)
    {
        var enabled = sources.Where(s => s.Enabled).ToList();
        if (enabled.Count == 0) return [];

        var tasks = enabled.Select(source => ResolveSingleSourceAsync(source, subject.Title, episodeIndex, token));
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results
            .SelectMany(r => r)
            .OrderBy(l => SourcePriorityBucket(l))
            .ThenBy(l => l.LatencyMs >= 0 ? l.LatencyMs : int.MaxValue)
            .ToList();
    }

    private static int SourcePriorityBucket(AnimeStreamLine line)
    {
        if (line.IsWebPage) return 3;
        if (line.StreamUrl.Contains("play.hhuus.com", StringComparison.OrdinalIgnoreCase)) return 2;
        if (line.StreamUrl.Contains(".mp4", StringComparison.OrdinalIgnoreCase)) return 0;
        if (line.StreamUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)) return 1;
        return 3;
    }

    /// <summary>并发测速所有已启用源站，返回更新后的延迟（ms）。</summary>
    public static async Task PingAllAsync(IReadOnlyList<AnimeRuleSource> sources, CancellationToken token)
    {
        var tasks = sources.Where(s => s.Enabled).Select(async source =>
        {
            string probe = source.Kind == AnimeRuleKind.MacCms
                ? $"{source.ApiUrl}?ac=list&pg=1"
                : ExtractKazumiProbeUrl(source.RuleJson, source.ApiUrl);
            if (string.IsNullOrWhiteSpace(probe))
            {
                source.LatencyMs = -1;
                return;
            }
            var sw = Stopwatch.StartNew();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, probe);
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                sw.Stop();
                source.LatencyMs = resp.IsSuccessStatusCode ? (int)Math.Max(1, sw.ElapsedMilliseconds) : -1;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                source.LatencyMs = -1;
            }
        });
        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<AnimeRuleSource>> FetchKazumiIndexRulesAsync(
        Uri indexUri,
        JsonElement indexArray,
        CancellationToken token)
    {
        string baseDir = indexUri.AbsoluteUri[..(indexUri.AbsoluteUri.LastIndexOf('/') + 1)];
        var names = new List<string>();
        foreach (var item in indexArray.EnumerateArray())
        {
            bool deprecated = item.TryGetProperty("deprecated", out var dep) && dep.ValueKind == JsonValueKind.True;
            string name = GetString(item, "name");
            if (!deprecated && !string.IsNullOrWhiteSpace(name))
            {
                names.Add(name);
            }
        }

        var fetchTasks = names.Select(async name =>
        {
            try
            {
                string ruleUrl = $"{baseDir}{Uri.EscapeDataString(name)}.json";
                string raw = await Http.GetStringAsync(ruleUrl, token).ConfigureAwait(false);
                using var rDoc = JsonDocument.Parse(raw);
                var root = rDoc.RootElement;
                string searchMode = GetString(root, "searchMode");
                string chapterMode = GetString(root, "chapterMode");
                // 优先收录 API 且 delimited 格式的直链规则，排除需要网页解析的 nested 规则。
                if (!string.Equals(searchMode, "api", StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(chapterMode, "api", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                if (root.TryGetProperty("chapterApiConfig", out var chapterCfg))
                {
                    string format = GetString(chapterCfg, "format");
                    string roadEpisodesPath = GetString(chapterCfg, "roadEpisodesPath");
                    bool supportedFormat = string.Equals(format, "delimited", StringComparison.OrdinalIgnoreCase) ||
                        (string.IsNullOrWhiteSpace(format) && !string.IsNullOrWhiteSpace(roadEpisodesPath));
                    if (!supportedFormat)
                    {
                        return null;
                    }
                }
                return ParseKazumiObject(root);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                return null;
            }
        });

        var fetched = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
        return fetched.OfType<AnimeRuleSource>().ToList();
    }

    private static async Task<IReadOnlyList<AnimeStreamLine>> ResolveSingleSourceAsync(
        AnimeRuleSource source,
        string keyword,
        int episodeIndex,
        CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (source.Kind == AnimeRuleKind.MacCms)
            {
                string sep = source.ApiUrl.Contains('?') ? "&" : "?";
                foreach (string query in BuildKeywordFallbacks(keyword))
                {
                    string url = $"{source.ApiUrl}{sep}ac=detail&wd={Uri.EscapeDataString(query)}";
                    string json = await Http.GetStringAsync(url, token).ConfigureAwait(false);
                    if (sw.IsRunning)
                    {
                        sw.Stop();
                        source.LatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
                    }
                    var lines = ParseMacCmsLines(source, json, keyword, episodeIndex, source.LatencyMs);
                    if (lines.Count > 0) return lines;
                }
                return [];
            }

            return await ResolveKazumiRuleAsync(source, keyword, episodeIndex, sw, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            source.LatencyMs = -1;
            return [];
        }
    }

    private static async Task<IReadOnlyList<AnimeStreamLine>> ResolveKazumiRuleAsync(
        AnimeRuleSource source,
        string keyword,
        int episodeIndex,
        Stopwatch sw,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(source.RuleJson)) return [];
        using var doc = JsonDocument.Parse(source.RuleJson);
        var root = doc.RootElement;

        // 1) Kazumi API v9/v10 模式（searchApiConfig + chapterApiConfig）
        if (root.TryGetProperty("searchApiConfig", out var searchCfg) &&
            root.TryGetProperty("chapterApiConfig", out var chapterCfg))
        {
            foreach (string query in BuildKeywordFallbacks(keyword))
            {
                var lines = await ResolveKazumiApiAsync(source, searchCfg, chapterCfg, query, keyword, episodeIndex, sw, token).ConfigureAwait(false);
                if (lines.Count > 0) return lines;
            }
            return [];
        }

        // 2) 回退：兼容旧版 XPath/searchURL 规则直达网页
        string searchTemplate = GetString(root, "searchURL");
        string baseUrl = GetString(root, "baseURL");
        if (string.IsNullOrWhiteSpace(searchTemplate)) return [];

        string targetUrl = searchTemplate.Replace("@keyword", Uri.EscapeDataString(keyword));
        if (!targetUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(baseUrl))
        {
            targetUrl = baseUrl.TrimEnd('/') + "/" + targetUrl.TrimStart('/');
        }

        using var resp = await Http.GetAsync(targetUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        sw.Stop();
        source.LatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
        if (!resp.IsSuccessStatusCode) return [];

        return
        [
            new AnimeStreamLine(
                SourceId: source.Id,
                SourceName: source.Name,
                LineName: $"规则直连 · 第 {episodeIndex:00} 集",
                StreamUrl: targetUrl,
                QualityLabel: "WEB",
                LatencyMs: source.LatencyMs,
                IsWebPage: true),
        ];
    }

    private static async Task<IReadOnlyList<AnimeStreamLine>> ResolveKazumiApiAsync(
        AnimeRuleSource source,
        JsonElement searchCfg,
        JsonElement chapterCfg,
        string queryKeyword,
        string targetTitle,
        int episodeIndex,
        Stopwatch sw,
        CancellationToken token)
    {
        if (!searchCfg.TryGetProperty("request", out var sReq) || !chapterCfg.TryGetProperty("request", out var cReq))
        {
            return [];
        }

        string searchUrl = BuildApiUrl(sReq, "@keyword", queryKeyword);
        if (string.IsNullOrWhiteSpace(searchUrl)) return [];

        string searchBody = await Http.GetStringAsync(searchUrl, token).ConfigureAwait(false);
        using var sDoc = JsonDocument.Parse(searchBody);
        string listPath = GetString(searchCfg, "listPath");
        string namePath = GetString(searchCfg, "namePath");
        string sourcePath = GetString(searchCfg, "sourcePath");

        var items = SelectJsonArray(sDoc.RootElement, listPath);
        if (items.Count == 0) return [];

        var best = PickBestCandidate(items, namePath, sourcePath, targetTitle);
        if (best is null) return [];

        string detailUrl = BuildApiUrl(cReq, "@source", best.Value.Id);
        if (string.IsNullOrWhiteSpace(detailUrl)) return [];

        string detailBody = await Http.GetStringAsync(detailUrl, token).ConfigureAwait(false);
        if (sw.IsRunning)
        {
            sw.Stop();
            source.LatencyMs = (int)Math.Max(1, sw.ElapsedMilliseconds);
        }

        using var cDoc = JsonDocument.Parse(detailBody);
        string roadNamesPath = GetString(chapterCfg, "roadNamesPath");
        string roadEpisodesPath = GetString(chapterCfg, "roadEpisodesPath");
        string roadSep = GetString(chapterCfg, "roadSeparator") is { Length: > 0 } rs ? rs : "$$$";
        string epSep = GetString(chapterCfg, "episodeSeparator") is { Length: > 0 } es ? es : "#";
        string fieldSep = GetString(chapterCfg, "fieldSeparator") is { Length: > 0 } fs ? fs : "$";

        string playFrom = SelectJsonString(cDoc.RootElement, roadNamesPath);
        string playUrl = SelectJsonString(cDoc.RootElement, roadEpisodesPath);
        return ExtractDelimitedLines(source, playFrom, playUrl, roadSep, epSep, fieldSep, episodeIndex, source.LatencyMs);
    }

    private const int MinTitleScore = 300;

    private static IReadOnlyList<AnimeStreamLine> ParseMacCmsLines(
        AnimeRuleSource source,
        string json,
        string keyword,
        int episodeIndex,
        int latencyMs)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var candidates = list.EnumerateArray().ToList();
        if (candidates.Count == 0) return [];

        bool hasNamedCandidates = candidates.Any(vod => !string.IsNullOrWhiteSpace(GetString(vod, "vod_name")));
        JsonElement bestVod;
        if (hasNamedCandidates)
        {
            var ranked = candidates
                .Select(vod => (Vod: vod, Score: ScoreTitleMatch(GetString(vod, "vod_name"), keyword)))
                .OrderByDescending(x => x.Score)
                .First();
            if (ranked.Score < MinTitleScore) return [];
            bestVod = ranked.Vod;
        }
        else
        {
            bestVod = candidates[0];
        }

        string playFrom = GetString(bestVod, "vod_play_from");
        string playUrl = GetString(bestVod, "vod_play_url");
        return ExtractDelimitedLines(source, playFrom, playUrl, "$$$", "#", "$", episodeIndex, latencyMs);
    }

    private static IReadOnlyList<AnimeStreamLine> ExtractDelimitedLines(
        AnimeRuleSource source,
        string playFrom,
        string playUrl,
        string roadSep,
        string epSep,
        string fieldSep,
        int episodeIndex,
        int latencyMs)
    {
        if (string.IsNullOrWhiteSpace(playUrl)) return [];
        var lines = new List<AnimeStreamLine>();
        string[] groups = playUrl.Split(roadSep, StringSplitOptions.RemoveEmptyEntries);
        string[] groupNames = playFrom.Split(roadSep);

        for (int g = 0; g < groups.Length; g++)
        {
            string rawLabel = g < groupNames.Length && !string.IsNullOrWhiteSpace(groupNames[g])
                ? groupNames[g].Trim()
                : $"线路 {g + 1}";
            string displayLabel = rawLabel switch
            {
                "chs" => "简中",
                "cht" => "繁中",
                _ => rawLabel,
            };

            string? matchedUrl = MatchEpisodeUrl(groups[g], epSep, fieldSep, episodeIndex);
            if (string.IsNullOrWhiteSpace(matchedUrl)) continue;
            if (!matchedUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;

            bool isMp4 = matchedUrl.Contains(".mp4", StringComparison.OrdinalIgnoreCase);
            bool isHls = matchedUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
            string kindTag = isMp4 ? "MP4" : isHls ? "HLS" : "WEB";

            lines.Add(new AnimeStreamLine(
                SourceId: source.Id,
                SourceName: source.Name.Split('（')[0],
                LineName: $"{displayLabel} · {kindTag}",
                StreamUrl: matchedUrl,
                QualityLabel: kindTag == "WEB" ? "WEB" : "1080P",
                LatencyMs: latencyMs,
                IsWebPage: !isMp4 && !isHls));
        }
        return lines;
    }

    private static string? MatchEpisodeUrl(string groupData, string epSep, string fieldSep, int episodeIndex)
    {
        string[] entries = groupData.Split(epSep, StringSplitOptions.RemoveEmptyEntries);
        if (entries.Length == 0) return null;

        foreach (string entry in entries)
        {
            int sep = entry.IndexOf(fieldSep, StringComparison.Ordinal);
            string label = sep >= 0 ? entry[..sep] : "";
            string url = sep >= 0 ? entry[(sep + fieldSep.Length)..].Trim() : entry.Trim();
            if (Regex.Match(label, @"\d+") is { Success: true } m && int.TryParse(m.Value, out int num) && num == episodeIndex)
            {
                return url;
            }
        }
        int fallbackIdx = Math.Clamp(episodeIndex - 1, 0, entries.Length - 1);
        string fallback = entries[fallbackIdx];
        int dPos = fallback.IndexOf(fieldSep, StringComparison.Ordinal);
        return dPos >= 0 ? fallback[(dPos + fieldSep.Length)..].Trim() : fallback.Trim();
    }

    private static string BuildApiUrl(JsonElement request, string placeholder, string value)
    {
        string url = GetString(request, "url");
        if (string.IsNullOrWhiteSpace(url)) return "";
        if (!request.TryGetProperty("query", out var query) || query.ValueKind != JsonValueKind.Object)
        {
            return url;
        }
        var pairs = new List<string>();
        foreach (var prop in query.EnumerateObject())
        {
            string rawVal = prop.Value.ToString();
            string replaced = rawVal.Replace(placeholder, value);
            pairs.Add($"{Uri.EscapeDataString(prop.Name)}={Uri.EscapeDataString(replaced)}");
        }
        if (pairs.Count == 0) return url;
        string sep = url.Contains('?') ? "&" : "?";
        return $"{url}{sep}{string.Join('&', pairs)}";
    }

    private static (string Name, string Id)? PickBestCandidate(
        List<JsonElement> items,
        string namePath,
        string sourcePath,
        string keyword)
    {
        var candidates = items
            .Select(el => (Name: SelectJsonString(el, namePath), Id: SelectJsonString(el, sourcePath)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Id))
            .ToList();
        if (candidates.Count == 0) return null;

        bool hasNamed = candidates.Any(x => !string.IsNullOrWhiteSpace(x.Name));
        if (!hasNamed) return candidates[0];

        var best = candidates
            .Select(x => (Item: x, Score: ScoreTitleMatch(x.Name, keyword)))
            .OrderByDescending(x => x.Score)
            .First();
        return best.Score >= MinTitleScore ? best.Item : null;
    }

    private static int ScoreTitleMatch(string candidate, string target)
    {
        string c = NormalizeTitle(candidate);
        string t = NormalizeTitle(target);
        if (c.Length == 0 || t.Length == 0) return 0;
        if (c == t) return 1000;
        if (c.StartsWith(t, StringComparison.OrdinalIgnoreCase)) return 800 - Math.Abs(c.Length - t.Length);
        if (c.Contains(t, StringComparison.OrdinalIgnoreCase)) return 600 - Math.Abs(c.Length - t.Length);
        if (t.Contains(c, StringComparison.OrdinalIgnoreCase)) return 400 - Math.Abs(c.Length - t.Length);

        int minLen = Math.Min(c.Length, t.Length);
        if (minLen >= 3)
        {
            var cChars = new HashSet<char>(c);
            int common = 0;
            foreach (char ch in new HashSet<char>(t))
            {
                if (cChars.Contains(ch)) common++;
            }
            double overlap = (double)common / Math.Min(cChars.Count, new HashSet<char>(t).Count);
            if (overlap >= 0.65)
            {
                return 350 + (int)(overlap * 100) - Math.Abs(c.Length - t.Length);
            }
        }
        return 100 - Math.Abs(c.Length - t.Length);
    }

    private static string NormalizeTitle(string raw) =>
        Regex.Replace(WebUtility.HtmlDecode(raw).Trim().ToLowerInvariant(), @"[\s\-_:：·!！?？()（）]", "");

    private static IReadOnlyList<string> BuildKeywordFallbacks(string keyword)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? candidate)
        {
            string trimmed = candidate?.Trim() ?? "";
            if (trimmed.Length >= 2 && seen.Add(trimmed))
            {
                results.Add(trimmed);
            }
        }

        Add(keyword);
        string noSpace = Regex.Replace(keyword, @"\s+", "");
        Add(noSpace);

        string simplified = SimplifyKeyword(keyword);
        Add(simplified);
        Add(Regex.Replace(simplified, @"\s+", ""));

        // 去除尾部英文副标题（例如 "魔法少女育成计划 restart" -> "魔法少女育成计划"）。
        string withoutTrailingLatin = Regex.Replace(keyword.Trim(), @"\s+[A-Za-z][A-Za-z0-9\-]*(\s+[A-Za-z0-9\-]+)*$", "").Trim();
        if (withoutTrailingLatin.Length >= 2)
        {
            Add(withoutTrailingLatin);
            Add(Regex.Replace(withoutTrailingLatin, @"\s+", ""));
        }

        return results;
    }

    private static string SimplifyKeyword(string keyword)
    {
        string stripped = Regex.Replace(keyword, @"\s*(第[一二三四五六七八九十0-9]+[季期部]|Season\s*\d+|S\d+).*$", "", RegexOptions.IgnoreCase).Trim();
        int colon = stripped.IndexOfAny([':', '：', '—', '-']);
        if (colon >= 2) stripped = stripped[..colon].Trim();
        return stripped;
    }

    private static List<JsonElement> SelectJsonArray(JsonElement root, string path)
    {
        var node = NavigatePath(root, path, stopAtWildcard: true);
        if (node is null || node.Value.ValueKind != JsonValueKind.Array) return [];
        return node.Value.EnumerateArray().ToList();
    }

    private static string SelectJsonString(JsonElement root, string path)
    {
        var node = NavigatePath(root, path, stopAtWildcard: false);
        if (node is null) return "";
        return node.Value.ValueKind switch
        {
            JsonValueKind.String => node.Value.GetString() ?? "",
            JsonValueKind.Number => node.Value.ToString(),
            _ => "",
        };
    }

    private static JsonElement? NavigatePath(JsonElement root, string path, bool stopAtWildcard)
    {
        if (string.IsNullOrWhiteSpace(path)) return root;
        string clean = path.Trim();
        if (clean.StartsWith("$.")) clean = clean[2..];
        else if (clean == "$") return root;

        var current = root;
        foreach (string rawSeg in clean.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            string seg = rawSeg;
            if (seg.EndsWith("[*]"))
            {
                string prop = seg[..^3];
                if (prop.Length > 0)
                {
                    if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(prop, out current)) return null;
                }
                if (stopAtWildcard) return current;
                if (current.ValueKind != JsonValueKind.Array || current.GetArrayLength() == 0) return null;
                current = current[0];
                continue;
            }

            var idxMatch = Regex.Match(seg, @"^(?<prop>[^\[]+)\[(?<idx>\d+)\]$");
            if (idxMatch.Success)
            {
                string prop = idxMatch.Groups["prop"].Value;
                int idx = int.Parse(idxMatch.Groups["idx"].Value);
                if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(prop, out current)) return null;
                if (current.ValueKind != JsonValueKind.Array || idx >= current.GetArrayLength()) return null;
                current = current[idx];
                continue;
            }

            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(seg, out current)) return null;
        }
        return current;
    }

    private static IReadOnlyList<AnimeRuleSource> ParseKazumiList(string json)
    {
        var list = new List<AnimeRuleSource>();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
        foreach (var node in doc.RootElement.EnumerateArray())
        {
            var src = ParseKazumiObject(node);
            if (src is not null) list.Add(src);
        }
        return list;
    }

    private static AnimeRuleSource? ParseKazumiObject(JsonElement node)
    {
        string name = GetString(node, "name");
        string apiUrl = GetString(node, "apiUrl");
        string baseUrl = GetString(node, "baseURL");
        if (string.IsNullOrWhiteSpace(name)) return null;

        bool isMacCms = !string.IsNullOrWhiteSpace(apiUrl) && !node.TryGetProperty("searchApiConfig", out _) && string.IsNullOrWhiteSpace(GetString(node, "searchURL"));
        return new AnimeRuleSource
        {
            Name = name,
            Kind = isMacCms ? AnimeRuleKind.MacCms : AnimeRuleKind.Kazumi,
            ApiUrl = !string.IsNullOrWhiteSpace(apiUrl) ? apiUrl : baseUrl,
            RuleJson = node.GetRawText(),
            Enabled = true,
        };
    }

    private static string ExtractKazumiProbeUrl(string ruleJson, string fallback)
    {
        if (string.IsNullOrWhiteSpace(ruleJson)) return fallback;
        try
        {
            using var doc = JsonDocument.Parse(ruleJson);
            var root = doc.RootElement;
            if (root.TryGetProperty("searchApiConfig", out var cfg) &&
                cfg.TryGetProperty("request", out var req))
            {
                string url = GetString(req, "url");
                if (!string.IsNullOrWhiteSpace(url)) return url;
            }
            string baseUrl = GetString(root, "baseURL");
            return !string.IsNullOrWhiteSpace(baseUrl) ? baseUrl : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static string GetString(JsonElement node, string prop) =>
        node.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString()?.Trim() ?? "" : "";
}
