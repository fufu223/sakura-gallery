using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PrismShelf.Atelier;

/// <summary>
/// 展厅顶部的浮层精选舞台。使用定制矢量斜角箭头、克制深透徽章、天青主按钮与五格缩略图轮播条，
/// 并向主窗口广播当前主图用于驱动背景环境光晕。
/// </summary>
public sealed class AtelierHero : Border
{
    /// <summary>绑定的 <c>HeroFlowItem</c> 模型。</summary>
    public static readonly DependencyProperty ItemProperty = DependencyProperty.Register(
        nameof(Item), typeof(object), typeof(AtelierHero), new PropertyMetadata(null, (d, _) => ((AtelierHero)d).ApplyItem()));

    /// <summary>当前主画面切换时触发，携带已加载的缩略图供背景环境光晕使用。</summary>
    public event EventHandler<BitmapSource?>? SlideChanged;

    private static readonly FontFamily DisplayFont = new(new Uri("pack://application:,,,/"), "./Assets/Fonts/#Noto Serif SC, Microsoft YaHei UI");
    private static readonly Brush StageBlack = Frozen(Color.FromRgb(0x0D, 0x15, 0x26));
    private static readonly Brush BrandBlue = Frozen(Color.FromRgb(0x36, 0x79, 0xFF));
    private static readonly Brush BrandSky = Frozen(Color.FromRgb(0x62, 0xA8, 0xF5));
    private static readonly Brush SakuraPink = Frozen(Color.FromRgb(0xFB, 0x72, 0x99));
    private static readonly Brush ActiveThumbRim = Frozen(Color.FromRgb(0x78, 0xB8, 0xFF));
    private static readonly Brush PrimaryGradient = BuildPrimaryBrush();
    private static readonly Geometry PlayTriangle = Geometry.Parse("M 7,5 L 18,12 L 7,19 Z");
    private static readonly Effect HeroDropShadow = FrozenEffect(Color.FromRgb(0x24, 0x35, 0x5E), 28, 8, 0.26);
    private static readonly Effect TitleDropShadow = FrozenEffect(Color.FromRgb(0x06, 0x0A, 0x18), 12, 2, 0.45);
    private static readonly Effect PrimaryGlow = FrozenEffect(Color.FromRgb(0x36, 0x79, 0xFF), 16, 3, 0.48);
    private static readonly Effect ThumbGlow = FrozenEffect(Color.FromRgb(0x42, 0x8B, 0xFF), 14, 0, 0.85);

    private readonly Border stageFrame;
    private readonly Grid stage = new() { Background = StageBlack, ClipToBounds = true };
    private readonly Image backImage = new() { Stretch = Stretch.UniformToFill, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly Image frontImage = new() { Stretch = Stretch.UniformToFill, Opacity = 0, RenderTransformOrigin = new Point(0.5, 0.5) };
    private readonly ScaleTransform frontScale = new(1, 1);

    private readonly TextBlock badgeText = new() { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock titleText = new() { FontFamily = DisplayFont, FontSize = 34, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, TextWrapping = TextWrapping.Wrap, MaxWidth = 620, Margin = new Thickness(0, 8, 0, 10) };
    private readonly TextBlock authorText = new() { FontSize = 12, Foreground = Frozen(Color.FromRgb(0xE8, 0xF0, 0xFC)) };
    private readonly TextBlock specText = new() { FontSize = 12, Foreground = Frozen(Color.FromRgb(0xC2, 0xD2, 0xE8)) };
    private readonly Button openButton;
    private readonly Button favButton;
    private readonly Path favIcon;
    private readonly TextBlock favLabel = new() { Text = "收藏", FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button prevButton;
    private readonly Button nextButton;
    private readonly StackPanel thumbStrip = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 26, 26) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(7) };

    private IReadOnlyList<AtelierFeatured> slides = [];
    private readonly List<(Border Frame, Image Thumb, Border Progress)> thumbCards = [];
    private int slideIndex;
    private string? activePath;
    private CancellationTokenSource? loading;
    private CancellationTokenSource? thumbLoading;

    public AtelierHero()
    {
        Background = Brushes.Transparent;
        BorderThickness = new Thickness(0);
        ClipToBounds = false;
        Effect = HeroDropShadow;
        titleText.Effect = TitleDropShadow;

        RenderOptions.SetBitmapScalingMode(backImage, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(frontImage, BitmapScalingMode.HighQuality);
        frontImage.RenderTransform = frontScale;

        var scrimBottom = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.25),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x00, 0x0A, 0x10, 0x1E), 0),
                    new GradientStop(Color.FromArgb(0x88, 0x0A, 0x10, 0x1E), 0.62),
                    new GradientStop(Color.FromArgb(0xE0, 0x0A, 0x10, 0x1E), 1),
                },
            },
        };
        var scrimLeft = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0.75),
                EndPoint = new Point(0.65, 0.3),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0xA4, 0x0A, 0x10, 0x1E), 0),
                    new GradientStop(Color.FromArgb(0x00, 0x0A, 0x10, 0x1E), 1),
                },
            },
        };

        var badgePill = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(10, 4, 11, 4),
            Background = Frozen(Color.FromArgb(0x90, 0x0D, 0x15, 0x26)),
            BorderBrush = Frozen(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children =
                {
                    AtelierIcons.CreateIcon(AtelierIcons.Sparkle, 11, BrandSky, BrandSky, 1.2),
                    new Border { Width = 6 },
                    badgeText,
                },
            },
        };

        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 18) };
        metaRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 10, 4),
            Background = Frozen(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF)),
            Margin = new Thickness(0, 0, 8, 0),
            Child = authorText,
        });
        metaRow.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 10, 4),
            Background = Frozen(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
            Child = specText,
        });

        openButton = CreatePrimaryButton("立即鉴赏", "AtelierHeroOpen");
        openButton.Click += (_, _) => OpenCurrent();

        favIcon = AtelierIcons.CreateIcon(AtelierIcons.HeartFilled, 14, Brushes.White, Brushes.Transparent, 1.7);
        favButton = CreateFavButton();
        favButton.Margin = new Thickness(10, 0, 0, 0);
        favButton.Click += (_, _) => ToggleCurrentFavorite();

        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        actions.Children.Add(openButton);
        actions.Children.Add(favButton);

        var editorial = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(34, 0, 0, 28),
        };
        editorial.Children.Add(badgePill);
        editorial.Children.Add(titleText);
        editorial.Children.Add(metaRow);
        editorial.Children.Add(actions);

        prevButton = CreateChevronButton(AtelierIcons.ChevronLeft, "AtelierHeroPrev", "上一幅推荐", HorizontalAlignment.Left, new Thickness(16, 96, 0, 0));
        prevButton.Click += (_, _) => Step(-1);
        nextButton = CreateChevronButton(AtelierIcons.ChevronRight, "AtelierHeroNext", "下一幅推荐", HorizontalAlignment.Right, new Thickness(0, 96, 16, 0));
        nextButton.Click += (_, _) => Step(1);

        stage.Children.Add(backImage);
        stage.Children.Add(frontImage);
        stage.Children.Add(scrimBottom);
        stage.Children.Add(scrimLeft);
        stage.Children.Add(editorial);
        stage.Children.Add(thumbStrip);
        stage.Children.Add(prevButton);
        stage.Children.Add(nextButton);

        stageFrame = new Border
        {
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(1.2),
            BorderBrush = Frozen(Color.FromArgb(0x85, 0xFF, 0xFF, 0xFF)),
            ClipToBounds = true,
            Child = stage,
        };
        Child = stageFrame;

        stageFrame.SizeChanged += (_, e) =>
        {
            stageFrame.Clip = new RectangleGeometry(new Rect(e.NewSize), 18, 18);
            double top = Math.Clamp((e.NewSize.Height - 190) * 0.56, 20, 136);
            prevButton.Margin = new Thickness(16, top, 0, 0);
            nextButton.Margin = new Thickness(0, top, 16, 0);
        };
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
            thumbLoading?.Cancel();
            thumbLoading?.Dispose();
            thumbLoading = null;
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
        favIcon.Stroke = fav ? SakuraPink : Brushes.White;
        favIcon.Fill = fav ? SakuraPink : Brushes.Transparent;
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
            BuildThumbStrip();
        }
        else if (slideIndex >= slides.Count)
        {
            slideIndex = 0;
        }

        bool multi = slides.Count > 1;
        prevButton.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        nextButton.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        thumbStrip.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        ShowSlide(animate: false);
        RestartTimer();
    }

    private async void BuildThumbStrip()
    {
        thumbLoading?.Cancel();
        thumbLoading?.Dispose();
        thumbLoading = new CancellationTokenSource();
        var token = thumbLoading.Token;

        thumbStrip.Children.Clear();
        thumbCards.Clear();
        for (int i = 0; i < slides.Count; i++)
        {
            int target = i;
            var img = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var bar = new Border
            {
                Height = 3,
                Width = 0,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Background = BrandSky,
            };
            var grid = new Grid { Children = { img, bar } };
            var card = new Border
            {
                Width = 80,
                Height = 48,
                CornerRadius = new CornerRadius(9),
                ClipToBounds = true,
                BorderThickness = new Thickness(1.4),
                BorderBrush = Frozen(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF)),
                Background = StageBlack,
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                Cursor = Cursors.Hand,
                Child = grid,
                ToolTip = slides[i].Chapter.Title,
            };
            card.SizeChanged += (_, e) => card.Clip = new RectangleGeometry(new Rect(e.NewSize), 9, 9);
            card.MouseLeftButtonUp += (_, e) =>
            {
                slideIndex = target;
                ShowSlide(animate: true);
                RestartTimer();
                e.Handled = true;
            };
            thumbCards.Add((card, img, bar));
            thumbStrip.Children.Add(card);
        }

        for (int i = 0; i < slides.Count; i++)
        {
            if (token.IsCancellationRequested) return;
            try
            {
                var bmp = await AtelierThumbs.GetAsync(slides[i].Piece, AtelierThumbs.Small, token);
                if (!token.IsCancellationRequested && i < thumbCards.Count) thumbCards[i].Thumb.Source = bmp;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
            {
            }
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

        badgeText.Text = $"精选策展 · {chapter.Kind}";
        titleText.Text = chapter.Title;
        authorText.Text = piece.Author.Length > 0 ? $"画师 {piece.Author}" : "个人典藏";
        specText.Text = $"{piece.Width} × {piece.Height}  ·  {chapter.Pieces.Count} 幅";
        RefreshFavorite();
        UpdateThumbHighlights();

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
                frontScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.03, 1.0, TimeSpan.FromMilliseconds(650)) { EasingFunction = ease });
                frontScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.03, 1.0, TimeSpan.FromMilliseconds(650)) { EasingFunction = ease });
            }
            else
            {
                frontImage.BeginAnimation(OpacityProperty, null);
                frontScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                frontScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                frontImage.Opacity = 1;
                frontScale.ScaleX = 1;
                frontScale.ScaleY = 1;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or NotSupportedException or System.IO.FileFormatException)
        {
        }
    }

    private void UpdateThumbHighlights()
    {
        for (int i = 0; i < thumbCards.Count; i++)
        {
            bool active = i == slideIndex;
            var (frame, _, progress) = thumbCards[i];
            frame.BorderBrush = active ? ActiveThumbRim : Frozen(Color.FromArgb(0x45, 0xFF, 0xFF, 0xFF));
            frame.BorderThickness = new Thickness(active ? 1.8 : 1.4);
            frame.Effect = active ? ThumbGlow : null;
            frame.Opacity = active ? 1.0 : 0.78;
            progress.BeginAnimation(WidthProperty, null);
            if (active)
            {
                progress.BeginAnimation(WidthProperty, new DoubleAnimation(0, 80, TimeSpan.FromSeconds(7)));
            }
            else
            {
                progress.Width = 0;
            }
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
        if (IsLoaded && slides.Count > 1 && !IsMouseOver) timer.Start();
    }

    private void CancelLoad()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
    }

    private Button CreateFavButton()
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(favIcon);
        stack.Children.Add(favLabel);

        var button = new Button
        {
            Content = stack,
            Padding = new Thickness(16, 9, 18, 9),
            Cursor = Cursors.Hand,
            Template = BuildGlassButtonTemplate(11, Color.FromArgb(0x62, 0x12, 0x1A, 0x30), Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF)),
        };
        AutomationProperties.SetAutomationId(button, "AtelierHeroFav");
        return button;
    }

    private static Button CreatePrimaryButton(string text, string automationId)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(AtelierIcons.CreateIcon(PlayTriangle, 10, null, Brushes.White, 0));
        stack.Children.Add(new TextBlock
        {
            Text = text,
            Foreground = Brushes.White,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(7, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });

        var button = new Button
        {
            Content = stack,
            Padding = new Thickness(20, 9, 22, 9),
            Cursor = Cursors.Hand,
            Effect = PrimaryGlow,
            Template = BuildPrimaryButtonTemplate(),
        };
        AutomationProperties.SetAutomationId(button, automationId);
        return button;
    }

    private static Button CreateChevronButton(Geometry icon, string automationId, string name, HorizontalAlignment align, Thickness margin)
    {
        var button = new Button
        {
            Width = 38,
            Height = 38,
            Padding = new Thickness(0),
            HorizontalAlignment = align,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = margin,
            Cursor = Cursors.Hand,
            Content = AtelierIcons.CreateIcon(icon, 15, Brushes.White, null, 2.1),
            Template = BuildGlassButtonTemplate(19, Color.FromArgb(0x5A, 0x0E, 0x16, 0x2B), Color.FromArgb(0x4C, 0xFF, 0xFF, 0xFF)),
        };
        AutomationProperties.SetAutomationId(button, automationId);
        AutomationProperties.SetName(button, name);
        return button;
    }

    private static ControlTemplate BuildPrimaryButtonTemplate()
    {
        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.BackgroundProperty, PrimaryGradient);
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(11));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(presenter);

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.92, "Frame"));
        return new ControlTemplate(typeof(Button)) { VisualTree = frame, Triggers = { hover } };
    }

    private static ControlTemplate BuildGlassButtonTemplate(double radius, Color bg, Color border)
    {
        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.BackgroundProperty, Frozen(bg));
        frame.SetValue(Border.BorderBrushProperty, Frozen(border));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(presenter);

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Frozen(Color.FromArgb(0x9C, 0x14, 0x1D, 0x35)), "Frame"));
        hover.Setters.Add(new Setter(Border.BorderBrushProperty, BrandSky, "Frame"));
        return new ControlTemplate(typeof(Button)) { VisualTree = frame, Triggers = { hover } };
    }

    private static Brush BuildPrimaryBrush()
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(Color.FromRgb(0x36, 0x79, 0xFF), 0),
                new(Color.FromRgb(0x5C, 0xA4, 0xFF), 1),
            },
            new Point(0, 0),
            new Point(1, 1));
        brush.Freeze();
        return brush;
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
