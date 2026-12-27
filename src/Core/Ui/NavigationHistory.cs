namespace PrismShelf.Core.Ui;

/// <summary>导航历史记录条目。</summary>
/// <param name="Module">一级馆或路由名。</param>
/// <param name="SubRoute">可选子路由标识。</param>
/// <param name="TargetId">可选目标对象标识（如典藏系列名）。</param>
public sealed record NavEntry(string Module, string? SubRoute = null, string? TargetId = null);

/// <summary>有界跨馆导航历史栈（最多 50 条），供 <c>Alt+←/→</c> 与鼠标侧键前进后退使用。</summary>
public sealed class NavigationHistory
{
    private const int DefaultCapacity = 50;

    private readonly List<NavEntry> entries = [];
    private readonly int maxEntries;
    private int cursor = -1;

    public NavigationHistory(int maxEntries = DefaultCapacity)
    {
        this.maxEntries = Math.Max(4, maxEntries);
    }

    /// <summary>历史栈发生变化时触发。</summary>
    public event Action? HistoryChanged;

    /// <summary>是否可后退。</summary>
    public bool CanGoBack => cursor > 0;

    /// <summary>是否可前进。</summary>
    public bool CanGoForward => cursor >= 0 && cursor < entries.Count - 1;

    /// <summary>当前所处的历史条目。</summary>
    public NavEntry? Current => cursor >= 0 && cursor < entries.Count ? entries[cursor] : null;

    /// <summary>压入新导航位置；若与当前位置完全相同则忽略，超出上限时裁剪最旧记录。</summary>
    public void Push(NavEntry entry)
    {
        if (Current == entry) return;
        if (cursor < entries.Count - 1)
        {
            entries.RemoveRange(cursor + 1, entries.Count - cursor - 1);
        }
        entries.Add(entry);
        cursor = entries.Count - 1;
        if (entries.Count > maxEntries)
        {
            int excess = entries.Count - maxEntries;
            entries.RemoveRange(0, excess);
            cursor -= excess;
        }
        HistoryChanged?.Invoke();
    }

    /// <summary>后退一步并返回目标条目；不可后退时返回 null。</summary>
    public NavEntry? GoBack()
    {
        if (!CanGoBack) return null;
        cursor--;
        HistoryChanged?.Invoke();
        return entries[cursor];
    }

    /// <summary>前进一步并返回目标条目；不可前进时返回 null。</summary>
    public NavEntry? GoForward()
    {
        if (!CanGoForward) return null;
        cursor++;
        HistoryChanged?.Invoke();
        return entries[cursor];
    }

    /// <summary>清空全部历史记录。</summary>
    public void Clear()
    {
        entries.Clear();
        cursor = -1;
        HistoryChanged?.Invoke();
    }
}
