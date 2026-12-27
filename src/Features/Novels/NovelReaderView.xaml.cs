using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PrismShelf.Features.Reading;

namespace PrismShelf.Features.Novels;

/// <summary>向辅助技术提供可见的正文和插画控件。</summary>
public sealed class NovelReaderItems : ItemsControl
{
    // ItemsControl 默认生成数据项代理。读屏应跟随实际视口，读取 TextBlock 的文字以及插画操作。
    protected override AutomationPeer OnCreateAutomationPeer() => new ReaderItemsPeer(this);

    private sealed class ReaderItemsPeer(NovelReaderItems owner) : FrameworkElementAutomationPeer(owner)
    {
        public override object? GetPattern(PatternInterface patternInterface)
        {
            if (patternInterface == PatternInterface.Scroll && owner.Template?.FindName("ReadingScroll", owner) is ScrollViewer scroll)
            {
                return CreatePeerForElement(scroll)?.GetPattern(patternInterface);
            }
            return base.GetPattern(patternInterface);
        }
    }
}

/// <summary>阅读样式、目录默认显示方式与独立于艺术室的三套统一纸感外观（paper / sage / night）。</summary>
internal sealed record NovelReaderSettings(double FontSize = 18, double LineHeight = 34, bool FocusMode = false, bool NightMode = false, string? PaperTheme = null);

/// <summary>零基章节索引及章内滚动比例。</summary>
internal sealed record NovelReadingPosition(int Chapter, double ScrollFraction, int? AnchorRow = null, double RowFraction = 0);

/// <summary>在艺术室内读取本地 EPUB，由宿主保存位置和阅读偏好。</summary>
public partial class NovelReaderView : UserControl
{
    public static readonly DependencyProperty ReaderFontSizeProperty = DependencyProperty.Register(
        nameof(ReaderFontSize), typeof(double), typeof(NovelReaderView), new PropertyMetadata(19.0));

    public static readonly DependencyProperty ReaderLineHeightProperty = DependencyProperty.Register(
        nameof(ReaderLineHeight), typeof(double), typeof(NovelReaderView), new PropertyMetadata(32.0));

    /// <summary>当前正文的字体大小。</summary>
    public double ReaderFontSize => (double)GetValue(ReaderFontSizeProperty);

    /// <summary>当前正文的行高。</summary>
    public double ReaderLineHeight => (double)GetValue(ReaderLineHeightProperty);

    private readonly NovelShelfEntry entry;
    private readonly Func<NovelReadingPosition, bool> saveProgress;
    private readonly Func<NovelReaderSettings, bool> saveSettings;
    private readonly Action back;
    private readonly DispatcherTimer progressTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private NovelReadingPosition? resume;
    private bool ready;
    private bool focusMode;
    private string paperTheme = "paper";
    private int displayedChapter = -1;
    private double displayedFraction;
    private int? anchorRow;
    private double rowFraction;
    private VirtualizingStackPanel? rowsPanel;
    private IInputElement? zoomReturnFocus;
    private CancellationTokenSource? loadWork;
    private CancellationTokenSource? chapterWork;
    private EpubBook? book;
    private EpubReaderChapter? displayedRows;
    private ScrollViewer? readingScroll;
    private static readonly SemaphoreSlim imageSlots = new(2);
    private readonly Dictionary<Image, CancellationTokenSource> imageLoads = new();

    /// <summary>创建阅读页，通过保存回调提交最后成功显示的章节及用户偏好。</summary>
    internal NovelReaderView(NovelShelfEntry entry, NovelReadingPosition initialPosition,
        Func<NovelReadingPosition, bool> saveProgress, NovelReaderSettings settings,
        Func<NovelReaderSettings, bool> saveSettings, Action back)
    {
        this.entry = entry;
        resume = initialPosition;
        this.saveProgress = saveProgress;
        this.saveSettings = saveSettings;
        this.back = back;
        InitializeComponent();
        progressTimer.Tick += (_, _) => FlushProgress();
        BookTitle.Text = entry.Title;
        BookMeta.Text = entry.Meta;
        FontSizeSlider.Value = Clamp(settings.FontSize, 15, 24, 18);
        LineSpacingSlider.Value = Clamp(settings.LineHeight, 28, 46, 34);
        paperTheme = settings.PaperTheme is "paper" or "sage" or "night"
            ? settings.PaperTheme
            : (settings.NightMode ? "night" : "paper");
        ApplyReaderTheme();
        ApplyTypography();
        ApplyFocusMode(settings.FocusMode);
        ready = true;
    }

    private async void ReaderLoaded(object sender, RoutedEventArgs e)
    {
        if (loadWork is not null)
        {
            return;
        }
        loadWork = new CancellationTokenSource();
        CancellationToken token = loadWork.Token;
        ReadingStatus.Text = "正在打开 EPUB…";
        ReadingBody.ApplyTemplate();
        readingScroll = (ScrollViewer)ReadingBody.Template.FindName("ReadingScroll", ReadingBody);
        readingScroll.Focus();
        try
        {
            var file = new ShelfFile(entry.File, Path.GetFileNameWithoutExtension(entry.File));
            var opened = await Task.Run(() => EpubBook.OpenForReader(file, token), token);
            token.ThrowIfCancellationRequested();
            book = opened;
            BookTitle.Text = opened.Title;
            RunningBook.Text = $"{opened.Title} · {(opened.Author.Length == 0 ? "佚名" : opened.Author)}";
            BookMeta.Text = $"{(opened.Author.Length == 0 ? "佚名" : opened.Author)} · {opened.Chapters.Count} 章";
            ChapterTotal.Text = $"{opened.Chapters.Count} 章";
            Chapters.ItemsSource = opened.Chapters;
            Chapters.SelectedIndex = Math.Clamp(resume?.Chapter ?? 0, 0, opened.Chapters.Count - 1);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
            {
                ReadingStatus.Text = "无法打开此书。" + ex.Message;
            }
        }
    }

    private async void ChapterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (book is not { } opened || Chapters.SelectedIndex is not (>= 0 and var index))
        {
            return;
        }
        FlushProgress();
        displayedChapter = -1;
        var saved = resume?.Chapter == index ? resume : null;
        double fraction = Clamp(saved?.ScrollFraction ?? 0, 0, 1, 0);
        anchorRow = null;
        rowFraction = 0;
        resume = null;
        Cancel(ref chapterWork);
        chapterWork = new CancellationTokenSource();
        CancellationToken token = chapterWork.Token;
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < opened.Chapters.Count;
        Chapters.ScrollIntoView(Chapters.SelectedItem);
        ProgressHint.Text = "";
        ChapterPercent.Text = "";
        ChapterCount.Text = $"第 {index + 1} / {opened.Chapters.Count} 章";
        ChapterTitle.Text = opened.Chapters[index].Title;
        RunningChapter.Text = opened.Chapters[index].Title;
        ClearRows();
        ReadingStatus.Text = "正在载入章节…";
        var scroll = readingScroll!;
        scroll.ScrollToTop();
        if (ImageOverlay.Visibility == Visibility.Visible)
        {
            CloseZoom();
        }
        try
        {
            void Preview(EpubReaderChapter preview)
            {
                // 恢复非首屏进度时直接定位完整索引，避免短暂显示章首。
                if (fraction == 0)
                {
                    Dispatcher.Invoke(() => ShowRows(preview), DispatcherPriority.Background, token);
                }
            }
            var chapter = await Task.Run(() => opened.ReadReaderChapter(index, token, Preview), token);
            if (token.IsCancellationRequested)
            {
                chapter.Dispose();
                return;
            }
            double previewOffset = scroll.VerticalOffset;
            ShowRows(chapter);
            await Dispatcher.InvokeAsync(() =>
            {
                rowsPanel = FindRowsPanel(ReadingBody);
                if (saved?.AnchorRow is int row && rowsPanel != null && row >= 0 && row < chapter.Rows.Count)
                {
                    rowsPanel.BringIndexIntoViewPublic(row);
                    if (row == chapter.Rows.Count - 1)
                    {
                        scroll.ScrollToEnd();
                    }
                    else if (ReadingBody.ItemContainerGenerator.ContainerFromIndex(row) is FrameworkElement element)
                    {
                        double y = element.TranslatePoint(new Point(), scroll).Y;
                        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + y + element.ActualHeight * Clamp(saved.RowFraction, 0, 1, 0));
                    }
                }
                else
                {
                    scroll.ScrollToVerticalOffset(fraction > 0 ? fraction * scroll.ScrollableHeight : previewOffset);
                }
            }, DispatcherPriority.Loaded, token);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background, token);
            token.ThrowIfCancellationRequested();
            displayedChapter = index;
            displayedFraction = CurrentFraction();
            UpdateChapterPercent();
            SavePosition();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
            {
                ClearRows();
                ReadingStatus.Text = "本章无法读取。" + ex.Message;
            }
        }
    }

    private void ClearRows()
    {
        ReadingBody.ItemsSource = null;
        displayedRows?.Dispose();
        displayedRows = null;
    }

    private void ShowRows(EpubReaderChapter chapter)
    {
        displayedRows?.Dispose();
        displayedRows = chapter;
        ChapterTitle.Text = chapter.Title;
        RunningChapter.Text = chapter.Title;
        ReadingBody.ItemsSource = chapter.Rows;
        ReadingStatus.Text = chapter.Rows.Count == 0 ? "本章没有可显示的正文或插画。" : "";
    }

    private void ReadingScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (displayedChapter < 0)
        {
            return;
        }
        displayedFraction = CurrentFraction();
        CaptureAnchor();
        UpdateChapterPercent();
        if (e.VerticalChange != 0 || e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
        {
            progressTimer.Stop();
            progressTimer.Start();
        }
    }

    private double CurrentFraction() => readingScroll switch
    {
        { ScrollableHeight: > 0 } scroll => Math.Clamp(scroll.VerticalOffset / scroll.ScrollableHeight, 0, 1),
        not null when displayedRows is { Rows.Count: > 0 } => 1.0,
        _ => 0,
    };

    private void UpdateChapterPercent()
    {
        ChapterPercent.Text = readingScroll is { ScrollableHeight: > 0 } ? $"章内 {displayedFraction:P0}" : "本章一屏可读";
        ChapterProgress.Value = displayedFraction;
    }

    private static VirtualizingStackPanel? FindRowsPanel(DependencyObject parent)
    {
        if (parent is VirtualizingStackPanel panel)
        {
            return panel;
        }
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            if (FindRowsPanel(System.Windows.Media.VisualTreeHelper.GetChild(parent, i)) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private void CaptureAnchor()
    {
        if (readingScroll is not { } scroll || rowsPanel is null || !IsLoaded)
        {
            return;
        }
        int? first = null;
        double offset = 0;
        foreach (FrameworkElement row in rowsPanel.Children)
        {
            int index = ReadingBody.ItemContainerGenerator.IndexFromContainer(row);
            double y = row.TranslatePoint(new Point(), scroll).Y;
            if (index < 0 || y >= scroll.ViewportHeight || y + row.ActualHeight <= 0)
            {
                continue;
            }
            if (index == ReadingBody.Items.Count - 1 && y + row.ActualHeight <= scroll.ViewportHeight + 2)
            {
                anchorRow = index;
                rowFraction = 0;
                return;
            }
            if (first == null || first > index)
            {
                first = index;
                offset = Math.Clamp(-y / Math.Max(1, row.ActualHeight), 0, 1);
            }
        }
        if (first != null)
        {
            anchorRow = first;
            rowFraction = offset;
        }
    }

    private void SavePosition()
    {
        CaptureAnchor();
        ProgressHint.Text = saveProgress(new(displayedChapter, displayedFraction, anchorRow, rowFraction))
            ? "已保存阅读进度"
            : "进度已暂存，未能写入本地设置。";
    }

    private void FlushProgress()
    {
        if (progressTimer.IsEnabled && displayedChapter >= 0)
        {
            progressTimer.Stop();
            SavePosition();
        }
    }

    private void ReaderUnloaded(object sender, RoutedEventArgs e)
    {
        FlushProgress();
        displayedChapter = -1;
        book = null;
        Cancel(ref loadWork);
        Cancel(ref chapterWork);
        Chapters.ItemsSource = null;
        ClearRows();
        ZoomedImage.Source = null;
        zoomReturnFocus = null;
    }

    private static void Cancel(ref CancellationTokenSource? work)
    {
        work?.Cancel();
        work?.Dispose();
        work = null;
    }

    private void ApplyTypography()
    {
        SetValue(ReaderFontSizeProperty, FontSizeSlider.Value);
        SetValue(ReaderLineHeightProperty, Math.Max(FontSizeSlider.Value * 1.55, LineSpacingSlider.Value));
        FontSizeLabel.Text = $"{ReaderFontSize:0} px";
        LineSpacingLabel.Text = $"{ReaderLineHeight:0} px";
    }

    private void ApplyFocusMode(bool enabled)
    {
        focusMode = enabled;
        ChapterPaneHost.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        ChapterColumn.Width = new GridLength(enabled ? 0 : 236);
        FocusButton.Content = enabled ? "退出专注" : "专注";
        FocusButton.Tag = enabled ? "active" : null;
        if (!enabled)
        {
            Chapters.ScrollIntoView(Chapters.SelectedItem);
        }
    }

    private void TypographyChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ready)
        {
            ApplyTypography();
            SaveSettings();
        }
    }

    private void SaveSettings()
    {
        SettingsStatus.Text = saveSettings(new(ReaderFontSize, LineSpacingSlider.Value, focusMode, paperTheme == "night", paperTheme))
            ? "" : "设置已暂存，未能写入磁盘。";
    }

    /// <summary>切换阅读器三套表里统一的纸感外观（素笺 / 松烟 / 星夜），外框、目录、纸页与底栏同步着色。</summary>
    private void ApplyReaderTheme()
    {
        (Color outer, Color chrome, Color paper, Color ink, Color muted, Color rule, Color accent, Color accentSoft, Color soft, Color thumb) = paperTheme switch
        {
            "sage" => (
                Color.FromRgb(0xDC, 0xE5, 0xDC), Color.FromRgb(0xE4, 0xEC, 0xE4), Color.FromRgb(0xEC, 0xF2, 0xEC),
                Color.FromRgb(0x1E, 0x2B, 0x23), Color.FromRgb(0x67, 0x7A, 0x6D), Color.FromRgb(0xCB, 0xD7, 0xCC),
                Color.FromRgb(0x2D, 0x6F, 0x57), Color.FromRgb(0xD5, 0xE5, 0xDC), Color.FromRgb(0xD8, 0xE3, 0xD9),
                Color.FromArgb(0x3A, 0x3D, 0x59, 0x48)),
            "night" => (
                Color.FromRgb(0x10, 0x14, 0x1E), Color.FromRgb(0x15, 0x1B, 0x28), Color.FromRgb(0x1A, 0x21, 0x30),
                Color.FromRgb(0xDD, 0xD8, 0xCE), Color.FromRgb(0x83, 0x8B, 0x9B), Color.FromRgb(0x27, 0x30, 0x44),
                Color.FromRgb(0x7A, 0xA7, 0xFF), Color.FromRgb(0x22, 0x2F, 0x48), Color.FromRgb(0x1E, 0x26, 0x38),
                Color.FromArgb(0x50, 0x83, 0x8B, 0x9B)),
            _ => (
                Color.FromRgb(0xEF, 0xEC, 0xE4), Color.FromRgb(0xF5, 0xF2, 0xEA), Color.FromRgb(0xFA, 0xF7, 0xF0),
                Color.FromRgb(0x26, 0x21, 0x1C), Color.FromRgb(0x85, 0x7A, 0x6D), Color.FromRgb(0xE2, 0xDB, 0xD0),
                Color.FromRgb(0x2F, 0x5C, 0xE0), Color.FromRgb(0xE7, 0xED, 0xFB), Color.FromRgb(0xEB, 0xE6, 0xDC),
                Color.FromArgb(0x33, 0x6B, 0x5E, 0x42)),
        };

        Resources["RdOuterBg"] = Frozen(outer);
        Resources["RdChromeBg"] = Frozen(chrome);
        Resources["PaperBg"] = Frozen(paper);
        Resources["PaperInk"] = Frozen(ink);
        Resources["PaperMuted"] = Frozen(muted);
        Resources["PaperRule"] = Frozen(rule);
        Resources["PaperBorder"] = Frozen(rule);
        Resources["RdAccent"] = Frozen(accent);
        Resources["RdAccentSoft"] = Frozen(accentSoft);
        Resources["PaperSoftBg"] = Frozen(soft);
        Resources["PaperScrollThumb"] = Frozen(thumb);

        PaperThemeBtn.Tag = paperTheme == "paper" ? "active" : null;
        SageThemeBtn.Tag = paperTheme == "sage" ? "active" : null;
        NightThemeBtn.Tag = paperTheme == "night" ? "active" : null;
        QuickPaperDot.Tag = paperTheme == "paper" ? "active" : null;
        QuickSageDot.Tag = paperTheme == "sage" ? "active" : null;
        QuickNightDot.Tag = paperTheme == "night" ? "active" : null;
    }

    private void ReaderThemeClick(object sender, RoutedEventArgs e)
    {
        paperTheme = ReferenceEquals(sender, NightThemeBtn) || ReferenceEquals(sender, QuickNightDot)
            ? "night"
            : ReferenceEquals(sender, SageThemeBtn) || ReferenceEquals(sender, QuickSageDot)
                ? "sage"
                : "paper";
        ApplyReaderTheme();
        SaveSettings();
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void FocusModeClick(object sender, RoutedEventArgs e)
    {
        ApplyFocusMode(!focusMode);
        SaveSettings();
    }

    private void IndexClick(object sender, RoutedEventArgs e)
    {
        if (focusMode)
        {
            ApplyFocusMode(false);
            SaveSettings();
        }
        Chapters.Focus();
        if (Chapters.ItemContainerGenerator.ContainerFromItem(Chapters.SelectedItem) is ListBoxItem row)
        {
            row.Focus();
        }
    }

    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        SettingsPanel.Visibility = SettingsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (SettingsPanel.Visibility == Visibility.Visible)
        {
            FontSizeSlider.Focus();
        }
    }

    private void IllustrationLoaded(object sender, RoutedEventArgs e) => LoadIllustration((Image)sender);

    private void IllustrationChanged(object sender, DependencyPropertyChangedEventArgs e) => LoadIllustration((Image)sender);

    private void IllustrationUnloaded(object sender, RoutedEventArgs e) => ReleaseIllustration((Image)sender);

    private void ReleaseIllustration(Image image)
    {
        if (imageLoads.Remove(image, out var work))
        {
            // 已进入原生解码的工作自行退出并释放令牌，之后不会写回被复用的容器。
            work.Cancel();
        }
        image.Source = null;
        image.Tag = null;
    }

    private async void LoadIllustration(Image image)
    {
        ReleaseIllustration(image);
        if (!image.IsLoaded || book is not { } opened || chapterWork is not { } chapter ||
            image.DataContext is not EpubReaderRow { HasImage: true } row)
        {
            return;
        }
        using var work = CancellationTokenSource.CreateLinkedTokenSource(chapter.Token);
        imageLoads[image] = work;
        var token = work.Token;
        image.Tag = "正在载入插画…";
        try
        {
            await imageSlots.WaitAsync(token);
            try
            {
                var bitmap = await Task.Run(() => opened.ReadReaderImage(row, token), token);
                token.ThrowIfCancellationRequested();
                image.Source = bitmap;
                image.Tag = null;
            }
            finally
            {
                imageSlots.Release();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested)
            {
                image.Tag = "插画未能载入";
            }
        }
        finally
        {
            if (imageLoads.GetValueOrDefault(image) == work)
            {
                imageLoads.Remove(image);
            }
        }
    }

    private void ZoomImageClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: BitmapSource image } button)
        {
            zoomReturnFocus = button;
            ZoomedImage.Source = image;
            ImageOverlay.Visibility = Visibility.Visible;
            CloseZoomButton.Focus();
        }
    }

    private void CloseZoom()
    {
        ImageOverlay.Visibility = Visibility.Collapsed;
        ZoomedImage.Source = null;
        zoomReturnFocus?.Focus();
        zoomReturnFocus = null;
    }

    /// <summary>若插画放大灯箱处于打开态则关闭并归还焦点。</summary>
    internal bool CloseZoomIfOpen()
    {
        if (ImageOverlay.Visibility == Visibility.Visible)
        {
            CloseZoom();
            return true;
        }
        return false;
    }

    /// <summary>按插画灯箱 → 设置面板 → 返回书架的顺序逐层处理 Esc。</summary>
    internal bool HandleEscape()
    {
        if (CloseZoomIfOpen())
        {
            return true;
        }
        if (SettingsPanel.Visibility == Visibility.Visible)
        {
            SettingsPanel.Visibility = Visibility.Collapsed;
            SettingsButton.Focus();
            return true;
        }
        back();
        return true;
    }

    private void ReaderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            HandleEscape();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.None && ImageOverlay.Visibility != Visibility.Visible &&
            SettingsPanel.Visibility != Visibility.Visible && e.Key is Key.Left or Key.Right)
        {
            TurnChapter(e.Key == Key.Left ? -1 : 1);
            e.Handled = true;
        }
    }

    private void TurnChapter(int delta)
    {
        int target = Chapters.SelectedIndex + delta;
        if (Chapters.SelectedIndex >= 0 && target >= 0 && target < Chapters.Items.Count)
        {
            Chapters.SelectedIndex = target;
        }
    }

    private static double Clamp(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    private void BackClick(object sender, RoutedEventArgs e) => back();
    private void PreviousClick(object sender, RoutedEventArgs e) => TurnChapter(-1);
    private void NextClick(object sender, RoutedEventArgs e) => TurnChapter(1);
    private void CloseZoomClick(object sender, RoutedEventArgs e) => CloseZoom();
    private void ZoomedImageMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
