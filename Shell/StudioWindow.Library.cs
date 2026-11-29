using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PrismShelf.Features.Home;
using PrismShelf.Features.SceneGallery;
using PrismShelf.Features.Theater;
using PrismShelf.Storage;

namespace PrismShelf.Shell;

public partial class StudioWindow
{
    private sealed record SearchEntry(string Kind, string Title, Action Open, string? Preview = null)
    {
        public string Initial => Kind[..1];
        public string Label => Kind + "　" + Title;
    }
    private sealed record ScanResult(List<SceneItem> Images, List<string> Videos, List<string> Books, List<string> Audio, List<string> Pages, string? Warning);
    private readonly Dictionary<string, string?> chapterLabels = new(StringComparer.OrdinalIgnoreCase);
    private List<SceneItem> images = [];
    private List<string> videos = [], novelFiles = [], musicFiles = [], pages = [];
    private CancellationTokenSource? scan;
    private string? sourceWarning;
    private IInputElement? searchOrigin;

    private static IEnumerable<SceneItem> SampleItems()
    {
        string[] captions = ["坡城雨后", "屋檐下", "雨声尽头"];
        return Enumerable.Range(1, 3).Select(i => new SceneItem($"sample:{i}", captions[i - 1], StudioHome.Frame(i), "雨停之前 · 原创分镜", TimeSpan.FromSeconds((i - 1) * 6)));
    }

    private IEnumerable<SceneItem> Photos()
    {
        var stills = store.Stills.Select(s => new SceneItem(s.File, s.Source == null ? "雨停之前 · 留影" : Path.GetFileNameWithoutExtension(s.Source), s.File, s.Source == null ? "雨停之前 · 原创分镜" : Path.GetFileNameWithoutExtension(s.Source), s.At));
        var illustrations = pages.Distinct(StringComparer.OrdinalIgnoreCase).Select(file =>
        {
            string? label = chapterLabels.GetValueOrDefault(file);
            string title = label?.Split(" | ")[0] ?? Path.GetFileNameWithoutExtension(file);
            return new SceneItem("page:" + file, title, file, null, null) { Chapter = label };
        });
        return stills.Concat(illustrations).Concat(images);
    }

    private async Task RefreshSourcesAsync()
    {
        scan?.Cancel();
        using var active = new CancellationTokenSource();
        scan = active;
        var paths = store.Paths;
        reading.NovelRoot = paths.Novel;
        reading.MusicRoot = paths.Music;
        var token = active.Token;
        try
        {
            var result = await Task.Run(() =>
            {
                List<string> warnings = [];
                List<SceneItem> loaded = [];
                void LoadGallery(string? root, bool index)
                {
                    if (root == null) return;
                    try
                    {
                        var catalog = Library.Load(root, index, token);
                        loaded.AddRange(catalog.Photos.Select(p => new SceneItem(p.Id, p.Title, p.FilePath, null, null)));
                        if (catalog.Missing != 0) warnings.Add($"有 {catalog.Missing} 张图片暂时不可用");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
                    {
                        warnings.Add("图片来源暂不可用：" + ex.Message);
                    }
                }
                List<string> Files(string? root, params string[] extensions)
                {
                    if (root == null) return [];
                    List<string> result = [];
                    try
                    {
                        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
                        var formats = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
                        foreach (var path in Directory.EnumerateFiles(root, "*", options))
                        {
                            token.ThrowIfCancellationRequested();
                            if (formats.Contains(Path.GetExtension(path))) result.Add(path);
                        }
                        result.Sort(StringComparer.CurrentCultureIgnoreCase);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { warnings.Add("来源暂不可用：" + root); }
                    return result;
                }
                LoadGallery(paths.Gallery, false);
                LoadGallery(paths.Index == null ? null : Path.GetDirectoryName(paths.Index), true);
                return new ScanResult(loaded, Files(paths.Anime, ".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v"), Files(paths.Novel, ".epub"), Files(paths.Music, ".mp3", ".flac", ".wav", ".m4a", ".ogg", ".wma", ".aac"), Files(paths.Pages, ".png"), warnings.Count == 0 ? null : string.Join("　", warnings));
            }, token);
            if (token.IsCancellationRequested) return;
            images = result.Images;
            videos = result.Videos;
            novelFiles = result.Books;
            musicFiles = result.Audio;
            var labels = await Task.Run(() => result.Pages.ToDictionary(file => file, file => store.GetIllustrationChapter(file), StringComparer.OrdinalIgnoreCase), token);
            if (token.IsCancellationRequested) return;
            chapterLabels.Clear();
            foreach (var entry in labels) chapterLabels[entry.Key] = entry.Value;
            pages = result.Pages;
            sourceWarning = result.Warning;
            if (place == Place.Home) ShowHome();
            else if (place == Place.Anime) ShowAnime();
            else if (place == Place.Gallery) ShowGallery(galleryKey);
        }
        catch (OperationCanceledException) { }
        finally { if (ReferenceEquals(scan, active)) scan = null; }
    }

    private async Task RestoreMarksAsync(TheaterView player, IEnumerable<StudioStill> marks)
    {
        foreach (var mark in marks)
        {
            if (theater != player) return;
            try
            {
                var frame = await SceneImages.ReadAsync(mark.File, 160, CancellationToken.None);
                if (theater != player) return;
                player.AddMark(mark.At, frame);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
            {
                // 离线或损坏的小图仍保留可打开的时间标记。
            }
        }
    }

    private void ShowAnime()
    {
        EndTheater();
        var shelf = new AnimeShelfView(videos, file => store.GetProgress(file ?? "theater:sample:rain"), store.Paths.Anime, store.GetNote("studio:last-video"));
        shelf.VideoRequested += file => OpenTheater(file);
        shelf.SampleShotRequested += at => OpenTheater(null, at);
        shelf.PathsRequested += () => ShowPaths(false);
        shelf.SeriesRequested += ShowSeries;
        Switch(Place.Anime, shelf);
    }

    private IEnumerable<SearchEntry> IndexEntries()
    {
        yield return new SearchEntry("番剧", "雨停之前 · 原创分镜样片", () => OpenTheater(null), StudioHome.Frame(1));
        yield return new SearchEntry("文库", "雨棚下 · 原创试读", () => reading.GoToIllustration("雨棚下 | [原创试读] | 1"), StudioHome.Frame(3));
        yield return new SearchEntry("关联", "作品与版本", ShowSeries);
        yield return new SearchEntry("设置", "路径与存储", () => ShowPaths(false));
        foreach (string file in videos)
        {
            yield return new SearchEntry("番剧", Path.GetFileNameWithoutExtension(file), () => OpenTheater(file));
        }
        foreach (string file in novelFiles)
        {
            yield return new SearchEntry("文库", Path.GetFileNameWithoutExtension(file), () => ShowReader(file));
        }
        foreach (string file in musicFiles)
        {
            yield return new SearchEntry("原声", Path.GetFileNameWithoutExtension(file), () => ShowMusic(file));
        }
        foreach (var item in Photos().Concat(SampleItems()))
        {
            string title = item.At is { } time ? $"{item.Title}　{Clock(time)}" : item.Title;
            yield return new SearchEntry("画集", title, () => ShowGallery(item.Key), item.ImageUri);
        }
    }
    private void OpenSearch()
    {
        if (SearchLayer.IsVisible) return;
        searchOrigin = Keyboard.FocusedElement;
        SearchLayer.Visibility = Visibility.Visible;
        SearchBox.Text = "";
        FillSearch();
        SearchBox.Focus();
    }

    private void CloseSearch()
    {
        if (!SearchLayer.IsVisible) return;
        SearchLayer.Visibility = Visibility.Collapsed;
        if (searchOrigin is UIElement { IsVisible: true } origin) origin.Focus();
        searchOrigin = null;
    }

    private void FillSearch()
    {
        var query = SearchBox.Text.Trim();
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        SearchList.ItemsSource = IndexEntries().Where(a => tokens.All(word => a.Label.Contains(word, StringComparison.CurrentCultureIgnoreCase))).Take(80).ToArray();
        SearchList.SelectedIndex = SearchList.Items.Count == 0 ? -1 : 0;
        NoSearchHits.Visibility = SearchList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetHelpText(SearchBox, SearchList.Items.Count == 0 ? "没有匹配的作品" : $"找到 {SearchList.Items.Count} 项");
    }

    private void QueryChanged(object sender, TextChangedEventArgs e) { if (SearchList != null) FillSearch(); }
    private void DismissSearch(object sender, RoutedEventArgs e) => CloseSearch();
    private void SearchHit(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(SearchList, source) is ListBoxItem { DataContext: SearchEntry result })
        {
            result.Open();
        }
    }
    private void SearchKeys(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && SearchList.SelectedItem is SearchEntry result) result.Open();
        else if (e.Key == Key.Down) SearchList.SelectedIndex = Math.Min(SearchList.Items.Count - 1, SearchList.SelectedIndex + 1);
        else if (e.Key == Key.Up && SearchList.Items.Count > 0) SearchList.SelectedIndex = Math.Max(0, SearchList.SelectedIndex - 1);
        else return;
        if (SearchList.SelectedItem != null) SearchList.ScrollIntoView(SearchList.SelectedItem);
        e.Handled = true;
    }

    private void SearchBackdrop(object sender, MouseButtonEventArgs e) { if (e.OriginalSource == SearchLayer) CloseSearch(); }
}
