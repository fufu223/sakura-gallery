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
/// 方案 E 漫画分镜画片：2px 墨线 + 4px 实色硬阴影 + 左上角黑底白边 #postId 标牌 +
/// 底部高对比渐变题签 + 右上角圆形收藏红心。斜切透卡模式沿用同一结构并切 45° 斜角。
/// </summary>
public sealed class PieceTile : Border
{
    /// <summary>图块的排版数据，类型为内部 <c>TileSlot</c>。</summary>
    public static readonly DependencyProperty SlotProperty = DependencyProperty.Register(
        nameof(Slot), typeof(object), typeof(PieceTile), new PropertyMetadata(null, (d, _) => ((PieceTile)d).Reload()));

    internal static Func<string, bool>? FavoriteLookup { get; set; }

    private static readonly Brush Placeholder = Frozen(Color.FromRgb(0x1B, 0x24, 0x3D));
    private static readonly Brush SakuraPink = Frozen(Color.FromRgb(0xFF, 0x3B, 0x7F));
    private static readonly Brush White = Brushes.White;

    private readonly Grid contentHost = new();
    private readonly Border roundedShadow = new() { CornerRadius = new CornerRadius(4) };
    private readonly Path chamferShadow = new() { IsHitTestVisible = false };
    private readonly Border roundedRim = new() { BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), IsHitTestVisible = false };
    private readonly Path chamferRim = new() { StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Image image = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform zoom = new(1, 1);
    private readonly TranslateTransform lift = new(0, 0);
    private readonly Border caption = new() { VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Padding = new Thickness(12, 34, 12, 10) };
    private readonly TextBlock titleText = new() { Foreground = Brushes.White, FontSize = 12.5, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 2) };
    private readonly TextBlock metaText = new() { Foreground = Frozen(Color.FromRgb(0xDC, 0xE6, 0xF8)), FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock postIdText = new() { Foreground = Brushes.White, FontFamily = new FontFamily("Consolas"), FontSize = 10, FontWeight = FontWeights.Bold };
    private readonly Border heartButton;
    private readonly Path heartPath;
    private readonly ScaleTransform heartScale = new(1, 1);
    private CancellationTokenSource? loading;
    private bool hovered;
    private bool isFavorite;

    public PieceTile()
    {
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ClipToBounds = false;
        Cursor = Cursors.Hand;
        Focusable = true;
        FocusVisualStyle = null;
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

        var postBadge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 8, 0, 0),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(2),
            Background = Frozen(Color.FromArgb(0xE6, 0x14, 0x19, 0x26)),
            BorderBrush = Frozen(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Child = postIdText,
        };

        heartPath = AtelierIcons.CreateIcon(AtelierIcons.HeartFilled, 14, Brushes.White, Brushes.Transparent, 1.7);
        heartButton = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Background = Frozen(Color.FromArgb(0xCC, 0x14, 0x19, 0x26)),
            BorderBrush = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1.5),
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

        contentHost.Margin = new Thickness(0, 0, 4, 4);
        contentHost.RenderTransform = lift;
        contentHost.Children.Add(image);
        contentHost.Children.Add(caption);
        contentHost.Children.Add(postBadge);
        contentHost.Children.Add(heartButton);
        contentHost.Children.Add(roundedRim);
        contentHost.Children.Add(chamferRim);

        roundedShadow.SetResourceReference(BackgroundProperty, "CelShadowBrush");
        roundedShadow.Margin = new Thickness(4, 4, 0, 0);
        chamferShadow.SetResourceReference(Shape.FillProperty, "CelShadowBrush");
        chamferShadow.Margin = new Thickness(4, 4, 0, 0);
        roundedRim.SetResourceReference(BorderBrushProperty, "CelBorderBrush");
        chamferRim.SetResourceReference(Shape.StrokeProperty, "CelBorderBrush");

        Child = new Grid { Children = { roundedShadow, chamferShadow, contentHost } };
        AutomationProperties.SetAutomationId(this, "AtelierTile");
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Cancel();
        contentHost.SizeChanged += (_, e) => UpdateGeometry(e.NewSize);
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
        titleText.Text = string.IsNullOrWhiteSpace(slot.Badge) ? AtelierCatalog.Describe(piece.Group).Title : slot.Badge;
        metaText.Text = piece.Author.Length > 0 ? $"{piece.Author}　·　{piece.Width} × {piece.Height}" : $"{piece.Width} × {piece.Height}";
        postIdText.Text = $"#{piece.PostId}";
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

    private void UpdateGeometry(Size size)
    {
        if (size.Width <= 2 || size.Height <= 2) return;
        bool chamfered = Data?.Chamfered ?? false;
        roundedShadow.Visibility = chamfered ? Visibility.Collapsed : Visibility.Visible;
        chamferShadow.Visibility = chamfered ? Visibility.Visible : Visibility.Collapsed;
        roundedRim.Visibility = chamfered ? Visibility.Collapsed : Visibility.Visible;
        chamferRim.Visibility = chamfered ? Visibility.Visible : Visibility.Collapsed;
        if (chamfered)
        {
            var geo = AtelierIcons.BuildChamferGeometry(size, 14);
            contentHost.Clip = geo;
            chamferRim.Data = geo;
            chamferShadow.Data = geo;
        }
        else
        {
            contentHost.Clip = new RectangleGeometry(new Rect(size), 4, 4);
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
            heartPath.Stroke = SakuraPink;
            heartPath.Fill = SakuraPink;
            heartButton.Background = Brushes.White;
            heartButton.BorderBrush = SakuraPink;
        }
        else
        {
            heartPath.Stroke = White;
            heartPath.Fill = Brushes.Transparent;
            heartButton.Background = Frozen(Color.FromArgb(0xCC, 0x14, 0x19, 0x26));
            heartButton.BorderBrush = Frozen(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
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
        var time = TimeSpan.FromMilliseconds(on ? 180 : 140);
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.035 : 1, time) { EasingFunction = ease });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.035 : 1, time) { EasingFunction = ease });
        lift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(on ? -2 : 0, time) { EasingFunction = ease });
        lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(on ? -2 : 0, time) { EasingFunction = ease });
        roundedShadow.SetResourceReference(BackgroundProperty, on ? "BrandBlue" : "CelShadowBrush");
        chamferShadow.SetResourceReference(Shape.FillProperty, on ? "BrandBlue" : "CelShadowBrush");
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
