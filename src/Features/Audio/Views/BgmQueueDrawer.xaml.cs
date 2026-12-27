using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace PrismShelf.Features.Audio.Views;

/// <summary>播放队列、最近播放和自定义歌单共用同一虚拟化列表。</summary>
public partial class BgmQueueDrawer : UserControl
{
    private sealed record Row(AudioTrack Track, Visibility Editable);
    private readonly AudioPlaybackController player;
    private readonly AudioPreferences prefs;
    private readonly Func<AudioCollection> library;
    private readonly Action save;
    private readonly string[] protectedRoots;
    private AudioPlaylist? playlist;
    private bool history;
    private bool rebuilding;
    private Point? start;
    private Action? undo;
    private List<AudioTrack> tracks = [];

    /// <summary>按实时队列和个人配置初始化；变更通过宿主统一落盘。</summary>
    internal BgmQueueDrawer(AudioPlaybackController player, AudioPreferences prefs, Func<AudioCollection> library,
        Action save, AudioPlaylist? initial, params string[] protectedRoots)
    {
        this.player = player;
        this.prefs = prefs;
        this.library = library;
        this.save = save;
        this.protectedRoots = protectedRoots;
        InitializeComponent();
        SelectList(initial);
    }

    private void SelectList(AudioPlaylist? selected)
    {
        rebuilding = true;
        Lists.ItemsSource = new[] { "播放队列", "最近播放" }.Concat(prefs.Playlists.Select(p => "歌单 · " + p.Name)).ToList();
        Lists.SelectedIndex = selected is null ? 0 : prefs.Playlists.IndexOf(selected) + 2;
        rebuilding = false;
        SwitchList();
    }

    private void SelectionChangedHandler(object sender, SelectionChangedEventArgs e)
    {
        if (!rebuilding) SwitchList();
    }

    private void SwitchList()
    {
        history = Lists.SelectedIndex == 1;
        playlist = prefs.Playlists.ElementAtOrDefault(Lists.SelectedIndex - 2);
        NameInput.Text = playlist?.Name ?? "";
        PlaylistActions.Visibility = Rename.Visibility = playlist is null ? Visibility.Collapsed : Visibility.Visible;
        Clear.Visibility = history ? Visibility.Collapsed : Visibility.Visible;
        Undo.Visibility = Visibility.Collapsed;
        undo = null;
        Refresh();
    }

    /// <summary>重扫或切歌后刷新当前数据源，保留选中的歌单。</summary>
    internal void Refresh()
    {
        tracks = history ? library().Resolve(prefs.RecentPaths) : playlist is null ? player.QueueSnapshot.ToList() : library().Resolve(playlist.Paths);
        CountLabel.Text = $"共 {tracks.Count} 首";
        Rows.ItemsSource = tracks.Select(t => new Row(t, history ? Visibility.Collapsed : Visibility.Visible)).ToList();
        Rows.SelectedIndex = tracks.FindIndex(t => t.FilePath == player.CurrentTrack?.FilePath);
    }

    private void CreateClick(object sender, RoutedEventArgs e) => Create(NameInput.Text, []);

    private void Create(string name, List<string> paths)
    {
        name = name.Trim();
        if (name.Length == 0 || prefs.Playlists.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Message.Text = "请输入不重复的歌单名称。";
            return;
        }
        var created = new AudioPlaylist { Name = name, Paths = paths };
        prefs.Playlists.Add(created);
        SelectList(created);
        save();
    }

    private void RenameClick(object sender, RoutedEventArgs e)
    {
        string name = NameInput.Text.Trim();
        if (playlist is null || name.Length == 0 || prefs.Playlists.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Message.Text = "请输入不重复的歌单名称。";
            return;
        }
        playlist.Name = name;
        SelectList(playlist);
        save();
    }

    private void DeleteClick(object sender, RoutedEventArgs e)
    {
        if (playlist is not { } removed) return;
        int index = prefs.Playlists.IndexOf(removed);
        prefs.Playlists.RemoveAt(index);
        SelectList(null);
        Remember(() =>
        {
            prefs.Playlists.Insert(index, removed);
            SelectList(removed);
        });
        save();
    }

    private void Remember(Action restore)
    {
        undo = restore;
        Undo.Visibility = Visibility.Visible;
    }

    private void UndoClick(object sender, RoutedEventArgs e)
    {
        undo?.Invoke();
        Undo.Visibility = Visibility.Collapsed;
        undo = null;
        Refresh();
        save();
    }

    private void AddCurrentClick(object sender, RoutedEventArgs e)
    {
        if (player.CurrentTrack is not { } current || playlist is null) return;
        if (!playlist.Paths.Contains(current.FilePath, StringComparer.OrdinalIgnoreCase)) playlist.Paths.Add(current.FilePath);
        Refresh();
        save();
    }

    private void PlayAllClick(object sender, RoutedEventArgs e)
    {
        if (tracks.Count == 0) return;
        player.SetQueue(tracks);
        player.PlayTrack(tracks[0]);
        Refresh();
        save();
    }

    private void PlayClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        if (playlist is not null) player.SetQueue(tracks);
        player.PlayTrack(row.Track);
        Refresh();
        save();
    }

    private void NextClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        player.Enqueue(row.Track, true);
        Refresh();
        save();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Row row }) Edit(row.Track, null);
    }

    private void ClearClick(object sender, RoutedEventArgs e) => Edit(null, null);

    private void Edit(AudioTrack? source, AudioTrack? target)
    {
        if (history) return;
        if (playlist is { } list)
        {
            var before = list.Paths.ToList();
            Remember(() => list.Paths = before);
            // 按完整路径移动，保留本次扫描未挂载的离线项。
            if (source is null) list.Paths.Clear();
            else
            {
                int index = list.Paths.FindIndex(p => p.Equals(target?.FilePath, StringComparison.OrdinalIgnoreCase));
                list.Paths.RemoveAll(p => p.Equals(source.FilePath, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) list.Paths.Insert(Math.Min(index, list.Paths.Count), source.FilePath);
            }
        }
        else
        {
            var before = player.QueueSnapshot;
            Remember(() => player.EditQueue(before));
            var items = before.ToList();
            if (source is null) items.Clear();
            else
            {
                int index = items.FindIndex(t => t.FilePath == target?.FilePath);
                items.RemoveAll(t => t.FilePath == source.FilePath);
                if (index >= 0) items.Insert(Math.Min(index, items.Count), source);
            }
            player.EditQueue(items);
        }
        Refresh();
        save();
    }

    private void GripDown(object sender, MouseButtonEventArgs e) => start = e.GetPosition(this);

    private void GripMove(object sender, MouseEventArgs e)
    {
        if (history || e.LeftButton != MouseButtonState.Pressed || start is not { } origin ||
            (e.GetPosition(this) - origin).Length < SystemParameters.MinimumVerticalDragDistance ||
            sender is not FrameworkElement { DataContext: Row row } grip) return;
        start = null;
        DragDrop.DoDragDrop(grip, row, DragDropEffects.Move);
    }

    private void RowDrop(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Row target } && e.Data.GetData(typeof(Row)) is Row source && target != source)
        {
            Edit(source.Track, target.Track);
        }
    }

    private void ImportClick(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Title = "导入本地歌单", Filter = "UTF-8 歌单|*.m3u8" };
        if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var items = AudioPlaylistFile.Read(picker.FileName, library());
            if (items.Count == 0) Message.Text = "未匹配到本地原声，已忽略外部或无效条目。";
            else Create(Path.GetFileNameWithoutExtension(picker.FileName), items);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            Message.Text = "导入失败：" + ex.Message;
        }
    }

    private void ExportClick(object sender, RoutedEventArgs e)
    {
        if (playlist is null) return;
        try
        {
            Message.Text = "已导出：" + AudioPlaylistFile.Export(playlist, protectedRoots);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Message.Text = "导出失败：" + ex.Message;
        }
    }
}
