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

/// <summary>阅读样式、目录默认显示方式与独立于艺术室的纸页 / 星夜外观。</summary>
internal sealed record NovelReaderSettings(double FontSize = 18, double LineHeight = 34, bool FocusMode = false, bool NightMode = false);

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
    private bool nightMode;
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
        nightMode = settings.NightMode;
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

    private double CurrentFraction() => readingScroll is { ScrollableHeight: > 0 } scroll
        ? Math.Clamp(scroll.VerticalOffset / scroll.ScrollableHeight, 0, 1)
        : 0;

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
        ChapterColumn.Width = new GridLength(enabled ? 0 : 256);
        FocusButton.Content = enabled ? "退出专注" : "专注模式";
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
        SettingsStatus.Text = saveSettings(new(ReaderFontSize, LineSpacingSlider.Value, focusMode, nightMode))
            ? "" : "设置已暂存，未能写入磁盘。";
    }

    /// <summary>切换阅读器独立外观：晴空纸页与星夜深读只改纸页配色，不影响艺术室全局主题。</summary>
    private void ApplyReaderTheme()
    {
        Resources["PaperBg"] = Frozen(nightMode ? Color.FromRgb(0x14, 0x1A, 0x29) : Color.FromRgb(0xF9, 0xF4, 0xE8));
        Resources["PaperInk"] = Frozen(nightMode ? Color.FromRgb(0xE8, 0xE2, 0xD7) : Color.FromRgb(0x2A, 0x24, 0x1E));
        Resources["PaperMuted"] = Frozen(nightMode ? Color.FromRgb(0x94, 0xA0, 0xB8) : Color.FromRgb(0x85, 0x79, 0x66));
        Resources["PaperRule"] = Frozen(nightMode ? Color.FromRgb(0x28, 0x34, 0x4E) : Color.FromRgb(0xDD, 0xD2, 0xBE));
        Resources["PaperBorder"] = Frozen(nightMode ? Color.FromRgb(0xC8, 0xD8, 0xFA) : Color.FromRgb(0x14, 0x19, 0x26));
        Resources["PaperShadow"] = Frozen(nightMode ? Color.FromRgb(0x25, 0x37, 0x5F) : Color.FromRgb(0x14, 0x19, 0x26));
        Resources["PaperSoftBg"] = Frozen(nightMode ? Color.FromRgb(0x1B, 0x24, 0x3D) : Color.FromRgb(0xEF, 0xE9, 0xDC));
        Resources["PaperScrollThumb"] = Frozen(nightMode ? Color.FromArgb(0x66, 0x8D, 0xA0, 0xC7) : Color.FromArgb(0x2E, 0x6B, 0x5E, 0x42));
        PaperThemeBtn.Tag = nightMode ? null : "active";
        NightThemeBtn.Tag = nightMode ? "active" : null;
    }

    private void ReaderThemeClick(object sender, RoutedEventArgs e)
    {
        nightMode = ReferenceEquals(sender, NightThemeBtn);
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

    private void ReaderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (ImageOverlay.Visibility == Visibility.Visible)
            {
                CloseZoom();
            }
            else if (SettingsPanel.Visibility == Visibility.Visible)
            {
                SettingsPanel.Visibility = Visibility.Collapsed;
                SettingsButton.Focus();
            }
            else
            {
                back();
            }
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
