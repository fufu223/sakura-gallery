using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace PrismShelf.Atelier.Gallery;

/// <summary>典藏目录路由视图，承载虚拟化三联拼贴目录网格与系列详情钻取视图。</summary>
public partial class GalleryCollectionsView : UserControl
{
    public GalleryCollectionsView()
    {
        InitializeComponent();
        DetailBackIcon.Data = AtelierIcons.BackArrow;
    }

    public event Action<string>? KindSelected;
    internal event Action<AtelierChapter>? ChapterSelected;
    public event Action? BackRequested;
    public event Action? OpenFirstRequested;

    /// <summary>当前处于可见状态的虚拟化列表（网格或详情）。</summary>
    public ListBox ActiveList => CollectionDetailHost.Visibility == Visibility.Visible ? CollectionDetailList : CollectionsList;

    /// <summary>展示典藏目录网格。</summary>
    internal void SetGrid(IEnumerable<(string Name, bool Active)> kinds, Style chipStyle, string summary, IEnumerable cards)
    {
        CollectionsGridHost.Visibility = Visibility.Visible;
        CollectionDetailHost.Visibility = Visibility.Collapsed;
        CollectionKindsPanel.Children.Clear();

        foreach (var (name, active) in kinds)
        {
            string captured = name;
            var btn = new Button
            {
                Content = name,
                Style = chipStyle,
                Tag = active ? "active" : null,
                Margin = new Thickness(6, 0, 0, 0),
            };
            AutomationProperties.SetAutomationId(btn, $"CollectionKind_{name}");
            btn.Click += (_, _) => KindSelected?.Invoke(captured);
            CollectionKindsPanel.Children.Add(btn);
        }

        CollectionsSummaryText.Text = summary;
        CollectionsList.ItemsSource = cards;
    }

    /// <summary>展示指定典藏系列的详情画墙。</summary>
    internal void SetDetail(AtelierChapter chapter, IEnumerable wallItems)
    {
        CollectionsGridHost.Visibility = Visibility.Collapsed;
        CollectionDetailHost.Visibility = Visibility.Visible;
        DetailEyebrow.Text = $"{chapter.Numeral} · {chapter.Kind}";
        DetailTitle.Text = chapter.Title;
        DetailByline.Text = chapter.Byline;
        CollectionDetailList.ItemsSource = wallItems;
    }

    private void CollectionCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AtelierChapter chapter })
        {
            ChapterSelected?.Invoke(chapter);
        }
    }

    private void CollectionBackClick(object sender, RoutedEventArgs e) => BackRequested?.Invoke();

    private void DetailOpenFirstClick(object sender, RoutedEventArgs e) => OpenFirstRequested?.Invoke();
}
