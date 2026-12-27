using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PrismShelf.Atelier;

/// <summary>画集原型内部的冒泡事件，由窗口统一处理打开鉴赏与收藏切换。</summary>
internal static class AtelierEvents
{
    /// <summary>请求以沉浸方式打开 <see cref="AtelierEventArgs.Piece"/>。</summary>
    public static readonly RoutedEvent OpenEvent = EventManager.RegisterRoutedEvent(
        "AtelierOpen", RoutingStrategy.Bubble, typeof(EventHandler<AtelierEventArgs>), typeof(AtelierEvents));

    /// <summary>请求切换 <see cref="AtelierEventArgs.Piece"/> 的收藏状态。</summary>
    public static readonly RoutedEvent FavoriteEvent = EventManager.RegisterRoutedEvent(
        "AtelierFavorite", RoutingStrategy.Bubble, typeof(EventHandler<AtelierEventArgs>), typeof(AtelierEvents));
}

/// <summary>携带目标作品的事件参数。</summary>
internal sealed class AtelierEventArgs(RoutedEvent routedEvent, AtelierPiece? piece) : RoutedEventArgs(routedEvent)
{
    public AtelierPiece? Piece { get; } = piece;
}

/// <summary>
/// V009 · 雅集流光画片：1px 发丝线 + 10px 圆角，默认纯净看画，悬停时浮现底部题签与右上收藏红心。
/// </summary>
public sealed class PieceTile : Border
{
    /// <summary>图块的排版数据，类型为内部 <c>TileSlot</c>。</summary>
    public static readonly DependencyProperty SlotProperty = DependencyProperty.Register(
        nameof(Slot), typeof(object), typeof(PieceTile), new PropertyMetadata(null, (d, _) => ((PieceTile)d).Reload()));

    internal static Func<string, bool>? FavoriteLookup { get; set; }

    private static readonly Brush White = Brushes.White;

    private readonly Grid contentHost = new();
    private readonly Border roundedRim = new() { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), IsHitTestVisible = false };
    private readonly Path chamferRim = new() { StrokeThickness = 1, IsHitTestVisible = false };
    private readonly Image image = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform zoom = new(1, 1);
    private readonly TranslateTransform lift = new(0, 0);
    private readonly Border caption = new() { VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Padding = new Thickness(12, 28, 12, 9), Opacity = 0 };
    private readonly TextBlock titleText = new() { Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 2) };
    private readonly TextBlock metaText = new() { Foreground = Frozen(Color.FromRgb(0xDC, 0xE6, 0xF8)), FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border heartButton;
    private readonly Path heartPath;
    private readonly ScaleTransform heartScale = new(1, 1);
    private CancellationTokenSource? loading;
    private bool hovered;
    private bool isFavorite;
    private Point? dragStartPoint;
    private bool dragInitiated;

    public PieceTile()
    {
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ClipToBounds = false;
        Cursor = Cursors.Hand;
        Focusable = true;
        SetResourceReference(FocusVisualStyleProperty, "AtelierFocusVisual");
        image.RenderTransform = zoom;
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        caption.Background = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x00, 0x0A, 0x0F, 0x1C), 0),
                new(Color.FromArgb(0x8C, 0x0A, 0x0F, 0x1C), 0.45),
                new(Color.FromArgb(0xEB, 0x0A, 0x0F, 0x1C), 1),
            },
            new Point(0.5, 0),
            new Point(0.5, 1));
        caption.Child = new StackPanel { Children = { titleText, metaText } };

        // 默认零贴纸纯净看画：仅悬停时柔和浮现底部题签。
        heartPath = AtelierIcons.CreateIcon(AtelierIcons.HeartFilled, 14, Brushes.White, Brushes.Transparent, 1.7);
        heartButton = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Background = Frozen(Color.FromArgb(0x88, 0x14, 0x19, 0x26)),
            BorderThickness = new Thickness(0),
            Opacity = 0,
            Cursor = Cursors.Hand,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = heartScale,
            Child = heartPath,
            ToolTip = "收藏画作",
        };
        AutomationProperties.SetAutomationId(heartButton, "AtelierTileHeart");
        heartButton.MouseLeftButtonDown += (_, e) => e.Handled = true;
        heartButton.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            ToggleFavorite();
        };

        contentHost.Margin = new Thickness(0);
        contentHost.RenderTransform = lift;
        contentHost.SetResourceReference(Panel.BackgroundProperty, "PlaceholderSurfaceBrush");
        contentHost.Children.Add(image);
        contentHost.Children.Add(caption);
        contentHost.Children.Add(heartButton);
        contentHost.Children.Add(roundedRim);
        contentHost.Children.Add(chamferRim);

        roundedRim.SetResourceReference(BorderBrushProperty, "Hairline");
        chamferRim.SetResourceReference(Shape.StrokeProperty, "Hairline");

        Child = contentHost;
        AutomationProperties.SetAutomationId(this, "AtelierTile");
        ContextMenu = new ContextMenu();
        ContextMenuOpening += OnContextMenuOpening;
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Cancel();
        contentHost.SizeChanged += (_, e) => UpdateGeometry(e.NewSize);
        MouseEnter += (_, _) => Hover(true);
        MouseLeave += (_, _) => Hover(false);
        GotKeyboardFocus += (_, _) => Hover(true);
        LostKeyboardFocus += (_, _) => Hover(IsMouseOver);
        MouseLeftButtonDown += OnTileMouseLeftButtonDown;
        MouseMove += OnTileMouseMove;
        MouseLeftButtonUp += (_, e) =>
        {
            bool wasDrag = dragInitiated;
            dragStartPoint = null;
            dragInitiated = false;
            if (!wasDrag)
            {
                Open();
            }
            e.Handled = true;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Space)) return;
            Open();
            e.Handled = true;
        };
    }

    public object? Slot
    {
        get => GetValue(SlotProperty);
        set => SetValue(SlotProperty, value);
    }

    /// <summary>同步刷新红心收藏状态。</summary>
    public void RefreshFavorite()
    {
        if (Data is not { } slot) return;
        isFavorite = FavoriteLookup?.Invoke(slot.Piece.FilePath) ?? false;
        ApplyHeartVisual();
    }

    /// <inheritdoc/>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private TileSlot? Data => Slot as TileSlot;

    private async void Reload()
    {
        Cancel();
        ResetVisualState();
        if (!IsLoaded || Data is not { } slot) return;
        var piece = slot.Piece;
        titleText.Text = string.IsNullOrWhiteSpace(slot.Badge) ? AtelierCatalog.Describe(piece.Group).Title : slot.Badge;
        metaText.Text = piece.Author.Length > 0 ? $"{piece.Author}　·　{piece.Width} × {piece.Height}" : $"{piece.Width} × {piece.Height}";
        AutomationProperties.SetName(this, $"{titleText.Text} · {metaText.Text}");

        UpdateGeometry(contentHost.RenderSize);
        RefreshFavorite();

        var token = (loading = new CancellationTokenSource()).Token;
        image.Source = null;
        image.Opacity = 0;
        try
        {
            image.Source = await AtelierThumbs.GetAsync(piece, slot.Edge, token);
            if (token.IsCancellationRequested) return;
            image.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
        {
        }
    }

    private void ResetVisualState()
    {
        hovered = false;
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        zoom.ScaleX = 1;
        zoom.ScaleY = 1;
        lift.BeginAnimation(TranslateTransform.YProperty, null);
        lift.Y = 0;
        caption.BeginAnimation(OpacityProperty, null);
        caption.Opacity = 0;
        heartButton.BeginAnimation(OpacityProperty, null);
        roundedRim.SetResourceReference(BorderBrushProperty, "Hairline");
    }

    private void UpdateGeometry(Size size)
    {
        if (size.Width <= 2 || size.Height <= 2) return;
        bool chamfered = Data?.Chamfered ?? false;
        roundedRim.Visibility = chamfered ? Visibility.Collapsed : Visibility.Visible;
        chamferRim.Visibility = chamfered ? Visibility.Visible : Visibility.Collapsed;
        if (chamfered)
        {
            var geo = AtelierIcons.BuildChamferGeometry(size, 14);
            contentHost.Clip = geo;
            chamferRim.Data = geo;
        }
        else
        {
            var clip = new RectangleGeometry(new Rect(size), 10, 10);
            clip.Freeze();
            contentHost.Clip = clip;
        }
    }

    private void ToggleFavorite()
    {
        if (Data is not { } slot) return;
        RaiseEvent(new AtelierEventArgs(AtelierEvents.FavoriteEvent, slot.Piece) { Source = this });
        RefreshFavorite();
        var pop = new DoubleAnimationUsingKeyFrames();
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.25, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100))));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(220))));
        heartScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        heartScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void ApplyHeartVisual()
    {
        if (isFavorite)
        {
            heartPath.SetResourceReference(Shape.StrokeProperty, "SakuraPink");
            heartPath.SetResourceReference(Shape.FillProperty, "SakuraPink");
            heartButton.Background = Brushes.White;
            heartButton.Opacity = 1;
        }
        else
        {
            heartPath.Stroke = White;
            heartPath.Fill = Brushes.Transparent;
            heartButton.Background = Frozen(Color.FromArgb(0x88, 0x14, 0x19, 0x26));
            heartButton.Opacity = hovered ? 1 : 0;
        }
    }

    private void Cancel()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private void Hover(bool on)
    {
        hovered = on;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(on ? 190 : 150);
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.035 : 1, time) { EasingFunction = ease });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.035 : 1, time) { EasingFunction = ease });
        lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(on ? -3 : 0, time) { EasingFunction = ease });
        caption.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time) { EasingFunction = ease });
        if (!isFavorite)
        {
            heartButton.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time) { EasingFunction = ease });
        }
        roundedRim.SetResourceReference(BorderBrushProperty, on ? "BrandBlue" : "Hairline");
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (Data is not { } slot || AtelierPieceActions.SharedContext is not { } ctx || ContextMenu is null)
        {
            e.Handled = true;
            return;
        }
        AtelierPieceActions.PopulateMenu(ContextMenu, slot.Piece, ctx);
    }

    private void OnTileMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragStartPoint = e.GetPosition(this);
        dragInitiated = false;
    }

    private void OnTileMouseMove(object sender, MouseEventArgs e)
    {
        if (dragInitiated || dragStartPoint is not { } start || e.LeftButton != MouseButtonState.Pressed || Data is not { } slot)
        {
            return;
        }
        var current = e.GetPosition(this);
        double dx = Math.Abs(current.X - start.X);
        double dy = Math.Abs(current.Y - start.Y);
        if (dx < Math.Max(6, SystemParameters.MinimumHorizontalDragDistance) &&
            dy < Math.Max(6, SystemParameters.MinimumVerticalDragDistance))
        {
            return;
        }
        if (!System.IO.File.Exists(slot.Piece.FilePath))
        {
            dragStartPoint = null;
            return;
        }
        dragInitiated = true;
        dragStartPoint = null;
        var data = new DataObject(DataFormats.FileDrop, new[] { slot.Piece.FilePath });
        DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
    }

    private void Open()
    {
        if (Data is { } slot) RaiseEvent(new AtelierEventArgs(AtelierEvents.OpenEvent, slot.Piece) { Source = this });
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
