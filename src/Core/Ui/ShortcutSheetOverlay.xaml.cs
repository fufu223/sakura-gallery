using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PrismShelf.Core.Ui;

/// <summary>全站快捷键速查浮层（<c>F1</c> / <c>?</c> 唤起，<c>Esc</c> 关闭）。</summary>
public partial class ShortcutSheetOverlay : UserControl
{
    public ShortcutSheetOverlay()
    {
        InitializeComponent();
    }

    /// <summary>速查浮层当前是否打开。</summary>
    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>打开速查浮层。</summary>
    public void Open() => Visibility = Visibility.Visible;

    /// <summary>关闭速查浮层。</summary>
    public void Close() => Visibility = Visibility.Collapsed;

    /// <summary>切换速查浮层开关状态。</summary>
    public void Toggle() => Visibility = IsOpen ? Visibility.Collapsed : Visibility.Visible;

    private void BackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
}
