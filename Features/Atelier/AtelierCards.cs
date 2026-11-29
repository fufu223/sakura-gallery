using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PrismShelf.Atelier;

/// <summary>策展视觉主题卡片，展示主题代表作、渐变光膜与收录数量。</summary>
public sealed class AtelierThemeCard : Border
{
    public static readonly DependencyProperty ThemeDataProperty = DependencyProperty.Register(
        nameof(ThemeData), typeof(object), typeof(AtelierThemeCard), new PropertyMetadata(null, (d, _) => ((AtelierThemeCard)d).Reload()));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(AtelierThemeCard), new PropertyMetadata(false, (d, _) => ((AtelierThemeCard)d).UpdateSelection()));

    private static readonly Brush PrismRim = BuildPrismBrush();
    private readonly Image cover = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform zoom = new(1, 1);
    private readonly Border accentScrim = new();
    private readonly TextBlock subText = new() { FontSize = 10, FontWeight = FontWeights.SemiBold, Foreground = Frozen(Color.FromRgb(0xD8, 0xE7, 0xFF)) };
    private readonly TextBlock titleText = new() { FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brushes.White, Margin = new Thickness(0, 2, 0, 0) };
    private readonly TextBlock countText = new() { FontSize = 11, Foreground = Frozen(Color.FromRgb(0xE2, 0xEC, 0xFC)) };
    private readonly Border dot = new() { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
    private CancellationTokenSource? loading;

    public AtelierThemeCard()
    {
        Width = 174;
        Height = 84;
        CornerRadius = new CornerRadius(12);
        BorderThickness = new Thickness(1.6);
        BorderBrush = Frozen(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
        Background = Frozen(Color.FromRgb(0x13, 0x1A, 0x2C));
        ClipToBounds = true;
        Cursor = Cursors.Hand;

        cover.RenderTransform = zoom;
        RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);

        var countPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(8),
            Background = Frozen(Color.FromArgb(0x90, 0x0A, 0x0F, 0x1C)),
            Child = countText,
        };

        var labelStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(12, 0, 10, 9),
            Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Children = { dot, subText } },
                titleText,
            },
        };

        Child = new Grid { Children = { cover, accentScrim, countPill, labelStack } };
        SizeChanged += (_, e) => Clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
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
        if (!IsLoaded || ThemeData is null) return;

        AtelierPiece? piece = null;
        string title = "";
        string sub = "";
        string accentHex = "#38BDF8";
        int count = 0;

        if (ThemeData is AtelierThemeCardModel model)
        {
            piece = model.Cover;
            title = model.Title;
            sub = model.Subtitle;
            accentHex = model.AccentHex;
            count = model.Count;
        }

        if (piece is null) return;
        titleText.Text = title;
        subText.Text = sub;
        countText.Text = count.ToString();
        AutomationProperties.SetName(this, title);

        var accentColor = (Color)ColorConverter.ConvertFromString(accentHex);
        dot.Background = Frozen(accentColor);
        accentScrim.Background = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x52, accentColor.R, accentColor.G, accentColor.B), 0),
                new(Color.FromArgb(0xD8, 0x0A, 0x0F, 0x1D), 0.92),
            },
            new Point(0.8, 0),
            new Point(0.15, 1));

        var token = (loading = new CancellationTokenSource()).Token;
        cover.Source = null;
        cover.Opacity = 0;
        try
        {
            cover.Source = await AtelierThumbs.GetAsync(piece, AtelierThumbs.Small, token);
            if (!token.IsCancellationRequested)
            {
                cover.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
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
        BorderBrush = IsSelected ? PrismRim : Frozen(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
        BorderThickness = IsSelected ? new Thickness(2) : new Thickness(1.2);
    }

    private void Hover(bool on)
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.07 : 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.07 : 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void Cancel()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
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

/// <summary>典藏目录三联拼贴封面卡，异步加载 1 主 + 2 副图。</summary>
public sealed class AtelierCollectionCard : Border
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(object), typeof(AtelierCollectionCard), new PropertyMetadata(null, (d, _) => ((AtelierCollectionCard)d).Reload()));

    private static readonly Brush PrismRim = BuildPrismBrush();
    private readonly Image leadImg = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Image sub1Img = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly Image sub2Img = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly ScaleTransform leadZoom = new(1, 1);
    private readonly Border rimOverlay = new() { CornerRadius = new CornerRadius(14), BorderBrush = PrismRim, BorderThickness = new Thickness(1.6), Opacity = 0, IsHitTestVisible = false };
    private readonly TextBlock numeralText = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Frozen(Color.FromRgb(0x38, 0xBD, 0xF8)) };
    private readonly TextBlock kindText = new() { FontSize = 10.5, Foreground = Frozen(Color.FromRgb(0xE2, 0xEC, 0xFC)), Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextBlock titleText = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock bylineText = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
    private CancellationTokenSource? loading;

    public AtelierCollectionCard()
    {
        CornerRadius = new CornerRadius(14);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "CardBg");
        SetResourceReference(BorderBrushProperty, "Hairline");
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        bylineText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        ClipToBounds = true;
        Cursor = Cursors.Hand;

        leadImg.RenderTransform = leadZoom;
        RenderOptions.SetBitmapScalingMode(leadImg, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(sub1Img, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(sub2Img, BitmapScalingMode.HighQuality);

        var collage = new Grid { Height = 176, ClipToBounds = true };
        collage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.85, GridUnitType.Star) });
        collage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        collage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var leadBox = new Border { Background = Frozen(Color.FromRgb(0x12, 0x18, 0x28)), ClipToBounds = true, Child = leadImg };
        Grid.SetColumn(leadBox, 0);

        var sideGrid = new Grid();
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
        sideGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var sub1Box = new Border { Background = Frozen(Color.FromRgb(0x16, 0x1E, 0x32)), ClipToBounds = true, Child = sub1Img };
        var sub2Box = new Border { Background = Frozen(Color.FromRgb(0x1A, 0x23, 0x38)), ClipToBounds = true, Child = sub2Img };
        Grid.SetRow(sub1Box, 0);
        Grid.SetRow(sub2Box, 2);
        sideGrid.Children.Add(sub1Box);
        sideGrid.Children.Add(sub2Box);
        Grid.SetColumn(sideGrid, 2);

        var badge = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(10, 10, 0, 0),
            Padding = new Thickness(9, 4, 9, 4),
            CornerRadius = new CornerRadius(8),
            Background = Frozen(Color.FromArgb(0xB8, 0x0A, 0x0F, 0x1D)),
            BorderBrush = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { numeralText, kindText } },
        };
        Grid.SetColumnSpan(badge, 3);

        collage.Children.Add(leadBox);
        collage.Children.Add(sideGrid);
        collage.Children.Add(badge);

        var footer = new StackPanel
        {
            Margin = new Thickness(14, 12, 14, 14),
            Children = { titleText, bylineText },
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
                target.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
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
        var time = TimeSpan.FromMilliseconds(200);
        leadZoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.05 : 1, time) { EasingFunction = ease });
        leadZoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.05 : 1, time) { EasingFunction = ease });
        rimOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(on ? 1 : 0, time) { EasingFunction = ease });
    }

    private void Cancel()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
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

/// <summary>灵感探索路由的画师圆形头像卡。</summary>
public sealed class AtelierArtistAvatar : Border
{
    public static readonly DependencyProperty ArtistProperty = DependencyProperty.Register(
        nameof(Artist), typeof(object), typeof(AtelierArtistAvatar), new PropertyMetadata(null, (d, _) => ((AtelierArtistAvatar)d).Reload()));

    private readonly Image avatar = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private CancellationTokenSource? loading;

    public AtelierArtistAvatar()
    {
        Width = 60;
        Height = 60;
        CornerRadius = new CornerRadius(30);
        BorderThickness = new Thickness(1.6);
        BorderBrush = Frozen(Color.FromArgb(0x66, 0x38, 0xBD, 0xF8));
        Background = Frozen(Color.FromRgb(0x16, 0x1D, 0x2F));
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
            if (!token.IsCancellationRequested) avatar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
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
