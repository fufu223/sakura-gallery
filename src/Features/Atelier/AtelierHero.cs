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
/// 方案 E · 赛璐璐影棚的左右分栏官方设定集扉页：左侧 KEY VISUAL / 类别印章、CUT 编号、标题简介、
/// 立即鉴赏与收藏、ARTIST / SIZE / SCORE 参数表与切幕方块；右侧斜切原画视窗与 #postId 贴纸。
/// </summary>
public sealed class AtelierHero : Border
{
    /// <summary>绑定的 <c>HeroFlowItem</c> 模型。</summary>
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(object), typeof(AtelierHero), new PropertyMetadata(null, (d, _) => ((AtelierHero)d).ApplyItem()));

    /// <summary>当前主画面切换时触发，携带已加载的缩略图供背景环境光晕使用。</summary>
    public event EventHandler<BitmapSource?>? SlideChanged;

    private static readonly FontFamily DisplayFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Noto Serif SC, Microsoft YaHei UI");
    private static readonly FontFamily MonoFont = new("Consolas");
    private static readonly Brush StageBlack = Frozen(Color.FromRgb(0x14, 0x19, 0x26));
    private static readonly Geometry PlayTriangle = Geometry.Parse("M 7,5 L 18,12 L 7,19 Z");

    private readonly Border card = new();
    private readonly Grid stageHost = new();
    private readonly Border stageClip = new() { Background = StageBlack, ClipToBounds = true };
    private readonly Path stageRim = new() { StrokeThickness = 2, IsHitTestVisible = false, Fill = Brushes.Transparent };
    private readonly Image backImage = new() { Stretch = Stretch.UniformToFill };
    private readonly Image frontImage = new() { Stretch = Stretch.UniformToFill, Opacity = 0 };
    private readonly TextBlock stickerText = new() { FontFamily = MonoFont, FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly TextBlock kindStampText = new() { FontFamily = MonoFont, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
    private readonly TextBlock cutNoText = new() { FontFamily = MonoFont, FontSize = 40, FontWeight = FontWeights.Bold, LineHeight = 40, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly TextBlock titleText = new() { FontFamily = DisplayFont, FontSize = 24, FontWeight = FontWeights.Bold, LineHeight = 30, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 60 };
    private readonly TextBlock descText = new() { FontSize = 12, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock artistValue = new() { FontFamily = MonoFont, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock sizeValue = new() { FontFamily = MonoFont, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock scoreValue = new() { FontFamily = MonoFont, FontSize = 12, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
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

        // 右侧斜切原画视窗：左上 / 右下切角，2px 墨线沿切角描边。
        var sticker = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 12, 14, 0),
            Padding = new Thickness(8, 4, 8, 4),
            Background = StageBlack,
            BorderBrush = Brushes.White,
            BorderThickness = new Thickness(1.5),
            Child = stickerText,
        };
        stageClip.Child = new Grid { Children = { backImage, frontImage, sticker } };
        stageHost.Children.Add(stageClip);
        stageHost.Children.Add(stageRim);
        stageHost.MinHeight = 260;
        stageHost.SizeChanged += (_, e) => UpdateStageGeometry(e.NewSize);

        prevButton = CreateChevronButton(AtelierIcons.ChevronLeft, "AtelierHeroPrev", "上一幅推荐", HorizontalAlignment.Left);
        prevButton.Click += (_, _) => Step(-1);
        nextButton = CreateChevronButton(AtelierIcons.ChevronRight, "AtelierHeroNext", "下一幅推荐", HorizontalAlignment.Right);
        nextButton.Click += (_, _) => Step(1);
        stageHost.Children.Add(prevButton);
        stageHost.Children.Add(nextButton);

        // 左侧设定集文案。
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
        badgeRow.Children.Add(CreateStamp("KEY VISUAL", pink: false));
        badgeRow.Children.Add(CreateStamp(kindStampText, pink: true, margin: new Thickness(8, 0, 0, 0)));
        cutNoText.SetResourceReference(TextBlock.ForegroundProperty, "BrandBlue");
        cutNoText.Margin = new Thickness(0, 6, 0, 2);
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        titleText.Margin = new Thickness(0, 0, 0, 4);
        descText.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
        descText.Margin = new Thickness(0, 0, 0, 6);

        openButton = CreateOpenButton();
        openButton.Click += (_, _) => OpenCurrent();
        favIcon = AtelierIcons.CreateIcon(AtelierIcons.HeartFilled, 14, null, Brushes.Transparent, 1.7);
        favButton = CreateFavButton();
        favButton.Click += (_, _) => ToggleCurrentFavorite();
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(openButton);
        actions.Children.Add(favButton);

        var specs = new Border
        {
            BorderThickness = new Thickness(2),
            Margin = new Thickness(0, 10, 0, 0),
            Child = BuildSpecs(),
        };
        specs.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
        specs.SetResourceReference(Border.BackgroundProperty, "CardSoftBg");

        // 顶部信息区与底部操作/切幕区分行布局，确保任意长标题都不会挤压或裁切参数表与切幕按钮。
        var infoGroup = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Top,
            Children = { badgeRow, cutNoText, titleText, descText },
        };
        var footerGroup = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { actions, specs, cutBar },
        };
        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.Children.Add(infoGroup);
        Grid.SetRow(footerGroup, 1);
        left.Children.Add(footerGroup);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star), MinWidth = 300 });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.35, GridUnitType.Star) });
        split.Children.Add(left);
        Grid.SetColumn(stageHost, 2);
        split.Children.Add(stageHost);

        card.Padding = new Thickness(18);
        card.CornerRadius = new CornerRadius(6);
        card.BorderThickness = new Thickness(2);
        card.Margin = new Thickness(0, 0, 6, 6);
        card.SetResourceReference(Border.BackgroundProperty, "CardBg");
        card.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
        card.Child = split;

        var shadow = new Border { CornerRadius = new CornerRadius(6), Margin = new Thickness(6, 6, 0, 0) };
        shadow.SetResourceReference(Border.BackgroundProperty, "CelShadowBrush");

        Child = new Grid { Children = { shadow, card } };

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
                Width = 42,
                Height = 30,
                Margin = new Thickness(0, 0, 8, 0),
                Padding = new Thickness(0),
                Content = label,
                Cursor = Cursors.Hand,
                FocusVisualStyle = null,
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

        kindStampText.Text = chapter.Kind;
        cutNoText.Text = $"CUT {slideIndex + 1:00}";
        titleText.Text = chapter.Title;
        titleText.ToolTip = chapter.Title;
        descText.Text = $"{chapter.Byline} · {chapter.Kind}";
        descText.ToolTip = descText.Text;
        artistValue.Text = piece.Author.Length > 0 ? piece.Author : "个人典藏";
        artistValue.ToolTip = artistValue.Text;
        sizeValue.Text = $"{piece.Width}×{piece.Height}";
        sizeValue.ToolTip = sizeValue.Text;
        scoreValue.Text = piece.Score > 0 ? piece.Score.ToString() : "—";
        scoreValue.ToolTip = scoreValue.Text;
        stickerText.Text = $"#{piece.PostId}";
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
            SlideChanged?.Invoke(this, bmp);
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
            cutButtons[i].Label.SetResourceReference(TextBlock.ForegroundProperty, active ? "BrandInk" : "InkPrimary");
        }
    }

    private void UpdateStageGeometry(Size size)
    {
        if (size.Width <= 4 || size.Height <= 4) return;
        double cut = Math.Clamp(Math.Min(size.Width, size.Height) * 0.06, 14, 26);
        var geometry = BuildEditorialChamferGeometry(size, cut);
        stageClip.Clip = geometry;
        stageRim.Data = geometry;
        stageRim.SetResourceReference(Shape.StrokeProperty, "CelBorderBrush");
    }

    private static Geometry BuildEditorialChamferGeometry(Size size, double cut)
    {
        double w = Math.Max(4, size.Width);
        double h = Math.Max(4, size.Height);
        double c = Math.Clamp(cut, 2, Math.Min(w, h) * 0.3);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(c, 0), true, true);
            ctx.LineTo(new Point(w, 0), true, true);
            ctx.LineTo(new Point(w, h - c), true, true);
            ctx.LineTo(new Point(w - c, h), true, true);
            ctx.LineTo(new Point(0, h), true, true);
            ctx.LineTo(new Point(0, c), true, true);
        }
        geo.Freeze();
        return geo;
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
        if (IsLoaded && slides.Count > 1 && !IsMouseOver) timer.Start();
    }

    private void CancelLoad()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private static Grid CreateStamp(string text, bool pink, Thickness? margin = null) =>
        CreateStamp(new TextBlock { Text = text, FontFamily = MonoFont, FontSize = 10.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center }, pink, margin);

    private static Grid CreateStamp(TextBlock label, bool pink, Thickness? margin = null)
    {
        var main = new Border
        {
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(0, 0, 2, 2),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(2),
            Child = label,
        };
        main.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
        if (pink)
        {
            main.SetResourceReference(Border.BackgroundProperty, "SakuraPink");
            label.Foreground = Brushes.White;
        }
        else
        {
            main.SetResourceReference(Border.BackgroundProperty, "CelYellow");
            label.SetResourceReference(TextBlock.ForegroundProperty, "CelYellowInk");
        }
        var shadow = new Border { CornerRadius = new CornerRadius(2), Margin = new Thickness(2, 2, 0, 0) };
        shadow.SetResourceReference(Border.BackgroundProperty, "CelShadowBrush");
        var grid = new Grid { Margin = margin ?? new Thickness(0) };
        grid.Children.Add(shadow);
        grid.Children.Add(main);
        return grid;
    }

    private Grid BuildSpecs()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddSpecCell(grid, 0, "ARTIST", artistValue);
        AddSpecCell(grid, 2, "SIZE", sizeValue);
        AddSpecCell(grid, 4, "SCORE", scoreValue);
        return grid;
    }

    private static void AddSpecCell(Grid grid, int column, string label, TextBlock value)
    {
        var key = new TextBlock { Text = label, FontFamily = MonoFont, FontSize = 9.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 4) };
        key.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        value.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        var cell = new StackPanel { Margin = new Thickness(10, 6, 10, 6), Children = { key, value } };
        Grid.SetColumn(cell, column);
        grid.Children.Add(cell);
        if (column < 4)
        {
            var divider = new Border { Width = 2 };
            divider.SetResourceReference(Border.BackgroundProperty, "CelBorderBrush");
            Grid.SetColumn(divider, column + 1);
            grid.Children.Add(divider);
        }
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
            FocusVisualStyle = null,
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
            FocusVisualStyle = null,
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
            FocusVisualStyle = null,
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
