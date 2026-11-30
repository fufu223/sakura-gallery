using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PrismShelf.Features.Theater;

public partial class TheaterView
{
    private bool dragging;
    private TimeSpan pointer;
    private DispatcherTimer? previewDelay;

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (disposed || Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }
        if (HandlePanelKey(e))
        {
            return;
        }
        switch (e.Key)
        {
            case Key.Space:
                if (!e.IsRepeat)
                {
                    TogglePlayback();
                }
                break;
            case Key.Left:
            case Key.Right:
                if (ready)
                {
                    Seek(Position + TimeSpan.FromSeconds(e.Key == Key.Right ? 5 : -5));
                }
                break;
            case Key.S:
                if (!e.IsRepeat)
                {
                    CaptureFrame();
                }
                break;
            case Key.Escape:
                ExitRequested?.Invoke();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    private void ExitClick(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();

    private void PlayClick(object sender, RoutedEventArgs e) => TogglePlayback();

    private void StageClick(object sender, MouseButtonEventArgs e)
    {
        if (drawerAnchor != null)
        {
            CloseDrawer();
            return;
        }
        Focus();
        TogglePlayback();
    }

    private void TogglePlayback()
    {
        if (!ready)
        {
            return;
        }
        if (wantsPlayback)
        {
            PausePlayback();
        }
        else
        {
            ResumePlayback();
        }
    }

    private void CaptureClick(object sender, RoutedEventArgs e) => CaptureFrame();

    private void CaptureFrame()
    {
        if (!ready || disposed)
        {
            return;
        }
        bool pauseForCapture = videoUri != null && wantsPlayback;
        if (pauseForCapture)
        {
            PausePlayback();
        }
        TimeSpan at = displayed;
        BitmapSource? frame = null;
        string? failure = null;
        try
        {
            frame = reel?.Capture(at) ?? CaptureVideo();
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or OutOfMemoryException or COMException)
        {
            failure = "取帧失败，可暂停后重试。" + error.Message;
        }
        finally
        {
            if (pauseForCapture && displayed < duration)
            {
                ResumePlayback();
            }
        }
        if (failure != null)
        {
            StatusLabel.Text = failure;
        }
        if (frame != null)
        {
            lastCapture = (at, MakeThumbnail(frame));
            CaptureRequested?.Invoke(frame, at);
        }
    }

    private static BitmapSource MakeThumbnail(BitmapSource source)
    {
        double scale = Math.Min(1, 256d / Math.Max(source.PixelWidth, source.PixelHeight));
        int width = Math.Max(1, (int)Math.Round(source.PixelWidth * scale));
        int height = Math.Max(1, (int)Math.Round(source.PixelHeight * scale));
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawImage(source, new Rect(0, 0, width, height));
        }
        RenderTargetBitmap thumb = new(width, height, 96, 96, PixelFormats.Pbgra32);
        thumb.Render(visual);
        thumb.Freeze();
        return thumb;
    }

    private BitmapSource CaptureVideo()
    {
        int width = Film.NaturalVideoWidth;
        int height = Film.NaturalVideoHeight;
        if (width <= 0 || height <= 0 || Film.ActualWidth <= 0 || Film.ActualHeight <= 0)
        {
            throw new InvalidOperationException("解码器尚未提供画面。");
        }
        // MediaElement 的渲染内容由当前解码器持有。只重画该内容，避开舞台边缘、预览和按钮。
        Rect sourceBounds = VisualTreeHelper.GetContentBounds(Film);
        if (sourceBounds.IsEmpty || sourceBounds.Width <= 0 || sourceBounds.Height <= 0)
        {
            throw new InvalidOperationException("画面尚未就绪。");
        }
        VisualBrush source = new(Film)
        {
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = sourceBounds,
            Stretch = Stretch.Fill
        };
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(source, null, new Rect(0, 0, width, height));
        }
        RenderTargetBitmap bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private double RailWidth => Math.Max(0, TimelinePanel.ActualWidth - 12);

    private void TimelineSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!ready)
        {
            return;
        }
        LayoutHead();
        LayoutMarks();
        if (PreviewCard.IsVisible)
        {
            PositionPreview();
        }
    }

    private double OffsetFor(TimeSpan at) => duration == TimeSpan.Zero ? 0 : at.TotalSeconds / duration.TotalSeconds * RailWidth;

    private void LayoutHead()
    {
        double x = OffsetFor(displayed);
        Played.Width = x;
        HeadTime.Text = Clock(displayed);
        HeadTag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double tagWidth = HeadTag.DesiredSize.Width;
        Canvas.SetLeft(HeadTag, Math.Clamp(x - tagWidth / 2, 0, Math.Max(0, RailWidth - tagWidth)));
        Canvas.SetLeft(PlayHead, x - PlayHead.Width / 2);
    }

    private void RailValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // UIA RangeValue.SetValue 与鼠标提交共用定位逻辑；绘制播放头时不回写解码器。
        if (ready && !disposed && !updatingRail)
        {
            Seek(TimeSpan.FromSeconds(e.NewValue));
        }
    }

    private void LayoutMarks(TimeSpan? arriving = null)
    {
        MarkLayer.Children.Clear();
        MarkLayer.Visibility = ready && markers.Any(at => at <= duration) ? Visibility.Visible : Visibility.Collapsed;
        if (!ready || RailWidth <= 0)
        {
            return;
        }
        foreach (TimeSpan at in markers.Where(at => at <= duration))
        {
            string label = "打开留影 " + Clock(at);
            if (!pictures.TryGetValue(at, out ImageSource? picture) && reel != null)
            {
                picture = reel.Frame(at);
                pictures[at] = picture;
            }
            Button pin = new()
            {
                Style = (Style)FindResource("TheaterButton"),
                Width = 76,
                Height = 44,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(1),
                BorderBrush = (Brush)FindResource("Iris"),
                Background = Brushes.Black,
                Content = MarkPicture(picture),
                ToolTip = PictureTip(label, picture)
            };
            ToolTipService.SetInitialShowDelay(pin, 140);
            ToolTipService.SetBetweenShowDelay(pin, 250);
            AutomationProperties.SetName(pin, label);
            string ms = Math.Round(at.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            AutomationProperties.SetAutomationId(pin, "TheaterMark_" + ms);
            pin.Click += (_, _) => OpenMark(at);
            Canvas.SetLeft(pin, Math.Clamp(OffsetFor(at) - pin.Width / 2, 0, Math.Max(0, RailWidth - pin.Width)));
            MarkLayer.Children.Add(pin);
            if (arriving == at && SystemParameters.ClientAreaAnimation)
            {
                TranslateTransform drop = new();
                pin.RenderTransform = drop;
                drop.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(-7, 0, TimeSpan.FromMilliseconds(180)));
                pin.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
            }
        }
    }

    private Grid MarkPicture(ImageSource? picture)
    {
        Grid tile = new() { Width = 74, Height = 42, ClipToBounds = true };
        if (picture != null)
        {
            tile.Children.Add(new Image { Source = picture, Stretch = Stretch.Uniform });
        }
        else
        {
            tile.Children.Add(new TextBlock { Text = "留影", FontSize = 11, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)FindResource("Paper") });
        }
        tile.Children.Add(new Border
        {
            Width = 28,
            Height = 10,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Background = (Brush)FindResource("FilmEar")
        });
        return tile;
    }

    private ToolTip PictureTip(string label, ImageSource? picture)
    {
        StackPanel content = new();
        if (picture != null)
        {
            content.Children.Add(new Image { Source = picture, Width = 208, MaxHeight = 124, Stretch = Stretch.Uniform });
        }
        content.Children.Add(new TextBlock { Text = label, Margin = new Thickness(2, 4, 2, 0), Foreground = (Brush)FindResource("Paper") });
        return new ToolTip
        {
            Content = content,
            Background = (Brush)FindResource("TheaterTipBackground"),
            BorderBrush = (Brush)FindResource("Iris"),
            Padding = new Thickness(5),
            Placement = System.Windows.Controls.Primitives.PlacementMode.Top
        };
    }

    private void OpenMark(TimeSpan at)
    {
        HidePreview();
        PausePlayback();
        Seek(at);
        MarkOpened?.Invoke(at);
    }

    private void RailDown(object sender, MouseButtonEventArgs e)
    {
        if (!ready)
        {
            return;
        }
        Timeline.Focus();
        dragging = Timeline.CaptureMouse();
        UpdatePointer(e.GetPosition(TimelinePanel).X);
        e.Handled = true;
    }

    private void RailMove(object sender, MouseEventArgs e)
    {
        if (ready)
        {
            UpdatePointer(e.GetPosition(TimelinePanel).X);
        }
    }

    private void RailUp(object sender, MouseButtonEventArgs e)
    {
        if (!dragging)
        {
            return;
        }
        UpdatePointer(e.GetPosition(TimelinePanel).X);
        Seek(pointer);
        dragging = false;
        Timeline.ReleaseMouseCapture();
        if (!Timeline.IsMouseOver)
        {
            HidePreview();
        }
        e.Handled = true;
    }

    private void RailLostCapture(object sender, MouseEventArgs e)
    {
        dragging = false;
        if (!Timeline.IsMouseOver)
        {
            HidePreview();
        }
    }

    private void RailLeave(object sender, MouseEventArgs e)
    {
        if (!dragging)
        {
            HidePreview();
        }
    }

    private void UpdatePointer(double x)
    {
        if (RailWidth <= 0)
        {
            return;
        }
        pointer = TimeSpan.FromSeconds(Math.Clamp((x - 6) / RailWidth, 0, 1) * duration.TotalSeconds);
        bool first = PreviewCard.Visibility != Visibility.Visible;
        PreviewCard.Visibility = Visibility.Visible;
        PointerHead.Visibility = Visibility.Visible;
        PositionPreview();
        if (reel != null || first)
        {
            DrawPreviews();
        }
        else
        {
            // 快速悬停只把最新目标交给独立解码器，避免每个鼠标消息都触发三次跳转。
            if (previewDelay == null)
            {
                previewDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(90) };
                previewDelay.Tick += PreviewTick;
            }
            if (!previewDelay.IsEnabled)
            {
                previewDelay.Start();
            }
        }
    }

    private void PositionPreview()
    {
        double x = OffsetFor(pointer);
        Canvas.SetLeft(PointerHead, x - 1);
        PreviewTime.Text = Clock(pointer);
        double width = Math.Min(366, Math.Max(0, ActualWidth - 24));
        PreviewCard.Width = width;
        double left = Math.Clamp(30 + x - width / 2, 0, Math.Max(0, ActualWidth - width));
        PreviewCard.Margin = new Thickness(left, 0, 0, 6);
    }

    private void PreviewTick(object? sender, EventArgs e)
    {
        previewDelay?.Stop();
        if (ready && PreviewCard.IsVisible)
        {
            DrawPreviews();
        }
    }

    private void DrawPreviews()
    {
        TimeSpan interval = TimeSpan.FromSeconds(reel != null ? 6 : 2);
        DrawCell(BeforeCell, Clamp(pointer - interval));
        DrawCell(PointerCell, pointer);
        DrawCell(AfterCell, Clamp(pointer + interval));
    }

    private void DrawCell(FrameCell cell, TimeSpan at)
    {
        if (reel != null)
        {
            cell.ShowSample(reel.Frame(at), at);
        }
        else if (videoUri != null)
        {
            cell.ShowVideo(videoUri, at);
        }
    }

    private void HidePreview()
    {
        previewDelay?.Stop();
        bool visible = PreviewCard.Visibility == Visibility.Visible;
        PreviewCard.Visibility = Visibility.Collapsed;
        PointerHead.Visibility = Visibility.Collapsed;
        if (dragging)
        {
            dragging = false;
            Timeline.ReleaseMouseCapture();
        }
        if (visible)
        {
            BeforeCell.Close();
            PointerCell.Close();
            AfterCell.Close();
        }
    }
}
