using System.Globalization;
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

    /// <summary>在壳页所属线程接收媒体代理请求，仅为当前播放代次转发上游流量。</summary>
    /// <remarks>调用方须同时传入当前线路的请求头、正整数代次和生命周期令牌。切源或停止时取消令牌，
    /// 即使本方法已返回，也会关闭交给 WebView2 的上游响应流。过期或缺失代次的请求返回 410。</remarks>
    public static async Task HandleAsync(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        Dispatcher dispatcher,
        IReadOnlyDictionary<string, string>? lineHeaders,
        int loadId,
        CancellationToken token)
    {
        string requestUri = e.Request.Uri;
        bool isHlsProxy = requestUri.StartsWith(PlayerOrigin + "/hls-proxy", StringComparison.OrdinalIgnoreCase);
        bool isMediaProxy = requestUri.StartsWith(PlayerOrigin + "/media-proxy", StringComparison.OrdinalIgnoreCase);
        if (!isHlsProxy && !isMediaProxy)
        {
            return;
        }

        if (!Uri.TryCreate(requestUri, UriKind.Absolute, out Uri? parsed))
        {
            await RespondBytesAsync(core, e, dispatcher, "Invalid proxy url", 400, "Bad Request").ConfigureAwait(false);
            return;
        }

        // 只信任宿主传入的当前代次；重复参数或非规范数字也不能匹配。
        if (token.IsCancellationRequested || !HasExactLoadId(parsed, loadId))
        {
            await RespondBytesAsync(core, e, dispatcher, "Stale media request", 410, "Gone").ConfigureAwait(false);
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
            var (response, finalUri, blockedReason) = await SendWithSafeRedirectsAsync(targetUrl, rangeHeader, lineHeaders, token)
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
                string? playlistText = await ReadBoundedTextAsync(upstream.Content, MaxPlaylistBytes, token).ConfigureAwait(false);
                if (playlistText is null || !playlistText.TrimStart().StartsWith("#EXTM3U", StringComparison.Ordinal))
                {
                    await RespondBytesAsync(core, e, dispatcher, "Invalid or oversized playlist", 502, "Bad Gateway").ConfigureAwait(false);
                    return;
                }

                string rewritten = RewriteM3u8Playlist(playlistText, finalUri, loadId, token);
                byte[] outBytes = Encoding.UTF8.GetBytes(rewritten);
                string headers = BuildHeaders("application/vnd.apple.mpegurl; charset=utf-8", outBytes.Length, null, cacheNoStore: true);
                await RespondStreamAsync(core, e, dispatcher, new MemoryStream(outBytes, writable: false),
                    (int)upstream.StatusCode, SafeReason(upstream.ReasonPhrase), headers, token).ConfigureAwait(false);
                return;
            }

            Stream bodyStream = await upstream.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            long? contentLength = upstream.Content.Headers.ContentLength;
            string? contentRange = upstream.Content.Headers.ContentRange?.ToString();
            string respHeaders = BuildHeaders(contentType, contentLength, contentRange, cacheNoStore: isHlsProxy);
            int code = (int)upstream.StatusCode;
            string phrase = SafeReason(upstream.ReasonPhrase);
            // 交付后仍须响应切源取消，不能随本次请求的异步方法结束而注销回调。
            var owningStream = new ResponseOwningStream(bodyStream, upstream, token);
            upstream = null;
            await RespondStreamAsync(core, e, dispatcher, owningStream, code, phrase, respHeaders, token).ConfigureAwait(false);
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            await RespondBytesAsync(core, e, dispatcher, "Media request cancelled", 410, "Gone").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            await RespondBytesAsync(core, e, dispatcher, ex.Message, 502, "Bad Gateway").ConfigureAwait(false);
        }
        finally
        {
            upstream?.Dispose();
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
        HttpClient client = AnimeNetwork.Media;
        Uri current = initialUri;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            ct.ThrowIfCancellationRequested();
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

            HttpResponseMessage resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } location)
            {
                resp.Dispose();
                current = location.IsAbsoluteUri ? location : new Uri(current, location);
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

    private static async Task<string?> ReadBoundedTextAsync(HttpContent content, int maxBytes, CancellationToken token)
    {
        if (content.Headers.ContentLength > maxBytes)
        {
            return null;
        }
        await using Stream stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        byte[] buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                return null;
            }
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string RewriteM3u8Playlist(string playlist, Uri baseUri, int loadId, CancellationToken token)
    {
        string generation = loadId.ToString(CultureInfo.InvariantCulture);
        string ProxyUrl(Uri uri) => $"{HlsProxyPrefix}{Uri.EscapeDataString(uri.AbsoluteUri)}&loadId={generation}";

        var sb = new StringBuilder(playlist.Length + 512);
        foreach (string rawLine in playlist.Split('\n'))
        {
            token.ThrowIfCancellationRequested();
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
                        return $"URI=\"{ProxyUrl(abs)}\"";
                    }
                    return match.Value;
                });
                sb.AppendLine(rewrittenTag);
                continue;
            }
            if (Uri.TryCreate(baseUri, trimmed, out Uri? segUri) && segUri.Scheme is ("http" or "https"))
            {
                sb.AppendLine(ProxyUrl(segUri));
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

    private static bool HasExactLoadId(Uri requestUri, int loadId)
    {
        if (loadId <= 0) return false;
        string expected = loadId.ToString(CultureInfo.InvariantCulture);
        int matches = 0;
        foreach (string pair in requestUri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq < 0 ? pair : pair[..eq];
            if (!string.Equals(key, "loadId", StringComparison.OrdinalIgnoreCase)) continue;
            if (eq < 0 || !string.Equals(pair[(eq + 1)..], expected, StringComparison.Ordinal)) return false;
            matches++;
        }
        return matches == 1;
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

    private static async Task RespondStreamAsync(
        CoreWebView2 core,
        CoreWebView2WebResourceRequestedEventArgs e,
        Dispatcher dispatcher,
        Stream stream,
        int statusCode,
        string reason,
        string headers,
        CancellationToken token = default)
    {
        bool delivered = false;
        try
        {
            await dispatcher.InvokeAsync(() =>
            {
                // 等待界面线程时可能已切源，不能再把旧响应交给播放器。
                if (token.IsCancellationRequested)
                {
                    e.Response = core.Environment.CreateWebResourceResponse(Stream.Null, 410, "Gone",
                        $"Access-Control-Allow-Origin: {PlayerOrigin}");
                    return;
                }
                e.Response = core.Environment.CreateWebResourceResponse(stream, statusCode, reason, headers);
                delivered = true;
            }).Task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 放映室关闭后调度或访问 WebView2 可能失败，此时只回收未交付的流。
        }
        finally
        {
            if (!delivered)
            {
                stream.Dispose();
            }
        }
    }

    /// <summary>将上游响应的生命周期绑定到播放代次和 WebView2 的读取过程。</summary>
    private sealed class ResponseOwningStream : Stream
    {
        private readonly Stream inner;
        private readonly CancellationTokenRegistration registration;
        private HttpResponseMessage? response;
        private long? remaining;

        /// <summary>接管上游响应及其内容流，在播放取消、读取完毕或释放时解除关联。</summary>
        public ResponseOwningStream(Stream inner, HttpResponseMessage response, CancellationToken token)
        {
            this.inner = inner;
            this.response = response;
            remaining = response.Content.Headers.ContentLength;
            // WebView2 可能正在同步读取。直接关闭响应以中断底层读取，异步读取仍保留调用者的取消令牌。
            registration = token.Register(static state => ((ResponseOwningStream)state!).CancelResponse(), this);
        }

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
        public override int Read(byte[] buffer, int offset, int count) =>
            FinishRead(inner.Read(buffer, offset, count), count);

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            FinishRead(await inner.ReadAsync(buffer, offset, count, cancellationToken).ConfigureAwait(false), count);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            FinishRead(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);

        private int FinishRead(int read, int requested)
        {
            // 已知长度时 WebView2 不一定再读一次文件尾，不能让令牌长期持有已读尽的分片。
            remaining -= read;
            if (requested > 0 && !inner.CanSeek && (read == 0 || remaining <= 0))
            {
                registration.Unregister();
            }
            return read;
        }

        private void CancelResponse()
        {
            Interlocked.Exchange(ref response, null)?.Dispose();
        }

        private void ReleaseResponse()
        {
            registration.Unregister();
            CancelResponse();
        }

        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ReleaseResponse();
            }
            base.Dispose(disposing);
        }
    }
}
