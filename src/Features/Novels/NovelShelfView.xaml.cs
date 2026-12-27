using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using PrismShelf.Core.Storage;

namespace PrismShelf.Features.Novels;

/// <summary>轻小说书架视图与宿主窗口之间的解耦回调契约（避免依赖 <c>PrismShelf.Atelier</c>）。</summary>
internal sealed record NovelShelfCallbacks(
    Func<string> GetManagedDirectory,
    Func<string> GetExternalDirectory,
    Func<string> GetCacheDirectory,
    Func<string, bool> SelectExternalDirectory,
    Func<NovelShelfEntry, NovelReadingPosition> GetPosition,
    Func<NovelShelfEntry, bool> HasProgress,
    Func<NovelShelfEntry, DateTimeOffset> GetLastRead,
    Func<NovelShelfEntry, bool> IsFavorite,
    Func<NovelShelfEntry, string> GetFavoriteGroup,
    Func<NovelShelfEntry, bool, string, bool> SetFavorite,
    Action<NovelShelfEntry> OpenNovel,
    Action<string, bool, int, bool> UpdateHeaderState,
    Func<string> GetSearchQuery,
    Action ClearSearch,
    Action<bool> FocusHeaderTab,
    Action<bool> SetImportButtonActive,
    Action<object> RequestWallpaperMenu);

/// <summary>独立轻小说书架控件，承载窗景横幅、最近阅读手风琴、虚拟化精装墙/书脊表、珍藏分组与 EPUB 导入。</summary>
public partial class NovelShelfView : UserControl
{
    private static readonly HashSet<string> EpubWatchExtensions = new(StringComparer.OrdinalIgnoreCase) { ".epub" };

    private readonly DispatcherTimer progressTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private readonly DispatcherTimer searchDebounce = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DirectoryWatchService managedWatcher = new();
    private readonly DirectoryWatchService externalWatcher = new();

    private NovelShelfCallbacks? host;
    private CancellationTokenSource? scanWork;
    private CancellationTokenSource? fetchWork;
    private bool loadedOnce;
    private bool scanning;
    private bool showingFavorites;
    private bool tableView;
    private string activeFavGroup = "全部珍藏";
    private NovelShelfEntry? editingNovel;
    private Button? favoriteReturnButton;
    private IReadOnlyList<NovelShelfEntry> entries = [];
    private IReadOnlyList<NovelShelfEntry> currentCards = [];

    public NovelShelfView()
    {
        InitializeComponent();
        NovelRecentBooks.OpenRequested += entry => host?.OpenNovel(entry);
        progressTimer.Tick += (_, _) =>
        {
            progressTimer.Stop();
            NovelProgressCapsule.Visibility = Visibility.Collapsed;
        };
        searchDebounce.Tick += (_, _) =>
        {
            searchDebounce.Stop();
            ApplyFilter();
            ScrollActiveToTop();
        };
    }

    /// <summary>窗景横幅壁纸图像控件。</summary>
    public Image WallpaperImage => NovelWallpaperImage;

    /// <summary>珍藏分组模态弹层当前是否打开。</summary>
    public bool IsGroupOverlayOpen => NovelGroupOverlay.Visibility == Visibility.Visible;

    /// <summary>内联导入栏当前是否展开。</summary>
    public bool IsImportBarOpen => NovelImportBar.Visibility == Visibility.Visible;

    /// <summary>注入宿主存储与导航回调。</summary>
    internal void Configure(NovelShelfCallbacks callbacks) => host = callbacks;

    /// <summary>更新窗景横幅壁纸与标签。</summary>
    public void SetWallpaper(ImageSource image, string label)
    {
        NovelWallpaperImage.Source = image;
        NovelBannerWallpaperName.Text = label;
    }

    /// <summary>清空壁纸图像引用以释放纹理内存。</summary>
    public void ClearWallpaper() => NovelWallpaperImage.Source = null;

    /// <summary>进入轻小说路由时按需首次扫描或刷新筛选。</summary>
    public void OnRouteShown(bool isReading)
    {
        if (!loadedOnce)
        {
            loadedOnce = true;
            _ = LoadShelfAsync();
        }
        else if (!isReading)
        {
            ApplyFilter();
        }
    }

    /// <summary>切换「书海 / 珍藏」标签页。</summary>
    public void SetShowingFavorites(bool favorites)
    {
        showingFavorites = favorites;
        CloseGroupEditor();
        ScrollActiveToTop();
    }

    /// <summary>处理顶部搜索框变化（150ms 防抖；清空立即刷新）。</summary>
    public void NotifySearchChanged(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            searchDebounce.Stop();
            ApplyFilter();
            ScrollActiveToTop();
            return;
        }
        searchDebounce.Stop();
        searchDebounce.Start();
    }

    /// <summary>切换内联导入工具栏展开状态。</summary>
    public void ToggleImportTools() => SetImportTools(NovelImportBar.Visibility != Visibility.Visible);

    /// <summary>关闭内联导入栏并返回是否消费了操作。</summary>
    public bool CloseImportBarIfOpen()
    {
        if (NovelImportBar.Visibility != Visibility.Visible) return false;
        SetImportTools(false);
        return true;
    }

    /// <summary>关闭珍藏分组编辑模态框。</summary>
    public void CloseGroupEditor()
    {
        if (editingNovel is null) return;
        editingNovel = null;
        NovelGroupOverlay.Visibility = Visibility.Collapsed;
        favoriteReturnButton?.Focus();
        favoriteReturnButton = null;
    }

    /// <summary>释放后台扫描、导入与防抖定时器。</summary>
    public void Shutdown()
    {
        fetchWork?.Cancel();
        scanWork?.Cancel();
        managedWatcher.Dispose();
        externalWatcher.Dispose();
        searchDebounce.Stop();
        progressTimer.Stop();
    }

    /// <summary>重新按当前过滤与阅读进度刷新书架展示。</summary>
    public void ApplyFilter()
    {
        if (scanning || host is null) return;
        string query = host.GetSearchQuery().Trim();
        var allFavs = entries.Where(entry => host.IsFavorite(entry)).Select(Decorate).ToList();
        var scope = showingFavorites ? entries.Where(entry => host.IsFavorite(entry)).ToList() : entries;
        var matched = scope.Where(entry => entry.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            entry.Meta.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Select(Decorate).ToList();
        var cards = matched.Select((entry, i) => entry with { IndexLabel = (i + 1).ToString("00") }).ToList();

        int readingTotal = entries.Count(entry => host.HasProgress(entry));
        NovelBannerTitle.Text = showingFavorites ? "我的珍藏档案" : "轻小说档案库";
        NovelBannerBadgeText.Text = showingFavorites ? "COLLECTIONS" : "LOCAL SHELF";
        NovelBannerBadge.Background = Frozen(showingFavorites ? Color.FromArgb(0xD9, 0xD1, 0x49, 0x6B) : Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
        NovelBannerBadgeText.Foreground = Brushes.White;
        NovelBannerStats.Text = $"馆藏 {entries.Count} 册　·　正在追读 {readingTotal} 本　·　我的珍藏 {allFavs.Count} 本";

        bool showRecent = !showingFavorites && query.Length == 0 && entries.Count > 0;
        NovelRecentSection.Visibility = showRecent ? Visibility.Visible : Visibility.Collapsed;
        if (showRecent)
        {
            var recent = cards.Where(entry => host.HasProgress(entry))
                .OrderByDescending(entry => host.GetLastRead(entry)).Take(12)
                .Select((entry, i) => entry with { IndexLabel = (i + 1).ToString("00") }).ToList();
            if (recent.Count > 0 && host.GetLastRead(recent[0]) != default)
            {
                recent[0] = recent[0] with { RecentBadge = "上次阅读" };
            }
            NovelRecentCountText.Text = recent.Count.ToString();
            NovelRecentBooks.ShowBooks(recent);
            NovelRecentBooks.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NovelNoHistory.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        NovelAllCountText.Text = $"{cards.Count} 本";
        currentCards = showingFavorites ? [] : cards;
        NovelAllSection.Visibility = !showingFavorites && cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyViewMode();

        NovelFavoriteSection.Visibility = showingFavorites ? Visibility.Visible : Visibility.Collapsed;
        if (showingFavorites)
        {
            UpdateFavFilterChips(allFavs);
            var favFiltered = activeFavGroup == "全部珍藏"
                ? cards
                : cards.Where(entry => (entry.Group.Length > 0 ? entry.Group : "未分组") == activeFavGroup).ToList();
            NovelFavoriteWall.ItemsSource = favFiltered.GroupBy(entry => entry.Group, StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(group => group.Key.Length == 0).ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(group => new { Title = group.Key.Length > 0 ? group.Key : "未分组", Books = group.ToList() }).ToList();
            NovelFavoriteScroll.Visibility = favFiltered.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            NovelFavoriteWall.ItemsSource = null;
            NovelFavoriteScroll.Visibility = Visibility.Collapsed;
        }

        string summary = query.Length > 0 ? $"找到 {cards.Count} / {scope.Count} 本" :
            showingFavorites ? $"珍藏 {scope.Count} 本" : $"{scope.Count} 本 EPUB · 本地书架";
        host.UpdateHeaderState(summary, query.Length > 0, allFavs.Count, showingFavorites);

        NovelEmpty.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (query.Length > 0)
        {
            NovelEmptyTitle.Text = "没有找到匹配的作品";
            NovelEmptyHint.Text = "试试书名或作者的其他关键词。";
            NovelEmptyAction.Content = "清空搜索";
        }
        else if (showingFavorites)
        {
            NovelEmptyTitle.Text = "珍藏还是空的";
            NovelEmptyHint.Text = "在书海点书卡上的 ☆，就能把喜欢的书放在这里。";
            NovelEmptyAction.Content = "去书海";
        }
        else
        {
            NovelEmptyTitle.Text = "书架还是空的";
            NovelEmptyHint.Text = "导入本地 EPUB、选择书籍目录，或粘贴作品页链接。";
            NovelEmptyAction.Content = "导入第一本书";
        }
    }

    private async Task LoadShelfAsync()
    {
        if (host is null) return;
        scanWork?.Cancel();
        string external = host.GetExternalDirectory();
        string managed = host.GetManagedDirectory();
        try
        {
            Directory.CreateDirectory(managed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            host.UpdateHeaderState("托管书架不可用：" + ex.Message, false, 0, showingFavorites);
            NovelEmpty.Visibility = Visibility.Visible;
            return;
        }

        using var work = new CancellationTokenSource();
        scanWork = work;
        scanning = true;
        NovelEmpty.Visibility = Visibility.Collapsed;
        host.UpdateHeaderState("正在扫描书架…", false, 0, showingFavorites);
        try
        {
            var items = await Task.Run(
                () => NovelShelf.ScanMerged(managed, external, host.GetCacheDirectory(), work.Token),
                work.Token);
            if (!work.IsCancellationRequested)
            {
                scanning = false;
                entries = items;
                ApplyFilter();
                if (external.Length > 0 && !Directory.Exists(external))
                {
                    host.UpdateHeaderState($"{items.Count} 本 EPUB · 本地书架 · 自选目录不可用", false,
                        entries.Count(e => host.IsFavorite(e)), showingFavorites);
                }
                UpdateWatchers(managed, external);
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!work.IsCancellationRequested)
            {
                host.UpdateHeaderState("扫描失败：" + ex.Message, false, 0, showingFavorites);
            }
        }
        finally
        {
            if (ReferenceEquals(scanWork, work))
            {
                scanWork = null;
                scanning = false;
            }
        }
    }

    private void UpdateWatchers(string managed, string external)
    {
        Action onChanged = () => Dispatcher.BeginInvoke(() =>
        {
            if (fetchWork is null && !scanning)
            {
                _ = LoadShelfAsync();
            }
        });
        managedWatcher.Watch(managed, includeSubdirectories: false, EpubWatchExtensions, onChanged, 500);
        externalWatcher.Watch(external, includeSubdirectories: false, EpubWatchExtensions, onChanged, 500);
    }

    private void ApplyViewMode()
    {
        NovelViewCoverBtn.Tag = tableView ? null : "active";
        NovelViewTableBtn.Tag = tableView ? "active" : null;
        bool hasCards = !showingFavorites && NovelAllSection.Visibility == Visibility.Visible;
        NovelShelfList.ItemsSource = hasCards && !tableView ? currentCards : null;
        NovelSpineList.ItemsSource = hasCards && tableView ? currentCards : null;
        NovelShelfList.Visibility = hasCards && !tableView ? Visibility.Visible : Visibility.Collapsed;
        NovelSpineTable.Visibility = hasCards && tableView ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateFavFilterChips(IReadOnlyList<NovelShelfEntry> allFavorites)
    {
        var groups = allFavorites.Select(b => b.Group).Where(g => g.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(g => g, StringComparer.CurrentCultureIgnoreCase).ToList();
        var tabs = new List<string> { "全部珍藏" };
        tabs.AddRange(groups);
        if (allFavorites.Any(b => b.Group.Length == 0)) tabs.Add("未分组");
        if (!tabs.Contains(activeFavGroup, StringComparer.CurrentCultureIgnoreCase)) activeFavGroup = "全部珍藏";

        NovelFavFilterChips.Items.Clear();
        var chipStyle = TryFindResource("SegmentChipButton") as Style;
        foreach (string tab in tabs)
        {
            string captured = tab;
            var btn = new Button
            {
                Content = tab,
                Style = chipStyle,
                Tag = string.Equals(activeFavGroup, tab, StringComparison.CurrentCultureIgnoreCase) ? "active" : null,
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 11.5,
            };
            btn.Click += (_, _) =>
            {
                activeFavGroup = captured;
                ApplyFilter();
            };
            NovelFavFilterChips.Items.Add(btn);
        }
    }

    private NovelShelfEntry Decorate(NovelShelfEntry entry)
    {
        var position = host!.GetPosition(entry);
        bool hasProgress = host.HasProgress(entry);
        int index = Math.Clamp(position.Chapter, 0, Math.Max(0, entry.ChapterCount - 1));
        double fraction = double.IsFinite(position.ScrollFraction) ? Math.Clamp(position.ScrollFraction, 0, 1) : 0;
        return entry with
        {
            StateLabel = hasProgress ? $"继续阅读 · 第 {index + 1} 章" : "开始阅读",
            ReadFraction = hasProgress && entry.ChapterCount > 0 ? (index + fraction) / entry.ChapterCount : 0,
            Favorite = host.IsFavorite(entry),
            Group = host.GetFavoriteGroup(entry),
            OnFavoriteWall = showingFavorites,
        };
    }

    private void ScrollActiveToTop()
    {
        FindScroller(NovelShelfList)?.ScrollToTop();
        FindScroller(NovelSpineList)?.ScrollToTop();
        NovelFavoriteScroll?.ScrollToTop();
    }

    private void SetImportTools(bool show)
    {
        NovelImportBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        host?.SetImportButtonActive(show);
        if (show) NovelAddressBox.Focus();
    }

    private void BannerWallpaperClick(object sender, RoutedEventArgs e) => host?.RequestWallpaperMenu(sender);
    private void BannerImportClick(object sender, RoutedEventArgs e) => ToggleImportTools();

    private void NovelViewModeClick(object sender, RoutedEventArgs e)
    {
        tableView = ReferenceEquals(sender, NovelViewTableBtn);
        ApplyViewMode();
    }

    private void NovelEmptyClick(object sender, RoutedEventArgs e)
    {
        if (host is null) return;
        if (host.GetSearchQuery().Trim().Length > 0) host.ClearSearch();
        else if (showingFavorites) { showingFavorites = false; ApplyFilter(); host.FocusHeaderTab(false); }
        else SetImportTools(true);
    }

    private void NovelFavoriteEditClick(object sender, RoutedEventArgs e)
    {
        if (host is null || sender is not Button { DataContext: NovelShelfEntry entry } button) return;
        editingNovel = entry;
        favoriteReturnButton = button;
        NovelGroupBookTitle.Text = entry.Title;
        NovelGroupInput.Text = host.GetFavoriteGroup(entry);
        NovelGroupOptions.ItemsSource = entries.Where(book => host.IsFavorite(book))
            .Select(book => host.GetFavoriteGroup(book)).Where(group => group.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(group => group, StringComparer.CurrentCultureIgnoreCase).ToList();
        NovelFavoriteRemove.Visibility = entry.Favorite ? Visibility.Visible : Visibility.Collapsed;
        NovelGroupOverlay.Visibility = Visibility.Visible;
        NovelGroupInput.Focus();
        NovelGroupInput.SelectAll();
    }

    private void NovelGroupOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string group }) NovelGroupInput.Text = group;
    }

    private void NovelFavoriteCancelClick(object sender, RoutedEventArgs e) => CloseGroupEditor();
    private void NovelFavoriteSaveClick(object sender, RoutedEventArgs e) => SaveFavorite(true);
    private void NovelFavoriteRemoveClick(object sender, RoutedEventArgs e) => SaveFavorite(false);
    private void NovelGroupBackdropClick(object sender, MouseButtonEventArgs e) { CloseGroupEditor(); e.Handled = true; }

    private void SaveFavorite(bool favorite)
    {
        if (host is null || editingNovel is not { } entry) return;
        string group = NovelGroupInput.Text.Trim();
        bool saved = host.SetFavorite(entry, favorite, group);
        CloseGroupEditor();
        ApplyFilter();
        SetProgress(saved ? (favorite ? $"《{entry.Title}》已收入{(group.Length > 0 ? group : "未分组")}。" : $"《{entry.Title}》已移出珍藏。") :
            "珍藏更改未能写入本地设置。");
        host.FocusHeaderTab(showingFavorites);
    }

    private void NovelGroupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseGroupEditor(); e.Handled = true; }
        else if (e.Key == Key.Enter && NovelGroupInput.IsKeyboardFocused) { SaveFavorite(true); e.Handled = true; }
    }

    private void NovelCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: NovelShelfEntry entry }) host?.OpenNovel(entry);
    }

    private async void NovelRefreshClick(object sender, RoutedEventArgs e) => await LoadShelfAsync();

    private async void NovelFolderClick(object sender, RoutedEventArgs e)
    {
        if (host is null) return;
        var dialog = new OpenFolderDialog { Title = "选择轻小说 EPUB 书架目录" };
        if (Directory.Exists(host.GetExternalDirectory())) dialog.InitialDirectory = host.GetExternalDirectory();
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            bool saved = host.SelectExternalDirectory(dialog.FolderName);
            SetProgress(saved ? "已选择本地书架。" : "目录仅在当前窗口生效，未能写入本地设置。");
            await LoadShelfAsync();
        }
    }

    private void NovelCancelClick(object sender, RoutedEventArgs e) => fetchWork?.Cancel();

    private async void NovelFetchClick(object sender, RoutedEventArgs e)
    {
        if (host is null) return;
        if (!Uri.TryCreate(NovelAddressBox.Text.Trim(), UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            SetProgress("请输入轻之国度书籍页或完整 EPUB 下载地址。");
            return;
        }
        if (!NativeNovelImport.CanRead(uri))
        {
            SetProgress("轻之国度请使用单本书籍页（/book/…）或公开 EPUB 直链。试读、轻币和第三方网盘不会入库。");
            return;
        }
        await RunImportAsync(async (progress, token) =>
            (await NativeNovelImport.FetchAsync(uri, host.GetManagedDirectory(), progress, token)).Title);
    }

    private async void NovelFileClick(object sender, RoutedEventArgs e)
    {
        if (host is null) return;
        var dialog = new OpenFileDialog { Title = "导入本地 EPUB", Filter = "EPUB 电子书 (*.epub)|*.epub" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            await RunImportAsync(async (_, token) =>
                (await NativeNovelImport.CopyAsync(dialog.FileName, host.GetManagedDirectory(), token)).Title);
        }
    }

    private async Task RunImportAsync(Func<IProgress<string>, CancellationToken, Task<string>> import)
    {
        if (fetchWork is not null || host is null) return;
        using var work = new CancellationTokenSource();
        fetchWork = work;
        var progress = new Progress<string>(line =>
        {
            if (ReferenceEquals(fetchWork, work) && !work.IsCancellationRequested) SetProgress(line, busy: true);
        });
        SetBusy(true);
        try
        {
            string title = await import(progress, work.Token);
            host.ClearSearch();
            await LoadShelfAsync();
            SetProgress($"已收入书架：{title}");
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { SetProgress("已取消导入。"); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { SetProgress("导入失败：" + ex.Message); }
        finally { fetchWork = null; SetBusy(false); }
    }

    private void SetBusy(bool busy)
    {
        NovelFetchBtn.IsEnabled = !busy;
        NovelFolderBtn.IsEnabled = !busy;
        NovelFileBtn.IsEnabled = !busy;
        NovelAddressBox.IsEnabled = !busy;
        if (busy) SetProgress("正在检查 EPUB 来源…", busy: true);
        else { NovelProgressBar.IsIndeterminate = false; NovelProgressBar.Visibility = Visibility.Collapsed; NovelCancelBtn.Visibility = Visibility.Collapsed; }
    }

    private void SetProgress(string text, bool busy = false)
    {
        progressTimer.Stop();
        NovelProgressText.Text = text;
        bool show = !string.IsNullOrWhiteSpace(text);
        NovelProgressCapsule.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NovelProgressBar.IsIndeterminate = busy;
        NovelProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        NovelCancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (show && !busy) progressTimer.Start();
    }

    private static ScrollViewer? FindScroller(DependencyObject parent)
    {
        if (parent is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            if (FindScroller(VisualTreeHelper.GetChild(parent, i)) is { } found) return found;
        }
        return null;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
