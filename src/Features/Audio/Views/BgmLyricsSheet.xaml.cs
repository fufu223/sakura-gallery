using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PrismShelf.Features.Audio.Views;

/// <summary>沉浸歌词时间轴；播放指针由宿主推送，隐藏时不保留滚动时钟。</summary>
public partial class BgmLyricsSheet : UserControl
{
    private static readonly Brush Inactive = Frozen(140, 226, 232, 244);
    private static readonly Brush Active = Frozen(30, 255, 255, 255);
    private static readonly Brush Sung = Frozen(255, 168, 201, 255);
    private static readonly DependencyProperty OffsetProperty = DependencyProperty.Register(
        "AnimatedOffset", typeof(double), typeof(BgmLyricsSheet), new PropertyMetadata(0d, (d, e) =>
            ((BgmLyricsSheet)d).Scroll.ScrollToVerticalOffset((double)e.NewValue)));

    private sealed record Row(Button Button, TextBlock Text, TextBlock Extra, AudioLyricLine Line, List<Run> Words);
    private readonly List<Row> rows = [];
    private int active = -1;
    private int delayMs;
    private long manualUntil;
    private TimeSpan position;
    private bool bilingual = true;
    private AudioTrack? track;
    private AudioPreferences? preferences;
    internal event Action<AudioTrack, TimeSpan>? SeekRequested;
    internal event Action? OffsetChanged;

    /// <summary>初始化歌词页与手动滚动保护。</summary>
    public BgmLyricsSheet()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) StopScroll();
            else Align();
        };
        Scroll.SizeChanged += (_, _) => Align();
    }

    private static Brush Frozen(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    /// <summary>切换曲目时一次性建立歌词行，保留无歌词时的小册子。</summary>
    internal void ShowTrack(AudioAlbum album, AudioTrack? current, AudioPreferences? prefs)
    {
        StopScroll();
        Scroll.ScrollToTop();
        manualUntil = 0;
        active = -1;
        track = current;
        preferences = prefs;
        delayMs = Math.Clamp(prefs?.LyricOffsetsMs.GetValueOrDefault(current?.FilePath ?? "") ?? 0, -60000, 60000);
        OffsetLabel.Text = $"{delayMs / 1000d:+0.0;-0.0;0.0} s";
        rows.Clear();
        Lines.Children.Clear();
        foreach (var line in current?.Lyrics ?? [])
        {
            var text = new TextBlock { FontSize = 17, TextWrapping = TextWrapping.Wrap, Foreground = Inactive };
            var words = new List<Run>();
            if (line.Cues.Count == 0) text.Text = line.Primary;
            else
            {
                text.Inlines.Add(new Run(line.Primary[..line.Cues[0].Start]));
                for (int i = 0; i < line.Cues.Count; i++)
                {
                    int end = i + 1 < line.Cues.Count ? line.Cues[i + 1].Start : line.Primary.Length;
                    var word = new Run(line.Primary[line.Cues[i].Start..end]);
                    words.Add(word);
                    text.Inlines.Add(word);
                }
            }
            var extra = new TextBlock
            {
                Text = $"{line.Secondary}\n{line.Translation}".Trim(),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Inactive,
                Margin = new Thickness(0, 4, 0, 0),
            };
            var button = new Button { HorizontalContentAlignment = HorizontalAlignment.Stretch, Background = Brushes.Transparent };
            button.SetResourceReference(StyleProperty, "BareButton");
            AutomationProperties.SetName(button, line.Primary);
            AutomationProperties.SetAutomationId(button, "BgmLyricLine");
            button.Content = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Child = new StackPanel { Children = { text, extra } },
            };
            button.Click += (_, _) =>
            {
                manualUntil = 0;
                SeekRequested?.Invoke(current!, line.Time + TimeSpan.FromMilliseconds(delayMs));
            };
            rows.Add(new(button, text, extra, line, words));
            Lines.Children.Add(button);
        }
        Lines.Children.Add(new TextBlock
        {
            Text = (rows.Count == 0 ? "暂无同步歌词\n\n" : "") + $"{album.CatalogNumber} · LINER NOTES\n{album.LinerNotes}",
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 23,
            Margin = new Thickness(14, 26, 12, 0),
            Foreground = Inactive,
        });
        SetBilingual(bilingual);
    }

    /// <summary>仅切换罗马音与译文，不重建逐字行。</summary>
    internal void SetBilingual(bool enabled)
    {
        bilingual = enabled;
        foreach (var row in rows)
        {
            row.Extra.Visibility = enabled && row.Extra.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        Align();
    }

    /// <summary>以二分查找定位播放行，只刷新新旧行以及可见逐字进度。</summary>
    internal void Update(TimeSpan playback)
    {
        position = playback;
        var now = playback - TimeSpan.FromMilliseconds(delayMs);
        int low = 0;
        int high = rows.Count;
        while (low < high)
        {
            int mid = (low + high) / 2;
            if (rows[mid].Line.Time <= now) low = mid + 1;
            else high = mid;
        }
        if (active != low - 1)
        {
            if (active >= 0) Paint(rows[active], false);
            active = low - 1;
            if (active >= 0) Paint(rows[active], true);
            Align();
        }
        if (manualUntil != 0 && Environment.TickCount64 >= manualUntil)
        {
            manualUntil = 0;
            Align();
        }
        if (active < 0) return;
        var row = rows[active];
        for (int i = 0; i < row.Words.Count; i++)
        {
            row.Words[i].Foreground = now >= row.Line.Cues[i].Time + row.Line.RepeatShift ? Sung : Brushes.White;
        }
    }

    private static void Paint(Row row, bool selected)
    {
        ((Border)row.Button.Content).Background = selected ? Active : Brushes.Transparent;
        row.Text.Foreground = selected ? Brushes.White : Inactive;
        row.Text.FontWeight = selected ? FontWeights.Bold : FontWeights.Normal;
        row.Extra.Foreground = selected ? Brushes.White : Inactive;
        if (!selected)
        {
            foreach (var word in row.Words) word.ClearValue(TextElement.ForegroundProperty);
        }
    }

    private void StopScroll()
    {
        SetValue(OffsetProperty, Scroll.VerticalOffset);
        BeginAnimation(OffsetProperty, null);
    }

    private void ManualScroll(object sender, RoutedEventArgs e)
    {
        StopScroll();
        manualUntil = Environment.TickCount64 + 3000;
    }

    private void Align()
    {
        if (!IsVisible || manualUntil != 0 || active < 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible || manualUntil != 0 || active < 0) return;
            double y = rows[active].Button.TranslatePoint(new Point(), Lines).Y + Lines.Margin.Top;
            double target = Math.Clamp(y - Scroll.ViewportHeight * 0.36, 0, Scroll.ScrollableHeight);
            BeginAnimation(OffsetProperty, new DoubleAnimation(Scroll.VerticalOffset, target, TimeSpan.FromMilliseconds(300))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            });
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void LocateClick(object sender, RoutedEventArgs e)
    {
        manualUntil = 0;
        Align();
    }

    private void EarlierClick(object sender, RoutedEventArgs e) => ChangeDelay(-500);
    private void LaterClick(object sender, RoutedEventArgs e) => ChangeDelay(500);

    private void ChangeDelay(int delta)
    {
        if (track is null || preferences is null) return;
        delayMs = Math.Clamp(delayMs + delta, -60000, 60000);
        preferences.LyricOffsetsMs[track.FilePath] = delayMs;
        OffsetLabel.Text = $"{delayMs / 1000d:+0.0;-0.0;0.0} s";
        Update(position);
        OffsetChanged?.Invoke();
    }
}
