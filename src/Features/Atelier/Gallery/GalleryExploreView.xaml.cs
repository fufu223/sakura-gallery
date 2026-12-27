using System.Windows;
using System.Windows.Controls;

namespace PrismShelf.Atelier.Gallery;

/// <summary>灵感探索路由视图，承载排序/比例/格式筛选、画师索引、双层视觉标签云与艺术墙。</summary>
public partial class GalleryExploreView : UserControl
{
    private static readonly (string Key, string Label)[] Orientations =
    [
        ("all", "全部比例"),
        ("landscape", "横屏"),
        ("portrait", "竖屏"),
        ("square", "方图"),
        ("4k", "4K+"),
    ];

    private static readonly (string Key, string Label)[] Formats =
    [
        ("all", "全部格式"),
        ("png", "PNG"),
        ("jpg", "JPG"),
        ("webp", "WebP"),
        ("gif", "GIF"),
    ];

    private bool suppressSortEvent;

    public GalleryExploreView()
    {
        InitializeComponent();
        Loaded += (_, _) => SyncFilters("score", "all", "all");
    }

    public event Action<string>? ArtistSelected;
    public event Action<string>? TagSelected;
    public event Action? ToggleAllTagsRequested;
    public event Action? ResetRequested;
    public event Action<string>? SortChanged;
    public event Action<string>? OrientationFilterChanged;
    public event Action<string>? FormatFilterChanged;

    public ListBox List => ExploreList;

    /// <summary>同步顶部排序下拉与比例/格式筛选胶囊状态。</summary>
    public void SyncFilters(string sortKey, string orientationKey, string formatKey)
    {
        suppressSortEvent = true;
        foreach (ComboBoxItem item in SortBox.Items)
        {
            if (string.Equals(item.Tag as string, sortKey, StringComparison.OrdinalIgnoreCase))
            {
                SortBox.SelectedItem = item;
                break;
            }
        }
        suppressSortEvent = false;

        var chipStyle = TryFindResource("SegmentChipButton") as Style;
        OrientationPanel.Children.Clear();
        foreach (var (key, label) in Orientations)
        {
            string captured = key;
            var btn = new Button
            {
                Content = label,
                Style = chipStyle,
                Tag = string.Equals(orientationKey, key, StringComparison.OrdinalIgnoreCase) ? "active" : null,
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 5, 0),
            };
            btn.Click += (_, _) => OrientationFilterChanged?.Invoke(captured);
            OrientationPanel.Children.Add(btn);
        }

        FormatPanel.Children.Clear();
        foreach (var (key, label) in Formats)
        {
            string captured = key;
            var btn = new Button
            {
                Content = label,
                Style = chipStyle,
                Tag = string.Equals(formatKey, key, StringComparison.OrdinalIgnoreCase) ? "active" : null,
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 5, 0),
            };
            btn.Click += (_, _) => FormatFilterChanged?.Invoke(captured);
            FormatPanel.Children.Add(btn);
        }
    }

    public void SetSummary(string summary, bool hasFilter, bool isEmpty)
    {
        ExploreSummaryText.Text = summary;
        ExploreResetBtn.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;
        ExploreEmpty.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        ExploreList.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SortBoxSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressSortEvent || SortBox.SelectedItem is not ComboBoxItem { Tag: string key }) return;
        SortChanged?.Invoke(key);
    }

    private void ArtistChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AtelierArtistChipModel artist }) ArtistSelected?.Invoke(artist.Name);
    }

    private void ExploreTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AtelierTagChipModel tag }) TagSelected?.Invoke(tag.Tag);
    }

    private void ToggleAllTagsClick(object sender, RoutedEventArgs e) => ToggleAllTagsRequested?.Invoke();

    private void ResetClick(object sender, RoutedEventArgs e) => ResetRequested?.Invoke();
}
