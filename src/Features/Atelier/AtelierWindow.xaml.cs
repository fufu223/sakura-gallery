using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PrismShelf.Features.Novels;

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
        Novel,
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
    private CancellationTokenSource? novelScan;
    private CancellationTokenSource? novelFetch;
    private bool novelLoaded;
    private bool novelScanning;
    private bool showingNovelFavorites;
    private NovelShelfEntry? editingNovel;
    private Button? novelFavoriteReturnButton;
    private IReadOnlyList<NovelShelfEntry> novelEntries = [];
    private AtelierChapter? openChapter;
    private readonly Dictionary<string, AtelierChapter> chapterByPath = new(StringComparer.OrdinalIgnoreCase);
    private BitmapSource? galleryBackdrop;
    private IInputElement? detailReturnFocus;
    private CancellationTokenSource? scanToken;

    public AtelierWindow(string? initialDirectory = null, double? width = null, double? height = null)
    {
        InitializeComponent();
        if (width is > 400) Width = width.Value;
        if (height is > 300) Height = height.Value;

        store = new AtelierStore();
        NovelRecentBooks.OpenRequested += OpenNovel;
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
        InitializeNovelWallpaper();
        Lightbox.FavoriteChanged += (_, _) => OnFavoritesMutated();
        Lightbox.TagRequested += (_, tag) => JumpToExploreTag(tag);
        Lightbox.PreviewChanged += SetAmbientImage;
        Lightbox.IsVisibleChanged += DetailVisibilityChanged;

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
        SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(this) is HwndSource src) src.AddHook(WindowProcHook);
        };
        WindowShell.SizeChanged += (_, _) => UpdateWindowCornerClip();
        StateChanged += (_, _) => UpdateWindowCornerClip();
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
            UpdateWindowCornerClip();
            UpdateDrawerControls();
            await LoadDirectoryAsync(currentDirectory);
        };
        Closed += (_, _) =>
        {
            CancelScan();
            novelFetch?.Cancel();
            novelScan?.Cancel();
        };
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
            Resources["CanvasBg"] = Frozen(Color.FromRgb(0xEB, 0xF1, 0xFD));
            Resources["RailBg"] = BuildHorizontalGradient(
                Color.FromArgb(0xB8, 0xF8, 0xFB, 0xFF),
                Color.FromArgb(0x94, 0xF0, 0xF6, 0xFF));
            Resources["RailBorderBrush"] = Frozen(Color.FromArgb(0x98, 0xFF, 0xFF, 0xFF));
            Resources["WindowRimBrush"] = Frozen(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
            Resources["CardBg"] = Frozen(Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
            Resources["CardSoftBg"] = Frozen(Color.FromArgb(0xBF, 0xE6, 0xF0, 0xFC));
            Resources["CardGlassBorder"] = Frozen(Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
            Resources["Hairline"] = Frozen(Color.FromArgb(0xA6, 0xD4, 0xE4, 0xF7));
            Resources["InkPrimary"] = Frozen(Color.FromRgb(0x1A, 0x29, 0x40));
            Resources["InkSecondary"] = Frozen(Color.FromRgb(0x44, 0x59, 0x78));
            Resources["InkMuted"] = Frozen(Color.FromRgb(0x6F, 0x84, 0xA3));
            Resources["HoverSurface"] = Frozen(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            Resources["PillStripBg"] = Frozen(Color.FromArgb(0x99, 0xEB, 0xF2, 0xFC));
            Resources["InputBg"] = Frozen(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
            Resources["DrawerBg"] = Frozen(Color.FromArgb(0xEE, 0xFC, 0xFF, 0xFF));
            Resources["BrandBlue"] = Frozen(Color.FromRgb(0x2F, 0x74, 0xF5));
            Resources["BrandSky"] = Frozen(Color.FromRgb(0x62, 0xA8, 0xF5));
            Resources["BrandTint"] = Frozen(Color.FromArgb(0xA6, 0xE6, 0xF0, 0xFF));
            Resources["HeaderBg"] = Frozen(Color.FromArgb(0x18, 0xF4, 0xF8, 0xFF));
            Resources["HeaderScrolledBg"] = Frozen(Color.FromArgb(0xE6, 0xF2, 0xF6, 0xFF));
            Resources["HeaderBorderBrush"] = Frozen(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF));
            Resources["NavDockBg"] = Frozen(Color.FromArgb(0xB4, 0xFF, 0xFF, 0xFF));
            Resources["NavActiveBg"] = Frozen(Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF));
            Resources["NavActiveBorder"] = Frozen(Color.FromArgb(0xE6, 0xFF, 0xFF, 0xFF));
            Resources["SearchBg"] = Frozen(Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF));
            Resources["SearchFocusBg"] = Frozen(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
            Resources["KeycapBg"] = Frozen(Color.FromArgb(0x88, 0xDC, 0xE7, 0xFA));
            Resources["DropdownBg"] = Frozen(Color.FromArgb(0xF6, 0xFC, 0xFF, 0xFF));
            Resources["HeaderShadowStartColor"] = Color.FromArgb(0x1E, 0x1E, 0x2D, 0x42);
            Resources["HeaderShadowMidColor"] = Color.FromArgb(0x08, 0x1E, 0x2D, 0x42);
            Resources["RailShadowStartColor"] = Color.FromArgb(0x24, 0x1D, 0x31, 0x5C);
            Resources["RailShadowMidColor"] = Color.FromArgb(0x0B, 0x1D, 0x31, 0x5C);
            Resources["TopMistStartColor"] = Color.FromArgb(0xDB, 0xEB, 0xF1, 0xFF);
            Resources["TopMistMidColor"] = Color.FromArgb(0x74, 0xEB, 0xF1, 0xFF);
            Resources["BottomMistStartColor"] = Color.FromArgb(0xE6, 0xE0, 0xEA, 0xFA);
            Resources["BottomMistMidColor"] = Color.FromArgb(0x68, 0xE3, 0xEC, 0xFA);
            Resources["AmbientVeilBrush"] = BuildGradient(
                Color.FromArgb(0x8C, 0xEB, 0xF0, 0xFF),
                Color.FromArgb(0x6C, 0xE0, 0xE8, 0xFC),
                Color.FromArgb(0x80, 0xD6, 0xDC, 0xF8));
            AmbientBlurLayer.Opacity = 0.86;
            RailThemeIcon.Data = AtelierIcons.Moon;
            RailThemeLabel.Text = "星夜";
        }
        else
        {
            Resources["CanvasBg"] = Frozen(Color.FromRgb(0x0C, 0x11, 0x1E));
            Resources["RailBg"] = BuildHorizontalGradient(
                Color.FromArgb(0xBC, 0x0E, 0x16, 0x29),
                Color.FromArgb(0x96, 0x12, 0x1C, 0x33));
            Resources["RailBorderBrush"] = Frozen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            Resources["WindowRimBrush"] = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            Resources["CardBg"] = Frozen(Color.FromArgb(0xBE, 0x15, 0x1F, 0x35));
            Resources["CardSoftBg"] = Frozen(Color.FromArgb(0xC0, 0x1C, 0x2A, 0x45));
            Resources["CardGlassBorder"] = Frozen(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
            Resources["Hairline"] = Frozen(Color.FromArgb(0x52, 0x3A, 0x52, 0x7A));
            Resources["InkPrimary"] = Frozen(Color.FromRgb(0xEF, 0xF4, 0xFC));
            Resources["InkSecondary"] = Frozen(Color.FromRgb(0xB8, 0xC7, 0xDE));
            Resources["InkMuted"] = Frozen(Color.FromRgb(0x7F, 0x94, 0xB2));
            Resources["HoverSurface"] = Frozen(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            Resources["PillStripBg"] = Frozen(Color.FromArgb(0x88, 0x13, 0x1C, 0x30));
            Resources["InputBg"] = Frozen(Color.FromArgb(0xC0, 0x15, 0x1E, 0x33));
            Resources["DrawerBg"] = Frozen(Color.FromArgb(0xF4, 0x10, 0x17, 0x28));
            Resources["BrandBlue"] = Frozen(Color.FromRgb(0x64, 0xAC, 0xFF));
            Resources["BrandSky"] = Frozen(Color.FromRgb(0x64, 0xAC, 0xFF));
            Resources["BrandTint"] = Frozen(Color.FromArgb(0x66, 0x1E, 0x34, 0x59));
            Resources["HeaderBg"] = Frozen(Color.FromArgb(0x18, 0x0E, 0x16, 0x29));
            Resources["HeaderScrolledBg"] = Frozen(Color.FromArgb(0xEB, 0x0E, 0x16, 0x29));
            Resources["HeaderBorderBrush"] = Frozen(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
            Resources["NavDockBg"] = Frozen(Color.FromArgb(0x7E, 0x15, 0x20, 0x38));
            Resources["NavActiveBg"] = Frozen(Color.FromArgb(0xB8, 0x23, 0x37, 0x5E));
            Resources["NavActiveBorder"] = Frozen(Color.FromArgb(0x48, 0x76, 0xA8, 0xF5));
            Resources["SearchBg"] = Frozen(Color.FromArgb(0x82, 0x15, 0x20, 0x38));
            Resources["SearchFocusBg"] = Frozen(Color.FromArgb(0xCC, 0x1A, 0x28, 0x45));
            Resources["KeycapBg"] = Frozen(Color.FromArgb(0x48, 0x24, 0x38, 0x5E));
            Resources["DropdownBg"] = Frozen(Color.FromArgb(0xFA, 0x12, 0x1B, 0x2E));
            Resources["HeaderShadowStartColor"] = Color.FromArgb(0x52, 0x04, 0x08, 0x14);
            Resources["HeaderShadowMidColor"] = Color.FromArgb(0x1A, 0x04, 0x08, 0x14);
            Resources["RailShadowStartColor"] = Color.FromArgb(0x5C, 0x04, 0x08, 0x14);
            Resources["RailShadowMidColor"] = Color.FromArgb(0x20, 0x04, 0x08, 0x14);
            Resources["TopMistStartColor"] = Color.FromArgb(0xDC, 0x0C, 0x13, 0x24);
            Resources["TopMistMidColor"] = Color.FromArgb(0x70, 0x0C, 0x13, 0x24);
            Resources["BottomMistStartColor"] = Color.FromArgb(0xE6, 0x0B, 0x11, 0x20);
            Resources["BottomMistMidColor"] = Color.FromArgb(0x66, 0x0B, 0x11, 0x20);
            Resources["AmbientVeilBrush"] = BuildGradient(
                Color.FromArgb(0xA6, 0x0B, 0x11, 0x20),
                Color.FromArgb(0x88, 0x10, 0x1A, 0x32),
                Color.FromArgb(0xA2, 0x0C, 0x14, 0x28));
            AmbientBlurLayer.Opacity = 0.62;
            RailThemeIcon.Data = AtelierIcons.Sun;
            RailThemeLabel.Text = "晴空";
        }

        Resources["DetailCardBg"] = light
            ? BuildGradient(Color.FromArgb(0xCB, 0xF4, 0xEC, 0xFF), Color.FromArgb(0xA8, 0xDA, 0xDE, 0xFF), Color.FromArgb(0xCA, 0xEC, 0xEF, 0xFF))
            : BuildGradient(Color.FromArgb(0xC2, 0x32, 0x32, 0x54), Color.FromArgb(0xAC, 0x26, 0x32, 0x54), Color.FromArgb(0xBF, 0x38, 0x35, 0x55));
        Resources["DetailVeil"] = light
            ? BuildGradient(Color.FromArgb(0xB5, 0xB2, 0xA7, 0xE0), Color.FromArgb(0xB0, 0xA9, 0xB7, 0xEF), Color.FromArgb(0xD7, 0xE5, 0xD9, 0xF8))
            : BuildGradient(Color.FromArgb(0xB5, 0x30, 0x2A, 0x56), Color.FromArgb(0xA0, 0x28, 0x37, 0x60), Color.FromArgb(0xB0, 0x4D, 0x41, 0x68));
        UpdateSearchCapsuleAppearance(SearchBox.IsKeyboardFocused);
        UpdateHeaderChromeState();
    }

    private async Task LoadDirectoryAsync(string directory)
    {
        Lightbox.Close();
        CancelScan();
        chapterByPath.Clear();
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

            foreach (var chapter in fullCollection.Chapters)
            {
                foreach (var piece in chapter.Pieces) chapterByPath[piece.FilePath] = chapter;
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
        EmptyStage.Visibility = currentRoute == GalleryRoute.Novel ? Visibility.Collapsed : Visibility.Visible;
        UpdateFavBadge();
    }

    private void SwitchRoute(GalleryRoute route)
    {
        Lightbox.Close();
        CloseDrawer();
        CloseSearchDropdown();
        currentRoute = route;
        RouteExhibitionBtn.Tag = route == GalleryRoute.Exhibition ? "active" : null;
        RouteCollectionsBtn.Tag = route == GalleryRoute.Collections ? "active" : null;
        RouteFavoritesBtn.Tag = route == GalleryRoute.Favorites ? "active" : null;
        RouteExploreBtn.Tag = route == GalleryRoute.Explore ? "active" : null;
        RailGalleryBtn.Tag = route != GalleryRoute.Novel ? "active" : null;
        RailNovelBtn.Tag = route == GalleryRoute.Novel ? "active" : null;

        if (route == GalleryRoute.Novel)
        {
            ShowNovelRoute();
            return;
        }
        NovelView.Visibility = Visibility.Collapsed;
        NovelReaderHost.Content = null;
        SetNovelHeader(false);

        if (fullCollection.Chapters.Count == 0)
        {
            if (scanToken is null || LoadingBanner.Visibility == Visibility.Collapsed)
            {
                EmptyStage.Visibility = Visibility.Visible;
            }
            return;
        }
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
        if (bmp is null) return;
        galleryBackdrop = bmp;
        if (!Lightbox.IsOpen) SetAmbientImage(bmp);
    }

    private void SetAmbientImage(BitmapSource bmp)
    {
        if (AmbientFrontImage.Source is null)
        {
            AmbientBackImage.Source = bmp;
            AmbientFrontImage.Source = bmp;
            AmbientFrontImage.Opacity = 1;
            return;
        }

        if (ReferenceEquals(AmbientFrontImage.Source, bmp)) return;
        AmbientBackImage.Source = AmbientFrontImage.Source;
        AmbientFrontImage.BeginAnimation(OpacityProperty, null);
        AmbientFrontImage.Opacity = 0;
        AmbientFrontImage.Source = bmp;
        AmbientFrontImage.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(480))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private void OnPieceOpen(object? sender, AtelierEventArgs e)
    {
        if (e.Piece is not { } piece || fullCollection.Chapters.Count == 0) return;
        if (!chapterByPath.TryGetValue(piece.FilePath, out var owner)) return;
        IReadOnlyList<AtelierPiece> sequence = currentRoute switch
        {
            GalleryRoute.Collections when openChapter is not null => openChapter.Pieces,
            GalleryRoute.Exhibition when activeThemeId != "all" && fullCollection.Themes.FirstOrDefault(t => t.Id == activeThemeId) is { } theme => theme.Pieces,
            _ => owner.Pieces,
        };
        OpenDetail(piece, sequence, owner);
    }

    private void OpenDetail(AtelierPiece piece, IReadOnlyList<AtelierPiece> sequence, AtelierChapter owner)
    {
        CloseSearchDropdown();
        if (!Lightbox.IsOpen) detailReturnFocus = Keyboard.FocusedElement;
        DetailContextTitle.Text = owner.Title;
        DetailContextByline.Text = owner.Byline;
        Lightbox.Open(piece, sequence, chapterByPath);
    }

    private void DetailVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        bool open = Lightbox.IsOpen;
        // 隐藏来源视图但保留其布局和滚动位置，让返回落在原位置。
        RouteHost.Visibility = open ? Visibility.Hidden : Visibility.Visible;
        RouteTabs.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        DetailContext.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        AmbientVeil.SetResourceReference(Border.BackgroundProperty, open ? "DetailVeil" : "AmbientVeilBrush");
        UpdateHeaderChromeState();
        if (!open)
        {
            if (galleryBackdrop is not null) SetAmbientImage(galleryBackdrop);
            if (detailReturnFocus is UIElement { IsVisible: true, Focusable: true } previous) previous.Focus();
            detailReturnFocus = null;
        }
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
        Lightbox.Close();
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
            OpenDetail(openChapter.Pieces[0], openChapter.Pieces, openChapter);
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
        CloseDrawer();
        SwitchRoute(GalleryRoute.Exhibition);
        GetScroller(ExhibitionList)?.ScrollToVerticalOffset(0);
    }

    private void RouteExhibitionClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Exhibition);
    private void RouteCollectionsClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Collections);
    private void RouteFavoritesClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Favorites);
    private void RouteExploreClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Explore);

    private void RailNovelClick(object sender, RoutedEventArgs e)
    {
        if (currentRoute == GalleryRoute.Novel)
        {
            ReturnToNovelShelf();
        }
        else
        {
            SwitchRoute(GalleryRoute.Novel);
        }
    }

    private void SetNovelHeader(bool visible)
    {
        if (!visible)
        {
            CloseNovelGroupEditor();
        }
        NovelHeader.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        RouteTabs.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        SearchCapsule.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowNovelRoute()
    {
        ExhibitionList.Visibility = Visibility.Collapsed;
        CollectionsView.Visibility = Visibility.Collapsed;
        FavoritesView.Visibility = Visibility.Collapsed;
        ExploreView.Visibility = Visibility.Collapsed;
        EmptyStage.Visibility = Visibility.Collapsed;
        bool reading = NovelReaderHost.Content is not null;
        NovelView.Visibility = reading ? Visibility.Collapsed : Visibility.Visible;
        SetNovelHeader(true);
        SyncNovelWallpaper();
        if (!novelLoaded)
        {
            novelLoaded = true;
            _ = LoadNovelShelfAsync();
        }
        else if (!reading)
        {
            ApplyNovelFilter();
        }
        Dispatcher.InvokeAsync(RefreshHeaderTransition, DispatcherPriority.Loaded);
    }

    private async Task LoadNovelShelfAsync()
    {
        novelScan?.Cancel();
        string external = store.NovelDirectory;
        string managed = store.ManagedNovelDirectory;
        try
        {
            Directory.CreateDirectory(managed);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            NovelSummaryText.Text = "托管书架不可用：" + ex.Message;
            NovelEmpty.Visibility = Visibility.Visible;
            return;
        }
        using var work = new CancellationTokenSource();
        novelScan = work;
        novelScanning = true;
        NovelEmpty.Visibility = Visibility.Collapsed;
        NovelSummaryText.Text = "正在扫描书架…";
        NovelSummaryText.ToolTip = managed;
        try
        {
            var items = await Task.Run(() => new[] { managed, external }
                .SelectMany(folder => NovelShelf.Scan(folder, work.Token))
                .DistinctBy(entry => entry.File, StringComparer.OrdinalIgnoreCase)
                .OrderBy(entry => entry.Title, StringComparer.CurrentCulture).ToList(), work.Token);
            if (!work.IsCancellationRequested)
            {
                novelScanning = false;
                novelEntries = items;
                ApplyNovelFilter();
                if (external.Length > 0 && !Directory.Exists(external))
                {
                    NovelSummaryText.Text += " · 自选目录不可用";
                }
            }
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!work.IsCancellationRequested)
            {
                NovelSummaryText.Text = "扫描失败：" + ex.Message;
            }
        }
        finally
        {
            if (ReferenceEquals(novelScan, work))
            {
                novelScan = null;
                novelScanning = false;
            }
        }
    }

    private void NovelTabClick(object sender, RoutedEventArgs e)
    {
        showingNovelFavorites = sender == NovelFavoritesTab;
        CloseNovelGroupEditor();
        ReturnToNovelShelf();
        NovelShelfScroll.ScrollToTop();
        (showingNovelFavorites ? NovelFavoritesTab : NovelSeaTab).Focus();
    }

    private void NovelSearchChanged(object sender, TextChangedEventArgs e)
    {
        ApplyNovelFilter();
        NovelShelfScroll?.ScrollToTop();
    }

    private void ApplyNovelFilter()
    {
        if (novelScanning || NovelEmptyAction is null || store is null)
        {
            return;
        }
        NovelSeaTab.Tag = showingNovelFavorites ? null : "active";
        NovelFavoritesTab.Tag = showingNovelFavorites ? "active" : null;
        string query = NovelSearchBox.Text.Trim();
        var scope = showingNovelFavorites ? novelEntries.Where(entry => store.IsNovelFavorite(entry.File)).ToList() : novelEntries;
        var cards = scope.Where(entry => entry.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            entry.Meta.Contains(query, StringComparison.CurrentCultureIgnoreCase)).Select(DecorateNovel).ToList();
        bool showRecent = !showingNovelFavorites && query.Length == 0 && novelEntries.Count > 0;
        NovelRecentSection.Visibility = showRecent ? Visibility.Visible : Visibility.Collapsed;
        if (showRecent)
        {
            var recent = cards.Where(entry => store.HasNovelProgress(entry.File))
                .OrderByDescending(entry => store.GetNovelLastRead(entry.File)).Take(12).ToList();
            if (recent.Count > 0 && store.GetNovelLastRead(recent[0].File) != default)
            {
                recent[0] = recent[0] with { RecentBadge = "上次阅读" };
            }
            NovelRecentBooks.ShowBooks(recent);
            NovelRecentBooks.Visibility = recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            NovelNoHistory.Visibility = recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        NovelShelfList.ItemsSource = showingNovelFavorites ? null : cards;
        NovelAllSection.Visibility = !showingNovelFavorites && cards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NovelFavoriteWall.Visibility = showingNovelFavorites ? Visibility.Visible : Visibility.Collapsed;
        NovelFavoriteWall.ItemsSource = showingNovelFavorites ? cards.GroupBy(entry => entry.Group, StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(group => group.Key.Length == 0).ThenBy(group => group.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => new { Title = group.Key.Length > 0 ? group.Key : "未分组", Books = group.ToList() }).ToList() : null;
        NovelSummaryText.Text = query.Length > 0 ? $"找到 {cards.Count} / {scope.Count} 本" :
            showingNovelFavorites ? $"珍藏 {scope.Count} 本" : $"{scope.Count} 本 EPUB · 本地书架";
        NovelEmpty.Visibility = cards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (query.Length > 0)
        {
            NovelEmptyTitle.Text = "没有找到匹配的作品";
            NovelEmptyHint.Text = "试试书名或作者的其他关键词。";
            NovelEmptyAction.Content = "清空搜索";
        }
        else if (showingNovelFavorites)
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

    private NovelShelfEntry DecorateNovel(NovelShelfEntry entry)
    {
        var position = store.GetNovelPosition(entry.File);
        bool hasProgress = store.HasNovelProgress(entry.File);
        int index = Math.Clamp(position.Chapter, 0, Math.Max(0, entry.ChapterCount - 1));
        double fraction = double.IsFinite(position.ScrollFraction) ? Math.Clamp(position.ScrollFraction, 0, 1) : 0;
        return entry with
        {
            StateLabel = hasProgress ? $"继续阅读 · 第 {index + 1} 章" : "开始阅读",
            ReadFraction = hasProgress && entry.ChapterCount > 0 ? (index + fraction) / entry.ChapterCount : 0,
            Favorite = store.IsNovelFavorite(entry.File),
            Group = store.GetNovelFavoriteGroup(entry.File),
            OnFavoriteWall = showingNovelFavorites
        };
    }

    private void NovelImportToolsClick(object sender, RoutedEventArgs e)
    {
        bool show = NovelImportBar.Visibility != Visibility.Visible;
        SetNovelImportTools(show);
    }

    private void SetNovelImportTools(bool show)
    {
        NovelImportBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NovelImportTools.Tag = show ? "active" : null;
        if (show)
        {
            NovelAddressBox.Focus();
        }
    }

    private void NovelEmptyClick(object sender, RoutedEventArgs e)
    {
        if (NovelSearchBox.Text.Trim().Length > 0)
        {
            NovelSearchBox.Clear();
            NovelSearchBox.Focus();
        }
        else if (showingNovelFavorites)
        {
            NovelTabClick(NovelSeaTab, e);
        }
        else
        {
            SetNovelImportTools(true);
        }
    }

    private void NovelFavoriteEditClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: NovelShelfEntry entry } button)
        {
            return;
        }
        editingNovel = entry;
        novelFavoriteReturnButton = button;
        NovelGroupBookTitle.Text = entry.Title;
        NovelGroupInput.Text = store.GetNovelFavoriteGroup(entry.File);
        NovelGroupOptions.ItemsSource = novelEntries.Where(book => store.IsNovelFavorite(book.File))
            .Select(book => store.GetNovelFavoriteGroup(book.File)).Where(group => group.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(group => group, StringComparer.CurrentCultureIgnoreCase).ToList();
        NovelFavoriteRemove.Visibility = entry.Favorite ? Visibility.Visible : Visibility.Collapsed;
        NovelGroupOverlay.Visibility = Visibility.Visible;
        NovelGroupInput.Focus();
        NovelGroupInput.SelectAll();
    }

    private void NovelGroupOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: string group })
        {
            NovelGroupInput.Text = group;
        }
    }

    private void CloseNovelGroupEditor()
    {
        if (editingNovel is null)
        {
            return;
        }
        editingNovel = null;
        NovelGroupOverlay.Visibility = Visibility.Collapsed;
        novelFavoriteReturnButton?.Focus();
        novelFavoriteReturnButton = null;
    }

    private void NovelFavoriteCancelClick(object sender, RoutedEventArgs e) => CloseNovelGroupEditor();

    private void NovelFavoriteSaveClick(object sender, RoutedEventArgs e) => SaveNovelFavorite(true);

    private void NovelFavoriteRemoveClick(object sender, RoutedEventArgs e) => SaveNovelFavorite(false);

    private void SaveNovelFavorite(bool favorite)
    {
        if (editingNovel is not { } entry)
        {
            return;
        }
        string group = NovelGroupInput.Text.Trim();
        bool saved = store.SetNovelFavorite(entry.File, favorite, group);
        CloseNovelGroupEditor();
        ApplyNovelFilter();
        NovelProgressText.Text = saved ? (favorite ? $"《{entry.Title}》已收入{(group.Length > 0 ? group : "未分组")}。" : $"《{entry.Title}》已移出珍藏。") :
            "珍藏更改未能写入本地设置。";
        (showingNovelFavorites ? NovelFavoritesTab : NovelSeaTab).Focus();
    }

    private void NovelGroupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CloseNovelGroupEditor();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && NovelGroupInput.IsKeyboardFocused)
        {
            SaveNovelFavorite(true);
            e.Handled = true;
        }
    }

    private async void NovelRefreshClick(object sender, RoutedEventArgs e) => await LoadNovelShelfAsync();

    private async void NovelFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择轻小说 EPUB 书架目录" };
        if (Directory.Exists(store.NovelDirectory))
        {
            dialog.InitialDirectory = store.NovelDirectory;
        }
        if (dialog.ShowDialog(this) == true)
        {
            bool saved = store.SelectNovelDirectory(dialog.FolderName);
            NovelProgressText.Text = saved ? "已选择本地书架。" : "目录仅在当前窗口生效，未能写入本地设置。";
            await LoadNovelShelfAsync();
        }
    }

    private void NovelCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: NovelShelfEntry entry })
        {
            return;
        }
        OpenNovel(entry);
    }

    private void OpenNovel(NovelShelfEntry entry)
    {
        CloseNovelGroupEditor();
        NovelView.Visibility = Visibility.Collapsed;
        NovelReaderHost.Content = new NovelReaderView(entry, store.GetNovelPosition(entry.File),
            position => store.SetNovelPosition(entry.File, position), store.NovelSettings, store.SetNovelSettings, ReturnToNovelShelf);
    }

    private void ReturnToNovelShelf()
    {
        NovelReaderHost.Content = null;
        NovelView.Visibility = Visibility.Visible;
        ApplyNovelFilter();
        RailNovelBtn.Focus();
    }

    private void NovelCancelClick(object sender, RoutedEventArgs e) => novelFetch?.Cancel();

    private async void NovelFetchClick(object sender, RoutedEventArgs e)
    {
        if (!Uri.TryCreate(NovelAddressBox.Text.Trim(), UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https"))
        {
            NovelProgressText.Text = "请输入轻之国度书籍页或完整 EPUB 下载地址。";
            return;
        }
        if (!NativeNovelImport.CanRead(uri))
        {
            NovelProgressText.Text = "轻之国度请使用单本书籍页（/book/…）或公开 EPUB 直链。试读、轻币和第三方网盘不会入库。";
            return;
        }
        await RunNovelImportAsync(async (progress, token) =>
        {
            NativeNovelResult original = await NativeNovelImport.FetchAsync(uri, store.ManagedNovelDirectory, progress, token);
            return original.Title;
        });
    }

    private async void NovelFileClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "导入本地 EPUB", Filter = "EPUB 电子书 (*.epub)|*.epub" };
        if (dialog.ShowDialog(this) == true)
        {
            await RunNovelImportAsync(async (_, token) =>
            {
                var result = await NativeNovelImport.CopyAsync(dialog.FileName, store.ManagedNovelDirectory, token);
                return result.Title;
            });
        }
    }

    private async Task RunNovelImportAsync(Func<IProgress<string>, CancellationToken, Task<string>> import)
    {
        if (novelFetch is not null)
        {
            return;
        }
        using var work = new CancellationTokenSource();
        novelFetch = work;
        var progress = new Progress<string>(line =>
        {
            if (ReferenceEquals(novelFetch, work) && !work.IsCancellationRequested)
            {
                NovelProgressText.Text = line;
            }
        });
        NovelSetBusy(true);
        try
        {
            string title = await import(progress, work.Token);
            NovelSearchBox.Clear();
            await LoadNovelShelfAsync();
            NovelProgressText.Text = $"已收入书架：{title}";
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested)
        {
            NovelProgressText.Text = "已取消导入。";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            NovelProgressText.Text = "导入失败：" + ex.Message;
        }
        finally
        {
            novelFetch = null;
            NovelSetBusy(false);
        }
    }

    private void NovelSetBusy(bool busy)
    {
        NovelFetchBtn.IsEnabled = !busy;
        NovelFolderBtn.IsEnabled = !busy;
        NovelFileBtn.IsEnabled = !busy;
        NovelCancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        NovelAddressBox.IsEnabled = !busy;
        if (busy)
        {
            NovelProgressText.Text = "正在检查 EPUB 来源…";
        }
    }

    private void ThemeToggleClick(object sender, RoutedEventArgs e)
    {
        ApplyTheme(!lightTheme);
        store.LightTheme = lightTheme;
    }

    private void RouteScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer sv && ReferenceEquals(sv, GetActiveScroller()))
        {
            UpdateHeaderTransition(sv);
        }
    }

    private void RefreshHeaderTransition() => UpdateHeaderTransition(GetActiveScroller());

    private void UpdateHeaderTransition(ScrollViewer? sv)
    {
        double verticalOffset = sv?.VerticalOffset ?? 0;
        bool scrolled = verticalOffset > 6;
        if (scrolled != isHeaderScrolled)
        {
            isHeaderScrolled = scrolled;
            UpdateHeaderChromeState();
        }

        HeaderTransitionOverlay.Opacity = Math.Clamp(verticalOffset / 28.0, 0.0, 1.0);
        double remaining = sv is { ScrollableHeight: > 6 } ? sv.ScrollableHeight - verticalOffset : 0;
        FooterTransitionOverlay.Opacity = sv is { ScrollableHeight: > 6 } ? Math.Clamp(remaining / 36.0, 0.0, 1.0) : 0.0;
    }

    private void UpdateHeaderChromeState()
    {
        if (TopHeaderBar is null) return;
        bool scrolled = isHeaderScrolled && !Lightbox.IsOpen;
        TopHeaderBar.SetResourceReference(Border.BackgroundProperty, scrolled ? "HeaderScrolledBg" : "HeaderBg");
        TopHeaderBar.BorderThickness = new Thickness(0, 0, 0, scrolled ? 1 : 0);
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
        DrawerOverlay.BeginAnimation(OpacityProperty, null);
        DrawerOverlay.IsHitTestVisible = true;
        DrawerOverlay.Visibility = Visibility.Visible;
        DrawerOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    private void CloseDrawer()
    {
        if (DrawerOverlay.Visibility != Visibility.Visible) return;
        DrawerOverlay.IsHitTestVisible = false;
        var anim = new DoubleAnimation(DrawerOverlay.Opacity, 0, TimeSpan.FromMilliseconds(160));
        anim.Completed += (_, _) =>
        {
            if (!DrawerOverlay.IsHitTestVisible) DrawerOverlay.Visibility = Visibility.Collapsed;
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
        if (currentRoute != GalleryRoute.Novel && e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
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
        else if (Lightbox.IsOpen)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && !SearchBox.IsKeyboardFocused &&
                SearchDropdownOverlay.Visibility != Visibility.Visible && DrawerOverlay.Visibility != Visibility.Visible)
            {
                e.Handled = Lightbox.HandleKey(e.Key);
            }
        }
        else if (currentRoute != GalleryRoute.Novel && e.Key == Key.Home && Keyboard.Modifiers == ModifierKeys.None && !SearchBox.IsKeyboardFocused)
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

    private void UpdateWindowCornerClip()
    {
        if (WindowShell is null) return;
        if (WindowState == WindowState.Maximized)
        {
            WindowShell.CornerRadius = new CornerRadius(0);
            WindowShell.BorderThickness = new Thickness(0);
            WindowShell.Clip = null;
        }
        else
        {
            WindowShell.CornerRadius = new CornerRadius(16);
            WindowShell.BorderThickness = new Thickness(1);
            var size = WindowShell.RenderSize;
            if (size.Width > 0 && size.Height > 0)
            {
                WindowShell.Clip = new RectangleGeometry(new Rect(size), 16, 16);
            }
        }
    }

    private IntPtr WindowProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmGetMinMaxInfo = 0x0024;
        if (msg == WmGetMinMaxInfo)
        {
            ApplyMonitorWorkArea(hwnd, lParam);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static void ApplyMonitorWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        const uint MonitorDefaultToNearest = 0x00000002;
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero) return;

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
        mmi.ptMaxPosition.x = Math.Abs(info.rcWork.left - info.rcMonitor.left);
        mmi.ptMaxPosition.y = Math.Abs(info.rcWork.top - info.rcMonitor.top);
        mmi.ptMaxSize.x = Math.Abs(info.rcWork.right - info.rcWork.left);
        mmi.ptMaxSize.y = Math.Abs(info.rcWork.bottom - info.rcWork.top);
        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    private static Brush BuildHorizontalGradient(Color left, Color right)
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection { new(left, 0), new(right, 1) },
            new Point(0, 0),
            new Point(1, 0));
        brush.Freeze();
        return brush;
    }

    private static Brush BuildGradient(Color c0, Color c1, Color c2)
    {
        var brush = new LinearGradientBrush(
            new GradientStopCollection { new(c0, 0), new(c1, 0.52), new(c2, 1) },
            new Point(0, 0),
            new Point(1, 1));
        brush.Freeze();
        return brush;
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
