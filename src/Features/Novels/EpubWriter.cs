using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PrismShelf.Features.Novels;

/// <summary>把抓取结果写成 EPUB 3 容器，可直接被 <see cref="Reading.EpubBook"/> 打开阅读。</summary>
internal static class EpubWriter
{
    private static readonly Encoding utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>写入一个 EPUB 到目标文件；已存在的同名文件会被覆盖。</summary>
    /// <param name="path">目标文件路径，父目录需已存在。</param>
    /// <param name="work">要写入的作品，至少包含一章。</param>
    /// <param name="token">取消令牌；取消后目标文件可能不完整，调用方应删除。</param>
    /// <exception cref="InvalidDataException">作品没有章节或章节结构超出上限。</exception>
    internal static void Write(string path, NovelWork work, CancellationToken token)
    {
        if (work.Chapters.Count == 0)
        {
            throw new InvalidDataException("作品没有可写入的章节。");
        }
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        AddEntry(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression, token);
        AddEntry(zip, "META-INF/container.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
              <rootfiles>
                <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
              </rootfiles>
            </container>
            """, CompressionLevel.Optimal, token);

        var manifest = new StringBuilder();
        var spine = new StringBuilder();
        var navItems = new StringBuilder();
        var ncxPoints = new StringBuilder();
        for (int index = 0; index < work.Chapters.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            NovelChapter chapter = work.Chapters[index];
            string id = $"chapter{index + 1:D4}";
            string href = $"{id}.xhtml";
            manifest.AppendLine($"""    <item id="{id}" href="{href}" media-type="application/xhtml+xml"/>""");
            spine.AppendLine($"""    <itemref idref="{id}"/>""");
            navItems.AppendLine($"""      <li><a href="{href}">{Escape(chapter.Title)}</a></li>""");
            ncxPoints.AppendLine($"""
                  <navPoint id="nav{index + 1}" playOrder="{index + 1}">
                    <navLabel><text>{Escape(chapter.Title)}</text></navLabel>
                    <content src="{href}"/>
                  </navPoint>
                  """);
            AddEntry(zip, $"OEBPS/{href}", ChapterDocument(chapter), CompressionLevel.Optimal, token);
        }

        string language = "zh";
        string coverItem = "";
        string coverMeta = "";
        if (work.Cover is { Length: > 0 } coverBytes)
        {
            bool png = coverBytes is [0x89, 0x50, 0x4E, 0x47, ..];
            string name = png ? "cover.png" : "cover.jpg";
            AddBytes(zip, "OEBPS/" + name, coverBytes, CompressionLevel.Optimal, token);
            coverItem = $"""    <item id="cover-image" href="{name}" media-type="{(png ? "image/png" : "image/jpeg")}" properties="cover-image"/>""";
            coverMeta = """    <meta name="cover" content="cover-image"/>""";
        }
        AddEntry(zip, "OEBPS/content.opf", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="bookid">
              <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                <dc:identifier id="bookid">{Guid.NewGuid():D}</dc:identifier>
                <dc:title>{Escape(work.Title)}</dc:title>
                <dc:creator>{Escape(work.Author)}</dc:creator>
                <dc:language>{language}</dc:language>
                <dc:source>{Escape(work.SourceUrl)}</dc:source>
                <meta property="dcterms:modified">{DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)}</meta>
            {coverMeta}
              </metadata>
              <manifest>
            {manifest}    <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                <item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/>
            {coverItem}
              </manifest>
              <spine toc="ncx">
            {spine}  </spine>
            </package>
            """, CompressionLevel.Optimal, token);

        AddEntry(zip, "OEBPS/nav.xhtml", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
              <head><title>{Escape(work.Title)}</title></head>
              <body>
                <nav epub:type="toc" id="toc">
                  <h1>{Escape(work.Title)}</h1>
                  <ol>
            {navItems}      </ol>
                </nav>
              </body>
            </html>
            """, CompressionLevel.Optimal, token);

        AddEntry(zip, "OEBPS/toc.ncx", $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
              <head>
                <meta name="dtb:uid" content="{Escape(work.Title)}"/>
                <meta name="dtb:depth" content="1"/>
                <meta name="dtb:totalPageCount" content="0"/>
                <meta name="dtb:maxPageNumber" content="0"/>
              </head>
              <docTitle><text>{Escape(work.Title)}</text></docTitle>
              <navMap>{ncxPoints}
              </navMap>
            </ncx>
            """, CompressionLevel.Optimal, token);
    }

    private static string ChapterDocument(NovelChapter chapter)
    {
        var body = new StringBuilder();
        foreach (string line in chapter.Text.Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length > 0)
            {
                body.Append("    <p>").Append(Escape(trimmed)).AppendLine("</p>");
            }
        }
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE html>
            <html xmlns="http://www.w3.org/1999/xhtml">
              <head><title>{Escape(chapter.Title)}</title></head>
              <body>
                <h2>{Escape(chapter.Title)}</h2>
            {body}  </body>
            </html>
            """;
    }

    private static void AddBytes(ZipArchive zip, string name, byte[] content, CompressionLevel level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ZipArchiveEntry entry = zip.CreateEntry(name, level);
        entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        stream.Write(content, 0, content.Length);
    }

    private static void AddEntry(ZipArchive zip, string name, string content, CompressionLevel level, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ZipArchiveEntry entry = zip.CreateEntry(name, level);
        entry.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        byte[] bytes = utf8.GetBytes(content);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static string Escape(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
}
