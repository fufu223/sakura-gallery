using System.IO;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Novels;

/// <summary>书架上一本书的展示信息。</summary>
/// <param name="File">EPUB 完整路径。</param>
/// <param name="Title">书名，取书脊标题，缺失时用文件名。</param>
/// <param name="Meta">作者与章数的组合说明。</param>
/// <param name="Initial">无封面卡片的占位字。</param>
/// <param name="Cover">已冻结的封面位图，可为空。</param>
public sealed record NovelShelfEntry(string File, string Title, string Meta, string Initial, BitmapSource? Cover);

/// <summary>扫描 EPUB 书架目录，供文库页与艺术室共用。调用方负责在后台线程执行。</summary>
public static class NovelShelf
{
    private const int maxBooks = 2000;

    /// <summary>列出目录下所有 EPUB。单本损坏时仍按文件名列出，不中断整个书架。</summary>
    /// <param name="folder">书架根目录。</param>
    /// <param name="token">取消令牌。</param>
    internal static List<NovelShelfEntry> Scan(string folder, CancellationToken token)
    {
        var items = new List<NovelShelfEntry>();
        if (!Directory.Exists(folder))
        {
            return items;
        }
        foreach (string path in Directory.EnumerateFiles(folder, "*.epub", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            if (items.Count >= maxBooks)
            {
                break;
            }
            string fallback = Path.GetFileNameWithoutExtension(path);
            try
            {
                var book = Reading.EpubBook.Open(new Reading.ShelfFile(path, fallback), token);
                string title = string.IsNullOrWhiteSpace(book.Title) ? fallback : book.Title;
                string author = string.IsNullOrWhiteSpace(book.Author) ? "佚名" : book.Author;
                items.Add(new NovelShelfEntry(path, title, $"{author} · {book.Chapters.Count} 章", First(title), book.Cover));
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // 单本损坏不挡书架。
                items.Add(new NovelShelfEntry(path, fallback, "无法读取书脊", First(fallback), null));
            }
        }
        return items.OrderBy(item => item.Title, StringComparer.CurrentCulture).ToList();
    }

    private static string First(string title) => title.Trim() is { Length: > 0 } text ? text[..1] : "书";
}
