using System.Windows;
using System.Windows.Media;

namespace PrismShelf;

public sealed class SakuraMark : FrameworkElement
{
    private static readonly Geometry Petal = MakePetal();
    private static readonly Brush[] Petals =
    [
        MakeBrush("#9A7CE0", "#E5B4CE"),
        MakeBrush("#B79CEE", "#F2D4E4"),
        MakeBrush("#D2B8F2", "#E8B8D4"),
        MakeBrush("#BFA4EC", "#D8C2F4"),
        MakeBrush("#A98CE4", "#DFC6F2")
    ];
    private static readonly Brush CenterDot = PhotoWall.BrushOf("#FBF4F9");

    private static Brush MakeBrush(string from, string to)
    {
        var brush = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(from),
            (Color)ColorConverter.ConvertFromString(to),
            new Point(0.5, 0), new Point(0.5, 1));
        brush.Freeze();
        return brush;
    }

    private static Geometry MakePetal()
    {
        var shape = Geometry.Parse("M 0,-3 C -5,-6 -10,-12 -8,-18 Q -6,-21 -3,-19 L 0,-15 L 3,-19 Q 6,-21 8,-18 C 10,-12 5,-6 0,-3 Z");
        shape.Freeze();
        return shape;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double scale = Math.Min(ActualWidth, ActualHeight) / 44;
        if (scale <= 0) return;
        drawing.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        for (int i = 0; i < 5; i++)
        {
            drawing.PushTransform(new RotateTransform(i * 72 - 12));
            drawing.DrawGeometry(Petals[i], null, Petal);
            drawing.Pop();
        }
        drawing.DrawEllipse(CenterDot, null, new Point(0, 0), 2.1, 2.1);
        drawing.Pop();
        drawing.Pop();
    }
}
