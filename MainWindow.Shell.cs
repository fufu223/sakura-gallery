using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

namespace PrismShelf;

public partial class MainWindow
{
    private string auxiliary = "";
    private Viewer? viewer;
    private void GoPage(string key)
    {
        auxiliary = key;
        ContentGrid.Visibility = key.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Pages.Visibility = key.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Apply(); RenderPage(); UpdateNav();
        if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            LibraryPage.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.83, 1, TimeSpan.FromMilliseconds(170)));
    }
    private void RenderPage()
    {
        var items = catalog?.Photos ?? Array.Empty<Photo>();
        if (auxiliary == "tags") Pages.ShowTags(items, prefs);
        if (auxiliary == "sources") Pages.ShowSources(items, Root, prefs.Folder == null);
        if (auxiliary == "settings") Pages.ShowSettings(prefs);
    }

    private WindowState beforeFullscreen;
    private bool fullscreen;
    private Photo[] editionPhotos = [];
    private string? readError;
    private Dictionary<string, string[]>? undoTags;
    private Dictionary<string, string[]>? afterTags;

    private void InitializeShell()
    {
        Pages.TagChosen += label => Navigate(false, label);
        Pages.ChangeSource += () => SourceMenu(this, new RoutedEventArgs());
        Pages.OpenPhoto += Open;
        Pages.ChangeTheme += key => { prefs.Appearance=key; ApplyAppearance(); Save(); };
        Pages.ChangeDensity += value => { prefs.RowHeight=value; Density.Value=value; Save(); };
        Pages.ChangeFeatured += enabled => { prefs.CompactCover=!enabled; Save(); Apply(false); };
        Edition.OpenPhoto += Open;
        StateChanged += (_, _) => UpdateFrame();
        Closing += (_, e) => { if (viewer != null && !viewer.RequestExit()) e.Cancel = true; };
        UpdateFrame();
    }

    private void UpdateFrame()
    {
        bool maximized = WindowState == WindowState.Maximized;
        Frame.Padding = maximized && !fullscreen ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxGlyph.Data = Geometry.Parse(maximized ? "M3,1 H12 V10 H10 M1,3 H10 V12 H1 Z" : "M1,1 H11 V11 H1 Z");
        AutomationProperties.SetName(MaxButton, maximized ? "还原" : "最大化");
    }

    private void MinClick(object s, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);
    private void MaxClick(object s, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }
    private void CloseClick(object s, RoutedEventArgs e) => Close();

    private void SetFullscreen(bool enabled)
    {
        if (enabled == fullscreen) return;
        fullscreen = enabled;
        if (enabled)
        {
            beforeFullscreen = WindowState;
            TitleBar.Visibility = Visibility.Collapsed;
            ResizeMode = ResizeMode.NoResize;
            WindowChrome.GetWindowChrome(this).CaptionHeight = 0;
            WindowState = WindowState.Maximized;
        }
        else
        {
            ResizeMode = ResizeMode.CanResize;
            WindowState = beforeFullscreen;
            WindowChrome.GetWindowChrome(this).CaptionHeight = 58;
            TitleBar.Visibility = Visibility.Visible;
        }
        UpdateFrame();
    }

    private void Open(Photo p)
    {
        var sequence = auxiliary.Length == 0 ? visible : (catalog?.Photos ?? []).OrderByDescending(x => x.Added).ToList();
        int index = sequence.FindIndex(x => x.Id == p.Id);
        if (viewer != null || index < 0) return;
        viewer = new Viewer(sequence.ToArray(), index, prefs, Toggle, SetTags);
        viewer.ExitRequested += ReturnToWall;
        viewer.FullscreenChanged += SetFullscreen;
        ViewerHost.Content = viewer;
        LibraryPage.Visibility = Visibility.Hidden;
        SearchField.Visibility = Visibility.Hidden;
        ViewerHost.Visibility = Visibility.Visible;
        Breadcrumb.Text = "作品预览";
        TitleBar.Resources["Page"] = Theme.Brush("Stage");
        TitleBar.Resources["Ink"] = Theme.Brush("GlassInk");
        TitleBar.Resources["RailInk"] = Theme.Brush("GlassInk");
        TitleBar.Resources["Muted"] = Theme.Brush("GlassMuted");
    }

    private void ReturnToWall(Photo last)
    {
        if (viewer == null) return;
        viewer.ExitRequested -= ReturnToWall;
        viewer.FullscreenChanged -= SetFullscreen;
        SetFullscreen(false);
        TitleBar.Resources.Remove("Page");
        TitleBar.Resources.Remove("Ink");
        TitleBar.Resources.Remove("RailInk");
        TitleBar.Resources.Remove("Muted");
        ViewerHost.Content = null;
        ViewerHost.Visibility = Visibility.Collapsed;
        viewer = null;
        LibraryPage.Visibility = Visibility.Visible;
        SearchField.Visibility = Visibility.Visible;
        Apply(false);
        if (auxiliary.Length > 0) { RenderPage(); Pages.Focus(); return; }
        if (visible.Any(p => p.Id == last.Id)) Wall.Reveal(last.Id);
        else { NavAll.Focus(); Notify("这张作品已移出当前筛选结果"); }
    }

    private void SourceMenu(object s, RoutedEventArgs e)
    {
        FolderError.Text = "";
        FolderPath.Text = prefs.Folder ?? "";
        SourceLayer.Visibility = Visibility.Visible;
        if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
        {
            var fade = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170));
            SourceLayer.BeginAnimation(OpacityProperty, fade);
        }
        LibraryPage.IsEnabled = false;
        SearchField.IsEnabled = false;
        ChooseGallery.Focus();
    }
    private void SourceMaskClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == SourceLayer) SourceCancel(this, e);
    }

    private void SourceCancel(object s, RoutedEventArgs e)
    {
        SourceLayer.Visibility = Visibility.Collapsed;
        LibraryPage.IsEnabled = true;
        SearchField.IsEnabled = true;
        SourceButton.Focus();
    }
    private async void GalleryClick(object s, RoutedEventArgs e) => await SwitchSource(null);
    private void BrowseFolder(object s, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择素材文件夹" };
        if (picker.ShowDialog(this) == true) FolderPath.Text = picker.FolderName;
    }
    private async void UseFolder(object s, RoutedEventArgs e)
    {
        var path = FolderPath.Text.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
        {
            FolderError.Text = "找不到这个文件夹，请输入完整路径或点击浏览。";
            FolderPath.Focus();
            return;
        }
        await SwitchSource(Path.GetFullPath(path));
    }
    private async Task SwitchSource(string? folder)
    {
        SourceCancel(this, new RoutedEventArgs());
        prefs.Folder = folder;
        if (!Save()) Notify("本次已切换来源，设置未能写入磁盘");
        catalog = null;
        tag = null;
        starred = false;
        readError = null;
        selecting = false;
        Wall.SelectionMode = false;
        selected.Clear();
        BatchPanel.Visibility = Visibility.Collapsed;
        SelectButton.Content = "多选";
        ClearFilters();
        Apply();
        BuildTags();
        Watch();
        await Reload(true);
    }
    private void CoverToggleClick(object s, RoutedEventArgs e)
    {
        prefs.CompactCover = !prefs.CompactCover;
        if (!Save()) Notify("封面显示设置未能保存");
        Apply(false);
    }

    private void UpdateCover(IReadOnlyList<Photo> all, bool filtered, bool reset)
    {
        bool home = auxiliary.Length == 0 && !selecting && !starred && tag == null && Search.Text.Trim().Length == 0 && all.Count > 0;
        bool show = home && !prefs.CompactCover;
        CoverToggle.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        CoverToggle.Content = show ? "收起精选" : "展开精选";
        Edition.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            Edition.SetContext(filtered ? "当前选集" : "最近入藏");
            var newest = (filtered ? visible.AsEnumerable() : all.OrderByDescending(p => p.Added)).Take(12).ToArray();
            if (!newest.SequenceEqual(editionPhotos))
            {
                editionPhotos = newest;
                Edition.SetPhotos(newest);
            }
        }
        // Grid and folio share the same filtered list. Each print is shown once.
        if (show && visible.Count == 0) Edition.Visibility = Visibility.Collapsed;
        Wall.SetItems(visible, reset);
        Breadcrumb.Text = viewer != null ? "作品预览" : "";
    }

    private void EmptyClick(object s, RoutedEventArgs e)
    {
        if (catalog == null || catalog.Photos.Count == 0) SourceMenu(s, e);
        else { ClearFilters(); Navigate(false, null); }
    }
    private void Notify(string text, bool canUndo = false)
    {
        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
        UndoButton.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
    }
    private void DismissClick(object s, RoutedEventArgs e) => Notice.Visibility = Visibility.Collapsed;
    private void UndoClick(object s, RoutedEventArgs e)
    {
        if (undoTags == null || afterTags == null) return;
        var previous = undoTags.Keys.ToDictionary(id => id, prefs.GetTags);
        // Remove only tags introduced by this batch, preserving later edits.
        foreach (var (id, original) in undoTags)
        {
            var additions = afterTags[id].Except(original, StringComparer.OrdinalIgnoreCase);
            prefs.Tags[id] = previous[id].Except(additions, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        if (!Save())
        {
            foreach (var (id, tags) in previous) prefs.Tags[id] = tags;
            Notify("撤销未能保存，可再次尝试", true);
            return;
        }
        undoTags = afterTags = null;
        Apply(false);
        BuildTags();
        Notify("已撤销这次批量添加的标签");
    }
}
