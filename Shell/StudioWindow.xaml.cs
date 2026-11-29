using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PrismShelf.Features.Home;
using PrismShelf.Features.Paths;
using PrismShelf.Features.Reading;
using PrismShelf.Features.SceneGallery;
using PrismShelf.Features.Series;
using PrismShelf.Features.Theater;
using PrismShelf.Storage;

namespace PrismShelf.Shell;

public partial class StudioWindow : Window
{
    private enum Place { Home, Anime, Theater, Gallery, Reader, Music, Paths, Series }
    private sealed record Capture(BitmapSource Image, string? Video, TimeSpan At, string? Chapter);
    private readonly StudioStore store = new();
    private readonly ReadingSession reading = new();
    private readonly SeriesSession series = new();
    private readonly DispatcherTimer noticeTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private TheaterView? theater;
    private string? playingFile;
    private bool revisiting;
    private Place place;
    private Place beforePaths;
    private string? galleryKey;
    private Capture? pending;
    private Action? noticeCommand;
    private string? returnStill;
    private TimeSpan settingsPosition;
    private bool focusMode;
    private WindowState oldState;

    /// <summary>打开私人藏馆，读取已选择的来源并按需协调播放、收藏和归档。</summary>
    public StudioWindow()
    {
        InitializeComponent();
        MiniHost.Content = reading.CreateMiniPlayer();
        reading.PathsRequested += () => ShowPaths(false);
        reading.ReaderRequested += () => ShowReader();
        reading.MusicRequested += () => ShowMusic();
        reading.HomeRequested += ShowHome;
        reading.LookupProgress = key => store.GetProgress(key);
        reading.ProgressChanged += (key, pos) => Guard(() => store.SetProgress(key, pos));
        reading.IllustrationRequested += (frame, chapter) => BeginSave(new Capture(frame, null, TimeSpan.Zero, chapter));
        noticeTimer.Tick += (_, _) => HideNotice();
        Loaded += async (_, _) =>
        {
            ShowHome();
            await RefreshSourcesAsync();
            if (store.Warning != null) Notify(store.Warning);
        };
        Closing += (_, e) => e.Cancel = !CanLeavePage();
        Closed += (_, _) =>
        {
            EndTheater();
            reading.Dispose();
            scan?.Cancel();
            noticeTimer.Stop();
        };
        PreviewKeyDown += ShellKeyDown;
    }

    private bool CanLeavePage() => Stage.Content is not SceneGalleryView gallery || gallery.CanNavigateAway();

    private void Switch(Place next, FrameworkElement view)
    {
        if (!CanLeavePage()) return;
        CloseSearch();
        HideNotice();
        if (place == Place.Theater && next != Place.Theater)
        {
            EndTheater();
            reading.RestoreAfterTheater();
            if (focusMode) ToggleFull();
        }
        place = next;
        Stage.Content = view;
        foreach (var entry in new[] { (Brand, Place.Home), (AnimeNav, Place.Anime), (NovelNav, Place.Reader), (GalleryNav, Place.Gallery), (MusicNav, Place.Music), (PathsNav, Place.Paths) })
        {
            entry.Item1.Tag = entry.Item2 == next || (entry.Item2 == Place.Anime && next is Place.Theater or Place.Series) ? "active" : null;
        }
    }

    private void ShowHome()
    {
        EndTheater();
        string last = store.GetNote("studio:last-video");
        string? movie = videos.Contains(last, StringComparer.OrdinalIgnoreCase) ? last : videos.FirstOrDefault();
        string lastKey = store.GetNote("studio:last-image");
        var lastImage = Photos().FirstOrDefault(i => i.Key == lastKey) ?? Photos().FirstOrDefault();
        var still = store.Stills.FirstOrDefault();
        bool pictureHome = movie == null && images.Count > 0 && lastImage != null;
        var work = pictureHome
            ? new StudioHome(lastImage!.Title, "我的画集", "从这张作品继续翻阅", "打开这张作品", lastImage.ImageUri, lastImage.ImageUri, novelFiles.Count != 0)
            : StudioHome.ForVideo(movie, store.GetProgress(movie ?? "theater:sample:rain"), movie == null ? null : store.Stills.FirstOrDefault(s => string.Equals(s.Source, movie, StringComparison.OrdinalIgnoreCase))?.File, lastImage?.ImageUri, novelFiles.Count != 0);
        if (still != null) work.SetGalleryStill(still.File);
        work.PrimaryRequested += () => { if (pictureHome) ShowGallery(lastImage!.Key); else OpenTheater(movie); };
        work.GalleryRequested += () => ShowGallery(still?.File);
        work.PathsRequested += () => ShowPaths(false);
        work.ReaderRequested += () => ShowReader();
        Switch(Place.Home, work);
    }

    private void OpenTheater(string? file, TimeSpan? at = null, string? fromStill = null)
    {
        if (!CanLeavePage()) return;
        if (file != null && !File.Exists(file))
        {
            Notify("原片暂不可用。请检查媒体目录。", "查看路径", () => ShowPaths(false));
            return;
        }
        EndTheater();
        playingFile = file;
        returnStill = fromStill;
        revisiting = fromStill != null;
        reading.SuspendForTheater();
        var player = new TheaterView(file, at ?? store.GetProgress(file ?? "theater:sample:rain"), store.Stills.Where(s => s.Source == file).Select(s => s.At).ToArray());
        theater = player;
        player.SetEpisodes(videos, path => OpenTheater(path));
        player.CaptureRequested += (image, time) => BeginSave(new Capture(image, file, time, null));
        player.MarkOpened += time =>
        {
            var still = store.Stills.LastOrDefault(s => s.Source == file && s.At == time);
            if (still != null) ShowGallery(still.File);
        };
        player.ExitRequested += () => { if (returnStill != null) ShowGallery(returnStill); else ShowHome(); };
        Switch(Place.Theater, player);
        if (fromStill != null) player.PausePlayback();
        if (file != null) _ = RestoreMarksAsync(player, store.Stills.Where(s => s.Source == file).ToArray());
        if (!revisiting) Guard(() => store.SetNote("studio:last-video", file ?? ""));
    }

    private void EndTheater()
    {
        var current = theater;
        if (current == null) return;
        theater = null;
        if (!revisiting) Guard(() => store.SetProgress(playingFile ?? "theater:sample:rain", current.Position));
        current.Dispose();
    }

    private void ShowGallery(string? openKey = null)
    {
        var items = Photos().ToList();
        items.AddRange(SampleItems());
        var gallery = new SceneGalleryView(items, openKey, store.IsFavorite, store.ToggleFavorite)
        {
            ReadNote = key => store.GetNote("image:" + key),
            SaveNote = (key, text) => store.SetNote("image:" + key, text),
            ReadTags = store.GetTags,
            ApplyTags = store.AddTags,
            UndoTags = store.UndoTags,
            SourceError = sourceWarning
        };
        gallery.ItemOpened += key =>
        {
            galleryKey = key;
            Guard(() => store.SetNote("studio:last-image", key));
        };
        gallery.PathsRequested += () => ShowPaths(false);
        gallery.ExitRequested += ShowHome;
        gallery.ReturnToSource += item =>
        {
            var still = store.Stills.LastOrDefault(s => s.File == item.Key);
            if (still != null) OpenTheater(still.Source, still.At, still.File);
            else if (item.Chapter != null) reading.GoToIllustration(item.Chapter);
            else if (item.At != null) OpenTheater(null, item.At.Value, item.Key);
        };
        Switch(Place.Gallery, gallery);
    }

    private void ShowReader(string? file = null) => Switch(Place.Reader, reading.OpenReader(file));
    private void ShowMusic(string? file = null) => Switch(Place.Music, reading.OpenMusic(file));
    private void ShowSeries()
    {
        var view = new SeriesView(store.Paths.Anime, store.Paths.Novel, store.Paths.Music, store.Paths.Records, series);
        view.PathsRequested += () => ShowPaths(false);
        view.OpenVideoRequested += file => OpenTheater(file);
        Switch(Place.Series, view);
    }

    private void ShowPaths(bool output)
    {
        if (place != Place.Paths)
        {
            beforePaths = place;
            if (theater != null) settingsPosition = theater.Position;
        }
        var view = new PathsView(store);
        if (output && pending is { } capture)
        {
            string title = capture.Chapter?.Split(" | ")[0] ?? (capture.Video == null ? "雨停之前" : Path.GetFileNameWithoutExtension(capture.Video));
            string stamp = capture.Chapter == null ? Clock(capture.At) : "小说彩页";
            view.ShowCapture(capture.Image, title, stamp, capture.Chapter != null);
        }
        else if (output)
        {
            view.ShowStorageTab();
        }
        view.ExitRequested += ReturnFromPaths;
        view.Applied += async () =>
        {
            await RefreshSourcesAsync();
            if (place != Place.Paths || !ReferenceEquals(view, Stage.Content)) return;
            ReturnFromPaths();
            if (pending != null) SaveCapture();
            else Notify("目录设置已应用");
        };
        Switch(Place.Paths, view);
    }

    private void ReturnFromPaths()
    {
        switch (beforePaths)
        {
            case Place.Theater: OpenTheater(playingFile, settingsPosition, returnStill); break;
            case Place.Gallery: ShowGallery(galleryKey); break;
            case Place.Reader: ShowReader(); break;
            case Place.Music: ShowMusic(); break;
            case Place.Series: ShowSeries(); break;
            case Place.Anime: ShowAnime(); break;
            default: ShowHome(); break;
        }
        if (pending != null) Notify("这一帧仍在本次会话中", "保存这一帧", SaveCapture);
    }

    private void BeginSave(Capture capture)
    {
        pending = capture;
        SaveCapture();
    }

    private void SaveCapture()
    {
        var current = pending;
        if (current == null) return;
        bool illustration = current.Chapter != null;
        string? output = illustration ? store.Paths.Pages : store.Paths.Stills;
        if (output == null)
        {
            theater?.PausePlayback();
            Notify(illustration ? "彩页已暂存，请选择彩页保存位置。" : "这一帧已暂存，请选择留影保存位置。", "选择文件夹", () => ShowPaths(true));
            return;
        }
        try
        {
            string key;
            if (illustration)
            {
                string file = store.SaveIllustration(current.Image, current.Chapter!);
                key = "page:" + file;
                chapterLabels[file] = current.Chapter!;
                pages.Insert(0, file);
            }
            else
            {
                var still = store.SaveStill(current.Image, current.Video, current.At);
                key = still.File;
                if (theater != null && playingFile == current.Video) theater.AddMark(still.At, current.Image);
            }
            pending = null;
            Notify("已收入画集",  "查看作品", () => ShowGallery(key));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Notify("未能保存，画面仍保留。" + ex.Message, "重试保存", SaveCapture);
        }
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Notify(ex.Message); }
    }

    private void Notify(string message, string? button = null, Action? command = null)
    {
        noticeTimer.Stop();
        NoticeText.Text = message;
        NoticeAction.Content = button;
        noticeCommand = command;
        NoticeAction.Visibility = command == null ? Visibility.Collapsed : Visibility.Visible;
        Notice.Visibility = Visibility.Visible;
        if (command == null) noticeTimer.Start();
    }

    private void HideNotice()
    {
        noticeTimer.Stop();
        Notice.Visibility = Visibility.Collapsed;
        noticeCommand = null;
    }

    private static string Clock(TimeSpan t) => $"{(int)t.TotalMinutes:00}:{t.Seconds:00}";
    private void HomeClick(object sender, RoutedEventArgs e) => ShowHome();
    private void AnimeClick(object sender, RoutedEventArgs e) => ShowAnime();
    private void ReaderClick(object sender, RoutedEventArgs e) => ShowReader();
    private void MusicClick(object sender, RoutedEventArgs e) => ShowMusic();
    private void GalleryClick(object sender, RoutedEventArgs e) => ShowGallery();
    private void PathsClick(object sender, RoutedEventArgs e) => ShowPaths(false);
    private void NoticeClick(object sender, RoutedEventArgs e) => noticeCommand?.Invoke();
    private void SearchClick(object sender, RoutedEventArgs e) => OpenSearch();
    private void MinClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaxClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void DragBar(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource != NavigationBar) return;
        if (e.ClickCount == 2) MaxClick(sender, e);
        else DragMove();
    }

    private void ToggleFull()
    {
        if (!focusMode) oldState = WindowState;
        focusMode = !focusMode;
        NavigationBar.Visibility = focusMode ? Visibility.Collapsed : Visibility.Visible;
        WindowState = focusMode ? WindowState.Maximized : oldState;
    }

    private void ShellKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchLayer.IsVisible) CloseSearch();
        else if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) OpenSearch();
        else if (e.Key == Key.F11 || (focusMode && e.Key == Key.Escape)) ToggleFull();
        else if (e.Key == Key.F5) _ = RefreshSourcesAsync();
        else return;
        e.Handled = true;
    }
}
