using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PrismShelf;

public sealed class PhotoWall : UserControl
{
    private sealed record Slot(Photo Photo, double Left, double Top, double Width, double Height);
    private readonly List<Slot> slots = new();
    private readonly List<List<int>> columns = new();
    private enum CardAction { Open, Star, Select }
    private sealed record CardFocus(string PhotoId, CardAction Action);

    private const double Gap = 16, Radius = 10;
    private static readonly Brush ScrimBrush = MakeScrimBrush();
    private static readonly Geometry StarGeometry = Geometry.Parse("M8,1.2 L10.1,5.6 L15,6.2 L11.4,9.6 L12.3,14.5 L8,12.1 L3.7,14.5 L4.6,9.6 L1,6.2 L5.9,5.6 Z");
    private static readonly Geometry CheckGeometry = Geometry.Parse("M3.5,8.2 L6.8,11.4 L12.8,4.6");

    internal static SolidColorBrush BrushOf(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private readonly Canvas canvas = new();
    private readonly ScrollViewer scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        CanContentScroll = false,
        PanningMode = PanningMode.VerticalOnly
    };
    private readonly Dictionary<int, (Grid Visual, CancellationTokenSource Life)> visible = new();
    private IReadOnlyList<Photo> photos = Array.Empty<Photo>();
    private double height = 190, layoutWidth;
    private bool scheduled, refreshCards;
    private bool heroFeatured = true;

    public Func<string, bool> IsFavorite { get; set; } = _ => false;
    public Func<string, bool> IsSelected { get; set; } = _ => false;
    public bool SelectionMode { get; set; }
    public bool HeroFeatured
    {
        get => heroFeatured;
        set
        {
            if (heroFeatured == value) return;
            heroFeatured = value;
            layoutWidth = -1;
            Schedule();
        }
    }

    public event Action<Photo>? ToggleSelection;
    public event Action<Photo>? SelectPhoto;
    public event Action<Photo>? OpenPhoto;
    public event Action<Photo>? ToggleFavorite;

    public PhotoWall()
    {
        SetResourceReference(BackgroundProperty, "Page");
        Content = scroll;
        scroll.Content = canvas;
        scroll.ScrollChanged += (_, _) => Schedule();
        SizeChanged += (_, _) => Schedule();
        Loaded += (_, _) => Schedule();
        Unloaded += (_, _) => ClearVisible();
    }

    public void SetItems(IReadOnlyList<Photo> items, bool resetScroll = true)
    {
        photos = items;
        layoutWidth = -1;
        if (resetScroll) scroll.ScrollToTop();
        Schedule();
    }

    public void Reveal(string id)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            RenderVisible();
            int index = slots.FindIndex(slot => slot.Photo.Id == id);
            if (index < 0) return;
            var slot = slots[index];
            if (slot.Top < scroll.VerticalOffset || slot.Top + slot.Height > scroll.VerticalOffset + scroll.ViewportHeight)
                scroll.ScrollToVerticalOffset(Math.Max(0, slot.Top - Math.Max(0, scroll.ViewportHeight - slot.Height) * .45));
            scroll.UpdateLayout();
            RenderVisible();
            if (!visible.TryGetValue(index, out var content)) return;
            var hit = content.Visual.Children.OfType<Button>().First(b => b.Tag is CardFocus { Action: CardAction.Open });
            hit.Focus();
        }));
    }

    public void SetDensity(double target)
    {
        height = target;
        layoutWidth = -1;
        Schedule();
    }

    public void RefreshFavorites()
    {
        refreshCards = true;
        Schedule();
    }

    private void Schedule()
    {
        if (scheduled) return;
        scheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            scheduled = false;
            if (IsLoaded) RenderVisible();
        }));
    }

    private void ClearVisible()
    {
        foreach (var v in visible.Values)
        {
            v.Life.Cancel();
            v.Life.Dispose();
        }
        visible.Clear();
        canvas.Children.Clear();
    }

    private void Layout(double width)
    {
        ClearVisible();
        slots.Clear();
        columns.Clear();
        layoutWidth = width;

        int count = Math.Clamp((int)Math.Round((width + Gap) / (height * 1.48 + Gap)), 1, 10);
        double unit = (width - (count - 1) * Gap) / count;
        var bottoms = new double[count];
        for (int i = 0; i < count; i++) columns.Add(new List<int>());

        for (int i = 0; i < photos.Count; i++)
        {
            var photo = photos[i];
            bool canSpan = count >= 3 && photo.Width > 0 && photo.Height > 0;
            bool isLeadHero = canSpan && heroFeatured && i == 0 && photo.Width >= photo.Height * 0.9;
            bool isRhythmFeature = canSpan && !isLeadHero && i > 2 && (i % 11 == 5 || i % 17 == 12) && photo.Width >= photo.Height * 1.2;

            int start = 0;
            int span = 1;
            double y = double.PositiveInfinity;

            if (isLeadHero)
            {
                span = 2;
                start = 0;
                y = Math.Max(bottoms[0], bottoms[1]);
            }
            else if (isRhythmFeature)
            {
                // Span two columns only when adjacent column heights align cleanly to avoid awkward gaps.
                int bestSpanStart = -1;
                double bestSpanY = double.PositiveInfinity;
                for (int col = 0; col <= count - 2; col++)
                {
                    if (Math.Abs(bottoms[col] - bottoms[col + 1]) > unit * 0.35) continue;
                    double candidate = Math.Max(bottoms[col], bottoms[col + 1]);
                    if (candidate < bestSpanY)
                    {
                        bestSpanY = candidate;
                        bestSpanStart = col;
                    }
                }
                if (bestSpanStart >= 0)
                {
                    span = 2;
                    start = bestSpanStart;
                    y = bestSpanY;
                }
            }

            if (span == 1)
            {
                for (int col = 0; col < count; col++)
                {
                    if (bottoms[col] < y)
                    {
                        y = bottoms[col];
                        start = col;
                    }
                }
            }

            double w = unit * span + Gap * (span - 1);
            double h = photo.Width > 0 && photo.Height > 0 ? w * photo.Height / photo.Width : w * .72;
            slots.Add(new Slot(photo, start * (unit + Gap), y, w, h));
            for (int col = start; col < start + span; col++)
            {
                bottoms[col] = y + h + Gap;
                columns[col].Add(i);
            }
        }

        canvas.Width = width;
        double contentBottom = bottoms.Length > 0 ? Math.Max(0, bottoms.Max() - Gap) : 0;
        canvas.Height = contentBottom > 0 ? contentBottom + (SelectionMode ? 88 : 28) : 0;
    }

    private void RenderVisible()
    {
        double width = Math.Floor(scroll.ViewportWidth);
        if (width < 50) return;
        var focus = IsKeyboardFocusWithin ? (Keyboard.FocusedElement as Button)?.Tag as CardFocus : null;
        if (Math.Abs(width - layoutWidth) > .5) Layout(width);
        else if (refreshCards) ClearVisible();
        refreshCards = false;

        double top = Math.Max(0, scroll.VerticalOffset - height);
        double bottom = scroll.VerticalOffset + scroll.ViewportHeight + height;
        var wanted = new HashSet<int>();
        foreach (var column in columns)
        {
            int low = 0, high = column.Count;
            while (low < high)
            {
                int mid = (low + high) / 2;
                var slot = slots[column[mid]];
                if (slot.Top + slot.Height < top) low = mid + 1;
                else high = mid;
            }
            for (int j = low; j < column.Count && slots[column[j]].Top <= bottom; j++) wanted.Add(column[j]);
        }

        foreach (var index in visible.Keys.Except(wanted).ToArray())
        {
            var old = visible[index];
            old.Life.Cancel();
            old.Life.Dispose();
            canvas.Children.Remove(old.Visual);
            visible.Remove(index);
        }

        foreach (int index in wanted.Order())
        {
            if (visible.ContainsKey(index)) continue;
            var slot = slots[index];
            var life = new CancellationTokenSource();
            var card = Card(slot.Photo, slot.Width, slot.Height, life.Token);
            Canvas.SetTop(card, slot.Top);
            Canvas.SetLeft(card, slot.Left);
            canvas.Children.Add(card);
            visible[index] = (card, life);
            if (focus?.PhotoId == slot.Photo.Id)
                card.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, focus))?.Focus();
        }
    }

    private static Brush MakeScrimBrush()
    {
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        gradient.GradientStops.Add(new GradientStop(Color.FromArgb(0, 14, 17, 26), 0));
        gradient.GradientStops.Add(new GradientStop(Color.FromArgb(145, 14, 17, 26), 0.55));
        gradient.GradientStops.Add(new GradientStop(Color.FromArgb(228, 12, 15, 24), 1));
        gradient.Freeze();
        return gradient;
    }

    private static Grid MakeCaption(Photo photo)
    {
        var caption = new Grid { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom };
        caption.Children.Add(new Border { Background = ScrimBrush });

        var details = new StackPanel { Margin = new Thickness(12, 28, 12, 10) };
        var title = new TextBlock
        {
            Text = photo.Title.Replace('\r', ' ').Replace('\n', ' '),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = BrushOf("#F5F6FA"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        details.Children.Add(title);

        var subtitleParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(photo.Model)) subtitleParts.Add(photo.Model);
        subtitleParts.Add(photo.Pixels);
        var specs = new TextBlock
        {
            Text = string.Join(" · ", subtitleParts),
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = BrushOf("#BDC4D8"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        details.Children.Add(specs);
        caption.Children.Add(details);
        return caption;
    }

    private Grid Card(Photo photo, double width, double h, CancellationToken token)
    {
        var card = new Grid
        {
            Width = width,
            Height = h,
            Clip = new RectangleGeometry(new Rect(0, 0, width, h), Radius, Radius)
        };
        card.SetResourceReference(Panel.BackgroundProperty, "Soft");

        var image = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        card.Children.Add(image);

        var caption = MakeCaption(photo);
        card.Children.Add(caption);

        var hit = new Button
        {
            Tag = new CardFocus(photo.Id, CardAction.Open),
            Opacity = 0,
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            Focusable = true,
            Padding = new Thickness(0),
            FocusVisualStyle = null
        };
        AutomationProperties.SetName(hit, (SelectionMode ? "选择作品 " : "查看作品 ") + photo.Title);
        AutomationProperties.SetHelpText(hit, photo.Pixels);
        AutomationProperties.SetAutomationId(hit, "Photo." + photo.Id);
        hit.Click += (_, _) =>
        {
            if (SelectionMode) ToggleSelection?.Invoke(photo);
            else OpenPhoto?.Invoke(photo);
        };
        card.Children.Add(hit);

        bool favorite = IsFavorite(photo.Id);
        bool selected = SelectionMode && IsSelected(photo.Id);
        bool narrow = width < 92;
        double inset = Math.Min(10, Math.Max(2, (width - 30) / 2));
        double badgeSize = Math.Min(30, Math.Max(18, width - 2 * inset));

        Button MakeBadgeButton(CardAction action, Geometry icon, bool filled, string name, bool marked)
        {
            var path = new Path
            {
                Data = icon,
                Width = 14,
                Height = 14,
                Stretch = Stretch.Uniform,
                StrokeThickness = filled ? 1.4 : 1.8,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (marked && action == CardAction.Star)
            {
                path.SetResourceReference(Shape.FillProperty, "Blush");
                path.SetResourceReference(Shape.StrokeProperty, "Blush");
            }
            else if (marked && action == CardAction.Select)
            {
                path.SetResourceReference(Shape.StrokeProperty, "OnAction");
            }
            else if (action == CardAction.Select)
            {
                // Keep unselected checkboxes hollow so only selected artworks show a checkmark.
                path.Stroke = Brushes.Transparent;
                path.Fill = Brushes.Transparent;
            }
            else
            {
                path.Stroke = BrushOf("#F4F6FB");
                path.Fill = Brushes.Transparent;
            }

            var template = new ControlTemplate(typeof(Button));
            var frameFactory = new FrameworkElementFactory(typeof(Border));
            frameFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(action == CardAction.Star ? 15 : 8));
            frameFactory.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            if (marked && action == CardAction.Select)
            {
                frameFactory.SetResourceReference(Border.BackgroundProperty, "Action");
                frameFactory.SetResourceReference(Border.BorderBrushProperty, "Action");
            }
            else
            {
                frameFactory.SetValue(Border.BackgroundProperty, BrushOf("#B8121623"));
                frameFactory.SetValue(Border.BorderBrushProperty, BrushOf("#44FFFFFF"));
            }
            var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            presenterFactory.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenterFactory.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            frameFactory.AppendChild(presenterFactory);
            template.VisualTree = frameFactory;

            var button = new Button
            {
                Tag = new CardFocus(photo.Id, action),
                Content = path,
                ToolTip = name,
                Width = badgeSize,
                Height = badgeSize,
                Padding = new Thickness(0),
                Cursor = Cursors.Hand,
                Template = template,
                VerticalAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(button, name + " · " + photo.Title);
            AutomationProperties.SetAutomationId(button, action + "." + photo.Id);
            card.Children.Add(button);
            return button;
        }

        var star = MakeBadgeButton(CardAction.Star, StarGeometry, true, "切换星标", favorite);
        star.HorizontalAlignment = HorizontalAlignment.Right;
        star.Margin = new Thickness(inset);
        AutomationProperties.SetItemStatus(star, favorite ? "已星标" : "未星标");
        AutomationProperties.SetHelpText(star, "切换星标 · " + photo.Title);
        star.Click += (_, _) => ToggleFavorite?.Invoke(photo);

        var select = MakeBadgeButton(CardAction.Select, CheckGeometry, false,
            SelectionMode ? (selected ? "取消选择" : "选择此作品") : "从此作品开始多选", selected);
        select.HorizontalAlignment = HorizontalAlignment.Left;
        select.Margin = new Thickness(inset, narrow ? inset + badgeSize + 4 : inset, inset, 0);
        select.Click += (_, _) =>
        {
            if (SelectionMode) ToggleSelection?.Invoke(photo);
            else SelectPhoto?.Invoke(photo);
        };
        if (SelectionMode)
        {
            var status = selected ? "已选择" : "未选择";
            AutomationProperties.SetItemStatus(hit, status);
            AutomationProperties.SetItemStatus(select, status);
        }

        var outline = new Border
        {
            IsHitTestVisible = false,
            BorderThickness = new Thickness(selected ? 2.5 : 1.5),
            CornerRadius = new CornerRadius(Radius)
        };
        outline.SetResourceReference(Border.BorderBrushProperty, "Accent");
        card.Children.Add(outline);

        void UpdateControls()
        {
            bool active = card.IsMouseOver || card.IsKeyboardFocusWithin;
            caption.Visibility = active && !SelectionMode ? Visibility.Visible : Visibility.Hidden;
            outline.Visibility = selected || hit.IsKeyboardFocused || active ? Visibility.Visible : Visibility.Hidden;
            outline.Opacity = selected || hit.IsKeyboardFocused ? 1 : 0.45;
            star.Opacity = active || favorite ? 1 : 0;
            star.IsHitTestVisible = active || favorite;
            select.Opacity = active || SelectionMode ? 1 : 0;
            select.IsHitTestVisible = active || SelectionMode;
        }

        card.MouseEnter += (_, _) => UpdateControls();
        card.MouseLeave += (_, _) => UpdateControls();
        card.IsKeyboardFocusWithinChanged += (_, _) => UpdateControls();
        hit.IsKeyboardFocusedChanged += (_, _) => UpdateControls();
        UpdateControls();

        _ = Paint();
        async Task Paint()
        {
            try
            {
                var bitmap = await Pictures.Read(photo, Math.Max(width, h) > 480 ? 960 : 600, true, token);
                if (!token.IsCancellationRequested) image.Source = bitmap;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (token.IsCancellationRequested) return;
                var error = new TextBlock
                {
                    Text = "无法预览 · " + photo.Format,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                error.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                card.Children.Insert(1, error);
            }
        }
        return card;
    }
}
