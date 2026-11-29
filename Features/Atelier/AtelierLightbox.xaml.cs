using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PrismShelf.Atelier;

/// <summary>全屏沉浸大图鉴赏层，支持红心收藏、展架归类、标签跳转与 1:1 拖拽缩放。</summary>
public partial class AtelierLightbox : UserControl
{
    private static readonly Brush SakuraPink = Frozen(Color.FromRgb(0xFB, 0x72, 0x99));
    private static readonly Brush SkyCyan = Frozen(Color.FromRgb(0x38, 0xBD, 0xF8));

    private IReadOnlyList<AtelierPiece> list = [];
    private AtelierChapter? chapter;
    private AtelierStore? store;
    private int index;
    private bool zoomed;
    private bool dragging;
    private Point dragOrigin;
    private double startOffsetX;
    private double startOffsetY;
    private CancellationTokenSource? loading;
    private System.Windows.Shapes.Path? favPath;
    private TextBlock? favText;

    public AtelierLightbox()
    {
        InitializeComponent();
        InitVectorButtons();
        SizeChanged += (_, _) => ApplyZoomLayout();
    }

    /// <summary>当用户在鉴赏层切换收藏或展架时触发。</summary>
    public event EventHandler? FavoriteChanged;

    /// <summary>当用户在右侧信息面板点击标签时触发。</summary>
    public event EventHandler<string>? TagRequested;

    /// <summary>当前是否处于打开状态。</summary>
    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>绑定本地状态存储，用于读写红心收藏与自定义展架。</summary>
    internal void SetStore(AtelierStore? value) => store = value;

    /// <summary>以指定作品打开鉴赏层，先显示已缓存缩略图再后台载入高清原图。</summary>
    internal void Open(AtelierPiece piece, IReadOnlyList<AtelierPiece> items, AtelierChapter owner)
    {
        list = items.Count > 0 ? items : [piece];
        chapter = owner;
        index = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].FilePath, piece.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        zoomed = false;
        InfoPanel.Visibility = Visibility.Collapsed;
        UpdateButtonStates();
        Visibility = Visibility.Visible;
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        ShowCurrent();
        Focus();
    }

    /// <summary>关闭鉴赏层并释放当前解码任务。</summary>
    public void Close()
    {
        if (!IsOpen) return;
        CancelLoad();
        var anim = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(180));
        anim.Completed += (_, _) =>
        {
            if (Opacity == 0)
            {
                Visibility = Visibility.Collapsed;
                StageImage.Source = null;
            }
        };
        BeginAnimation(OpacityProperty, anim);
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

    private void InitVectorButtons()
    {
        PrevBtn.Content = AtelierIcons.CreateIcon(AtelierIcons.ChevronLeft, 18, Brushes.White, null, 1.8);
        NextBtn.Content = AtelierIcons.CreateIcon(AtelierIcons.ChevronRight, 18, Brushes.White, null, 1.8);
        CloseBtn.Content = AtelierIcons.CreateIcon(AtelierIcons.CloseCross, 15, Brushes.White, null, 1.8);

        favPath = AtelierIcons.CreateIcon(AtelierIcons.HeartFilled, 13, Brushes.White, Brushes.Transparent, 1.7);
        favText = new TextBlock { Text = "收藏", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        FavBtn.Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { favPath, favText } };

        ZoomBtn.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                AtelierIcons.CreateIcon(AtelierIcons.ZoomIn, 13, Brushes.White, null, 1.6),
                new TextBlock { Text = "1:1 (Z)", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        };

        InfoBtn.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                AtelierIcons.CreateIcon(AtelierIcons.InfoCard, 13, Brushes.White, null, 1.6),
                new TextBlock { Text = "信息 (I)", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center },
            },
        };
    }

    private void Step(int delta)
    {
        if (list.Count <= 1) return;
        index = (index + delta + list.Count) % list.Count;
        zoomed = false;
        UpdateButtonStates();
        ShowCurrent();
    }

    private async void ShowCurrent()
    {
        CancelLoad();
        if (list.Count == 0 || chapter is null) return;
        var piece = list[index];
        HeaderNumeral.Text = chapter.Numeral;
        HeaderTitle.Text = chapter.Title;
        HeaderCounter.Text = list.Count > 1 ? $"{index + 1} / {list.Count}" : "";
        PrevBtn.Visibility = list.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Visibility = list.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        FillInfo(piece, chapter);
        UpdateButtonStates();
        ApplyZoomLayout();

        var token = (loading = new CancellationTokenSource()).Token;
        try
        {
            var preview = await AtelierThumbs.GetAsync(piece, AtelierThumbs.Large, token);
            if (!token.IsCancellationRequested)
            {
                StageImage.Source = preview;
                ApplyZoomLayout();
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
        }

        try
        {
            var full = await AtelierThumbs.FullAsync(piece, 3200, token);
            if (!token.IsCancellationRequested)
            {
                StageImage.Source = full;
                ApplyZoomLayout();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
        }
    }

    private void FillInfo(AtelierPiece piece, AtelierChapter owner)
    {
        PanelEyebrow.Text = $"{owner.Numeral} · {owner.Kind.ToUpperInvariant()}";
        PanelTitle.Text = owner.Title;
        PanelAuthor.Text = piece.Author.Length > 0 ? piece.Author : "未署名";
        string aspect = FormatAspect(piece.Width, piece.Height);
        string size = FormatSize(piece.FilePath);
        PanelSpecs.Text = $"{piece.Width} × {piece.Height} px　·　{aspect}" + (size.Length > 0 ? $"　·　{size}" : "");
        ScoreSection.Visibility = piece.Score > 0 ? Visibility.Visible : Visibility.Collapsed;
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
                Style = (Style)Resources["DarkTagChip"],
                Margin = new Thickness(0, 0, 6, 0),
                BorderBrush = active ? SkyCyan : Frozen(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
                Background = active ? Frozen(Color.FromArgb(0x45, 0x38, 0xBD, 0xF8)) : Frozen(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                Foreground = active ? Brushes.White : Frozen(Color.FromRgb(0xC8, 0xD4, 0xE6)),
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
        UpdateButtonStates();
        ApplyZoomLayout();
    }

    private void ToggleInfo()
    {
        InfoPanel.Visibility = InfoPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        UpdateButtonStates();
        Dispatcher.InvokeAsync(ApplyZoomLayout);
    }

    private void UpdateButtonStates()
    {
        bool fav = list.Count > 0 && (store?.IsFavorite(list[index].FilePath) ?? false);
        FavBtn.Tag = fav ? "fav" : null;
        if (favPath is not null)
        {
            favPath.Stroke = fav ? SakuraPink : Brushes.White;
            favPath.Fill = fav ? SakuraPink : Brushes.Transparent;
        }

        if (favText is not null) favText.Text = fav ? "已收藏" : "收藏";
        ZoomBtn.Tag = zoomed ? "active" : null;
        InfoBtn.Tag = InfoPanel.Visibility == Visibility.Visible ? "active" : null;
    }

    private void ApplyZoomLayout()
    {
        if (StageImage.Source is BitmapSource bmp && zoomed)
        {
            PanScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            PanScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            ImageHost.Width = bmp.PixelWidth;
            ImageHost.Height = bmp.PixelHeight;
            StageImage.Width = bmp.PixelWidth;
            StageImage.Height = bmp.PixelHeight;
            StageImage.Stretch = Stretch.Fill;
            PanScroller.Cursor = Cursors.SizeAll;
            return;
        }

        PanScroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
        PanScroller.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        ImageHost.Width = double.NaN;
        ImageHost.Height = double.NaN;
        double availableW = Math.Max(200, PanScroller.ActualWidth > 0 ? PanScroller.ActualWidth : ActualWidth - (InfoPanel.Visibility == Visibility.Visible ? 328 : 0));
        double availableH = Math.Max(200, PanScroller.ActualHeight > 0 ? PanScroller.ActualHeight : ActualHeight);
        StageImage.Width = Math.Max(160, availableW - 88);
        StageImage.Height = Math.Max(160, availableH - 96);
        StageImage.Stretch = Stretch.Uniform;
        PanScroller.Cursor = Cursors.Arrow;
    }

    private void CanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleZoom();
            e.Handled = true;
            return;
        }

        if (!zoomed) return;
        dragging = true;
        dragOrigin = e.GetPosition(PanScroller);
        startOffsetX = PanScroller.HorizontalOffset;
        startOffsetY = PanScroller.VerticalOffset;
        ((UIElement)sender).CaptureMouse();
    }

    private void CanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (!dragging || !zoomed) return;
        var pos = e.GetPosition(PanScroller);
        PanScroller.ScrollToHorizontalOffset(startOffsetX - (pos.X - dragOrigin.X));
        PanScroller.ScrollToVerticalOffset(startOffsetY - (pos.Y - dragOrigin.Y));
    }

    private void CanvasMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        dragging = false;
        ((UIElement)sender).ReleaseMouseCapture();
    }

    private void PrevClick(object sender, RoutedEventArgs e) => Step(-1);
    private void NextClick(object sender, RoutedEventArgs e) => Step(1);
    private void FavClick(object sender, RoutedEventArgs e) => ToggleFavorite();
    private void ZoomClick(object sender, RoutedEventArgs e) => ToggleZoom();
    private void InfoClick(object sender, RoutedEventArgs e) => ToggleInfo();
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void TagChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && tag.Length > 0)
        {
            Close();
            TagRequested?.Invoke(this, tag);
        }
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
        catch (IOException)
        {
            return "";
        }
    }

    private static string FormatAspect(int w, int h)
    {
        if (w <= 0 || h <= 0) return "3:2";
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

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private sealed record TagChipItem(string Tag, string Label);
}
