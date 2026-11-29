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
/// 画集中的单张画片。支持圆角交错框与 45° 斜切透卡两种外框、
/// 全息棱镜悬停描边、右上角独立红心收藏按钮与底部画师规格浮层。
/// </summary>
public sealed class PieceTile : Border
{
    /// <summary>图块的排版数据，类型为内部 <c>TileSlot</c>。</summary>
    public static readonly DependencyProperty SlotProperty = DependencyProperty.Register(
        nameof(Slot), typeof(object), typeof(PieceTile), new PropertyMetadata(null, (d, _) => ((PieceTile)d).Reload()));

    internal static Func<string, bool>? FavoriteLookup { get; set; }

    private static readonly Brush Placeholder = Frozen(Color.FromRgb(0x16, 0x1D, 0x2F));
    private static readonly Brush SakuraPink = Frozen(Color.FromRgb(0xFB, 0x72, 0x99));
    private static readonly Brush SkyCyan = Frozen(Color.FromRgb(0x56, 0xD8, 0xF2));
    private static readonly Brush PrismRim = BuildPrismBrush();

    private readonly Image image = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform zoom = new(1, 1);
    private readonly Border roundedRim = new() { BorderBrush = PrismRim, BorderThickness = new Thickness(1.6), CornerRadius = new CornerRadius(10), Opacity = 0, IsHitTestVisible = false };
    private readonly Path chamferRim = new() { Stroke = PrismRim, StrokeThickness = 1.6, Opacity = 0, IsHitTestVisible = false };
    private readonly Border celPunch;
    private readonly Border caption = new() { Opacity = 0, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Padding = new Thickness(14, 34, 14, 11) };
    private readonly TextBlock badgeText = new() { Foreground = SkyCyan, FontSize = 10.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 2) };
    private readonly TextBlock captionText = new() { Foreground = Brushes.White, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Border heartButton;
    private readonly Path heartPath;
    private readonly ScaleTransform heartScale = new(1, 1);
    private CancellationTokenSource? loading;
    private bool hovered;
    private bool isFavorite;

    public PieceTile()
    {
        Background = Placeholder;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        Focusable = true;
        FocusVisualStyle = null;
        image.RenderTransform = zoom;
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);

        caption.Background = new LinearGradientBrush(Color.FromArgb(0, 8, 10, 18), Color.FromArgb(0xD8, 8, 10, 18), 90);
        caption.Child = new StackPanel { Children = { badgeText, captionText } };

        // V003 演进来的赛璐璐片耳微章，仅在斜切透卡模式下出现。
        var punchStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        punchStack.Children.Add(new Ellipse { Width = 5, Height = 5, Fill = SkyCyan, Margin = new Thickness(0, 0, 5, 0) });
        punchStack.Children.Add(new Border { Width = 12, Height = 4, CornerRadius = new CornerRadius(2), Background = Frozen(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)) });
        celPunch = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10, 10, 0, 0),
            Padding = new Thickness(8, 5, 8, 5),
            CornerRadius = new CornerRadius(9),
            Background = Frozen(Color.FromArgb(0x9A, 0x0B, 0x10, 0x1E)),
            BorderBrush = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Child = punchStack,
        };

        heartPath = AtelierIcons.CreateIcon(AtelierIcons.HeartFilled, 14, Brushes.White, Brushes.Transparent, 1.7);
        heartButton = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 10, 0),
            Background = Frozen(Color.FromArgb(0x98, 0x0B, 0x10, 0x1E)),
            BorderBrush = Frozen(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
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

        Child = new Grid { Children = { image, caption, celPunch, heartButton, roundedRim, chamferRim } };
        AutomationProperties.SetAutomationId(this, "AtelierTile");
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Cancel();
        SizeChanged += (_, e) => UpdateGeometry(e.NewSize);
        MouseEnter += (_, _) => Hover(true);
        MouseLeave += (_, _) => Hover(false);
        GotKeyboardFocus += (_, _) => Hover(true);
        LostKeyboardFocus += (_, _) => Hover(IsMouseOver);
        MouseLeftButtonUp += (_, e) =>
        {
            Open();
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
        if (!IsLoaded || Data is not { } slot) return;
        var piece = slot.Piece;
        badgeText.Text = slot.Badge;
        badgeText.Visibility = string.IsNullOrWhiteSpace(slot.Badge) ? Visibility.Collapsed : Visibility.Visible;
        captionText.Text = piece.Author.Length > 0 ? $"{piece.Author}　·　{piece.Width} × {piece.Height}" : $"{piece.Width} × {piece.Height}";
        AutomationProperties.SetName(this, captionText.Text);

        celPunch.Visibility = slot.Chamfered ? Visibility.Visible : Visibility.Collapsed;
        roundedRim.Visibility = slot.Chamfered ? Visibility.Collapsed : Visibility.Visible;
        chamferRim.Visibility = slot.Chamfered ? Visibility.Visible : Visibility.Collapsed;
        UpdateGeometry(RenderSize);
        RefreshFavorite();

        var token = (loading = new CancellationTokenSource()).Token;
        image.Source = null;
        image.Opacity = 0;
        try
        {
            image.Source = await AtelierThumbs.GetAsync(piece, slot.Edge, token);
            if (token.IsCancellationRequested) return;
            image.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
        {
        }
    }

    private void UpdateGeometry(Size size)
    {
        if (size.Width <= 2 || size.Height <= 2) return;
        bool chamfered = Data?.Chamfered ?? false;
        if (chamfered)
        {
            var geo = AtelierIcons.BuildChamferGeometry(size, 14);
            Clip = geo;
            chamferRim.Data = geo;
        }
        else
        {
            Clip = new RectangleGeometry(new Rect(size), 10, 10);
        }
    }

    private void ToggleFavorite()
    {
        if (Data is not { } slot) return;
        RaiseEvent(new AtelierEventArgs(AtelierEvents.FavoriteEvent, slot.Piece) { Source = this });
        RefreshFavorite();
        var pop = new DoubleAnimationUsingKeyFrames();
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.28, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110))));
        pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240))));
        heartScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        heartScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
    }

    private void ApplyHeartVisual()
    {
        heartPath.Stroke = isFavorite ? SakuraPink : Brushes.White;
        heartPath.Fill = isFavorite ? SakuraPink : Brushes.Transparent;
        heartButton.BorderBrush = isFavorite ? Frozen(Color.FromArgb(0x90, 0xFB, 0x72, 0x99)) : Frozen(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
        heartButton.Opacity = isFavorite || hovered ? 1 : 0;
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
        var time = TimeSpan.FromMilliseconds(on ? 240 : 180);
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.045 : 1, time) { EasingFunction = ease });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.045 : 1, time) { EasingFunction = ease });
        caption.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time) { EasingFunction = ease });
        roundedRim.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time) { EasingFunction = ease });
        chamferRim.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time) { EasingFunction = ease });
        heartButton.BeginAnimation(OpacityProperty, new DoubleAnimation(on || isFavorite ? 1 : 0, time) { EasingFunction = ease });
    }

    private void Open()
    {
        if (Data is { } slot) RaiseEvent(new AtelierEventArgs(AtelierEvents.OpenEvent, slot.Piece) { Source = this });
    }

    private static Brush BuildPrismBrush()
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromRgb(0x38, 0xBD, 0xF8), 0),
                new(Color.FromRgb(0x8B, 0x74, 0xFF), 0.5),
                new(Color.FromRgb(0xFB, 0x72, 0x99), 1),
            },
            new Point(0, 0),
            new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
