using System.Windows;
using System.Windows.Media;

namespace PrismShelf;

public sealed class SakuraMark : FrameworkElement
{
    private static readonly Geometry Petal = MakePetal();
    private static readonly Brush[] Colors = [PhotoWall.BrushOf("#A78BC8"), PhotoWall.BrushOf("#D9C3E2"), PhotoWall.BrushOf("#EBC8D9"), PhotoWall.BrushOf("#CFB7D6"), PhotoWall.BrushOf("#BEA5CE")];

    private static Geometry MakePetal()
    {
        var shape = Geometry.Parse("M 1,-3 C -6,-5 -12,-11 -9,-18 Q -8,-21 -5,-20 L -3,-16 L -1,-21 Q 6,-21 7,-15 C 8,-10 5,-6 1,-3 Z");
        shape.Freeze();
        return shape;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double scale = Math.Min(ActualWidth, ActualHeight) / 48;
        if (scale <= 0) return;
        drawing.PushTransform(new TranslateTransform(ActualWidth / 2, ActualHeight / 2));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        for (int i = 0; i < 5; i++)
        {
            drawing.PushTransform(new RotateTransform(i * 72 + 14));
            drawing.DrawGeometry(Colors[i], null, Petal);
            drawing.Pop();
        }
        drawing.Pop();
        drawing.Pop();
    }
}
