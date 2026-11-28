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
        Apply();
        RenderPage();
        UpdateNav();
        if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            LibraryPage.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(.85, 1, TimeSpan.FromMilliseconds(160)));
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
    private string? readError;
    private Dictionary<string, string[]>? undoTags;
    private Dictionary<string, string[]>? afterTags;

    private void InitializeShell()
    {
        Pages.TagChosen += label => Navigate(false, label);
        Pages.ChangeSource += () => SourceMenu(this, new RoutedEventArgs());
        Pages.OpenPhoto += Open;
        Pages.ChangeTheme += key => { prefs.Appearance = key; ApplyAppearance(); Save(); };
        Pages.ChangeDensity += value => { prefs.RowHeight = value; Density.Value = value; Save(); };
        Pages.ChangeFeatured += enabled => { prefs.CompactCover = !enabled; Save(); Apply(false); };

        Yozakura.OpenPhotoRequested += OpenSequence;
        Yozakura.ToggleFavoriteRequested += Toggle;
        Yozakura.BatchSealRequested += id =>
        {
            if (prefs.Favorites.Contains(id)) return false;
            prefs.Favorites.Add(id);
            if (!Save()) { prefs.Favorites.Remove(id); return false; }
            Apply(false);
            Yozakura.UpdateData(catalog?.Photos ?? Array.Empty<Photo>(), prefs, Root, prefs.Folder == null);
            return true;
        };
        Yozakura.BatchTagRequested += (ids, additions) =>
        {
            var before = ids.ToDictionary(id => id, prefs.GetTags);
            foreach (var (id, existing) in before)
                prefs.Tags[id] = existing.Concat(additions).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (!Save())
            {
                foreach (var (id, original) in before) prefs.Tags[id] = original;
                return (false, null, null);
            }
            var after = before.Keys.ToDictionary(id => id, prefs.GetTags);
            Apply(false);
            BuildTags();
            Yozakura.UpdateData(catalog?.Photos ?? Array.Empty<Photo>(), prefs, Root, prefs.Folder == null);
            return (true, before, after);
        };
        Yozakura.UndoTagsRequested += (before, after) =>
        {
            undoTags = before;
            afterTags = after;
            UndoClick(this, new RoutedEventArgs());
            Yozakura.UpdateData(catalog?.Photos ?? Array.Empty<Photo>(), prefs, Root, prefs.Folder == null);
        };
        Yozakura.ChangeThemeRequested += key => { prefs.Appearance = key; ApplyAppearance(); Save(); };
        Yozakura.ChangeSourceRequested += async folder => await SwitchSource(folder);
        Yozakura.ChangePetalsRequested += enabled => { prefs.PetalsEnabled = enabled; Save(); };

        StateChanged += (_, _) => UpdateFrame();
        Closing += (_, e) => { if (viewer != null && !viewer.RequestExit()) e.Cancel = true; };
        UpdateFrame();
    }

    private void UpdateFrame()
    {
        bool maximized = WindowState == WindowState.Maximized;
        Frame.Padding = maximized && !fullscreen ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        MaxGlyph.Data = Geometry.Parse(maximized ? "M3,1 H11 V9 H9 M1,3 H9 V11 H1 Z" : "M1,1 H10 V10 H1 Z");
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
            WindowChrome.GetWindowChrome(this).CaptionHeight = Theme.IsYozakura ? 30 : 42;
            TitleBar.Visibility = Visibility.Visible;
        }
        UpdateFrame();
    }

    private void Open(Photo p)
    {
        var sequence = auxiliary.Length == 0 ? visible : (catalog?.Photos ?? []).OrderByDescending(x => x.Added).ToList();
        OpenSequence(p, sequence);
    }

    private void OpenSequence(Photo p, IReadOnlyList<Photo> sequence)
    {
        int index = -1;
        for (int i = 0; i < sequence.Count; i++)
        {
            if (sequence[i].Id == p.Id) { index = i; break; }
        }
        if (viewer != null || index < 0) return;
        viewer = new Viewer(sequence.ToArray(), index, prefs, Toggle, SetTags);
        viewer.ExitRequested += ReturnToWall;
        viewer.FullscreenChanged += SetFullscreen;
        ViewerHost.Content = viewer;
        LibraryPage.Visibility = Visibility.Hidden;
        ViewerHost.Visibility = Visibility.Visible;
        Breadcrumb.Text = Theme.IsYozakura ? "" : "作品鉴赏";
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
        if (Theme.IsYozakura)
        {
            Yozakura.UpdateData(catalog?.Photos ?? Array.Empty<Photo>(), prefs, Root, prefs.Folder == null);
            return;
        }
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
        ClearFilters();
        Apply();
        BuildTags();
        Watch();
        await Reload(true);
    }

    private void UpdateCover(IReadOnlyList<Photo> all, bool filtered, bool reset)
    {
        bool home = auxiliary.Length == 0 && !selecting && !starred && tag == null && Search.Text.Trim().Length == 0 && all.Count > 0;
        Wall.HeroFeatured = home && !filtered && !prefs.CompactCover;
        Wall.SetItems(visible, reset);
        Breadcrumb.Text = viewer != null ? "作品鉴赏" : "";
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
