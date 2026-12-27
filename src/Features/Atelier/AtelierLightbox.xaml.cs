using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace PrismShelf.Atelier;

/// <summary>画集壁纸详情页，提供原像素鉴赏、序列选图及个人珍藏操作。</summary>
public partial class AtelierLightbox : UserControl
{
    private IReadOnlyList<AtelierPiece> list = [];
    private IReadOnlyDictionary<string, AtelierChapter>? chapters;
    private AtelierStore? store;
    private int index;
    private bool zoomed;
    private Point dragOrigin;
    private double startOffsetX;
    private double startOffsetY;
    private CancellationTokenSource? loading;

    public AtelierLightbox()
    {
        InitializeComponent();
        BackIcon.Data = AtelierIcons.BackArrow;
        PrevIcon.Data = AtelierIcons.ChevronLeft;
        NextIcon.Data = AtelierIcons.ChevronRight;
        ZoomIcon.Data = AtelierIcons.ZoomIn;
        InfoIcon.Data = AtelierIcons.InfoCard;
        FavIcon.Data = AtelierIcons.HeartOutline;
        Filmstrip.IndexRequested += SelectPage;
    }

    /// <summary>当用户在鉴赏层切换收藏或展架时触发。</summary>
    public event EventHandler? FavoriteChanged;

    /// <summary>当用户在右侧信息面板点击标签时触发。</summary>
    public event EventHandler<string>? TagRequested;

    /// <summary>请求外壳将当前原图记为文库壁纸。返回 false 表示仅在本次会话生效。</summary>
    internal event Func<string, bool>? NovelWallpaperRequested;

    /// <summary>当前页首次成功显示预览或高清位图时，在界面线程通知外壳更新柔焦背景。</summary>
    internal event Action<BitmapSource>? PreviewChanged;

    /// <summary>当前是否处于打开状态。</summary>
    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>绑定本地状态存储，用于读写红心收藏与自定义展架。</summary>
    internal void SetStore(AtelierStore? value) => store = value;

    /// <summary>在给定画集序列中打开作品和信息卡，并以预览、高清两档依次显示当前页。</summary>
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
        ShowCurrent();
        Focus();
    }

    /// <summary>同步关闭详情，取消进行中的解码，清除显示的图像、缩略带和作品引用。</summary>
    public void Close()
    {
        if (!IsOpen) return;
        CancelLoad();
        Visibility = Visibility.Collapsed;
        EndPan();
        StageImage.Source = null;
        TagList.ItemsSource = null;
        ShelfBar.Children.Clear();
        list = [];
        chapters = null;
        Filmstrip.SetSequence(list);
    }

    /// <summary>处理鉴赏快捷键：左右翻页、Z 切换缩放、I 切换信息、F 收藏、Esc 关闭。</summary>
    public bool HandleKey(Key key)
    {
        if (!IsOpen) return false;
        switch (key)
        {
            case Key.Escape:
                Close();
                return true;
            case Key.Left:
                Step(-1);
                return true;
            case Key.Right:
                Step(1);
                return true;
            case Key.Z:
                ToggleZoom();
                return true;
            case Key.I:
                ToggleInfo();
                return true;
            case Key.F:
                ToggleFavorite();
                return true;
            default:
                return false;
        }
    }

    private void Step(int delta) => SelectPage(index + delta);

    private void SelectPage(int requestedIndex)
    {
        if (!IsOpen || list.Count <= 1) return;
        int next = requestedIndex % list.Count;
        if (next < 0) next += list.Count;
        if (next == index) return;
        index = next;
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        CancelLoad();
        if (list.Count == 0) return;
        var piece = list[index];
        if (chapters is null || !chapters.TryGetValue(piece.FilePath, out var chapter)) return;
        EndPan();
        zoomed = false;
        StageImage.Source = null;
        ReadError.Visibility = Visibility.Collapsed;
        ApplyZoomLayout();
        PanScroller.ScrollToHome();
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

    private async Task LoadCurrentAsync(AtelierPiece piece, CancellationToken token)
    {
        try
        {
            Display(await AtelierThumbs.GetAsync(piece, AtelierThumbs.Large, token));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error) when (IsImageReadError(error))
        {
            // 缩略图失败时仍尝试原文件，成功后同样需要通知窗口。
        }

        try
        {
            token.ThrowIfCancellationRequested();
            Display(await AtelierThumbs.FullAsync(piece, 3200, token));
            NovelWallpaperButton.IsEnabled = true;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (IsImageReadError(error))
        {
            if (!token.IsCancellationRequested && StageImage.Source is null)
            {
                ReadError.Visibility = Visibility.Visible;
            }
        }

        void Display(BitmapSource image)
        {
            // 缓存可能同步命中，后台解码也可能在切页或关闭之后才完成。
            token.ThrowIfCancellationRequested();
            bool firstImage = StageImage.Source is null;
            StageImage.Source = image;
            ApplyZoomLayout();
            if (firstImage) PreviewChanged?.Invoke(image);
        }
    }

    private static bool IsImageReadError(Exception error) =>
        error is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException;

    private void FillInfo(AtelierPiece piece, AtelierChapter owner)
    {
        PanelEyebrow.Text = $"{owner.Numeral} · {owner.Kind}";
        PanelTitle.Text = owner.Title;
        PanelAuthor.Text = piece.Author.Length > 0 ? piece.Author : "未署名";
        PanelDimensions.Text = piece.Width > 0 && piece.Height > 0
            ? $"{piece.Width} × {piece.Height}  ·  {FormatAspect(piece.Width, piece.Height)}"
            : "未知";
        string format = Path.GetExtension(piece.FilePath).TrimStart('.').ToUpperInvariant();
        string size = FormatSize(piece.FilePath);
        PanelFile.Text = string.Join("  ·  ", new[] { format, size }.Where(s => s.Length > 0));
        PanelFile.ToolTip = Path.GetFileName(piece.FilePath);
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
        bool fav = store?.IsFavorite(piece.FilePath) ?? false;
        string currentShelf = store?.GetShelf(piece.FilePath) ?? AtelierStore.DefaultShelfNames[0];
        foreach (string shelf in AtelierStore.DefaultShelfNames)
        {
            bool active = fav && string.Equals(currentShelf, shelf, StringComparison.Ordinal);
            var chip = new Button
            {
                Content = shelf,
                Style = (Style)Resources["DetailChip"],
                Tag = active ? "selected-shelf" : null,
            };
            chip.Click += (_, _) =>
            {
                store?.SetShelf(piece.FilePath, shelf);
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
        var piece = list[index];
        store.ToggleFavorite(piece.FilePath);
        UpdateButtonStates();
        RebuildShelfChips(piece);
        FavoriteChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ToggleZoom()
    {
        zoomed = !zoomed;
        if (!zoomed) EndPan();
        UpdateButtonStates();
        ApplyZoomLayout();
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
        Viewport.Clip = new RectangleGeometry(new Rect(new Point(), e.NewSize), 4, 4);
    }

    private void ApplyZoomLayout()
    {
        var image = StageImage.Source as BitmapSource;
        bool originalSize = zoomed && image is not null;
        var scrolling = originalSize ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        PanScroller.HorizontalScrollBarVisibility = scrolling;
        PanScroller.VerticalScrollBarVisibility = scrolling;
        PanScroller.Cursor = originalSize ? Cursors.SizeAll : Cursors.Arrow;
        if (zoomed && image is not null)
        {
            // WPF 尺寸是 DIP；原像素模式需按当前屏幕缩放还原解码图的实际像素。
            var dpi = VisualTreeHelper.GetDpi(StageImage);
            StageImage.Width = image.PixelWidth / dpi.DpiScaleX;
            StageImage.Height = image.PixelHeight / dpi.DpiScaleY;
        }
        else
        {
            StageImage.Width = double.NaN;
            StageImage.Height = double.NaN;
        }
    }

    private void CanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleZoom();
            e.Handled = true;
            return;
        }

        if (!zoomed || !ImageSurface.CaptureMouse()) return;
        dragOrigin = e.GetPosition(PanScroller);
        startOffsetX = PanScroller.HorizontalOffset;
        startOffsetY = PanScroller.VerticalOffset;
        e.Handled = true;
    }

    private void CanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (!ImageSurface.IsMouseCaptured) return;
        var pos = e.GetPosition(PanScroller);
        PanScroller.ScrollToHorizontalOffset(startOffsetX - (pos.X - dragOrigin.X));
        PanScroller.ScrollToVerticalOffset(startOffsetY - (pos.Y - dragOrigin.Y));
    }

    private void CanvasMouseUp(object sender, MouseButtonEventArgs e) => EndPan();

    private void EndPan()
    {
        if (ImageSurface.IsMouseCaptured) ImageSurface.ReleaseMouseCapture();
    }

    private void PrevClick(object sender, RoutedEventArgs e) => Step(-1);
    private void NextClick(object sender, RoutedEventArgs e) => Step(1);
    private void FavClick(object sender, RoutedEventArgs e) => ToggleFavorite();
    private void ZoomClick(object sender, RoutedEventArgs e) => ToggleZoom();
    private void InfoClick(object sender, RoutedEventArgs e) => ToggleInfo();
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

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
        if (list.Count == 0 || NovelWallpaperRequested is null)
        {
            return;
        }
        string path = list[index].FilePath;
        if (!File.Exists(path))
        {
            NovelWallpaperButton.Content = "原图已失效";
            NovelWallpaperButton.IsEnabled = false;
            return;
        }
        NovelWallpaperButton.Content = NovelWallpaperRequested(path) ? "已设为文库壁纸" : "已应用，本次会话有效";
    }

    private void RevealClick(object sender, RoutedEventArgs e)
    {
        if (list.Count == 0) return;
        string path = list[index].FilePath;
        if (!File.Exists(path)) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    private void CancelLoad()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private static string FormatSize(string path)
    {
        try
        {
            long bytes = new FileInfo(path).Length;
            return bytes >= 1024 * 1024
                ? $"{bytes / (1024.0 * 1024.0):0.00} MB"
                : $"{Math.Max(1, bytes / 1024)} KB";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    private static string FormatAspect(int w, int h)
    {
        int gcd = Gcd(w, h);
        int rw = w / gcd;
        int rh = h / gcd;
        if (rw <= 24 && rh <= 24) return $"{rw}:{rh}";
        return $"{(double)w / h:0.00}:1";
    }

    private static int Gcd(int a, int b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return Math.Max(1, a);
    }

    private sealed record TagChipItem(string Tag, string Label);
}
