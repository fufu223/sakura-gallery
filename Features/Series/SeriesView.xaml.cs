using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace PrismShelf.Features.Series;

/// <summary>以实际扫描到的媒体为来源，手动确认、忽略或撤销跨媒介关联。</summary>
public sealed partial class SeriesView : UserControl
{
    private static readonly StringComparer paths = StringComparer.OrdinalIgnoreCase;
    private readonly string? animeRoot;
    private readonly string? novelRoot;
    private readonly string? musicRoot;
    private readonly SeriesSession session;
    private readonly SeriesLedger ledger;
    private CatalogResult catalog = new([], [], []);
    private Dictionary<string, MediaItem> targetsByPath = new(paths);
    private CancellationTokenSource? scan;
    private bool initialized;
    private bool changingLists;
    private bool readOnce;

    /// <summary>请求宿主打开媒体及 Records 路径设置。</summary>
    public event Action? PathsRequested;

    /// <summary>请求宿主打开已绑定且仍可访问的视频绝对路径；系列交付其文件名排序首集。</summary>
    public event Action<string>? OpenVideoRequested;

    /// <summary>使用默认进程会话构造系列页。空路径对应未设置的库。</summary>
    public SeriesView(string? animeRoot, string? novelRoot, string? musicRoot, string? recordsRoot)
        : this(animeRoot, novelRoot, musicRoot, recordsRoot, SeriesSession.Default)
    {
    }

    /// <summary>使用宿主持有的会话构造系列页。相同会话与相同 Records 目录共享草稿和撤销状态。</summary>
    /// <remarks>从 UI 线程创建；加载页面开始读取，离开页面取消扫描。Records 为空时所有编辑仅在会话内保留。</remarks>
    public SeriesView(string? animeRoot, string? novelRoot, string? musicRoot, string? recordsRoot, SeriesSession session)
    {
        this.session = session ?? throw new ArgumentNullException(nameof(session));
        this.animeRoot = animeRoot;
        this.novelRoot = novelRoot;
        this.musicRoot = musicRoot;
        ledger = session.GetLedger(recordsRoot);
        InitializeComponent();
        DepthBox.SelectedIndex = (int)session.Depth;
        Shelves.SizeChanged += (_, _) => ArrangeStage();
        initialized = true;
        FillSources();
        UpdateStore();
    }

    private sealed record TargetRow(MediaItem Item, int Rank, string Label)
    {
        public string Title => Item.Title;
        public string Path => Item.Path;
        public string EditionTitle
        {
            get
            {
                if (Item.Year is not { } year) return Title;
                var name = Title.TrimEnd(' ', ')', '）', ']', '】');
                if (name.EndsWith(year, StringComparison.Ordinal))
                {
                    var work = name[..^year.Length].TrimEnd(' ', '.', '-', '_', '·', '(', '（', '[', '【');
                    return work.Length == 0 ? $"{year} 版" : $"{work} · {year} 版";
                }
                return Title.Contains(year, StringComparison.Ordinal) ? Title : $"{Title} · {year} 版";
            }
        }
        public string DirectoryLabel => "目录　" + (Item.Kind == MediaKind.Series ? new DirectoryInfo(Path).Name : new FileInfo(Path).Directory?.Name);
        public string AccessibleName => $"{EditionTitle}，来源：番剧，{Item.TypeLabel}，{Label}";
    }

    private void ArrangeStage()
    {
        double width = Shelves.ActualWidth;
        if (width <= 0) return;
        bool stacked = width < 590;
        bool separateActions = width >= 860;
        SourceColumn.Width = new GridLength(stacked ? 0 : Math.Clamp(width * 0.19, 145, 216));
        ActionColumn.Width = new GridLength(separateActions ? Math.Clamp(width * 0.17, 154, 220) : 0);
        Grid.SetColumn(OriginPanel, stacked ? 1 : 0);
        Grid.SetRow(CandidatesPanel, stacked ? 1 : 0);
        Grid.SetRow(Actions, separateActions ? 0 : stacked ? 2 : 1);
        Grid.SetColumn(Actions, separateActions ? 2 : 1);
        double available = width - SourceColumn.Width.Value - ActionColumn.Width.Value - 32;
        double cardWidth = Math.Clamp((available - 61) / 2, Math.Min(140, Math.Max(60, available - 28)), 330);
        TargetList.Tag = cardWidth;
        Resources["EditionCoverHeight"] = Math.Clamp(cardWidth * 0.61, 92, 208);
        Actions.MaxWidth = separateActions ? double.PositiveInfinity : 380;
        Actions.HorizontalAlignment = separateActions ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
        Actions.MinWidth = separateActions ? 0 : Math.Clamp(available - 20, 0, 230);
    }

    private MediaItem? Source => SourceList.SelectedItem as MediaItem;
    private TargetRow? Target => TargetList.SelectedItem as TargetRow;

    private async void OnLoaded(object sender, RoutedEventArgs e) => await ScanAsync();
    private void OnUnloaded(object sender, RoutedEventArgs e) => scan?.Cancel();
    private void RequestPaths(object sender, RoutedEventArgs e) => PathsRequested?.Invoke();
    private async void RefreshClick(object sender, RoutedEventArgs e) => await ScanAsync();
    private void CancelClick(object sender, RoutedEventArgs e) => scan?.Cancel();

    private async void DepthChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || DepthBox.SelectedIndex < 0) return;
        session.Depth = (ScanDepth)DepthBox.SelectedIndex;
        if (IsLoaded) await ScanAsync();
    }

    private async Task ScanAsync()
    {
        scan?.Cancel();
        using var current = new CancellationTokenSource();
        scan = current;
        var token = current.Token;
        var depth = session.Depth;
        ScanNotice.Text = "正在读取所选目录…";
        CancelButton.Visibility = Visibility.Visible;
        try
        {
            var files = Task.Run(() => SeriesCatalog.Scan(animeRoot, novelRoot, musicRoot, depth, token), token);
            await Task.WhenAll(files, ledger.LoadAsync()).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            catalog = await files;
            targetsByPath = new(paths);
            foreach (var item in catalog.Targets) targetsByPath.TryAdd(item.Path, item);
            readOnce = true;
            FillSources();
            var notice = $"已找到 {catalog.Sources.Count} 个来源、{catalog.Targets.Count} 个目标";
            ScanNotice.Text = catalog.Warnings.Count == 0 ? notice : notice + "。" + string.Join("；", catalog.Warnings);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (scan == current) ScanNotice.Text = readOnce ? "读取已取消，保留上一次结果。" : "读取已取消，可重新读取目录。";
        }
        finally
        {
            // 已开始的新扫描独占加载提示，旧任务既不清空它也不更新列表。
            if (scan == current)
            {
                scan = null;
                CancelButton.Visibility = Visibility.Collapsed;
                UpdateStore();
            }
        }
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initialized && !changingLists) FillSources();
    }

    private void FillSources()
    {
        string? sourcePath = ledger.LastSource;
        var visible = SourceFilter.SelectedIndex switch
        {
            1 => catalog.Sources.Where(i => i.Kind == MediaKind.Novel).ToList(),
            2 => catalog.Sources.Where(i => i.Kind == MediaKind.Music).ToList(),
            _ => catalog.Sources
        };
        changingLists = true;
        SourceList.ItemsSource = visible;
        SourceList.SelectedItem = visible.FirstOrDefault(i => paths.Equals(i.Path, sourcePath)) ?? visible.FirstOrDefault();
        if (Source is { } selected && !paths.Equals(selected.Path, ledger.LastSource))
        {
            ledger.LastSource = selected.Path;
            ledger.LastTarget = null;
        }
        changingLists = false;
        SourceEmpty.Text = string.IsNullOrWhiteSpace(novelRoot) && string.IsNullOrWhiteSpace(musicRoot)
            ? "在目录设置中选择小说目录或原声目录。" : "当前范围内没有可选文件，可更改读取范围、类型或目录。";
        SourceEmpty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        FillTargets(ledger.LastTarget);
    }

    private void SourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || changingLists) return;
        ledger.LastSource = Source?.Path;
        ledger.LastTarget = null;
        changingLists = true;
        ShowIgnored.IsChecked = false;
        changingLists = false;
        FillTargets(null);
    }

    private void IgnoredFilterChanged(object sender, RoutedEventArgs e)
    {
        if (initialized && !changingLists) FillTargets(Target?.Path);
    }

    private void FillTargets(string? selectedPath)
    {
        var rows = new List<TargetRow>();
        var source = Source;
        var entry = source is null ? null : ledger.ForSource(source.Path);
        var ignored = new HashSet<string>(entry?.Ignored ?? [], paths);
        ShowIgnored.Visibility = ignored.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (source is not null)
        {
            foreach (var target in catalog.Targets)
            {
                if (paths.Equals(entry?.Target, target.Path)) rows.Add(new(target, 10, "已绑定"));
                else if (ignored.Contains(target.Path))
                {
                    if (ShowIgnored.IsChecked == true) rows.Add(new(target, -1, "已忽略"));
                }
                else
                {
                    var (score, reason) = SeriesCatalog.Match(source, target);
                    rows.Add(new(target, score, reason is null ? "手动选择" : $"候选 · {reason}"));
                }
            }
        }
        var sorted = rows.OrderByDescending(r => r.Rank).ToList();
        changingLists = true;
        TargetList.ItemsSource = sorted;
        TargetList.SelectedItem = sorted.FirstOrDefault(t => paths.Equals(t.Path, selectedPath));
        changingLists = false;
        TargetEmpty.Text = source is null ? "先在左侧选择一本小说或一首原声。"
            : string.IsNullOrWhiteSpace(animeRoot) ? "在目录设置中选择番剧目录，即可查找关联目标。"
            : ignored.Count > 0 && catalog.Targets.Count > 0 ? "可切换“显示已忽略”重新查看候选。"
            : "当前范围内没有视频，可更改读取范围或番剧目录。";
        TargetEmpty.Visibility = sorted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateDetail();
    }

    private void TargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!initialized || changingLists) return;
        ledger.LastTarget = Target?.Path;
        UpdateDetail();
    }

    private void UpdateDetail()
    {
        var source = Source;
        var target = Target;
        var entry = source is null ? null : ledger.ForSource(source.Path);
        string? bound = entry?.Target;
        bool boundVisible = bound is not null && targetsByPath.ContainsKey(bound);
        bool same = bound is not null && paths.Equals(bound, target?.Path);
        bool ignored = target is not null && entry?.Ignored.Contains(target.Path, paths) == true;
        OriginCover.CoverPath = source?.CoverPath;
        OriginTitle.Text = source is null ? "选择小说或原声" : $"为《{source.Title}》选择作品";
        SourceCaption.Text = source is null ? "" : $"来源：{source.ShelfLabel} · {source.Caption}";
        SourceGlyph.Text = source?.Kind == MediaKind.Music ? "\uE189" : "\uE736";
        SourcePath.Text = source?.Path ?? "";
        TargetPath.Text = target?.Path ?? "";
        BoundText.Text = source is null ? "选择来源后可查看绑定"
            : bound is null ? "尚未绑定番剧" : $"已绑定　{Path.GetFileName(bound)}";
        BoundPath.Text = boundVisible || bound is null ? bound : bound + "　（当前读取范围未找到目标）";
        BoundPath.Visibility = bound is null ? Visibility.Collapsed : Visibility.Visible;
        PendingText.Text = target is null ? (source is null ? "" : "请选择右侧的视频或系列。")
            : same ? "当前选择已绑定。" : ignored ? $"已忽略　{target.Title}"
            : bound is null ? $"待确认　{source?.Title} → {target.Title}" : $"待改绑　{source?.Title} → {target.Title}";
        ConfirmButton.IsEnabled = target is not null && !same && !ignored;
        var action = bound is null ? "关联到" : "改绑到";
        ConfirmButton.Content = target is null ? "选择关联目标" : same ? "已关联此版本"
            : target.Item.Year is { } year ? $"{action} {year} 版" : $"{action}《{target.Title}》";
        ConfirmButton.ToolTip = target?.Path;
        IgnoreButton.Content = ignored ? "恢复候选" : "暂不关联";
        IgnoreButton.ToolTip = ignored ? "重新显示这个版本" : "忽略当前来源的这个候选版本";
        IgnoreButton.IsEnabled = target is not null && !same;
        OpenButton.IsEnabled = boundVisible;
        UnbindButton.IsEnabled = bound is not null;
        UndoButton.IsEnabled = ledger.CanUndo;
    }

    private async void ConfirmClick(object sender, RoutedEventArgs e)
    {
        if (Source is not { } source || Target is not { } target || !ConfirmButton.IsEnabled) return;
        var entry = ledger.ForSource(source.Path);
        ledger.Apply(entry with { Target = target.Path });
        await FinishEditAsync(target.Path);
    }

    private async void IgnoreClick(object sender, RoutedEventArgs e)
    {
        if (Source is not { } source || Target is not { } target || !IgnoreButton.IsEnabled) return;
        var entry = ledger.ForSource(source.Path);
        bool restore = entry.Ignored.Contains(target.Path, paths);
        var ignored = restore ? entry.Ignored.Where(path => !paths.Equals(path, target.Path)).ToArray() : [.. entry.Ignored, target.Path];
        ledger.Apply(entry with { Ignored = ignored });
        await FinishEditAsync(restore ? target.Path : null);
    }

    private async void UnbindClick(object sender, RoutedEventArgs e)
    {
        if (Source is not { } source) return;
        ledger.Apply(ledger.ForSource(source.Path) with { Target = null });
        await FinishEditAsync(Target?.Path);
    }

    private async void UndoClick(object sender, RoutedEventArgs e)
    {
        if (ledger.Undo() is not { } path) return;
        ledger.LastSource = path;
        changingLists = true;
        SourceFilter.SelectedIndex = 0;
        changingLists = false;
        FillSources();
        await FinishEditAsync(ledger.ForSource(path).Target);
    }

    private async Task FinishEditAsync(string? selectedTarget)
    {
        ledger.LastTarget = selectedTarget;
        FillTargets(selectedTarget);
        StoreNotice.Text = ledger.SessionOnly ? "已保留在本次会话。" : "正在保存关联记录…";
        await ledger.SaveAsync();
        UpdateStore();
    }

    private async void RetryClick(object sender, RoutedEventArgs e)
    {
        RetryButton.IsEnabled = false;
        if (ledger.Dirty) await ledger.SaveAsync();
        else await ledger.LoadAsync();
        RetryButton.IsEnabled = true;
        FillTargets(Target?.Path);
        UpdateStore();
    }

    private void UpdateStore()
    {
        StoreNotice.Text = ledger.Problem ?? (ledger.SessionOnly
            ? "未设置 Records 目录。关联保留在本次会话，切换页面后可继续。"
            : ledger.Dirty ? "更改仍在本次会话，等待保存到 Records。" : "记录位置：所选 Records 目录 / studio-series.json");
        RetryButton.Visibility = ledger.Problem is null ? Visibility.Collapsed : Visibility.Visible;
        RetryButton.Content = ledger.Dirty ? "重试保存" : "重试读取";
    }

    private async void OpenClick(object sender, RoutedEventArgs e)
    {
        if (Source is not { } source || ledger.ForSource(source.Path).Target is not { } bound ||
            !targetsByPath.TryGetValue(bound, out var target) || target.PlaybackPath is not { } path) return;
        try
        {
            await Task.Run(() =>
            {
                SeriesPaths.RequireDirectory(Path.GetDirectoryName(path)!);
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                    throw new IOException("所选视频已移动或变为链接。");
            });
        }
        catch (Exception ex) when (SeriesPaths.IsPathFailure(ex))
        {
            ScanNotice.Text = "无法打开视频，请重新读取目录。" + ex.Message;
            return;
        }
        if (IsLoaded && paths.Equals(Source?.Path, source.Path) && paths.Equals(ledger.ForSource(source.Path).Target, bound))
            OpenVideoRequested?.Invoke(path);
    }
}
