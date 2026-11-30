using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace PrismShelf.Features.Theater;

public partial class TheaterView
{
    private static readonly Geometry Speaker = Geometry.Parse("M1,5 H5 L10,1 V15 L5,11 H1 Z M13,5 Q16,8 13,11 M16,2 Q22,8 16,14");
    private static readonly Geometry MutedSpeaker = Geometry.Parse("M1,5 H5 L10,1 V15 L5,11 H1 Z M13,5 L19,11 M19,5 L13,11");
    private string[] episodeFiles = [];
    private Action<string>? openEpisode;
    private SrtTrack? subtitle;
    private Button? drawerAnchor;
    private double previousVolume = 65;

    /// <summary>设置选集抽屉显示的本地视频；用户选择其他集时，将原始路径交给宿主打开。</summary>
    /// <param name="files">宿主提供的有序分集路径，重复或空白条目会略过。</param>
    /// <param name="open">WPF 界面线程上的打开回调，由宿主保存当前断点并导航。</param>
    public void SetEpisodes(IReadOnlyList<string> files, Action<string> open)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(open);
        if (disposed)
        {
            return;
        }
        episodeFiles = files.Where(file => !string.IsNullOrWhiteSpace(file)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        openEpisode = open;
        if (drawerAnchor == EpisodesButton)
        {
            PopulateEpisodes();
        }
    }

    private void PopulateEpisodes()
    {
        EpisodeRows.Children.Clear();
        if (episodeFiles.Length == 0)
        {
            EpisodeHint.Text = videoPath == null ? "当前放映《雨停之前》原创样片。番剧来源中有本地影片后，可在这里选集。" : "本次打开的影片没有其他分集。";
            return;
        }
        EpisodeHint.Text = string.Format(CultureInfo.CurrentCulture, "{0} 个本地视频", episodeFiles.Length);
        for (int index = 0; index < episodeFiles.Length; index++)
        {
            string file = episodeFiles[index];
            bool current = string.Equals(videoPath, file, StringComparison.OrdinalIgnoreCase);
            string name = Path.GetFileNameWithoutExtension(file);
            string label = current ? "正在放映 · " + name : name;
            Button row = new()
            {
                Style = (Style)FindResource("TheaterButton"),
                Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 245 },
                ToolTip = file,
                Margin = new Thickness(0, 0, 0, 4),
                Background = current ? (Brush)FindResource("IrisSelection") : (Brush)FindResource("DrawerRow"),
                BorderBrush = current ? (Brush)FindResource("Iris") : Brushes.Transparent
            };
            AutomationProperties.SetAutomationId(row, "TheaterEpisode_" + index.ToString(CultureInfo.InvariantCulture));
            AutomationProperties.SetName(row, label);
            row.Click += (_, _) =>
            {
                if (!File.Exists(file))
                {
                    EpisodeHint.Text = "此文件已移动或删除：" + name;
                    return;
                }
                CloseDrawer();
                if (!current)
                {
                    openEpisode?.Invoke(file);
                }
            };
            EpisodeRows.Children.Add(row);
        }
    }

    private void EpisodesClick(object sender, RoutedEventArgs e)
    {
        if (ToggleDrawer(EpisodesButton, "选集"))
        {
            PopulateEpisodes();
        }
    }

    private void SubtitleClick(object sender, RoutedEventArgs e) => ToggleDrawer(SubtitleButton, "字幕与音轨");

    private bool ToggleDrawer(Button anchorButton, string title)
    {
        if (drawerAnchor == anchorButton)
        {
            CloseDrawer();
            return false;
        }
        HidePreview();
        drawerAnchor = anchorButton;
        DrawerTitle.Text = title;
        EpisodesPanel.Visibility = anchorButton == EpisodesButton ? Visibility.Visible : Visibility.Collapsed;
        SubtitlePanel.Visibility = anchorButton == SubtitleButton ? Visibility.Visible : Visibility.Collapsed;
        Drawer.Visibility = Visibility.Visible;
        DrawerCloseButton.Focus();
        return true;
    }

    private void CloseDrawerClick(object sender, RoutedEventArgs e) => CloseDrawer();

    private void CloseDrawer()
    {
        Drawer.Visibility = Visibility.Collapsed;
        drawerAnchor?.Focus();
        drawerAnchor = null;
    }

    private void RefreshVolume()
    {
        bool available = ready && videoUri != null && Film.HasAudio;
        VolumeSlider.IsEnabled = available;
        MuteButton.IsEnabled = available;
        double value = VolumeSlider.Value;
        Film.Volume = value / 100;
        SoundIcon.Data = available && value > 0 ? Speaker : MutedSpeaker;
        string help = available ? $"音量 {value:0}% · ↑ / ↓ 调整，M 静音" : reel != null ? "原创分镜样片没有音轨" : "当前没有可播放的音轨";
        MuteButton.ToolTip = help;
        VolumeSlider.ToolTip = help;
        VolumeSlider.Opacity = available ? 1 : .45;
        AutomationProperties.SetName(MuteButton, value == 0 ? "取消静音" : "静音");
    }

    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsInitialized && !disposed)
        {
            RefreshVolume();
        }
    }

    private void MuteClick(object sender, RoutedEventArgs e) => ToggleMute();

    private void ToggleMute()
    {
        if (VolumeSlider.IsEnabled && VolumeSlider.Value > 0)
        {
            previousVolume = VolumeSlider.Value;
            VolumeSlider.Value = 0;
        }
        else if (VolumeSlider.IsEnabled)
        {
            VolumeSlider.Value = previousVolume;
        }
    }

    private bool HandlePanelKey(KeyEventArgs e)
    {
        if (drawerAnchor != null)
        {
            if (e.Key == Key.Escape)
            {
                CloseDrawer();
                e.Handled = true;
            }
            return true;
        }
        if (e.Key == Key.M && !e.IsRepeat)
        {
            ToggleMute();
            e.Handled = true;
            return true;
        }
        if (VolumeSlider.IsEnabled && (e.Key == Key.Up || e.Key == Key.Down || VolumeSlider.IsKeyboardFocusWithin && (e.Key == Key.Left || e.Key == Key.Right)))
        {
            VolumeSlider.Value = Math.Clamp(VolumeSlider.Value + (e.Key is Key.Up or Key.Right ? 5 : -5), 0, 100);
            e.Handled = true;
            return true;
        }
        return false;
    }

    private void SelectSubtitleClick(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "选择外挂字幕",
            Filter = "SubRip 字幕 (*.srt)|*.srt",
            CheckFileExists = true,
            InitialDirectory = videoPath == null ? "" : Path.GetDirectoryName(videoPath) ?? ""
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            LoadSubtitle(dialog.FileName);
        }
    }

    private void LoadSubtitle(string file)
    {
        try
        {
            SrtTrack next = SrtTrack.Load(file);
            subtitle = next;
            SubtitleStatus.Text = "当前外挂字幕 · " + Path.GetFileName(file);
            ClearSubtitle.IsEnabled = true;
            PaintSubtitle();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
        {
            SubtitleStatus.Text = $"无法载入 {Path.GetFileName(file)}。{error.Message}";
            if (subtitle != null)
            {
                SubtitleStatus.Text += " 仍使用此前选中的字幕。";
            }
        }
    }

    private void ClearSubtitleClick(object sender, RoutedEventArgs e)
    {
        subtitle = null;
        ClearSubtitle.IsEnabled = false;
        SubtitleStatus.Text = "外挂字幕已关闭。";
        PaintSubtitle();
    }

    private void PaintSubtitle()
    {
        string text = subtitle?.At(displayed) ?? "";
        if (text != CaptionText.Text)
        {
            CaptionText.Text = text;
        }
        CaptionPlate.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
