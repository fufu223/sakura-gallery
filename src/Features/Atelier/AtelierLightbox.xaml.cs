using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using PrismShelf.Core.Ui;
using XamlAnimatedGif;

namespace PrismShelf.Atelier;

/// <summary>画集壁纸详情页，提供无级缩放、GIF 动图播放、AI Prompt 查看与多展架操作。</summary>
public partial class AtelierLightbox : UserControl
{
    private IReadOnlyList<AtelierPiece> list = [];
    private IReadOnlyDictionary<string, AtelierChapter>? chapters;
    private AtelierStore? store;
    private ImageExtraMeta? currentExtra;
    private int index;
    private bool zoomed;
    private CancellationTokenSource? loading;

    public AtelierLightbox()
    {
        InitializeComponent();
        InitializeTransformSupport();
        BackIcon.Data = AtelierIcons.BackArrow;
        PrevIcon.Data = AtelierIcons.ChevronLeft;
        NextIcon.Data = AtelierIcons.ChevronRight;
        ZoomIcon.Data = AtelierIcons.ZoomIn;
        InfoIcon.Data = AtelierIcons.InfoCard;
        FavIcon.Data = AtelierIcons.HeartOutline;
        Filmstrip.IndexRequested += i => SelectPage(i, fromSlideshow: false);
    }

    public event EventHandler? FavoriteChanged;
    public event EventHandler<string>? TagRequested;
    internal event Func<string, bool>? NovelWallpaperRequested;
    internal event Action<BitmapSource>? PreviewChanged;

    public bool IsOpen => Visibility == Visibility.Visible;

    internal void SetStore(AtelierStore? value) => store = value;

    internal void Open(AtelierPiece piece, IReadOnlyList<AtelierPiece> items, IReadOnlyDictionary<string, AtelierChapter> owners)
    {
        list = items.Count > 0 ? items : [piece];
        chapters = owners;
        index = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].FilePath, piece.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        InfoPanel.Visibility = Visibility.Visible;
        UpdateCardLayout();
        var navigation = list.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        PrevBtn.Visibility = navigation;
        NextBtn.Visibility = navigation;
        CounterBadge.Visibility = navigation;
        Filmstrip.Visibility = navigation;
        Filmstrip.SetSequence(list);
        Opacity = 0;
        Visibility = Visibility.Visible;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        ShowCurrent(fromSlideshow: false);
        Focus();
    }

    public void Close()
    {
        if (!IsOpen) return;
        StopSlideshow();
        CancelLoad();
        ClearStageImage();
        Visibility = Visibility.Collapsed;
        EndPan();
        TagList.ItemsSource = null;
        ShelfBar.Children.Clear();
        PromptSection.Visibility = Visibility.Collapsed;
        currentExtra = null;
        list = [];
        chapters = null;
        Filmstrip.SetSequence(list);
    }

    internal bool ExitZoomIfActive()
    {
        bool hadState = zoomed || isTrueOneToOne || rotationDeg != 0 || flipH || slideshowRunning;
        if (!hadState) return false;
        ResetTransform(stopSlideshow: true);
        UpdateButtonStates();
        return true;
    }

    public bool HandleKey(Key key)
    {
        if (!IsOpen) return false;
        switch (key)
        {
            case Key.Escape:
                if (!ExitZoomIfActive()) Close();
                return true;
            case Key.Left: Step(-1, fromSlideshow: false); return true;
            case Key.Right: Step(1, fromSlideshow: false); return true;
            case Key.Z: ToggleZoom(); return true;
            case Key.R: RotateClockwise(); return true;
            case Key.H: ToggleFlipHorizontal(); return true;
            case Key.Space: ToggleSlideshow(); return true;
            case Key.I: ToggleInfo(); return true;
            case Key.F: ToggleFavorite(); return true;
            default: return false;
        }
    }

    private void Step(int delta, bool fromSlideshow) => SelectPage(index + delta, fromSlideshow);

    private void SelectPage(int requestedIndex, bool fromSlideshow)
    {
        if (!IsOpen || list.Count <= 1) return;
        int next = requestedIndex % list.Count;
        if (next < 0) next += list.Count;
        if (next == index) return;
        index = next;
        ShowCurrent(fromSlideshow);
    }

    private void ShowCurrent(bool fromSlideshow)
    {
        CancelLoad();
        if (list.Count == 0) return;
        var piece = list[index];
        if (chapters is null || !chapters.TryGetValue(piece.FilePath, out var chapter)) return;
        fullOriginalLoaded = false;
        currentExtra = null;
        PromptSection.Visibility = Visibility.Collapsed;
        ClearStageImage();
        ResetTransform(stopSlideshow: !fromSlideshow);
        ReadError.Visibility = Visibility.Collapsed;
        InfoScroller.ScrollToTop();
        HeaderCounter.Text = $"{index + 1} / {list.Count}";
        Filmstrip.SelectIndex(index);
        NovelWallpaperButton.IsEnabled = false;
        NovelWallpaperButton.Content = string.Equals(store?.NovelWallpaperPath, piece.FilePath, StringComparison.OrdinalIgnoreCase)
            ? "已设为文库壁纸" : "设为文库壁纸";
        FillInfo(piece, chapter);
        UpdateButtonStates();

        loading = new CancellationTokenSource();
        _ = LoadCurrentAsync(piece, loading.Token);
    }

    private void ClearStageImage()
    {
        AnimationBehavior.SetSourceUri(StageImage, null);
        StageImage.Source = null;
    }

    private async Task LoadCurrentAsync(AtelierPiece piece, CancellationToken token)
    {
        _ = LoadExtraMetaAsync(piece.FilePath, token);

        if (IsGif(piece.FilePath))
        {
            try
            {
                if (File.Exists(piece.FilePath))
                {
                    AnimationBehavior.SetSourceUri(StageImage, new Uri(piece.FilePath, UriKind.Absolute));
                    NovelWallpaperButton.IsEnabled = true;
                    ApplyStageMatrix();
                    return;
                }
            }
            catch (Exception error) when (IsImageReadError(error))
            {
            }
        }

        try
        {
            Display(await AtelierThumbs.GetAsync(piece, AtelierThumbs.Large, token));
        }
        catch (OperationCanceledException) { return; }
        catch (Exception error) when (IsImageReadError(error)) { }

        try
        {
            token.ThrowIfCancellationRequested();
            Display(await AtelierThumbs.FullAsync(piece, 3200, token));
            NovelWallpaperButton.IsEnabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsImageReadError(error))
        {
            if (!token.IsCancellationRequested && StageImage.Source is null) ReadError.Visibility = Visibility.Visible;
        }

        void Display(BitmapSource image)
        {
            token.ThrowIfCancellationRequested();
            bool firstImage = StageImage.Source is null;
            StageImage.Source = image;
            ApplyStageMatrix();
            if (firstImage) PreviewChanged?.Invoke(image);
        }
    }

    private async Task LoadExtraMetaAsync(string filePath, CancellationToken token)
    {
        try
        {
            var extra = await AtelierImageMeta.ReadExtraAsync(filePath, token);
            if (token.IsCancellationRequested || !extra.HasContent) return;
            currentExtra = extra;
            PromptHeading.Text = !string.IsNullOrWhiteSpace(extra.SourceKind) ? $"{extra.SourceKind} Prompt" : "图像元数据 / EXIF";
            CopyPromptBtn.Visibility = !string.IsNullOrWhiteSpace(extra.Prompt) ? Visibility.Visible : Visibility.Collapsed;
            PromptBox.Text = extra.CopyText;
            PromptSection.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static bool IsGif(string path) => string.Equals(Path.GetExtension(path), ".gif", StringComparison.OrdinalIgnoreCase);

    private static bool IsImageReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException;

    private void FillInfo(AtelierPiece piece, AtelierChapter owner)
    {
        PanelEyebrow.Text = $"{owner.Numeral} · {owner.Kind}";
        PanelTitle.Text = owner.Title;
        bool hasAuthor = piece.Author.Length > 0;
        AuthorLabel.Visibility = hasAuthor ? Visibility.Visible : Visibility.Collapsed;
        PanelAuthor.Visibility = hasAuthor ? Visibility.Visible : Visibility.Collapsed;
        PanelAuthor.Text = piece.Author;

        PanelDimensions.Text = piece.Width > 0 && piece.Height > 0
            ? $"{piece.Width} × {piece.Height}  ·  {FormatAspect(piece.Width, piece.Height)}"
            : "未知";
        string fileName = Path.GetFileName(piece.FilePath);
        string format = Path.GetExtension(piece.FilePath).TrimStart('.').ToUpperInvariant();
        string size = FormatSize(piece.FilePath);
        PanelFile.Text = string.Join("  ·  ", new[] { fileName, format, size }.Where(s => s.Length > 0));
        PanelFile.ToolTip = piece.FilePath;

        var scoreVisibility = piece.Score > 0 ? Visibility.Visible : Visibility.Collapsed;
        ScoreLabel.Visibility = scoreVisibility;
        PanelScore.Visibility = scoreVisibility;
        PanelScore.Text = piece.Score.ToString();

        var tags = piece.Tags.Take(24).Select(t => new TagChipItem(t, t.Replace('_', ' '))).ToList();
        TagsSection.Visibility = tags.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TagList.ItemsSource = tags;
        RebuildShelfChips(piece);
    }

    private void RebuildShelfChips(AtelierPiece piece)
    {
        ShelfBar.Children.Clear();
        if (store is null) return;
        foreach (string shelf in store.ShelfNames)
        {
            string captured = shelf;
            bool active = store.IsInShelf(piece.FilePath, shelf);
            var chip = new Button
            {
                Content = shelf,
                Style = (Style)Resources["DetailChip"],
                Tag = active ? "selected-shelf" : null,
            };
            chip.Click += (_, _) =>
            {
                store.ToggleShelfMembership(piece.FilePath, captured);
                RebuildShelfChips(piece);
                UpdateButtonStates();
                FavoriteChanged?.Invoke(this, EventArgs.Empty);
            };
            ShelfBar.Children.Add(chip);
        }
    }

    private void ToggleFavorite()
    {
        if (list.Count == 0 || store is null) return;
        store.ToggleFavorite(list[index].FilePath);
        UpdateButtonStates();
        RebuildShelfChips(list[index]);
        FavoriteChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleInfo()
    {
        InfoPanel.Visibility = InfoPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateCardLayout();
        UpdateButtonStates();
    }

    private void UpdateButtonStates()
    {
        bool fav = list.Count > 0 && (store?.IsFavorite(list[index].FilePath) ?? false);
        FavText.Text = fav ? "已收藏" : "收藏";
        AutomationProperties.SetName(FavBtn, FavText.Text);
        if (fav)
        {
            FavIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "SakuraPink");
            FavIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "SakuraPink");
        }
        else
        {
            FavIcon.ClearValue(System.Windows.Shapes.Shape.FillProperty);
            FavIcon.ClearValue(System.Windows.Shapes.Shape.StrokeProperty);
        }
        ZoomBtn.Tag = zoomed ? "active" : null;
        ZoomBtn.ToolTip = zoomed ? "适应窗口 (Z)" : "原像素 (Z)";
        InfoBtn.Tag = InfoPanel.Visibility == Visibility.Visible ? "active" : null;
    }

    private void BodySizeChanged(object sender, SizeChangedEventArgs e) => UpdateCardLayout();

    private void UpdateCardLayout()
    {
        bool showInfo = InfoPanel.Visibility == Visibility.Visible;
        bool stacked = DetailBody.ActualWidth is > 0 and < 640;
        bool sideBySide = showInfo && !stacked;
        CardColumn.MinWidth = sideBySide ? 216 : 0;
        CardColumn.Width = sideBySide ? new GridLength(26, GridUnitType.Star) : new GridLength(0);
        CompactCardRow.Height = showInfo && stacked ? new GridLength(0.85, GridUnitType.Star) : new GridLength(0);
        Grid.SetColumn(InfoPanel, stacked ? 0 : 1);
        Grid.SetRow(InfoPanel, stacked ? 1 : 0);
        InfoPanel.Margin = stacked ? new Thickness(0, 10, 0, 0) : new Thickness(14, 0, 0, 0);
    }

    private void ViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var clip = new RectangleGeometry(new Rect(new Point(), e.NewSize), 13, 13);
        clip.Freeze();
        Viewport.Clip = clip;
        ApplyStageMatrix();
    }

    private void PrevClick(object sender, RoutedEventArgs e) => Step(-1, fromSlideshow: false);
    private void NextClick(object sender, RoutedEventArgs e) => Step(1, fromSlideshow: false);
    private void FavClick(object sender, RoutedEventArgs e) => ToggleFavorite();
    private void ZoomClick(object sender, RoutedEventArgs e) => ToggleZoom();
    private void InfoClick(object sender, RoutedEventArgs e) => ToggleInfo();
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void CopyPromptClick(object sender, RoutedEventArgs e)
    {
        if (currentExtra is not { HasContent: true }) return;
        try
        {
            Clipboard.SetText(currentExtra.CopyText);
            AtelierPieceActions.SharedContext?.Toast?.Show("已复制 AI Prompt 到剪贴板。", ToastLevel.Success);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
        }
    }

    private void TagChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { CommandParameter: string tag } && tag.Length > 0)
        {
            Close();
            TagRequested?.Invoke(this, tag);
        }
    }

    private void SetNovelWallpaperClick(object sender, RoutedEventArgs e)
    {
        if (list.Count == 0 || NovelWallpaperRequested is null) return;
        string path = list[index].FilePath;
        if (!File.Exists(path)) { NovelWallpaperButton.Content = "原图已失效"; NovelWallpaperButton.IsEnabled = false; return; }
        NovelWallpaperButton.Content = NovelWallpaperRequested(path) ? "已设为文库壁纸" : "已应用，本次会话有效";
    }

    private void SetDesktopWallpaperClick(object sender, RoutedEventArgs e)
    {
        if (list.Count == 0 || sender is not FrameworkElement anchor) return;
        var submenu = AtelierPieceActions.BuildDesktopWallpaperMenu(list[index].FilePath, AtelierPieceActions.SharedContext?.Toast);
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Top };
        menu.SetResourceReference(Control.BackgroundProperty, "DrawerBg");
        menu.SetResourceReference(Control.ForegroundProperty, "InkPrimary");
        menu.SetResourceReference(Control.BorderBrushProperty, "Hairline");
        while (submenu.Items.Count > 0)
        {
            var item = submenu.Items[0];
            submenu.Items.RemoveAt(0);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void StageContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (list.Count == 0 || AtelierPieceActions.SharedContext is not { } ctx || ImageSurface.ContextMenu is null) { e.Handled = true; return; }
        AtelierPieceActions.PopulateMenu(ImageSurface.ContextMenu, list[index], ctx);
    }

    private void RevealClick(object sender, RoutedEventArgs e)
    {
        if (list.Count > 0) AtelierPieceActions.RevealInExplorer(list[index].FilePath, AtelierPieceActions.SharedContext?.Toast);
    }

    private void CancelLoad() { loading?.Cancel(); loading?.Dispose(); loading = null; }

    private static string FormatSize(string path)
    {
        try
        {
            long bytes = new FileInfo(path).Length;
            return bytes >= 1024 * 1024 ? $"{bytes / (1024.0 * 1024.0):0.00} MB" : $"{Math.Max(1, bytes / 1024)} KB";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static string FormatAspect(int w, int h)
    {
        int gcd = Gcd(w, h);
        int rw = w / gcd, rh = h / gcd;
        return rw <= 24 && rh <= 24 ? $"{rw}:{rh}" : $"{(double)w / h:0.00}:1";
    }

    private static int Gcd(int a, int b) { while (b != 0) (a, b) = (b, a % b); return Math.Max(1, a); }

    private sealed record TagChipItem(string Tag, string Label);
}
