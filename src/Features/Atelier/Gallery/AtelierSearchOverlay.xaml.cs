using System.Windows.Controls;
using System.Windows.Input;

namespace PrismShelf.Atelier.Gallery;

/// <summary>顶部搜索胶囊的实时下拉检索浮层。</summary>
public partial class AtelierSearchOverlay : UserControl
{
    public AtelierSearchOverlay()
    {
        InitializeComponent();
    }

    /// <summary>点击浮层背景遮罩请求收起时触发。</summary>
    public event Action? BackdropClicked;

    /// <summary>用户点击某条搜索结果时触发。</summary>
    public event MouseButtonEventHandler? ResultClicked;

    /// <summary>浮层当前是否可见。</summary>
    public bool IsOpen => Visibility == System.Windows.Visibility.Visible;

    /// <summary>空查询快捷发现面板。</summary>
    public StackPanel EmptyPanel => SearchEmptyPanel;

    /// <summary>热门策展主题芯片容器。</summary>
    public WrapPanel QuickThemesPanel => SearchQuickThemesPanel;

    /// <summary>精选画师芯片容器。</summary>
    public WrapPanel QuickArtistsPanel => SearchQuickArtistsPanel;

    /// <summary>高频标签芯片容器。</summary>
    public WrapPanel QuickTagsPanel => SearchQuickTagsPanel;

    /// <summary>实时匹配结果列表。</summary>
    public ListBox ResultsList => SearchResultsList;

    /// <summary>无匹配提示文本。</summary>
    public TextBlock NoResultsText => SearchNoResultsText;

    /// <summary>底栏结果统计文本。</summary>
    public TextBlock StatusText => SearchStatusText;

    private void BackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        BackdropClicked?.Invoke();
        e.Handled = true;
    }

    private void ResultsMouseUp(object sender, MouseButtonEventArgs e) => ResultClicked?.Invoke(sender, e);
}
