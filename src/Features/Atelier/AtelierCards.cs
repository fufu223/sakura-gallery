using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PrismShelf.Atelier;

/// <summary>方案 E 策展视觉主题卡：2px 墨线 + 3px 硬阴影 + 右上角黑底数字角标，选中态切樱绯。</summary>
public sealed class AtelierThemeCard : Border
{
    public static readonly DependencyProperty ThemeDataProperty = DependencyProperty.Register(
        nameof(ThemeData), typeof(object), typeof(AtelierThemeCard), new PropertyMetadata(null, (d, _) => ((AtelierThemeCard)d).Reload()));

    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
        nameof(IsSelected), typeof(bool), typeof(AtelierThemeCard), new PropertyMetadata(false, (d, _) => ((AtelierThemeCard)d).UpdateSelection()));

    private readonly Border shadow = new() { CornerRadius = new CornerRadius(4) };
    private readonly Border cardFrame = new();
    private readonly Image cover = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform zoom = new(1, 1);
    private readonly TranslateTransform lift = new(0, 0);
    private readonly Border scrim = new();
    private readonly TextBlock titleText = new() { FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White };
    private readonly TextBlock countText = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White, FontFamily = new FontFamily("Consolas") };
    private CancellationTokenSource? loading;
    private bool hovered;

    public AtelierThemeCard()
    {
        Width = 170;
        Height = 84;
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ClipToBounds = false;
        Cursor = Cursors.Hand;

        cover.RenderTransform = zoom;
        RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);

        scrim.Background = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromArgb(0x0A, 0x10, 0x1A, 0x32), 0),
                new(Color.FromArgb(0xD8, 0x0E, 0x16, 0x2C), 0.96),
            },
            new Point(0.5, 0),
            new Point(0.5, 1));

        var countPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 6, 6, 0),
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(2),
            Background = Frozen(Color.FromArgb(0xE6, 0x14, 0x19, 0x26)),
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1),
            Child = countText,
        };

        titleText.VerticalAlignment = VerticalAlignment.Bottom;
        titleText.Margin = new Thickness(10, 0, 10, 8);

        cardFrame.CornerRadius = new CornerRadius(4);
        cardFrame.BorderThickness = new Thickness(2);
        cardFrame.Background = Frozen(Color.FromRgb(0x16, 0x20, 0x35));
        cardFrame.ClipToBounds = true;
        cardFrame.RenderTransform = lift;
        cardFrame.Margin = new Thickness(0, 0, 3, 3);
        cardFrame.Child = new Grid { Children = { cover, scrim, countPill, titleText } };
        cardFrame.SizeChanged += (_, e) => cardFrame.Clip = new RectangleGeometry(new Rect(e.NewSize), 4, 4);
        cardFrame.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");

        shadow.Margin = new Thickness(3, 3, 0, 0);
        shadow.SetResourceReference(Border.BackgroundProperty, "CelShadowBrush");
        Child = new Grid { Children = { shadow, cardFrame } };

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
            cardFrame.SetResourceReference(Border.BorderBrushProperty, "SakuraPink");
            shadow.SetResourceReference(Border.BackgroundProperty, "SakuraPink");
        }
        else if (hovered)
        {
            cardFrame.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
            shadow.SetResourceReference(Border.BackgroundProperty, "BrandBlue");
        }
        else
        {
            cardFrame.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
            shadow.SetResourceReference(Border.BackgroundProperty, "CelShadowBrush");
        }
    }

    private void Hover(bool on)
    {
        hovered = on;
        UpdateSelection();
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var time = TimeSpan.FromMilliseconds(160);
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.05 : 1, time) { EasingFunction = ease });
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.05 : 1, time) { EasingFunction = ease });
        lift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(on ? -2 : 0, time) { EasingFunction = ease });
        lift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(on ? -2 : 0, time) { EasingFunction = ease });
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

/// <summary>典藏目录三联拼贴封面卡：2px 墨线 + 4px 硬阴影，Hover 左上抬起 2px 且阴影切电光蓝。</summary>
public sealed class AtelierCollectionCard : Border
{
    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(object), typeof(AtelierCollectionCard), new PropertyMetadata(null, (d, _) => ((AtelierCollectionCard)d).Reload()));

    private readonly Border shadow = new() { CornerRadius = new CornerRadius(5) };
    private readonly Border frame = new();
    private readonly Image leadImg = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Image sub1Img = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly Image sub2Img = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly ScaleTransform leadZoom = new(1, 1);
    private readonly TranslateTransform cardLift = new(0, 0);
    private readonly TextBlock kindText = new() { FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly TextBlock countText = new() { FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly TextBlock numeralText = new() { FontSize = 12, FontFamily = new FontFamily("Consolas"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
    private readonly TextBlock titleText = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock bylineText = new() { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
    private CancellationTokenSource? loading;

    public AtelierCollectionCard()
    {
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ClipToBounds = false;
        Cursor = Cursors.Hand;

        numeralText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        bylineText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");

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
            Margin = new Thickness(8, 8, 0, 0),
            Padding = new Thickness(7, 3, 7, 3),
            CornerRadius = new CornerRadius(2),
            Background = Frozen(Color.FromArgb(0xE6, 0x14, 0x19, 0x26)),
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1),
            Child = kindText,
        };
        Grid.SetColumnSpan(kindPill, 3);

        var countPill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0),
            Padding = new Thickness(7, 3, 7, 3),
            CornerRadius = new CornerRadius(2),
            Background = Frozen(Color.FromArgb(0xE6, 0x14, 0x19, 0x26)),
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1),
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
        frame.CornerRadius = new CornerRadius(5);
        frame.BorderThickness = new Thickness(2);
        frame.ClipToBounds = true;
        frame.Margin = new Thickness(0, 0, 4, 4);
        frame.RenderTransform = cardLift;
        frame.Child = stack;
        frame.SetResourceReference(Border.BackgroundProperty, "CardBg");
        frame.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
        frame.SizeChanged += (_, e) => frame.Clip = new RectangleGeometry(new Rect(e.NewSize), 5, 5);

        shadow.Margin = new Thickness(4, 4, 0, 0);
        shadow.SetResourceReference(Border.BackgroundProperty, "CelShadowBrush");
        Child = new Grid { Children = { shadow, frame } };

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
        var time = TimeSpan.FromMilliseconds(160);
        leadZoom.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(on ? 1.04 : 1, time) { EasingFunction = ease });
        leadZoom.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(on ? 1.04 : 1, time) { EasingFunction = ease });
        cardLift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(on ? -2 : 0, time) { EasingFunction = ease });
        cardLift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(on ? -2 : 0, time) { EasingFunction = ease });
        shadow.SetResourceReference(Border.BackgroundProperty, on ? "BrandBlue" : "CelShadowBrush");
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
        BorderThickness = new Thickness(2);
        SetResourceReference(BorderBrushProperty, "CelBorderBrush");
        SetResourceReference(BackgroundProperty, "CardSoftBg");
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
}
