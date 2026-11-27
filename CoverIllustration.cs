using System.Windows;
using System.Windows.Media;

namespace PrismShelf;

// Draw the cover surround at its display size, keeping the featured photo pixel-sharp.
public sealed class CoverIllustration : FrameworkElement
{
    private static Geometry Polygon(params Point[] points)
    {
        var shape = new StreamGeometry();
        using (var context = shape.Open())
        {
            context.BeginFigure(points[0], true, true);
            context.PolyLineTo(points.Skip(1).ToArray(), true, false);
        }
        shape.Freeze();
        return shape;
    }

    private static void Spark(DrawingContext drawing, Brush fill, double x, double y, double radius)
    {
        var points = new Point[8];
        for (int i = 0; i < points.Length; i++)
        {
            double angle = i * Math.PI / 4;
            double size = i % 2 == 0 ? radius : radius * .28;
            points[i] = new Point(x + Math.Cos(angle) * size, y + Math.Sin(angle) * size);
        }
        drawing.DrawGeometry(fill, null, Polygon(points));
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;
        if (!Theme.IsAnime)
        {
            drawing.DrawRectangle(Theme.Brush("Cover"), null, new Rect(0, 0, w * .43, h));
            return;
        }

        double top = w * .50, bottom = w * .40;
        var paper = Theme.Brush("Cover");
        var ink = Theme.Brush("CoverInk");
        drawing.DrawGeometry(paper, null, Polygon(new(0,0), new(top,0), new(bottom,h), new(0,h)));
        drawing.DrawGeometry(ink, null, Polygon(new(top-3,0), new(top+2,0), new(bottom+2,h), new(bottom-3,h)));
        drawing.DrawGeometry(Theme.Brush("CoverChip"), null, Polygon(new(top+3,0), new(top+10,0), new(bottom+10,h), new(bottom+3,h)));
        // A narrow inset repeats the image edge as a separate comic panel.
        drawing.DrawGeometry(ink, null, Polygon(new(w*.93,0), new(w*.93+2,0), new(w*.87+2,h), new(w*.87,h)));
        drawing.DrawGeometry(Theme.Brush("CoverChip"), null, Polygon(new(w*.93+2,0), new(w*.93+7,0), new(w*.87+7,h), new(w*.87+2,h)));
        var dots = PhotoWall.BrushOf("#619762A0");
        for (int column = 0; column < 10; column++)
            for (int row = 0; row < 5; row++)
                if (column + row < 11) drawing.DrawEllipse(dots, null, new Point(top - 14 - column*6-row*2, 6 + row*6), 1.05, 1.05);
        Spark(drawing, ink, top-34, 57, 10);
        Spark(drawing, Theme.Brush("CoverMuted"), top-51, 69, 4);
        Spark(drawing, Theme.Brush("CoverChip"), w-25, h-26, 12);
    }
}
