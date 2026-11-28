using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PrismShelf;

public partial class Viewer : UserControl
{
    private static readonly char[] TagSeparators = [',', '，', ';', '；', '\r', '\n'];
    private static readonly StringComparer TagComparer = StringComparer.OrdinalIgnoreCase;

    private readonly Photo[] photos;
    private readonly Preferences preferences;
    private readonly Action<Photo> toggle;
    private readonly Func<Photo, string[], bool> saveTags;
    private readonly ObservableCollection<string> draft = new();
    private string[] saved = [], vocabulary = [];
    private double zoom = 1;
    private int index;
    private bool actual, fullScreen, updating, saveFailed, exited;
    private bool infoOpen, previousInfo;
    private bool pendingExit;
    private int? pendingIndex;
    private Point? dragOrigin;
    private Vector dragOffset;
    private CancellationTokenSource? loading;
    private Photo Current => photos[index];

    public event Action<Photo>? ExitRequested;
    public event Action<bool>? FullscreenChanged;

    public Viewer(Photo[] items, int start, Preferences prefs, Action<Photo> toggleStar, Func<Photo, string[], bool> setTags)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (start < 0 || start >= items.Length) throw new ArgumentOutOfRangeException(nameof(start));
        photos = items;
        index = start;
        preferences = prefs;
        toggle = toggleStar;
        saveTags = setTags;
        InitializeComponent();
        TagChips.ItemsSource = draft;
        if (Theme.IsYozakura)
        {
            infoOpen = true;
            ApplyYozakuraStyle();
        }
        ShowCurrent();
        Loaded += (_, _) =>
        {
            if (exited) return;
            UpdateLayoutForSize();
            Pan.Focus();
            FadeIn(Lightbox, 0.85, 140);
            ShowImage();
        };
        Unloaded += (_, _) =>
        {
            loading?.Cancel();
            EndDrag();
            Picture.Source = null;
        };
    }

    private static void FadeIn(UIElement element, double from, int milliseconds)
    {
        element.BeginAnimation(OpacityProperty, null);
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        element.BeginAnimation(OpacityProperty, new DoubleAnimation(from, 1, TimeSpan.FromMilliseconds(milliseconds))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void ApplyYozakuraStyle()
    {
        TopRightPill.Background = Brushes.Transparent;
        TopRightPill.BorderThickness = new Thickness(0);
        TopSep1.Visibility = TopSep2.Visibility = Visibility.Collapsed;

        BottomPill.Background = Brushes.Transparent;
        BottomPill.BorderThickness = new Thickness(0);
        BottomPill.CornerRadius = new CornerRadius(0);
        BottomPillShadow.Opacity = 0;
        YozakuraGoldLeft.Visibility = YozakuraGoldRight.Visibility = Visibility.Visible;
        Position.SetResourceReference(TextBlock.FontFamilyProperty, "LatinFont");
        Position.FontSize = 15;
        Position.FontWeight = FontWeights.Normal;

        InfoPanel.Background = Brushes.Transparent;
        InfoPanel.SetResourceReference(Border.BorderBrushProperty, "GoldLine");
        InfoPanel.BorderThickness = new Thickness(1, 0, 0, 0);
        InfoPanel.CornerRadius = new CornerRadius(0);
        InfoPanelShadow.Opacity = 0;

        PromptBox.CornerRadius = new CornerRadius(0);
        PromptBox.BorderThickness = new Thickness(0, 1, 0, 1);
        PromptBox.Padding = new Thickness(0, 10, 0, 10);
        PromptBox.SetResourceReference(Border.BorderBrushProperty, "GoldSoft");

        SaveTagsButton.BorderThickness = new Thickness(0);
        LocateButton.BorderThickness = new Thickness(0);
        LocateButton.Padding = new Thickness(0, 5, 0, 5);

        // Flat editorial underline style for TagInput in Yozakura
        var inputTemplate = new ControlTemplate(typeof(TextBox));
        var lineFactory = new FrameworkElementFactory(typeof(Border));
        lineFactory.SetResourceReference(Border.BorderBrushProperty, "GoldLine");
        lineFactory.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
        lineFactory.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var hostFactory = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        hostFactory.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 5, 2, 5));
        hostFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        lineFactory.AppendChild(hostFactory);
        inputTemplate.VisualTree = lineFactory;
        TagInput.Template = inputTemplate;

        // Editorial text-only chip style (0px radius, subtle gold bottom border)
        var chipStyle = new Style(typeof(Button), (Style)FindResource("GlassButton"));
        chipStyle.Setters.Add(new Setter(BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        chipStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(4, 3, 4, 3)));
        chipStyle.Setters.Add(new Setter(MarginProperty, new Thickness(0, 0, 10, 6)));
        var chipTemplate = new ControlTemplate(typeof(Button));
        var chipBorder = new FrameworkElementFactory(typeof(Border));
        chipBorder.SetResourceReference(Border.BorderBrushProperty, "GoldSoft");
        chipBorder.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
        chipBorder.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var chipContent = new FrameworkElementFactory(typeof(ContentPresenter));
        chipContent.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 3, 2, 3));
        chipBorder.AppendChild(chipContent);
        chipTemplate.VisualTree = chipBorder;
        chipStyle.Setters.Add(new Setter(TemplateProperty, chipTemplate));
        Resources["TagButton"] = chipStyle;

        StandardInfoHeader.Visibility = Visibility.Collapsed;
        YozakuraColophonHeader.Visibility = Visibility.Visible;
        YozakuraTitleRule.Visibility = Visibility.Visible;
        YozakuraColophonSealRow.Visibility = Visibility.Visible;

        PhotoTitle.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        PhotoTitle.FontSize = 22;
        PhotoTitle.FontWeight = FontWeights.Normal;
        BackButton.Content = "返回";
        InfoButton.Content = "收起信息";
        Resources[typeof(ScrollBar)] = FindResource("EditorialScrollBar");
    }

    private void ShowCurrent()
    {
        var p = Current;
        actual = false;
        zoom = 1;
        Position.Text = Theme.IsYozakura ? $"{index + 1:000} / {photos.Length:000}" : $"{index + 1}  /  {photos.Length}";
        Prev.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < photos.Length;
        UpdateStar();

        var cleanTitle = Theme.IsYozakura ? YozakuraEditorial.CleanTitle(p, index + 1) : p.Title.ReplaceLineEndings(" ");
        if (Theme.IsYozakura && cleanTitle.Length == 0) cleanTitle = "无题";
        YozakuraPlateNum.Text = $"{index + 1:000}";
        PhotoTitle.Text = cleanTitle;
        StageTitle.Text = cleanTitle;
        var modelPart = string.IsNullOrWhiteSpace(p.Model) ? "" : $"{p.Model}  ·  ";
        StageMeta.Text = $"{modelPart}{p.Pixels}  ·  {p.Format}";

        FormatLabel.Text = p.Format;
        Meta.Text = $"{p.Pixels}   ·   {p.Bytes / 1048576d:0.##} MB";
        ModelLabel.Text = string.IsNullOrWhiteSpace(p.Model) ? "未记录" : p.Model;
        DateLabel.Text = p.Added.ToString("yyyy.MM.dd");
        DateLabel.ToolTip = p.Added.ToString("yyyy.MM.dd HH:mm");
        FileLabel.Text = Theme.IsYozakura ? $"{p.Format} 文件" : Path.GetFileName(p.FilePath);
        FileLabel.ToolTip = p.FilePath;
        FolderError.Visibility = Visibility.Collapsed;
        RebuildVocabulary();
        ResetDraft(preferences.GetTags(p.Id), "");

        bool hasPrompt = !string.IsNullOrWhiteSpace(p.Prompt);
        Prompt.Text = hasPrompt ? p.Prompt : "此作品未记录提示词";
        PromptPreview.Text = string.Join(" ", Prompt.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(60));
        PromptToggle.IsEnabled = CopyButton.IsEnabled = hasPrompt;
        if (!hasPrompt) PromptToggle.IsChecked = false;
        CopyButton.Content = "复制";
        InfoScroll.ScrollToTop();
        if (IsLoaded) ShowImage();
    }

    private async void ShowImage()
    {
        EndDrag();
        loading?.Cancel();
        var cts = loading = new();
        var p = Current;
        bool showActual = actual;
        Picture.Source = null;
        Picture.BeginAnimation(OpacityProperty, null);
        Loading.Visibility = Visibility.Visible;
        Loading.Text = "正在载入图片…";
        Pan.VerticalScrollBarVisibility = Pan.HorizontalScrollBarVisibility = showActual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        Picture.Width = Picture.Height = double.NaN;
        Picture.Cursor = showActual ? Cursors.Hand : Cursors.Arrow;
        ZoomButton.Content = showActual && Math.Abs(zoom - 1) < .001 ? "适应窗口" : "原始大小";
        ZoomLevel.Text = showActual ? $"{zoom:P0}" : "适应";
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            int edge = showActual ? 0 : Math.Max(1600, (int)Math.Ceiling(Math.Max(ActualWidth * dpi.DpiScaleX, ActualHeight * dpi.DpiScaleY)));
            var bitmap = await Pictures.Read(p, edge, false, cts.Token);
            if (cts.IsCancellationRequested) return;
            if (showActual)
            {
                dpi = VisualTreeHelper.GetDpi(this);
                Picture.Width = bitmap.PixelWidth * zoom / dpi.DpiScaleX;
                Picture.Height = bitmap.PixelHeight * zoom / dpi.DpiScaleY;
            }
            Picture.Source = bitmap;
            Loading.Visibility = Visibility.Collapsed;
            Pan.ScrollToHome();
            FadeIn(Picture, 0.65, 165);
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            if (!cts.IsCancellationRequested) Loading.Text = "无法解码图片，可在文件夹中查看原文件。";
        }
        finally
        {
            if (loading == cts) loading = null;
            cts.Dispose();
        }
    }

    private static string[] ParseTags(string text) => text.Split(TagSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private void RebuildVocabulary()
    {
        vocabulary = preferences.Tags.Values.SelectMany(tags => tags ?? [])
            .Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim())
            .Distinct(TagComparer).OrderBy(tag => tag, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private void RefreshSuggestions()
    {
        string text = TagInput.Text;
        string query = text[(text.LastIndexOfAny(TagSeparators) + 1)..].Trim();
        var used = draft.Concat(ParseTags(text)).ToHashSet(TagComparer);
        var matches = vocabulary.Where(tag => !used.Contains(tag) && tag.Contains(query, StringComparison.OrdinalIgnoreCase)).Take(6).ToArray();
        TagSuggestions.ItemsSource = matches;
        SuggestionArea.Visibility = matches.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ResetDraft(IEnumerable<string> tags, string status)
    {
        saved = tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct(TagComparer).ToArray();
        updating = true;
        draft.Clear();
        foreach (var tag in saved) draft.Add(tag);
        TagInput.Clear();
        updating = false;
        saveFailed = false;
        SaveFailure.Visibility = Visibility.Collapsed;
        SaveTagsButton.Visibility = Visibility.Visible;
        TagState.Text = status;
        RefreshSuggestions();
    }

    private void TagChanged(object sender, TextChangedEventArgs e)
    {
        if (!updating && IsInitialized) DraftChanged();
    }

    private void DraftChanged()
    {
        bool changed = !draft.SequenceEqual(saved, TagComparer) || TagInput.Text.Trim().Length != 0;
        if (!changed)
        {
            saveFailed = pendingExit = false;
            pendingIndex = null;
            SaveFailure.Visibility = Visibility.Collapsed;
            SaveTagsButton.Visibility = Visibility.Visible;
        }
        TagState.Text = saveFailed ? "保存失败" : changed ? "待保存" : "";
        RefreshSuggestions();
    }

    private void RemoveTag(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        TagInput.Focus();
        draft.Remove(tag);
        DraftChanged();
    }

    private void AddSuggestion(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        string text = TagInput.Text;
        int lastSeparator = text.LastIndexOfAny(TagSeparators);
        foreach (var newTag in ParseTags(text[..(lastSeparator + 1)]).Append(tag))
            if (!draft.Contains(newTag, TagComparer)) draft.Add(newTag);
        updating = true;
        TagInput.Clear();
        updating = false;
        DraftChanged();
        TagInput.Focus();
    }

    private bool Commit(bool explicitRetry = false)
    {
        if (saveFailed && !explicitRetry)
        {
            RevealFailure();
            return false;
        }
        var tags = draft.Concat(ParseTags(TagInput.Text)).Distinct(TagComparer).ToArray();
        if (!tags.SequenceEqual(saved, TagComparer))
        {
            bool success;
            try { success = saveTags(Current, tags); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { success = false; }
            if (!success)
            {
                saveFailed = true;
                TagState.Text = "保存失败";
                SaveTagsButton.Visibility = Visibility.Collapsed;
                SaveFailure.Visibility = Visibility.Visible;
                RevealFailure();
                return false;
            }
            RebuildVocabulary();
        }
        ResetDraft(tags, "已保存");
        return true;
    }

    private void RevealFailure()
    {
        SetInfo(true);
        SaveFailure.BringIntoView();
        RetrySave.Focus();
    }

    private void SaveClick(object sender, RoutedEventArgs e) => SaveExplicitly();
    private void RetryClick(object sender, RoutedEventArgs e) => SaveExplicitly();

    private void SaveExplicitly()
    {
        if (!Commit(explicitRetry: true)) return;
        if (pendingExit) FinishExit();
        else if (pendingIndex is int next) GoTo(next);
        else TagInput.Focus();
    }

    private void DiscardClick(object sender, RoutedEventArgs e) => FinishExit();

    public bool RequestExit()
    {
        if (exited) return true;
        pendingExit = true;
        pendingIndex = null;
        if (!Commit()) return false;
        FinishExit();
        return true;
    }

    private void FinishExit()
    {
        if (exited) return;
        exited = true;
        loading?.Cancel();
        EndDrag();
        if (fullScreen) SetFullscreen(false);
        ExitRequested?.Invoke(Current);
    }

    private void Step(int delta)
    {
        int next = Math.Clamp(index + delta, 0, photos.Length - 1);
        if (next == index || exited) return;
        pendingExit = false;
        pendingIndex = next;
        if (Commit()) GoTo(next);
    }

    private void GoTo(int next)
    {
        pendingIndex = null;
        index = next;
        ShowCurrent();
        Pan.Focus();
    }

    private void PrevClick(object sender, RoutedEventArgs e) => Step(-1);
    private void NextClick(object sender, RoutedEventArgs e) => Step(1);
    private void BackClick(object sender, RoutedEventArgs e) => RequestExit();

    private void UpdateStar()
    {
        bool starred = preferences.Favorites.Contains(Current.Id);
        if (Theme.IsYozakura)
        {
            Star.Content = starred ? "已钤印" : "钤印";
            YozakuraViewerSeal.Stamped = starred;
        }
        else
        {
            Star.Content = starred ? "已星标" : "星标";
        }
        if (starred) Star.SetResourceReference(ForegroundProperty, "Blush");
        else Star.ClearValue(ForegroundProperty);
    }

    private void StarClick(object sender, RoutedEventArgs e)
    {
        toggle(Current);
        UpdateStar();
    }

    private void BodySizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutForSize();

    private void UpdateLayoutForSize()
    {
        bool stacked = Body.ActualWidth < 820;
        bool immersive = fullScreen && !infoOpen;
        InfoPanel.Visibility = infoOpen ? Visibility.Visible : Visibility.Collapsed;
        ToolbarShade.Visibility = immersive ? Visibility.Visible : Visibility.Collapsed;
        StageCaption.Visibility = !Theme.IsYozakura && !infoOpen && Body.ActualWidth >= 960 ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(Body, immersive ? 0 : 1);
        Grid.SetRowSpan(Body, immersive ? 2 : 1);
        Grid.SetRowSpan(ImageStage, immersive ? 2 : 1);
        ImageStage.Margin = immersive ? new Thickness(0) : new Thickness(24, 6, 24, 0);

        Grid.SetRow(InfoPanel, stacked ? 1 : 0);
        Grid.SetColumn(InfoPanel, stacked ? 0 : 1);
        InfoPanel.VerticalAlignment = stacked ? VerticalAlignment.Stretch : VerticalAlignment.Stretch;
        InfoPanel.Margin = Theme.IsYozakura
            ? (stacked ? new Thickness(16, 0, 16, 12) : new Thickness(0, 6, 0, 16))
            : (stacked ? new Thickness(16, 0, 16, 16) : new Thickness(0, 6, 20, 16));
        InfoColumn.Width = new GridLength(infoOpen && !stacked ? (Theme.IsYozakura ? 304 : Math.Clamp(Body.ActualWidth * 0.27, 304, 368)) : 0);
        InfoRow.Height = new GridLength(infoOpen && stacked ? Math.Min(320, Body.ActualHeight * 0.40) : 0);
    }

    private void SetInfo(bool state)
    {
        if (!state && InfoPanel.IsKeyboardFocusWithin) InfoButton.Focus();
        infoOpen = state;
        InfoButton.Content = state ? "收起信息" : "作品信息";
        UpdateLayoutForSize();
        if (state) FadeIn(InfoPanel, .65, 170);
    }

    private void InfoClick(object sender, RoutedEventArgs e) => SetInfo(!infoOpen);
    private void ZoomClick(object sender, RoutedEventArgs e) => ToggleZoom();

    private void ToggleZoom()
    {
        actual = !actual || Math.Abs(zoom - 1) > .001;
        zoom = 1;
        ShowImage();
        Pan.Focus();
    }

    private void ZoomUp(object sender, RoutedEventArgs e) => StepZoom(true);
    private void ZoomDown(object sender, RoutedEventArgs e) => StepZoom(false);

    private void StepZoom(bool up)
    {
        double current = actual
            ? zoom
            : Math.Min(
                Pan.ActualWidth * VisualTreeHelper.GetDpi(this).DpiScaleX / Math.Max(1, Current.Width),
                Pan.ActualHeight * VisualTreeHelper.GetDpi(this).DpiScaleY / Math.Max(1, Current.Height));
        double[] scales = [.1, .2, .33, .5, .67, .8, 1, 1.25, 1.5, 2, 3, 4];
        zoom = up ? scales.FirstOrDefault(n => n > current + .001, 4) : scales.LastOrDefault(n => n < current - .001, .1);
        actual = true;
        ShowImage();
        Pan.Focus();
    }

    private void PictureDown(object sender, MouseButtonEventArgs e)
    {
        Pan.Focus();
        if (e.ClickCount == 2) ToggleZoom();
        else if (actual && (Pan.ScrollableWidth > 0 || Pan.ScrollableHeight > 0) && Picture.CaptureMouse())
        {
            dragOrigin = e.GetPosition(Pan);
            dragOffset = new Vector(Pan.HorizontalOffset, Pan.VerticalOffset);
            Picture.Cursor = Cursors.ScrollAll;
        }
        e.Handled = true;
    }

    private void PictureMove(object sender, MouseEventArgs e)
    {
        if (dragOrigin is not Point origin) return;
        if (e.LeftButton != MouseButtonState.Pressed) { EndDrag(); return; }
        var offset = dragOffset + (origin - e.GetPosition(Pan));
        Pan.ScrollToHorizontalOffset(offset.X);
        Pan.ScrollToVerticalOffset(offset.Y);
        e.Handled = true;
    }

    private void EndDrag()
    {
        dragOrigin = null;
        if (Picture.IsMouseCaptured) Picture.ReleaseMouseCapture();
        Picture.Cursor = actual ? Cursors.Hand : Cursors.Arrow;
    }

    private void PictureUp(object sender, MouseButtonEventArgs e) => EndDrag();
    private void PictureLostCapture(object sender, MouseEventArgs e) => EndDrag();

    private void SetFullscreen(bool state)
    {
        if (state) previousInfo = infoOpen;
        fullScreen = state;
        SetInfo(!state && previousInfo);
        FullButton.Content = state ? "退出全屏" : "全屏";
        FullscreenChanged?.Invoke(state);
    }

    private void FullClick(object sender, RoutedEventArgs e) => SetFullscreen(!fullScreen);

    private void CopyClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(Current.Prompt); CopyButton.Content = "已复制"; }
        catch (System.Runtime.InteropServices.COMException) { CopyButton.Content = "请重试复制"; }
    }

    private void LocateClick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!File.Exists(Current.FilePath)) throw new FileNotFoundException("原文件不存在或无法访问。");
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + Current.FilePath + "\"") { UseShellExecute = true });
            FolderError.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            FolderError.Text = "无法打开文件夹：" + ex.Message;
            FolderError.Visibility = Visibility.Visible;
            FolderError.BringIntoView();
        }
    }

    private void OnKey(object sender, KeyEventArgs e) => HandleKey(e);

    public bool HandleKey(KeyEventArgs e)
    {
        if (e.Handled || exited) return e.Handled;
        if (Keyboard.Modifiers != ModifierKeys.None) return false;
        if (e.Key == Key.Escape)
        {
            if (!e.IsRepeat)
            {
                if (fullScreen) SetFullscreen(false);
                else RequestExit();
            }
        }
        else if (e.Key == Key.F11)
        {
            if (!e.IsRepeat) SetFullscreen(!fullScreen);
        }
        else if (TagInput.IsKeyboardFocusWithin && e.Key == Key.Enter)
        {
            if (!e.IsRepeat) SaveExplicitly();
        }
        else
        {
            if (Keyboard.FocusedElement is TextBox) return false;
            switch (e.Key)
            {
                case Key.Left: Step(-1); break;
                case Key.Right: Step(1); break;
                case Key.I: if (!e.IsRepeat) SetInfo(!infoOpen); break;
                case Key.S: if (!e.IsRepeat) StarClick(this, e); break;
                case Key.Add: case Key.OemPlus: StepZoom(true); break;
                case Key.Subtract: case Key.OemMinus: StepZoom(false); break;
                case Key.Z: if (!e.IsRepeat) ToggleZoom(); break;
                default: return false;
            }
        }
        e.Handled = true;
        return true;
    }
}
