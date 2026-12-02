using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;

namespace PrismShelf.Features.Reading;

internal sealed record ChapterRef(string Entry, string Title);
internal sealed record ReadingBlock(string Text, BitmapSource? Image = null);
internal sealed record ChapterPage(string Title, IReadOnlyList<ReadingBlock> Blocks);

internal sealed partial record EpubBook(string? FilePath, string Title, string Author, IReadOnlyList<ChapterRef> Chapters)
{
    private static readonly string[] sampleTitles = ["雨落在铁皮上", "寄往明天的信", "放晴时刻"];
    internal BitmapSource? Cover { get; private init; }
    private const int maxXml = 3 * 1024 * 1024;
    private const int maxImage = 12 * 1024 * 1024;

    /// <summary>读取容器与 OPF 书脊，不提取文件到磁盘；空路径表示内置原创试读。</summary>
    /// <param name="file">本地文件或内置试读。</param>
    /// <param name="token">取消令牌。</param>
    /// <param name="requireCompleteSpine">若为 true，任何缺失或不支持的书脊条目均拒绝导入。</param>
    internal static EpubBook Open(ShelfFile file, CancellationToken token, bool requireCompleteSpine = false)
        => OpenPackage(file, token, requireCompleteSpine, readCover: true);

    /// <summary>为正文阅读打开目录和书脊，按需单独读取章节与插画。</summary>
    internal static EpubBook OpenForReader(ShelfFile file, CancellationToken token) =>
        OpenPackage(file, token, requireCompleteSpine: false, readCover: false);

    private static EpubBook OpenPackage(ShelfFile file, CancellationToken token, bool requireCompleteSpine, bool readCover)
    {
        if (file.Path is null)
        {
            return new(null, "雨棚下", "映集原创试读", sampleTitles.Select(t => new ChapterRef("", t)).ToList());
        }
        using var stream = File.OpenRead(file.Path);
        using var zip = OpenArchive(stream);
        var container = ReadXml(zip.GetEntry("META-INF/container.xml"), token);
        string? package = container.Descendants().Where(e => e.Name.LocalName == "rootfile")
            .Select(e => Resolve("", (string?)e.Attribute("full-path"))).FirstOrDefault(p => p != null);
        if (package is null)
        {
            throw new InvalidDataException("EPUB 缺少有效的书籍清单。");
        }
        var opf = ReadXml(zip.GetEntry(package), token);
        var items = new Dictionary<string, string>(StringComparer.Ordinal);
        string? coverId = (string?)opf.Descendants().FirstOrDefault(e => e.Name.LocalName == "meta" && (string?)e.Attribute("name") == "cover")?.Attribute("content");
        string? coverPath = null;
        string? nav = null;
        string? ncx = null;
        foreach (var item in opf.Descendants().Where(e => e.Name.LocalName == "item"))
        {
            string? path = Resolve(package, (string?)item.Attribute("href"));
            string? id = (string?)item.Attribute("id");
            if (path is null || id is null)
            {
                continue;
            }
            string? type = (string?)item.Attribute("media-type");
            if (type?.StartsWith("image/", StringComparison.Ordinal) == true && (id == coverId || ((string?)item.Attribute("properties"))?.Split(' ').Contains("cover-image") == true))
            {
                coverPath = path;
            }
            if (type == "application/x-dtbncx+xml")
            {
                ncx = path;
            }
            if (((string?)item.Attribute("properties"))?.Split(' ').Contains("nav") == true)
            {
                nav = path;
            }
            if (type is "application/xhtml+xml" or "text/html" or "image/svg+xml")
            {
                items[id] = path;
            }
        }
        var labels = ReadLabels(zip, nav, ncx, token);
        var chapters = new List<ChapterRef>();
        int spineEntries = 0;
        int missingSpineEntries = 0;
        foreach (var item in opf.Descendants().Where(e => e.Name.LocalName == "itemref"))
        {
            token.ThrowIfCancellationRequested();
            spineEntries++;
            if (items.TryGetValue((string?)item.Attribute("idref") ?? "", out var path) && zip.GetEntry(path) != null)
            {
                chapters.Add(new(path, labels.GetValueOrDefault(path) ?? $"第 {chapters.Count + 1} 节"));
            }
            else
            {
                missingSpineEntries++;
            }
        }
        if (requireCompleteSpine && (spineEntries == 0 || missingSpineEntries > 0))
        {
            throw new InvalidDataException("EPUB 书脊包含缺失或不支持的章节，未导入不完整文件。");
        }
        if (chapters.Count == 0)
        {
            throw new InvalidDataException("EPUB 书脊没有可读的章节。");
        }
        string Meta(string name) => opf.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
        BitmapSource? cover = null;
        if (readCover && coverPath != null)
        {
            try
            {
                using var image = new MemoryStream(ReadBytes(zip.GetEntry(coverPath), maxImage, token));
                cover = LocalShelf.Decode(image, 460);
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                // 封面可独立损坏，仍显示清单书名并允许打开正文。
            }
        }
        return new(file.Path, Meta("title") is { Length: > 0 } title ? title : file.Name, Meta("creator"), chapters) { Cover = cover };
    }

    private static ZipArchive OpenArchive(Stream stream)
    {
        if (stream.Length > 512L * 1024 * 1024)
        {
            throw new InvalidDataException("此 EPUB 超过 512 MiB 的轻量阅读上限。");
        }
        var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count <= 16384)
        {
            return zip;
        }
        zip.Dispose();
        throw new InvalidDataException("EPUB 内部文件过多。");
    }

    private static Dictionary<string, string> ReadLabels(ZipArchive zip, string? nav, string? ncx, CancellationToken token)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in new[] { nav, ncx }.OfType<string>())
        {
            try
            {
                var doc = ReadXml(zip.GetEntry(entry), token);
                foreach (var e in doc.Descendants().Where(e => e.Name.LocalName == (entry == nav ? "a" : "navPoint")))
                {
                    var href = entry == nav ? (string?)e.Attribute("href") : (string?)e.Elements().FirstOrDefault(c => c.Name.LocalName == "content")?.Attribute("src");
                    var label = entry == nav ? e.Value : e.Elements().FirstOrDefault(c => c.Name.LocalName == "navLabel")?.Value;
                    if (Resolve(entry, href) is { } path && !string.IsNullOrWhiteSpace(label))
                    {
                        labels.TryAdd(path, Whitespace().Replace(label.Trim(), " "));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or XmlException)
            {
                // 目录为辅助信息，受损时仍按 OPF spine 顺序阅读。
            }
        }
        return labels;
    }

    // 所有路径只作为 ZIP 条目键使用。拒绝外链、反斜杠、绝对路径及越过书根的引用。
    private static string? Resolve(string parent, string? href)
    {
        if (string.IsNullOrWhiteSpace(href))
        {
            return null;
        }
        string relative = Uri.UnescapeDataString(href.Split('#', '?')[0]);
        if (relative.Length == 0 || relative.StartsWith('/') || relative.Contains('\\') || relative.Contains(':') || relative.Contains('\0'))
        {
            return null;
        }
        var parts = parent.Split('/').SkipLast(1).ToList();
        foreach (string segment in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }
                parts.RemoveAt(parts.Count - 1);
            }
            else if (segment != ".")
            {
                parts.Add(segment);
            }
        }
        return string.Join('/', parts);
    }

    private static byte[] ReadBytes(ZipArchiveEntry? entry, int limit, CancellationToken token)
    {
        if (entry == null || entry.Length > limit || entry.Length < 0)
        {
            throw new InvalidDataException("EPUB 资源缺失或超过读取上限。");
        }
        token.ThrowIfCancellationRequested();
        using var stream = entry.Open();
        var bytes = new byte[(int)entry.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
        {
            throw new InvalidDataException("EPUB 条目长度错误。");
        }
        return bytes;
    }

    private static XDocument ReadXml(ZipArchiveEntry? entry, CancellationToken token)
    {
        using var memory = new MemoryStream(ReadBytes(entry, maxXml, token));
        // EPUB2 XHTML 常带标准外部 DOCTYPE：忽略声明，绝不解析外部实体或网络资源。
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = maxXml };
        try
        {
            using var reader = XmlReader.Create(memory, settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            // EPUB2 常用 &nbsp; 等 XHTML 实体。只转换标准字符名，不展开书中自定义的实体。
            memory.Position = 0;
            using var text = new StreamReader(memory, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string source = text.ReadToEnd();
            string normalized = NormalizeNamedEntities(source);
            if (source == normalized)
            {
                throw;
            }
            using var normalizedText = new StringReader(normalized);
            using var reader = XmlReader.Create(normalizedText, settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
    }

    /// <summary>验证原版 EPUB 当前书脊的所有章节和内嵌位图，不将内容或插画解包到磁盘。</summary>
    /// <remarks>须配合严格书脊检查。不推断源站发布了多少卷，也不把仅 OPF 封面当作正文插画。</remarks>
    internal void ValidateCompleteIllustrated(CancellationToken token)
    {
        if (FilePath is null)
        {
            throw new InvalidDataException("只可验证本地 EPUB 文件。");
        }
        using var stream = File.OpenRead(FilePath);
        using var zip = OpenArchive(stream);
        bool hasText = false;
        bool hasIllustration = false;
        foreach (ChapterRef chapter in Chapters)
        {
            token.ThrowIfCancellationRequested();
            var page = ReadChapter(zip, chapter, token, strict: true);
            hasText |= page.Blocks.Any(block => block.Image is null && !string.IsNullOrWhiteSpace(block.Text));
            hasIllustration |= page.Blocks.Any(block => block.Image is not null);
        }
        if (!hasText || !hasIllustration)
        {
            throw new InvalidDataException("EPUB 需同时包含可读正文和内嵌插画，未导入仅封面或空白文件。");
        }
    }

    /// <summary>按需读取一章；保留正文、段落和本地位图顺序，过滤脚本、样式和外链。</summary>
    internal ChapterPage ReadChapter(int index, CancellationToken token)
    {
        if (FilePath is null)
        {
            return Sample(index);
        }
        using var stream = File.OpenRead(FilePath);
        using var zip = OpenArchive(stream);
        return ReadChapter(zip, Chapters[index], token, strict: false);
    }

    private static ChapterPage ReadChapter(ZipArchive zip, ChapterRef chapter, CancellationToken token, bool strict)
    {
        var doc = ReadXml(zip.GetEntry(chapter.Entry), token);
        var body = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "body") ?? doc.Root;
        var heading = body?.Descendants().FirstOrDefault(e => e.Name.LocalName is "h1" or "h2");
        string title = heading?.Value.Trim() is { Length: > 0 } text ? text : chapter.Title;
        var blocks = new List<ReadingBlock>();
        var paragraph = new StringBuilder();
        int illustrations = 0;
        long decodedPixels = 0;
        void Flush()
        {
            string line = Whitespace().Replace(paragraph.ToString(), " ").Trim();
            paragraph.Clear();
            if (line.Length > 0)
            {
                blocks.Add(new(line));
            }
        }
        void Visit(XNode node, int depth)
        {
            token.ThrowIfCancellationRequested();
            if (depth > 128 || blocks.Count > 4096)
            {
                throw new InvalidDataException("章节结构超出轻量阅读范围。");
            }
            if (node is XText value)
            {
                paragraph.Append(value.Value);
                return;
            }
            if (node is not XElement element || element == heading)
            {
                return;
            }
            var name = element.Name.LocalName;
            if (name is "head" or "script" or "style" or "iframe" or "object" or "rt" or "rp" or "audio" or "video")
            {
                return;
            }
            if (name is "img" or "image")
            {
                Flush();
                string caption = (string?)element.Attribute("alt") is { Length: > 0 } alt ? alt : "章节插画";
                string? href = element.Attributes().FirstOrDefault(a => a.Name.LocalName is "src" or "href")?.Value;
                var path = Resolve(chapter.Entry, href);
                if (path is not null && illustrations++ < 120 && decodedPixels < 36_000_000)
                {
                    try
                    {
                        using var image = new MemoryStream(ReadBytes(zip.GetEntry(path), maxImage, token));
                        var bitmap = LocalShelf.Decode(image, 1500);
                        decodedPixels += (long)bitmap.PixelWidth * bitmap.PixelHeight;
                        blocks.Add(new(caption, bitmap));
                        return;
                    }
                    catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                    {
                        if (strict)
                        {
                            throw new InvalidDataException($"「{title}」有缺失、损坏或不支持的插画，未导入。", ex);
                        }
                        // 本地书在单张插画不可读时仍保留其余正文。
                    }
                }
                else if (strict)
                {
                    throw new InvalidDataException($"「{title}」包含外链插画或插画超出阅读范围，未导入。");
                }
                blocks.Add(new($"〔{caption} · 未载入〕"));
                return;
            }
            bool block = name is "body" or "p" or "div" or "section" or "article" or "blockquote" or "li" or "h1" or "h2" or "h3" or "br" or "tr" or "figure" or "figcaption";
            if (block)
            {
                Flush();
            }
            foreach (var child in element.Nodes())
            {
                Visit(child, depth + 1);
            }
            if (block)
            {
                Flush();
            }
        }
        if (body != null)
        {
            Visit(body, 0);
        }
        Flush();
        return new(title, blocks);
    }

    private static ChapterPage Sample(int index)
    {
        string[] passages = index switch
        {
            0 => ["末班车刚走，雨才落下来。先是两声，像有人在铁皮棚上扣门。然后整条街都响了。", "阿澄把书包抱到膝上。身边的空位压着一张褪色的车票，票角折成小小的船头。她认出背面的字迹：如果雨一直下，就在这里等。", "她把票翻过来，日期是明天。"],
            1 => ["棚外的信箱有一条窄窄的缝，正好容那张票通过。阿澄没有投。她从练习簿上撕下一页，写了四个字：我会带伞。", "纸落到底的声音很轻。坐回长椅时，她发现脚边多了一把蓝格子的折伞。伞柄上缠着旧胶带，正是小时候弄丢的那把。", "这回她没有急着打开。她想听清雨慢下来的声音。"],
            _ => ["天快亮时，第一辆车从雾里驶来。司机推开窗问她去哪里。", "阿澄摇摇头，把蓝格伞留给跑来的送报人。雨棚下少了那张票，却多出一小块干净的长椅。", "她往家走。屋檐的最后一滴水正好落进早餐铺门口的碗里，像一声很轻的早安。"]
        };
        var blocks = passages.Select(p => new ReadingBlock(p)).ToList();
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Frames/rain-3.jpg"));
            if (resource != null)
            {
                using var stream = resource.Stream;
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                memory.Position = 0;
                blocks.Insert(2, new("雨棚下 · 原创试读插画", LocalShelf.Decode(memory, 1500)));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 安装包的试读图片缺失时仍可阅读完整原创文字。
        }
        return new(sampleTitles[index], blocks);
    }

    private static string NormalizeNamedEntities(string source) => NamedEntity().Replace(source, static match =>
    {
        string literal = match.Value;
        if (literal is "&amp;" or "&apos;" or "&quot;" or "&lt;" or "&gt;")
        {
            return literal;
        }
        string value = WebUtility.HtmlDecode(literal);
        return value == literal ? literal : string.Concat(value.EnumerateRunes().Select(r => $"&#x{r.Value:X};"));
    });

    [GeneratedRegex(@"&[A-Za-z][A-Za-z0-9]{1,30};", RegexOptions.CultureInvariant)]
    private static partial Regex NamedEntity();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
