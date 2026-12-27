using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PrismShelf.Features.Reading;

namespace PrismShelf.Features.Novels;

/// <summary>已经验收、可以在托管书架中打开的原样 EPUB。</summary>
internal sealed record NativeNovelResult(string Path, string Title);

/// <summary>仅复制完整 EPUB，不跟踪章节、用户、评论或第三方网盘。</summary>
internal static partial class NativeNovelImport
{
    private const int maxBookBytes = 512 * 1024 * 1024;
    private const int maxHtmlBytes = 2 * 1024 * 1024;
    private static readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    /// <summary>是否为本站 HTTPS 书籍页或 EPUB 文件链接；不发起网络请求。</summary>
    internal static bool CanRead(Uri page) => IsSite(page) && (IsEpub(page) || IsBookPage(page));

    /// <summary>下载并验收一册用户指定的公开 EPUB。有权限限制或没有原文件时不写入书架。</summary>
    internal static async Task<NativeNovelResult> FetchAsync(Uri page, string folder, IProgress<string>? progress, CancellationToken token)
    {
        if (!CanRead(page))
        {
            throw new InvalidDataException("请使用轻之国度公开书籍页或同站 EPUB 直链。");
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        CancellationToken work = deadline.Token;
        try
        {
            if (IsBookPage(page))
            {
                progress?.Report("正在检查书籍页上的公开 EPUB 链接…");
                using var index = await RequestAsync(new Uri(page.GetLeftPart(UriPartial.Path)), work).ConfigureAwait(false);
                await using var indexStream = await index.Content.ReadAsStreamAsync(work).ConfigureAwait(false);
                using var memory = new MemoryStream();
                await CopyBoundedAsync(indexStream, memory, maxHtmlBytes, work).ConfigureAwait(false);
                page = FindBookLink(page, Encoding.UTF8.GetString(memory.ToArray()));
            }
            progress?.Report("正在下载原版 EPUB…");
            using var response = await RequestAsync(page, work).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > maxBookBytes ||
                response.Content.Headers.ContentType?.MediaType is "text/html" or "application/json")
            {
                throw new InvalidDataException("链接没有返回完整的 EPUB 文件，或文件超过 512 MiB。");
            }
            await using var stream = await response.Content.ReadAsStreamAsync(work).ConfigureAwait(false);
            return await PublishAsync(stream, folder, true, progress, work).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("源站下载超时，未将临时文件收入书架。");
        }
    }

    /// <summary>复制用户选择的本地 EPUB，不修改源文件，不重复收入相同字节的书。</summary>
    internal static async Task<NativeNovelResult> CopyAsync(string source, string folder, CancellationToken token)
    {
        await using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        if (stream.Length > maxBookBytes)
        {
            throw new InvalidDataException("EPUB 文件超过 512 MiB。");
        }
        return await PublishAsync(stream, folder, requireIllustrated: false, null, token).ConfigureAwait(false);
    }

    private static bool IsSite(Uri address) => address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps &&
        address.UserInfo.Length == 0 && address.IsDefaultPort &&
        address.IdnHost is "www.lightnovel.fun" or "lightnovel.fun" or "api.lightnovel.fun";

    private static bool IsEpub(Uri address) => address.AbsolutePath.EndsWith(".epub", StringComparison.OrdinalIgnoreCase);

    private static bool IsBookPage(Uri address) => address.IdnHost != "api.lightnovel.fun" && BookPath().IsMatch(address.AbsolutePath);

    private static Uri FindBookLink(Uri page, string html)
    {
        string markup = InertMarkup().Replace(html, "");
        var links = AnchorHref().Matches(markup).Select(match =>
                Uri.TryCreate(page, WebUtility.HtmlDecode(match.Groups[1].Value), out Uri? target) && IsSite(target) && IsEpub(target)
                    ? new UriBuilder(target) { Fragment = "" }.Uri : null)
            .OfType<Uri>().DistinctBy(link => link.AbsoluteUri, StringComparer.Ordinal).Take(2).ToArray();
        return links.Length switch
        {
            1 => links[0],
            0 => throw new InvalidDataException("这个书籍页没有公开 EPUB 直链。下载入口可能维护中或需要解锁；如已获授权，请将本地 EPUB 导入书架。"),
            _ => throw new InvalidDataException("此书籍页有多个 EPUB 文件，请粘贴所需卷的直链。"),
        };
    }

    private static async Task<HttpResponseMessage> RequestAsync(Uri page, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, page);
        request.Headers.UserAgent.ParseAdd("SakuraGallery/5.0");
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.OK)
        {
            return response;
        }
        int status = (int)response.StatusCode;
        response.Dispose();
        throw new HttpRequestException($"源站未公开返回该资源（HTTP {status}）；不会跟随跳转或尝试解锁。");
    }

    private static async Task<NativeNovelResult> PublishAsync(Stream source, string folder, bool requireIllustrated,
        IProgress<string>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        string temporary = Path.Combine(folder, $".{Guid.NewGuid():N}.part");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
            {
                await CopyBoundedAsync(source, output, maxBookBytes, token).ConfigureAwait(false);
            }
            progress?.Report("正在校验 EPUB 书脊和内嵌资源…");
            var book = await Task.Run(() =>
            {
                var opened = EpubBook.Open(new ShelfFile(temporary, "未命名轻小说"), token, requireCompleteSpine: requireIllustrated);
                if (requireIllustrated)
                {
                    opened.ValidateCompleteIllustrated(token);
                }
                else if (opened.Chapters.Count == 0)
                {
                    throw new InvalidDataException("该 EPUB 不包含可读章节，未收入书架。");
                }
                return opened;
            }, token).ConfigureAwait(false);
            byte[] hash;
            await using (var publishedStream = File.OpenRead(temporary))
            {
                hash = await SHA256.HashDataAsync(publishedStream, token).ConfigureAwait(false);
            }
            string path = Path.Combine(folder, Convert.ToHexString(hash).ToLowerInvariant() + ".epub");
            token.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporary, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // 可能是另一个窗口同时导入，保留已存在的同哈希文件。
                await using var existing = File.OpenRead(path);
                byte[] current = await SHA256.HashDataAsync(existing, token).ConfigureAwait(false);
                if (!current.AsSpan().SequenceEqual(hash))
                {
                    throw new IOException("书架中已有同名但内容不同的文件，未覆盖它。");
                }
            }
            return new(path, book.Title);
        }
        finally
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 清理失败不能覆盖主要异常；书架从不扫描 .part 文件。
            }
        }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream destination, int maximum, CancellationToken token)
    {
        var buffer = new byte[65536];
        long length = 0;
        int count;
        while ((count = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            length += count;
            if (length > maximum)
            {
                throw new InvalidDataException("源文件超过导入大小上限。");
            }
            await destination.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
    }

    [GeneratedRegex(@"^/book/[0-9]+/?$", RegexOptions.CultureInvariant)]
    private static partial Regex BookPath();

    [GeneratedRegex(@"<!--.*?-->|<(script|style|template|noscript|textarea)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, 500)]
    private static partial Regex InertMarkup();

    [GeneratedRegex("<a\\s+[^>]*?\\s*\\bhref\\s*=\\s*[\"']([^\"']+)[\"'][^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 500)]
    private static partial Regex AnchorHref();
}
