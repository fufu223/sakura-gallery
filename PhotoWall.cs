using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrismShelf;

public sealed class PhotoWall : UserControl
{
    private sealed record Slot(Photo Photo, double Left, double Top, double Width, double Height);
    private readonly List<Slot> slots = new();
    private readonly List<List<int>> columns = new();
    private enum CardAction { Open, Star, Select }
    private sealed record CardFocus(string PhotoId, CardAction Action);

    private const double Gap = 14, Radius = 14;
    private static readonly Brush CaptionMask = MakeCaptionMask();
    internal static SolidColorBrush BrushOf(string hex) { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); brush.Freeze(); return brush; }
    private readonly Canvas canvas = new();
    private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Visible, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false };
    private readonly Dictionary<int, (Grid Visual, CancellationTokenSource Life)> visible = new();
    private IReadOnlyList<Photo> photos = Array.Empty<Photo>();
    private double height = 190, layoutWidth;
    private bool scheduled, refreshCards;
    public Func<string, bool> IsFavorite { get; set; } = _ => false;
    public Func<string, bool> IsSelected { get; set; } = _ => false;
    public bool SelectionMode { get; set; }
    public event Action<Photo>? ToggleSelection;
    public event Action<Photo>? SelectPhoto;
    public event Action<Photo>? OpenPhoto;
    public event Action<Photo>? ToggleFavorite;

    public PhotoWall()
    {
        SetResourceReference(BackgroundProperty, "Page");
        Content = scroll; scroll.Content = canvas;
        scroll.ScrollChanged += (_, _) => Schedule();
        SizeChanged += (_, _) => Schedule(); Loaded += (_, _) => Schedule();
        Unloaded += (_, _) => ClearVisible();
    }

    public void SetItems(IReadOnlyList<Photo> items, bool resetScroll = true)
    {
        photos = items; layoutWidth = -1; if (resetScroll) scroll.ScrollToTop(); Schedule();
    }

    public void Reveal(string id)
    {
        // Realize the target row before restoring keyboard focus to its photo.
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

    public void SetDensity(double target) { height = target; layoutWidth = -1; Schedule(); }
    public void RefreshFavorites() { refreshCards = true; Schedule(); }
    private void Schedule()
    {
        if (scheduled) return; scheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { scheduled = false; if (IsLoaded) RenderVisible(); }));
    }
    private void ClearVisible()
    {
        foreach (var v in visible.Values) { v.Life.Cancel(); v.Life.Dispose(); }
        visible.Clear(); canvas.Children.Clear();
    }

    private void Layout(double width)
    {
        ClearVisible();
        slots.Clear();
        columns.Clear();
        layoutWidth = width;
        int count = Math.Clamp((int)Math.Round((width + Gap) / (height * 1.52 + Gap)), 1, 12);
        double unit = (width - (count - 1) * Gap) / count;
        var bottoms = new double[count];
        for (int i = 0; i < count; i++) columns.Add(new List<int>());
        for (int i = 0; i < photos.Count; i++)
        {
            var photo = photos[i];
            bool feature = count >= 3 && i % 17 == 0 && photo.Width >= photo.Height;
            int span = feature ? 2 : 1;
            int start = 0;
            double y = double.PositiveInfinity;
            for (int col = 0; col <= count - span; col++)
            {
                double candidate = span == 2 ? Math.Max(bottoms[col], bottoms[col + 1]) : bottoms[col];
                if (candidate < y) { y = candidate; start = col; }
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
        canvas.Height = Math.Max(0, bottoms.Max() - Gap);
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
                if (slot.Top + slot.Height < top) low = mid + 1; else high = mid;
            }
            for (int j = low; j < column.Count && slots[column[j]].Top <= bottom; j++) wanted.Add(column[j]);
        }
        foreach (var index in visible.Keys.Except(wanted).ToArray())
        {
            var old = visible[index];
            old.Life.Cancel(); old.Life.Dispose();
            canvas.Children.Remove(old.Visual); visible.Remove(index);
        }
        foreach (int index in wanted.Order())
        {
            if (visible.ContainsKey(index)) continue;
            var slot = slots[index];
            var life = new CancellationTokenSource();
            var card = Card(slot.Photo, slot.Width, slot.Height, life.Token);
            Canvas.SetTop(card, slot.Top); Canvas.SetLeft(card, slot.Left);
            canvas.Children.Add(card); visible[index] = (card, life);
            if (focus?.PhotoId == slot.Photo.Id) card.Children.OfType<Button>().FirstOrDefault(b => Equals(b.Tag, focus))?.Focus();
        }
    }

    private static Brush MakeCaptionMask()
    {
        var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        gradient.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        gradient.GradientStops.Add(new GradientStop(Color.FromArgb(242, 255, 255, 255), .45));
        gradient.GradientStops.Add(new GradientStop(Colors.White, 1));
        gradient.Freeze();
        return gradient;
    }

    private static Grid MakeCaption(Photo photo)
    {
        var caption = new Grid { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom };
        var gradient = new Border { OpacityMask = CaptionMask };
        gradient.SetResourceReference(Border.BackgroundProperty, "Surface");
        caption.Children.Add(gradient);

        var details = new StackPanel { Margin = new Thickness(12, 24, 12, 10) };
        var title = new TextBlock
        {
            Text = photo.Title.Replace('\r', ' ').Replace('\n', ' '), FontSize = 14,
            FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        details.Children.Add(title);
        var specs = new TextBlock { Text = photo.Pixels, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
        specs.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        details.Children.Add(specs);
        caption.Children.Add(details);
        return caption;
    }

    private Grid Card(Photo photo, double width, double h, CancellationToken token)
    {
        var card = new Grid
        {
            Width = width, Height = h,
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
            Tag = new CardFocus(photo.Id, CardAction.Open), Opacity = 0, Background = Brushes.Transparent,
            Cursor = Cursors.Hand, Focusable = true, Padding = new Thickness(0), FocusVisualStyle = null
        };
        AutomationProperties.SetName(hit, (SelectionMode ? "选择作品 " : "查看作品 ") + photo.Title);
        AutomationProperties.SetHelpText(hit, photo.Pixels);
        AutomationProperties.SetAutomationId(hit, "Photo." + photo.Id);
        hit.Click += (_, _) => { if (SelectionMode) ToggleSelection?.Invoke(photo); else OpenPhoto?.Invoke(photo); };
        card.Children.Add(hit);

        bool favorite = IsFavorite(photo.Id);
        bool selected = SelectionMode && IsSelected(photo.Id);
        bool narrow = width < 88;
        double inset = Math.Min(8, Math.Max(1, (width - 28) / 2));
        double buttonSize = Math.Min(32, Math.Max(1, width - 2 * inset));
        Button ActionButton(CardAction action, string glyph, string name, bool marked)
        {
            var button = new Button
            {
                Tag = new CardFocus(photo.Id, action), Content = glyph, ToolTip = name,
                Width = buttonSize, Height = 32, FontSize = 18, Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top, BorderThickness = new Thickness(0)
            };
            button.SetResourceReference(BackgroundProperty, marked ? "Tint" : "Surface");
            button.SetResourceReference(ForegroundProperty, marked ? "Accent" : "Ink");
            AutomationProperties.SetName(button, name + " · " + photo.Title);
            AutomationProperties.SetAutomationId(button, action + "." + photo.Id);
            card.Children.Add(button);
            return button;
        }

        var star = ActionButton(CardAction.Star, favorite ? "★" : "☆", "切换星标", favorite);
        star.HorizontalAlignment = HorizontalAlignment.Right;
        star.Margin = new Thickness(inset);
        AutomationProperties.SetItemStatus(star, favorite ? "已星标" : "未星标");
        AutomationProperties.SetHelpText(star, "切换星标 · " + photo.Title);
        star.Click += (_, _) => ToggleFavorite?.Invoke(photo);

        var select = ActionButton(CardAction.Select, selected ? "☑" : "☐", SelectionMode ? (selected ? "取消选择" : "选择此作品") : "从此作品开始多选", selected);
        select.HorizontalAlignment = HorizontalAlignment.Left;
        select.Margin = new Thickness(inset, narrow ? inset + 36 : inset, inset, 0);
        select.Click += (_, _) => { if (SelectionMode) ToggleSelection?.Invoke(photo); else SelectPhoto?.Invoke(photo); };
        if (SelectionMode)
        {
            var status = selected ? "已选择" : "未选择";
            AutomationProperties.SetItemStatus(hit, status);
            AutomationProperties.SetItemStatus(select, status);
        }

        // Selection and keyboard focus share one outline, leaving the artwork edge-to-edge at rest.
        var outline = new Border
        {
            IsHitTestVisible = false, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(Radius)
        };
        outline.SetResourceReference(Border.BorderBrushProperty, "Accent");
        card.Children.Add(outline);
        void UpdateControls()
        {
            bool active = card.IsMouseOver || card.IsKeyboardFocusWithin;
            caption.Visibility = active ? Visibility.Visible : Visibility.Hidden;
            outline.Visibility = selected || hit.IsKeyboardFocused ? Visibility.Visible : Visibility.Hidden;
            // Leave idle buttons in the tab sequence so entering either end reveals the controls.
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
                var bitmap = await Pictures.Read(photo, Math.Max(width, h) > 500 ? 900 : 600, true, token);
                if (!token.IsCancellationRequested) image.Source = bitmap;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (token.IsCancellationRequested) return;
                var error = new TextBlock
                {
                    Text = "无法预览 · " + photo.Format,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis
                };
                error.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                card.Children.Insert(1, error);
            }
        }
        return card;
    }
}
