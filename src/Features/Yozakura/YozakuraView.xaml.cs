using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PrismShelf;

public partial class YozakuraView : UserControl
{
    public enum PageMode { Cover, Recent, Chapters, Wall, Colophon }

    public sealed class RecentRow(Photo photo, int plateNumber, string cleanTitle, ImageSource? image)
    {
        public Photo Photo { get; } = photo;
        public string PlateLabel { get; } = YozakuraEditorial.FormatPlate(plateNumber);
        public string CleanTitle { get; } = cleanTitle;
        public Visibility TitleVisibility { get; } = cleanTitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public ImageSource? Image { get; set; } = image;
    }

    public sealed class ChapterCardModel(YozakuraEditorial.ChapterInfo chapter, ImageSource? image)
    {
        public YozakuraEditorial.ChapterInfo Chapter { get; } = chapter;
        public string Title => Chapter.Title;
        public string VerticalTitle { get; } = string.Join("\n", chapter.Title.Take(8));
        public string CountText { get; } = $"{chapter.Photos.Count} 幅";
        public string Subtitle => Chapter.Subtitle;
        public ImageSource? Image { get; set; } = image;
    }

    private sealed record WallSlot(Photo Photo, int PlateNumber, double Left, double Top, double Width, double ImageHeight, double TotalHeight);

    private IReadOnlyList<Photo> allPhotos = Array.Empty<Photo>();
    private List<Photo> wallPhotos = new();
    private List<YozakuraEditorial.ChapterInfo> chapters = new();
    private Preferences prefs = new();
    private string currentRoot = "";
    private bool currentIsGallery = true;
    private PageMode mode = PageMode.Cover;
    private YozakuraEditorial.ChapterInfo? activeChapter;
    private Photo? heroPhoto;
    private CancellationTokenSource? coverCts;
    private CancellationTokenSource? chaptersCts;

    // Index / Filter state
    private bool indexStarredOnly;
    private int indexShape, indexOrder;
    private string indexFormat = "";
    private string? indexTag;
    private bool indexFilterActive;

    // Wall virtualization & selection state
    private readonly List<WallSlot> wallSlots = new();
    private readonly Dictionary<int, (FrameworkElement Visual, CancellationTokenSource Life)> wallVisible = new();
    private double wallLayoutWidth = -1;
    private bool wallScheduled;
    private bool selecting;
    private readonly HashSet<string> selected = new();
    private Dictionary<string, string[]>? undoTags;
    private Dictionary<string, string[]>? afterTags;

    public event Action<Photo, IReadOnlyList<Photo>>? OpenPhotoRequested;
    public event Action<Photo>? ToggleFavoriteRequested;
    public event Func<string, bool>? BatchSealRequested;
    public event Func<IReadOnlyList<string>, string[], (bool Ok, Dictionary<string, string[]>? Before, Dictionary<string, string[]>? After)>? BatchTagRequested;
    public event Action<Dictionary<string, string[]>, Dictionary<string, string[]>>? UndoTagsRequested;
    public event Action<string>? ChangeThemeRequested;
    public event Action<string?>? ChangeSourceRequested;
    public event Action<bool>? ChangePetalsRequested;

    public YozakuraView()
    {
        InitializeComponent();
        SizeChanged += (_, _) =>
        {
            UpdateChapterColumns();
            if (mode == PageMode.Wall) ScheduleWallRender();
        };
        Unloaded += (_, _) => CancelAllLoads();
    }

    private void CancelAllLoads()
    {
        coverCts?.Cancel(); coverCts?.Dispose(); coverCts = null;
        chaptersCts?.Cancel(); chaptersCts?.Dispose(); chaptersCts = null;
        ClearWallVisible();
    }

    public void UpdateData(IReadOnlyList<Photo> photos, Preferences preferences, string root, bool isGallery)
    {
        allPhotos = photos;
        prefs = preferences;
        currentRoot = root;
        currentIsGallery = isGallery;
        AmbientPetals.Active = prefs.PetalsEnabled;
        chapters = YozakuraEditorial.BuildChapters(allPhotos, prefs);
        RenderCurrentMode(resetScroll: false);
    }

    public void NavigateTo(PageMode target, YozakuraEditorial.ChapterInfo? chapter = null)
    {
        if (selecting && target != PageMode.Wall) SetSelecting(false);
        mode = target;
        activeChapter = chapter;
        if (target != PageMode.Wall) indexFilterActive = false;
        RenderCurrentMode(resetScroll: true);
        if (SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
        {
            var targetView = ActiveContainer();
            targetView.BeginAnimation(OpacityProperty, new DoubleAnimation(0.72, 1, TimeSpan.FromMilliseconds(260))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }

    private FrameworkElement ActiveContainer() => mode switch
    {
        PageMode.Cover => CoverView,
        PageMode.Chapters => ChaptersView,
        PageMode.Colophon => ColophonView,
        _ => WallView
    };

    private void RenderCurrentMode(bool resetScroll)
    {
        UpdateSpineState();

        bool hasPhotos = allPhotos.Count > 0;
        CoverView.Visibility = mode == PageMode.Cover && hasPhotos ? Visibility.Visible : Visibility.Collapsed;
        ChaptersView.Visibility = mode == PageMode.Chapters && hasPhotos ? Visibility.Visible : Visibility.Collapsed;
        WallView.Visibility = (mode is PageMode.Recent or PageMode.Wall) && hasPhotos ? Visibility.Visible : Visibility.Collapsed;
        ColophonView.Visibility = mode == PageMode.Colophon ? Visibility.Visible : Visibility.Collapsed;
        YozakuraEmpty.Visibility = !hasPhotos && mode != PageMode.Colophon ? Visibility.Visible : Visibility.Collapsed;

        if (!hasPhotos && mode != PageMode.Colophon)
        {
            ClearWallVisible();
            return;
        }

        switch (mode)
        {
            case PageMode.Cover:
                RenderCover();
                break;
            case PageMode.Chapters:
                RenderChapters();
                break;
            case PageMode.Recent:
            case PageMode.Wall:
                RenderWall(resetScroll);
                break;
            case PageMode.Colophon:
                RenderColophon();
                break;
        }
    }

    private void UpdateSpineState()
    {
        SpineCover.Tag = mode == PageMode.Cover ? "active" : "";
        SpineRecent.Tag = mode == PageMode.Recent ? "active" : "";
        SpineChapters.Tag = mode == PageMode.Chapters || (mode == PageMode.Wall && activeChapter != null) ? "active" : "";
        SpineColophon.Tag = mode == PageMode.Colophon ? "active" : "";
    }

    private void UpdateChapterColumns()
    {
        int cols = ActualWidth >= 980 ? 3 : 2;
        ChaptersGrid.Tag = cols;
    }

    private async void RenderCover()
    {
        coverCts?.Cancel();
        coverCts?.Dispose();
        var cts = coverCts = new();

        var ordered = allPhotos.OrderByDescending(p => p.Added).ToList();
        if (ordered.Count == 0) return;

        // Hero: prefer latest favorited landscape, then latest landscape, then newest
        heroPhoto = ordered.FirstOrDefault(p => prefs.Favorites.Contains(p.Id) && p.Width >= p.Height)
                    ?? ordered.FirstOrDefault(p => p.Width >= p.Height)
                    ?? ordered[0];

        int heroIndex = ordered.IndexOf(heroPhoto) + 1;
        CoverHeroTitle.Text = "私藏画集";
        string heroTitle = YozakuraEditorial.CleanTitle(heroPhoto, heroIndex);
        CoverHeroPlate.Text = heroTitle.Length > 0
            ? $"{YozakuraEditorial.FormatPlate(heroIndex)}  ·  {heroTitle}"
            : YozakuraEditorial.FormatPlate(heroIndex);
        CoverFooterCount.Text = $"{ordered.Count} 幅 · {ordered[0].Added.Year}";

        // Recent 3 (distinct from hero if possible)
        var recentPhotos = ordered.Where(p => p.Id != heroPhoto.Id).Take(3).ToList();
        if (recentPhotos.Count == 0) recentPhotos = ordered.Take(3).ToList();
        var recentRows = recentPhotos.Select((p, idx) =>
        {
            int num = ordered.IndexOf(p) + 1;
            return new RecentRow(p, num, YozakuraEditorial.CleanTitle(p, num), null);
        }).ToList();
        CoverRecentList.ItemsSource = recentRows;

        // Top 2 chapters
        var topChapters = chapters.Take(2).Select(ch => new ChapterCardModel(ch, null)).ToList();
        CoverChapterList.ItemsSource = topChapters;

        try
        {
            var heroBmp = await Pictures.Read(heroPhoto, 1400, true, cts.Token);
            if (!cts.IsCancellationRequested) CoverHeroImage.Source = heroBmp;

            for (int i = 0; i < recentRows.Count; i++)
            {
                var bmp = await Pictures.Read(recentRows[i].Photo, 420, true, cts.Token);
                if (cts.IsCancellationRequested) return;
                recentRows[i].Image = bmp;
            }
            CoverRecentList.ItemsSource = null;
            CoverRecentList.ItemsSource = recentRows;

            for (int i = 0; i < topChapters.Count; i++)
            {
                var bmp = await Pictures.Read(topChapters[i].Chapter.Cover, 520, true, cts.Token);
                if (cts.IsCancellationRequested) return;
                topChapters[i].Image = bmp;
            }
            CoverChapterList.ItemsSource = null;
            CoverChapterList.ItemsSource = topChapters;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private async void RenderChapters()
    {
        chaptersCts?.Cancel();
        chaptersCts?.Dispose();
        var cts = chaptersCts = new();

        UpdateChapterColumns();
        int year = allPhotos.Count > 0 ? allPhotos.Max(p => p.Added).Year : DateTime.Now.Year;
        ChaptersFooterCount.Text = $"{allPhotos.Count} 幅 · {year}";

        var models = chapters.Select(c => new ChapterCardModel(c, null)).ToList();
        ChaptersGrid.ItemsSource = models;

        try
        {
            for (int i = 0; i < models.Count; i++)
            {
                var bmp = await Pictures.Read(models[i].Chapter.Cover, 600, true, cts.Token);
                if (cts.IsCancellationRequested) return;
                models[i].Image = bmp;
            }
            ChaptersGrid.ItemsSource = null;
            ChaptersGrid.ItemsSource = models;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private List<Photo> ComputeFilteredPhotos()
    {
        IEnumerable<Photo> list = allPhotos;
        if (indexStarredOnly) list = list.Where(p => prefs.Favorites.Contains(p.Id));
        if (indexTag != null) list = list.Where(p => prefs.GetTags(p.Id).Contains(indexTag, StringComparer.OrdinalIgnoreCase));
        if (indexShape != 0) list = list.Where(p => p.Width > 0 && p.Height > 0 && (indexShape switch { 1 => p.Width > p.Height, 2 => p.Height > p.Width, _ => p.Width == p.Height }));
        if (indexFormat != "") list = list.Where(p => p.Format == indexFormat);

        string query = IndexSearchInput.Text.Trim();
        foreach (string word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            list = list.Where(p => new[] { p.Title, p.Prompt, p.Model, Path.GetFileName(p.FilePath) }.Concat(prefs.GetTags(p.Id)).Any(x => x.Contains(word, StringComparison.OrdinalIgnoreCase)));

        return (indexOrder switch
        {
            1 => list.OrderBy(p => p.Added),
            2 => list.OrderByDescending(p => (long)p.Width * p.Height),
            3 => list.OrderBy(p => p.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => list.OrderByDescending(p => p.Added)
        }).ToList();
    }

    private void RenderWall(bool resetScroll)
    {
        if (indexFilterActive)
        {
            wallPhotos = ComputeFilteredPhotos();
            string query = IndexSearchInput.Text.Trim();
            WallTitle.Text = query.Length > 0 ? "检索结果" : indexTag ?? (indexStarredOnly ? "藏印" : "索引");
            WallMeta.Text = $"INDEX · {wallPhotos.Count} 幅";
            WallSubtitle.Text = $"索引条件 · {DescribeIndexConditions()}";
            WallResetFilter.Visibility = Visibility.Visible;
            WallBackChapters.Visibility = Visibility.Collapsed;
        }
        else if (activeChapter != null)
        {
            wallPhotos = activeChapter.Photos.ToList();
            WallTitle.Text = activeChapter.Title;
            WallMeta.Text = $"CHAPTER {activeChapter.Roman} · {wallPhotos.Count} 幅";
            WallSubtitle.Text = activeChapter.Subtitle;
            WallResetFilter.Visibility = Visibility.Collapsed;
            WallBackChapters.Visibility = Visibility.Visible;
        }
        else if (mode == PageMode.Recent)
        {
            wallPhotos = allPhotos.OrderByDescending(p => p.Added).ToList();
            WallTitle.Text = "全卷";
            WallMeta.Text = $"ARCHIVE · {wallPhotos.Count} 幅";
            WallSubtitle.Text = "全部作品，按入册先后。";
            WallResetFilter.Visibility = Visibility.Collapsed;
            WallBackChapters.Visibility = Visibility.Visible;
        }
        else
        {
            wallPhotos = allPhotos.OrderByDescending(p => p.Added).ToList();
            WallTitle.Text = "全卷";
            WallMeta.Text = $"ARCHIVE · {wallPhotos.Count} 幅";
            WallSubtitle.Text = "私藏画集全卷。";
            WallResetFilter.Visibility = Visibility.Collapsed;
            WallBackChapters.Visibility = Visibility.Collapsed;
        }

        if (selecting)
        {
            selected.IntersectWith(wallPhotos.Select(p => p.Id));
            UpdateBatchBar();
        }

        WallFooter.Visibility = wallPhotos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        WallFooterText.Text = wallPhotos.Count > 0 ? "已阅至卷末" : "";
        wallLayoutWidth = -1;
        if (resetScroll) WallScroll.ScrollToTop();
        ScheduleWallRender();
    }

    private void ClearWallVisible()
    {
        foreach (var item in wallVisible.Values)
        {
            item.Life.Cancel();
            item.Life.Dispose();
        }
        wallVisible.Clear();
        WallCanvas.Children.Clear();
    }

    private void ScheduleWallRender()
    {
        if (wallScheduled) return;
        wallScheduled = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            wallScheduled = false;
            if (IsLoaded && WallView.Visibility == Visibility.Visible) RenderVisibleWall();
        }));
    }

    private void LayoutWall(double width)
    {
        ClearWallVisible();
        wallSlots.Clear();
        wallLayoutWidth = width;

        if (wallPhotos.Count == 0)
        {
            WallCanvas.Width = width;
            WallCanvas.Height = 0;
            return;
        }

        // Strict 3-4 column editorial grid (capped at 4 columns)
        int cols = width >= 1560 ? 4 : width >= 880 ? 3 : 2;
        const double gutterX = 22;
        const double gutterY = 26;
        const double labelHeight = 46;
        double colW = (width - (cols - 1) * gutterX) / cols;
        double baseRowH = Math.Clamp(colW * 0.62, 180, 290);

        double y = 0;
        int idx = 0;
        int rowIndex = 0;

        while (idx < wallPhotos.Count)
        {
            // Fixed editorial rhythm: every 2nd/even editorial block starts with 1 lead 2-column plate if landscape or first item
            bool leadRow = cols >= 3 && rowIndex % 2 == 0 && (idx == 0 || wallPhotos[idx].Width >= wallPhotos[idx].Height);
            if (leadRow)
            {
                double rowH = Math.Round(baseRowH * 1.12);
                int itemsInRow = Math.Min(cols - 1, wallPhotos.Count - idx);
                double x = 0;
                for (int r = 0; r < itemsInRow; r++)
                {
                    int span = r == 0 ? 2 : 1;
                    double itemW = colW * span + gutterX * (span - 1);
                    wallSlots.Add(new WallSlot(wallPhotos[idx], idx + 1, x, y, itemW, rowH, rowH + labelHeight));
                    x += itemW + gutterX;
                    idx++;
                }
                y += rowH + labelHeight + gutterY;
            }
            else
            {
                double rowH = Math.Round(baseRowH);
                int itemsInRow = Math.Min(cols, wallPhotos.Count - idx);
                double x = 0;
                for (int r = 0; r < itemsInRow; r++)
                {
                    wallSlots.Add(new WallSlot(wallPhotos[idx], idx + 1, x, y, colW, rowH, rowH + labelHeight));
                    x += colW + gutterX;
                    idx++;
                }
                y += rowH + labelHeight + gutterY;
            }
            rowIndex++;
        }

        WallCanvas.Width = width;
        WallCanvas.Height = Math.Max(0, y - gutterY);
    }

    private void RenderVisibleWall()
    {
        double width = Math.Floor(Math.Min(1680, WallScroll.ViewportWidth - 80));
        if (width < 120) return;

        if (Math.Abs(width - wallLayoutWidth) > 0.5)
            LayoutWall(width);

        double viewTop = Math.Max(0, WallScroll.VerticalOffset - 320);
        double viewBottom = WallScroll.VerticalOffset + WallScroll.ViewportHeight + 360;
        var wanted = new HashSet<int>();

        for (int i = 0; i < wallSlots.Count; i++)
        {
            var slot = wallSlots[i];
            if (slot.Top + slot.TotalHeight >= viewTop && slot.Top <= viewBottom)
                wanted.Add(i);
        }

        foreach (int oldIdx in wallVisible.Keys.Except(wanted).ToArray())
        {
            var old = wallVisible[oldIdx];
            old.Life.Cancel();
            old.Life.Dispose();
            WallCanvas.Children.Remove(old.Visual);
            wallVisible.Remove(oldIdx);
        }

        foreach (int idx in wanted.Order())
        {
            if (wallVisible.ContainsKey(idx)) continue;
            var slot = wallSlots[idx];
            var cts = new CancellationTokenSource();
            var plate = BuildWallPlate(slot, cts.Token);
            Canvas.SetLeft(plate, slot.Left);
            Canvas.SetTop(plate, slot.Top);
            WallCanvas.Children.Add(plate);
            wallVisible[idx] = (plate, cts);
        }

        WallFooterText.Text = wallScrollAtEnd() ? "已阅毕本卷" : "继续翻阅 →";
    }

    private bool wallScrollAtEnd() => WallScroll.ScrollableHeight <= 10 || WallScroll.VerticalOffset >= WallScroll.ScrollableHeight - 24;

    private StackPanel BuildWallPlate(WallSlot slot, CancellationToken token)
    {
        var photo = slot.Photo;
        bool isStarred = prefs.Favorites.Contains(photo.Id);
        bool isSelected = selecting && selected.Contains(photo.Id);
        bool isSealed = selecting ? isSelected : isStarred;

        var root = new StackPanel { Width = slot.Width };

        var frameGrid = new Grid { Width = slot.Width, Height = slot.ImageHeight, ClipToBounds = true };
        frameGrid.SetResourceReference(Panel.BackgroundProperty, "Surface");

        var image = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        frameGrid.Children.Add(image);

        // 1px gold hover / selection border (no dark overlay!)
        var border = new Border
        {
            BorderThickness = new Thickness(isSealed && selecting ? 1.5 : 1),
            CornerRadius = new CornerRadius(1),
            IsHitTestVisible = false
        };
        border.SetResourceReference(Border.BorderBrushProperty, isSealed && selecting ? "Accent" : "Gold");
        border.Opacity = isSealed && selecting ? 0.9 : 0;
        frameGrid.Children.Add(border);

        // Full-plate click target
        var hit = new Button
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            Padding = new Thickness(0),
            Opacity = 0,
            FocusVisualStyle = null
        };
        string cleanTitle = YozakuraEditorial.CleanTitle(photo, slot.PlateNumber);
        string plateLabel = YozakuraEditorial.FormatPlate(slot.PlateNumber);
        string spoken = cleanTitle.Length > 0 ? cleanTitle : plateLabel;
        AutomationProperties.SetName(hit, (selecting ? "校阅 " : "赏析 ") + spoken);
        AutomationProperties.SetAutomationId(hit, "YozakuraPlate." + photo.Id);
        hit.Click += (_, _) =>
        {
            if (selecting)
            {
                if (!selected.Remove(photo.Id)) selected.Add(photo.Id);
                UpdateBatchBar();
                RefreshWallStates();
            }
            else
            {
                OpenPhotoRequested?.Invoke(photo, wallPhotos);
            }
        };
        frameGrid.Children.Add(hit);

        // Top-right Vermilion Seal button (only stamp, no checkboxes or stars!)
        var sealControl = new YozakuraSeal
        {
            Width = 30,
            Height = 30,
            SealText = selecting ? "校阅" : "藏印",
            Stamped = isSealed,
            GhostOnUnsealed = true
        };
        var sealBtn = new Button
        {
            Content = sealControl,
            Width = 34,
            Height = 34,
            Padding = new Thickness(2),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Cursor = Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 10, 10, 0),
            ToolTip = selecting ? (isSelected ? "移出校阅" : "选中校阅") : (isStarred ? "起印（取消藏印）" : "钤印（收入藏印）"),
            Template = MakeBareButtonTemplate()
        };
        AutomationProperties.SetName(sealBtn, (isStarred ? "取消藏印 " : "钤印 ") + spoken);
        sealBtn.Click += (_, _) =>
        {
            if (selecting)
            {
                if (!selected.Remove(photo.Id)) selected.Add(photo.Id);
                UpdateBatchBar();
                RefreshWallStates();
            }
            else
            {
                ToggleFavoriteRequested?.Invoke(photo);
            }
        };
        frameGrid.Children.Add(sealBtn);
        root.Children.Add(frameGrid);

        // Off-image Exhibition Label (展签) strictly below image
        var labelStack = new StackPanel { Margin = new Thickness(0, 8, 0, 0), IsHitTestVisible = false };
        var titleBlock = new TextBlock
        {
            Text = cleanTitle.Length > 0 ? $"{plateLabel} · {cleanTitle}" : plateLabel,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        titleBlock.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        titleBlock.Opacity = 0.86;

        var dateBlock = new TextBlock
        {
            Text = photo.Added.ToString("yyyy.MM"),
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0)
        };
        dateBlock.SetResourceReference(TextBlock.FontFamilyProperty, "LatinFont");
        dateBlock.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        labelStack.Children.Add(titleBlock);
        labelStack.Children.Add(dateBlock);
        root.Children.Add(labelStack);

        void SyncHover()
        {
            bool hot = frameGrid.IsMouseOver || hit.IsKeyboardFocused || sealBtn.IsKeyboardFocused;
            border.Opacity = isSealed && selecting ? 0.95 : hot ? 0.85 : 0;
            titleBlock.Opacity = hot ? 1.0 : 0.84;
            sealBtn.Opacity = isSealed ? 1.0 : hot || selecting ? 0.85 : 0.0;
            sealBtn.IsHitTestVisible = isSealed || hot || selecting;
        }

        frameGrid.MouseEnter += (_, _) => SyncHover();
        frameGrid.MouseLeave += (_, _) => SyncHover();
        hit.IsKeyboardFocusedChanged += (_, _) => SyncHover();
        sealBtn.IsKeyboardFocusedChanged += (_, _) => SyncHover();
        SyncHover();

        _ = LoadImageAsync();
        async Task LoadImageAsync()
        {
            try
            {
                int targetEdge = slot.Width > 540 ? 960 : 620;
                var bmp = await Pictures.Read(photo, targetEdge, true, token);
                if (!token.IsCancellationRequested) image.Source = bmp;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }

        return root;
    }

    private static ControlTemplate MakeBareButtonTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        template.VisualTree = presenter;
        return template;
    }

    private void RefreshWallStates()
    {
        ClearWallVisible();
        RenderVisibleWall();
    }

    private void RenderColophon()
    {
        var ordered = allPhotos.OrderByDescending(p => p.Added).ToList();
        int favCount = allPhotos.Count(p => prefs.Favorites.Contains(p.Id));
        var topTags = allPhotos.SelectMany(p => prefs.GetTags(p.Id))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(5)
            .Select(g => g.Key)
            .ToArray();

        ColophonEdition.Text = ordered.Count > 0
            ? $"{YozakuraEditorial.ChineseYear(ordered[0].Added.Year)} 年 · {YozakuraEditorial.ChineseMonth(ordered[0].Added.Month)}"
            : $"{YozakuraEditorial.ChineseYear(DateTime.Now.Year)} 年";
        ColophonCountLine.Text = $"收录 {allPhotos.Count} 幅 · 藏印 {favCount} 枚";
        if (heroPhoto != null)
        {
            string coverTitle = YozakuraEditorial.CleanTitle(heroPhoto, 1);
            ColophonCoverLine.Text = coverTitle.Length > 0 ? $"封面  PLATE 001 · {coverTitle}" : "封面  PLATE 001";
        }
        else
        {
            ColophonCoverLine.Text = "封面  待选";
        }
        ColophonTagsLine.Text = topTags.Length > 0 ? "题签  " + string.Join(" · ", topTags) : "题签  暂无";
        ColophonSourceLine.Text = currentIsGallery
            ? "藏品来源  生图工作台画廊"
            : $"藏品来源  {new DirectoryInfo(currentRoot).Name}";
        ColophonSourceLine.ToolTip = currentRoot;
        ColophonNumber.Text = $"No. 001 / {allPhotos.Count:000}";
        PetalsToggleBtn.Content = prefs.PetalsEnabled ? "开启" : "静置";

        ColophonYozakuraBtn.Tag = Theme.IsYozakura ? "active" : "";
        ColophonSakuraBtn.Tag = Theme.IsAnime ? "active" : "";
        ColophonNightBtn.Tag = !Theme.IsYozakura && !Theme.IsAnime ? "active" : "";
    }

    // --- Navigation & Interaction Handlers ---
    private void GoCoverClick(object s, RoutedEventArgs e) => NavigateTo(PageMode.Cover);
    private void GoRecentClick(object s, RoutedEventArgs e) => NavigateTo(PageMode.Recent);
    private void GoChaptersClick(object s, RoutedEventArgs e) => NavigateTo(PageMode.Chapters);
    private void GoColophonClick(object s, RoutedEventArgs e) => NavigateTo(PageMode.Colophon);

    private void GoSealedWallClick(object s, RoutedEventArgs e)
    {
        indexStarredOnly = true;
        indexTag = null;
        indexShape = indexOrder = 0;
        indexFormat = "";
        IndexSearchInput.Clear();
        indexFilterActive = true;
        NavigateTo(PageMode.Wall);
    }

    private void CoverHeroClick(object s, RoutedEventArgs e)
    {
        if (heroPhoto != null)
            OpenPhotoRequested?.Invoke(heroPhoto, allPhotos.OrderByDescending(p => p.Added).ToList());
    }

    private void CoverRecentClick(object s, RoutedEventArgs e)
    {
        if (s is Button { DataContext: RecentRow row })
            OpenPhotoRequested?.Invoke(row.Photo, allPhotos.OrderByDescending(p => p.Added).ToList());
    }

    private void ChapterCardClick(object s, RoutedEventArgs e)
    {
        if (s is Button { DataContext: ChapterCardModel card })
        {
            indexFilterActive = false;
            NavigateTo(PageMode.Wall, card.Chapter);
        }
    }

    private void WallScrolled(object s, ScrollChangedEventArgs e) => ScheduleWallRender();
    private void WallSized(object s, SizeChangedEventArgs e) => ScheduleWallRender();

    // --- Spine Skin Switcher ---
    private void SkinMenuClick(object s, RoutedEventArgs e)
    {
        var menu = new ContextMenu
        {
            PlacementTarget = SpineSkinButton,
            Placement = PlacementMode.Right,
            Background = Theme.Brush("Surface"),
            BorderBrush = Theme.Brush("GoldLine"),
            BorderThickness = new Thickness(1)
        };

        void AddSkin(string label, string key, bool isCurrent, string id)
        {
            var item = new MenuItem { Header = label, IsChecked = isCurrent };
            AutomationProperties.SetAutomationId(item, id);
            item.Click += (_, _) => ChangeThemeRequested?.Invoke(key);
            menu.Items.Add(item);
        }

        AddSkin("夜樱 · 私人画集", Theme.Yozakura, Theme.IsYozakura, "YozakuraSkinYozakura");
        AddSkin("樱花 · 和纸画册", Theme.Sakura, Theme.IsAnime, "YozakuraSkinSakura");
        AddSkin("夜幕 · 午夜美术馆", Theme.Night, !Theme.IsAnime && !Theme.IsYozakura, "YozakuraSkinNight");
        menu.IsOpen = true;
    }

    private void SkinYozakuraClick(object s, RoutedEventArgs e) => ChangeThemeRequested?.Invoke(Theme.Yozakura);
    private void SkinSakuraClick(object s, RoutedEventArgs e) => ChangeThemeRequested?.Invoke(Theme.Sakura);
    private void SkinNightClick(object s, RoutedEventArgs e) => ChangeThemeRequested?.Invoke(Theme.Night);

    // --- 校阅 Selection Mode ---
    private void ToggleSelectClick(object s, RoutedEventArgs e) => SetSelecting(!selecting);
    private void CancelSelectClick(object s, RoutedEventArgs e) => SetSelecting(false);

    private void SetSelecting(bool active)
    {
        selecting = active;
        selected.Clear();
        YozakuraBatchInput.Clear();
        WallSelectBtn.Content = active ? "完成校阅" : "校阅";
        WallSelectBtn.Tag = active ? "active" : "";
        YozakuraBatchBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        UpdateBatchBar();
        if (mode is PageMode.Recent or PageMode.Wall) RefreshWallStates();
    }

    private void BatchInputChanged(object s, TextChangedEventArgs e) => UpdateBatchBar();

    private void UpdateBatchBar()
    {
        YozakuraSelectedCount.Text = $"已选 {selected.Count} 幅";
        YozakuraBatchHint.Visibility = YozakuraBatchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        YozakuraBatchApplyBtn.IsEnabled = selected.Count > 0 && !string.IsNullOrWhiteSpace(YozakuraBatchInput.Text);
        YozakuraBatchSealBtn.IsEnabled = selected.Count > 0;
    }

    private void BatchApplyClick(object s, RoutedEventArgs e)
    {
        if (BatchTagRequested == null || selected.Count == 0) return;
        string[] additions = YozakuraBatchInput.Text.Split([',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (additions.Length == 0) return;

        var (ok, before, after) = BatchTagRequested(selected.ToList(), additions);
        if (!ok)
        {
            ShowNotice("题签未能写入磁盘，请稍后重试");
            return;
        }
        undoTags = before;
        afterTags = after;
        SetSelecting(false);
        ShowNotice($"已为 {before?.Count ?? 0} 幅作品题签", canUndo: true);
    }

    private void BatchSealClick(object s, RoutedEventArgs e)
    {
        if (BatchSealRequested == null || selected.Count == 0) return;
        int added = 0;
        foreach (var id in selected.ToList())
        {
            if (BatchSealRequested(id)) added++;
        }
        SetSelecting(false);
        ShowNotice(added > 0 ? $"已钤印 {added} 幅作品" : "所选作品均已收入藏印");
    }

    // --- 索引 Index Overlay ---
    public void OpenIndex()
    {
        RebuildIndexLinks();
        IndexOverlay.Visibility = Visibility.Visible;
        IndexSearchInput.Focus();
        IndexSearchInput.SelectAll();
    }

    private void OpenIndexClick(object s, RoutedEventArgs e) => OpenIndex();
    private void CloseIndexClick(object s, RoutedEventArgs e) => IndexOverlay.Visibility = Visibility.Collapsed;

    private void IndexSearchChanged(object s, TextChangedEventArgs e)
    {
        IndexSearchHint.Visibility = IndexSearchInput.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden;
        UpdateIndexCount();
    }

    private void UpdateIndexCount()
    {
        int count = ComputeFilteredPhotos().Count;
        IndexMatchCount.Text = $"共 {count} 幅 · {DescribeIndexConditions()}";
        ApplyIndexBtn.IsEnabled = count > 0;
    }

    /// <summary>Human-readable summary of the active index conditions, used by the sheet and the wall.</summary>
    private string DescribeIndexConditions()
    {
        var parts = new List<string>();
        if (indexStarredOnly) parts.Add("仅藏印");
        if (indexTag != null) parts.Add($"题签「{indexTag}」");
        if (indexShape != 0) parts.Add(indexShape switch { 1 => "横屏", 2 => "竖屏", _ => "方形" });
        if (indexFormat.Length > 0) parts.Add(indexFormat);
        if (indexOrder != 0) parts.Add(indexOrder switch { 1 => "最早", 2 => "像素", 3 => "题名", _ => "" });
        string query = IndexSearchInput.Text.Trim();
        if (query.Length > 0) parts.Add($"检索「{query}」");
        parts.RemoveAll(string.IsNullOrEmpty);
        return parts.Count > 0 ? string.Join(" · ", parts) : "全部";
    }

    private void RebuildIndexLinks()
    {
        void BuildRow(WrapPanel panel, IReadOnlyList<(string Label, bool Active, Action OnClick)> items)
        {
            panel.Children.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                var (label, active, onClick) = items[i];
                var btn = new Button
                {
                    Style = (Style)FindResource("EditorialTextButton"),
                    Content = label,
                    Tag = active ? "active" : "",
                    FontSize = 13,
                    Margin = new Thickness(0, 0, 6, 4)
                };
                btn.Click += (_, _) => { onClick(); RebuildIndexLinks(); UpdateIndexCount(); };
                panel.Children.Add(btn);
                if (i + 1 < items.Count)
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = "·",
                        Foreground = Theme.Brush("Muted"),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 6, 4)
                    });
                }
            }
        }

        BuildRow(IndexStarLinks,
        [
            ("全部", !indexStarredOnly, () => indexStarredOnly = false),
            ("仅藏印", indexStarredOnly, () => indexStarredOnly = true)
        ]);

        string[] shapes = ["全部", "横屏", "竖屏", "方形"];
        BuildRow(IndexShapeLinks, shapes.Select((label, idx) => (label, indexShape == idx, (Action)(() => indexShape = idx))).ToList());

        var formats = new[] { "" }.Concat(allPhotos.Select(p => p.Format).Distinct().Order()).ToArray();
        BuildRow(IndexFormatLinks, formats.Select(fmt => (fmt == "" ? "全部" : fmt, indexFormat == fmt, (Action)(() => indexFormat = fmt))).ToList());

        string[] orders = ["最新", "最早", "像素", "题名"];
        BuildRow(IndexOrderLinks, orders.Select((label, idx) => (label, indexOrder == idx, (Action)(() => indexOrder = idx))).ToList());

        var tags = allPhotos.SelectMany(p => prefs.GetTags(p.Id))
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(t => t, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var tagItems = new List<(string, bool, Action)> { ("全部", indexTag == null, () => indexTag = null) };
        tagItems.AddRange(tags.Select(t => (t, string.Equals(indexTag, t, StringComparison.OrdinalIgnoreCase), (Action)(() => indexTag = t))));
        BuildRow(IndexTagLinks, tagItems);

        UpdateIndexCount();
    }

    private void ResetIndexClick(object s, RoutedEventArgs e)
    {
        indexStarredOnly = false;
        indexShape = indexOrder = 0;
        indexFormat = "";
        indexTag = null;
        IndexSearchInput.Clear();
        indexFilterActive = false;
        if (IndexOverlay.Visibility == Visibility.Visible) RebuildIndexLinks();
        else NavigateTo(PageMode.Wall, activeChapter);
    }

    private void ApplyIndexClick(object s, RoutedEventArgs e)
    {
        IndexOverlay.Visibility = Visibility.Collapsed;
        indexFilterActive = true;
        activeChapter = null;
        NavigateTo(PageMode.Wall);
    }

    // --- Inline Source & Colophon Actions ---
    private void ToggleInlineSourceClick(object s, RoutedEventArgs e)
    {
        InlineFolderError.Visibility = Visibility.Collapsed;
        InlineFolderInput.Text = prefs.Folder ?? "";
        InlineSourceBox.Visibility = InlineSourceBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (InlineSourceBox.Visibility == Visibility.Visible) InlineFolderInput.Focus();
    }

    private void InlineUseGalleryClick(object s, RoutedEventArgs e)
    {
        InlineSourceBox.Visibility = Visibility.Collapsed;
        ChangeSourceRequested?.Invoke(null);
    }

    private void InlineBrowseClick(object s, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "选择藏品文件夹" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true) InlineFolderInput.Text = picker.FolderName;
    }

    private void InlineUseFolderClick(object s, RoutedEventArgs e)
    {
        var path = InlineFolderInput.Text.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(path) || !Directory.Exists(path))
        {
            InlineFolderError.Text = "找不到这个文件夹，请输入完整路径或点击浏览。";
            InlineFolderError.Visibility = Visibility.Visible;
            InlineFolderInput.Focus();
            return;
        }
        InlineSourceBox.Visibility = Visibility.Collapsed;
        ChangeSourceRequested?.Invoke(Path.GetFullPath(path));
    }

    private void TogglePetalsClick(object s, RoutedEventArgs e)
    {
        bool next = !prefs.PetalsEnabled;
        AmbientPetals.Active = next;
        PetalsToggleBtn.Content = next ? "开启" : "静置";
        ChangePetalsRequested?.Invoke(next);
    }

    private void EmptyActionClick(object s, RoutedEventArgs e) => NavigateTo(PageMode.Colophon);

    // --- Notice & Undo ---
    public void ShowNotice(string text, bool canUndo = false)
    {
        YozakuraNoticeText.Text = text;
        YozakuraUndoBtn.Visibility = canUndo ? Visibility.Visible : Visibility.Collapsed;
        YozakuraNotice.Visibility = Visibility.Visible;
    }

    private void DismissNoticeClick(object s, RoutedEventArgs e) => YozakuraNotice.Visibility = Visibility.Collapsed;

    private void UndoClick(object s, RoutedEventArgs e)
    {
        if (undoTags == null || afterTags == null) return;
        UndoTagsRequested?.Invoke(undoTags, afterTags);
        undoTags = afterTags = null;
        YozakuraNotice.Visibility = Visibility.Collapsed;
    }

    public bool HandleKey(KeyEventArgs e)
    {
        if (IndexOverlay.Visibility == Visibility.Visible && e.Key == Key.Escape)
        {
            IndexOverlay.Visibility = Visibility.Collapsed;
            e.Handled = true;
            return true;
        }
        if (selecting && e.Key == Key.Escape)
        {
            SetSelecting(false);
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenIndex();
            e.Handled = true;
            return true;
        }
        return false;
    }
}
