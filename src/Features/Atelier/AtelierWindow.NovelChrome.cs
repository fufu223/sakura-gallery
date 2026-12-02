using System.Windows;
using System.Windows.Media;

namespace PrismShelf.Atelier;

public partial class AtelierWindow
{
    // Keep the gallery theme available underneath the shelf-specific chrome, including when the reader opens.
    private void NovelBackdropVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (MainRail is null || TopHeaderBar is null)
        {
            return;
        }
        bool visible = (bool)e.NewValue;
        RailColumn.Width = new GridLength(visible ? 94 : 76);
        SetShelfBrush(MainRail, "RailBg", "#94131B35", visible);
        SetShelfBrush(MainRail, "RailBorderBrush", "#243F5179", visible);
        SetShelfBrush(MainRail, "InkPrimary", "#F0F4FF", visible);
        SetShelfBrush(MainRail, "InkSecondary", "#C3CDE7", visible);
        SetShelfBrush(MainRail, "InkMuted", "#B1BFDC", visible);
        SetShelfBrush(MainRail, "BrandBlue", "#70BEFF", visible);
        SetShelfBrush(MainRail, "NavActiveBg", "#91425DA7", visible);
        SetShelfBrush(MainRail, "CardGlassBorder", "#425E8EDA", visible);
        SetShelfBrush(MainRail, "HoverSurface", "#365876AC", visible);
        SetShelfBrush(TopHeaderBar, "HeaderBg", "#00000000", visible);
        SetShelfBrush(TopHeaderBar, "HeaderScrolledBg", "#78131A30", visible);
        SetShelfBrush(TopHeaderBar, "InkPrimary", "#F0F4FF", visible);
        SetShelfBrush(TopHeaderBar, "InkSecondary", "#D2DAF2", visible);
        SetShelfBrush(TopHeaderBar, "InkMuted", "#CAD4EB", visible);
    }

    private static void SetShelfBrush(FrameworkElement scope, string key, string color, bool active)
    {
        if (active)
        {
            scope.Resources[key] = Frozen((Color)ColorConverter.ConvertFromString(color));
        }
        else
        {
            scope.Resources.Remove(key);
        }
    }
}
