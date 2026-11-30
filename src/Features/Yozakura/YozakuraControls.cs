using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrismShelf;

/// <summary>
/// Traditional square vermilion seal stamp (藏印 / 映集) drawn cleanly without shadows or pills.
/// </summary>
public sealed class YozakuraSeal : FrameworkElement
{
    public static readonly DependencyProperty SealTextProperty = DependencyProperty.Register(
        nameof(SealText), typeof(string), typeof(YozakuraSeal),
        new FrameworkPropertyMetadata("藏印", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StampedProperty = DependencyProperty.Register(
        nameof(Stamped), typeof(bool), typeof(YozakuraSeal),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GhostOnUnsealedProperty = DependencyProperty.Register(
        nameof(GhostOnUnsealed), typeof(bool), typeof(YozakuraSeal),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public string SealText
    {
        get => (string)GetValue(SealTextProperty);
        set => SetValue(SealTextProperty, value);
    }

    public bool Stamped
    {
        get => (bool)GetValue(StampedProperty);
        set => SetValue(StampedProperty, value);
    }

    public bool GhostOnUnsealed
    {
        get => (bool)GetValue(GhostOnUnsealedProperty);
        set => SetValue(GhostOnUnsealedProperty, value);
    }

    private static readonly Brush VermilionBrush = PhotoWall.BrushOf("#C8452F");
    private static readonly Brush VermilionFill = PhotoWall.BrushOf("#26C8452F");
    private static readonly Brush GhostBrush = PhotoWall.BrushOf("#99B9AFA6");
    private static readonly Brush GhostFill = PhotoWall.BrushOf("#660A0910");
    private static Typeface? sealTypeface;
    private static Typeface SealTypeface => sealTypeface ??= new(
        Application.Current?.TryFindResource("DisplayFont") as FontFamily ?? new FontFamily("Noto Serif SC, KaiTi, SimSun"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 4 || h <= 4) return;
        if (!Stamped && !GhostOnUnsealed) return;

        var stroke = Stamped ? VermilionBrush : GhostBrush;
        var fill = Stamped ? VermilionFill : GhostFill;
        var pen = new Pen(stroke, 1.5);
        pen.Freeze();

        var rect = new Rect(0.75, 0.75, w - 1.5, h - 1.5);
        dc.DrawRoundedRectangle(fill, pen, rect, 1.5, 1.5);

        // Inner hairline frame when sealed
        if (Stamped && w >= 28)
        {
            var innerPen = new Pen(stroke, 0.65) { DashStyle = DashStyles.Solid };
            innerPen.Freeze();
            dc.DrawRectangle(null, innerPen, new Rect(3.2, 3.2, w - 6.4, h - 6.4));
        }

        string text = string.IsNullOrWhiteSpace(SealText) ? "藏印" : SealText.Trim();
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        if (text.Length == 2)
        {
            double fontSize = Math.Max(8, w * 0.34);
            var top = MakeGlyph(text[..1], fontSize, stroke, dpi);
            var bot = MakeGlyph(text[1..], fontSize, stroke, dpi);
            double lineH = Math.Max(top.Height, bot.Height);
            double totalH = lineH * 1.88;
            double startY = (h - totalH) / 2;
            dc.DrawText(top, new Point((w - top.Width) / 2, startY));
            dc.DrawText(bot, new Point((w - bot.Width) / 2, startY + lineH * 0.88));
        }
        else
        {
            double fontSize = Math.Max(8, w * 0.32);
            var formatted = MakeGlyph(text, fontSize, stroke, dpi);
            dc.DrawText(formatted, new Point((w - formatted.Width) / 2, (h - formatted.Height) / 2));
        }
    }

    private static FormattedText MakeGlyph(string s, double size, Brush brush, double dpi) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, SealTypeface, size, brush, dpi);
}

/// <summary>
/// Subtle ambient sakura petals layer (<= 8 petals, <= 0.18 opacity), respecting reduced motion settings.
/// </summary>
public sealed class YozakuraPetals : FrameworkElement
{
    private sealed class PetalState
    {
        public double X, Y, SpeedY, DriftX, Phase, Angle, Spin, Scale, Opacity;
    }

    private static readonly Geometry PetalShape = Geometry.Parse(
        "M 0,-6 C 4,-3 5,2 1.5,6 L 0,4.2 L -1.5,6 C -5,2 -4,-3 0,-6 Z");
    private static readonly Brush[] PetalBrushes =
    [
        PhotoWall.BrushOf("#F27BA6"),
        PhotoWall.BrushOf("#E9A3BE"),
        PhotoWall.BrushOf("#9B7BFF")
    ];

    private readonly List<PetalState> petals = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private bool active = true;
    private double elapsed;

    static YozakuraPetals() => PetalShape.Freeze();

    public YozakuraPetals()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        var rng = new Random(2026);
        for (int i = 0; i < 8; i++)
        {
            petals.Add(new PetalState
            {
                X = rng.NextDouble(),
                Y = rng.NextDouble(),
                SpeedY = 0.018 + rng.NextDouble() * 0.018,
                DriftX = 0.008 + rng.NextDouble() * 0.01,
                Phase = rng.NextDouble() * Math.PI * 2,
                Angle = rng.NextDouble() * 360,
                Spin = (rng.NextDouble() - 0.5) * 28,
                Scale = 0.65 + rng.NextDouble() * 0.6,
                Opacity = 0.08 + rng.NextDouble() * 0.10
            });
        }
        timer.Tick += (_, _) =>
        {
            if (!CanAnimate) { timer.Stop(); InvalidateVisual(); return; }
            elapsed += 0.033;
            foreach (var p in petals)
            {
                p.Y += p.SpeedY * 0.033;
                p.X += Math.Sin(elapsed * 0.8 + p.Phase) * p.DriftX * 0.033;
                p.Angle += p.Spin * 0.033;
                if (p.Y > 1.08) { p.Y = -0.06; p.X = (p.X + 0.37) % 1.0; }
                if (p.X < -0.05) p.X += 1.1;
                if (p.X > 1.05) p.X -= 1.1;
            }
            InvalidateVisual();
        };
        Loaded += (_, _) => SyncAnimation();
        IsVisibleChanged += (_, _) => SyncAnimation();
        Unloaded += (_, _) => timer.Stop();
    }

    public bool Active
    {
        get => active;
        set { active = value; SyncAnimation(); InvalidateVisual(); }
    }

    private bool CanAnimate => active && IsVisible && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    private void SyncAnimation()
    {
        if (CanAnimate) { if (!timer.IsEnabled) timer.Start(); }
        else timer.Stop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!active || SystemParameters.HighContrast) return;
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        for (int i = 0; i < petals.Count; i++)
        {
            var p = petals[i];
            dc.PushOpacity(p.Opacity);
            dc.PushTransform(new TranslateTransform(p.X * w, p.Y * h));
            dc.PushTransform(new RotateTransform(p.Angle));
            dc.PushTransform(new ScaleTransform(p.Scale, p.Scale));
            dc.DrawGeometry(PetalBrushes[i % PetalBrushes.Length], null, PetalShape);
            dc.Pop();
            dc.Pop();
            dc.Pop();
            dc.Pop();
        }
    }
}

public static partial class YozakuraEditorial
{
    public sealed record ChapterInfo(
        string Key,
        string Roman,
        string Title,
        string Subtitle,
        Photo Cover,
        IReadOnlyList<Photo> Photos);

    private static readonly string[] Romans = ["I", "II", "III", "IV", "V", "VI", "VII", "VIII", "IX", "X", "XI", "XII"];

    [GeneratedRegex(@"^[0-9a-fA-F\-]{16,}$")]
    private static partial Regex HashLikeRegex();

    [GeneratedRegex(@"[\u4e00-\u9fff\u3040-\u30ff]")]
    private static partial Regex CjkRegex();

    [GeneratedRegex(@"^(参考图|参考|生成|请|保持|使用|画面|构图|比例|分辨率|尺寸|不要|只用于|用于还原)")]
    private static partial Regex InstructionRegex();

    [GeneratedRegex(@"[/／|｜·，,。;；]")]
    private static partial Regex TitleBreakRegex();

    /// <summary>
    /// Editorial title: a short Chinese phrase when the source has one, otherwise empty.
    /// Prompts, instructions, UUID hashes and long English sentences never become plate titles.
    /// </summary>
    public static string CleanTitle(Photo photo, int plateNumber = 0)
    {
        string raw = (photo.Title ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim().Trim('"', '“', '”', '「', '」');
        if (raw.Length == 0 || HashLikeRegex().IsMatch(raw)) return "";

        foreach (var prefix in new[] { "【场景】", "场景：", "场景:", "Scene:" })
        {
            if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                raw = raw[prefix.Length..].Trim();
                break;
            }
        }
        if (raw.Length == 0) return "";

        if (InstructionRegex().IsMatch(raw) || raw.Contains("只用于") || raw.Contains("用于还原")) return "";

        // Judge the first meaningful segment, not the whole prompt: English prompts often
        // contain Japanese names later on and would otherwise be mistaken for a Chinese title.
        string head = TitleBreakRegex().Split(raw, 2)[0].Trim();
        if (head.Length == 0) return "";

        if (CjkRegex().IsMatch(head)) return head.Length > 16 ? head[..16] : head;

        // Gallery entries always carry a prompt, so a Latin head is prompt text, not a title.
        if (!string.IsNullOrWhiteSpace(photo.Prompt)) return "";
        return head.Length > 28 ? "" : head;
    }

    public static string FormatPlate(int number) => $"PLATE {number:000}";

    public static string ToRoman(int index) => index >= 0 && index < Romans.Length ? Romans[index] : (index + 1).ToString();

    private static readonly string[] Months = ["", "一月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "十一月", "十二月"];

    public static string ChineseMonth(int month) => month is >= 1 and <= 12 ? Months[month] : month.ToString(CultureInfo.InvariantCulture);

    public static string ChineseYear(int year) =>
        string.Concat(year.ToString(CultureInfo.InvariantCulture).Select(d => "〇一二三四五六七八九"[d - '0']));

    public static List<ChapterInfo> BuildChapters(IReadOnlyList<Photo> all, Preferences prefs)
    {
        var ordered = all.OrderByDescending(p => p.Added).ToList();
        var chapters = new List<ChapterInfo>();
        if (ordered.Count == 0) return chapters;

        var usedCovers = new HashSet<string>(StringComparer.Ordinal);
        Photo PickCover(IReadOnlyList<Photo> items)
        {
            var distinct = items.FirstOrDefault(p => !usedCovers.Contains(p.Id)) ?? items[0];
            usedCovers.Add(distinct.Id);
            return distinct;
        }

        // 1. User tags become editorial chapters first
        var tagGroups = ordered
            .SelectMany(p => prefs.GetTags(p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Select(t => (Tag: t, Photo: p)))
            .GroupBy(x => x.Tag, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var g in tagGroups)
        {
            var items = g.Select(x => x.Photo).ToList();
            string title = g.Key.EndsWith("之章", StringComparison.Ordinal) ? g.Key : g.Key;
            chapters.Add(new ChapterInfo(
                "tag:" + g.Key,
                ToRoman(chapters.Count),
                title,
                $"{items.Count} 幅 · 题签「{g.Key}」所收作品",
                PickCover(items),
                items));
        }

        // 2. Ensure at least 3 curated editorial chapters exist so the shelf feels complete even with zero tags
        if (chapters.Count < 3)
        {
            var recent = ordered.Take(Math.Min(18, ordered.Count)).ToList();
            chapters.Add(new ChapterInfo(
                "recent",
                ToRoman(chapters.Count),
                "新入之章",
                $"{recent.Count} 幅 · 近期收入画集的新作",
                PickCover(recent),
                recent));
        }

        if (chapters.Count < 3)
        {
            var landscape = ordered.Where(p => p.Width > p.Height).ToList();
            if (landscape.Count > 0)
            {
                chapters.Add(new ChapterInfo(
                    "landscape",
                    ToRoman(chapters.Count),
                    "横卷之章",
                    $"{landscape.Count} 幅 · 舒展横幅视野",
                    PickCover(landscape),
                    landscape));
            }
        }

        if (chapters.Count < 3)
        {
            var portrait = ordered.Where(p => p.Height > p.Width).ToList();
            if (portrait.Count > 0)
            {
                chapters.Add(new ChapterInfo(
                    "portrait",
                    ToRoman(chapters.Count),
                    "立轴之章",
                    $"{portrait.Count} 幅 · 竖幅人物与景致",
                    PickCover(portrait),
                    portrait));
            }
        }

        if (chapters.Count < 3)
        {
            var favs = ordered.Where(p => prefs.Favorites.Contains(p.Id)).ToList();
            var pool = favs.Count > 0 ? favs : ordered;
            chapters.Add(new ChapterInfo(
                favs.Count > 0 ? "sealed" : "all",
                ToRoman(chapters.Count),
                favs.Count > 0 ? "藏印之章" : "全卷通览",
                favs.Count > 0 ? $"{pool.Count} 幅 · 朱印所钤珍藏" : $"{pool.Count} 幅 · 私藏画集全卷",
                PickCover(pool),
                pool));
        }

        return chapters;
    }
}
