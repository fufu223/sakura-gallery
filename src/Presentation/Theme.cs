using System.Windows;
using System.Windows.Media;

namespace PrismShelf;

internal static class Theme
{
    public const string Sakura = "sakura";
    public const string Night = "night";
    public const string Yozakura = "yozakura";
    public static string Current { get; private set; } = Sakura;
    public static bool IsAnime => Current == Sakura;
    public static bool IsYozakura => Current == Yozakura;

    public static string Normalize(string? key) => key switch
    {
        "minimal" or Night => Night,
        Yozakura or "夜樱" => Yozakura,
        _ => Sakura
    };

    private static readonly (string Key, string Light, string Dark, string YozakuraHex)[] Palette =
    [
        // Gallery paper, midnight navy & yozakura ink surfaces
        ("Page", "#FAF8FB", "#111520", "#0A0910"),
        ("Surface", "#FFFFFF", "#192030", "#141326"),
        ("Soft", "#F2EDF6", "#212A3E", "#1B1930"),
        ("Ink", "#1E1A26", "#F2F4F8", "#F4EEE6"),
        ("Muted", "#6A6376", "#95A0B8", "#B9AFA6"),
        ("Line", "#E7E1EE", "#283248", "#2B2742"),

        // Sakura-iris & wisteria brand accents
        ("Accent", "#7A5AC2", "#B89CF0", "#F27BA6"),
        ("Tint", "#EFEAF9", "#282342", "#1B1930"),
        ("OnAccent", "#FFFFFF", "#111520", "#0A0910"),
        ("Action", "#7A5AC2", "#B89CF0", "#F27BA6"),
        ("OnAction", "#FFFFFF", "#111520", "#0A0910"),

        // Floating glass navigation rail / yozakura spine & overlays
        ("Rail", "#EBFFFFFF", "#E6171D2C", "#141326"),
        ("RailInk", "#3A334A", "#DCE2F0", "#F4EEE6"),
        ("RailMuted", "#736B82", "#8E99B2", "#B9AFA6"),
        ("RailLine", "#E6DFF0", "#2C3750", "#5E523A"),
        ("RailHover", "#F3EFF9", "#242D42", "#1B1930"),
        ("RailActive", "#ECE3FA", "#2D274A", "#141326"),
        ("RailActiveInk", "#6444AD", "#D7C4FA", "#F4EEE6"),

        // Ambient glow, sakura blush, gold hairlines & vermilion seal
        ("Glow", "#C6AEF2", "#8D73D4", "#9B7BFF"),
        ("Blush", "#E6ADC6", "#E5B4CB", "#F27BA6"),
        ("Mist", "#B3D5E8", "#7EAAC8", "#9B7BFF"),
        ("Stage", "#111520", "#0C1018", "#0A0910"),
        ("Glass", "#E6161B28", "#EB141926", "#141326"),
        ("GlassInk", "#F4F5FA", "#F4F5FA", "#F4EEE6"),
        ("GlassMuted", "#A7B0C6", "#A7B0C6", "#B9AFA6"),
        ("GlassLine", "#323D57", "#2B354C", "#5E523A"),
        ("Scrim", "#C8141824", "#D00D101A", "#E00A0910"),
        ("Overlay", "#7A161422", "#9A090C14", "#D40A0910"),
        ("Gold", "#B08A4F", "#D8C08A", "#D8C08A"),
        ("GoldLine", "#66B08A4F", "#66D8C08A", "#8CD8C08A"),
        ("GoldSoft", "#33B08A4F", "#33D8C08A", "#44D8C08A"),
        ("Vermilion", "#C8452F", "#C8452F", "#C8452F"),
        ("Wisteria", "#6E5AC8", "#9B7BFF", "#9B7BFF")
    ];

    // Bundled OFL faces (Assets/Fonts) so the editorial typography never falls back to SimSun.
    private static readonly FontFamily DisplayFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Noto Serif SC");
    private static readonly FontFamily LatinFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Cormorant Garamond");
    private static readonly FontFamily UiFont = new("Noto Sans SC, Microsoft YaHei UI, Segoe UI");

    public static void Apply(string? key)
    {
        Current = Normalize(key);
        foreach (var (name, light, dark, yozakura) in Palette)
        {
            string hex = Current switch
            {
                Night => dark,
                Yozakura => yozakura,
                _ => light
            };
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Application.Current.Resources[name] = brush;
        }
        Application.Current.Resources["DisplayFont"] = DisplayFont;
        Application.Current.Resources["LatinFont"] = LatinFont;
        Application.Current.Resources["UiFont"] = UiFont;
    }

    public static SolidColorBrush Brush(string key) => (SolidColorBrush)Application.Current.FindResource(key);
}
