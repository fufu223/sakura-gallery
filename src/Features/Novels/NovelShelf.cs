using System.IO;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Novels;

/// <summary>书架上一本书的展示信息。</summary>
/// <param name="File">EPUB 完整路径。</param>
/// <param name="Title">书名，取书脊标题，缺失时用文件名。</param>
/// <param name="Meta">作者与章数的组合说明。</param>
/// <param name="Initial">无封面卡片的占位字。</param>
/// <param name="Cover">已冻结的封面位图，可为空。</param>
public sealed record NovelShelfEntry(string File, string Title, string Meta, string Initial, BitmapSource? Cover)
{
    /// <summary>卡片底部的阅读状态。</summary>
    public string StateLabel { get; init; } = "开始阅读";

    /// <summary>书脊的实际章节数，读取失败时为零。</summary>
    public int ChapterCount { get; init; }

    /// <summary>根据当前章及章内位置计算的整书进度，范围为 0 到 1。</summary>
    public double ReadFraction { get; init; }

    /// <summary>最近阅读条上的徽标，标识该书是否为最新记录。</summary>
    public string RecentBadge { get; init; } = "最近阅读";

    /// <summary>在书海和珍藏中显示同一个收藏编辑入口。</summary>
    public bool Favorite { get; init; }

    /// <summary>收藏所属的用户分组，空字符串对应未分组。</summary>
    public string Group { get; init; } = "";

    /// <summary>标记珍藏墙的大封面布局。</summary>
    public bool OnFavoriteWall { get; init; }

    /// <summary>作者名称，缺失时为「佚名」。</summary>
    public string Author { get; init; } = "佚名";

    /// <summary>卡片或目录表中的两位序号标签（如 01）。</summary>
    public string IndexLabel { get; init; } = "01";

    /// <summary>封面左上角等宽章数贴纸文案。</summary>
    public string ChapterBadge => ChapterCount > 0 ? $"{ChapterCount} CH" : "EPUB";

    /// <summary>底部进度百分比文案，未读时显示「未开封」。</summary>
    public string ProgressText => HasProgress ? $"{ReadFraction:P0}" : "未开封";

    /// <summary>是否已产生阅读进度。</summary>
    public bool HasProgress => ReadFraction > 0;

    /// <summary>目录表分组印章文案。</summary>
    public string GroupDisplay => Favorite ? (Group.Length > 0 ? Group : "未分组") : "书海";

    /// <summary>是否为最新阅读记录。</summary>
    public bool IsLastRead => RecentBadge == "上次阅读";

    /// <summary>卡片的可访问标识，沿用原书架入口。</summary>
    public string BookAutomationId => OnFavoriteWall ? "AtelierNovelFavoriteBook" : "AtelierNovelBook";
}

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
                items.Add(new NovelShelfEntry(path, title, $"{author} · {book.Chapters.Count} 章", First(title), book.Cover)
                {
                    Author = author,
                    ChapterCount = book.Chapters.Count
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
            {
                // 单本损坏不挡书架。
                items.Add(new NovelShelfEntry(path, fallback, "无法读取书脊", First(fallback), null)
                {
                    Author = "未知作者"
                });
            }
        }
        return items.OrderBy(item => item.Title, StringComparer.CurrentCulture).ToList();
    }

    private static string First(string title) => title.Trim() is { Length: > 0 } text ? text[..1] : "书";
}
