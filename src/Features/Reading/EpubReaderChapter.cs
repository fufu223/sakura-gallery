using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;
using System.Xml;

namespace PrismShelf.Features.Reading;

/// <summary>当前章的一段文字或本地插画引用。视口异步请求该行时才取出正文。</summary>
internal sealed class EpubReaderRow(EpubReaderText? store, long offset, int bytes, string? preview, string? imageEntry)
{
    internal const int MaxTextLength = 768;
    public string Text => preview ?? store!.Read(offset, bytes);
    public bool HasImage => ImageEntry != null;
    internal string? ImageEntry { get; } = imageEntry;
}

/// <summary>会话级正文缓存。顺序缓冲写入，封存后各容器可并发随机读，关闭时删除临时文件。</summary>
internal sealed partial class EpubReaderText : IDisposable
{
    private readonly FileStream file = new(Path.Combine(Path.GetTempPath(), $"prismshelf-reader-{Guid.NewGuid():N}.tmp"),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete, 65536, FileOptions.DeleteOnClose | FileOptions.RandomAccess);
    private readonly byte[] buffer = new byte[EpubReaderRow.MaxTextLength * 4];

    internal EpubReaderRow Append(string text, bool preview, string? imageEntry = null)
    {
        text = Spaces().Replace(text, " ").Trim();
        if (preview)
        {
            return new(null, 0, 0, text, imageEntry);
        }
        int bytes = Encoding.UTF8.GetBytes(text, buffer);
        long offset = file.Position;
        file.Write(buffer, 0, bytes);
        return new(this, offset, bytes, null, imageEntry);
    }

    internal void Seal() => file.Flush();

    internal string Read(long offset, int length)
    {
        try
        {
            Span<byte> bytes = stackalloc byte[length];
            int count = 0;
            while (count < length)
            {
                int read = RandomAccess.Read(file.SafeFileHandle, bytes[count..], offset + count);
                if (read == 0)
                {
                    throw new EndOfStreamException("临时阅读缓存不完整。");
                }
                count += read;
            }
            return Encoding.UTF8.GetString(bytes);
        }
        catch (ObjectDisposedException)
        {
            // 已离场，但 WPF 的最后一个异步绑定请求可能还在队列里。
            return "";
        }
    }

    public void Dispose() => file.Dispose();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

internal sealed record EpubReaderChapter(string Title, IReadOnlyList<EpubReaderRow> Rows, EpubReaderText? TextStore = null) : IDisposable
{
    public void Dispose() => TextStore?.Dispose();
}

internal sealed partial record EpubBook
{
    /// <summary>在工作线程顺序索引指定章节，先交付首屏，完整轻量索引用于按滚动比例定位。</summary>
    /// <param name="firstRows">可选的首屏回调，在调用线程收到独立快照。索引全程只保存图片引用。</param>
    /// <param name="index">零基书脊索引，仅支持本地 EPUB。</param>
    /// <param name="token">切章或离场时取消。</param>
    internal EpubReaderChapter ReadReaderChapter(int index, CancellationToken token, Action<EpubReaderChapter>? firstRows = null)
    {
        token.ThrowIfCancellationRequested();
        using var file = File.OpenRead(FilePath ?? throw new InvalidOperationException("本地阅读器需要 EPUB 文件。"));
        using var zip = OpenArchive(file);
        var chapter = Chapters[index];
        var entry = zip.GetEntry(chapter.Entry);
        const int maxReaderChapter = 32 * 1024 * 1024;
        if (entry == null || entry.Length < 0 || entry.Length > maxReaderChapter)
        {
            throw new InvalidDataException("章节缺失或超过读取上限。");
        }
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, MaxCharactersInDocument = maxReaderChapter };
        try
        {
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, settings);
            return IndexChapter(reader, chapter, token, firstRows);
        }
        catch (XmlException)
        {
            // 部分 EPUB2 使用 &nbsp; 等字符实体，复用共享解析器的受限修复逻辑。
            token.ThrowIfCancellationRequested();
            using var stream = entry.Open();
            using var input = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var entities = new ReaderEntities(input, token);
            using var reader = XmlReader.Create(entities, settings);
            return IndexChapter(reader, chapter, token, firstRows);
        }
    }

    // 只转换共享解析器认可的标准字符名，跨缓冲区时保留可能未闭合的实体名。
    private sealed class ReaderEntities(TextReader source, CancellationToken token) : TextReader
    {
        private readonly char[] chunk = new char[8192];
        private string carry = "";
        private ReadOnlyMemory<char> normalized;

        public override int Read(char[] buffer, int index, int count)
        {
            while (normalized.IsEmpty && count > 0)
            {
                token.ThrowIfCancellationRequested();
                int n = source.Read(chunk, 0, chunk.Length);
                string input = string.Concat(carry, chunk.AsSpan(0, n));
                carry = "";
                if (input.Length == 0)
                {
                    return 0;
                }
                int trailing = input.LastIndexOf('&');
                if (n > 0 && trailing >= 0 && input.Length - trailing <= 32 && !input.AsSpan(trailing).Contains(';'))
                {
                    carry = input[trailing..];
                    input = input[..trailing];
                }
                normalized = NormalizeNamedEntities(input).AsMemory();
            }
            int copied = Math.Min(normalized.Length, count);
            normalized.Span[..copied].CopyTo(buffer.AsSpan(index, copied));
            normalized = normalized[copied..];
            return copied;
        }
    }

    private static EpubReaderChapter IndexChapter(XmlReader reader, ChapterRef chapter, CancellationToken token, Action<EpubReaderChapter>? firstRows)
    {
        var store = new EpubReaderText();
        try
        {
            var indexed = IndexChapterRows(reader, chapter, token, firstRows, store);
            store.Seal();
            return indexed;
        }
        catch
        {
            store.Dispose();
            throw;
        }
    }

    private static EpubReaderChapter IndexChapterRows(XmlReader reader, ChapterRef chapter, CancellationToken token,
        Action<EpubReaderChapter>? firstRows, EpubReaderText store)
    {
        var rows = new List<EpubReaderRow>();
        var paragraph = new StringBuilder(EpubReaderRow.MaxTextLength);
        var header = new StringBuilder();
        var buffer = new char[2048];
        string title = chapter.Title;
        int skipDepth = -1;
        int headingDepth = -1;
        bool sawHeading = false;

        void Add(string text, string? imageEntry = null)
        {
            if (rows.Count >= 262144)
            {
                throw new InvalidDataException("章节段落数量超出阅读范围。");
            }
            rows.Add(store.Append(text, rows.Count < 12, imageEntry));
            if (rows.Count == 12 && firstRows != null)
            {
                firstRows(new(title, rows.ToArray()));
            }
        }

        void Flush()
        {
            if (paragraph.Length > 0)
            {
                string text = paragraph.ToString();
                paragraph.Clear();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    Add(text);
                }
            }
        }

        void Append(ReadOnlySpan<char> text)
        {
            if (headingDepth >= 0)
            {
                header.Append(text[..Math.Min(text.Length, 240 - header.Length)]);
                return;
            }
            while (!text.IsEmpty)
            {
                token.ThrowIfCancellationRequested();
                if (paragraph.Length == EpubReaderRow.MaxTextLength)
                {
                    // 来自相邻 XML 缓冲区的 UTF-16 代理对也必须位于同一行。
                    char last = paragraph[^1];
                    bool splitPair = char.IsHighSurrogate(last) && char.IsLowSurrogate(text[0]);
                    if (splitPair)
                    {
                        paragraph.Length--;
                    }
                    Flush();
                    if (splitPair)
                    {
                        paragraph.Append(last);
                    }
                }
                int length = Math.Min(text.Length, EpubReaderRow.MaxTextLength - paragraph.Length);
                paragraph.Append(text[..length]);
                text = text[length..];
            }
        }

        while (reader.Read())
        {
            token.ThrowIfCancellationRequested();
            if (reader.Depth > 128)
            {
                throw new InvalidDataException("章节结构超出轻量阅读范围。");
            }
            if (skipDepth >= 0)
            {
                if (reader.Depth == skipDepth && reader.NodeType == XmlNodeType.EndElement)
                {
                    skipDepth = -1;
                }
                continue;
            }
            if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace)
            {
                if (reader.CanReadValueChunk)
                {
                    int read;
                    while ((read = reader.ReadValueChunk(buffer, 0, buffer.Length)) != 0)
                    {
                        token.ThrowIfCancellationRequested();
                        Append(buffer.AsSpan(0, read));
                    }
                }
                else
                {
                    Append(reader.Value.AsSpan());
                }
                continue;
            }
            string tag = reader.LocalName;
            if (reader.NodeType == XmlNodeType.EndElement && headingDepth == reader.Depth)
            {
                title = header.ToString().Trim() is { Length: > 0 } heading ? heading : chapter.Title;
                headingDepth = -1;
                continue;
            }
            if (reader.NodeType is not (XmlNodeType.Element or XmlNodeType.EndElement) || headingDepth >= 0)
            {
                continue;
            }
            if (reader.IsStartElement() && tag is ("head" or "script" or "style" or "iframe" or "object" or "rt" or "rp" or "audio" or "video"))
            {
                skipDepth = reader.IsEmptyElement ? -1 : reader.Depth;
                continue;
            }
            if (tag is "body" or "p" or "div" or "section" or "article" or "blockquote" or "li" or "h1" or "h2" or "h3" or "br" or "tr" or "figure" or "figcaption")
            {
                Flush();
            }
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }
            if (!sawHeading && tag is ("h1" or "h2") && !reader.IsEmptyElement)
            {
                sawHeading = true;
                headingDepth = reader.Depth;
            }
            if (tag is "img" or "image")
            {
                Flush();
                string alt = reader.GetAttribute("alt") is { Length: > 0 } label ? label : "章节插画";
                string caption = alt.Length > 240 ? alt[..240] + "…" : alt;
                string? href = reader.GetAttribute("src") ?? reader.GetAttribute("href") ?? reader.GetAttribute("href", "http://www.w3.org/1999/xlink");
                string? path = Resolve(chapter.Entry, href);
                Add(path == null ? $"〔{caption} · 未载入〕" : caption, path);
                skipDepth = reader.IsEmptyElement ? -1 : reader.Depth;
            }
        }
        Flush();
        token.ThrowIfCancellationRequested();
        return new(title, rows, store);
    }

    /// <summary>从原 EPUB 解码一个已索引的本地插画，在流关闭后返回可跨线程使用的位图。</summary>
    internal BitmapSource ReadReaderImage(EpubReaderRow row, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = File.OpenRead(FilePath!);
        using var zip = OpenArchive(stream);
        using var image = new MemoryStream(ReadBytes(zip.GetEntry(row.ImageEntry!), maxImage, token));
        var bitmap = LocalShelf.Decode(image, 1500);
        token.ThrowIfCancellationRequested();
        return bitmap;
    }
}
