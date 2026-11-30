using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;

namespace PrismShelf.Features.Novels;

/// <summary>カクヨム 的免费连载。只抓作品页列出的章节，按页面顺序逐章读取正文。</summary>
internal sealed partial class KakuyomuSource : INovelSource
{
    private const int maxChapters = 400;

    public string Id => "kakuyomu";

    public string Name => "カクヨム";

    public bool CanRead(Uri page) =>
        page.Scheme is "https" or "http" && page.Host.Equals("kakuyomu.jp", StringComparison.OrdinalIgnoreCase) && WorkId().IsMatch(page.AbsolutePath);

    public async Task<NovelWork> FetchAsync(Uri page, IProgress<string>? progress, CancellationToken token)
    {
        string workId = WorkId().Match(page.AbsolutePath).Groups[1].Value;
        Uri work = new($"https://kakuyomu.jp/works/{workId}");
        string index = await NovelWeb.GetTextAsync(work, null, token).ConfigureAwait(false);
        string title = Clean(PageTitle().Match(index) is { Success: true } titleMatch ? titleMatch.Groups[1].Value : workId);
        if (title.EndsWith(" - カクヨム", StringComparison.Ordinal))
        {
            title = title[..^" - カクヨム".Length].Trim();
        }
        string author = Clean(AuthorMeta().Match(index) is { Success: true } authorMatch ? authorMatch.Groups[1].Value : "");
        // 作品页标题形如「作品名（作者）」，作者已在括号内时拆出来，书名更干净。
        if (AuthorSuffix().Match(title) is { Success: true } suffix)
        {
            title = suffix.Groups[1].Value.Trim();
            if (author.Length == 0)
            {
                author = suffix.Groups[2].Value.Trim();
            }
        }
        byte[]? cover = null;
        if (MetaImage().Match(index) is { Success: true } image &&
            Uri.TryCreate(image.Groups[1].Value, UriKind.Absolute, out Uri? imageUri) && imageUri.Scheme is "http" or "https")
        {
            try
            {
                cover = await NovelWeb.GetBytesAsync(imageUri, 8 * 1024 * 1024, token, work).ConfigureAwait(false);
            }
            catch (Exception ex) when (!token.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or OperationCanceledException)
            {
                // 封面可选，拿不到不影响正文抓取。
            }
        }
        var episodes = EpisodeLink().Matches(index).Select(link => link.Groups[1].Value).Distinct().ToList();
        if (episodes.Count == 0)
        {
            throw new InvalidDataException("作品页没有可读章节。");
        }
        if (episodes.Count > maxChapters)
        {
            throw new InvalidDataException($"作品章节超过 {maxChapters} 话的抓取上限。");
        }
        var chapters = new List<NovelChapter>(episodes.Count);
        for (int index2 = 0; index2 < episodes.Count; index2++)
        {
            token.ThrowIfCancellationRequested();
            Uri episode = new($"https://kakuyomu.jp/works/{workId}/episodes/{episodes[index2]}");
            string html = await NovelWeb.GetTextAsync(episode, work, token).ConfigureAwait(false);
            string head = Clean(PageTitle().Match(html) is { Success: true } headMatch ? headMatch.Groups[1].Value : "");
            head = head.Split(" - ")[0].Trim();
            var body = EpisodeBody().Match(html);
            string text = body.Success ? Html.ToText(body.Groups[1].Value) : "";
            if (text.Length == 0)
            {
                throw new InvalidDataException($"第 {index2 + 1} 话没有可读正文，未生成 EPUB。");
            }
            chapters.Add(new(head.Length > 0 ? head : $"第 {index2 + 1} 话", text));
            progress?.Report($"{index2 + 1}/{episodes.Count} · {head}");
            await Task.Delay(700, token).ConfigureAwait(false);
        }
        return new(title, author, Id, work.AbsoluteUri, chapters) { Cover = cover };
    }

    private static string Clean(string value) => Html.ToText(value).Replace('\n', ' ').Trim();

    [GeneratedRegex(@"^/works/(\d{10,24})")]
    private static partial Regex WorkId();

    [GeneratedRegex(@"(?is)<title[^>]*>(.*?)</title>")]
    private static partial Regex PageTitle();

    [GeneratedRegex(@"(?is)<meta[^>]+name=""author""[^>]+content=""([^""]*)""")]
    private static partial Regex AuthorMeta();

    [GeneratedRegex(@"^(.*)（([^（）]{1,30})）$")]
    private static partial Regex AuthorSuffix();

    [GeneratedRegex(@"(?is)<meta[^>]+property=""og:image""[^>]+content=""([^""]+)""")]
    private static partial Regex MetaImage();

    [GeneratedRegex(@"/works/\d+/episodes/(\d+)")]
    private static partial Regex EpisodeLink();

    [GeneratedRegex(@"(?is)<div[^>]+class=""widget-episodeBody[^""]*""[^>]*>(.*?)</div>")]
    private static partial Regex EpisodeBody();
}

/// <summary>青空文库的公有领域作品。整篇正文位于 main_text 容器内，按单章返回。</summary>
internal sealed partial class AozoraSource : INovelSource
{
    public string Id => "aozora";

    public string Name => "青空文库";

    public bool CanRead(Uri page) =>
        page.Scheme is "https" or "http" && page.Host.Equals("www.aozora.gr.jp", StringComparison.OrdinalIgnoreCase) && page.AbsolutePath.EndsWith(".html", StringComparison.OrdinalIgnoreCase);

    public async Task<NovelWork> FetchAsync(Uri page, IProgress<string>? progress, CancellationToken token)
    {
        string html = await NovelWeb.GetTextAsync(page, null, token).ConfigureAwait(false);
        var main = MainText().Match(html);
        if (!main.Success)
        {
            throw new InvalidDataException("青空文库页面缺少正文容器。");
        }
        string text = Html.ToText(main.Groups[1].Value);
        if (text.Length == 0)
        {
            throw new InvalidDataException("青空文库正文为空。");
        }
        string title = TitleTag().Match(html) is { Success: true } titleMatch
            ? Html.ToText(titleMatch.Groups[1].Value).Replace('\n', ' ').Trim()
            : page.Segments[^1];
        string author = AuthorTag().Match(html) is { Success: true } authorMatch
            ? Html.ToText(authorMatch.Groups[1].Value).Replace('\n', ' ').Trim()
            : "";
        progress?.Report($"1/1 · {title}");
        return new(title, author, Id, page.AbsoluteUri, [new(title, text)]);
    }

    [GeneratedRegex(@"(?is)<h1[^>]*class=""title""[^>]*>(.*?)</h1>")]
    private static partial Regex TitleTag();

    [GeneratedRegex(@"(?is)<h2[^>]*class=""author""[^>]*>(.*?)</h2>")]
    private static partial Regex AuthorTag();

    [GeneratedRegex(@"(?is)<div[^>]*class=""[^""]*main_text[^""]*""[^>]*>(.*?)</div>")]
    private static partial Regex MainText();

    [GeneratedRegex(@"(?is)<title[^>]*>(.*?)</title>")]
    private static partial Regex PageTitle();
}

/// <summary>把来源 HTML 转成只含段落换行的纯文本，丢弃脚本、样式与注音。</summary>
internal static partial class Html
{
    private static readonly string[] dropped = ["script", "style", "head", "rt", "rp", "noscript", "svg"];

    /// <summary>去标签、解实体、按块级边界断行，并压缩空行。</summary>
    internal static string ToText(string html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return "";
        }
        string text = html;
        foreach (string tag in dropped)
        {
            text = Regex.Replace(text, $@"(?is)<{tag}[^>]*>.*?</{tag}>", "");
        }
        text = BreakTag().Replace(text, "\n");
        text = BlockEnd().Replace(text, "\n");
        text = AnyTag().Replace(text, "");
        text = WebUtility.HtmlDecode(text);
        var lines = text.Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0);
        return string.Join('\n', lines);
    }

    [GeneratedRegex(@"(?i)<br\s*/?>")]
    private static partial Regex BreakTag();

    [GeneratedRegex(@"(?i)</(p|div|section|article|blockquote|li|h[1-6]|tr|figure|figcaption)>")]
    private static partial Regex BlockEnd();

    [GeneratedRegex(@"(?s)<[^>]+>")]
    private static partial Regex AnyTag();
}

/// <summary>可用的来源集合。新增来源时只在这里登记一次。</summary>
internal static class NovelSources
{
    internal static readonly IReadOnlyList<INovelSource> All = [new KakuyomuSource(), new AozoraSource()];

    /// <summary>按地址选择来源。</summary>
    /// <returns>没有来源接受该地址时为 null，调用方应提示不支持的站点。</returns>
    internal static INovelSource? Match(Uri page) => All.FirstOrDefault(source => source.CanRead(page));
}
