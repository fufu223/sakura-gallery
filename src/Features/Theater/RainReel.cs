using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Theater;

/// <summary>为同一时刻的样片放映、分镜和留影绘制相同的宽银幕构图。</summary>
internal sealed class RainReel
{
    internal static readonly TimeSpan Length = TimeSpan.FromSeconds(18);
    private const double ShotSeconds = 6;
    private const int Width = 1920;
    private const int Height = 816;
    private readonly BitmapImage[] plates = new BitmapImage[3];

    /// <summary>装载三个随应用打包的原创分镜，缺失或损坏时由放映台报告。</summary>
    internal RainReel()
    {
        for (int i = 0; i < plates.Length; i++)
        {
            BitmapImage plate = new();
            plate.BeginInit();
            plate.CacheOption = BitmapCacheOption.OnLoad;
            plate.UriSource = new Uri($"pack://application:,,,/Assets/Frames/rain-{i + 1}.jpg", UriKind.Absolute);
            plate.EndInit();
            plate.Freeze();
            plates[i] = plate;
        }
    }

    /// <summary>按绝对时间绘图，使拖动、暂停和连续播放使用一致的镜头运动。</summary>
    internal DrawingImage Frame(TimeSpan at)
    {
        double seconds = Math.Clamp(at.TotalSeconds, 0, Length.TotalSeconds);
        int shot = Math.Min(2, (int)(seconds / ShotSeconds));
        double progress = Math.Clamp((seconds - shot * ShotSeconds) / ShotSeconds, 0, 1);
        double eased = progress * progress * (3 - 2 * progress);
        BitmapImage plate = plates[shot];
        double zoom = shot == 1 ? 1.09 - .07 * eased : 1.015 + .075 * eased;
        double scale = Math.Max((double)Width / plate.PixelWidth, (double)Height / plate.PixelHeight) * zoom;
        double w = plate.PixelWidth * scale;
        double h = plate.PixelHeight * scale;
        double pan = shot == 1 ? .64 - .28 * eased : .34 + .32 * eased;
        DrawingGroup scene = new();
        using (DrawingContext dc = scene.Open())
        {
            dc.PushClip(new RectangleGeometry(new Rect(0, 0, Width, Height)));
            dc.DrawImage(plate, new Rect((Width - w) * pan, (Height - h) * (.46 + .08 * eased), w, h));
            dc.Pop();
        }
        DrawingImage frame = new(scene);
        frame.Freeze();
        return frame;
    }

    /// <summary>以样片母版像素返回冻结的当前帧，供宿主编码保存。</summary>
    internal BitmapSource Capture(TimeSpan at)
    {
        DrawingVisual visual = new();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawImage(Frame(at), new Rect(0, 0, Width, Height));
        }
        RenderTargetBitmap bitmap = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
