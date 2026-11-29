using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrismShelf.Features.Theater;

/// <summary>呈现一个采样时间点；本地视频预览使用独立、静音的系统解码会话。</summary>
public partial class FrameCell : UserControl
{
    private Uri? source;
    private TimeSpan target;
    private bool ready;
    private bool failed;

    /// <summary>创建可由放映台重复使用的分镜格。</summary>
    public FrameCell()
    {
        InitializeComponent();
    }

    /// <summary>显示与样片正片相同的构图和时间戳。</summary>
    internal void ShowSample(ImageSource image, TimeSpan time)
    {
        FilmFrame.Visibility = Visibility.Collapsed;
        SampleFrame.Source = image;
        Hint.Visibility = Visibility.Collapsed;
        Stamp.Text = TheaterView.Clock(time);
    }

    /// <summary>定位独立的视频解码器，保持主播放头和音频不受影响。</summary>
    internal void ShowVideo(Uri uri, TimeSpan time)
    {
        target = time;
        Stamp.Text = TheaterView.Clock(time);
        if (source != uri)
        {
            source = uri;
            ready = false;
            failed = false;
            Hint.Text = "读取视频帧…";
            Hint.Visibility = Visibility.Visible;
            FilmFrame.Source = uri;
            FilmFrame.Play();
        }
        else if (ready && !failed)
        {
            FilmFrame.Position = target;
        }
    }

    private void VideoOpened(object sender, RoutedEventArgs e)
    {
        if (source is null || failed)
        {
            return;
        }
        FilmFrame.Pause();
        FilmFrame.Position = target;
        ready = FilmFrame.NaturalVideoWidth > 0 && FilmFrame.NaturalVideoHeight > 0;
        Hint.Text = "帧预览不可用";
        Hint.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
    }

    private void VideoFailed(object sender, ExceptionRoutedEventArgs e)
    {
        ready = false;
        failed = true;
        Hint.Text = "帧预览不可用";
        Hint.Visibility = Visibility.Visible;
    }

    /// <summary>释放独立解码会话和样片引用。</summary>
    internal void Close()
    {
        ready = false;
        if (source != null)
        {
            source = null;
            FilmFrame.Close();
            FilmFrame.Source = null;
        }
        SampleFrame.Source = null;
    }
}
