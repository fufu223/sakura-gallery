using System.Windows;
using System.Windows.Media;
using System.Windows.Shapes;

namespace PrismShelf.Atelier;

/// <summary>
/// 定制二次元几何矢量图标与斜切透卡裁剪图形。
/// 所有路径在静态构造时冻结，可跨线程与控件复用。
/// </summary>
internal static class AtelierIcons
{
    public static Geometry BrandEmblem { get; } = Parse("M 3,4 L 21,4 L 21,16 L 16,21 L 3,21 Z M 10,4 L 10,21 M 10,12 L 21,12 M 16,7.5 L 17.2,8.7 L 16,9.9 L 14.8,8.7 Z");
    public static Geometry NavExhibition { get; } = Parse("M 12,2 L 14.6,9.4 L 22,12 L 14.6,14.6 L 12,22 L 9.4,14.6 L 2,12 L 9.4,9.4 Z");
    public static Geometry NavCollections { get; } = Parse("M 3,5 L 11,5 L 13,7 L 21,7 L 21,19 L 3,19 Z M 3,9.5 L 21,9.5");
    public static Geometry NavFavorites { get; } = Parse("M 12,20.4 C 12,20.4 3.5,14.8 3.5,8.6 C 3.5,5.8 5.7,3.8 8.3,3.8 C 10.0,3.8 11.4,4.7 12,6.0 C 12.6,4.7 14.0,3.8 15.7,3.8 C 18.3,3.8 20.5,5.8 20.5,8.6 C 20.5,14.8 12,20.4 12,20.4 Z");
    public static Geometry NavExplore { get; } = Parse("M 12,2 A 10,10 0 1 0 12,22 A 10,10 0 1 0 12,2 M 15.6,8.4 L 13.6,13.6 L 8.4,15.6 L 10.4,10.4 Z");
    public static Geometry NavAnime { get; } = Parse("M 3,5 L 18,5 L 21,8 L 21,19 L 3,19 Z M 10,9.5 L 16,12 L 10,14.5 Z");
    public static Geometry NavNovel { get; } = Parse("M 4,4.5 C 8,4.5 11,5.5 12,7 C 13,5.5 16,4.5 20,4.5 L 20,18.5 C 16,18.5 13,19.3 12,20.5 C 11,19.3 8,18.5 4,18.5 Z M 12,7 L 12,20.5");
    public static Geometry NavMusic { get; } = Parse("M 9,18 A 2.5,2.5 0 1 0 9,13 A 2.5,2.5 0 1 0 9,18 M 18,16 A 2.5,2.5 0 1 0 18,11 A 2.5,2.5 0 1 0 18,16 M 11.5,15.5 L 11.5,6 L 20.5,4.5 L 20.5,13.5");
    public static Geometry ChevronLeft { get; } = Parse("M 15,5 L 8,12 L 15,19");
    public static Geometry ChevronRight { get; } = Parse("M 9,5 L 16,12 L 9,19");
    public static Geometry HeartOutline { get; } = Parse("M 12,20.2 C 12,20.2 3.8,14.8 3.8,8.7 C 3.8,6.0 5.9,4.0 8.4,4.0 C 10.0,4.0 11.4,4.9 12,6.2 C 12.6,4.9 14.0,4.0 15.6,4.0 C 18.1,4.0 20.2,6.0 20.2,8.7 C 20.2,14.8 12,20.2 12,20.2 Z");
    public static Geometry HeartFilled { get; } = HeartOutline;
    public static Geometry Sparkle { get; } = Parse("M 12,2.5 L 14.2,9.8 L 21.5,12 L 14.2,14.2 L 12,21.5 L 9.8,14.2 L 2.5,12 L 9.8,9.8 Z");
    public static Geometry Shuffle { get; } = Parse("M 3,7 L 8,7 L 15.5,17 L 20.5,17 M 18,14.5 L 21,17 L 18,19.5 M 3,17 L 8,17 L 10.5,13.5 M 13.5,10.5 L 15.5,7 L 20.5,7 M 18,4.5 L 21,7 L 18,9.5");
    public static Geometry Search { get; } = Parse("M 10.5,3.5 A 7,7 0 1 0 10.5,17.5 A 7,7 0 1 0 10.5,3.5 M 15.8,15.8 L 20.5,20.5");
    public static Geometry Folder { get; } = Parse("M 3,6 L 9.5,6 L 11.8,8.2 L 21,8.2 L 21,18.5 L 3,18.5 Z");
    public static Geometry Sun { get; } = Parse("M 12,7.5 A 4.5,4.5 0 1 0 12,16.5 A 4.5,4.5 0 1 0 12,7.5 M 12,2.5 L 12,4.8 M 12,19.2 L 12,21.5 M 2.5,12 L 4.8,12 M 19.2,12 L 21.5,12 M 5.3,5.3 L 6.9,6.9 M 17.1,17.1 L 18.7,18.7 M 18.7,5.3 L 17.1,6.9 M 6.9,17.1 L 5.3,18.7");
    public static Geometry Moon { get; } = Parse("M 19.5,14.2 A 8.2,8.2 0 1 1 9.8,4.5 A 6.6,6.6 0 0 0 19.5,14.2 Z");
    public static Geometry LayoutBento { get; } = Parse("M 3,4 L 12.5,4 L 12.5,13.5 L 3,13.5 Z M 14.5,4 L 21,4 L 21,9 L 14.5,9 Z M 14.5,11 L 21,11 L 21,20 L 14.5,20 Z M 3,15.5 L 12.5,15.5 L 12.5,20 L 3,20 Z");
    public static Geometry LayoutCel { get; } = Parse("M 3,4 L 18,4 L 21,7 L 21,20 L 6,20 L 3,17 Z M 6,7.5 L 10,7.5 M 12,7.5 L 16,7.5");
    public static Geometry ZoomIn { get; } = Parse("M 10.5,3.5 A 7,7 0 1 0 10.5,17.5 A 7,7 0 1 0 10.5,3.5 M 15.8,15.8 L 20.5,20.5 M 7.5,10.5 L 13.5,10.5 M 10.5,7.5 L 10.5,13.5");
    public static Geometry InfoCard { get; } = Parse("M 4,4 L 20,4 L 20,20 L 4,20 Z M 12,11 L 12,16.5 M 12,7.8 L 12,8.6");
    public static Geometry BackArrow { get; } = Parse("M 19,12 L 5,12 M 10.5,6.5 L 5,12 L 10.5,17.5");
    public static Geometry CloseCross { get; } = Parse("M 5,5 L 19,19 M 19,5 L 5,19");
    public static Geometry WinMin { get; } = Parse("M 5,12 L 19,12");
    public static Geometry WinMax { get; } = Parse("M 5,5 L 19,5 L 19,19 L 5,19 Z");
    public static Geometry Play { get; } = Parse("M 7,4 L 20,12 L 7,20 Z");
    public static Geometry Pause { get; } = Parse("M 6,4 L 10,4 L 10,20 L 6,20 Z M 14,4 L 18,4 L 18,20 L 14,20 Z");
    public static Geometry SkipPrev { get; } = Parse("M 19,5 L 9,12 L 19,19 Z M 6,5 L 6,19");
    public static Geometry SkipNext { get; } = Parse("M 5,5 L 15,12 L 5,19 Z M 18,5 L 18,19");
    public static Geometry Repeat { get; } = Parse("M 17,2 L 21,6 L 17,10 M 3,11 L 3,10 A 4,4 0 0 1 7,6 L 21,6 M 7,22 L 3,18 L 7,14 M 21,13 L 21,14 A 4,4 0 0 1 17,18 L 3,18");
    public static Geometry VolumeHigh { get; } = Parse("M 11,5 L 6,9 L 2,9 L 2,15 L 6,15 L 11,19 Z M 15.5,8.5 A 5,5 0 0 1 15.5,15.5 M 18.8,5.2 A 9.5,9.5 0 0 1 18.8,18.8");
    public static Geometry VolumeMute { get; } = Parse("M 11,5 L 6,9 L 2,9 L 2,15 L 6,15 L 11,19 Z M 22,9 L 16,15 M 16,9 L 22,15");
    public static Geometry Sliders { get; } = Parse("M 4,21 L 4,14 M 4,10 L 4,3 M 12,21 L 12,12 M 12,8 L 12,3 M 20,21 L 20,16 M 20,12 L 20,3 M 1,14 L 7,14 M 9,8 L 15,8 M 17,16 L 23,16");
    public static Geometry Lyrics { get; } = Parse("M 4,6 L 20,6 M 4,11 L 16,11 M 4,16 L 13,16 M 18,13 L 18,19 A 2,2 0 1 1 16,17 L 18,17");
    public static Geometry QueueList { get; } = Parse("M 8,6 L 21,6 M 8,12 L 21,12 M 8,18 L 21,18 M 3.5,6 L 4.5,6 M 3.5,12 L 4.5,12 M 3.5,18 L 4.5,18");
    public static Geometry Clock { get; } = Parse("M 12,3 A 9,9 0 1 0 12,21 A 9,9 0 1 0 12,3 M 12,7 L 12,12 L 15.5,14");
    public static Geometry Disc { get; } = Parse("M 12,3 A 9,9 0 1 0 12,21 A 9,9 0 1 0 12,3 M 12,9.5 A 2.5,2.5 0 1 0 12,14.5 A 2.5,2.5 0 1 0 12,9.5");
    public static Geometry Rain { get; } = Parse("M 4,14.9 A 6,6 0 1 1 15.7,8 L 17.5,8 A 4,4 0 0 1 19.5,15.5 M 8,18.5 L 7,21 M 12,18.5 L 11,21 M 16,18.5 L 15,21");
    public static Geometry Flame { get; } = Parse("M 12,3 C 14,7 18,9.5 18,14 A 6,6 0 1 1 6,14 C 6,11.5 7.5,9.5 9,8 C 9,10 10,11 11,11 C 10.5,8.5 11,5.5 12,3 Z");
    public static Geometry Wind { get; } = Parse("M 17.5,7.5 A 2.5,2.5 0 1 1 19.5,10 L 2,10 M 9.5,4.5 A 2,2 0 1 1 11,6.5 L 2,6.5 M 12.5,19.5 A 2,2 0 1 0 14,17 L 2,17");
    public static Geometry Coffee { get; } = Parse("M 17,8 L 18,8 A 4,4 0 1 1 18,16 L 17,16 M 3,8 L 17,8 L 17,17 A 4,4 0 0 1 13,21 L 7,21 A 4,4 0 0 1 3,17 Z M 6,3 L 6,5 M 10,3 L 10,5 M 14,3 L 14,5");
    public static Geometry PinOut { get; } = Parse("M 15,3 L 21,3 L 21,9 M 10,14 L 21,3 M 18,13 L 18,19 A 2,2 0 0 1 16,21 L 5,21 A 2,2 0 0 1 3,19 L 3,8 A 2,2 0 0 1 5,6 L 11,6");
    public static Geometry Users { get; } = Parse("M 16,21 L 16,19 A 4,4 0 0 0 12,15 L 6,15 A 4,4 0 0 0 2,19 L 2,21 M 9,11 A 4,4 0 1 0 9,3 A 4,4 0 1 0 9,11 M 22,21 L 22,19 A 4,4 0 0 0 19,15.1 M 16,3.1 A 4,4 0 0 1 16,10.9");
    public static Geometry Upload { get; } = Parse("M 12,15 L 12,3 M 7,8 L 12,3 L 17,8 M 5,20 L 19,20");
    public static Geometry Calendar { get; } = Parse("M 3,6 L 21,6 L 21,21 L 3,21 Z M 16,3 L 16,7 M 8,3 L 8,7 M 3,10 L 21,10");
    public static Geometry Layers { get; } = Parse("M 12,2 L 2,7 L 12,12 L 22,7 Z M 2,12 L 12,17 L 22,12 M 2,17 L 12,22 L 22,17");
    public static Geometry Zap { get; } = Parse("M 13,2 L 3,14 L 12,14 L 11,22 L 21,10 L 12,10 Z");
    public static Geometry MessageBubble { get; } = Parse("M 21,15 A 2,2 0 0 1 19,17 L 7,17 L 3,21 L 3,5 A 2,2 0 0 1 5,3 L 19,3 A 2,2 0 0 1 21,5 Z");
    public static Geometry SkipForward { get; } = Parse("M 4,5 L 13,12 L 4,19 Z M 13,5 L 21,12 L 13,19 Z");
    public static Geometry Globe { get; } = Parse("M 12,2 A 10,10 0 1 0 12,22 A 10,10 0 1 0 12,2 M 2,12 L 22,12 M 12,2 A 15,15 0 0 1 16,12 A 15,15 0 0 1 12,22 A 15,15 0 0 1 8,12 A 15,15 0 0 1 12,2");
    public static Geometry Refresh { get; } = Parse("M 21,3 L 21,9 L 15,9 M 20.5,15 A 9,9 0 1 1 18.4,6.4 L 21,9");

    /// <summary>生成非对称 45° 斜切角路径（右上与左下切去 <paramref name="cut"/>），用于赛璐璐透卡。</summary>
    public static Geometry BuildChamferGeometry(Size size, double cut = 14)
    {
        double w = Math.Max(4, size.Width);
        double h = Math.Max(4, size.Height);
        double c = Math.Clamp(cut, 2, Math.Min(w, h) * 0.35);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0, 0), true, true);
            ctx.LineTo(new Point(w - c, 0), true, true);
            ctx.LineTo(new Point(w, c), true, true);
            ctx.LineTo(new Point(w, h), true, true);
            ctx.LineTo(new Point(c, h), true, true);
            ctx.LineTo(new Point(0, h - c), true, true);
        }

        geo.Freeze();
        return geo;
    }

    /// <summary>生成统一样式的矢量图形控件。</summary>
    public static Path CreateIcon(Geometry data, double size, Brush? stroke, Brush? fill = null, double strokeThickness = 1.6) =>
        new()
        {
            Data = data,
            Width = size,
            Height = size,
            Stretch = Stretch.Uniform,
            Stroke = stroke,
            Fill = fill,
            StrokeThickness = strokeThickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };

    private static Geometry Parse(string pathData)
    {
        var geometry = Geometry.Parse(pathData);
        geometry.Freeze();
        return geometry;
    }
}
