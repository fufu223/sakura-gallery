using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.SceneGallery;

public partial class SceneGalleryView
{
    private CancellationTokenSource? pictureLife;
    private CancellationTokenSource? neighborLife;

    private void LoadNeighbors()
    {
        neighborLife?.Cancel();
        neighborLife = new CancellationTokenSource();
        _ = LoadNeighborsAsync(neighborLife);
    }

    private async Task LoadNeighborsAsync(CancellationTokenSource life)
    {
        try
        {
            Task left = ReadNeighborAsync(index - 1, PreviousPreview, life.Token);
            Task right = ReadNeighborAsync(index + 1, NextPreview, life.Token);
            await Task.WhenAll(left, right);
        }
        finally
        {
            if (ReferenceEquals(neighborLife, life)) neighborLife = null;
            life.Dispose();
        }
    }

    private async Task ReadNeighborAsync(int position, Image image, CancellationToken token)
    {
        image.Source = null;
        if ((uint)position >= (uint)items.Length) return;
        try
        {
            var source = await SceneImages.ReadAsync(items[position].ImageUri, 280, token);
            if (!token.IsCancellationRequested) image.Source = source;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            // 缺少邻图时保留画片标题及翻图入口，打开后提供完整读取错误与重试。
        }
    }
    private BitmapSource? fitBitmap;
    private bool actualPixels;
    private Point origin;
    private Point? dragStart;
    private Point dragOrigin;

    private void BeginPictureLoad()
    {
        CancelPictureLoad();
        int edge = Math.Clamp((int)Math.Ceiling(Math.Max(ActualWidth, ActualHeight) * VisualTreeHelper.GetDpi(this).PixelsPerDip), 1280, 4096);
        StartDecode(edge, null, null);
    }

    private void StartDecode(int edge, Point? anchor, Point? relativeAnchor)
    {
        var life = new CancellationTokenSource();
        pictureLife = life;
        LoadStatus.Text = edge == 0 ? "正在读取原像素…" : "正在读取画片…";
        LoadPanel.Visibility = Visibility.Visible;
        RecoveryActions.Visibility = Visibility.Collapsed;
        _ = DecodePictureAsync(Current.ImageUri, edge, life, anchor, relativeAnchor);
    }

    private async Task DecodePictureAsync(string uri, int edge, CancellationTokenSource life, Point? anchor, Point? relativeAnchor)
    {
        try
        {
            var bitmap = await SceneImages.ReadAsync(uri, edge, life.Token);
            if (life.IsCancellationRequested)
            {
                return;
            }
            actualPixels = edge == 0;
            if (!actualPixels)
            {
                fitBitmap = bitmap;
            }
            Picture.Source = bitmap;
            ArrangePicture(anchor, relativeAnchor);
            PixelBadge.Visibility = actualPixels ? Visibility.Visible : Visibility.Collapsed;
            Zoom.Content = actualPixels ? "适应窗口" : "原像素";
            AutomationProperties.SetItemStatus(Picture, actualPixels ? "原像素" : "适应窗口");
            LoadPanel.Visibility = Visibility.Collapsed;
            ImagePlane.Cursor = actualPixels ? Cursors.Hand : Cursors.Arrow;
            if (!actualPixels && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            {
                Picture.BeginAnimation(OpacityProperty, new DoubleAnimation(.7, 1, TimeSpan.FromMilliseconds(160)) { FillBehavior = FillBehavior.Stop });
            }
        }
        catch (OperationCanceledException) when (life.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!life.IsCancellationRequested)
            {
                string message = ex switch
                {
                    OutOfMemoryException => "图像解码所需内存不足，可关闭其他画片后重试。",
                    FileNotFoundException or DirectoryNotFoundException => "图片来源已移动或不存在。",
                    UnauthorizedAccessException => "当前没有权限读取这幅图片。",
                    _ => "无法读取这幅图片，请检查格式与来源。"
                };
                if (edge == 0 && fitBitmap != null)
                {
                    LoadPanel.Visibility = Visibility.Collapsed;
                    ShowFeedback("无法读取原像素。" + message);
                }
                else
                {
                    LoadStatus.Text = message;
                    LoadStatus.ToolTip = ex.Message;
                    RecoveryActions.Visibility = Visibility.Visible;
                }
            }
        }
        finally
        {
            if (ReferenceEquals(pictureLife, life))
            {
                pictureLife = null;
            }
            life.Dispose();
        }
    }

    private void ClearPicture()
    {
        CancelPictureLoad();
        EndDrag();
        actualPixels = false;
        fitBitmap = null;
        neighborLife?.Cancel();
        neighborLife = null;
        PreviousPreview.Source = null;
        NextPreview.Source = null;
        PixelBadge.Visibility = Visibility.Collapsed;
        Picture.BeginAnimation(OpacityProperty, null);
        Picture.Source = null;
        origin = default;
        ImagePlane.Cursor = Cursors.Arrow;
        Zoom.Content = "原像素";
        LoadPanel.Visibility = Visibility.Collapsed;
    }

    private void CancelPictureLoad()
    {
        // 由对应的异步任务在 finally 中释放；取消后旧任务不能覆盖新画片。
        pictureLife?.Cancel();
        pictureLife = null;
    }

    private void ToggleZoom(Point anchor)
    {
        if (fitBitmap == null || Picture.Source is not BitmapSource)
        {
            return;
        }
        EndDrag();
        if (actualPixels || pictureLife != null)
        {
            CancelPictureLoad();
            actualPixels = false;
            PixelBadge.Visibility = Visibility.Collapsed;
            Picture.Source = fitBitmap;
            ImagePlane.Cursor = Cursors.Arrow;
            ArrangePicture();
            Zoom.Content = "原像素";
            AutomationProperties.SetItemStatus(Picture, "适应窗口");
            LoadPanel.Visibility = Visibility.Collapsed;
            return;
        }
        // 记录指针在实际图像矩形中的比例；不能用带有留黑区域的整个舞台计算。
        var relativeAnchor = new Point(
            Math.Clamp((anchor.X - origin.X) / Math.Max(1, Picture.Width), 0, 1),
            Math.Clamp((anchor.Y - origin.Y) / Math.Max(1, Picture.Height), 0, 1));
        StartDecode(0, anchor, relativeAnchor);
    }

    private void ArrangePicture(Point? anchor = null, Point? relativeAnchor = null)
    {
        if (Picture.Source is not BitmapSource bitmap || Stage.ActualWidth < 1 || Stage.ActualHeight < 1)
        {
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(this);
        double width = bitmap.PixelWidth / dpi.DpiScaleX;
        double height = bitmap.PixelHeight / dpi.DpiScaleY;
        if (!actualPixels)
        {
            double fit = Math.Min(Stage.ActualWidth / width, Stage.ActualHeight / height);
            width *= fit;
            height *= fit;
            origin = new Point((Stage.ActualWidth - width) / 2, (Stage.ActualHeight - height) / 2);
        }
        else if (anchor is Point here && relativeAnchor is Point fraction)
        {
            origin = new Point(here.X - fraction.X * width, here.Y - fraction.Y * height);
        }
        Picture.Width = width;
        Picture.Height = height;
        PositionPicture(origin);
    }

    private void PositionPicture(Point desired)
    {
        double offsetX = Stage.ActualWidth - Picture.Width;
        double offsetY = Stage.ActualHeight - Picture.Height;
        origin = new Point(
            offsetX >= 0 ? offsetX / 2 : Math.Clamp(desired.X, offsetX, 0),
            offsetY >= 0 ? offsetY / 2 : Math.Clamp(desired.Y, offsetY, 0));
        Canvas.SetLeft(Picture, origin.X);
        Canvas.SetTop(Picture, origin.Y);
    }

    private void OnImageDown(object sender, MouseButtonEventArgs e)
    {
        Stage.Focus();
        Point point = e.GetPosition(Stage);
        if (e.ClickCount == 2)
        {
            ToggleZoom(point);
        }
        else if (actualPixels && ImagePlane.CaptureMouse())
        {
            dragStart = point;
            dragOrigin = origin;
            ImagePlane.Cursor = Cursors.ScrollAll;
        }
        e.Handled = true;
    }

    private void OnStageMove(object sender, MouseEventArgs e)
    {
        if (NotePanel.Visibility == Visibility.Visible)
        {
            return;
        }
        var point = e.GetPosition(Stage);
        if (dragStart is Point start && e.LeftButton == MouseButtonState.Pressed)
        {
            PositionPicture(dragOrigin + (point - start));
            return;
        }
        EndDrag();
        ShowTools(point);
    }

    private void EndDrag()
    {
        dragStart = null;
        if (ImagePlane.IsMouseCaptured)
        {
            ImagePlane.ReleaseMouseCapture();
        }
        ImagePlane.Cursor = actualPixels ? Cursors.Hand : Cursors.Arrow;
    }

    private void OnStageSize(object sender, SizeChangedEventArgs e) => ArrangePicture();
    private void OnStageLeave(object sender, MouseEventArgs e) => ShowTools(null);
    private void OnImageUp(object sender, MouseButtonEventArgs e) => EndDrag();
    private void OnImageLostCapture(object sender, MouseEventArgs e) => EndDrag();
    private void RetryClick(object sender, RoutedEventArgs e) => BeginPictureLoad();
    private void ZoomClick(object sender, RoutedEventArgs e) => ToggleZoom(new Point(Stage.ActualWidth / 2, Stage.ActualHeight / 2));
}
