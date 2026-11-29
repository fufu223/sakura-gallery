using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PrismShelf.Atelier;

/// <summary>
/// 映集画集私人艺术藏馆主窗口。采用左侧一级导轨 + 顶部分路由标签（展厅 / 典藏目录 / 我的收藏 / 灵感探索），
/// 默认使用日系晴空蓝白外观，支持一键切换星夜展厅深色模式、交错画框与斜切透卡两种艺术墙排版。
/// </summary>
public partial class AtelierWindow : Window
{
    private const string DefaultDataset = @"F:\DSH\workspace\datasets";
    private const int PageStep = 60;

    private enum GalleryRoute
    {
        Exhibition,
        Collections,
        Favorites,
        Explore,
    }

    private readonly AtelierStore store;
    private readonly DispatcherTimer resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly bool cliOverride;
    private readonly Random rng = new();

    private string currentDirectory = "";
    private bool includeAllRatings;
    private bool lightTheme;
    private bool celWallMode;
    private bool showAllExploreTags;
    private GalleryRoute currentRoute = GalleryRoute.Exhibition;
    private string activeThemeId = "all";
    private string activeCollectionKind = "全部";
    private string activeShelf = "全部珍藏";
    private string activeArtist = "";
    private string activeExploreTag = "";
    private string activeSearchFilter = "";
    private int exhibitionLimit = PageStep;
    private int exploreLimit = PageStep;
    private int shuffleSeed;
    private bool isHeaderScrolled;

    private AtelierCollection fullCollection = AtelierCollection.Empty;
    private AtelierChapter? openChapter;
    private CancellationTokenSource? scanToken;

    public AtelierWindow(string? initialDirectory = null, double? width = null, double? height = null)
    {
        InitializeComponent();
        if (width is > 400) Width = width.Value;
        if (height is > 300) Height = height.Value;

        store = new AtelierStore();
        includeAllRatings = store.IncludeAllRatings;
        lightTheme = store.LightTheme;
        celWallMode = store.CelWallMode;

        if (initialDirectory is not null)
        {
            cliOverride = true;
            currentDirectory = initialDirectory;
        }
        else if (!string.IsNullOrWhiteSpace(store.Directory))
        {
            currentDirectory = store.Directory;
        }
        else if (Directory.Exists(DefaultDataset))
        {
            currentDirectory = DefaultDataset;
        }

        PieceTile.FavoriteLookup = p => store.IsFavorite(p);
        Lightbox.SetStore(store);
        Lightbox.FavoriteChanged += (_, _) => OnFavoritesMutated();
        Lightbox.TagRequested += (_, tag) => JumpToExploreTag(tag);

        InitVectorChrome();
        ApplyTheme(lightTheme);

        resizeTimer.Tick += (_, _) =>
        {
            resizeTimer.Stop();
            RebuildActiveRoute(preserveScroll: true);
        };

        AddHandler(AtelierEvents.OpenEvent, new EventHandler<AtelierEventArgs>(OnPieceOpen));
        AddHandler(AtelierEvents.FavoriteEvent, new EventHandler<AtelierEventArgs>(OnPieceFavorite));
        RouteHost.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(RouteScrollChanged));
        PreviewKeyDown += WindowPreviewKeyDown;
        SizeChanged += (_, _) =>
        {
            if (IsLoaded && fullCollection.Chapters.Count > 0)
            {
                resizeTimer.Stop();
                resizeTimer.Start();
            }
        };
        Loaded += async (_, _) =>
        {
            UpdateDrawerControls();
            await LoadDirectoryAsync(currentDirectory);
        };
        Closed += (_, _) => CancelScan();
    }

    private void InitVectorChrome()
    {
        RailBrandIcon.Data = AtelierIcons.BrandEmblem;
        RailGalleryIcon.Data = AtelierIcons.NavExhibition;
        RailAnimeIcon.Data = AtelierIcons.NavAnime;
        RailNovelIcon.Data = AtelierIcons.NavNovel;
        RailMusicIcon.Data = AtelierIcons.NavMusic;
        RailShuffleIcon.Data = AtelierIcons.Shuffle;
        RailFolderIcon.Data = AtelierIcons.Folder;

        TabExhibitionIcon.Data = AtelierIcons.Sparkle;
        TabCollectionsIcon.Data = AtelierIcons.NavCollections;
        TabFavoritesIcon.Data = AtelierIcons.HeartFilled;
        TabExploreIcon.Data = AtelierIcons.NavExplore;

        TopSearchIcon.Data = AtelierIcons.Search;
        SearchClearIcon.Data = AtelierIcons.CloseCross;
        HeaderStatusClearIcon.Data = AtelierIcons.CloseCross;
        WinMinIcon.Data = AtelierIcons.WinMin;
        WinMaxIcon.Data = AtelierIcons.WinMax;
        WinCloseIcon.Data = AtelierIcons.CloseCross;
        DetailBackIcon.Data = AtelierIcons.BackArrow;
        DrawerCloseBtn.Content = AtelierIcons.CreateIcon(AtelierIcons.CloseCross, 14, null, null, 1.8);
        DrawerCloseBtn.SetResourceReference(Control.ForegroundProperty, "InkSecondary");
    }

    private void ApplyTheme(bool light)
    {
        lightTheme = light;
        if (light)
        {
            Resources["CanvasBg"] = Frozen(Color.FromRgb(0xF4, 0xF8, 0xFD));
            Resources["RailBg"] = Frozen(Color.FromRgb(0xFA, 0xFC, 0xFF));
            Resources["CardBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["CardSoftBg"] = Frozen(Color.FromRgb(0xE6, 0xF0, 0xFC));
            Resources["Hairline"] = Frozen(Color.FromRgb(0xDC, 0xE7, 0xF5));
            Resources["InkPrimary"] = Frozen(Color.FromRgb(0x1E, 0x2D, 0x42));
            Resources["InkSecondary"] = Frozen(Color.FromRgb(0x4D, 0x60, 0x7B));
            Resources["InkMuted"] = Frozen(Color.FromRgb(0x7B, 0x8F, 0xA9));
            Resources["HoverSurface"] = Frozen(Color.FromArgb(0x10, 0x1E, 0x2D, 0x42));
            Resources["PillStripBg"] = Frozen(Color.FromRgb(0xEB, 0xF2, 0xFC));
            Resources["InputBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["DrawerBg"] = Frozen(Color.FromArgb(0xFC, 0xFF, 0xFF, 0xFF));
            Resources["BrandBlue"] = Frozen(Color.FromRgb(0x32, 0x7F, 0xEA));
            Resources["BrandSky"] = Frozen(Color.FromRgb(0x62, 0xA8, 0xF5));
            Resources["BrandTint"] = Frozen(Color.FromRgb(0xE6, 0xF0, 0xFC));
            Resources["HeaderBg"] = Frozen(Color.FromArgb(0xEC, 0xF8, 0xFB, 0xFF));
            Resources["HeaderScrolledBg"] = Frozen(Color.FromRgb(0xFA, 0xFC, 0xFF));
            Resources["HeaderBorderBrush"] = Frozen(Color.FromRgb(0xD4, 0xE3, 0xF6));
            Resources["NavDockBg"] = Frozen(Color.FromRgb(0xE7, 0xF0, 0xFC));
            Resources["NavActiveBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["NavActiveBorder"] = Frozen(Color.FromRgb(0xCF, 0xE0, 0xF6));
            Resources["SearchBg"] = Frozen(Color.FromRgb(0xED, 0xF4, 0xFC));
            Resources["SearchFocusBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["KeycapBg"] = Frozen(Color.FromRgb(0xDF, 0xEB, 0xFA));
            Resources["DropdownBg"] = Frozen(Color.FromArgb(0xFC, 0xFF, 0xFF, 0xFF));
            Resources["HeaderShadowStartColor"] = Color.FromArgb(0x1E, 0x1E, 0x2D, 0x42);
            Resources["HeaderShadowMidColor"] = Color.FromArgb(0x08, 0x1E, 0x2D, 0x42);
            AmbientImage.Opacity = 0.14;
            RailThemeIcon.Data = AtelierIcons.Moon;
            RailThemeLabel.Text = "星夜";
        }
        else
        {
            Resources["CanvasBg"] = Frozen(Color.FromRgb(0x0C, 0x11, 0x1E));
            Resources["RailBg"] = Frozen(Color.FromRgb(0x10, 0x17, 0x28));
            Resources["CardBg"] = Frozen(Color.FromRgb(0x15, 0x1E, 0x33));
            Resources["CardSoftBg"] = Frozen(Color.FromRgb(0x1C, 0x2A, 0x45));
            Resources["Hairline"] = Frozen(Color.FromRgb(0x22, 0x32, 0x4F));
            Resources["InkPrimary"] = Frozen(Color.FromRgb(0xEF, 0xF4, 0xFC));
            Resources["InkSecondary"] = Frozen(Color.FromRgb(0xB8, 0xC7, 0xDE));
            Resources["InkMuted"] = Frozen(Color.FromRgb(0x77, 0x8B, 0xA8));
            Resources["HoverSurface"] = Frozen(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            Resources["PillStripBg"] = Frozen(Color.FromRgb(0x13, 0x1C, 0x30));
            Resources["InputBg"] = Frozen(Color.FromRgb(0x15, 0x1E, 0x33));
            Resources["DrawerBg"] = Frozen(Color.FromArgb(0xF6, 0x10, 0x17, 0x28));
            Resources["BrandBlue"] = Frozen(Color.FromRgb(0x62, 0xA8, 0xF5));
            Resources["BrandSky"] = Frozen(Color.FromRgb(0x62, 0xA8, 0xF5));
            Resources["BrandTint"] = Frozen(Color.FromRgb(0x1C, 0x2F, 0x4E));
            Resources["HeaderBg"] = Frozen(Color.FromArgb(0xE6, 0x0F, 0x17, 0x28));
            Resources["HeaderScrolledBg"] = Frozen(Color.FromArgb(0xF7, 0x0E, 0x15, 0x26));
            Resources["HeaderBorderBrush"] = Frozen(Color.FromRgb(0x23, 0x34, 0x52));
            Resources["NavDockBg"] = Frozen(Color.FromRgb(0x15, 0x1F, 0x35));
            Resources["NavActiveBg"] = Frozen(Color.FromRgb(0x21, 0x33, 0x56));
            Resources["NavActiveBorder"] = Frozen(Color.FromRgb(0x36, 0x55, 0x88));
            Resources["SearchBg"] = Frozen(Color.FromRgb(0x15, 0x1F, 0x35));
            Resources["SearchFocusBg"] = Frozen(Color.FromRgb(0x1A, 0x28, 0x45));
            Resources["KeycapBg"] = Frozen(Color.FromRgb(0x1E, 0x2D, 0x4B));
            Resources["DropdownBg"] = Frozen(Color.FromArgb(0xFA, 0x12, 0x1B, 0x2E));
            Resources["HeaderShadowStartColor"] = Color.FromArgb(0x52, 0x04, 0x08, 0x14);
            Resources["HeaderShadowMidColor"] = Color.FromArgb(0x1A, 0x04, 0x08, 0x14);
            AmbientImage.Opacity = 0.26;
            RailThemeIcon.Data = AtelierIcons.Sun;
            RailThemeLabel.Text = "晴空";
        }

        UpdateSearchCapsuleAppearance(SearchBox.IsKeyboardFocused);
        UpdateHeaderChromeState();
    }

    private async Task LoadDirectoryAsync(string directory)
    {
        CancelScan();
        currentDirectory = directory.Trim();
        UpdateDrawerControls();

        if (currentDirectory.Length == 0 || !Directory.Exists(currentDirectory))
        {
            fullCollection = AtelierCollection.Empty;
            ShowEmptyState(currentDirectory.Length > 0 ? $"未能访问目录：{currentDirectory}" : null);
            return;
        }

        LoadingText.Text = "正在唤醒藏馆图库…";
        LoadingBanner.Visibility = Visibility.Visible;
        EmptyStage.Visibility = Visibility.Collapsed;

        var token = (scanToken = new CancellationTokenSource()).Token;
        var ratings = includeAllRatings ? AtelierCatalog.AllRatings : AtelierCatalog.DefaultRatings;
        try
        {
            var result = await AtelierCatalog.LoadAsync(currentDirectory, ratings, token);
            if (token.IsCancellationRequested) return;
            LoadingBanner.Visibility = Visibility.Collapsed;
            fullCollection = result;
            if (fullCollection.Chapters.Count == 0)
            {
                ShowEmptyState("当前目录内没有可展示的图片。你可以重新选择目录或切换分级条件。");
                return;
            }

            store.EnsureSeeded(fullCollection);
            activeThemeId = "all";
            activeCollectionKind = "全部";
            activeArtist = "";
            activeExploreTag = "";
            activeSearchFilter = "";
            exhibitionLimit = PageStep;
            exploreLimit = PageStep;
            openChapter = null;

            EmptyStage.Visibility = Visibility.Collapsed;
            UpdateFavBadge();
            UpdateHeaderStatus();
            SwitchRoute(currentRoute);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LoadingBanner.Visibility = Visibility.Collapsed;
            fullCollection = AtelierCollection.Empty;
            ShowEmptyState($"读取目录时出现问题：{error.Message}");
        }
    }

    private void ShowEmptyState(string? message)
    {
        ExhibitionList.ItemsSource = null;
        CollectionsList.ItemsSource = null;
        FavoritesList.ItemsSource = null;
        ExploreList.ItemsSource = null;
        ExhibitionList.Visibility = Visibility.Collapsed;
        CollectionsView.Visibility = Visibility.Collapsed;
        FavoritesView.Visibility = Visibility.Collapsed;
        ExploreView.Visibility = Visibility.Collapsed;
        EmptyBody.Text = message ?? "选择一个本地图片目录或数据集。映集将以只读方式呈现，为你搭建专属的二次元艺术藏馆。";
        EmptyStage.Visibility = Visibility.Visible;
        UpdateFavBadge();
    }

    private void SwitchRoute(GalleryRoute route)
    {
        CloseSearchDropdown();
        currentRoute = route;
        RouteExhibitionBtn.Tag = route == GalleryRoute.Exhibition ? "active" : null;
        RouteCollectionsBtn.Tag = route == GalleryRoute.Collections ? "active" : null;
        RouteFavoritesBtn.Tag = route == GalleryRoute.Favorites ? "active" : null;
        RouteExploreBtn.Tag = route == GalleryRoute.Explore ? "active" : null;

        if (fullCollection.Chapters.Count == 0) return;
        EmptyStage.Visibility = Visibility.Collapsed;
        ExhibitionList.Visibility = route == GalleryRoute.Exhibition ? Visibility.Visible : Visibility.Collapsed;
        CollectionsView.Visibility = route == GalleryRoute.Collections ? Visibility.Visible : Visibility.Collapsed;
        FavoritesView.Visibility = route == GalleryRoute.Favorites ? Visibility.Visible : Visibility.Collapsed;
        ExploreView.Visibility = route == GalleryRoute.Explore ? Visibility.Visible : Visibility.Collapsed;

        RebuildActiveRoute(preserveScroll: false);
        Dispatcher.InvokeAsync(RefreshHeaderTransition, DispatcherPriority.Loaded);
    }

    private void RebuildActiveRoute(bool preserveScroll)
    {
        if (fullCollection.Chapters.Count == 0) return;
        switch (currentRoute)
        {
            case GalleryRoute.Exhibition:
                RebuildExhibition(preserveScroll);
                break;
            case GalleryRoute.Collections:
                if (openChapter is not null) RebuildCollectionDetail();
                else RebuildCollectionsGrid();
                break;
            case GalleryRoute.Favorites:
                RebuildFavorites();
                break;
            case GalleryRoute.Explore:
                RebuildExplore();
                break;
        }
    }

    private double WorkspaceInnerWidth(out double margin)
    {
        margin = 24;
        double hostWidth = RouteHost.ActualWidth > 200 ? RouteHost.ActualWidth : Math.Max(700, ActualWidth - 76);
        return Math.Max(460, hostWidth - margin * 2 - 8);
    }

    private void RebuildExhibition(bool preserveScroll)
    {
        double inner = WorkspaceInnerWidth(out double margin);
        double offset = preserveScroll ? (GetScroller(ExhibitionList)?.VerticalOffset ?? 0) : 0;

        var items = new List<FlowItem>();
        string query = activeSearchFilter;
        bool showHero = query.Length == 0;
        if (showHero && fullCollection.Featured.Count > 0)
        {
            items.Add(new HeroFlowItem
            {
                Height = fullCollection.PieceCount <= 6 ? 336 : 418,
                Margin = margin,
                Slides = fullCollection.Featured,
            });
        }

        if (showHero && fullCollection.Themes.Count > 0)
        {
            var allCover = fullCollection.Featured.FirstOrDefault()?.Piece ?? fullCollection.AllPieces[0];
            var cards = new List<AtelierThemeCardModel>
            {
                new("all", "全部展品", "", "#327FEA", allCover, fullCollection.PieceCount, activeThemeId == "all"),
            };
            foreach (var t in fullCollection.Themes)
            {
                cards.Add(new AtelierThemeCardModel(t.Id, t.Title, "", t.AccentHex, t.Cover, t.Pieces.Count, activeThemeId == t.Id));
            }

            items.Add(new ThemeStripItem { Margin = margin, Cards = cards });
        }

        var (wallTitle, basePieces) = ResolveExhibitionPieces();
        var filtered = ApplySearch(basePieces, query);
        if (shuffleSeed > 0) filtered = ShufflePieces(filtered, shuffleSeed);

        items.Add(new WallToolbarItem
        {
            Height = 54,
            Margin = margin,
            Title = query.Length > 0 ? $"检索：{query}" : wallTitle,
            Count = filtered.Count,
            CelMode = celWallMode,
        });

        items.AddRange(AtelierWallBuilder.BuildWall(filtered, inner, margin, celWallMode, exhibitionLimit));
        ExhibitionList.ItemsSource = items;

        if (preserveScroll && offset > 0)
        {
            Dispatcher.InvokeAsync(() => GetScroller(ExhibitionList)?.ScrollToVerticalOffset(offset), DispatcherPriority.Loaded);
        }
        else if (!preserveScroll)
        {
            Dispatcher.InvokeAsync(() => GetScroller(ExhibitionList)?.ScrollToVerticalOffset(0), DispatcherPriority.Loaded);
        }
    }

    private (string Title, IReadOnlyList<AtelierPiece> Pieces) ResolveExhibitionPieces()
    {
        if (activeThemeId != "all" && fullCollection.Themes.FirstOrDefault(t => t.Id == activeThemeId) is { } theme)
        {
            return (theme.Title, theme.Pieces);
        }

        return ("视觉艺术墙", fullCollection.AllPieces);
    }

    private void RebuildCollectionsGrid()
    {
        CollectionsGridHost.Visibility = Visibility.Visible;
        CollectionDetailHost.Visibility = Visibility.Collapsed;

        CollectionKindsPanel.Children.Clear();
        var kinds = new List<string> { "全部" };
        foreach (string k in fullCollection.Chapters.Select(c => c.Kind).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            kinds.Add(k);
        }

        foreach (string kind in kinds)
        {
            string captured = kind;
            var btn = new Button
            {
                Content = kind,
                Style = (Style)Resources["SegmentChipButton"],
                Tag = string.Equals(activeCollectionKind, kind, StringComparison.OrdinalIgnoreCase) ? "active" : null,
                Margin = new Thickness(6, 0, 0, 0),
            };
            AutomationProperties.SetAutomationId(btn, $"CollectionKind_{kind}");
            btn.Click += (_, _) =>
            {
                activeCollectionKind = captured;
                RebuildCollectionsGrid();
            };
            CollectionKindsPanel.Children.Add(btn);
        }

        var chapters = fullCollection.FilterChapters(activeSearchFilter, activeCollectionKind);
        CollectionsSummaryText.Text = $"{chapters.Count} 个系列　·　{chapters.Sum(c => c.Pieces.Count)} 幅作品";

        double inner = WorkspaceInnerWidth(out double margin);
        int columns = inner >= 1220 ? 4 : inner >= 820 ? 3 : 2;
        var rows = new List<CollectionRowItem>();
        for (int i = 0; i < chapters.Count; i += columns)
        {
            var chunk = chapters.Skip(i).Take(columns).Select(c => new CollectionCardModel
            {
                Chapter = c,
                Lead = c.Pieces[0],
                Sub1 = c.Pieces.Count > 1 ? c.Pieces[1] : null,
                Sub2 = c.Pieces.Count > 2 ? c.Pieces[2] : null,
            }).ToList();
            rows.Add(new CollectionRowItem { Margin = margin, Columns = columns, Cards = chunk });
        }

        CollectionsList.ItemsSource = rows;
        Dispatcher.InvokeAsync(RefreshHeaderTransition, DispatcherPriority.Loaded);
    }

    private void RebuildCollectionDetail()
    {
        if (openChapter is null)
        {
            RebuildCollectionsGrid();
            return;
        }

        CollectionsGridHost.Visibility = Visibility.Collapsed;
        CollectionDetailHost.Visibility = Visibility.Visible;
        DetailEyebrow.Text = $"{openChapter.Numeral} · {openChapter.Kind}";
        DetailTitle.Text = openChapter.Title;
        DetailByline.Text = openChapter.Byline;

        double inner = WorkspaceInnerWidth(out double margin);
        CollectionDetailList.ItemsSource = AtelierWallBuilder.BuildWall(openChapter.Pieces, inner, margin, celWallMode, openChapter.Pieces.Count);
        Dispatcher.InvokeAsync(() =>
        {
            GetScroller(CollectionDetailList)?.ScrollToVerticalOffset(0);
            RefreshHeaderTransition();
        }, DispatcherPriority.Loaded);
    }

    private void RebuildFavorites()
    {
        ShelfTabsPanel.Children.Clear();
        var shelves = new List<string> { "全部珍藏" };
        shelves.AddRange(AtelierStore.DefaultShelfNames);

        var byPath = fullCollection.AllPieces.ToDictionary(p => p.FilePath, StringComparer.OrdinalIgnoreCase);
        var allFavs = store.FavoritePaths
            .Select(p => byPath.TryGetValue(p, out var piece) ? piece : null)
            .OfType<AtelierPiece>()
            .ToList();

        foreach (string shelf in shelves)
        {
            string captured = shelf;
            int count = shelf == "全部珍藏"
                ? allFavs.Count
                : allFavs.Count(p => string.Equals(store.GetShelf(p.FilePath), shelf, StringComparison.Ordinal));
            var btn = new Button
            {
                Content = $"{shelf}  {count}",
                Style = (Style)Resources["SegmentChipButton"],
                Tag = string.Equals(activeShelf, shelf, StringComparison.Ordinal) ? "active" : null,
                Margin = new Thickness(6, 0, 0, 0),
            };
            AutomationProperties.SetAutomationId(btn, $"ShelfFilter_{shelf}");
            btn.Click += (_, _) =>
            {
                activeShelf = captured;
                RebuildFavorites();
            };
            ShelfTabsPanel.Children.Add(btn);
        }

        var filtered = allFavs
            .Where(p => activeShelf == "全部珍藏" || string.Equals(store.GetShelf(p.FilePath), activeShelf, StringComparison.Ordinal))
            .ToList();
        filtered = ApplySearch(filtered, activeSearchFilter).ToList();

        FavoritesSummaryText.Text = $"已珍藏 {allFavs.Count} 幅作品 · 当前展示「{activeShelf}」{filtered.Count} 幅";
        if (filtered.Count == 0)
        {
            FavoritesList.ItemsSource = null;
            FavoritesEmpty.Visibility = Visibility.Visible;
            return;
        }

        FavoritesEmpty.Visibility = Visibility.Collapsed;
        double inner = WorkspaceInnerWidth(out double margin);
        FavoritesList.ItemsSource = AtelierWallBuilder.BuildWall(filtered, inner, margin, celWallMode, filtered.Count);
    }

    private void RebuildExplore()
    {
        double inner = WorkspaceInnerWidth(out double margin);
        string query = activeSearchFilter;
        var items = new List<FlowItem>();

        if (fullCollection.Artists.Count > 0)
        {
            items.Add(new ExploreArtistsItem
            {
                Margin = margin,
                Artists = fullCollection.Artists
                    .Select(a => new AtelierArtistChipModel(a.Name, a.Avatar, a.Pieces.Count, string.Equals(a.Name, activeArtist, StringComparison.OrdinalIgnoreCase)))
                    .ToList(),
            });
        }

        if (fullCollection.TopTags.Count > 0)
        {
            var mapped = fullCollection.TopTags
                .Select(t => new AtelierTagChipModel(t.Tag, t.Label, t.Count, string.Equals(t.Tag, activeExploreTag, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            int cap = showAllExploreTags ? mapped.Count : Math.Min(18, mapped.Count);
            items.Add(new ExploreTagsItem
            {
                Margin = margin,
                FeaturedTags = mapped.Take(6).ToList(),
                SecondaryTags = mapped.Skip(6).Take(Math.Max(0, cap - 6)).ToList(),
                HasMoreTags = !showAllExploreTags && mapped.Count > 18,
                ShowAllTags = showAllExploreTags && mapped.Count > 18,
            });
        }

        var filtered = fullCollection.AllPieces.AsEnumerable();
        if (activeArtist.Length > 0)
        {
            filtered = filtered.Where(p => string.Equals(p.Author, activeArtist, StringComparison.OrdinalIgnoreCase));
        }

        if (activeExploreTag.Length > 0)
        {
            filtered = filtered.Where(p => p.Tags.Any(t => string.Equals(t, activeExploreTag, StringComparison.OrdinalIgnoreCase)));
        }

        var result = ApplySearch(filtered.ToList(), query);
        bool hasFilter = activeArtist.Length > 0 || activeExploreTag.Length > 0 || query.Length > 0;
        ExploreResetBtn.Visibility = hasFilter ? Visibility.Visible : Visibility.Collapsed;

        var parts = new List<string>();
        if (activeArtist.Length > 0) parts.Add($"画师：{activeArtist}");
        if (activeExploreTag.Length > 0) parts.Add($"标签：{activeExploreTag.Replace('_', ' ')}");
        if (query.Length > 0) parts.Add($"关键词：{query}");
        ExploreSummaryText.Text = parts.Count > 0
            ? $"{string.Join("　·　", parts)}　（共 {result.Count} 幅）"
            : $"按画师与视觉标签探索全部 {fullCollection.PieceCount} 幅馆藏";

        items.AddRange(AtelierWallBuilder.BuildWall(result, inner, margin, celWallMode, exploreLimit));
        ExploreList.ItemsSource = items;
    }

    private void JumpToExploreTag(string tag)
    {
        activeArtist = "";
        activeExploreTag = tag;
        exploreLimit = PageStep;
        SwitchRoute(GalleryRoute.Explore);
    }

    private static IReadOnlyList<AtelierPiece> ApplySearch(IReadOnlyList<AtelierPiece> source, string query)
    {
        if (query.Length == 0) return source;
        return source
            .Where(p =>
                p.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private static IReadOnlyList<AtelierPiece> ShufflePieces(IReadOnlyList<AtelierPiece> source, int seed)
    {
        var copy = source.ToList();
        var r = new Random(seed);
        for (int i = copy.Count - 1; i > 0; i--)
        {
            int j = r.Next(i + 1);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }

        return copy;
    }

    private void HeroSlideChanged(object? sender, BitmapSource? bmp)
    {
        if (bmp is not null) AmbientImage.Source = bmp;
    }

    private void OnPieceOpen(object? sender, AtelierEventArgs e)
    {
        if (e.Piece is not { } piece || fullCollection.Chapters.Count == 0) return;
        var owner = fullCollection.Chapters.FirstOrDefault(c => c.Pieces.Any(p => string.Equals(p.FilePath, piece.FilePath, StringComparison.OrdinalIgnoreCase)))
            ?? fullCollection.Chapters[0];
        IReadOnlyList<AtelierPiece> sequence = currentRoute switch
        {
            GalleryRoute.Collections when openChapter is not null => openChapter.Pieces,
            GalleryRoute.Exhibition when activeThemeId != "all" && fullCollection.Themes.FirstOrDefault(t => t.Id == activeThemeId) is { } theme => theme.Pieces,
            _ => owner.Pieces,
        };
        Lightbox.Open(piece, sequence, owner);
    }

    private void OnPieceFavorite(object? sender, AtelierEventArgs e)
    {
        if (e.Piece is not { } piece) return;
        store.ToggleFavorite(piece.FilePath);
        OnFavoritesMutated();
    }

    private void OnFavoritesMutated()
    {
        UpdateFavBadge();
        foreach (var tile in FindVisualChildren<PieceTile>(Root)) tile.RefreshFavorite();
        foreach (var hero in FindVisualChildren<AtelierHero>(Root)) hero.RefreshFavorite();
        if (currentRoute == GalleryRoute.Favorites) RebuildFavorites();
    }

    private void UpdateFavBadge()
    {
        if (fullCollection.AllPieces.Count == 0)
        {
            FavCountText.Text = store.FavoritePaths.Count.ToString();
            return;
        }

        var set = new HashSet<string>(fullCollection.AllPieces.Select(p => p.FilePath), StringComparer.OrdinalIgnoreCase);
        FavCountText.Text = store.FavoritePaths.Count(set.Contains).ToString();
    }

    private void ThemeCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string id })
        {
            activeThemeId = id;
            exhibitionLimit = PageStep;
            RebuildExhibition(preserveScroll: false);
        }
    }

    private void WallModeBentoClick(object sender, RoutedEventArgs e)
    {
        if (!celWallMode) return;
        celWallMode = false;
        store.CelWallMode = false;
        RebuildActiveRoute(preserveScroll: true);
    }

    private void WallModeCelClick(object sender, RoutedEventArgs e)
    {
        if (celWallMode) return;
        celWallMode = true;
        store.CelWallMode = true;
        RebuildActiveRoute(preserveScroll: true);
    }

    private void ShuffleClick(object sender, RoutedEventArgs e)
    {
        shuffleSeed = rng.Next(1, int.MaxValue);
        exhibitionLimit = PageStep;
        if (currentRoute != GalleryRoute.Exhibition) SwitchRoute(GalleryRoute.Exhibition);
        else RebuildExhibition(preserveScroll: true);
    }

    private void LoadMoreClick(object sender, RoutedEventArgs e)
    {
        if (currentRoute == GalleryRoute.Explore) exploreLimit += PageStep;
        else exhibitionLimit += PageStep;
        RebuildActiveRoute(preserveScroll: true);
    }

    private void CollectionCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AtelierChapter chapter })
        {
            openChapter = chapter;
            RebuildCollectionDetail();
        }
    }

    private void CollectionBackClick(object sender, RoutedEventArgs e)
    {
        openChapter = null;
        RebuildCollectionsGrid();
    }

    private void DetailOpenFirstClick(object sender, RoutedEventArgs e)
    {
        if (openChapter is { Pieces.Count: > 0 })
        {
            Lightbox.Open(openChapter.Pieces[0], openChapter.Pieces, openChapter);
        }
    }

    private void ArtistChipClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AtelierArtistChipModel artist })
        {
            activeArtist = string.Equals(activeArtist, artist.Name, StringComparison.OrdinalIgnoreCase) ? "" : artist.Name;
            exploreLimit = PageStep;
            RebuildExplore();
        }
    }

    private void ExploreTagClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AtelierTagChipModel tag })
        {
            activeExploreTag = string.Equals(activeExploreTag, tag.Tag, StringComparison.OrdinalIgnoreCase) ? "" : tag.Tag;
            exploreLimit = PageStep;
            RebuildExplore();
        }
    }

    private void ToggleAllTagsClick(object sender, RoutedEventArgs e)
    {
        showAllExploreTags = !showAllExploreTags;
        RebuildExplore();
    }

    private void ExploreResetClick(object sender, RoutedEventArgs e)
    {
        activeArtist = "";
        activeExploreTag = "";
        activeSearchFilter = "";
        SetSearchTextSilently("");
        UpdateHeaderStatus();
        exploreLimit = PageStep;
        RebuildExplore();
    }

    private void BrandClick(object sender, RoutedEventArgs e)
    {
        SwitchRoute(GalleryRoute.Exhibition);
        GetScroller(ExhibitionList)?.ScrollToVerticalOffset(0);
    }

    private void RouteExhibitionClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Exhibition);
    private void RouteCollectionsClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Collections);
    private void RouteFavoritesClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Favorites);
    private void RouteExploreClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Explore);

    private void ThemeToggleClick(object sender, RoutedEventArgs e)
    {
        ApplyTheme(!lightTheme);
        store.LightTheme = lightTheme;
    }

    private void RouteScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer sv && ReferenceEquals(sv, GetActiveScroller()))
        {
            UpdateHeaderTransition(sv.VerticalOffset);
        }
    }

    private void RefreshHeaderTransition() => UpdateHeaderTransition(GetActiveScroller()?.VerticalOffset ?? 0);

    private void UpdateHeaderTransition(double verticalOffset)
    {
        bool scrolled = verticalOffset > 6;
        if (scrolled != isHeaderScrolled)
        {
            isHeaderScrolled = scrolled;
            UpdateHeaderChromeState();
        }

        HeaderTransitionOverlay.Opacity = scrolled ? 1.0 : 0.25;
    }

    private void UpdateHeaderChromeState()
    {
        if (TopHeaderBar is null) return;
        TopHeaderBar.SetResourceReference(Border.BackgroundProperty, isHeaderScrolled ? "HeaderScrolledBg" : "HeaderBg");
        UpdateHeaderStatus();
    }

    private void UpdateHeaderStatus()
    {
        if (HeaderStatusText is null) return;
        if (activeSearchFilter.Length > 0)
        {
            HeaderStatusText.Text = $"筛选：{activeSearchFilter}";
            HeaderStatusClearIcon.Visibility = Visibility.Visible;
            HeaderStatusPill.SetResourceReference(Border.BackgroundProperty, "BrandTint");
            HeaderStatusText.SetResourceReference(TextBlock.ForegroundProperty, "BrandBlue");
        }
        else if (fullCollection.PieceCount > 0)
        {
            HeaderStatusText.Text = $"✦ {fullCollection.PieceCount:N0} 幅馆藏";
            HeaderStatusClearIcon.Visibility = Visibility.Collapsed;
            HeaderStatusPill.SetResourceReference(Border.BackgroundProperty, "NavDockBg");
            HeaderStatusText.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
        }
        else
        {
            HeaderStatusText.Text = "✦ 准备就绪";
            HeaderStatusClearIcon.Visibility = Visibility.Collapsed;
            HeaderStatusPill.SetResourceReference(Border.BackgroundProperty, "NavDockBg");
            HeaderStatusText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
        }
    }

    private void HeaderStatusClick(object sender, RoutedEventArgs e)
    {
        if (activeSearchFilter.Length > 0)
        {
            activeSearchFilter = "";
            SetSearchTextSilently("");
            UpdateHeaderStatus();
            RebuildActiveRoute(preserveScroll: false);
            return;
        }

        FocusSearchAndOpenDropdown();
    }

    private ScrollViewer? GetActiveScroller() => currentRoute switch
    {
        GalleryRoute.Exhibition => GetScroller(ExhibitionList),
        GalleryRoute.Collections => GetScroller(openChapter is not null ? CollectionDetailList : CollectionsList),
        GalleryRoute.Favorites => GetScroller(FavoritesList),
        GalleryRoute.Explore => GetScroller(ExploreList),
        _ => null,
    };

    private void UpdateDrawerControls()
    {
        if (currentDirectory.Length == 0)
        {
            DrawerSourceName.Text = "尚未选择目录";
            DrawerSourcePath.Text = "请选择本地图片文件夹或数据集根目录";
        }
        else
        {
            string name = Path.GetFileName(currentDirectory.TrimEnd('\\', '/'));
            DrawerSourceName.Text = string.IsNullOrEmpty(name) ? currentDirectory : name;
            DrawerSourcePath.Text = currentDirectory;
        }

        RatingSafeBtn.Tag = includeAllRatings ? null : "active";
        RatingAllBtn.Tag = includeAllRatings ? "active" : null;
    }

    private void OpenDrawerClick(object sender, RoutedEventArgs e) => OpenDrawer();
    private void CloseDrawerClick(object sender, RoutedEventArgs e) => CloseDrawer();

    private void DrawerBackdropClick(object sender, MouseButtonEventArgs e)
    {
        CloseDrawer();
        e.Handled = true;
    }

    private void OpenDrawer()
    {
        CloseSearchDropdown();
        UpdateDrawerControls();
        DrawerOverlay.Visibility = Visibility.Visible;
        DrawerOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    private void CloseDrawer()
    {
        if (DrawerOverlay.Visibility != Visibility.Visible) return;
        var anim = new DoubleAnimation(DrawerOverlay.Opacity, 0, TimeSpan.FromMilliseconds(160));
        anim.Completed += (_, _) =>
        {
            if (DrawerOverlay.Opacity == 0) DrawerOverlay.Visibility = Visibility.Collapsed;
        };
        DrawerOverlay.BeginAnimation(OpacityProperty, anim);
    }

    private async void PickFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择画集图片目录",
            Multiselect = false,
        };
        if (Directory.Exists(currentDirectory)) dialog.InitialDirectory = currentDirectory;
        if (dialog.ShowDialog(this) != true) return;
        CloseDrawer();
        store.Directory = dialog.FolderName;
        await LoadDirectoryAsync(dialog.FolderName);
    }

    private async void RescanClick(object sender, RoutedEventArgs e) => await LoadDirectoryAsync(currentDirectory);

    private async void RatingSafeClick(object sender, RoutedEventArgs e)
    {
        if (!includeAllRatings) return;
        includeAllRatings = false;
        if (!cliOverride) store.IncludeAllRatings = false;
        await LoadDirectoryAsync(currentDirectory);
    }

    private async void RatingAllClick(object sender, RoutedEventArgs e)
    {
        if (includeAllRatings) return;
        includeAllRatings = true;
        if (!cliOverride) store.IncludeAllRatings = true;
        await LoadDirectoryAsync(currentDirectory);
    }

    private void WindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Lightbox.IsOpen)
        {
            if (Lightbox.HandleKey(e.Key)) e.Handled = true;
            return;
        }

        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FocusSearchAndOpenDropdown();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchDropdownOverlay.Visibility == Visibility.Visible)
        {
            CloseSearchDropdown();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DrawerOverlay.Visibility == Visibility.Visible)
        {
            CloseDrawer();
            e.Handled = true;
        }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            OpenDrawer();
            e.Handled = true;
        }
        else if (e.Key == Key.Home && Keyboard.Modifiers == ModifierKeys.None && !SearchBox.IsKeyboardFocused)
        {
            GetScroller(ExhibitionList)?.ScrollToVerticalOffset(0);
            e.Handled = true;
        }
    }

    private void DragBar(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.ClickCount == 2)
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            return;
        }

        DragMove();
    }

    private void MinClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaxClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private void CancelScan()
    {
        scanToken?.Cancel();
        scanToken?.Dispose();
        scanToken = null;
    }

    private static ScrollViewer? GetScroller(DependencyObject root) => FindVisualChildren<ScrollViewer>(root).FirstOrDefault();

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
