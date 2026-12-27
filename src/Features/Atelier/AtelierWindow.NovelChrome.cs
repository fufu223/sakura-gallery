using System.Windows;
using System.Windows.Controls;

namespace PrismShelf.Atelier;

public partial class AtelierWindow
{
    /// <summary>保持文库页眉、左侧浮岛导轨列宽与主画布 100% 跟随画集晴空 / 星夜双外观。</summary>
    private void ApplyNovelChrome(bool novel)
    {
        if (MainRail is null || TopHeaderBar is null || MainStage is null)
        {
            return;
        }
        RailColumn.Width = new GridLength(82);
        MainStage.SetResourceReference(Panel.BackgroundProperty, "CanvasBg");
    }
}
