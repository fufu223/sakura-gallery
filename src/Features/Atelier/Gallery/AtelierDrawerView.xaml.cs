using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace PrismShelf.Atelier.Gallery;

/// <summary>右侧收藏空间与图源配置抽屉。</summary>
public partial class AtelierDrawerView : UserControl
{
    public AtelierDrawerView()
    {
        InitializeComponent();
        DrawerCloseBtn.Content = AtelierIcons.CreateIcon(AtelierIcons.CloseCross, 14, null, null, 1.8);
        DrawerCloseBtn.SetResourceReference(Control.ForegroundProperty, "InkSecondary");
    }

    public event Action? PickFolderRequested;
    public event Action? RescanRequested;
    public event Action<bool>? RatingFilterChanged;
    public event Action? AnimeOpenRequested;
    public event Action? AnimeSourcesRequested;
    public event Action? AudioOpenRequested;
    public event Action? AudioPickRequested;
    public event Action<bool>? OpenStateChanged;

    /// <summary>抽屉当前是否处于打开或显示状态。</summary>
    public bool IsOpen => Visibility == Visibility.Visible;

    /// <summary>更新画集图源目录与分级过滤按钮状态。</summary>
    public void UpdateGalleryState(string directory, bool includeAllRatings)
    {
        if (directory.Length == 0)
        {
            DrawerSourceName.Text = "尚未选择目录";
            DrawerSourcePath.Text = "请选择本地图片文件夹或数据集根目录";
        }
        else
        {
            string name = Path.GetFileName(directory.TrimEnd('\\', '/'));
            DrawerSourceName.Text = string.IsNullOrEmpty(name) ? directory : name;
            DrawerSourcePath.Text = directory;
        }

        RatingSafeBtn.Tag = includeAllRatings ? null : "active";
        RatingAllBtn.Tag = includeAllRatings ? "active" : null;
    }

    /// <summary>更新番剧规则源摘要文字。</summary>
    public void SetAnimeStatus(string status) => DrawerAnimeStatus.Text = status;

    /// <summary>更新原声唱片馆目录文字。</summary>
    public void SetAudioPath(string path) => DrawerAudioPath.Text = path;

    /// <summary>平滑展开右侧抽屉。</summary>
    public void Open()
    {
        BeginAnimation(OpacityProperty, null);
        IsHitTestVisible = true;
        Visibility = Visibility.Visible;
        OpenStateChanged?.Invoke(true);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    /// <summary>平滑收起右侧抽屉。</summary>
    public void Close()
    {
        if (Visibility != Visibility.Visible) return;
        IsHitTestVisible = false;
        var anim = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(160));
        anim.Completed += (_, _) =>
        {
            if (!IsHitTestVisible)
            {
                Visibility = Visibility.Collapsed;
                OpenStateChanged?.Invoke(false);
            }
        };
        BeginAnimation(OpacityProperty, anim);
    }

    private void BackdropMouseDown(object sender, MouseButtonEventArgs e)
    {
        Close();
        e.Handled = true;
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void PickFolderClick(object sender, RoutedEventArgs e) => PickFolderRequested?.Invoke();
    private void RescanClick(object sender, RoutedEventArgs e) => RescanRequested?.Invoke();
    private void RatingSafeClick(object sender, RoutedEventArgs e) => RatingFilterChanged?.Invoke(false);
    private void RatingAllClick(object sender, RoutedEventArgs e) => RatingFilterChanged?.Invoke(true);
    private void AnimeOpenClick(object sender, RoutedEventArgs e) => AnimeOpenRequested?.Invoke();
    private void AnimeSourcesClick(object sender, RoutedEventArgs e) => AnimeSourcesRequested?.Invoke();
    private void AudioOpenClick(object sender, RoutedEventArgs e) => AudioOpenRequested?.Invoke();
    private void AudioPickClick(object sender, RoutedEventArgs e) => AudioPickRequested?.Invoke();
}
