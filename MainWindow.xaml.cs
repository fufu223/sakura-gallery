using Microsoft.Win32;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace PrismShelf;

public partial class MainWindow : Window
{
    private Preferences prefs = new();
    private Catalog? catalog;
    private List<Photo> visible = new();
    private bool starred, ready, closing, canSave = true;
    private string? tag;
    private int shape, quality, order;
    private string format = "";
    private readonly DispatcherTimer reloadTimer = new() { Interval = TimeSpan.FromMilliseconds(650) };
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private FileSystemWatcher? watcher;
    private CancellationTokenSource? scan;
    private readonly HashSet<string> selected = new();
    private bool selecting;
    private string Root => prefs.Folder ?? Library.DefaultRoot;
    private static readonly string[] Shapes = ["全部画幅", "横屏", "竖屏", "方形"];
    private static readonly string[] Qualities = ["全部分辨率", "长边 ≥ 3840 px", "长边 2560–3839 px", "长边 1920–2559 px", "长边 < 1920 px"];
    private static readonly string[] Orders = ["最新加入", "最早加入", "像素最多", "按名称"];
    public MainWindow()
    {
        InitializeComponent();
        InitializeShell();
        string? warning = null;
        try { prefs = Preferences.Load(); }
        catch (Exception ex) { canSave = false; warning = "个人设置读取失败，本次以只读方式浏览。\n" + ex.Message; }
        Density.Value = prefs.RowHeight; Wall.SetDensity(prefs.RowHeight);
        prefs.Appearance = Theme.Normalize(prefs.Appearance);
        Wall.IsSelected = selected.Contains;
        Wall.SelectPhoto += p =>
        {
            if (!selecting) SetSelecting(true);
            selected.Add(p.Id);
            UpdateBatch();
            Wall.RefreshFavorites();
            Wall.Reveal(p.Id);
        };
        Wall.ToggleSelection += p => { if (!selected.Remove(p.Id)) selected.Add(p.Id); UpdateBatch(); Wall.RefreshFavorites(); };
        Wall.IsFavorite = id => prefs.Favorites.Contains(id); Wall.OpenPhoto += Open; Wall.ToggleFavorite += Toggle;
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); Apply(); };
        reloadTimer.Tick += async (_, _) => { reloadTimer.Stop(); await Reload(false); };
        Loaded += async (_, _) => { ready = true; Watch(); await Reload(true); if (warning != null) Notify(warning); };
        Closed += (_, _) => { closing = true; watcher?.Dispose(); scan?.Cancel(); searchTimer.Stop(); reloadTimer.Stop(); if (Math.Abs(prefs.RowHeight - Density.Value) > .1) { prefs.RowHeight = Density.Value; Save(); } };
        SizeChanged += (_, _) => UpdateLayoutDensity();
        ApplyAppearance();
    }

    private void ThemeClick(object sender, RoutedEventArgs e)
    {
        var requested = (string)((Button)sender).Tag;
        if (requested == prefs.Appearance) return;
        prefs.Appearance = requested;
        ApplyAppearance();
        if (!Save()) Status.Text = "主题已切换，本次选择未能保存";
        if (SystemParameters.ClientAreaAnimation)
        {
            var fade = new System.Windows.Media.Animation.DoubleAnimation(.80, 1, TimeSpan.FromMilliseconds(170));
            ContentGrid.BeginAnimation(OpacityProperty, fade);
        }
    }

    private void ApplyAppearance()
    {
        Theme.Apply(prefs.Appearance);
        ThemeChoice(AnimeTheme, Theme.IsAnime);
        ThemeChoice(MinimalTheme, !Theme.IsAnime);
        ThemeName.Text = Theme.IsAnime ? "樱花" : "夜幕";
        UpdateLayoutDensity();
        UpdateNav();
        Apply(false);
        BuildTags();
    }

    private static void ThemeChoice(Button button, bool active)
    {
        button.Background = Theme.Brush(active ? "RailActive" : "RailHover");
        button.Foreground = Theme.Brush(active ? "RailActiveInk" : "RailInk");
        button.BorderBrush = Theme.Brush(active ? "RailActive" : "RailLine");
        System.Windows.Automation.AutomationProperties.SetItemStatus(button, active ? "已启用" : "未启用");
    }

    private void UpdateNav()
    {
        var active = auxiliary switch { "tags" => TagMenuButton, "sources" => SourceButton, "settings" => SettingsTab, _ => tag != null ? TagMenuButton : starred ? NavStars : NavAll };
        foreach (var button in new[] { NavAll,NavStars,TagMenuButton,SourceButton,SettingsTab }) button.Tag = button == active ? "active" : "";
    }
    private void UpdateLayoutDensity()
    {
        bool narrow = ActualWidth > 0 && ActualWidth < 1040;

        ContentGrid.Margin = narrow ? new Thickness(18, 12, 16, 10) : new Thickness(27, 16, 22, 12);
        SearchField.Width = narrow ? 212 : 310;
        Edition.Height = (ActualHeight > 0 && ActualHeight < 680) ? 90 : 108;
    }
    private bool Save()
    {
        if (!canSave) return false;
        try { prefs.Save(); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
    private void Watch()
    {
        watcher?.Dispose(); watcher = null;
        if (!Directory.Exists(Root)) return;
        try
        {
            watcher = new FileSystemWatcher(Root) { Filter = prefs.Folder == null ? "index.json" : "*", IncludeSubdirectories = prefs.Folder != null, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            watcher.Changed += (_, _) => QueueReload(); watcher.Created += (_, _) => QueueReload(); watcher.Deleted += (_, _) => QueueReload(); watcher.Renamed += (_, _) => QueueReload(); watcher.Error += (_, _) => QueueReload(); watcher.EnableRaisingEvents = true;
        }
        catch (IOException) { watcher?.Dispose(); watcher = null; }
        catch (UnauthorizedAccessException) { watcher?.Dispose(); watcher = null; }
    }
    private void QueueReload() => Dispatcher.BeginInvoke(new Action(() => { if (closing) return; reloadTimer.Stop(); reloadTimer.Start(); }));
    private async Task Reload(bool reset)
    {
        scan?.Cancel(); var life = scan = new();
        string root = Root; bool gallery = prefs.Folder == null;
        SourceName.Text = gallery ? "当前已连接此画廊" : $"当前来源 · {new DirectoryInfo(root).Name}";
        SourceName.ToolTip = root; Status.Text = "正在读取素材库…";
        try
        {
            var next = await Task.Run(() => Library.Load(root, gallery, life.Token), life.Token);
            if (life.IsCancellationRequested || closing) return;
            catalog = next; readError = null; ReadIssue.Visibility = Visibility.Collapsed; if (watcher == null) Watch(); Apply(reset); BuildTags(); if (auxiliary.Length != 0) RenderPage();
            Status.Text = (watcher == null ? "手动刷新" : "已连接 · 自动更新") + (next.Missing == 0 ? "" : $"  ·  {next.Missing} 项缺失或无法读取");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (life.IsCancellationRequested || closing) return;
            readError = "素材库暂时无法读取";
            ReadIssueText.Text = catalog == null ? readError : "同步暂停，仍可浏览上次读取的作品";
            ReadIssue.Visibility = Visibility.Visible;
            Apply(false);
            Status.Text = "读取失败 · " + ex.Message; Status.ToolTip = ex.Message;
        }
        finally { if (scan == life) scan = null; life.Dispose(); }
    }
    private void Apply(bool reset = true)
    {
        if (!ready) return;
        var all = catalog?.Photos ?? Array.Empty<Photo>(); string query = Search.Text.Trim();
        IEnumerable<Photo> list = all;
        if (starred) list = list.Where(p => prefs.Favorites.Contains(p.Id));
        if (tag != null) list = list.Where(p => prefs.GetTags(p.Id).Contains(tag, StringComparer.OrdinalIgnoreCase));
        if (shape != 0) list = list.Where(p => p.Width > 0 && p.Height > 0 && (shape switch { 1 => p.Width > p.Height, 2 => p.Height > p.Width, _ => p.Width == p.Height }));
        if (quality != 0) list = list.Where(p => quality switch { 1 => p.LongEdge >= 3840, 2 => p.LongEdge is >= 2560 and < 3840, 3 => p.LongEdge is >= 1920 and < 2560, _ => p.LongEdge is > 0 and < 1920 });
        if (format != "") list = list.Where(p => p.Format == format);
        foreach (string word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list = list.Where(p => new[] { p.Title, p.Prompt, p.Model, Path.GetFileName(p.FilePath) }.Concat(prefs.GetTags(p.Id)).Any(x => x.Contains(word, StringComparison.OrdinalIgnoreCase)));
        visible = (order switch { 1 => list.OrderBy(p => p.Added), 2 => list.OrderByDescending(p => (long)p.Width * p.Height), 3 => list.OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase), _ => list.OrderByDescending(p => p.Added) }).ToList();
        if (selecting) { selected.IntersectWith(visible.Select(p => p.Id)); UpdateBatch(); }
        AllCount.Text = all.Count.ToString(); StarsCount.Text = all.Count(p => prefs.Favorites.Contains(p.Id)).ToString();
        CountLabel.Text = $"{visible.Count} / {all.Count} 张"; ViewTitle.Text = query.Length > 0 ? "搜索结果" : tag ?? (starred ? "星标收藏" : "插画藏集");
        UpdateNav();
        ShapeButton.Background = Theme.Brush(shape == 0 ? "Page" : "Tint");
        QualityButton.Background = Theme.Brush(quality == 0 ? "Page" : "Tint");
        FormatButton.Background = Theme.Brush(format == "" ? "Page" : "Tint");
        SelectButton.Background = Theme.Brush(selecting ? "Tint" : "Surface");
        bool filtered = shape != 0 || quality != 0 || format != "" || query.Length > 0;
        Reset.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        ShapeButton.Content = (shape == 0 ? "画幅" : Shapes[shape]) + " ▾"; QualityButton.Content = (quality == 0 ? "分辨率" : Qualities[quality].Replace("长边 ", "")) + " ▾";
        FormatButton.Content = (format == "" ? "格式" : format) + " ▾"; OrderButton.Content = (order == 0 ? "最新" : Orders[order]) + " ▾";
        Empty.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyTitle.Text = all.Count == 0 ? "这里还没有作品" : "没有符合条件的作品";
        EmptyHint.Text = all.Count == 0 ? "把图片加入工作台画廊，或从左侧选择已有图片文件夹。" : starred && !filtered ? "点击照片上的 ☆ 即可加入星标。" : "试试其他关键词，或清除筛选。";
        if (readError != null && catalog == null) { EmptyTitle.Text = readError; EmptyHint.Text = "请检查来源路径，或重新选择图片文件夹。"; }
        EmptyAction.Content = all.Count == 0 ? "选择素材来源" : "返回全部作品";
        UpdateCover(all, filtered || order != 0, reset);
    }
    private void BuildTags()
    {
        string[] labels = CurrentTags();
        TagMenuButton.ToolTip = labels.Length == 0 ? "在作品详情中添加标签" : $"按标签浏览 · {labels.Length} 个标签";
        TagMenuButton.Background = tag == null ? System.Windows.Media.Brushes.Transparent : Theme.Brush("RailActive");
    }
    private string[] CurrentTags() => (catalog?.Photos ?? Array.Empty<Photo>())
        .SelectMany(p => prefs.GetTags(p.Id)).Where(t => !string.IsNullOrWhiteSpace(t))
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase).ToArray();
    private void ShowTags(object sender, RoutedEventArgs e) => GoPage("tags");
    private void SourcesClick(object sender, RoutedEventArgs e) => GoPage("sources");
    private void SettingsClick(object sender, RoutedEventArgs e) => GoPage("settings");
    private void Navigate(bool favorites, string? label)
    {
        if (selecting) SetSelecting(false);
        ClearFilters(); starred = favorites; tag = label; GoPage("");
    }
    private void AllClick(object sender, RoutedEventArgs e) => Navigate(false, null);
    private void StarsClick(object sender, RoutedEventArgs e) => Navigate(true, null);
    private void Toggle(Photo p)
    {
        if (!canSave) { Notify("个人设置无法写入，星标未保存"); return; }
        bool was = prefs.Favorites.Remove(p.Id); if (!was) prefs.Favorites.Add(p.Id);
        if (!Save()) { if (was) prefs.Favorites.Add(p.Id); else prefs.Favorites.Remove(p.Id); Notify("星标未能保存，请检查个人设置目录的写入权限"); }
        Apply(false);
    }
    private bool SetTags(Photo p, string[] values)
    {
        var old = prefs.GetTags(p.Id); prefs.Tags[p.Id] = values;
        if (!Save()) { prefs.Tags[p.Id] = old; return false; }
        if (tag != null && !(catalog?.Photos.Any(item => prefs.GetTags(item.Id).Contains(tag, StringComparer.OrdinalIgnoreCase)) ?? false)) tag = null;
        Apply(false); BuildTags(); return true;
    }
    private void SelectClick(object sender, RoutedEventArgs e) => SetSelecting(!selecting);

    private void SetSelecting(bool active)
    {
        selecting = active;
        Wall.SelectionMode = active;
        selected.Clear();
        BatchTags.Clear();
        SelectButton.Content = active ? "完成多选" : "多选";
        BatchPanel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        UpdateBatch();
        Apply(false);
    }

    private void UpdateBatch()
    {
        SelectedCount.Text = $"已选 {selected.Count} 张";
        ApplyBatch.IsEnabled = selected.Count > 0 && !string.IsNullOrWhiteSpace(BatchTags.Text);
        BatchHint.Visibility = BatchTags.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
    }

    private void BatchTextChanged(object sender, TextChangedEventArgs e)
    {
        if (ready) UpdateBatch();
    }

    private void BatchApply(object sender, RoutedEventArgs e)
    {
        string[] additions = BatchTags.Text.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (additions.Length == 0 || selected.Count == 0) return;
        var before = selected.ToDictionary(id => id, prefs.GetTags);
        foreach (var (id, existing) in before)
            prefs.Tags[id] = existing.Concat(additions).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (!Save())
        {
            foreach (var (id, original) in before) prefs.Tags[id] = original;
            Notify("标签未能保存，输入已保留，可再次点击添加标签");
            return;
        }
        undoTags = before;
        afterTags = before.Keys.ToDictionary(id => id, prefs.GetTags);
        SetSelecting(false);
        BuildTags();
        Notify($"已给 {before.Count} 张作品添加标签", true);
    }

    private async void RefreshClick(object s, RoutedEventArgs e) => await Reload(false);
    private void SearchChanged(object s, TextChangedEventArgs e) { if (!ready) return; SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; searchTimer.Stop(); if (Search.Text.Length > 0) { auxiliary = ""; starred = false; tag = null; Pages.Visibility = Visibility.Collapsed; ContentGrid.Visibility = Visibility.Visible; } searchTimer.Start(); }
    private void ResetClick(object s, RoutedEventArgs e) { ClearFilters(); Apply(); }
    private void ClearFilters() { shape = quality = 0; format = ""; Search.Text = ""; }
    private void DensityChanged(object s, RoutedPropertyChangedEventArgs<double> e) { if (ready) Wall.SetDensity(e.NewValue); }
    private static void Menu(Button button, IReadOnlyList<string> labels, int selected, Action<int> action)
    {
        var popup = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        for (int i = 0; i < labels.Count; i++)
        {
            int n = i; var item = new MenuItem { Header = labels[i], IsChecked = i == selected, Padding = new Thickness(9, 5, 12, 5) }; item.Click += (_, _) => action(n); popup.Items.Add(item);
        }
        popup.IsOpen = true;
    }
    private void ShapeMenu(object s, RoutedEventArgs e) => Menu(ShapeButton, Shapes, shape, n => { shape = n; Apply(); });
    private void QualityMenu(object s, RoutedEventArgs e) => Menu(QualityButton, Qualities, quality, n => { quality = n; Apply(); });
    private void OrderMenu(object s, RoutedEventArgs e) => Menu(OrderButton, Orders, order, n => { order = n; Apply(); });
    private void FormatMenu(object s, RoutedEventArgs e)
    {
        var values = new[] { "全部格式" }.Concat((catalog?.Photos ?? []).Select(p => p.Format).Distinct().Order()).ToArray();
        Menu(FormatButton, values, format == "" ? 0 : Array.IndexOf(values, format), n => { format = n == 0 ? "" : values[n]; Apply(); });
    }
    private async void OnKey(object s, KeyEventArgs e)
    {
        if (viewer != null) { if (!e.Handled) e.Handled = viewer.HandleKey(e); return; }
        if (SourceLayer.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { SourceCancel(this, e); e.Handled = true; }
            return;
        }
        if (e.Key == Key.F5) { e.Handled = true; await Reload(false); }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); Search.SelectAll(); e.Handled = true; }
    }
}
