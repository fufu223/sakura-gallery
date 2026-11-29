using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PrismShelf.Features.Reading;

public partial class MusicView : UserControl
{
    private sealed record Album(string Name, IReadOnlyList<ShelfFile> Tracks);
    private readonly ReadingSession session;
    private readonly string? target;
    private CancellationTokenSource? scan;
    private CancellationTokenSource? coverWork;
    private CancellationTokenSource? shelfWork;
    private List<Album> albums = [];
    private Album? album;
    private int shelfStart;
    private bool updating;
    private bool following;
    private BitmapSource? previewCover;
    private string? SelectedPath => (Tracks.SelectedItem as ShelfFile)?.Path;
    private bool SelectedIsCurrent => SelectedPath != null && string.Equals(SelectedPath, session.Track, StringComparison.OrdinalIgnoreCase);

    /// <summary>创建原声页，按可选完整路径定位曲目，卸载时保留会话播放。</summary>
    internal MusicView(ReadingSession session, string? target)
    {
        this.session = session;
        this.target = target;
        InitializeComponent();
        Gain.Value = session.Volume;
        Update();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (scan != null)
        {
            return;
        }
        scan = new CancellationTokenSource();
        var token = scan.Token;
        session.Changed += Update;
        session.Tick += UpdateTime;
        string? root = session.MusicRoot;
        List<ShelfFile> files;
        try
        {
            files = await Task.Run(() => LocalShelf.Scan(root, true, token), token);
            token.ThrowIfCancellationRequested();
            albums = files.GroupBy(f => Path.GetDirectoryName(f.Path!)!, StringComparer.OrdinalIgnoreCase)
                .Select(group => new Album(Path.GetFileName(group.Key) is { Length: > 0 } name ? name : group.Key, group.ToList())).ToList();
            SourceHint.Text = files.Count == 0 ? "音频库为空" : $"{albums.Count} 张目录专辑 · {files.Count} 首";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            albums = [];
            SourceHint.Text = "音频目录不可读取，请重新选择。";
        }
        if (token.IsCancellationRequested)
        {
            return;
        }
        Stage.Visibility = albums.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = albums.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (albums.Count == 0)
        {
            return;
        }
        string? wanted = target ?? session.Track ?? session.BoundTrack;
        var selected = albums.FirstOrDefault(a => a.Tracks.Any(t => string.Equals(t.Path, wanted, StringComparison.OrdinalIgnoreCase)));
        ChooseAlbum(selected ?? albums[0], wanted);
        shelfStart = albums.IndexOf(album!) / 3 * 3;
        if (target != null && selected != null && (!SelectedIsCurrent || !session.IsPlaying && !session.Loading))
        {
            session.Toggle(SelectedPath!);
        }
        else if (target != null && selected == null)
        {
            SourceHint.Text = "当前目录中未找到指定音轨。";
        }
        await DrawShelfAsync();
    }

    private static void Cancel(ref CancellationTokenSource? source)
    {
        source?.Cancel();
        source?.Dispose();
        source = null;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        session.Changed -= Update;
        session.Tick -= UpdateTime;
        Cancel(ref scan);
        Cancel(ref coverWork);
        Cancel(ref shelfWork);
    }

    private void ChooseAlbum(Album choice, string? path)
    {
        album = choice;
        Tracks.ItemsSource = choice.Tracks;
        Tracks.SelectedItem = choice.Tracks.FirstOrDefault(t => string.Equals(t.Path, path, StringComparison.OrdinalIgnoreCase)) ?? choice.Tracks[0];
    }

    private async Task DrawShelfAsync()
    {
        Cancel(ref shelfWork);
        if (scan == null)
        {
            return;
        }
        shelfWork = CancellationTokenSource.CreateLinkedTokenSource(scan.Token);
        var token = shelfWork.Token;
        Albums.Children.Clear();
        int end = Math.Min(albums.Count, shelfStart + 3);
        EarlierAlbums.IsEnabled = shelfStart > 0;
        LaterAlbums.IsEnabled = end < albums.Count;
        ShelfCount.Text = $"{shelfStart / 3 + 1} / {(albums.Count + 2) / 3}";
        for (int i = shelfStart; i < end; i++)
        {
            var item = albums[i];
            var art = new Image { Stretch = Stretch.UniformToFill };
            var panel = new Grid { Background = (Brush)FindResource("ShelfLavender"), ClipToBounds = true };
            panel.Children.Add(new TextBlock { Text = "♪", FontSize = 48, Foreground = (Brush)FindResource("ShelfAccent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(art);
            var label = new StackPanel { Background = new SolidColorBrush(Color.FromArgb(210, 46, 37, 63)), VerticalAlignment = VerticalAlignment.Bottom };
            label.Children.Add(new TextBlock { Text = item.Name, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 4, 6, 0) });
            label.Children.Add(new TextBlock { Text = $"{item.Tracks.Count} 首", Foreground = Brushes.White, Margin = new Thickness(8, 0, 6, 4), FontSize = 11 });
            panel.Children.Add(label);
            var card = new Button
            {
                Style = (Style)FindResource("ShelfAction"), Content = panel, Tag = item,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(5, 0, 5, 3), Padding = new Thickness(2), BorderThickness = new Thickness(2),
                BorderBrush = (Brush)FindResource(item == album ? "ShelfAccent" : "ShelfLine")
            };
            AutomationProperties.SetAutomationId(card, $"MusicAlbum{i + 1}");
            AutomationProperties.SetName(card, item.Name);
            card.Click += AlbumClicked;
            Albums.Children.Add(card);
            try
            {
                var image = await Task.Run(() => LocalShelf.ReadCover(item.Tracks[0].Path!, token), token);
                token.ThrowIfCancellationRequested();
                art.Source = image;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 音轨仍可选，离线的封套保留通用音符。
            }
        }
    }

    private async void AlbumClicked(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is Album selected && selected != album)
        {
            ChooseAlbum(selected, session.Track);
            await DrawShelfAsync();
        }
    }

    private async void EarlierAlbumsClick(object sender, RoutedEventArgs e)
    {
        shelfStart = Math.Max(0, shelfStart - 3);
        await DrawShelfAsync();
    }

    private async void LaterAlbumsClick(object sender, RoutedEventArgs e)
    {
        shelfStart += 3;
        await DrawShelfAsync();
    }

    private async void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Cancel(ref coverWork);
        previewCover = null;
        Update();
        if (SelectedPath is not { } path || scan == null)
        {
            return;
        }
        coverWork = CancellationTokenSource.CreateLinkedTokenSource(scan.Token);
        var token = coverWork.Token;
        try
        {
            var image = await Task.Run(() => LocalShelf.ReadCover(path, token), token);
            token.ThrowIfCancellationRequested();
            previewCover = image;
            Update();
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // 新选择与当前显示的真实封套优先。
        }
    }

    private void Update()
    {
        string? path = SelectedPath;
        bool current = SelectedIsCurrent;
        bool bound = path != null && string.Equals(path, session.BoundTrack, StringComparison.OrdinalIgnoreCase);
        TrackName.Text = Path.GetFileNameWithoutExtension(path) ?? "选择音轨";
        TrackInfo.Text = path == null ? "" : $"{Path.GetExtension(path).TrimStart('.').ToUpperInvariant()} · {album?.Name}";
        if (current && session.AudioNotice.Length != 0)
        {
            TrackInfo.Text = session.AudioNotice;
        }
        else if (!current && session.Track != null && session.IsPlaying)
        {
            TrackInfo.Text += $" · 正在播放 {Path.GetFileNameWithoutExtension(session.Track)}";
        }
        CoverArt.Source = current ? session.Cover ?? previewCover : previewCover;
        Play.Content = current && session.Loading ? "载入中" : current && session.IsPlaying ? "暂停" : "播放";
        Play.IsEnabled = path != null;
        Previous.IsEnabled = Tracks.SelectedIndex > 0;
        Next.IsEnabled = Tracks.SelectedIndex >= 0 && Tracks.SelectedIndex + 1 < Tracks.Items.Count;
        ReadOn.Content = session.Book == null ? "进入文库 ›" : $"续读《{session.Book.Title}》 ›";
        ReadOn.ToolTip = session.ChapterCaption;
        BindChapter.Content = bound ? "解除本章绑定" : "绑定当前章节";
        BindChapter.IsEnabled = session.Book != null && path != null;
        BindChapter.ToolTip = session.ChapterCaption;
        following = true;
        Cues.ItemsSource = current ? session.Lyrics : null;
        following = false;
        updating = true;
        Gain.Value = session.Volume;
        updating = false;
        UpdateTime();
    }

    private void UpdateTime()
    {
        var current = SelectedIsCurrent;
        var duration = current ? session.Duration : TimeSpan.Zero;
        var position = current ? session.Position : TimeSpan.Zero;
        updating = true;
        Timeline.IsEnabled = duration > TimeSpan.Zero;
        Timeline.Maximum = Math.Max(1, duration.TotalSeconds);
        if (!Timeline.IsMouseCaptureWithin)
        {
            Timeline.Value = position.TotalSeconds;
        }
        updating = false;
        Timecode.Text = $"{Format(position)} / {Format(duration)}";
        var cues = session.Lyrics;
        if (!current || cues.Count == 0)
        {
            Cues.Visibility = Visibility.Collapsed;
            LyricLine.Visibility = Visibility.Visible;
            LyricLine.Text = !current ? "播放后显示歌词" : session.Loading ? "正在载入…" : "无同步歌词";
            return;
        }
        Cues.Visibility = Visibility.Visible;
        LyricLine.Visibility = Visibility.Collapsed;
        int low = 0;
        int high = cues.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (cues[mid].Time <= position)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }
        int index = low - 1;
        LyricLine.Text = index < 0 ? "前奏" : cues[index].Text;
        if (Cues.SelectedIndex != index)
        {
            following = true;
            Cues.SelectedIndex = index;
            if (index >= 0)
            {
                Cues.ScrollIntoView(cues[index]);
            }
            following = false;
        }
    }

    private void CueSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!following && SelectedIsCurrent && Cues.SelectedItem is Lyric cue)
        {
            session.Seek(cue.Time);
        }
    }

    private static string Format(TimeSpan time) => time.TotalHours >= 1 ? time.ToString(@"h\:mm\:ss") : time.ToString(@"mm\:ss");

    private void PlayClick(object sender, RoutedEventArgs e)
    {
        if (SelectedPath is { } path)
        {
            session.Toggle(path);
        }
    }

    private void PlayRelative(int delta)
    {
        int index = Tracks.SelectedIndex + delta;
        if (index >= 0 && index < Tracks.Items.Count)
        {
            Tracks.SelectedIndex = index;
            if (SelectedPath is { } path && (!SelectedIsCurrent || !session.IsPlaying))
            {
                session.Toggle(path);
            }
        }
    }

    private void BindClick(object sender, RoutedEventArgs e)
    {
        if (SelectedPath is { } path)
        {
            session.Bind(path);
        }
    }

    private void TimelineChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded && !updating && SelectedIsCurrent)
        {
            session.Seek(TimeSpan.FromSeconds(e.NewValue));
        }
    }

    private void GainChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (IsLoaded && !updating)
        {
            session.Volume = e.NewValue;
        }
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => PlayRelative(-1);
    private void NextClick(object sender, RoutedEventArgs e) => PlayRelative(1);
    private void Navigate(object sender, RoutedEventArgs e) => session.Navigate((string)((Button)sender).Tag);
}
