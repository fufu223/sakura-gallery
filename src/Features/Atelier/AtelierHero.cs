using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PrismShelf.Atelier;

/// <summary>
/// V009 · 雅集流光展厅 Hero 扉页：左侧纯净圆角原画视窗，右侧策展 eyebrow、衬线标题、
/// 简述、立即鉴赏与收藏按钮及切幕编号。
/// </summary>
public sealed class AtelierHero : Border
{
    /// <summary>绑定的 <c>HeroFlowItem</c> 模型。</summary>
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(object), typeof(AtelierHero), new PropertyMetadata(null, (d, _) => ((AtelierHero)d).ApplyItem()));

    private static readonly FontFamily DisplayFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Noto Serif SC, Microsoft YaHei UI");
    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly Geometry PlayTriangle = Geometry.Parse("M 7,5 L 18,12 L 7,19 Z");

    private readonly Border card = new();
    private readonly Grid stageHost = new();
    private readonly Border stageClip = new() { ClipToBounds = true };
    private readonly Image backImage = new() { Stretch = Stretch.UniformToFill };
    private readonly Image frontImage = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly TextBlock cutNoText = new() { FontFamily = MonoFont, FontSize = 11, FontWeight = FontWeights.Bold, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly TextBlock titleText = new() { FontFamily = DisplayFont, FontSize = 26, FontWeight = FontWeights.Bold, LineHeight = 33, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 68 };
    private readonly TextBlock descText = new() { FontSize = 12.5, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button openButton;
    private readonly Button favButton;
    private readonly Path favIcon;
    private readonly TextBlock favLabel = new() { Text = "收藏", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button prevButton;
    private readonly Button nextButton;
    private readonly StackPanel cutBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
    private readonly List<(Button Button, TextBlock Label)> cutButtons = [];
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(7) };

    private IReadOnlyList<AtelierFeatured> slides = [];
    private int slideIndex;
    private string? activePath;
    private CancellationTokenSource? loading;

    public AtelierHero()
    {
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ClipToBounds = false;

        RenderOptions.SetBitmapScalingMode(backImage, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(frontImage, BitmapScalingMode.HighQuality);

        // 左侧纯净圆角原画视窗：使用统一占位表面令牌与冻结裁剪几何。
        stageClip.CornerRadius = new CornerRadius(12);
        stageClip.SetResourceReference(Border.BackgroundProperty, "PlaceholderSurfaceBrush");
        stageClip.SizeChanged += (_, e) =>
        {
            var clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
            clip.Freeze();
            stageClip.Clip = clip;
        };
        stageClip.Child = new Grid { Children = { backImage, frontImage } };
        stageHost.Children.Add(stageClip);
        stageHost.MinHeight = 250;

        prevButton = CreateChevronButton(AtelierIcons.ChevronLeft, "AtelierHeroPrev", "上一幅推荐", HorizontalAlignment.Left);
        prevButton.Click += (_, _) => Step(-1);
        nextButton = CreateChevronButton(AtelierIcons.ChevronRight, "AtelierHeroNext", "下一幅推荐", HorizontalAlignment.Right);
        nextButton.Click += (_, _) => Step(1);
        stageHost.Children.Add(prevButton);
        stageHost.Children.Add(nextButton);

        // 左侧雅致留白编排扉页：轻 eyebrow + 衬线标题 + 简述 + 主/软双胶囊 + 切幕小钮。
        cutNoText.FontSize = 11;
        cutNoText.LineHeight = 16;
        cutNoText.SetResourceReference(TextBlock.ForegroundProperty, "BrandBlue");
        cutNoText.Margin = new Thickness(0, 0, 0, 8);
        titleText.FontSize = 26;
        titleText.LineHeight = 33;
        titleText.MaxHeight = 68;
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        titleText.Margin = new Thickness(0, 0, 0, 8);
        descText.FontSize = 12.5;
        descText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        descText.Margin = new Thickness(0, 0, 0, 4);

        openButton = CreateOpenButton();
        openButton.Click += (_, _) => OpenCurrent();
        favIcon = AtelierIcons.CreateIcon(AtelierIcons.HeartFilled, 14, null, Brushes.Transparent, 1.7);
        favButton = CreateFavButton();
        favButton.Click += (_, _) => ToggleCurrentFavorite();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        actions.Children.Add(openButton);
        actions.Children.Add(favButton);

        cutBar.Margin = new Thickness(0, 16, 0, 0);
        var left = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 4, 4, 4),
            Children = { cutNoText, titleText, descText, actions, cutBar },
        };

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.45, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star), MinWidth = 280 });
        Grid.SetColumn(stageHost, 0);
        split.Children.Add(stageHost);
        Grid.SetColumn(left, 2);
        split.Children.Add(left);

        card.Padding = new Thickness(12, 12, 20, 12);
        card.CornerRadius = new CornerRadius(16);
        card.BorderThickness = new Thickness(1);
        card.SetResourceReference(Border.BackgroundProperty, "CardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "Hairline");
        card.Child = split;

        Child = card;

        timer.Tick += (_, _) => Step(1);
        MouseEnter += (_, _) => timer.Stop();
        MouseLeave += (_, _) => RestartTimer();
        Loaded += (_, _) =>
        {
            ApplyItem();
            RestartTimer();
        };
        Unloaded += (_, _) =>
        {
            timer.Stop();
            CancelLoad();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) RestartTimer();
            else timer.Stop();
        };
    }

    public object? Item
    {
        get => GetValue(ItemProperty);
        set => SetValue(ItemProperty, value);
    }

    /// <summary>同步刷新 Hero 当前画作的收藏红心状态。</summary>
    public void RefreshFavorite()
    {
        if (slides.Count == 0) return;
        bool fav = PieceTile.FavoriteLookup?.Invoke(slides[slideIndex].Piece.FilePath) ?? false;
        if (fav)
        {
            favIcon.SetResourceReference(Shape.StrokeProperty, "SakuraPink");
            favIcon.SetResourceReference(Shape.FillProperty, "SakuraPink");
        }
        else
        {
            favIcon.SetResourceReference(Shape.StrokeProperty, "InkPrimary");
            favIcon.Fill = Brushes.Transparent;
        }
        favLabel.Text = fav ? "已收藏" : "收藏";
    }

    private HeroFlowItem? Data => Item as HeroFlowItem;

    private void ApplyItem()
    {
        if (Data is not { } data) return;
        bool sameSlides = slides.Count == data.Slides.Count &&
            (slides.Count == 0 || (slides[0].Piece.FilePath == data.Slides[0].Piece.FilePath && slides[^1].Piece.FilePath == data.Slides[^1].Piece.FilePath));
        slides = data.Slides;
        if (!sameSlides)
        {
            slideIndex = 0;
            activePath = null;
            BuildCutBar();
        }
        else if (slideIndex >= slides.Count)
        {
            slideIndex = 0;
        }

        bool multi = slides.Count > 1;
        prevButton.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        nextButton.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        cutBar.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        ShowSlide(animate: false);
        RestartTimer();
    }

    private void BuildCutBar()
    {
        cutBar.Children.Clear();
        cutButtons.Clear();
        for (int i = 0; i < slides.Count; i++)
        {
            int target = i;
            var label = new TextBlock { Text = $"{i + 1:00}", FontFamily = MonoFont, FontSize = 11.5, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var button = new Button
            {
                Width = 34,
                Height = 24,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(0),
                Content = label,
                Cursor = Cursors.Hand,
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "SegmentChipButton");
            AutomationProperties.SetAutomationId(button, $"AtelierHeroCut_{i}");
            button.Click += (_, _) =>
            {
                slideIndex = target;
                ShowSlide(animate: true);
                RestartTimer();
            };
            cutButtons.Add((button, label));
            cutBar.Children.Add(button);
        }
    }

    private void Step(int delta)
    {
        if (slides.Count <= 1) return;
        slideIndex = (slideIndex + delta + slides.Count) % slides.Count;
        ShowSlide(animate: true);
        RestartTimer();
    }

    private async void ShowSlide(bool animate)
    {
        if (slides.Count == 0) return;
        var current = slides[slideIndex];
        var piece = current.Piece;
        var chapter = current.Chapter;

        cutNoText.Text = $"CURATED · {slideIndex + 1:00}";
        titleText.Text = chapter.Title;
        titleText.ToolTip = chapter.Title;
        descText.Text = $"{(piece.Author.Length > 0 ? piece.Author : chapter.Byline)} · {piece.Width} × {piece.Height} · {chapter.Kind}";
        descText.ToolTip = descText.Text;
        RefreshFavorite();
        UpdateCutHighlights();

        if (!IsLoaded || activePath == piece.FilePath) return;
        activePath = piece.FilePath;
        CancelLoad();
        var token = (loading = new CancellationTokenSource()).Token;
        try
        {
            var bmp = await AtelierThumbs.GetAsync(piece, AtelierThumbs.Large, token);
            if (token.IsCancellationRequested) return;
            backImage.Source = frontImage.Source ?? bmp;
            frontImage.Source = bmp;
            if (animate)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                frontImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
            }
            else
            {
                frontImage.BeginAnimation(OpacityProperty, null);
                frontImage.Opacity = 1;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
        {
        }
    }

    private void UpdateCutHighlights()
    {
        for (int i = 0; i < cutButtons.Count; i++)
        {
            bool active = i == slideIndex;
            cutButtons[i].Button.Tag = active ? "active" : null;
            cutButtons[i].Label.SetResourceReference(TextBlock.ForegroundProperty, active ? "CanvasBg" : "InkMuted");
        }
    }

    private void OpenCurrent()
    {
        if (slides.Count == 0) return;
        RaiseEvent(new AtelierEventArgs(AtelierEvents.OpenEvent, slides[slideIndex].Piece) { Source = this });
    }

    private void ToggleCurrentFavorite()
    {
        if (slides.Count == 0) return;
        RaiseEvent(new AtelierEventArgs(AtelierEvents.FavoriteEvent, slides[slideIndex].Piece) { Source = this });
        RefreshFavorite();
    }

    private void RestartTimer()
    {
        timer.Stop();
        if (IsLoaded && IsVisible && slides.Count > 1 && !IsMouseOver) timer.Start();
    }

    private void CancelLoad()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private Button CreateOpenButton()
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var play = AtelierIcons.CreateIcon(PlayTriangle, 10, null, null, 0);
        play.SetResourceReference(Shape.FillProperty, "BrandInk");
        stack.Children.Add(play);
        stack.Children.Add(new TextBlock
        {
            Text = "立即鉴赏",
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Content = stack,
            Padding = new Thickness(16, 8, 18, 8),
            Cursor = Cursors.Hand,
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "PrimaryActionButton");
        AutomationProperties.SetAutomationId(button, "AtelierHeroOpen");
        return button;
    }

    private Button CreateFavButton()
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(favIcon);
        stack.Children.Add(favLabel);

        var button = new Button
        {
            Content = stack,
            Padding = new Thickness(14, 8, 16, 8),
            Margin = new Thickness(10, 0, 0, 0),
            Cursor = Cursors.Hand,
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, "SegmentChipButton");
        AutomationProperties.SetAutomationId(button, "AtelierHeroFav");
        return button;
    }

    private static Button CreateChevronButton(Geometry icon, string automationId, string name, HorizontalAlignment align)
    {
        var button = new Button
        {
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = align == HorizontalAlignment.Left ? new Thickness(10, 0, 0, 0) : new Thickness(0, 0, 10, 0),
            Cursor = Cursors.Hand,
            Content = AtelierIcons.CreateIcon(icon, 13, Brushes.White, null, 2),
            Background = Frozen(Color.FromArgb(0xCC, 0x14, 0x19, 0x26)),
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1.5),
        };
        AutomationProperties.SetAutomationId(button, automationId);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
