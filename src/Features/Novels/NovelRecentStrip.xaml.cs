using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PrismShelf.Features.Novels;

/// <summary>横向展示按阅读时间排列的 EPUB，选择或悬停可展开续读入口。</summary>
public partial class NovelRecentStrip : UserControl
{
    private Point? hoverPoint;
    private Point? touchStart;
    private int touchIndex;

    public NovelRecentStrip()
    {
        InitializeComponent();
    }

    /// <summary>选择展开卡片上的续读按钮时，通知宿主打开对应 EPUB。</summary>
    public event Action<NovelShelfEntry>? OpenRequested;

    /// <summary>绑定真实阅读记录，并在刷新后尽量保留已展开的书。</summary>
    internal void ShowBooks(IReadOnlyList<NovelShelfEntry> entries)
    {
        string? selected = (RecentList.SelectedItem as NovelShelfEntry)?.File;
        RecentList.ItemsSource = entries;
        RecentList.SelectedItem = entries.FirstOrDefault(entry => string.Equals(entry.File, selected, StringComparison.OrdinalIgnoreCase))
            ?? entries.FirstOrDefault();
    }

    private void HoverRecent(object sender, MouseEventArgs e)
    {
        // 展开的卡片会改变邻卡的位置；指针没移动时保持当前选择。
        Point point = e.GetPosition(RecentList);
        if (e.StylusDevice is not null || hoverPoint is { } old && (point - old).Length < 2)
        {
            return;
        }
        hoverPoint = point;
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(RecentList, source) is ListBoxItem item)
        {
            item.IsSelected = true;
        }
    }

    private void OpenRecent(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NovelShelfEntry entry })
        {
            OpenRequested?.Invoke(entry);
        }
    }

    private void ScrollRecent(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            return;
        }
        if (e.Delta != 0 && SelectIndex(RecentList.SelectedIndex - Math.Sign(e.Delta)))
        {
            hoverPoint = e.GetPosition(RecentList);
            e.Handled = true;
        }
    }

    private void StartSwipe(object sender, TouchEventArgs e)
    {
        touchStart = e.GetTouchPoint(RecentList).Position;
        touchIndex = RecentList.SelectedIndex;
    }

    private void FinishSwipe(object sender, TouchEventArgs e)
    {
        if (touchStart is not { } start)
        {
            return;
        }
        touchStart = null;
        Vector motion = e.GetTouchPoint(RecentList).Position - start;
        if (Math.Abs(motion.X) > 32 && Math.Abs(motion.X) > Math.Abs(motion.Y))
        {
            e.Handled = SelectIndex(touchIndex - Math.Sign(motion.X));
        }
    }

    private bool SelectIndex(int index)
    {
        if (index < 0 || index >= RecentList.Items.Count || index == RecentList.SelectedIndex)
        {
            return false;
        }
        RecentList.SelectedIndex = index;
        RecentList.ScrollIntoView(RecentList.Items[index]);
        return true;
    }
}
