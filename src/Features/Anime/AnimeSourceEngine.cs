using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace PrismShelf.Features.Anime;

/// <summary>
/// 开源可插拔规则源引擎。支持：
/// 1) <b>MacCMS v10 JSON API</b>（<c>?ac=detail&amp;wd=</c>）；
/// 2) <b>Kazumi 社区规则 JSON（API v9/v10 模式）</b>（<c>searchApiConfig</c> + <c>chapterApiConfig</c>）及仓库 <c>index.json</c> 批量订阅。
/// 启用源按完成顺序分别返回，每批内直链 <c>.mp4</c> / <c>.m3u8</c> 自动排在网页直达线路之前。
/// </summary>
internal static class AnimeSourceEngine
{
    /// <summary>官方开源 Kazumi 社区规则仓库索引地址。</summary>
    public const string OfficialKazumiIndexUrl = "https://raw.githubusercontent.com/Predidit/KazumiRules/main/index.json";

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

        string body = await AnimeNetwork.Rules.GetStringAsync(uri, token).ConfigureAwait(false);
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

    /// <summary>合并重复订阅并迁移到第三版；仅第二版之前的存档补齐预置源。</summary>
    /// <returns>偏好是否发生变化；由调用方负责保存。自定义目录环境不引入外部预置源。</returns>
    public static bool MigrateSources(AnimePreferences prefs)
    {
        const int version = 3;
        if (prefs.DefaultSourcesVersion > version ||
            !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_API_BASE")))
        {
            return false;
        }

        bool upgrade = prefs.DefaultSourcesVersion < version;
        bool changed = upgrade;
        var byId = new Dictionary<string, AnimeRuleSource>(StringComparer.OrdinalIgnoreCase);
        var byEndpoint = new Dictionary<(AnimeRuleKind, string), AnimeRuleSource>();
        var merged = new List<AnimeRuleSource>();
        // 先处理存档，保留用户名称、规则、启用选择与顺序；迁移后不再补回主动删除的源。
        foreach (var source in prefs.Sources.Concat(prefs.DefaultSourcesVersion < 2 ? CreateDefaultOpenSources() : []))
        {
            if (string.IsNullOrWhiteSpace(source.Id))
            {
                source.Id = Guid.NewGuid().ToString("N")[..8];
                changed = true;
            }
            if (upgrade && source.Enabled && IsRetiredDefault(source))
            {
                source.Enabled = false;
            }
            string endpoint = SourceEndpoint(source);
            if (byId.TryGetValue(source.Id, out var existing) ||
                (endpoint.Length > 0 && byEndpoint.TryGetValue((source.Kind, endpoint), out existing)))
            {
                if (string.Equals(prefs.PreferredSourceId, source.Id, StringComparison.OrdinalIgnoreCase))
                {
                    prefs.PreferredSourceId = existing.Id;
                }
                changed = true;
                continue;
            }

            byId.Add(source.Id, source);
            if (endpoint.Length > 0)
            {
                byEndpoint.Add((source.Kind, endpoint), source);
            }
            merged.Add(source);
        }
        if (changed)
        {
            prefs.Sources = merged;
            prefs.DefaultSourcesSeeded = true;
            prefs.DefaultSourcesVersion = version;
        }
        return changed;
    }

    private static bool IsRetiredDefault(AnimeRuleSource source)
    {
        if (source.Kind != AnimeRuleKind.MacCms || !Uri.TryCreate(source.ApiUrl, UriKind.Absolute, out var uri))
        {
            return false;
        }
        // 只匹配旧预置标识与其真实域名，不能因路径或查询参数里含有旧域名就停用用户源。
        bool Matches(string id, string domain) => string.Equals(source.Id, id, StringComparison.OrdinalIgnoreCase) &&
            (uri.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
        return Matches("maccms-lzizy", "lzizy.net") || Matches("maccms-hhzy", "hhzyapi.com");
    }

    private static string SourceEndpoint(AnimeRuleSource source)
    {
        string address = source.ApiUrl?.Trim() ?? "";
        // 域名由 Uri 规范化，路径和查询值仍区分大小写，避免误合并带不同参数的接口。
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
        {
            address = uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + uri.Query;
        }
        // 同域可部署多个检索和分集规则，只有规则也相同才视为同一订阅。
        if (source.Kind == AnimeRuleKind.Kazumi && !string.IsNullOrWhiteSpace(source.RuleJson))
        {
            try
            {
                using var rule = JsonDocument.Parse(source.RuleJson);
                return address + "\n" + JsonSerializer.Serialize(rule.RootElement);
            }
            catch (JsonException)
            {
                return address + "\n" + source.RuleJson.Trim();
            }
        }
        return address;
    }

    /// <summary>汇总已启用源站在当前网络下的实测状态，未验证的源不算在线。</summary>
    public static string DescribeHealth(IReadOnlyList<AnimeRuleSource> sources) => AnimeSourceHealth.Describe(sources);

    /// <summary>按完成顺序逐源返回指定集的线路，每个已启用源恰好一批，未命中或超时返回空批。</summary>
    /// <remarks>集号从 1 开始。单源含关键词回退和详情共 6 秒，整批含排队共 12 秒。取消或停止枚举会中止剩余请求。</remarks>
    public static IAsyncEnumerable<IReadOnlyList<AnimeStreamLine>> ResolveEpisodeLinesStreamAsync(
        AnimeSubject subject,
        int episodeIndex,
        IReadOnlyList<AnimeRuleSource> sources,
        CancellationToken token) => RaceAsync(subject.Title, episodeIndex, sources, false, token);

    /// <summary>汇总所有已启用源站的单集线路，直链优先，其次按解析耗时排序。取消时不返回部分结果。</summary>
    public static async Task<IReadOnlyList<AnimeStreamLine>> ResolveEpisodeLinesAsync(
        AnimeSubject subject,
        int episodeIndex,
        IReadOnlyList<AnimeRuleSource> sources,
        CancellationToken token)
    {
        var results = new List<AnimeStreamLine>();
        await foreach (var lines in ResolveEpisodeLinesStreamAsync(subject, episodeIndex, sources, token).ConfigureAwait(false))
        {
            results.AddRange(lines);
        }
        return results.OrderBy(SourcePriorityBucket).ThenBy(line => line.LatencyMs).ToList();
    }

    private static int SourcePriorityBucket(AnimeStreamLine line)
    {
        if (line.IsWebPage) return 3;
        if (line.StreamUrl.Contains("play.hhuus.com", StringComparison.OrdinalIgnoreCase)) return 2;
        if (line.StreamUrl.Contains(".mp4", StringComparison.OrdinalIgnoreCase)) return 0;
        if (line.StreamUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase)) return 1;
        return 3;
    }

    private sealed record ProbeTitle(string Name, int NetworkVersion);
    private static volatile ProbeTitle? probeTitle;

    /// <summary>为尚无成功记录的源设置目录样本，供后续主动测速使用，不发起请求也不写入偏好。</summary>
    /// <param name="name">完整片名，将发送给参与测速的源；空值或网络变更时恢复默认样本。</param>
    public static void SetHealthProbe(string? name)
    {
        probeTitle = string.IsNullOrWhiteSpace(name) ? null : new ProbeTitle(name.Trim(), AnimeNetwork.Version);
    }

    /// <summary>按源复测最近一次命中的单集，没有记录时使用目录或默认样本，统计搜索、详情和线路解析的总耗时（毫秒）。</summary>
    /// <remarks>不下载媒体。样本未命中记为待测，不计失败；调用方取消时保留未完成源的原状态。</remarks>
    public static async Task PingAllAsync(IReadOnlyList<AnimeRuleSource> sources, CancellationToken token)
    {
        var sample = probeTitle;
        string title = sample?.NetworkVersion == AnimeNetwork.Version ? sample.Name : "葬送的芙莉莲";
        await foreach (var _ in RaceAsync(title, 1, sources, true, token).ConfigureAwait(false))
        {
            // 测速只更新源状态，不向播放器传递线路。
        }
    }

    private static async IAsyncEnumerable<IReadOnlyList<AnimeStreamLine>> RaceAsync(
        string title,
        int episodeIndex,
        IReadOnlyList<AnimeRuleSource> sources,
        bool probe,
        [EnumeratorCancellation] CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var batch = CancellationTokenSource.CreateLinkedTokenSource(token);
        batch.CancelAfter(TimeSpan.FromSeconds(12));
        int version = AnimeNetwork.Version;
        var enabled = sources.Where(source => source.Enabled)
            .OrderBy(source => AnimeSourceHealth.IsDegraded(source))
            .ToArray();
        var channel = Channel.CreateUnbounded<IReadOnlyList<AnimeStreamLine>>(new UnboundedChannelOptions { SingleReader = true });
        var options = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = batch.Token };
        var producers = ProduceAsync();
        int remaining = enabled.Length;
        try
        {
            await foreach (var lines in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
            {
                token.ThrowIfCancellationRequested();
                remaining--;
                yield return lines;
            }
            token.ThrowIfCancellationRequested();
            // 批次到期时，尚在队列中的源也要推进界面进度，但不能给它们记失败。
            while (remaining-- > 0)
            {
                token.ThrowIfCancellationRequested();
                yield return [];
            }
        }
        finally
        {
            await batch.CancelAsync().ConfigureAwait(false);
            await producers.ConfigureAwait(false);
        }

        async Task ProduceAsync()
        {
            try
            {
                await Parallel.ForEachAsync(enabled, options, async (source, ct) =>
                {
                    var lines = await ResolveSingleSourceAsync(source, title, episodeIndex, probe, version, ct).ConfigureAwait(false);
                    channel.Writer.TryWrite(lines);
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (batch.IsCancellationRequested)
            {
                // 消费端单独传播调用方取消，批次预算耗尽则正常收尾。
            }
            finally
            {
                channel.Writer.TryComplete();
            }
        }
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
                string raw = await AnimeNetwork.Rules.GetStringAsync(ruleUrl, token).ConfigureAwait(false);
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
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
            {
                return null;
            }
        });

        var fetched = await Task.WhenAll(fetchTasks).ConfigureAwait(false);
        return fetched.OfType<AnimeRuleSource>().ToList();
    }

    private static async Task<IReadOnlyList<AnimeStreamLine>> ResolveSingleSourceAsync(
        AnimeRuleSource source,
        string title,
        int episodeIndex,
        bool probe,
        int version,
        CancellationToken token)
    {
        if (episodeIndex < 1 || string.IsNullOrWhiteSpace(title) || version != AnimeNetwork.Version) return [];
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            // 降级源仍有机会自愈，但先让健康源起跑。主动测速不受此延迟影响。
            if (probe)
            {
                (title, episodeIndex) = AnimeSourceHealth.GetSample(source) ?? (title, episodeIndex);
            }
            else if (AnimeSourceHealth.IsDegraded(source))
            {
                await Task.Delay(800, budget.Token).ConfigureAwait(false);
            }
            var timer = Stopwatch.StartNew();
            var lines = await SearchAsync(source, title, episodeIndex, budget.Token)
                .WaitAsync(budget.Token).ConfigureAwait(false);
            budget.Token.ThrowIfCancellationRequested();
            if (version != AnimeNetwork.Version) return [];
            if (lines.Count == 0)
            {
                // 普通播放缺集不影响历史实测；主动测速未命中只能说明该样本无法验证此源。
                if (probe) AnimeSourceHealth.Record(source, version, 0);
                return [];
            }
            int latency = (int)Math.Max(1, timer.ElapsedMilliseconds);
            AnimeSourceHealth.Record(source, version, latency, (title, episodeIndex));
            return lines.OrderBy(SourcePriorityBucket).Select(line => line with { LatencyMs = latency }).ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidDataException or JsonException)
        {
            // 用户换集、结束枚举或整批到期都不是单源故障。只有自身超时和请求、解析失败才降级。
            if (!token.IsCancellationRequested) AnimeSourceHealth.Record(source, version, -1);
            return [];
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or ArgumentException or OverflowException or NotSupportedException)
        {
            // 本地规则、路径或请求参数不受支持时不判为站点异常。
            if (probe && !token.IsCancellationRequested) AnimeSourceHealth.Record(source, version, 0);
            return [];
        }
    }

    private static async Task<IReadOnlyList<AnimeStreamLine>> SearchAsync(
        AnimeRuleSource source,
        string title,
        int episodeIndex,
        CancellationToken token)
    {
        var http = AnimeNetwork.Sources;
        string target = NormalizeTitle(title);
        if (target.Length == 0) return [];
        var queries = BuildKeywordFallbacks(title);
        if (source.Kind == AnimeRuleKind.MacCms)
        {
            if (!Uri.TryCreate(source.ApiUrl?.Trim(), UriKind.Absolute, out var apiUri) ||
                apiUri.Scheme is not ("http" or "https"))
            {
                return [];
            }
            string sep = apiUri.Query.Length > 0 ? "&" : "?";
            foreach (string query in queries)
            {
                token.ThrowIfCancellationRequested();
                string url = $"{apiUri.GetLeftPart(UriPartial.Query)}{sep}ac=detail&wd={Uri.EscapeDataString(query)}";
                string json = await http.GetStringAsync(url, token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                var rootNode = doc.RootElement;
                if (rootNode.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("资源接口未返回详情对象。");
                }
                // 部分接口用空值或仅用总数为零表示未收录，不应把它当成损坏的响应。
                if (!rootNode.TryGetProperty("list", out var list) || list.ValueKind != JsonValueKind.Array)
                {
                    if (list.ValueKind == JsonValueKind.Null ||
                        (rootNode.TryGetProperty("total", out var total) && total.ToString() == "0"))
                    {
                        continue;
                    }
                    throw new InvalidDataException("资源接口缺少列表。");
                }
                foreach (var vod in list.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    if (NormalizeTitle(GetString(vod, "vod_name")) != target) continue;
                    var lines = ExtractDelimitedLines(source, GetString(vod, "vod_play_from"), GetString(vod, "vod_play_url"),
                        "$$$", "#", "$", episodeIndex);
                    if (lines.Count > 0) return lines;
                }
            }
            return [];
        }

        JsonDocument rule;
        try
        {
            rule = JsonDocument.Parse(source.RuleJson);
        }
        catch (JsonException)
        {
            // 未发起请求的本地规则错误不归咎于源站。
            return [];
        }
        using var ownedRule = rule;
        var root = ownedRule.RootElement;
        // 旧版 searchURL 只指向搜索页，无法证明标题和集号，不再把搜索页伪装成单集线路。
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("searchApiConfig", out var searchCfg) ||
            !root.TryGetProperty("chapterApiConfig", out var chapterCfg) ||
            searchCfg.ValueKind != JsonValueKind.Object ||
            chapterCfg.ValueKind != JsonValueKind.Object ||
            !searchCfg.TryGetProperty("request", out var searchRequest) ||
            !chapterCfg.TryGetProperty("request", out var detailRequest))
        {
            return [];
        }

        string listPath = GetString(searchCfg, "listPath");
        string namePath = GetString(searchCfg, "namePath");
        string sourcePath = GetString(searchCfg, "sourcePath");
        string roadNamesPath = GetString(chapterCfg, "roadNamesPath");
        string roadEpisodesPath = GetString(chapterCfg, "roadEpisodesPath");
        string roadSep = GetString(chapterCfg, "roadSeparator") is { Length: > 0 } rs ? rs : "$$$";
        string epSep = GetString(chapterCfg, "episodeSeparator") is { Length: > 0 } es ? es : "#";
        string fieldSep = GetString(chapterCfg, "fieldSeparator") is { Length: > 0 } fs ? fs : "$";
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (string query in queries)
        {
            token.ThrowIfCancellationRequested();
            string searchUrl = BuildApiUrl(searchRequest, "@keyword", query);
            if (!Uri.TryCreate(searchUrl, UriKind.Absolute, out var searchUri) || searchUri.Scheme is not ("http" or "https"))
            {
                return [];
            }
            string searchBody = await http.GetStringAsync(searchUri, token).ConfigureAwait(false);
            using var search = JsonDocument.Parse(searchBody);
            foreach (var item in SelectJsonArray(search.RootElement, listPath))
            {
                token.ThrowIfCancellationRequested();
                if (NormalizeTitle(SelectJsonString(item, namePath)) != target) continue;
                string id = SelectJsonString(item, sourcePath);
                if (string.IsNullOrWhiteSpace(id) || !visited.Add(id)) continue;
                if (visited.Count > 3) return [];
                string detailUrl = BuildApiUrl(detailRequest, "@source", id);
                if (!Uri.TryCreate(detailUrl, UriKind.Absolute, out var detailUri) || detailUri.Scheme is not ("http" or "https"))
                {
                    return [];
                }
                string detailBody = await http.GetStringAsync(detailUri, token).ConfigureAwait(false);
                using var detail = JsonDocument.Parse(detailBody);
                // 详情偶尔会返回默认推荐条目，若同一数据对象提供片名则再次核验。
                int separator = roadEpisodesPath.LastIndexOf('.');
                string namePathInDetail = separator < 0 ? "vod_name" : roadEpisodesPath[..(separator + 1)] + "vod_name";
                string detailTitle = SelectJsonString(detail.RootElement, namePathInDetail);
                if (detailTitle.Length > 0 && NormalizeTitle(detailTitle) != target) continue;
                string playFrom = SelectJsonString(detail.RootElement, roadNamesPath);
                string playUrl = SelectJsonString(detail.RootElement, roadEpisodesPath);
                var lines = ExtractDelimitedLines(source, playFrom, playUrl, roadSep, epSep, fieldSep, episodeIndex);
                if (lines.Count > 0) return lines;
            }
        }
        return [];
    }

    private static IReadOnlyList<AnimeStreamLine> ExtractDelimitedLines(
        AnimeRuleSource source,
        string playFrom,
        string playUrl,
        string roadSep,
        string epSep,
        string fieldSep,
        int episodeIndex)
    {
        if (string.IsNullOrWhiteSpace(playUrl)) return [];
        var lines = new List<AnimeStreamLine>();
        string[] groups = playUrl.Split(roadSep);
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
            if (!Uri.TryCreate(matchedUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) continue;

            bool isMp4 = matchedUrl.Contains(".mp4", StringComparison.OrdinalIgnoreCase);
            bool isHls = matchedUrl.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
            string kindTag = isMp4 ? "MP4" : isHls ? "HLS" : "WEB";

            lines.Add(new AnimeStreamLine(
                SourceId: source.Id,
                SourceName: source.Name.Split('（')[0],
                LineName: $"{displayLabel} · {kindTag}",
                StreamUrl: matchedUrl,
                QualityLabel: kindTag == "WEB" ? "WEB" : "1080P",
                LatencyMs: 0,
                IsWebPage: !isMp4 && !isHls));
        }
        return lines;
    }

    private static string? MatchEpisodeUrl(string groupData, string epSep, string fieldSep, int episodeIndex)
    {
        string[] entries = groupData.Split(epSep);
        bool unlabeled = true;
        foreach (string entry in entries)
        {
            int sep = entry.IndexOf(fieldSep, StringComparison.Ordinal);
            if (sep < 0) continue;
            string label = entry[..sep].Trim();
            if (label.Length == 0) continue;
            unlabeled = false;
            // 只认明确的正片集号，不能把 SP01、1.5、预告、1080P 或其他集当成目标集。
            var match = Regex.Match(label, @"^(?:第\s*|(?:ep(?:isode)?|e)\s*\.?\s*)?([0-9]+)\s*(?:集|话|話|回)?$", RegexOptions.IgnoreCase);
            if ((match.Success && int.TryParse(match.Groups[1].Value, out int number) && number == episodeIndex) ||
                (episodeIndex == 1 && entries.Length == 1 && label is "正片" or "全集" or "HD" or "高清"))
            {
                return entry[(sep + fieldSep.Length)..].Trim();
            }
        }
        // 仅完全无标签的顺序清单允许按位置取值，保留空槽，不夹紧或跨过缺集。
        if (!unlabeled || episodeIndex < 1 || episodeIndex > entries.Length) return null;
        string selected = entries[episodeIndex - 1];
        int pos = selected.IndexOf(fieldSep, StringComparison.Ordinal);
        return (pos < 0 ? selected : selected[(pos + fieldSep.Length)..]).Trim();
    }

    private static string BuildApiUrl(JsonElement request, string placeholder, string value)
    {
        string url = GetString(request, "url").Replace(placeholder, Uri.EscapeDataString(value));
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

    private static string NormalizeTitle(string raw)
    {
        string title = WebUtility.HtmlDecode(raw).Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant();
        // 只忽略排版、音轨和括号内的清晰度；副标题、季号和剧场版等作品标识必须保留。
        title = Regex.Replace(title, @"(?:[(【\[]?(?:日语|国语|普通话|粤语|日文|中文|简中|繁中)(?:版|配音)?[)】\]]?|[(【\[](?:720p|1080p|2160p|4k|bd|hd)[)】\]])$", "");
        title = Regex.Replace(title, @"[\s\p{P}·]+", "");
        return Regex.Replace(title, @"(?:第([一二三四五六七八九十]|[0-9]+)[季期]|(?:season|s)([0-9]+))$", match =>
        {
            string number = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            int digit = "〇一二三四五六七八九十".IndexOf(number, StringComparison.Ordinal);
            return "第" + (digit > 0 ? digit.ToString() : number.TrimStart('0')) + "季";
        });
    }

    private static IEnumerable<string> BuildKeywordFallbacks(string title)
    {
        // 扩大检索范围时仍按完整原标题验收，避免用去掉季号的关键词选中第一季。
        string original = title.Trim();
        string compact = Regex.Replace(original, @"\s+", "");
        string main = Regex.Replace(compact, @"(?:第[一二三四五六七八九十0-9]+[季期部]|Season\d+|S\d+|[:：—-]).*$", "", RegexOptions.IgnoreCase);
        string noSuffix = Regex.Replace(original, @"\s+[A-Za-z][A-Za-z0-9 -]*$", "");
        return new[] { original, compact, main, noSuffix }
            .Where(value => value.Length >= 2 || value == original)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(3);
    }

    private static List<JsonElement> SelectJsonArray(JsonElement root, string path)
    {
        var node = NavigatePath(root, path, stopAtWildcard: true);
        // 订阅规则可能未提供正确路径，不能据此推断站点离线。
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

    private static string GetString(JsonElement node, string prop) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString()?.Trim() ?? "" : "";
}
