using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using PrismShelf.Atelier.Motion;
using PrismShelf.Core.Diagnostics;
using PrismShelf.Core.Platform;
using PrismShelf.Core.Storage;
using PrismShelf.Core.Ui;
using PrismShelf.Features.Novels;

namespace PrismShelf.Atelier;

/// <summary>
/// 映集画集私人艺术藏馆主窗口壳体。承载左侧浮岛导轨、顶部轻路由栏与各馆独立视图宿主，
/// 默认使用温润宣纸晴空外观，支持一键切换星夜暗房与交错画框 / 斜切透卡两种艺术墙排版。
/// </summary>
public partial class AtelierWindow : Window
{
    private const int PageStep = 56; // 7 的整数倍，便于分镜墙增量追加时无缝衔接 ModuleManga。

    private enum GalleryRoute
    {
        Exhibition,
        Collections,
        Favorites,
        Explore,
        Novel,
        Audio,
        Anime,
    }

    private static readonly HashSet<string> GalleryWatchExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif", ".jsonl",
    };

    private readonly AtelierStore store;
    private readonly IWindowChromeService windowChrome;
    private readonly DirectoryWatchService galleryWatcher = new();
    private readonly NavigationHistory navHistory = new();
    private readonly DispatcherTimer resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private bool replayingHistory;
    private readonly bool cliOverride;
    private readonly Random rng = new();
    private readonly ObservableCollection<FlowItem> exhibitionItems = [];
    private readonly ObservableCollection<FlowItem> exploreItems = [];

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
    private string activeExploreSort = "score";
    private string activeExploreOrientation = "all";
    private string activeExploreFormat = "all";
    private string activeSearchFilter = "";
    private int exhibitionLimit = PageStep;
    private int exploreLimit = PageStep;
    private int shuffleSeed;
    private bool isHeaderScrolled;
    private IReadOnlyList<AtelierPiece> exhibitionPieces = [];
    private IReadOnlyList<AtelierPiece> explorePieces = [];
    private bool showingNovelFavorites;

    /// <summary>供全站按钮与追番/收藏交互发射无阻塞 Fufu 粒子。</summary>
    internal FufuParticleLayer ParticleLayer => FxLayer;

    /// <summary>窗口级统一非阻塞 Toast 服务。</summary>
    internal IToastService Toast => ToastHostControl;

    private AtelierCollection fullCollection = AtelierCollection.Empty;
    private AtelierChapter? openChapter;
    private readonly Dictionary<string, AtelierChapter> chapterByPath = new(StringComparer.OrdinalIgnoreCase);
    private IInputElement? detailReturnFocus;
    private CancellationTokenSource? scanToken;

    public AtelierWindow(string? initialDirectory = null, double? width = null, double? height = null)
    {
        InitializeComponent();
        if (width is > 400) Width = width.Value;
        if (height is > 300) Height = height.Value;

        store = new AtelierStore();
        windowChrome = new WindowChromeService(
            maxButtonProvider: () => WinMaxBtn,
            loadPlacement: () => store.WindowPlacement,
            savePlacement: placement => store.SaveWindowPlacement(placement),
            allowRestorePlacement: width is null && height is null,
            isOverlayCoveringChrome: () => DrawerView.IsOpen || NovelShelfControl.IsGroupOverlayOpen || ShortcutSheet.IsOpen);
        windowChrome.Attach(this);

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

        PieceTile.FavoriteLookup = p => store.IsFavorite(p);
        AtelierPieceActions.SharedContext = new PieceActionContext(
            store,
            ToastHostControl,
            OnFavoritesMutated,
            path => store.SelectNovelWallpaper(path, fromGallery: true));
        Lightbox.SetStore(store);
        WireChildViews();
        InitializeSearchModule();
        InitializeNovelWallpaper();
        InitializeBgmModule();
        InitializeAnimeModule();
        Lightbox.FavoriteChanged += (_, _) => OnFavoritesMutated();
        Lightbox.TagRequested += (_, tag) => JumpToExploreTag(tag);
        Lightbox.IsVisibleChanged += DetailVisibilityChanged;

        ExhibitionView.List.ItemsSource = exhibitionItems;
        ExploreView.List.ItemsSource = exploreItems;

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
        PreviewMouseDown += WindowPreviewMouseDown;
        SizeChanged += (_, _) =>
        {
            UpdateCompactChrome();
            if (IsLoaded && fullCollection.Chapters.Count > 0)
            {
                resizeTimer.Stop();
                resizeTimer.Start();
            }
        };
        Loaded += async (_, _) =>
        {
            UpdateCompactChrome();
            UpdateDrawerControls();
            if (!string.IsNullOrWhiteSpace(store.CorruptionNotice))
            {
                ToastHostControl.Show(store.CorruptionNotice, ToastLevel.Warning, duration: TimeSpan.FromSeconds(8));
                AppLogger.Warn(store.CorruptionNotice);
            }
            await LoadDirectoryAsync(currentDirectory);
        };
        Closed += (_, _) =>
        {
            CancelScan();
            galleryWatcher.Dispose();
            searchDebounce.Stop();
            NovelShelfControl.Shutdown();
            bgmView?.Shutdown();
            animeView?.Shutdown();
        };
    }

    private void WireChildViews()
    {
        ExhibitionView.ThemeSelected += id =>
        {
            activeThemeId = id;
            exhibitionLimit = PageStep;
            RebuildExhibition(preserveScroll: false);
        };
        ExhibitionView.WallModeChanged += cel =>
        {
            if (celWallMode == cel) return;
            celWallMode = cel;
            store.CelWallMode = cel;
            RebuildActiveRoute(preserveScroll: true);
        };
        ExhibitionView.ShuffleRequested += () => ShuffleClick(this, new RoutedEventArgs());

        CollectionsView.KindSelected += kind =>
        {
            activeCollectionKind = kind;
            RebuildCollectionsGrid();
        };
        CollectionsView.ChapterSelected += chapter =>
        {
            openChapter = chapter;
            if (!replayingHistory) navHistory.Push(new NavEntry(GalleryRoute.Collections.ToString(), "detail", chapter.Title));
            RebuildCollectionDetail();
        };
        CollectionsView.BackRequested += () =>
        {
            openChapter = null;
            if (!replayingHistory) navHistory.Push(new NavEntry(GalleryRoute.Collections.ToString()));
            RebuildCollectionsGrid();
        };
        CollectionsView.OpenFirstRequested += () =>
        {
            if (openChapter is { Pieces.Count: > 0 })
            {
                OpenDetail(openChapter.Pieces[0], openChapter.Pieces, openChapter);
            }
        };

        FavoritesView.ShelfSelected += shelf =>
        {
            activeShelf = shelf;
            RebuildFavorites();
        };
        FavoritesView.AddShelfRequested += name =>
        {
            if (store.AddCustomShelf(name))
            {
                activeShelf = name;
                ToastHostControl.Show($"已创建展架「{name}」。", ToastLevel.Success);
                RebuildFavorites();
            }
            else
            {
                ToastHostControl.Show("展架名称无效或已存在。", ToastLevel.Warning);
            }
        };
        FavoritesView.DeleteShelfRequested += name =>
        {
            if (store.DeleteCustomShelf(name))
            {
                if (string.Equals(activeShelf, name, StringComparison.OrdinalIgnoreCase)) activeShelf = "全部珍藏";
                ToastHostControl.Show($"已删除展架「{name}」（作品仍保留在全部珍藏）。", ToastLevel.Info);
                RebuildFavorites();
            }
        };
        FavoritesView.GoExhibitionRequested += () => SwitchRoute(GalleryRoute.Exhibition);

        ExploreView.SortChanged += sort =>
        {
            activeExploreSort = sort;
            exploreLimit = PageStep;
            RebuildExplore();
        };
        ExploreView.OrientationFilterChanged += orientation =>
        {
            activeExploreOrientation = orientation;
            exploreLimit = PageStep;
            RebuildExplore();
        };
        ExploreView.FormatFilterChanged += format =>
        {
            activeExploreFormat = format;
            exploreLimit = PageStep;
            RebuildExplore();
        };

        ExploreView.ArtistSelected += name =>
        {
            activeArtist = string.Equals(activeArtist, name, StringComparison.OrdinalIgnoreCase) ? "" : name;
            exploreLimit = PageStep;
            RebuildExplore();
        };
        ExploreView.TagSelected += tag =>
        {
            activeExploreTag = string.Equals(activeExploreTag, tag, StringComparison.OrdinalIgnoreCase) ? "" : tag;
            exploreLimit = PageStep;
            RebuildExplore();
        };
        ExploreView.ToggleAllTagsRequested += () =>
        {
            showAllExploreTags = !showAllExploreTags;
            RebuildExplore();
        };
        ExploreView.ResetRequested += () =>
        {
            activeArtist = "";
            activeExploreTag = "";
            activeExploreSort = "score";
            activeExploreOrientation = "all";
            activeExploreFormat = "all";
            activeSearchFilter = "";
            SetSearchTextSilently("");
            UpdateHeaderStatus();
            exploreLimit = PageStep;
            RebuildExplore();
        };

        DrawerView.PickFolderRequested += () => PickFolderClick(this, new RoutedEventArgs());
        DrawerView.RescanRequested += () => RescanClick(this, new RoutedEventArgs());
        DrawerView.RatingFilterChanged += all =>
        {
            if (includeAllRatings == all) return;
            includeAllRatings = all;
            if (!cliOverride) store.IncludeAllRatings = all;
            _ = LoadDirectoryAsync(currentDirectory);
        };
        DrawerView.AnimeOpenRequested += () => DrawerAnimeOpenClick(this, new RoutedEventArgs());
        DrawerView.AnimeSourcesRequested += () => DrawerAnimeSourcesClick(this, new RoutedEventArgs());
        DrawerView.AudioOpenRequested += () => DrawerAudioOpenClick(this, new RoutedEventArgs());
        DrawerView.AudioPickRequested += () => DrawerAudioPickClick(this, new RoutedEventArgs());
        DrawerView.OpenStateChanged += open => animeView?.SetExternalOverlayOpen(open);

        NovelShelfControl.Configure(new NovelShelfCallbacks(
            GetManagedDirectory: () => store.ManagedNovelDirectory,
            GetExternalDirectory: () => store.NovelDirectory,
            GetCacheDirectory: () => store.NovelCacheDirectory,
            SelectExternalDirectory: dir => store.SelectNovelDirectory(dir),
            GetPosition: entry => store.GetNovelPosition(entry.File, entry.StoreKey),
            HasProgress: entry => store.HasNovelProgress(entry.File, entry.StoreKey),
            GetLastRead: entry => store.GetNovelLastRead(entry.File, entry.StoreKey),
            IsFavorite: entry => store.IsNovelFavorite(entry.File, entry.StoreKey),
            GetFavoriteGroup: entry => store.GetNovelFavoriteGroup(entry.File, entry.StoreKey),
            SetFavorite: (entry, fav, group) => store.SetNovelFavorite(entry.File, fav, group, entry.StoreKey),
            OpenNovel: OpenNovel,
            UpdateHeaderState: UpdateNovelHeaderState,
            GetSearchQuery: () => NovelSearchBox.Text,
            ClearSearch: () => { NovelSearchBox.Clear(); NovelSearchBox.Focus(); },
            FocusHeaderTab: favs => (favs ? NovelFavoritesTab : NovelSeaTab).Focus(),
            SetImportButtonActive: active => NovelImportTools.Tag = active ? "active" : null,
            RequestWallpaperMenu: sender => NovelWallpaperClick(sender, new RoutedEventArgs())));
    }

    private void InitVectorChrome()
    {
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
    }

    private void ApplyTheme(bool light)
    {
        lightTheme = light;
        if (light)
        {
            Resources["CanvasBg"] = Frozen(Color.FromRgb(0xF6, 0xF4, 0xEF));
            Resources["CanvasDotBrush"] = Frozen(Color.FromRgb(0xF6, 0xF4, 0xEF));
            Resources["RailBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["RailBorderBrush"] = Frozen(Color.FromRgb(0xE5, 0xE0, 0xD6));
            Resources["WindowRimBrush"] = Frozen(Color.FromRgb(0xE0, 0xDA, 0xD0));
            Resources["CardBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["CardSoftBg"] = Frozen(Color.FromRgb(0xEF, 0xEC, 0xE4));
            Resources["CardGlassBorder"] = Frozen(Color.FromRgb(0xE5, 0xE0, 0xD6));
            Resources["Hairline"] = Frozen(Color.FromRgb(0xE5, 0xE0, 0xD6));
            Resources["CelBorderBrush"] = Frozen(Color.FromRgb(0xE5, 0xE0, 0xD6));
            Resources["CelShadowBrush"] = Frozen(Color.FromArgb(0x00, 0x00, 0x00, 0x00));
            Resources["InkPrimary"] = Frozen(Color.FromRgb(0x1C, 0x19, 0x17));
            Resources["InkSecondary"] = Frozen(Color.FromRgb(0x52, 0x4B, 0x43));
            Resources["InkMuted"] = Frozen(Color.FromRgb(0x8A, 0x81, 0x77));
            Resources["HoverSurface"] = Frozen(Color.FromArgb(0x0D, 0x1C, 0x19, 0x17));
            Resources["PillStripBg"] = Frozen(Color.FromRgb(0xEF, 0xEC, 0xE4));
            Resources["InputBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["DrawerBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["BrandBlue"] = Frozen(Color.FromRgb(0x2F, 0x5C, 0xE0));
            Resources["BrandSky"] = Frozen(Color.FromRgb(0x2F, 0x5C, 0xE0));
            Resources["BrandTint"] = Frozen(Color.FromRgb(0xEB, 0xF0, 0xFC));
            Resources["BrandInk"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["SakuraPink"] = Frozen(Color.FromRgb(0xD1, 0x49, 0x6B));
            Resources["SakuraSoft"] = Frozen(Color.FromRgb(0xFB, 0xEB, 0xF0));
            Resources["SuccessBrush"] = Frozen(Color.FromRgb(0x1F, 0x8A, 0x5B));
            Resources["WarningBrush"] = Frozen(Color.FromRgb(0xC9, 0x7A, 0x16));
            Resources["DangerBrush"] = Frozen(Color.FromRgb(0xD1, 0x3B, 0x4B));
            Resources["FocusRingBrush"] = Frozen(Color.FromRgb(0x2F, 0x5C, 0xE0));
            Resources["ScrimBackdropBrush"] = Frozen(Color.FromArgb(0x66, 0x14, 0x19, 0x26));
            Resources["PlaceholderSurfaceBrush"] = Frozen(Color.FromRgb(0xE9, 0xE5, 0xDC));
            Resources["CelYellow"] = Frozen(Color.FromRgb(0xEF, 0xEC, 0xE4));
            Resources["CelYellowInk"] = Frozen(Color.FromRgb(0x52, 0x4B, 0x43));
            Resources["IslandBg"] = Frozen(Color.FromArgb(0xE8, 0x1C, 0x19, 0x17));
            Resources["IslandBorder"] = Frozen(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF));
            Resources["IslandBarBg"] = Frozen(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            Resources["IslandBarFill"] = Frozen(Color.FromRgb(0x6B, 0x9B, 0xFF));
            Resources["HeaderBg"] = Frozen(Color.FromRgb(0xF6, 0xF4, 0xEF));
            Resources["HeaderScrolledBg"] = Frozen(Color.FromRgb(0xF6, 0xF4, 0xEF));
            Resources["HeaderBorderBrush"] = Frozen(Color.FromRgb(0xE5, 0xE0, 0xD6));
            Resources["NavDockBg"] = Frozen(Color.FromRgb(0xEF, 0xEC, 0xE4));
            Resources["NavActiveBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["NavActiveBorder"] = Frozen(Color.FromRgb(0xE5, 0xE0, 0xD6));
            Resources["SearchBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["SearchFocusBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["KeycapBg"] = Frozen(Color.FromRgb(0xEF, 0xEC, 0xE4));
            Resources["DropdownBg"] = Frozen(Color.FromRgb(0xFF, 0xFF, 0xFF));
            Resources["PrimaryGradient"] = Frozen(Color.FromRgb(0x2F, 0x5C, 0xE0));
            RailThemeIcon.Data = AtelierIcons.Moon;
            RailThemeLabel.Text = "星夜";
            ThemeToggleBtn.ToolTip = "切换至星夜暗房外观";
        }
        else
        {
            Resources["CanvasBg"] = Frozen(Color.FromRgb(0x0F, 0x12, 0x19));
            Resources["CanvasDotBrush"] = Frozen(Color.FromRgb(0x0F, 0x12, 0x19));
            Resources["RailBg"] = Frozen(Color.FromRgb(0x16, 0x1B, 0x26));
            Resources["RailBorderBrush"] = Frozen(Color.FromRgb(0x28, 0x30, 0x44));
            Resources["WindowRimBrush"] = Frozen(Color.FromRgb(0x28, 0x30, 0x44));
            Resources["CardBg"] = Frozen(Color.FromRgb(0x16, 0x1B, 0x26));
            Resources["CardSoftBg"] = Frozen(Color.FromRgb(0x1E, 0x25, 0x34));
            Resources["CardGlassBorder"] = Frozen(Color.FromRgb(0x28, 0x30, 0x44));
            Resources["Hairline"] = Frozen(Color.FromRgb(0x28, 0x30, 0x44));
            Resources["CelBorderBrush"] = Frozen(Color.FromRgb(0x28, 0x30, 0x44));
            Resources["CelShadowBrush"] = Frozen(Color.FromArgb(0x00, 0x00, 0x00, 0x00));
            Resources["InkPrimary"] = Frozen(Color.FromRgb(0xF1, 0xEF, 0xEA));
            Resources["InkSecondary"] = Frozen(Color.FromRgb(0xB8, 0xB5, 0xAE));
            Resources["InkMuted"] = Frozen(Color.FromRgb(0x8A, 0x90, 0xA0));
            Resources["HoverSurface"] = Frozen(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            Resources["PillStripBg"] = Frozen(Color.FromRgb(0x1E, 0x25, 0x34));
            Resources["InputBg"] = Frozen(Color.FromRgb(0x1E, 0x25, 0x34));
            Resources["DrawerBg"] = Frozen(Color.FromRgb(0x16, 0x1B, 0x26));
            Resources["BrandBlue"] = Frozen(Color.FromRgb(0x6B, 0x9B, 0xFF));
            Resources["BrandSky"] = Frozen(Color.FromRgb(0x6B, 0x9B, 0xFF));
            Resources["BrandTint"] = Frozen(Color.FromRgb(0x1B, 0x2A, 0x4A));
            Resources["BrandInk"] = Frozen(Color.FromRgb(0x0B, 0x12, 0x21));
            Resources["SakuraPink"] = Frozen(Color.FromRgb(0xEB, 0x6B, 0x8B));
            Resources["SakuraSoft"] = Frozen(Color.FromRgb(0x38, 0x1D, 0x2B));
            Resources["SuccessBrush"] = Frozen(Color.FromRgb(0x4A, 0xDE, 0x80));
            Resources["WarningBrush"] = Frozen(Color.FromRgb(0xFB, 0xBF, 0x24));
            Resources["DangerBrush"] = Frozen(Color.FromRgb(0xF8, 0x71, 0x71));
            Resources["FocusRingBrush"] = Frozen(Color.FromRgb(0x6B, 0x9B, 0xFF));
            Resources["ScrimBackdropBrush"] = Frozen(Color.FromArgb(0x99, 0x08, 0x0B, 0x12));
            Resources["PlaceholderSurfaceBrush"] = Frozen(Color.FromRgb(0x1C, 0x23, 0x33));
            Resources["CelYellow"] = Frozen(Color.FromRgb(0x1E, 0x25, 0x34));
            Resources["CelYellowInk"] = Frozen(Color.FromRgb(0xB8, 0xB5, 0xAE));
            Resources["IslandBg"] = Frozen(Color.FromArgb(0xF0, 0x1B, 0x21, 0x30));
            Resources["IslandBorder"] = Frozen(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));
            Resources["IslandBarBg"] = Frozen(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
            Resources["IslandBarFill"] = Frozen(Color.FromRgb(0x6B, 0x9B, 0xFF));
            Resources["HeaderBg"] = Frozen(Color.FromRgb(0x0F, 0x12, 0x19));
            Resources["HeaderScrolledBg"] = Frozen(Color.FromRgb(0x0F, 0x12, 0x19));
            Resources["HeaderBorderBrush"] = Frozen(Color.FromRgb(0x28, 0x30, 0x44));
            Resources["NavDockBg"] = Frozen(Color.FromRgb(0x1E, 0x25, 0x34));
            Resources["NavActiveBg"] = Frozen(Color.FromRgb(0x21, 0x29, 0x3B));
            Resources["NavActiveBorder"] = Frozen(Color.FromRgb(0x28, 0x30, 0x44));
            Resources["SearchBg"] = Frozen(Color.FromRgb(0x16, 0x1B, 0x26));
            Resources["SearchFocusBg"] = Frozen(Color.FromRgb(0x16, 0x1B, 0x26));
            Resources["KeycapBg"] = Frozen(Color.FromRgb(0x1E, 0x25, 0x34));
            Resources["DropdownBg"] = Frozen(Color.FromRgb(0x16, 0x1B, 0x26));
            Resources["PrimaryGradient"] = Frozen(Color.FromRgb(0x6B, 0x9B, 0xFF));
            RailThemeIcon.Data = AtelierIcons.Sun;
            RailThemeLabel.Text = "晴空";
            ThemeToggleBtn.ToolTip = "切换至晴空素笺外观";
        }

        Resources["DetailCardBg"] = Resources["CardBg"];
        Resources["DetailVeil"] = Resources["CanvasBg"];
        Resources["AmbientVeilBrush"] = Resources["CanvasBg"];
        Background = (Brush)Resources["CanvasBg"];
        windowChrome?.ApplyBackdrop(light, useMica: false);
        UpdateSearchCapsuleAppearance(SearchBox.IsKeyboardFocused);
        UpdateHeaderChromeState();
        bgmView?.SyncThemeResources(Resources);
        animeView?.SyncThemeResources(Resources);
    }

    private async Task LoadDirectoryAsync(string directory, bool silent = false)
    {
        if (silent && scanToken is not null) return;
        if (!silent) Lightbox.Close();
        CancelScan();
        currentDirectory = directory.Trim();
        UpdateDrawerControls();

        if (currentDirectory.Length == 0 || !Directory.Exists(currentDirectory))
        {
            galleryWatcher.Stop();
            chapterByPath.Clear();
            fullCollection = AtelierCollection.Empty;
            ShowEmptyState(currentDirectory.Length > 0 ? $"未能访问目录：{currentDirectory}" : null);
            return;
        }

        if (!silent)
        {
            LoadingText.Text = "正在唤醒藏馆图库…";
            LoadingBanner.Visibility = Visibility.Visible;
            EmptyStage.Visibility = Visibility.Collapsed;
        }

        var work = new CancellationTokenSource();
        scanToken = work;
        var token = work.Token;
        var ratings = includeAllRatings ? AtelierCatalog.AllRatings : AtelierCatalog.DefaultRatings;
        var progress = silent ? null : new Progress<string>(msg =>
        {
            if (ReferenceEquals(scanToken, work) && !token.IsCancellationRequested)
            {
                LoadingText.Text = msg;
            }
        });
        try
        {
            var result = await AtelierCatalog.LoadAsync(currentDirectory, ratings, token, progress);
            if (token.IsCancellationRequested) return;
            if (!silent) LoadingBanner.Visibility = Visibility.Collapsed;
            fullCollection = result;
            chapterByPath.Clear();
            if (fullCollection.Chapters.Count == 0)
            {
                ShowEmptyState("当前目录内没有可展示的图片。你可以重新选择目录或切换分级条件。");
                WatchCurrentGallery();
                return;
            }

            foreach (var chapter in fullCollection.Chapters)
            {
                foreach (var piece in chapter.Pieces) chapterByPath[piece.FilePath] = chapter;
            }
            store.EnsureSeeded(fullCollection);
            if (!silent)
            {
                activeThemeId = "all";
                activeCollectionKind = "全部";
                activeArtist = "";
                activeExploreTag = "";
                activeSearchFilter = "";
                exhibitionLimit = PageStep;
                exploreLimit = PageStep;
                openChapter = null;
            }

            EmptyStage.Visibility = Visibility.Collapsed;
            UpdateFavBadge();
            UpdateHeaderStatus();
            if (silent)
            {
                if (currentRoute is GalleryRoute.Exhibition or GalleryRoute.Collections or GalleryRoute.Favorites or GalleryRoute.Explore)
                {
                    RebuildActiveRoute(preserveScroll: true);
                }
            }
            else
            {
                SwitchRoute(currentRoute);
            }
            WatchCurrentGallery();
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(scanToken, work)) LoadingBanner.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!silent) LoadingBanner.Visibility = Visibility.Collapsed;
            fullCollection = AtelierCollection.Empty;
            ShowEmptyState($"读取目录时出现问题：{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(scanToken, work)) scanToken = null;
        }
    }

    private void WatchCurrentGallery()
    {
        string watched = currentDirectory;
        galleryWatcher.Watch(
            watched,
            includeSubdirectories: true,
            GalleryWatchExtensions,
            () => Dispatcher.BeginInvoke(() =>
            {
                if (string.Equals(currentDirectory, watched, StringComparison.OrdinalIgnoreCase))
                {
                    _ = LoadDirectoryAsync(watched, silent: true);
                }
            }),
            debounceMilliseconds: 500);
    }

    private void ShowEmptyState(string? message)
    {
        exhibitionItems.Clear();
        exhibitionPieces = [];
        exploreItems.Clear();
        explorePieces = [];
        CollectionsView.SetGrid([], (Style)Resources["SegmentChipButton"], "", Array.Empty<CollectionCardModel>());
        FavoritesView.SetItems("", null);
        ExhibitionView.Visibility = Visibility.Collapsed;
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
        if (!replayingHistory)
        {
            navHistory.Push(new NavEntry(
                route.ToString(),
                route == GalleryRoute.Collections && openChapter is not null ? "detail" : null,
                route == GalleryRoute.Collections ? openChapter?.Title : null));
        }
        RouteExhibitionBtn.Tag = route == GalleryRoute.Exhibition ? "active" : null;
        RouteCollectionsBtn.Tag = route == GalleryRoute.Collections ? "active" : null;
        RouteFavoritesBtn.Tag = route == GalleryRoute.Favorites ? "active" : null;
        RouteExploreBtn.Tag = route == GalleryRoute.Explore ? "active" : null;
        RailGalleryBtn.Tag = route is not (GalleryRoute.Novel or GalleryRoute.Audio or GalleryRoute.Anime) ? "active" : null;
        RailNovelBtn.Tag = route == GalleryRoute.Novel ? "active" : null;
        RailAudioBtn.Tag = route == GalleryRoute.Audio ? "active" : null;
        RailAnimeBtn.Tag = route == GalleryRoute.Anime ? "active" : null;
        UpdateRailIndicator(animate: IsLoaded);
        AnimateStageEntrance();

        if (route == GalleryRoute.Anime) { ShowAnimeRoute(); return; }
        if (AnimeViewHost.Visibility == Visibility.Visible) animeView?.OnRouteDeactivated();
        AnimeViewHost.Visibility = Visibility.Collapsed;
        SetAnimeHeader(false);

        if (route == GalleryRoute.Audio) { ShowBgmRoute(); return; }
        BgmViewHost.Visibility = Visibility.Collapsed;
        SetBgmHeader(false);

        if (route == GalleryRoute.Novel) { ShowNovelRoute(); return; }
        NovelShelfControl.Visibility = Visibility.Collapsed;
        NovelReaderHost.Content = null;
        SetNovelHeader(false);

        if (fullCollection.Chapters.Count == 0)
        {
            if (scanToken is null || LoadingBanner.Visibility == Visibility.Collapsed) EmptyStage.Visibility = Visibility.Visible;
            return;
        }
        EmptyStage.Visibility = Visibility.Collapsed;
        ExhibitionView.Visibility = route == GalleryRoute.Exhibition ? Visibility.Visible : Visibility.Collapsed;
        CollectionsView.Visibility = route == GalleryRoute.Collections ? Visibility.Visible : Visibility.Collapsed;
        FavoritesView.Visibility = route == GalleryRoute.Favorites ? Visibility.Visible : Visibility.Collapsed;
        ExploreView.Visibility = route == GalleryRoute.Explore ? Visibility.Visible : Visibility.Collapsed;

        RebuildActiveRoute(preserveScroll: false);
        Dispatcher.InvokeAsync(RefreshHeaderTransition, DispatcherPriority.Loaded);
    }

    private void UpdateRailIndicator(bool animate)
    {
        if (RailIndicatorTransform is null) return;
        int slotIndex = currentRoute switch
        {
            GalleryRoute.Novel => 1,
            GalleryRoute.Anime => 2,
            GalleryRoute.Audio => 3,
            _ => 0,
        };
        double targetY = slotIndex * 60.0;
        if (!animate)
        {
            RailIndicatorTransform.BeginAnimation(TranslateTransform.YProperty, null);
            RailIndicatorTransform.Y = targetY;
            return;
        }
        RailIndicatorTransform.BeginAnimation(
            TranslateTransform.YProperty,
            new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    private void AnimateStageEntrance()
    {
        if (!IsLoaded || RouteHost is null || RouteHostTransform is null) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        RouteHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(210)) { EasingFunction = ease });
        RouteHostTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    private void RebuildActiveRoute(bool preserveScroll)
    {
        if (fullCollection.Chapters.Count == 0) return;
        switch (currentRoute)
        {
            case GalleryRoute.Exhibition: RebuildExhibition(preserveScroll); break;
            case GalleryRoute.Collections:
                if (openChapter is not null) RebuildCollectionDetail();
                else RebuildCollectionsGrid();
                break;
            case GalleryRoute.Favorites: RebuildFavorites(); break;
            case GalleryRoute.Explore: RebuildExplore(); break;
        }
    }

    private void UpdateCompactChrome()
    {
        double w = ActualWidth > 0 ? ActualWidth : Width;
        if (w < 1100)
        {
            SearchCapsule.Width = 152;
            SearchShortcutBadge.Visibility = Visibility.Collapsed;
            SearchBox.Margin = new Thickness(30, 0, 28, 0);
            SearchHint.Margin = new Thickness(32, 0, 10, 0);
            HeaderStatusBtn.Margin = new Thickness(0, 0, 6, 0);
            HeaderStatusPill.Padding = new Thickness(7, 5, 7, 5);
            RouteTabs.Margin = new Thickness(8, 0, 0, 0);
        }
        else if (w < 1220)
        {
            SearchCapsule.Width = 232;
            SearchShortcutBadge.Visibility = SearchBox.Text.Length == 0 && !SearchBox.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
            SearchBox.Margin = new Thickness(30, 0, 54, 0);
            SearchHint.Margin = new Thickness(32, 0, 54, 0);
            HeaderStatusBtn.Margin = new Thickness(0, 0, 10, 0);
            HeaderStatusPill.Padding = new Thickness(9, 6, 9, 6);
            RouteTabs.Margin = new Thickness(12, 0, 0, 0);
        }
        else
        {
            SearchCapsule.Width = 288;
            SearchShortcutBadge.Visibility = SearchBox.Text.Length == 0 && !SearchBox.IsKeyboardFocused ? Visibility.Visible : Visibility.Collapsed;
            SearchBox.Margin = new Thickness(30, 0, 54, 0);
            SearchHint.Margin = new Thickness(32, 0, 54, 0);
            HeaderStatusBtn.Margin = new Thickness(0, 0, 10, 0);
            HeaderStatusPill.Padding = new Thickness(10, 6, 10, 6);
            RouteTabs.Margin = new Thickness(14, 0, 0, 0);
        }
    }

    private double WorkspaceInnerWidth(out double margin)
    {
        margin = 22;
        double hostWidth = RouteHost.ActualWidth > 200 ? RouteHost.ActualWidth : Math.Max(700, ActualWidth - 82);
        return Math.Max(460, hostWidth - margin * 2 - 8);
    }

    private void RebuildExhibition(bool preserveScroll)
    {
        double inner = WorkspaceInnerWidth(out double margin);
        double offset = preserveScroll ? (GetScroller(ExhibitionView.List)?.VerticalOffset ?? 0) : 0;

        exhibitionItems.Clear();
        string query = activeSearchFilter;
        bool showHero = query.Length == 0;
        if (showHero && fullCollection.Featured.Count > 0)
        {
            exhibitionItems.Add(new HeroFlowItem { Height = 396, Margin = margin, Slides = fullCollection.Featured });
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
            exhibitionItems.Add(new ThemeStripItem { Margin = margin, Cards = cards });
        }

        var (wallTitle, basePieces) = ResolveExhibitionPieces();
        var filtered = ApplySearch(basePieces, query);
        if (shuffleSeed > 0) filtered = ShufflePieces(filtered, shuffleSeed);
        exhibitionPieces = filtered;

        exhibitionItems.Add(new WallToolbarItem
        {
            Height = 54,
            Margin = margin,
            Title = query.Length > 0 ? $"检索：{query}" : wallTitle,
            Count = filtered.Count,
            CelMode = celWallMode,
        });

        foreach (var item in AtelierWallBuilder.BuildWall(filtered, inner, margin, celWallMode, exhibitionLimit))
        {
            exhibitionItems.Add(item);
        }

        Dispatcher.InvokeAsync(
            () => GetScroller(ExhibitionView.List)?.ScrollToVerticalOffset(preserveScroll ? offset : 0),
            DispatcherPriority.Loaded);
    }

    private (string Title, IReadOnlyList<AtelierPiece> Pieces) ResolveExhibitionPieces() =>
        activeThemeId != "all" && fullCollection.Themes.FirstOrDefault(t => t.Id == activeThemeId) is { } theme
            ? (theme.Title, theme.Pieces)
            : ("视觉艺术墙", fullCollection.AllPieces);

    private void RebuildCollectionsGrid()
    {
        var kinds = new List<(string Name, bool Active)>
        {
            ("全部", string.Equals(activeCollectionKind, "全部", StringComparison.OrdinalIgnoreCase)),
        };
        foreach (string k in fullCollection.Chapters.Select(c => c.Kind).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            kinds.Add((k, string.Equals(activeCollectionKind, k, StringComparison.OrdinalIgnoreCase)));
        }

        var chapters = fullCollection.FilterChapters(activeSearchFilter, activeCollectionKind);
        double inner = WorkspaceInnerWidth(out _);
        int columns = inner >= 1220 ? 4 : inner >= 820 ? 3 : 2;
        double cardWidth = Math.Max(220, Math.Floor((inner - 14 * (columns - 1)) / columns));

        var cards = chapters.Select(c => new CollectionCardModel
        {
            Chapter = c,
            Lead = c.Pieces[0],
            Sub1 = c.Pieces.Count > 1 ? c.Pieces[1] : null,
            Sub2 = c.Pieces.Count > 2 ? c.Pieces[2] : null,
            CardWidth = cardWidth,
        }).ToList();

        CollectionsView.SetGrid(kinds, (Style)Resources["SegmentChipButton"],
            $"{chapters.Count} 个系列　·　{chapters.Sum(c => c.Pieces.Count)} 幅作品", cards);
        Dispatcher.InvokeAsync(RefreshHeaderTransition, DispatcherPriority.Loaded);
    }

    private void RebuildCollectionDetail()
    {
        if (openChapter is null) { RebuildCollectionsGrid(); return; }
        double inner = WorkspaceInnerWidth(out double margin);
        CollectionsView.SetDetail(openChapter, AtelierWallBuilder.BuildWall(openChapter.Pieces, inner, margin, celWallMode, openChapter.Pieces.Count));
        Dispatcher.InvokeAsync(() =>
        {
            GetScroller(CollectionsView.ActiveList)?.ScrollToVerticalOffset(0);
            RefreshHeaderTransition();
        }, DispatcherPriority.Loaded);
    }

    private void RebuildFavorites()
    {
        var byPath = fullCollection.AllPieces.ToDictionary(p => p.FilePath, StringComparer.OrdinalIgnoreCase);
        var allFavs = store.FavoritePaths.Select(p => byPath.TryGetValue(p, out var piece) ? piece : null).OfType<AtelierPiece>().ToList();

        var shelfList = new List<(string Name, int Count, bool Active, bool CanDelete)>
        {
            ("全部珍藏", allFavs.Count, activeShelf == "全部珍藏", false),
        };
        foreach (string shelf in store.ShelfNames)
        {
            bool isBuiltIn = AtelierStore.DefaultShelfNames.Any(d => string.Equals(d, shelf, StringComparison.OrdinalIgnoreCase));
            int count = allFavs.Count(p => store.IsInShelf(p.FilePath, shelf));
            shelfList.Add((shelf, count, string.Equals(activeShelf, shelf, StringComparison.OrdinalIgnoreCase), !isBuiltIn));
        }
        if (activeShelf != "全部珍藏" && !store.ShelfNames.Any(s => string.Equals(s, activeShelf, StringComparison.OrdinalIgnoreCase)))
        {
            activeShelf = "全部珍藏";
        }
        FavoritesView.SetShelves(shelfList, (Style)Resources["SegmentChipButton"]);

        var filtered = ApplySearch(
            allFavs.Where(p => activeShelf == "全部珍藏" || store.IsInShelf(p.FilePath, activeShelf)).ToList(),
            activeSearchFilter);
        string summary = $"已珍藏 {allFavs.Count} 幅作品 · 当前展示「{activeShelf}」{filtered.Count} 幅";
        if (filtered.Count == 0) { FavoritesView.SetItems(summary, null); return; }

        double inner = WorkspaceInnerWidth(out double margin);
        FavoritesView.SetItems(summary, AtelierWallBuilder.BuildWall(filtered, inner, margin, celWallMode, filtered.Count));
    }

    private void RebuildExplore()
    {
        double inner = WorkspaceInnerWidth(out double margin);
        string query = activeSearchFilter;
        ExploreView.SyncFilters(activeExploreSort, activeExploreOrientation, activeExploreFormat);
        exploreItems.Clear();

        if (fullCollection.Artists.Count > 0)
        {
            exploreItems.Add(new ExploreArtistsItem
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
            exploreItems.Add(new ExploreTagsItem
            {
                Margin = margin,
                FeaturedTags = mapped.Take(6).ToList(),
                SecondaryTags = mapped.Skip(6).Take(Math.Max(0, cap - 6)).ToList(),
                HasMoreTags = !showAllExploreTags && mapped.Count > 18,
                ShowAllTags = showAllExploreTags && mapped.Count > 18,
            });
        }

        var filtered = fullCollection.AllPieces.AsEnumerable();
        if (activeArtist.Length > 0) filtered = filtered.Where(p => string.Equals(p.Author, activeArtist, StringComparison.OrdinalIgnoreCase));
        if (activeExploreTag.Length > 0) filtered = filtered.Where(p => p.Tags.Any(t => string.Equals(t, activeExploreTag, StringComparison.OrdinalIgnoreCase)));
        filtered = activeExploreOrientation switch
        {
            "landscape" => filtered.Where(p => p.Aspect > 1.08),
            "portrait" => filtered.Where(p => p.Aspect < 0.92),
            "square" => filtered.Where(p => p.Aspect is >= 0.92 and <= 1.08),
            "4k" => filtered.Where(p => p.Width >= 3840 || p.Height >= 2160),
            _ => filtered,
        };
        if (activeExploreFormat != "all")
        {
            filtered = filtered.Where(p =>
            {
                string ext = Path.GetExtension(p.FilePath).TrimStart('.').ToLowerInvariant();
                return activeExploreFormat == "jpg" ? ext is "jpg" or "jpeg" : ext == activeExploreFormat;
            });
        }

        var searched = ApplySearch(filtered.ToList(), query);
        IReadOnlyList<AtelierPiece> result = activeExploreSort switch
        {
            "mtime" => searched.OrderByDescending(p => SafeLastWriteTicks(p.FilePath)).ToList(),
            "res" => searched.OrderByDescending(p => (long)p.Width * p.Height).ToList(),
            "name" => searched.OrderBy(p => Path.GetFileName(p.FilePath), StringComparer.CurrentCultureIgnoreCase).ToList(),
            _ => searched,
        };
        explorePieces = result;

        var parts = new List<string>();
        if (activeArtist.Length > 0) parts.Add($"画师：{activeArtist}");
        if (activeExploreTag.Length > 0) parts.Add($"标签：{activeExploreTag.Replace('_', ' ')}");
        if (activeExploreOrientation != "all") parts.Add($"比例：{activeExploreOrientation}");
        if (activeExploreFormat != "all") parts.Add($"格式：{activeExploreFormat.ToUpperInvariant()}");
        if (query.Length > 0) parts.Add($"关键词：{query}");
        string summary = parts.Count > 0
            ? $"{string.Join("　·　", parts)}　（共 {result.Count} 幅）"
            : $"按画师、标签与属性探索全部 {fullCollection.PieceCount} 幅馆藏";

        bool hasFilter = activeArtist.Length > 0 || activeExploreTag.Length > 0 || activeExploreOrientation != "all" ||
            activeExploreFormat != "all" || activeExploreSort != "score" || query.Length > 0;
        ExploreView.SetSummary(summary, hasFilter, result.Count == 0);
        foreach (var item in AtelierWallBuilder.BuildWall(result, inner, margin, celWallMode, exploreLimit))
        {
            exploreItems.Add(item);
        }
    }

    private static long SafeLastWriteTicks(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0; }
        catch (Exception) { return 0; }
    }

    private void LoadMoreClick(object sender, RoutedEventArgs e)
    {
        double inner = WorkspaceInnerWidth(out double margin);
        if (currentRoute == GalleryRoute.Explore)
        {
            AppendWallSlice(exploreItems, explorePieces, ref exploreLimit, inner, margin);
        }
        else
        {
            AppendWallSlice(exhibitionItems, exhibitionPieces, ref exhibitionLimit, inner, margin);
        }
    }

    private void AppendWallSlice(ObservableCollection<FlowItem> target, IReadOnlyList<AtelierPiece> source, ref int limit, double inner, double margin)
    {
        int oldLimit = limit;
        limit += PageStep;
        if (target.Count > 0 && target[^1] is WallMoreItem)
        {
            target.RemoveAt(target.Count - 1);
        }
        bool hasMore = source.Count > limit;
        foreach (var item in AtelierWallBuilder.BuildWallSlice(source, oldLimit, PageStep, inner, margin, celWallMode, hasMore))
        {
            target.Add(item);
        }
    }

    private void JumpToExploreTag(string tag)
    {
        activeArtist = "";
        activeExploreTag = tag;
        exploreLimit = PageStep;
        SwitchRoute(GalleryRoute.Explore);
    }

    private static IReadOnlyList<AtelierPiece> ApplySearch(IReadOnlyList<AtelierPiece> source, string query) =>
        query.Length == 0
            ? source
            : source.Where(p =>
                p.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Group.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                p.Tags.Any(t => t.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();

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
        RouteHost.Visibility = open ? Visibility.Hidden : Visibility.Visible;
        RouteTabs.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        DetailContext.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        UpdateHeaderChromeState();
        if (!open)
        {
            if (detailReturnFocus is UIElement { IsVisible: true, Focusable: true } previous) previous.Focus();
            detailReturnFocus = null;
        }
    }

    private void OnPieceFavorite(object? sender, AtelierEventArgs e)
    {
        if (e.Piece is not { } piece) return;
        bool nowFavorite = store.ToggleFavorite(piece.FilePath);
        OnFavoritesMutated();
        if (e.OriginalSource is FrameworkElement src) FufuMotion.EmitAt(src, nowFavorite ? FufuBurstKind.Like : FufuBurstKind.Unfollow);
        FufuMotion.PopBadge(FavCountText);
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
        if (fullCollection.AllPieces.Count == 0) { FavCountText.Text = store.FavoritePaths.Count.ToString(); return; }
        var set = new HashSet<string>(fullCollection.AllPieces.Select(p => p.FilePath), StringComparer.OrdinalIgnoreCase);
        FavCountText.Text = store.FavoritePaths.Count(set.Contains).ToString();
    }

    private void ShuffleClick(object sender, RoutedEventArgs e)
    {
        Lightbox.Close();
        shuffleSeed = rng.Next(1, int.MaxValue);
        exhibitionLimit = PageStep;
        if (currentRoute != GalleryRoute.Exhibition) SwitchRoute(GalleryRoute.Exhibition);
        else RebuildExhibition(preserveScroll: true);
    }

    private void BrandClick(object sender, RoutedEventArgs e)
    {
        if (currentRoute == GalleryRoute.Exhibition && !Lightbox.IsOpen)
        {
            GetScroller(ExhibitionView.List)?.ScrollToVerticalOffset(0);
            return;
        }
        SwitchRoute(GalleryRoute.Exhibition);
    }

    private void RouteExhibitionClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Exhibition);
    private void RouteCollectionsClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Collections);
    private void RouteFavoritesClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Favorites);
    private void RouteExploreClick(object sender, RoutedEventArgs e) => SwitchRoute(GalleryRoute.Explore);

    private void RailNovelClick(object sender, RoutedEventArgs e)
    {
        if (currentRoute == GalleryRoute.Novel) ReturnToNovelShelf();
        else SwitchRoute(GalleryRoute.Novel);
    }

    private void SetNovelHeader(bool visible)
    {
        if (!visible) NovelShelfControl.CloseGroupEditor();
        bool reading = visible && NovelReaderHost.Content is not null;
        NovelHeader.Visibility = visible && !reading ? Visibility.Visible : Visibility.Collapsed;
        NovelHeaderTools.Visibility = visible && !reading ? Visibility.Visible : Visibility.Collapsed;
        RouteTabs.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        SearchCapsuleHost.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        HeaderStatusBtn.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowNovelRoute()
    {
        ExhibitionView.Visibility = Visibility.Collapsed;
        CollectionsView.Visibility = Visibility.Collapsed;
        FavoritesView.Visibility = Visibility.Collapsed;
        ExploreView.Visibility = Visibility.Collapsed;
        EmptyStage.Visibility = Visibility.Collapsed;
        bool reading = NovelReaderHost.Content is not null;
        NovelShelfControl.Visibility = reading ? Visibility.Collapsed : Visibility.Visible;
        SetNovelHeader(true);
        NovelHeader.Visibility = reading ? Visibility.Collapsed : Visibility.Visible;
        SyncNovelWallpaper();
        NovelShelfControl.OnRouteShown(reading);
        Dispatcher.InvokeAsync(RefreshHeaderTransition, DispatcherPriority.Loaded);
    }

    private void UpdateNovelHeaderState(string summary, bool filtering, int favoriteCount, bool showingFavs)
    {
        NovelSeaTab.Tag = showingFavs ? null : "active";
        NovelFavoritesTab.Tag = showingFavs ? "active" : null;
        NovelFavCountText.Text = favoriteCount.ToString();
        NovelFavBadgeBox.SetResourceReference(Border.BackgroundProperty, showingFavs ? "BrandInk" : "SakuraSoft");
        NovelFavCountText.SetResourceReference(TextBlock.ForegroundProperty, showingFavs ? "BrandBlue" : "SakuraPink");
        if (showingFavs)
        {
            NovelFavBadgeBox.Background = Frozen(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            NovelFavCountText.SetResourceReference(TextBlock.ForegroundProperty, "BrandInk");
        }
        NovelSummaryText.Text = summary;
        NovelStatusPill.SetResourceReference(Border.BackgroundProperty, filtering ? "SakuraPink" : "CelYellow");
        NovelStatusStar.SetResourceReference(TextBlock.ForegroundProperty, filtering ? "BrandInk" : "CelYellowInk");
        NovelSummaryText.SetResourceReference(TextBlock.ForegroundProperty, filtering ? "BrandInk" : "CelYellowInk");
        if (filtering)
        {
            NovelStatusStar.Foreground = Brushes.White;
            NovelSummaryText.Foreground = Brushes.White;
        }
    }

    private void NovelTabClick(object sender, RoutedEventArgs e)
    {
        showingNovelFavorites = sender == NovelFavoritesTab;
        NovelShelfControl.SetShowingFavorites(showingNovelFavorites);
        ReturnToNovelShelf();
        (showingNovelFavorites ? NovelFavoritesTab : NovelSeaTab).Focus();
    }

    private void NovelSearchChanged(object sender, TextChangedEventArgs e) => NovelShelfControl.NotifySearchChanged(NovelSearchBox.Text);
    private void NovelImportToolsClick(object sender, RoutedEventArgs e) => NovelShelfControl.ToggleImportTools();

    private void OpenNovel(NovelShelfEntry entry)
    {
        NovelShelfControl.CloseGroupEditor();
        NovelReaderHost.Content = new NovelReaderView(entry, store.GetNovelPosition(entry.File, entry.StoreKey),
            position => store.SetNovelPosition(entry.File, position, entry.StoreKey), store.NovelSettings, store.SetNovelSettings, ReturnToNovelShelf);
        NovelShelfControl.Visibility = Visibility.Collapsed;
        NovelHeader.Visibility = Visibility.Collapsed;
        NovelHeaderTools.Visibility = Visibility.Collapsed;
        SyncNovelWallpaper();
    }

    private void ReturnToNovelShelf()
    {
        NovelReaderHost.Content = null;
        NovelShelfControl.Visibility = Visibility.Visible;
        NovelHeader.Visibility = Visibility.Visible;
        NovelHeaderTools.Visibility = Visibility.Visible;
        NovelShelfControl.ApplyFilter();
        SyncNovelWallpaper();
        RailNovelBtn.Focus();
    }

    private void ThemeToggleClick(object sender, RoutedEventArgs e) { ApplyTheme(!lightTheme); store.LightTheme = lightTheme; }

    private void RouteScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is ScrollViewer sv && ReferenceEquals(sv, GetActiveScroller())) UpdateHeaderTransition(sv);
    }

    private void RefreshHeaderTransition() => UpdateHeaderTransition(GetActiveScroller());

    private void UpdateHeaderTransition(ScrollViewer? sv)
    {
        bool scrolled = (sv?.VerticalOffset ?? 0) > 6;
        if (scrolled != isHeaderScrolled) { isHeaderScrolled = scrolled; UpdateHeaderChromeState(); }
    }

    private void UpdateHeaderChromeState()
    {
        if (TopHeaderBar is null) return;
        bool scrolled = isHeaderScrolled && !Lightbox.IsOpen;
        TopHeaderBar.SetResourceReference(Border.BackgroundProperty, scrolled ? "HeaderScrolledBg" : "HeaderBg");
        TopHeaderBar.BorderThickness = new Thickness(0);
        UpdateHeaderStatus();
    }

    private void UpdateHeaderStatus()
    {
        if (HeaderStatusText is null) return;
        if (activeSearchFilter.Length > 0)
        {
            HeaderStatusText.Text = $"筛选：{activeSearchFilter}";
            HeaderStatusClearIcon.Visibility = Visibility.Visible;
            HeaderStatusPill.SetResourceReference(Border.BackgroundProperty, "SakuraPink");
            HeaderStatusText.SetResourceReference(TextBlock.ForegroundProperty, "BrandInk");
            HeaderStatusClearIcon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BrandInk");
        }
        else if (fullCollection.PieceCount > 0)
        {
            HeaderStatusText.Text = $"✦ {fullCollection.PieceCount:N0} 幅馆藏";
            HeaderStatusClearIcon.Visibility = Visibility.Collapsed;
            HeaderStatusPill.SetResourceReference(Border.BackgroundProperty, "CelYellow");
            HeaderStatusText.SetResourceReference(TextBlock.ForegroundProperty, "CelYellowInk");
        }
        else
        {
            HeaderStatusText.Text = "✦ 准备就绪";
            HeaderStatusClearIcon.Visibility = Visibility.Collapsed;
            HeaderStatusPill.SetResourceReference(Border.BackgroundProperty, "CelYellow");
            HeaderStatusText.SetResourceReference(TextBlock.ForegroundProperty, "CelYellowInk");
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
        GalleryRoute.Exhibition => GetScroller(ExhibitionView.List),
        GalleryRoute.Collections => GetScroller(CollectionsView.ActiveList),
        GalleryRoute.Favorites => GetScroller(FavoritesView.List),
        GalleryRoute.Explore => GetScroller(ExploreView.List),
        _ => null,
    };

    private void UpdateDrawerControls() => DrawerView.UpdateGalleryState(currentDirectory, includeAllRatings);
    private void OpenDrawerClick(object sender, RoutedEventArgs e) => OpenDrawer();
    private void OpenDrawer() { CloseSearchDropdown(); UpdateDrawerControls(); DrawerView.Open(); }
    private void CloseDrawer() => DrawerView.Close();

    private async void PickFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择画集图片目录", Multiselect = false };
        if (Directory.Exists(currentDirectory)) dialog.InitialDirectory = currentDirectory;
        if (dialog.ShowDialog(this) != true) return;
        CloseDrawer();
        store.Directory = dialog.FolderName;
        await LoadDirectoryAsync(dialog.FolderName);
    }

    private async void RescanClick(object sender, RoutedEventArgs e) => await LoadDirectoryAsync(currentDirectory);

    private void WindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool typingInInput = Keyboard.FocusedElement is TextBox;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None)
        {
            ShortcutSheet.Toggle();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.OemQuestion && Keyboard.Modifiers == ModifierKeys.Shift && !typingInInput)
        {
            ShortcutSheet.Toggle();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Left or Key.Right)
        {
            e.Handled = NavigateHistory(back: key == Key.Left);
            return;
        }
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (currentRoute == GalleryRoute.Anime) { AnimeSearchBox.Focus(); AnimeSearchBox.SelectAll(); }
            else if (currentRoute == GalleryRoute.Audio) { BgmSearchBox.Focus(); BgmSearchBox.SelectAll(); }
            else if (currentRoute == GalleryRoute.Novel)
            {
                if (NovelReaderHost.Content is null) { NovelSearchBox.Focus(); NovelSearchBox.SelectAll(); }
            }
            else FocusSearchAndOpenDropdown();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None && HandleGlobalEscape()) e.Handled = true;
        else if (e.Key == Key.Space && currentRoute == GalleryRoute.Audio && Keyboard.Modifiers == ModifierKeys.None && !BgmSearchBox.IsKeyboardFocused && bgmView is { HasOverlayOpen: false })
        {
            bgmView.TogglePlay();
            e.Handled = true;
        }
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (currentRoute == GalleryRoute.Anime) EnsureAnimeView().OpenSourcesDrawer();
            else OpenDrawer();
            e.Handled = true;
        }
        else if (Lightbox.IsOpen)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && !SearchBox.IsKeyboardFocused && !SearchOverlay.IsOpen && !DrawerView.IsOpen && !ShortcutSheet.IsOpen)
            {
                e.Handled = Lightbox.HandleKey(e.Key);
            }
        }
        else if (currentRoute != GalleryRoute.Novel && e.Key is Key.Home or Key.End && Keyboard.Modifiers == ModifierKeys.None && !typingInInput)
        {
            if (GetActiveScroller() is { } scroller)
            {
                if (e.Key == Key.Home) scroller.ScrollToTop();
                else scroller.ScrollToBottom();
                e.Handled = true;
            }
        }
    }

    private void WindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2)
        {
            e.Handled = NavigateHistory(back: e.ChangedButton == MouseButton.XButton1);
        }
    }

    private bool NavigateHistory(bool back)
    {
        if (back && Lightbox.IsOpen)
        {
            Lightbox.Close();
            return true;
        }
        var entry = back ? navHistory.GoBack() : navHistory.GoForward();
        if (entry is null || !Enum.TryParse<GalleryRoute>(entry.Module, out var route)) return false;
        replayingHistory = true;
        try
        {
            openChapter = route == GalleryRoute.Collections && entry.SubRoute == "detail" && entry.TargetId is { Length: > 0 } title
                ? fullCollection.Chapters.FirstOrDefault(c => string.Equals(c.Title, title, StringComparison.OrdinalIgnoreCase))
                : null;
            SwitchRoute(route);
        }
        finally
        {
            replayingHistory = false;
        }
        return true;
    }

    private void WindowDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Any(p => Directory.Exists(p) || p.EndsWith(".epub", StringComparison.OrdinalIgnoreCase)))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private async void WindowDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0)
        {
            return;
        }
        string? folder = paths.FirstOrDefault(Directory.Exists);
        if (folder is not null)
        {
            e.Handled = true;
            if (string.Equals(Path.GetFullPath(folder), Path.GetFullPath(currentDirectory.Length > 0 ? currentDirectory : folder + "_"), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            CloseDrawer();
            store.Directory = folder;
            ToastHostControl.Show($"正在打开目录：{Path.GetFileName(folder.TrimEnd('\\', '/'))}", ToastLevel.Info);
            await LoadDirectoryAsync(folder);
            return;
        }

        var epubs = paths.Where(p => File.Exists(p) && p.EndsWith(".epub", StringComparison.OrdinalIgnoreCase)).ToList();
        if (epubs.Count == 0) return;
        e.Handled = true;
        SwitchRoute(GalleryRoute.Novel);
        int imported = 0;
        foreach (string epub in epubs)
        {
            try
            {
                await NativeNovelImport.CopyAsync(epub, store.ManagedNovelDirectory, CancellationToken.None);
                imported++;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ToastHostControl.Show($"导入失败：{Path.GetFileName(epub)}（{ex.Message}）", ToastLevel.Error);
            }
        }
        if (imported > 0)
        {
            NovelShelfControl.OnRouteShown(isReading: false);
            ToastHostControl.Show($"已导入 {imported} 本 EPUB 至托管书架。", ToastLevel.Success);
        }
    }

    /// <summary>按 DESIGN.md 3.3 规定的 7 层 Z-Order 逐层关闭最顶层弹层或清空当前搜索。</summary>
    private bool HandleGlobalEscape()
    {
        if (Lightbox.IsOpen && Lightbox.ExitZoomIfActive()) return true;
        if (currentRoute == GalleryRoute.Novel && NovelReaderHost.Content is NovelReaderView nr && nr.CloseZoomIfOpen()) return true;
        if (ShortcutSheet.IsOpen) { ShortcutSheet.Close(); return true; }
        if (NovelShelfControl.IsGroupOverlayOpen) { NovelShelfControl.CloseGroupEditor(); return true; }
        if (currentRoute == GalleryRoute.Audio && bgmView?.CloseModalIfOpen() == true) return true;
        if (SearchOverlay.IsOpen) { CloseSearchDropdown(); RouteHost.Focus(); return true; }
        if (DrawerView.IsOpen) { CloseDrawer(); return true; }
        if (currentRoute == GalleryRoute.Anime && animeView?.CloseDrawerIfOpen() == true) return true;
        if (currentRoute == GalleryRoute.Audio && bgmView?.CloseDrawerIfOpen() == true) return true;
        if (currentRoute == GalleryRoute.Novel && NovelShelfControl.CloseImportBarIfOpen()) { NovelImportTools.Focus(); return true; }
        if (Lightbox.IsOpen) { Lightbox.Close(); return true; }
        if (currentRoute == GalleryRoute.Novel && NovelReaderHost.Content is NovelReaderView reader && reader.HandleEscape()) return true;
        if (currentRoute == GalleryRoute.Anime && animeView?.HandleEscape() == true) return true;
        if (currentRoute == GalleryRoute.Audio && bgmView?.CloseOverlays() == true) return true;
        if (SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0) { SearchBox.Clear(); RouteHost.Focus(); return true; }
        if (NovelSearchBox.IsKeyboardFocused && NovelSearchBox.Text.Length > 0) { NovelSearchBox.Clear(); RouteHost.Focus(); return true; }
        if (BgmSearchBox.IsKeyboardFocused && BgmSearchBox.Text.Length > 0) { BgmSearchBox.Clear(); RouteHost.Focus(); return true; }
        if (AnimeSearchBox.IsKeyboardFocused && AnimeSearchBox.Text.Length > 0) { AnimeSearchBox.Clear(); RouteHost.Focus(); return true; }
        return false;
    }

    private void MinClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void MaxClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void CloseWindowClick(object sender, RoutedEventArgs e) => Close();

    private void CancelScan() { scanToken?.Cancel(); scanToken?.Dispose(); scanToken = null; }

    private void LoadingCancelClick(object sender, RoutedEventArgs e)
    {
        CancelScan();
        LoadingBanner.Visibility = Visibility.Collapsed;
        if (fullCollection.Chapters.Count == 0) ShowEmptyState(null);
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
