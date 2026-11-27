using System.Windows;
using System.Windows.Media;

namespace PrismShelf;

public enum SketchSubject { Camera, PencilTest }

/// <summary>Original vector plates for the animation desk. Each plate fits within a 240 × 156 sheet.</summary>
public sealed class ArtSketch : FrameworkElement
{
    public static readonly DependencyProperty SubjectProperty = DependencyProperty.Register(
        nameof(Subject), typeof(SketchSubject), typeof(ArtSketch),
        new FrameworkPropertyMetadata(SketchSubject.Camera, FrameworkPropertyMetadataOptions.AffectsRender));

    public SketchSubject Subject
    {
        get => (SketchSubject)GetValue(SubjectProperty);
        set => SetValue(SubjectProperty, value);
    }

    private static readonly Brush Ink = Paint("#263746");
    private static readonly Brush Paper = Paint("#FCF8EB");
    private static readonly Brush Buff = Paint("#E1DCC8");
    private static readonly Brush Blue = Paint("#A3C7C8");
    private static readonly Brush Red = Paint("#CA4D36");
    private static readonly Brush Guide = Paint("#83A9B0");
    private static readonly Pen Outline = Nib(Ink, 1.65);
    private static readonly Pen Fine = Nib(Ink, .85);
    private static readonly Pen BluePencil = Nib(Guide, .9);
    private static readonly Pen RedPencil = Nib(Red, 1.15);
    private static readonly DrawingGroup Camera = Plate(DrawCamera);
    private static readonly DrawingGroup PencilTest = Plate(DrawPencilTest);

    private static Brush Paint(string value)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(value));
        brush.Freeze();
        return brush;
    }

    private static Pen Nib(Brush brush, double width)
    {
        var pen = new Pen(brush, width)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
        };
        pen.Freeze();
        return pen;
    }

    private static DrawingGroup Plate(Action<DrawingContext> draw)
    {
        var plate = new DrawingGroup();
        using (var drawing = plate.Open()) draw(drawing);
        plate.Freeze();
        return plate;
    }

    private static void Path(DrawingContext d, Brush? fill, Pen? pen, string figure) =>
        d.DrawGeometry(fill, pen, Geometry.Parse(figure));

    private static void FilmReel(DrawingContext d, double x, double y, double r)
    {
        d.DrawEllipse(Ink, Outline, new Point(x + 3.5, y + 1), r, r);
        d.DrawEllipse(Buff, Outline, new Point(x, y), r, r);
        d.DrawEllipse(Paper, Fine, new Point(x, y), r - 3, r - 3);
        for (int i = 0; i < 5; i++)
        {
            double angle = i * 72 - 15;
            d.PushTransform(new RotateTransform(angle, x, y));
            d.DrawEllipse(Ink, null, new Point(x, y - r * .60), r * .21, r * .16);
            d.Pop();
        }
        d.DrawEllipse(Blue, Fine, new Point(x, y), r * .21, r * .21);
        d.DrawEllipse(Ink, null, new Point(x, y), 1.4, 1.4);
    }

    private static void DrawCamera(DrawingContext d)
    {
        // A linocut-like side elevation. Leave open paper around the lens and tripod.
        d.PushTransform(new RotateTransform(-2, 120, 79));
        Path(d, Buff, null, "M20,21 L206,17 214,137 29,144 Z");
        Path(d, Paper, Fine, "M15,16 L205,13 209,133 20,138 Z");
        Path(d, null, BluePencil, "M27,44 L27,30 42,29 M180,27 L191,27 192,40 M31,110 L32,123 45,123 M186,120 L199,120 198,108 M24,78 L205,75");
        // Registration holes, scratched in a slightly different rhythm from the lens barrel.
        d.DrawRoundedRectangle(Buff, Fine, new Rect(67,20,11,2.8), 1.1,1.1);
        d.DrawEllipse(Buff, Fine, new Point(108,21), 2,2);
        d.DrawRoundedRectangle(Buff, Fine, new Rect(139,18.7,11,2.8), 1.1,1.1);
        // Camera mounting plate and spread tripod.
        Path(d, Blue, Outline, "M85,98 L124,97 124,103 114,107 96,107 86,103 Z");
        Path(d, Ink, Fine, "M96,106 L103,106 81,133 74,133 Z M106,108 L111,107 110,132 105,133 Z M112,106 L117,104 141,130 135,131 Z");
        Path(d, null, BluePencil, "M99,109 L80,131 M116,108 L136,128");
        // Rear eyepiece, body, and front casting.
        Path(d, Ink, Outline, "M49,75 L54,73 62,75 63,81 53,82 49,81 Z");
        Path(d, Paper, Outline, "M60,70 L76,68 77,83 61,83 Z");
        Path(d, Blue, Outline, "M72,62 L122,59 137,65 139,93 127,102 76,103 72,98 Z");
        Path(d, Paper, Outline, "M74,64 L122,63 Q127,64 127,69 L128,94 Q128,98 123,99 L78,100 Q75,99 75,96 Z");
        Path(d, Buff, Fine, "M78,68 L120,67 122,93 80,96 Z");
        Path(d, Ink, Fine, "M81,70 L118,69 119,74 82,76 Z");
        Path(d, null, Fine, "M84,80 L99,79 M84,83 L96,82 M84,86 L94,85 M86,92 L99,91 M131,70 L134,71 135,91 131,94");
        d.DrawEllipse(Paper, Fine, new Point(110,85), 6.7,6.7);
        d.DrawEllipse(Ink, null, new Point(110,85), 2,2);
        Path(d, Red, Fine, "M108,84 L111,81 118,83 116,87 Z");
        // Bellows and flared hood, with an elliptical mouth seen in three-quarter view.
        Path(d, Ink, Outline, "M137,68 L152,69 155,74 166,73 176,66 178,88 166,84 153,85 148,91 137,92 Z");
        Path(d, Blue, Fine, "M139,73 L152,73 151,86 139,88 Z M157,76 L166,75 167,82 157,83 Z");
        Path(d, null, Fine, "M142,74 L142,86 M145,73 L145,86 M148,74 L148,85 M160,76 L161,82 M163,75 L164,82");
        d.DrawEllipse(Blue, Outline, new Point(177,77), 4.4,11.4);
        d.DrawEllipse(Ink, Fine, new Point(178,77), 2.3,8.2);
        // Two spools make the camera legible at rail and cover sizes alike.
        Path(d, Ink, Outline, "M79,62 L87,47 125,46 132,61 121,68 88,67 Z");
        FilmReel(d, 88,47,17.5);
        FilmReel(d, 124,43,20.5);
        Path(d, null, RedPencil, "M162,48 Q173,43 186,46 M183,42 L188,46 183,49 M45,106 L59,102 M48,109 L61,106");
        d.Pop();
        // A short strip of developed film trails off the board.
        Path(d, Ink, Fine, "M151,120 C169,123 178,111 193,112 Q208,112 221,104 L224,114 Q211,124 197,123 C181,121 173,134 153,131 Z");
        Path(d, Blue, null, "M157,123 L165,122 166,127 158,128 Z M170,121 L177,118 179,123 172,126 Z M183,116 L191,115 192,120 184,121 Z M197,115 L205,114 206,119 198,120 Z M211,112 L218,108 220,113 213,117 Z");
    }

    private static void DrawPencilTest(DrawingContext d)
    {
        // Two cels on the peg bar. The loose blue movement arc stays visible beneath the final ink.
        Path(d, Buff, Fine, "M16,24 L195,14 203,131 23,144 Z");
        Path(d, Blue, Fine, "M25,14 L207,20 202,138 20,131 Z");
        d.PushTransform(new RotateTransform(-3, 115,75));
        Path(d, Paper, Outline, "M22,17 L204,17 204,133 22,133 Z");
        d.DrawRoundedRectangle(Buff, Fine, new Rect(61,22,13,3.3),1.3,1.3);
        d.DrawEllipse(Buff, Fine, new Point(111,23.5), 2.3,2.3);
        d.DrawRoundedRectangle(Buff, Fine, new Rect(148,22,13,3.3),1.3,1.3);
        Path(d, null, BluePencil, "M32,49 L32,35 47,35 M180,35 L193,35 193,48 M32,107 L32,121 46,121 M178,121 L193,121 193,108 M37,106 Q98,40 173,74 M91,106 Q132,64 177,71 M53,88 Q72,71 94,67");
        // The lifted far wing, then the sharply forked tail and near wing of a banking swallow.
        Path(d, Blue, Outline, "M109,74 Q110,53 118,33 Q125,41 127,56 Q130,59 132,82 L121,87 Z");
        Path(d, null, Fine, "M118,38 Q119,58 125,76 M119,49 L119,68 M116,57 L116,69");
        Path(d, Ink, Outline, "M110,76 Q92,64 78,58 Q58,49 43,38 Q50,54 64,65 L57,63 Q65,73 82,78 L75,78 Q87,85 104,88 L87,98 62,113 Q81,110 100,100 L78,120 Q96,115 112,101 Q128,96 139,86 Q144,83 152,82 L164,78 153,76 Q149,67 141,68 Q133,67 127,72 Q117,76 110,76 Z");
        Path(d, Blue, null, "M47,43 Q68,58 90,63 Q105,68 114,79 L102,80 Q71,71 47,43 Z");
        Path(d, Paper, null, "M116,89 Q134,83 139,77 L149,77 150,81 Q137,82 126,92 L110,99 99,105 Z");
        Path(d, Red, null, "M140,76 Q143,72 151,76 L150,79 141,81 136,81 Z");
        d.DrawEllipse(Paper, null, new Point(147.5,73), 1.25,1.25);
        Path(d, null, Fine, "M56,51 Q76,67 96,72 M62,60 Q76,69 82,71");
        Path(d, null, RedPencil, "M63,100 Q81,88 89,88 M86,85 L91,88 88,92 M159,62 L167,58 M160,65 L168,63");
        d.Pop();
        // Vermilion layout pencil — exposed cedar, graphite point, and a dark lacquer end.
        Path(d, Buff, null, "M150,139 L163,125 213,79 219,83 168,131 Z");
        Path(d, Red, Outline, "M145,138 L153,124 209,69 Q212,68 216,73 L159,130 Z");
        Path(d, Paper, Fine, "M145,138 L153,124 155,126 156,128 159,130 Z");
        Path(d, Ink, null, "M145,138 L149,131 151,133 Z M205,73 L209,69 Q212,68 216,73 L212,77 Z");
        Path(d, null, Nib(Paper,.8), "M157,125 L208,76");
    }

    protected override Size MeasureOverride(Size availableSize) =>
        new(Math.Min(240, availableSize.Width), Math.Min(156, availableSize.Height));

    protected override void OnRender(DrawingContext drawing)
    {
        double scale = Math.Min(ActualWidth / 240, ActualHeight / 156);
        if (scale <= 0) return;
        drawing.PushTransform(new TranslateTransform((ActualWidth - 240 * scale) / 2, (ActualHeight - 156 * scale) / 2));
        drawing.PushTransform(new ScaleTransform(scale, scale));
        drawing.DrawDrawing(Subject == SketchSubject.PencilTest ? PencilTest : Camera);
        drawing.Pop();
        drawing.Pop();
    }
}
