using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PrismShelf.Features.Anime;

/// <summary>
/// 弹弹play 真实两步弹幕匹配客户端（<c>/api/v2/search/episodes</c> → <c>/api/v2/comment/{episodeId}</c>）。
/// 支持可选 <c>AppId</c>/<c>AppSecret</c> SHA-256 签名鉴权及自定义中转基址。
/// </summary>
internal static class DandanPlayClient
{
    private const int MaxDanmakuItems = 1200;

    /// <summary>根据番剧标题与集号拉取并解析弹幕列表；失败时静默降级为空列表。</summary>
    public static async Task<IReadOnlyList<AnimeDanmakuItem>> FetchDanmakuAsync(
        HttpClient http,
        string? configuredBase,
        string? appId,
        string? appSecret,
        string title,
        int episode,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(title) || episode <= 0)
        {
            return [];
        }

        string? envOverride = Environment.GetEnvironmentVariable("PRISMSHELF_ANIME_DANMAKU_BASE");
        string baseUrl = !string.IsNullOrWhiteSpace(envOverride)
            ? envOverride.TrimEnd('/')
            : !string.IsNullOrWhiteSpace(configuredBase)
                ? configuredBase.TrimEnd('/')
                : "https://api.dandanplay.net";

        try
        {
            string searchPath = "/api/v2/search/episodes";
            string searchUrl = $"{baseUrl}{searchPath}?anime={Uri.EscapeDataString(title)}&episode={episode}";
            using var searchReq = CreateSignedRequest(searchUrl, searchPath, appId, appSecret);
            using var searchResp = await http.SendAsync(searchReq, token).ConfigureAwait(false);

            if (searchResp.StatusCode == HttpStatusCode.NotFound && !string.IsNullOrWhiteSpace(envOverride))
            {
                // 仅在显式指定测试基址且未实现两步匹配端点时回退兼容旧离线 mock。
                return await FetchLegacyMockAsync(http, baseUrl, title, episode, token).ConfigureAwait(false);
            }

            if (!searchResp.IsSuccessStatusCode)
            {
                return [];
            }

            string searchJson = await searchResp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            long? episodeId = SelectBestEpisodeId(searchJson, title, episode);
            if (episodeId is null)
            {
                return [];
            }

            string commentPath = $"/api/v2/comment/{episodeId.Value}";
            string commentUrl = $"{baseUrl}{commentPath}?withRelated=true";
            using var commentReq = CreateSignedRequest(commentUrl, commentPath, appId, appSecret);
            using var commentResp = await http.SendAsync(commentReq, token).ConfigureAwait(false);
            if (!commentResp.IsSuccessStatusCode)
            {
                return [];
            }

            string commentJson = await commentResp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            return ParseComments(commentJson);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return [];
        }
    }

    private static async Task<IReadOnlyList<AnimeDanmakuItem>> FetchLegacyMockAsync(
        HttpClient http,
        string baseUrl,
        string title,
        int episode,
        CancellationToken token)
    {
        string url = $"{baseUrl}/api/v2/comment/search?keyword={Uri.EscapeDataString(title)}&ep={episode}";
        using var resp = await http.GetAsync(url, token).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return [];
        string json = await resp.Content.ReadAsStringAsync(token).ConfigureAwait(false);
        return ParseComments(json);
    }

    private static HttpRequestMessage CreateSignedRequest(string fullUrl, string requestPath, string? appId, string? appSecret)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, fullUrl);
        if (!string.IsNullOrWhiteSpace(appId) && !string.IsNullOrWhiteSpace(appSecret))
        {
            string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(appId + ts + requestPath + appSecret));
            req.Headers.TryAddWithoutValidation("X-AppId", appId.Trim());
            req.Headers.TryAddWithoutValidation("X-Timestamp", ts);
            req.Headers.TryAddWithoutValidation("X-Signature", Convert.ToBase64String(hash));
        }
        return req;
    }

    private static long? SelectBestEpisodeId(string json, string title, int episode)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("animes", out var animes) || animes.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        string normTarget = NormalizeTitle(title);
        long? bestId = null;
        int bestScore = int.MinValue;

        foreach (var anime in animes.EnumerateArray())
        {
            string animeTitle = anime.TryGetProperty("animeTitle", out var tEl) && tEl.ValueKind == JsonValueKind.String
                ? tEl.GetString() ?? ""
                : "";
            string normAnime = NormalizeTitle(animeTitle);
            int titleScore = string.Equals(normAnime, normTarget, StringComparison.OrdinalIgnoreCase) ? 100
                : normAnime.Contains(normTarget, StringComparison.OrdinalIgnoreCase) || normTarget.Contains(normAnime, StringComparison.OrdinalIgnoreCase) ? 60
                : 10;

            if (!anime.TryGetProperty("episodes", out var eps) || eps.ValueKind != JsonValueKind.Array)
            {
                continue;
            }
            foreach (var ep in eps.EnumerateArray())
            {
                if (!ep.TryGetProperty("episodeId", out var idEl) || !idEl.TryGetInt64(out long epId))
                {
                    continue;
                }
                string epTitle = ep.TryGetProperty("episodeTitle", out var etEl) && etEl.ValueKind == JsonValueKind.String
                    ? etEl.GetString() ?? ""
                    : "";
                int epScore = titleScore;
                if (epTitle.Contains(episode.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                {
                    epScore += 20;
                }
                if (epScore > bestScore)
                {
                    bestScore = epScore;
                    bestId = epId;
                }
            }
        }
        return bestId;
    }

    internal static IReadOnlyList<AnimeDanmakuItem> ParseComments(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("comments", out var comments) || comments.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var list = new List<AnimeDanmakuItem>();
        foreach (var c in comments.EnumerateArray().Take(MaxDanmakuItems))
        {
            string text = c.TryGetProperty("m", out var mEl) && mEl.ValueKind == JsonValueKind.String
                ? mEl.GetString()?.Trim() ?? ""
                : "";
            if (text.Length == 0) continue;

            double time = 0;
            int mode = 1;
            string colorHex = "#FFFFFF";

            string p = c.TryGetProperty("p", out var pEl) && pEl.ValueKind == JsonValueKind.String
                ? pEl.GetString() ?? ""
                : "";
            if (p.Length > 0)
            {
                string[] parts = p.Split(',');
                if (parts.Length > 0)
                {
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out time);
                }
                if (parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
                {
                    mode = m is 4 or 5 ? m : 1;
                }
                if (parts.Length > 2 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int colorDec))
                {
                    colorHex = $"#{colorDec & 0xFFFFFF:X6}";
                }
            }
            else if (c.TryGetProperty("t", out var tEl) && tEl.TryGetDouble(out double td))
            {
                time = td;
            }

            if (c.TryGetProperty("color", out var colEl) && colEl.ValueKind == JsonValueKind.String &&
                colEl.GetString() is { Length: > 0 } explicitColor)
            {
                colorHex = explicitColor;
            }

            list.Add(new AnimeDanmakuItem(Math.Max(0, time), text, colorHex, mode));
        }

        return list.OrderBy(d => d.TimeSeconds).ToList();
    }

    private static string NormalizeTitle(string raw) =>
        new(raw.Where(ch => !char.IsWhiteSpace(ch) && !char.IsPunctuation(ch)).ToArray());
}
