using System.Windows;
using System.Windows.Media;

namespace PrismShelf;

internal static class Theme
{
    public const string Sakura = "sakura";
    public const string Night = "night";
    public static bool IsAnime { get; private set; } = true;

    public static string Normalize(string? key) => key is "minimal" or Night ? Night : Sakura;

    private static readonly (string Key, string Light, string Dark)[] Palette =
    [
        ("Page", "#F8F6F8", "#222129"), ("Surface", "#FFFFFF", "#302F39"),
        ("Soft", "#F1EDF6", "#302E42"), ("Ink", "#302C36", "#F3EFF4"),
        ("Muted", "#716A77", "#C0B8C5"), ("Line", "#ECE8EF", "#45414B"),
        ("Accent", "#72559D", "#DCC9F5"), ("Tint", "#EEE7F6", "#484052"),
        ("OnAccent", "#FFFFFF", "#302C36"), ("Action", "#A78BC8", "#A78BC8"),
        ("OnAction", "#282037", "#272234"), ("Rail", "#F6F1FA", "#302C36"),
        ("RailInk", "#453C59", "#EEE8F7"), ("RailMuted", "#6F627D", "#BFB6CF"),
        ("RailLine", "#E4DCEC", "#433D54"), ("RailHover", "#F7F2FC", "#353146"),
        ("RailActive", "#E3D5F4", "#514664"), ("RailActiveInk", "#51386D", "#F1E2FF"),
        ("Glow", "#DCC9F5", "#A78BC8"), ("Blush", "#F2DCE8", "#D9B9CB"),
        ("Mist", "#B8D9E8", "#B8D9E8"), ("Stage", "#242328", "#1D1D22"),
        ("Glass", "#F12E2D32", "#F12B2A30"), ("GlassInk", "#F8F4FD", "#F8F4FD"),
        ("GlassMuted", "#C9C3D8", "#C9C3D8"), ("GlassLine", "#535165", "#484558"),
        ("Overlay", "#75453A5C", "#9A0C0C15")
    ];

    public static void Apply(string? key)
    {
        IsAnime = Normalize(key) == Sakura;
        foreach (var (name, light, dark) in Palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(IsAnime ? light : dark);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Application.Current.Resources[name] = brush;
        }
    }

    public static SolidColorBrush Brush(string key) => (SolidColorBrush)Application.Current.FindResource(key);
}
