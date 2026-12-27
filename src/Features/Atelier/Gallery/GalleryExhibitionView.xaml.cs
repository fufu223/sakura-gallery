using System.Windows;
using System.Windows.Controls;

namespace PrismShelf.Atelier.Gallery;

/// <summary>画集展厅路由视图，承载 Hero 扉页、策展主题带与分镜墙虚拟化列表。</summary>
public partial class GalleryExhibitionView : UserControl
{
    public GalleryExhibitionView()
    {
        InitializeComponent();
    }

    /// <summary>用户选中策展主题卡片时触发。</summary>
    public event Action<string>? ThemeSelected;

    /// <summary>用户切换交错画框墙（false）或斜切透卡墙（true）时触发。</summary>
    public event Action<bool>? WallModeChanged;

    /// <summary>用户点击随机换展按钮时触发。</summary>
    public event Action? ShuffleRequested;

    /// <summary>展厅主虚拟化列表控件。</summary>
    public ListBox List => ExhibitionList;

    private void ThemeCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            ThemeSelected?.Invoke(id);
        }
    }

    private void WallModeBentoClick(object sender, RoutedEventArgs e) => WallModeChanged?.Invoke(false);

    private void WallModeCelClick(object sender, RoutedEventArgs e) => WallModeChanged?.Invoke(true);

    private void ShuffleClick(object sender, RoutedEventArgs e) => ShuffleRequested?.Invoke();
}
