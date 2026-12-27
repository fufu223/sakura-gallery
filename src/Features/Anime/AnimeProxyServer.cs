using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace PrismShelf.Features.Anime;

/// <summary>
/// 在线番剧播放器安全流式代理：
/// 严格执行防 SSRF 公网 IP 校验（含手动重定向逐跳复检）、单块 4 MB 流式 <c>206</c> 转发、
/// 白名单请求头透传与收敛 CORS 至 <c>https://player.local</c>。
/// </summary>
internal static class AnimeProxyServer
{
    public const string PlayerOrigin = "https://player.local";
    public const string HlsProxyPrefix = PlayerOrigin + "/hls-proxy?url=";
    public const string MediaProxyPrefix = PlayerOrigin + "/media-proxy?url=";

    private const int MaxRedirects = 5;
    private const long MaxChunkBytes = 4L * 1024 * 1024;
    private const int MaxPlaylistBytes = 2 * 1024 * 1024;

    private static readonly HashSet<string> AllowedForwardHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Referer", "Origin", "User-Agent",
    };

    private static readonly HttpClient ProxyHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        AllowAutoRedirect = false,
    })
    {
        Timeout = TimeSpan.FromSeconds(20),
    };

    static AnimeProxyServer()
    {
        ProxyHttp.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36");
    }

    /// <summary>拦截并流式处理来自播放器壳页的 <c>/hls-proxy</c> 与 <c>/media-proxy</c> 请求。</summary>
    public static async Task HandleAsync(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        Dispatcher dispatcher,
        IReadOnlyDictionary<string, string>? lineHeaders)
    {
        string requestUri = e.Request.Uri;
        bool isHlsProxy = requestUri.StartsWith(PlayerOrigin + "/hls-proxy", StringComparison.OrdinalIgnoreCase);
        bool isMediaProxy = requestUri.StartsWith(PlayerOrigin + "/media-proxy", StringComparison.OrdinalIgnoreCase);
        if (!isHlsProxy && !isMediaProxy)
        {
            return;
        }

        Uri? targetUrl = ExtractProxyTargetUrl(requestUri);
        if (targetUrl is null)
        {
            await RespondBytesAsync(core, e, dispatcher, "Invalid proxy url", 400, "Bad Request").ConfigureAwait(false);
            return;
        }

        string? rangeHeader = TryBuildNormalizedRangeHeader(e, isMediaProxy);

        HttpResponseMessage? upstream = null;
        try
        {
            var (response, finalUri, blockedReason) = await SendWithSafeRedirectsAsync(targetUrl, rangeHeader, lineHeaders, CancellationToken.None)
                .ConfigureAwait(false);
            if (blockedReason is not null)
            {
                response?.Dispose();
                await RespondBytesAsync(core, e, dispatcher, blockedReason, 403, "Forbidden").ConfigureAwait(false);
                return;
            }
            if (response is null)
            {
                await RespondBytesAsync(core, e, dispatcher, "Upstream unreachable", 502, "Bad Gateway").ConfigureAwait(false);
                return;
            }

            upstream = response;
            string contentType = upstream.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";

            if (isHlsProxy && upstream.IsSuccessStatusCode && IsLikelyM3u8(finalUri, contentType))
            {
                string? playlistText = await ReadBoundedTextAsync(upstream.Content, MaxPlaylistBytes).ConfigureAwait(false);
                if (playlistText is not null && playlistText.TrimStart().StartsWith("#EXTM3U", StringComparison.Ordinal))
                {
                    string rewritten = RewriteM3u8Playlist(playlistText, finalUri);
                    byte[] outBytes = Encoding.UTF8.GetBytes(rewritten);
                    string headers = BuildHeaders("application/vnd.apple.mpegurl; charset=utf-8", outBytes.Length, null, cacheNoStore: true);
                    int statusCode = (int)upstream.StatusCode;
                    string reason = SafeReason(upstream.ReasonPhrase);
                    upstream.Dispose();
                    upstream = null;
                    await RespondStreamAsync(core, e, dispatcher, new MemoryStream(outBytes, writable: false), statusCode, reason, headers)
                        .ConfigureAwait(false);
                    return;
                }
            }

            Stream bodyStream = await upstream.Content.ReadAsStreamAsync().ConfigureAwait(false);
            var owningStream = new ResponseOwningStream(bodyStream, upstream);
            long? contentLength = upstream.Content.Headers.ContentLength;
            string? contentRange = upstream.Content.Headers.ContentRange?.ToString();
            string respHeaders = BuildHeaders(contentType, contentLength, contentRange, cacheNoStore: isHlsProxy);
            int code = (int)upstream.StatusCode;
            string phrase = SafeReason(upstream.ReasonPhrase);
            // 响应所有权移交 owningStream，由 WebView2 读取完毕后释放 upstream。
            upstream = null;
            await RespondStreamAsync(core, e, dispatcher, owningStream, code, phrase, respHeaders).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            upstream?.Dispose();
            await RespondBytesAsync(core, e, dispatcher, ex.Message, 502, "Bad Gateway").ConfigureAwait(false);
        }
    }

    /// <summary>校验 URL 仅允许公网 HTTP/HTTPS 地址，阻断 loopback/私网/链路本地 SSRF。</summary>
    internal static async Task<(bool Allowed, string? Reason)> ValidatePublicHttpUriAsync(Uri uri, CancellationToken ct)
    {
        if (uri.Scheme is not ("http" or "https"))
        {
            return (false, "Blocked non-HTTP scheme");
        }
        if (string.IsNullOrWhiteSpace(uri.Host))
        {
            return (false, "Blocked empty host");
        }

        IPAddress[] addresses;
        if (IPAddress.TryParse(uri.Host, out IPAddress? literal))
        {
            addresses = [literal];
        }
        else
        {
            try
            {
                addresses = await Dns.GetHostAddressesAsync(uri.Host, ct).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                return (false, "DNS resolution failed");
            }
        }

        if (addresses.Length == 0)
        {
            return (false, "Empty DNS response");
        }

        foreach (IPAddress raw in addresses)
        {
            if (IsDisallowedAddress(raw))
            {
                return (false, "Blocked private or loopback address");
            }
        }
        return (true, null);
    }

    internal static bool IsDisallowedAddress(IPAddress raw)
    {
        IPAddress ip = raw.IsIPv4MappedToIPv6 ? raw.MapToIPv4() : raw;
        if (IPAddress.IsLoopback(ip))
        {
            return true;
        }
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.IPv6None))
        {
            return true;
        }

        byte[] b = ip.GetAddressBytes();
        if (ip.AddressFamily == AddressFamily.InterNetwork && b.Length == 4)
        {
            // 0.0.0.0/8, 10.0.0.0/8, 100.64.0.0/10, 127.0.0.0/8, 169.254.0.0/16, 172.16.0.0/12, 192.168.0.0/16
            if (b[0] is 0 or 10 or 127) return true;
            if (b[0] == 100 && b[1] is >= 64 and <= 127) return true;
            if (b[0] == 169 && b[1] == 254) return true;
            if (b[0] == 172 && b[1] is >= 16 and <= 31) return true;
            if (b[0] == 192 && b[1] == 168) return true;
            return false;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6 && b.Length == 16)
        {
            // fc00::/7 (Unique Local) & fe80::/10 (Link-Local)
            if ((b[0] & 0xFE) == 0xFC) return true;
            if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true;
            return false;
        }

        return true;
    }

    private static async Task<(HttpResponseMessage? Response, Uri FinalUri, string? BlockedReason)> SendWithSafeRedirectsAsync(
        Uri initialUri,
        string? rangeHeader,
        IReadOnlyDictionary<string, string>? lineHeaders,
        CancellationToken ct)
    {
        Uri current = initialUri;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            var (allowed, reason) = await ValidatePublicHttpUriAsync(current, ct).ConfigureAwait(false);
            if (!allowed)
            {
                return (null, current, reason);
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, current);
            if (!string.IsNullOrWhiteSpace(rangeHeader))
            {
                req.Headers.TryAddWithoutValidation("Range", rangeHeader);
            }
            if (lineHeaders is not null)
            {
                foreach (var kv in lineHeaders)
                {
                    if (AllowedForwardHeaders.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                    {
                        req.Headers.Remove(kv.Key);
                        req.Headers.TryAddWithoutValidation(kv.Key, kv.Value.Trim());
                    }
                }
            }

            HttpResponseMessage resp = await ProxyHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } location)
            {
                Uri next = location.IsAbsoluteUri ? location : new Uri(current, location);
                resp.Dispose();
                current = next;
                continue;
            }
            return (resp, current, null);
        }

        return (null, current, "Too many redirects");
    }

    private static string? TryBuildNormalizedRangeHeader(CoreWebView2WebResourceRequestedEventArgs e, bool isMediaProxy)
    {
        if (!isMediaProxy)
        {
            return null;
        }
        try
        {
            if (e.Request.Headers.Contains("Range"))
            {
                string raw = e.Request.Headers.GetHeader("Range").Trim();
                Match m = Regex.Match(raw, @"^bytes=(\d+)-(\d*)$", RegexOptions.IgnoreCase);
                if (m.Success && long.TryParse(m.Groups[1].Value, out long start) && start >= 0)
                {
                    if (long.TryParse(m.Groups[2].Value, out long end) && end >= start)
                    {
                        long cappedEnd = Math.Min(end, start + MaxChunkBytes - 1);
                        return $"bytes={start}-{cappedEnd}";
                    }
                    return $"bytes={start}-{start + MaxChunkBytes - 1}";
                }
                return raw;
            }
        }
        catch (Exception)
        {
        }
        return $"bytes=0-{MaxChunkBytes - 1}";
    }

    private static bool IsLikelyM3u8(Uri uri, string contentType) =>
        uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)
        || contentType.Contains("mpegurl", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> ReadBoundedTextAsync(HttpContent content, int maxBytes)
    {
        if (content.Headers.ContentLength > maxBytes)
        {
            return null;
        }
        await using Stream stream = await content.ReadAsStreamAsync().ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                return null;
            }
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string RewriteM3u8Playlist(string playlist, Uri baseUri)
    {
        var sb = new StringBuilder(playlist.Length + 512);
        foreach (string rawLine in playlist.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r');
            string trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                sb.AppendLine();
                continue;
            }
            if (trimmed.StartsWith('#'))
            {
                string rewrittenTag = Regex.Replace(line, "URI=\"([^\"]+)\"", match =>
                {
                    string raw = match.Groups[1].Value;
                    if (Uri.TryCreate(baseUri, raw, out Uri? abs) && abs.Scheme is ("http" or "https"))
                    {
                        return $"URI=\"{HlsProxyPrefix}{Uri.EscapeDataString(abs.AbsoluteUri)}\"";
                    }
                    return match.Value;
                });
                sb.AppendLine(rewrittenTag);
                continue;
            }
            if (Uri.TryCreate(baseUri, trimmed, out Uri? segUri) && segUri.Scheme is ("http" or "https"))
            {
                sb.Append(HlsProxyPrefix).AppendLine(Uri.EscapeDataString(segUri.AbsoluteUri));
            }
            else
            {
                sb.AppendLine(line);
            }
        }
        return sb.ToString();
    }

    private static string BuildHeaders(string contentType, long? contentLength, string? contentRange, bool cacheNoStore)
    {
        var lines = new List<string>
        {
            $"Content-Type: {contentType}",
            $"Access-Control-Allow-Origin: {PlayerOrigin}",
            "Access-Control-Expose-Headers: Content-Range, Content-Length, Accept-Ranges",
            "Accept-Ranges: bytes",
        };
        if (contentLength is >= 0)
        {
            lines.Add($"Content-Length: {contentLength.Value}");
        }
        if (!string.IsNullOrWhiteSpace(contentRange))
        {
            lines.Add($"Content-Range: {contentRange}");
        }
        if (cacheNoStore)
        {
            lines.Add("Cache-Control: no-cache");
        }
        return string.Join("\r\n", lines);
    }

    private static Uri? ExtractProxyTargetUrl(string requestUri)
    {
        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out Uri? parsed)) return null;
        string query = parsed.Query.TrimStart('?');
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            if (!string.Equals(pair[..eq], "url", StringComparison.OrdinalIgnoreCase)) continue;
            string val = Uri.UnescapeDataString(pair[(eq + 1)..]);
            if (Uri.TryCreate(val, UriKind.Absolute, out Uri? target) && target.Scheme is ("http" or "https"))
            {
                return target;
            }
        }
        return null;
    }

    private static string SafeReason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? "OK" : reason;

    private static Task RespondBytesAsync(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        Dispatcher dispatcher,
        string text,
        int statusCode,
        string reason)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        string headers = $"Content-Type: text/plain; charset=utf-8\r\nAccess-Control-Allow-Origin: {PlayerOrigin}";
        return RespondStreamAsync(core, e, dispatcher, new MemoryStream(bytes, writable: false), statusCode, reason, headers);
    }

    private static Task RespondStreamAsync(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        Dispatcher dispatcher,
        Stream stream,
        int statusCode,
        string reason,
        string headers) =>
        dispatcher.InvokeAsync(() =>
        {
            try
            {
                e.Response = core.Environment.CreateWebResourceResponse(stream, statusCode, reason, headers);
            }
            catch (Exception)
            {
                stream.Dispose();
            }
        }).Task;

    /// <summary>持有上游 <see cref="HttpResponseMessage"/> 生命周期，随响应流释放而关闭底层连接。</summary>
    private sealed class ResponseOwningStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position
        {
            get => inner.Position;
            set => inner.Position = value;
        }

        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
