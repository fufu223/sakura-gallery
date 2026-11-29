using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrismShelf.Features.SceneGallery;

public partial class SceneGalleryView
{
    private readonly HashSet<string> selectedKeys = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, string[]>? lastAdded;
    private bool selecting;

    /// <summary>按画片键读取标签快照，供展签与辅助功能显示。</summary>
    public Func<string, IReadOnlyList<string>>? ReadTags { get; set; }

    /// <summary>一次保存选中画片的多个标签。返回每张画片真正新增的标签，失败抛出异常。</summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<string>, IReadOnlyDictionary<string, string[]>>? ApplyTags { get; set; }

    /// <summary>以保存时取得的差量撤销一次批量写入，失败时允许再次尝试。</summary>
    public Action<IReadOnlyDictionary<string, string[]>>? UndoTags { get; set; }

    private static string SourceGroup(SceneItem item)
    {
        if (!string.IsNullOrEmpty(item.Chapter) || item.Key.StartsWith("page:", StringComparison.OrdinalIgnoreCase)) return "Pages";
        if (IsStill(item)) return "Stills";
        return item.Key.StartsWith("dsh:", StringComparison.OrdinalIgnoreCase) ? "Workbench" : "Local";
    }

    private void FilterClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string group }) SetFilter(group);
    }

    private void SetFilter(string group)
    {
        string? previous = index >= 0 ? items[index].Key : null;
        items = group == "All" ? allItems : allItems.Where(item => SourceGroup(item) == group).ToArray();
        index = Array.FindIndex(items, item => StringComparer.OrdinalIgnoreCase.Equals(previous, item.Key));
        foreach (Button tab in FilterPanel.Children.OfType<Button>())
        {
            bool active = Equals(tab.Tag, group);
            tab.Background = active ? (Brush)FindResource("SceneAccent") : Brushes.Transparent;
            tab.Foreground = active ? Brushes.White : (Brush)FindResource("SceneInk");
            AutomationProperties.SetItemStatus(tab, active ? "当前来源" : "");
        }
        WorkbenchTab.Visibility = allItems.Any(item => SourceGroup(item) == "Workbench") ? Visibility.Visible : Visibility.Collapsed;
        selectedKeys.Clear();
        ClearTiles();
        WallScroll.ScrollToTop();
        EmptyState.Visibility = items.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = group == "All" ? "画集里还没有画片" : "这个来源还没有画片";
        WallCount.Text = $"{items.Length} 幅";
        RefreshSelection();
        QueueWall();
    }

    private void SelectModeClick(object sender, RoutedEventArgs e)
    {
        selecting = !selecting;
        selectedKeys.Clear();
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        SelectMode.IsEnabled = selecting || (ApplyTags != null && UndoTags != null && items.Length > 0);
        SelectMode.Content = selecting ? "完成整理" : "多选整理";
        SelectionBar.Visibility = selecting ? Visibility.Visible : Visibility.Collapsed;
        SelectionCount.Text = $"已选 {selectedKeys.Count} 张";
        ApplyTagButton.IsEnabled = selectedKeys.Count > 0 && !string.IsNullOrWhiteSpace(TagInput.Text);
        UndoTagButton.IsEnabled = lastAdded?.Count > 0;
        foreach (var tile in tiles)
        {
            DecorateTile(tile.Value.Button, items[tile.Key]);
        }
    }

    private void DecorateTile(SceneTile tile, SceneItem item)
    {
        try
        {
            tile.ShowSelection(selecting, selectedKeys.Contains(item.Key), ReadTags?.Invoke(item.Key) ?? []);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetWallMessage("标签暂时无法读取。" + ex.Message);
        }
    }

    private void ToggleSelected(int number)
    {
        string key = items[number].Key;
        if (!selectedKeys.Add(key)) selectedKeys.Remove(key);
        RefreshSelection();
    }

    private void ApplyTagsClick(object sender, RoutedEventArgs e)
    {
        var tags = TagInput.Text.Split([',', '，', ';', '；', '\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tags.Length == 0 || selectedKeys.Count == 0 || ApplyTags == null) return;
        try
        {
            var added = ApplyTags(selectedKeys.ToArray(), tags);
            if (added.Count > 0) lastAdded = added;
            TagInput.Clear();
            SetWallMessage(added.Count == 0 ? "所选画片已有这些标签。" : $"已为 {added.Count} 张画片添加标签。");
            RefreshSelection();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetWallMessage("标签未保存，可重试。" + ex.Message);
            TagInput.Focus();
        }
    }

    private void UndoTagsClick(object sender, RoutedEventArgs e)
    {
        if (lastAdded == null || UndoTags == null) return;
        try
        {
            UndoTags(lastAdded);
            lastAdded = null;
            SetWallMessage("已撤销上次添加的标签。");
            RefreshSelection();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetWallMessage("撤销未保存，可重试。" + ex.Message);
        }
    }

    private void SetWallMessage(string message)
    {
        wallMessage = message;
        RefreshWallNotice();
    }

    private void OnTagInput(object sender, TextChangedEventArgs e)
    {
        if (ApplyTagButton != null) ApplyTagButton.IsEnabled = selectedKeys.Count > 0 && !string.IsNullOrWhiteSpace(TagInput.Text);
    }
}
