using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace PrismShelf.Atelier;

/// <summary>策展视觉主题卡片，展示主题代表作、柔和底部渐隐与收录计数。</summary>
public sealed class AtelierThemeCard : Border
{
    public static readonly DependencyProperty ThemeDataProperty = DependencyProperty.Register(
        nameof(ThemeData), typeof(object), typeof(AtelierThemeCard), new PropertyMetadata(null, (d, _) => ((AtelierThemeCard)d).Reload()));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(AtelierThemeCard), new PropertyMetadata(false, (d, _) => ((AtelierThemeCard)d).UpdateSelection()));

    private static readonly Brush BrandBlue = Frozen(Color.FromRgb(0x3B, 0x7E, 0xFF));
    private static readonly Brush BrandSky = Frozen(Color.FromRgb(0x62, 0xA8, 0xF5));
    private static readonly Brush GlassRim = Frozen(Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));
    private static readonly Effect CardShadow = FrozenEffect(Color.FromRgb(0x1F, 0x2E, 0x56), 14, 4, 0.20);
    private readonly Border cardFrame = new();
    private readonly Image cover = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform zoom = new(1, 1);
    private readonly Border scrim = new();
    private readonly TextBlock titleText = new() { FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    private readonly TextBlock countText = new() { FontSize = 11, Foreground = Frozen(Color.FromRgb(0xE8, 0xF1, 0xFC)) };
    private CancellationTokenSource? loading;
    private bool hovered;

    public AtelierThemeCard()
    {
        Width = 170;
        Height = 84;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ClipToBounds = false;
        Effect = CardShadow;
        Cursor = Cursors.Hand;

        cover.RenderTransform = zoom;
        RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);

        scrim.Background = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x0A, 0x10, 0x1A, 0x32), 0),
                new(Color.FromArgb(0xCC, 0x0E, 0x16, 0x2C), 0.96),
            },
            new Point(0.5, 0),
            new Point(0.5, 1));

        var countPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(8),
            Background = Frozen(Color.FromArgb(0x88, 0x0D, 0x15, 0x26)),
            Child = countText,
        };

        titleText.VerticalAlignment = VerticalAlignment.Bottom;
        titleText.Margin = new Thickness(12, 0, 10, 10);

        cardFrame.CornerRadius = new CornerRadius(14);
        cardFrame.BorderThickness = new Thickness(1.2);
        cardFrame.BorderBrush = GlassRim;
        cardFrame.Background = Frozen(Color.FromRgb(0x16, 0x20, 0x35));
        cardFrame.ClipToBounds = true;
        cardFrame.Child = new Grid { Children = { cover, scrim, countPill, titleText } };
        cardFrame.SizeChanged += (_, e) => cardFrame.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        Child = cardFrame;

        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Cancel();
        MouseEnter += (_, _) => Hover(true);
        MouseLeave += (_, _) => Hover(false);
    }

    public object? ThemeData
    {
        get => GetValue(ThemeDataProperty);
        set => SetValue(ThemeDataProperty, value);
    }

    public bool IsSelected
    {
        get => (bool)GetValue(IsSelectedProperty);
        set => SetValue(IsSelectedProperty, value);
    }

    /// <inheritdoc/>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private async void Reload()
    {
        Cancel();
        UpdateSelection();
        if (!IsLoaded || ThemeData is not AtelierThemeCardModel model) return;

        titleText.Text = model.Title;
        countText.Text = model.Count.ToString();
        AutomationProperties.SetName(this, model.Title);

        var token = (loading = new CancellationTokenSource()).Token;
        cover.Source = null;
        cover.Opacity = 0;
        try
        {
            cover.Source = await AtelierThumbs.GetAsync(model.Cover, AtelierThumbs.Small, token);
            if (!token.IsCancellationRequested)
            {
                cover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
        {
        }
    }

    private void UpdateSelection()
    {
        if (IsSelected)
        {
            cardFrame.BorderBrush = BrandBlue;
            cardFrame.BorderThickness = new Thickness(2);
        }
        else if (hovered)
        {
            cardFrame.BorderBrush = BrandSky;
            cardFrame.BorderThickness = new Thickness(1.5);
        }
        else
        {
            cardFrame.BorderBrush = GlassRim;
            cardFrame.BorderThickness = new Thickness(1.2);
        }
    }

    private void Hover(bool on)
    {
        hovered = on;
        UpdateSelection();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.05 : 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.05 : 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
    }

    private void Cancel()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private static Effect FrozenEffect(Color color, double blur, double depth, double opacity)
    {
        var effect = new DropShadowEffect
        {
            Color = color,
            BlurRadius = blur,
            ShadowDepth = depth,
            Direction = 270,
            Opacity = opacity,
        };
        effect.Freeze();
        return effect;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>主题卡片视图模型。</summary>
internal sealed record AtelierThemeCardModel(
    string Id,
    string Title,
    string Subtitle,
    string AccentHex,
    AtelierPiece Cover,
    int Count,
    bool IsSelected)
{
    public string AutomationId => $"ThemeCard_{Id}";
}

/// <summary>典藏目录三联拼贴封面卡，固定 2:1 拼贴与简洁两行页脚。</summary>
public sealed class AtelierCollectionCard : Border
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(object), typeof(AtelierCollectionCard), new PropertyMetadata(null, (d, _) => ((AtelierCollectionCard)d).Reload()));

    private static readonly Brush BrandSky = Frozen(Color.FromRgb(0x62, 0xA8, 0xF5));
    private readonly Image leadImg = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Image sub1Img = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly Image sub2Img = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly ScaleTransform leadZoom = new(1, 1);
    private readonly TranslateTransform cardLift = new(0, 0);
    private readonly Border rimOverlay = new() { CornerRadius = new CornerRadius(14), BorderBrush = BrandSky, BorderThickness = new Thickness(1.2), Opacity = 0, IsHitTestVisible = false };
    private readonly TextBlock kindText = new() { FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    private readonly TextBlock countText = new() { FontSize = 10.5, Foreground = Frozen(Color.FromRgb(0xE6, 0xF0, 0xFC)) };
    private readonly TextBlock numeralText = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
    private readonly TextBlock titleText = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock bylineText = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
    private CancellationTokenSource? loading;

    public AtelierCollectionCard()
    {
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "CardBg");
        SetResourceReference(BorderBrushProperty, "CardGlassBorder");
        numeralText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        bylineText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        RenderTransform = cardLift;

        leadImg.RenderTransform = leadZoom;
        RenderOptions.SetBitmapScalingMode(leadImg, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(sub1Img, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(sub2Img, BitmapScalingMode.HighQuality);

        // 统一 2:1 拼贴与 2px 内缝，图片区占卡片主体比例。
        var collage = new Grid { Height = 196, ClipToBounds = true };
        collage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        collage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        collage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leadBox = new Border { Background = Frozen(Color.FromRgb(0x16, 0x20, 0x35)), ClipToBounds = true, Child = leadImg };
        Grid.SetColumn(leadBox, 0);

        var sideGrid = new Grid();
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2) });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var sub1Box = new Border { Background = Frozen(Color.FromRgb(0x1A, 0x25, 0x3C)), ClipToBounds = true, Child = sub1Img };
        var sub2Box = new Border { Background = Frozen(Color.FromRgb(0x1E, 0x2A, 0x44)), ClipToBounds = true, Child = sub2Img };
        Grid.SetRow(sub1Box, 0);
        Grid.SetRow(sub2Box, 2);
        sideGrid.Children.Add(sub1Box);
        sideGrid.Children.Add(sub2Box);
        Grid.SetColumn(sideGrid, 2);

        var kindPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10, 10, 0, 0),
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(7),
            Background = Frozen(Color.FromArgb(0x8A, 0x0D, 0x15, 0x26)),
            Child = kindText,
        };
        Grid.SetColumnSpan(kindPill, 3);

        var countPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 10, 0),
            Padding = new Thickness(8, 3, 8, 3),
            CornerRadius = new CornerRadius(7),
            Background = Frozen(Color.FromArgb(0x8A, 0x0D, 0x15, 0x26)),
            Child = countText,
        };
        Grid.SetColumnSpan(countPill, 3);

        collage.Children.Add(leadBox);
        collage.Children.Add(sideGrid);
        collage.Children.Add(kindPill);
        collage.Children.Add(countPill);

        var titleRow = new DockPanel();
        DockPanel.SetDock(numeralText, Dock.Left);
        titleRow.Children.Add(numeralText);
        titleRow.Children.Add(titleText);

        var footer = new StackPanel
        {
            Margin = new Thickness(14, 11, 14, 12),
            Children = { titleRow, bylineText },
        };

        var stack = new StackPanel { Children = { collage, footer } };
        Child = new Grid { Children = { stack, rimOverlay } };

        SizeChanged += (_, e) => Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Cancel();
        MouseEnter += (_, _) => Hover(true);
        MouseLeave += (_, _) => Hover(false);
    }

    public object? Model
    {
        get => GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    /// <inheritdoc/>
    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);

    private async void Reload()
    {
        Cancel();
        if (!IsLoaded || Model is not CollectionCardModel card) return;
        numeralText.Text = card.Chapter.Numeral;
        kindText.Text = card.Chapter.Kind;
        countText.Text = card.CountLabel;
        titleText.Text = card.Chapter.Title;
        bylineText.Text = card.Chapter.Byline;
        AutomationProperties.SetName(this, card.Chapter.Title);

        var token = (loading = new CancellationTokenSource()).Token;
        leadImg.Source = null;
        sub1Img.Source = null;
        sub2Img.Source = null;
        leadImg.Opacity = 0;
        sub1Img.Opacity = 0;
        sub2Img.Opacity = 0;

        await LoadThumb(leadImg, card.Lead, AtelierThumbs.Small, token);
        if (card.Sub1 is not null) await LoadThumb(sub1Img, card.Sub1, AtelierThumbs.Small, token);
        if (card.Sub2 is not null) await LoadThumb(sub2Img, card.Sub2, AtelierThumbs.Small, token);
    }

    private static async Task LoadThumb(Image target, AtelierPiece piece, int edge, CancellationToken token)
    {
        try
        {
            var bmp = await AtelierThumbs.GetAsync(piece, edge, token);
            if (!token.IsCancellationRequested)
            {
                target.Source = bmp;
                target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
        {
        }
    }

    private void Hover(bool on)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(180);
        leadZoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.04 : 1, time) { EasingFunction = ease });
        leadZoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.04 : 1, time) { EasingFunction = ease });
        cardLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(on ? -2 : 0, time) { EasingFunction = ease });
        rimOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time) { EasingFunction = ease });
    }

    private void Cancel()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>灵感探索路由的画师圆形头像。</summary>
public sealed class AtelierArtistAvatar : Border
{
    public static readonly DependencyProperty ArtistProperty = DependencyProperty.Register(
        nameof(Artist), typeof(object), typeof(AtelierArtistAvatar), new PropertyMetadata(null, (d, _) => ((AtelierArtistAvatar)d).Reload()));

    private readonly Image avatar = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private CancellationTokenSource? loading;

    public AtelierArtistAvatar()
    {
        Width = 36;
        Height = 36;
        CornerRadius = new CornerRadius(18);
        BorderThickness = new Thickness(1.4);
        BorderBrush = Frozen(Color.FromArgb(0x66, 0x62, 0xA8, 0xF5));
        Background = Frozen(Color.FromRgb(0x18, 0x24, 0x3B));
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(avatar, BitmapScalingMode.HighQuality);
        Child = avatar;
        SizeChanged += (_, e) => Clip = new EllipseGeometry(new Point(e.NewSize.Width / 2, e.NewSize.Height / 2), e.NewSize.Width / 2, e.NewSize.Height / 2);
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Cancel();
    }

    public object? Artist
    {
        get => GetValue(ArtistProperty);
        set => SetValue(ArtistProperty, value);
    }

    private async void Reload()
    {
        Cancel();
        if (!IsLoaded || Artist is not AtelierPiece piece) return;
        var token = (loading = new CancellationTokenSource()).Token;
        avatar.Source = null;
        avatar.Opacity = 0;
        try
        {
            avatar.Source = await AtelierThumbs.GetAsync(piece, AtelierThumbs.Small, token);
            if (!token.IsCancellationRequested) avatar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
        {
        }
    }

    private void Cancel()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
