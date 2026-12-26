using System.Windows;
using System.Windows.Controls;

namespace PrismShelf.Atelier;

public partial class AtelierWindow
{
    private void NovelBackdropVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        ApplyNovelChrome(currentRoute == GalleryRoute.Novel);
    }

    /// <summary>保持文库页眉、右侧折页栏与主画布 100% 跟随画集晴空 / 星夜双外观。</summary>
    private void ApplyNovelChrome(bool novel)
    {
        if (MainRail is null || TopHeaderBar is null || MainStage is null)
        {
            return;
        }
        RailColumn.Width = new GridLength(62);
        MainStage.SetResourceReference(Panel.BackgroundProperty, "CanvasDotBrush");
    }
}
