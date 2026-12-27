using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PrismShelf.Atelier;

/// <summary>
/// Lightbox 光标居中无级缩放、真 1:1 原像素切换、90° 旋转、水平镜像与幻灯片放映逻辑。
/// </summary>
public partial class AtelierLightbox
{
    private const double MinZoom = 0.25;
    private const double MaxZoom = 8.0;
    private const double ZoomStepFactor = 1.18;

    private readonly DispatcherTimer slideshowTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private double zoomScale = 1.0;
    private double panX;
    private double panY;
    private int rotationDeg;
    private bool flipH;
    private bool isTrueOneToOne;
    private bool fullOriginalLoaded;
    private bool slideshowRunning;
    private Point dragOrigin;
    private double startPanX;
    private double startPanY;

    private void InitializeTransformSupport()
    {
        slideshowTimer.Tick += (_, _) =>
        {
            if (!IsOpen || list.Count <= 1)
            {
                StopSlideshow();
                return;
            }
            Step(1, fromSlideshow: true);
        };
        Unloaded += (_, _) => StopSlideshow();
    }

    private void ResetTransform(bool stopSlideshow = true)
    {
        EndPan();
        zoomScale = 1.0;
        panX = 0;
        panY = 0;
        rotationDeg = 0;
        flipH = false;
        isTrueOneToOne = false;
        zoomed = false;
        if (stopSlideshow) StopSlideshow();
        ApplyStageMatrix();
    }

    private void ToggleZoom()
    {
        if (isTrueOneToOne || Math.Abs(zoomScale - 1.0) > 0.03)
        {
            zoomScale = 1.0;
            panX = 0;
            panY = 0;
            isTrueOneToOne = false;
            zoomed = false;
            EndPan();
        }
        else
        {
            double fit = ComputeFitScale(out _, out _);
            if (fit <= 0) return;
            var dpi = VisualTreeHelper.GetDpi(StageImage);
            double oneToOneTotal = 1.0 / dpi.DpiScaleX;
            zoomScale = Math.Clamp(oneToOneTotal / fit, MinZoom, MaxZoom);
            panX = 0;
            panY = 0;
            isTrueOneToOne = true;
            zoomed = true;
            EnsureTrueOriginalDecoded();
        }
        UpdateButtonStates();
        ApplyStageMatrix();
    }

    private void RotateClockwise()
    {
        rotationDeg = (rotationDeg + 90) % 360;
        panX = 0;
        panY = 0;
        ApplyStageMatrix();
    }

    private void ToggleFlipHorizontal()
    {
        flipH = !flipH;
        ApplyStageMatrix();
    }

    private void ToggleSlideshow()
    {
        if (list.Count <= 1) return;
        if (slideshowRunning)
        {
            StopSlideshow();
        }
        else
        {
            slideshowRunning = true;
            slideshowTimer.Start();
            UpdateZoomBadge();
        }
    }

    private void StopSlideshow()
    {
        if (!slideshowRunning) return;
        slideshowRunning = false;
        slideshowTimer.Stop();
        UpdateZoomBadge();
    }

    private void ViewportMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!IsOpen || e.Delta == 0) return;
        double oldZoom = zoomScale;
        double factor = e.Delta > 0 ? ZoomStepFactor : 1.0 / ZoomStepFactor;
        double nextZoom = Math.Clamp(oldZoom * factor, MinZoom, MaxZoom);
        if (Math.Abs(nextZoom - oldZoom) < 0.0001) return;

        var cursor = e.GetPosition(Viewport);
        double relX = cursor.X - Viewport.ActualWidth / 2.0;
        double relY = cursor.Y - Viewport.ActualHeight / 2.0;
        double ratio = nextZoom / oldZoom;

        panX = relX - (relX - panX) * ratio;
        panY = relY - (relY - panY) * ratio;
        zoomScale = nextZoom;
        isTrueOneToOne = false;
        zoomed = zoomScale > 1.02 || zoomScale < 0.98;
        if (Math.Abs(zoomScale - 1.0) <= 0.02)
        {
            zoomScale = 1.0;
            panX = 0;
            panY = 0;
            zoomed = false;
        }
        else if (zoomScale > 1.35)
        {
            EnsureTrueOriginalDecoded();
        }

        UpdateButtonStates();
        ApplyStageMatrix();
        e.Handled = true;
    }

    private void ApplyStageMatrix()
    {
        double vw = Viewport.ActualWidth;
        double vh = Viewport.ActualHeight;
        double fit = ComputeFitScale(out double iw, out double ih);
        if (vw <= 1 || vh <= 1 || iw <= 0 || ih <= 0 || fit <= 0)
        {
            UpdateZoomBadge();
            return;
        }

        StageImage.Width = iw;
        StageImage.Height = ih;
        double total = fit * zoomScale;

        var m = Matrix.Identity;
        m.Translate(-iw / 2.0, -ih / 2.0);
        m.Scale(flipH ? -total : total, total);
        if (rotationDeg != 0) m.Rotate(rotationDeg);
        m.Translate(vw / 2.0 + panX, vh / 2.0 + panY);
        StageMatrix.Matrix = m;

        ImageSurface.Cursor = zoomScale > 1.02 ? Cursors.SizeAll : Cursors.Arrow;
        UpdateZoomBadge();
    }

    private double ComputeFitScale(out double iw, out double ih)
    {
        iw = 0;
        ih = 0;
        double vw = Viewport.ActualWidth;
        double vh = Viewport.ActualHeight;
        if (StageImage.Source is BitmapSource bmp && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
        {
            iw = bmp.PixelWidth;
            ih = bmp.PixelHeight;
        }
        else if (list.Count > 0 && index >= 0 && index < list.Count)
        {
            iw = list[index].Width;
            ih = list[index].Height;
        }
        if (vw <= 1 || vh <= 1 || iw <= 0 || ih <= 0) return 0;
        bool rotated = rotationDeg is 90 or 270;
        double effW = rotated ? ih : iw;
        double effH = rotated ? iw : ih;
        return Math.Min(vw / effW, vh / effH);
    }

    private void UpdateZoomBadge()
    {
        if (ZoomBadge is null || ZoomBadgeText is null) return;
        var parts = new List<string>(3);
        if (isTrueOneToOne) parts.Add("1:1");
        else if (Math.Abs(zoomScale - 1.0) > 0.02) parts.Add($"{zoomScale:P0}");
        if (rotationDeg != 0) parts.Add($"{rotationDeg}°");
        if (flipH) parts.Add("镜像");
        if (slideshowRunning) parts.Add("放映中");

        bool show = parts.Count > 0;
        ZoomBadge.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) ZoomBadgeText.Text = string.Join(" · ", parts);
    }

    private void EnsureTrueOriginalDecoded()
    {
        if (fullOriginalLoaded || list.Count == 0) return;
        var piece = list[index];
        if (IsGif(piece.FilePath)) return;
        if (Math.Max(piece.Width, piece.Height) <= 3200 && StageImage.Source is BitmapSource cur &&
            Math.Max(cur.PixelWidth, cur.PixelHeight) >= Math.Max(piece.Width, piece.Height))
        {
            fullOriginalLoaded = true;
            return;
        }
        fullOriginalLoaded = true;
        var token = loading?.Token ?? CancellationToken.None;
        _ = LoadTrueFullAsync(piece, token);
    }

    private async Task LoadTrueFullAsync(AtelierPiece piece, CancellationToken token)
    {
        try
        {
            var bmp = await AtelierThumbs.FullAsync(piece, 0, token);
            if (!token.IsCancellationRequested && !IsGif(piece.FilePath))
            {
                StageImage.Source = bmp;
                ApplyStageMatrix();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (IsImageReadError(error))
        {
        }
    }

    private void CanvasMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ToggleZoom();
            e.Handled = true;
            return;
        }
        if (zoomScale <= 1.02 || !ImageSurface.CaptureMouse()) return;
        dragOrigin = e.GetPosition(Viewport);
        startPanX = panX;
        startPanY = panY;
        e.Handled = true;
    }

    private void CanvasMouseMove(object sender, MouseEventArgs e)
    {
        if (!ImageSurface.IsMouseCaptured) return;
        var pos = e.GetPosition(Viewport);
        panX = startPanX + (pos.X - dragOrigin.X);
        panY = startPanY + (pos.Y - dragOrigin.Y);
        ApplyStageMatrix();
    }

    private void CanvasMouseUp(object sender, MouseButtonEventArgs e) => EndPan();

    private void EndPan()
    {
        if (ImageSurface.IsMouseCaptured) ImageSurface.ReleaseMouseCapture();
    }
}
