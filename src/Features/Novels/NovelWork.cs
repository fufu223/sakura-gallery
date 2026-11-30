using System.IO;
using System.Net.Http;
using System.Text;

namespace PrismShelf.Features.Novels;

/// <summary>一次抓取得到的作品。章节按阅读顺序排列，正文为已归一化的纯文本。</summary>
internal sealed record NovelWork(string Title, string Author, string SourceId, string SourceUrl, IReadOnlyList<NovelChapter> Chapters)
{
    /// <summary>封面图原始字节，可为空。写入 EPUB 后即成为书架封面。</summary>
    internal byte[]? Cover { get; init; }

    internal int TotalCharacters => Chapters.Sum(chapter => chapter.Text.Length);
}

/// <summary>一章的标题与正文。正文只保留段落换行，不含标签或图片。</summary>
internal sealed record NovelChapter(string Title, string Text);

/// <summary>单个轻小说来源。实现类只把作品页解析成 <see cref="NovelWork"/>，不写磁盘、不建索引。</summary>
internal interface INovelSource
{
    /// <summary>稳定的来源标识，用于记录与去重。</summary>
    string Id { get; }

    /// <summary>面向界面的来源名称。</summary>
    string Name { get; }

    /// <summary>判断这条地址是否属于本来源。仅做形状校验，不发起网络请求。</summary>
    bool CanRead(Uri page);

    /// <summary>抓取整部作品。</summary>
    /// <param name="page">作品页地址。</param>
    /// <param name="progress">每完成一章回调一次，文本为面向界面的进度说明。</param>
    /// <param name="token">取消令牌。取消时抛出 <see cref="OperationCanceledException"/>。</param>
    /// <exception cref="HttpRequestException">来源不可达或返回非成功状态。</exception>
    /// <exception cref="InvalidDataException">页面结构不符合预期，或超出抓取上限。</exception>
    Task<NovelWork> FetchAsync(Uri page, IProgress<string>? progress, CancellationToken token);
}

/// <summary>抓取共用的 HTTP 访问与文本归一化。只允许 http/https，限制响应体大小并统一取消语义。</summary>
internal static class NovelWeb
{
    private const int maxBytes = 6 * 1024 * 1024;

    private static readonly HttpClient client = new(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    })
    {
        Timeout = TimeSpan.FromSeconds(45),
    };

    static NovelWeb()
    {
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ja,zh-CN;q=0.8,en;q=0.6");
    }

    /// <summary>读取一个网页并解码为文本；站点未声明字符集时按 UTF-8 再按 CP932 兜底。</summary>
    /// <param name="url">目标地址。</param>
    /// <param name="referer">可选的来源页，部分站点要求携带。</param>
    /// <param name="token">取消令牌。取消时立即抛出，不重试。</param>
    /// <exception cref="HttpRequestException">网络失败或状态码非成功。</exception>
    /// <exception cref="InvalidDataException">响应体超过上限。</exception>
    internal static async Task<string> GetTextAsync(Uri url, Uri? referer, CancellationToken token)
    {
        // 青空文库等站点会间歇性掐断连接，两次退避重试即可覆盖，不必无限重试。
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await GetTextCoreAsync(url, referer, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < 2 && !token.IsCancellationRequested &&
                                       ex is HttpRequestException or TaskCanceledException or IOException)
            {
                await Task.Delay(800 * (attempt + 1), token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>下载二进制内容（封面等），超过上限时放弃。</summary>
    /// <exception cref="HttpRequestException">网络失败或状态码非成功。</exception>
    /// <exception cref="InvalidDataException">内容超过上限。</exception>
    internal static async Task<byte[]> GetBytesAsync(Uri url, int limit, CancellationToken token, Uri? referer = null)
    {
        var (bytes, _) = await DownloadAsync(url, referer, limit, token).ConfigureAwait(false);
        return bytes;
    }

    private static async Task<string> GetTextCoreAsync(Uri url, Uri? referer, CancellationToken token)
    {
        var (bytes, charset) = await DownloadAsync(url, referer, maxBytes, token).ConfigureAwait(false);
        return Decode(bytes, charset);
    }

    private static async Task<(byte[] Bytes, string Charset)> DownloadAsync(Uri url, Uri? referer, int limit, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Referrer = referer;
        // ResponseHeadersRead 只把 HttpClient 的超时应用到响应头，正文也需要共享截止时间。
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit)
        {
            throw new InvalidDataException("来源文件超过抓取上限。");
        }
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var memory = new MemoryStream();
        var buffer = new byte[32 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory(), timeout.Token).ConfigureAwait(false)) > 0)
        {
            if (memory.Length + count > limit)
            {
                throw new InvalidDataException("来源文件超过抓取上限。");
            }
            memory.Write(buffer, 0, count);
        }
        string charset = response.Content.Headers.ContentType?.CharSet?.Trim('"') ?? "";
        return (memory.ToArray(), charset);
    }

    private static string Decode(byte[] bytes, string charset)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (charset.Length > 0)
        {
            try
            {
                return Encoding.GetEncoding(charset).GetString(bytes);
            }
            catch (ArgumentException)
            {
                // 未知字符集标签时继续按内容探测。
            }
        }
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 青空文库等旧页面使用 Shift_JIS，UTF-8 解码失败时改用 CP932。
            return Encoding.GetEncoding("shift_jis").GetString(bytes);
        }
    }
}
