using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using PrismShelf.Atelier;
using PrismShelf.Core.Storage;
using PrismShelf.Features.Audio.Engine;

namespace PrismShelf.Features.Audio;

/// <summary>原声唱片馆四个子路由。</summary>
internal enum BgmRoute
{
    Shelf,
    Albums,
    Favorites,
    Composers,
}

/// <summary>供唱片墙绑定的轻量视图项。</summary>
internal sealed record BgmAlbumCardItem(
    string Id,
    string CatalogNumber,
    string Title,
    string Composer,
    string TypoTitle,
    string TrackCountLabel,
    ImageSource? Cover,
    bool IsActiveAlbum,
    AudioAlbum Album);

/// <summary>供曲目清单绑定的轻量视图项。</summary>
internal sealed record BgmTrackRowItem(
    string TrackNumber,
    string Title,
    string Subtitle,
    string Composer,
    string DurationLabel,
    bool IsFavorite,
    bool IsPlayingTrack,
    AudioTrack Track);

/// <summary>
/// V009 · 雅集流光原声唱片馆实现。
/// 采用 QQ 音乐 / 酷狗式通栏底部播控坞与向上滑出全屏沉浸歌词页，
/// 支持旋转侧滑黑胶、双语滚动歌词、点击歌词行跳进度、6 路氛围白噪音、A-B 循环与定时休眠。
/// </summary>
public partial class BgmShelfView : UserControl
{
    private static readonly HashSet<string> AudioWatchExtensions = new(
        AudioMetadataReader.SupportedExtensions.Append(".lrc"),
        StringComparer.OrdinalIgnoreCase);

    private readonly AudioPlaybackController controller = new();
    private readonly DirectoryWatchService audioWatcher = new();
    private readonly SmtcBridge smtc;
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private readonly DispatcherTimer prefSaveDebounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private readonly DoubleAnimation spinAnimation = new(0, 360, TimeSpan.FromSeconds(18))
    {
        RepeatBehavior = RepeatBehavior.Forever,
    };

    private readonly List<(Border Box, TextBlock Primary, TextBlock? Sub, TextBlock? Trans, TimeSpan Time)> lyricNodes = [];
    private AtelierStore? store;
    private AudioCollection collection = AudioCollection.Empty;
    private CancellationTokenSource? scanToken;
    private BgmRoute activeRoute = BgmRoute.Shelf;
    private string activeMood = "全部原声";
    private string searchQuery = "";
    private string? selectedAlbumId;
    private string? renderedLyricTrackPath;
    private int activeLyricIndex = -1;
    private bool showBilingual = true;
    private bool isLoadedOnce;
    private bool isScanning;
    private bool isHeroSpinning;
    private bool isLyricsSpinning;
    private bool? lastSlidePlayingState;
    private bool isLyricsSheetClosing;
    private bool syncSliderGuard;

    public BgmShelfView()
    {
        InitializeComponent();
        smtc = new SmtcBridge(Dispatcher);
        smtc.PlayRequested += () => controller.Resume();
        smtc.PauseRequested += () => controller.Pause();
        smtc.NextRequested += () => controller.Next();
        smtc.PreviousRequested += () => controller.Previous();
        smtc.SeekRequested += pos => controller.Seek(pos);
        Timeline.SetDesiredFrameRate(spinAnimation, 30);
        InitIcons();
        IsVisibleChanged += (_, _) => UpdateDiscAnimations();
        controller.StateChanged += (_, _) => OnPlaybackStateChanged();
        controller.Ambient.StateChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (store is null) return;
            RenderQuickAmbientPills();
            RenderLyricsAmbientChips();
            UpdatePlayerBar();
            PlaybackChanged?.Invoke(this, EventArgs.Empty);
        });
        controller.StatusMessage += (_, message) => ShowStatus(message);
        statusTimer.Tick += (_, _) =>
        {
            statusTimer.Stop();
            BgmProgressCapsule.Visibility = Visibility.Collapsed;
        };
        prefSaveDebounce.Tick += (_, _) =>
        {
            prefSaveDebounce.Stop();
            SaveAudioPreferences();
        };
        ProgressTrack.SizeChanged += (_, _) => UpdateProgressBars();
        LyricsProgressTrack.SizeChanged += (_, _) => UpdateProgressBars();
        HeroSleeveFrame.SizeChanged += (_, e) =>
        {
            var clip = new RectangleGeometry(new Rect(e.NewSize), 10, 10);
            clip.Freeze();
            HeroSleeveFrame.Clip = clip;
        };
        LyricsSleeveFrame.SizeChanged += (_, e) =>
        {
            var clip = new RectangleGeometry(new Rect(e.NewSize), 12, 12);
            clip.Freeze();
            LyricsSleeveFrame.Clip = clip;
        };
    }

    /// <summary>顶部状态胶囊文字变化时通知宿主窗口同步。</summary>
    public event EventHandler<string>? SummaryChanged;

    /// <summary>珍藏红心计数变化时通知宿主窗口同步。</summary>
    public event EventHandler<int>? FavoriteCountChanged;

    /// <summary>用户点击「设为伴读背景」时通知宿主窗口切回画集或文库并展示伴读胶囊。</summary>
    public event EventHandler? CompanionRequested;

    /// <summary>播放状态或曲目切换时通知宿主窗口更新跨馆伴读胶囊。</summary>
    public event EventHandler? PlaybackChanged;

    internal bool HasActivePlayback => controller.HasActiveSession;
    internal bool IsCurrentlyPlaying => controller.IsPlaying;
    internal bool HasOverlayOpen =>
        BgmDrawerOverlay.Visibility == Visibility.Visible ||
        BgmSleepOverlay.Visibility == Visibility.Visible ||
        BgmLyricsSheet.Visibility == Visibility.Visible;
    internal bool IsLoadedOnce => isLoadedOnce;

    internal AudioTrack? CurrentTrack => controller.CurrentTrack;
    internal AudioAlbum? CurrentAlbum => controller.CurrentTrack is { } t ? collection.FindAlbum(t.AlbumId) : null;
    internal int ActiveAmbientCount => controller.Ambient.ActiveCount;
    internal string PlaybackPositionText =>
        $"{AudioLyricLine.FormatDuration(controller.Position)} / {AudioLyricLine.FormatDuration(controller.Duration)}";

    /// <summary>同步主窗口当前晴空 / 星夜外观资源，确保子控件内动态色板即时切换。</summary>
    internal void SyncThemeResources(ResourceDictionary hostResources)
    {
        foreach (string key in ThemeBrushKeys)
        {
            if (hostResources.Contains(key))
            {
                Resources[key] = hostResources[key];
            }
        }
    }

    private static readonly string[] ThemeBrushKeys =
    [
        "CanvasBg", "CanvasDotBrush", "HeaderBg", "RailBg", "CardBg", "CardSoftBg",
        "CelBorderBrush", "CelShadowBrush", "InkPrimary", "InkSecondary", "InkMuted",
        "HoverSurface", "InputBg", "DrawerBg", "BrandBlue", "BrandSky", "BrandTint",
        "BrandInk", "SakuraPink", "SakuraSoft", "CelYellow", "CelYellowInk",
        "IslandBg", "IslandBorder", "IslandBarBg", "IslandBarFill", "Hairline",
        "SearchBg", "KeycapBg", "DropdownBg",
    ];

    /// <summary>绑定宿主窗口 HWND 以启用 Windows SMTC 系统媒体传输控件。</summary>
    internal void AttachWindowHost(Window hostWindow) => smtc.AttachWindow(hostWindow);

    /// <summary>注入主窗口存储并恢复音频偏好与 6 路环境声状态。</summary>
    internal void Initialize(AtelierStore atelierStore)
    {
        store = atelierStore;
        var prefs = store.AudioSettings;
        syncSliderGuard = true;
        BarVolumeSlider.Value = prefs.Muted ? 0 : prefs.Volume;
        LyricsVolumeSlider.Value = prefs.Muted ? 0 : prefs.Volume;
        syncSliderGuard = false;
        controller.ApplyPreferences(prefs);
        EmitSummary();
    }

    /// <summary>首次进入原声路由时惰性扫描本地目录，不拖慢画集与文库启动。</summary>
    internal async Task EnsureLoadedAsync()
    {
        if (isLoadedOnce || isScanning) return;
        isLoadedOnce = true;
        await ReloadDirectoryAsync(store?.AudioDirectory ?? "");
    }

    /// <summary>切换子路由（唱片架 / 专辑库 / 珍藏歌单 / 作曲家）。</summary>
    internal void SetRoute(BgmRoute route)
    {
        activeRoute = route;
        ShelfRoutePanel.Visibility = route == BgmRoute.Shelf ? Visibility.Visible : Visibility.Collapsed;
        AlbumsRoutePanel.Visibility = route == BgmRoute.Albums ? Visibility.Visible : Visibility.Collapsed;
        FavoritesRoutePanel.Visibility = route == BgmRoute.Favorites ? Visibility.Visible : Visibility.Collapsed;
        ComposersRoutePanel.Visibility = route == BgmRoute.Composers ? Visibility.Visible : Visibility.Collapsed;
        MainScroll.ScrollToVerticalOffset(0);
        RenderAll();
    }

    /// <summary>实时应用顶栏搜索关键词。</summary>
    internal void ApplySearch(string query)
    {
        searchQuery = query?.Trim() ?? "";
        RenderAll();
    }

    /// <summary>打开原生目录选择框并异步只读扫描原声馆藏。</summary>
    internal async void PromptPickFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择本地原声音乐目录（只读扫描）",
            Multiselect = false,
        };
        if (store is not null && Directory.Exists(store.AudioDirectory))
        {
            dialog.InitialDirectory = store.AudioDirectory;
        }
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        store?.SelectAudioDirectory(dialog.FolderName);
        isLoadedOnce = true;
        await ReloadDirectoryAsync(dialog.FolderName);
    }

    /// <summary>向上弹出全屏沉浸歌词页（供跨馆伴读胶囊及底部播控栏调用）。</summary>
    internal void OpenLyricsSheet()
    {
        if (collection.Albums.Count == 0) return;
        var cur = controller.CurrentTrack ?? collection.FindAlbum(selectedAlbumId)?.Tracks.FirstOrDefault();
        var alb = cur is not null ? collection.FindAlbum(cur.AlbumId) : collection.FindAlbum(selectedAlbumId);
        if (alb is null) return;

        isLyricsSheetClosing = false;
        RenderLyricsSheet(alb, cur, forceRebuild: true);
        UpdatePlayerBar();

        bool wasCollapsed = BgmLyricsSheet.Visibility != Visibility.Visible;
        BgmLyricsSheet.Visibility = Visibility.Visible;

        if (wasCollapsed)
        {
            double startY = Math.Max(420, ActualHeight > 100 ? ActualHeight : 680);
            LyricsSheetTransform.BeginAnimation(TranslateTransform.YProperty, null);
            BgmLyricsSheet.BeginAnimation(OpacityProperty, null);
            LyricsSheetTransform.Y = startY;
            BgmLyricsSheet.Opacity = 0.2;

            var slide = new DoubleAnimation(startY, 0, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            var fade = new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(240))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            };
            LyricsSheetTransform.BeginAnimation(TranslateTransform.YProperty, slide);
            BgmLyricsSheet.BeginAnimation(OpacityProperty, fade);
        }

        UpdateLyricsDiscSlide(controller.IsPlaying);
        UpdateDiscAnimations();
    }

    /// <summary>向下收起沉浸歌词页。</summary>
    private void CloseLyricsSheet()
    {
        if (BgmLyricsSheet.Visibility != Visibility.Visible || isLyricsSheetClosing) return;
        isLyricsSheetClosing = true;
        double endY = Math.Max(420, ActualHeight > 100 ? ActualHeight : 680);
        var slide = new DoubleAnimation(LyricsSheetTransform.Y, endY, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        var fade = new DoubleAnimation(BgmLyricsSheet.Opacity, 0, TimeSpan.FromMilliseconds(200));
        slide.Completed += (_, _) =>
        {
            if (!isLyricsSheetClosing) return;
            isLyricsSheetClosing = false;
            BgmLyricsSheet.Visibility = Visibility.Collapsed;
            LyricsSheetTransform.BeginAnimation(TranslateTransform.YProperty, null);
            BgmLyricsSheet.BeginAnimation(OpacityProperty, null);
            LyricsSheetTransform.Y = 0;
            BgmLyricsSheet.Opacity = 0;
            UpdateDiscAnimations();
        };
        LyricsSheetTransform.BeginAnimation(TranslateTransform.YProperty, slide);
        BgmLyricsSheet.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>供跨馆伴读胶囊转发播放/暂停与上下曲操作。</summary>
    internal void TogglePlay() => controller.TogglePlay();
    internal void PlayPrevious() => controller.Previous();
    internal void PlayNext() => controller.Next();

    /// <summary>仅当休眠弹窗打开时关闭并返回 true。</summary>
    internal bool CloseModalIfOpen()
    {
        if (BgmSleepOverlay.Visibility == Visibility.Visible)
        {
            BgmSleepOverlay.Visibility = Visibility.Collapsed;
            return true;
        }
        return false;
    }

    /// <summary>仅当混音或队列抽屉打开时关闭并返回 true。</summary>
    internal bool CloseDrawerIfOpen()
    {
        if (BgmDrawerOverlay.Visibility == Visibility.Visible)
        {
            BgmDrawerOverlay.Visibility = Visibility.Collapsed;
            return true;
        }
        return false;
    }

    /// <summary>按 Esc 分层收起：优先子抽屉与休眠弹窗，再收起沉浸歌词页。</summary>
    internal bool CloseOverlays()
    {
        if (CloseModalIfOpen()) return true;
        if (CloseDrawerIfOpen()) return true;
        if (BgmLyricsSheet.Visibility == Visibility.Visible)
        {
            CloseLyricsSheet();
            return true;
        }
        return false;
    }

    /// <summary>释放音频播放器与后台扫描令牌，并立即刷盘播放断点。</summary>
    internal void Shutdown()
    {
        prefSaveDebounce.Stop();
        statusTimer.Stop();
        audioWatcher.Dispose();
        CancelScan();
        SaveAudioPreferences();
        smtc.Dispose();
        controller.Dispose();
    }

    private void InitIcons()
    {
        HeroPlayIcon.Data = AtelierIcons.Play;
        HeroCompanionIcon.Data = AtelierIcons.PinOut;
        HeroLyricsIcon.Data = AtelierIcons.Lyrics;
        QuickMixerIcon.Data = AtelierIcons.Sliders;
        BarShuffleIcon.Data = AtelierIcons.Shuffle;
        BarPrevIcon.Data = AtelierIcons.SkipPrev;
        BarPlayIcon.Data = AtelierIcons.Play;
        BarNextIcon.Data = AtelierIcons.SkipNext;
        BarRepeatIcon.Data = AtelierIcons.Repeat;
        BarMixerIcon.Data = AtelierIcons.Sliders;
        BarQueueIcon.Data = AtelierIcons.QueueList;
        BarSleepIcon.Data = AtelierIcons.Clock;
        BarMuteIcon.Data = AtelierIcons.VolumeHigh;
        BarFavIcon.Data = AtelierIcons.HeartOutline;
        EmptyDiscIcon.Data = AtelierIcons.Disc;

        LyricsShuffleIcon.Data = AtelierIcons.Shuffle;
        LyricsPrevIcon.Data = AtelierIcons.SkipPrev;
        LyricsPlayIcon.Data = AtelierIcons.Play;
        LyricsNextIcon.Data = AtelierIcons.SkipNext;
        LyricsRepeatIcon.Data = AtelierIcons.Repeat;
        LyricsMixerIcon.Data = AtelierIcons.Sliders;
        LyricsQueueIcon.Data = AtelierIcons.QueueList;
        LyricsMuteIcon.Data = AtelierIcons.VolumeHigh;
        LyricsFavIcon.Data = AtelierIcons.HeartOutline;
    }

    private async Task ReloadDirectoryAsync(string directory)
    {
        CancelScan();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            audioWatcher.Stop();
            collection = AudioCollection.Empty;
            selectedAlbumId = null;
            controller.SetQueue([]);
            RenderAll();
            EmitSummary();
            return;
        }

        isScanning = true;
        var work = new CancellationTokenSource();
        scanToken = work;
        ShowStatus("正在只读扫描原声目录…", busy: true);
        var progress = new Progress<string>(msg =>
        {
            if (ReferenceEquals(scanToken, work) && !work.IsCancellationRequested)
            {
                ShowStatus(msg, busy: true);
            }
        });

        try
        {
            var result = await AudioCatalog.LoadAsync(directory, progress, work.Token);
            if (!ReferenceEquals(scanToken, work) || work.IsCancellationRequested) return;
            collection = result;
            selectedAlbumId = collection.Albums.FirstOrDefault()?.Id;
            controller.SetQueue(collection.Tracks);
            if (!controller.HasActiveSession && store?.AudioSettings is { LastTrackPath: { Length: > 0 } lastPath } prefs)
            {
                if (collection.FindTrack(lastPath) is { } resumeTrack)
                {
                    selectedAlbumId = resumeTrack.AlbumId;
                    controller.PrepareTrack(resumeTrack, TimeSpan.FromSeconds(Math.Max(0, prefs.LastPositionSeconds)));
                }
            }
            isScanning = false;
            BgmProgressCapsule.Visibility = Visibility.Collapsed;
            RenderAll();
            EmitSummary();
            string watched = directory;
            audioWatcher.Watch(
                watched,
                includeSubdirectories: true,
                AudioWatchExtensions,
                () => Dispatcher.BeginInvoke(() =>
                {
                    if (!isScanning && string.Equals(store?.AudioDirectory, watched, StringComparison.OrdinalIgnoreCase))
                    {
                        _ = ReloadDirectoryAsync(watched);
                    }
                }),
                debounceMilliseconds: 500);
        }
        catch (OperationCanceledException)
        {
            isScanning = false;
            ShowStatus("已取消扫描，未修改任何文件。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            isScanning = false;
            collection = AudioCollection.Empty;
            EmptyHintText.Text = $"读取原声目录时出错：{ex.Message}";
            RenderAll();
            ShowStatus("扫描失败：" + ex.Message);
        }
    }

    private void RenderAll()
    {
        bool empty = collection.Albums.Count == 0;
        BgmEmptyState.Visibility = empty && !isScanning ? Visibility.Visible : Visibility.Collapsed;
        MainScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        BgmPlayerBar.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        FavoriteCountChanged?.Invoke(this, FavoriteTrackCount());
        EmitSummary();

        if (empty)
        {
            UpdateDiscAnimations();
            return;
        }

        var filteredAlbums = FilterAlbums();
        var heroAlbum = collection.FindAlbum(selectedAlbumId) ?? filteredAlbums.FirstOrDefault() ?? collection.Albums[0];
        selectedAlbumId = heroAlbum.Id;

        RenderHero(heroAlbum);
        RenderMoodStrips();
        RenderQuickAmbientPills();

        var activeAlbumId = controller.CurrentTrack?.AlbumId;
        ShelfAlbumGrid.ItemsSource = filteredAlbums.Select(a => ToAlbumItem(a, activeAlbumId)).ToList();
        ShelfCountBadge.Text = $"{filteredAlbums.Count} 辑";
        AllAlbumsGrid.ItemsSource = filteredAlbums.Select(a => ToAlbumItem(a, activeAlbumId)).ToList();
        AlbumsCountBadge.Text = $"{filteredAlbums.Count} 辑";

        TrackPanelTitle.Text = $"{heroAlbum.Code} · 曲目清单";
        TrackPanelCount.Text = $"{heroAlbum.Tracks.Count} TRACKS";
        HeroTrackList.ItemsSource = heroAlbum.Tracks.Select(ToTrackRowItem).ToList();

        var favTracks = collection.Tracks
            .Where(t => store?.IsAudioFavorite(t.FilePath) == true)
            .Where(MatchesSearch)
            .ToList();
        FavoritesCountBadge.Text = $"{favTracks.Count} 首";
        FavoritesTrackList.ItemsSource = favTracks.Select(ToTrackRowItem).ToList();
        FavoritesEmptyHint.Visibility = favTracks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        var composers = collection.Composers
            .Where(c => searchQuery.Length == 0 ||
                c.Name.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
                c.RepresentativeWork.Contains(searchQuery, StringComparison.OrdinalIgnoreCase))
            .ToList();
        ComposersCountBadge.Text = $"{composers.Count} 位";
        ComposersGrid.ItemsSource = composers;

        UpdatePlayerBar();
        if (BgmLyricsSheet.Visibility == Visibility.Visible)
        {
            var cur = controller.CurrentTrack ?? heroAlbum.Tracks.FirstOrDefault();
            var alb = cur is not null ? collection.FindAlbum(cur.AlbumId) ?? heroAlbum : heroAlbum;
            RenderLyricsSheet(alb, cur, forceRebuild: cur?.FilePath != renderedLyricTrackPath);
        }
    }

    private void RenderHero(AudioAlbum album)
    {
        HeroCoverHost.Content = album;
        HeroDiscCat.Text = album.CatalogNumber;
        HeroDiscYear.Text = album.Year;
        HeroObiCat.Text = album.CatalogNumber;
        HeroObiText.Text = album.ObiText.Length > 6 ? album.ObiText[..6] : album.ObiText;
        HeroFormatBadge.Text = album.FormatLabel.Split(' ')[0];
        HeroCategoryBadge.Text = album.Category;
        HeroMoodBadges.ItemsSource = album.Moods;
        HeroCodeText.Text = album.Code;
        HeroTitleText.Text = album.Title;
        HeroSubtitleText.Text = $"{album.WorkName} · {album.Label} · {album.Year}";
        HeroSpecComposer.Text = album.Composer;
        HeroSpecFormat.Text = album.FormatLabel;
        HeroSpecCatalog.Text = album.CatalogSummary;

        bool isHeroPlaying = controller.IsPlaying && controller.CurrentTrack?.AlbumId == album.Id;
        HeroPlayIcon.Data = isHeroPlaying ? AtelierIcons.Pause : AtelierIcons.Play;
        HeroPlayLabel.Text = isHeroPlaying ? "暂停试听" : "立即播放";
        UpdateDiscAnimations();
    }

    private void RenderMoodStrips()
    {
        MoodTapeStrip.Children.Clear();
        AlbumsMoodFilter.Children.Clear();
        foreach (string mood in AudioCatalog.DefaultMoods)
        {
            string captured = mood;
            bool selected = string.Equals(activeMood, mood, StringComparison.OrdinalIgnoreCase);

            var chipBtn = new Button
            {
                Content = mood,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Tag = selected ? "active" : null,
                Padding = new Thickness(14, 6, 14, 6),
                FontSize = 12,
                Margin = new Thickness(0, 0, 8, 2),
            };
            chipBtn.Click += (_, _) =>
            {
                activeMood = captured;
                RenderAll();
            };
            MoodTapeStrip.Children.Add(chipBtn);

            var filterChip = new Button
            {
                Content = mood,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Tag = selected ? "active" : null,
                Padding = new Thickness(11, 4, 11, 4),
                FontSize = 11.5,
                Margin = new Thickness(6, 0, 0, 0),
            };
            filterChip.Click += (_, _) =>
            {
                activeMood = captured;
                RenderAll();
            };
            AlbumsMoodFilter.Children.Add(filterChip);
        }
    }

    private void RenderQuickAmbientPills()
    {
        QuickAmbientPills.Children.Clear();
        int activeCount = controller.Ambient.ActiveCount;
        QuickMixerBtn.Content = $"6 路调音 ({activeCount})";

        foreach (var ch in AmbientMixerProvider.Channels)
        {
            string key = ch.Key;
            bool on = controller.Ambient.GetChannel(key).Enabled;
            var btn = new Button
            {
                Content = ch.Label,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Tag = on ? "active" : null,
                Padding = new Thickness(11, 5, 11, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 7, 7),
            };
            btn.Click += (_, _) =>
            {
                controller.Ambient.ToggleChannel(key);
                SaveAudioPreferences();
                RenderQuickAmbientPills();
                RenderLyricsAmbientChips();
                UpdatePlayerBar();
                PlaybackChanged?.Invoke(this, EventArgs.Empty);
                ShowStatus($"{ch.Label} · {(controller.Ambient.GetChannel(key).Enabled ? "已开启" : "已关闭")}");
            };
            QuickAmbientPills.Children.Add(btn);
        }
    }

    private void RenderLyricsAmbientChips()
    {
        LyricsAmbientChips.Children.Clear();
        foreach (var ch in AmbientMixerProvider.Channels.Take(3))
        {
            string key = ch.Key;
            bool on = controller.Ambient.GetChannel(key).Enabled;
            var btn = new Button
            {
                Content = ch.Label,
                Style = (Style)Resources["LyricsGlassBtn"],
                Tag = on ? "active" : null,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11,
                Margin = new Thickness(0, 0, 6, 0),
            };
            btn.Click += (_, _) =>
            {
                controller.Ambient.ToggleChannel(key);
                SaveAudioPreferences();
                RenderQuickAmbientPills();
                RenderLyricsAmbientChips();
                UpdatePlayerBar();
                PlaybackChanged?.Invoke(this, EventArgs.Empty);
            };
            LyricsAmbientChips.Children.Add(btn);
        }
    }

    private void RenderLyricsSheet(AudioAlbum album, AudioTrack? track, bool forceRebuild)
    {
        LyricsBackdropImage.Source = album.Cover;
        LyricsCoverHost.Content = album;
        LyricsDiscCat.Text = album.CatalogNumber;
        LyricsDiscYear.Text = album.Year;
        LyricsObiCat.Text = album.CatalogNumber;
        LyricsObiText.Text = album.ObiText.Length > 6 ? album.ObiText[..6] : album.ObiText;
        LyricsSheetAlbumMeta.Text = $"{album.Code} · {album.Title}";
        LyricsSheetFormatBadge.Text = (track?.FormatLabel ?? album.FormatLabel).Split(' ')[0];
        LyricsTrackTitle.Text = track?.Title ?? album.Title;
        LyricsTrackArtist.Text = track is not null ? $"{track.Composer} · {track.WorkName}" : $"{album.Composer} · {album.WorkName}";
        LyricsTrackCatalog.Text = $"{album.CatalogNumber} · {album.Label} · {album.Year}";
        LyricsBilingualBtn.Tag = showBilingual ? "active" : null;
        RenderLyricsAmbientChips();

        string? trackPath = track?.FilePath;
        if (!forceRebuild && string.Equals(trackPath, renderedLyricTrackPath, StringComparison.OrdinalIgnoreCase))
        {
            HighlightActiveLyric(track, autoScroll: false);
            return;
        }

        renderedLyricTrackPath = trackPath;
        activeLyricIndex = -1;
        lyricNodes.Clear();
        LyricsLinesHost.Children.Clear();

        var lyrics = track?.Lyrics ?? [];
        if (lyrics.Count == 0)
        {
            var noteBox = new Border
            {
                CornerRadius = new CornerRadius(14),
                Background = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(24, 22, 24, 22),
                Margin = new Thickness(0, 64, 0, 0),
                MaxWidth = 460,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            var ns = new StackPanel();
            ns.Children.Add(new TextBlock
            {
                Text = "暂无同步歌词",
                FontFamily = new FontFamily("pack://application:,,,/Assets/Fonts/#Noto Serif SC"),
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
            });
            ns.Children.Add(new TextBlock
            {
                Text = "未检测到同名 .lrc 文件或内嵌歌词，为你呈现本辑小册子摘录：",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(0xAA, 0xD4, 0xDD, 0xEE)),
                Margin = new Thickness(0, 6, 0, 14),
                TextWrapping = TextWrapping.Wrap,
            });
            ns.Children.Add(new TextBlock
            {
                Text = album.LinerNotes,
                FontSize = 13.5,
                LineHeight = 23,
                Foreground = new SolidColorBrush(Color.FromArgb(0xEC, 0xF2, 0xF5, 0xFA)),
                TextWrapping = TextWrapping.Wrap,
            });
            noteBox.Child = ns;
            LyricsLinesHost.Children.Add(noteBox);
            return;
        }

        for (int idx = 0; idx < lyrics.Count; idx++)
        {
            var line = lyrics[idx];
            var capturedTime = line.Time;
            var capturedTrack = track;
            var rowBtn = new Button
            {
                Style = (Style)Application.Current.MainWindow.Resources["BareButton"],
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 10),
                Cursor = Cursors.Hand,
            };
            var box = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Background = Brushes.Transparent,
            };
            var ls = new StackPanel();
            var primary = new TextBlock
            {
                Text = line.Primary,
                FontFamily = new FontFamily("pack://application:,,,/Assets/Fonts/#Noto Serif SC"),
                FontSize = 16.5,
                FontWeight = FontWeights.Normal,
                Foreground = new SolidColorBrush(Color.FromArgb(0x88, 0xE6, 0xEC, 0xF8)),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 26,
            };
            ls.Children.Add(primary);

            TextBlock? sub = null;
            if (!string.IsNullOrWhiteSpace(line.Secondary))
            {
                sub = new TextBlock
                {
                    Text = line.Secondary,
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 10.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x5A, 0xC8, 0xD3, 0xE8)),
                    Margin = new Thickness(0, 2, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    Visibility = showBilingual ? Visibility.Visible : Visibility.Collapsed,
                };
                ls.Children.Add(sub);
            }

            TextBlock? trans = null;
            if (!string.IsNullOrWhiteSpace(line.Translation))
            {
                trans = new TextBlock
                {
                    Text = line.Translation,
                    FontSize = 12.5,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x72, 0xD4, 0xDE, 0xF0)),
                    Margin = new Thickness(0, 3, 0, 0),
                    TextWrapping = TextWrapping.Wrap,
                    Visibility = showBilingual ? Visibility.Visible : Visibility.Collapsed,
                };
                ls.Children.Add(trans);
            }

            box.Child = ls;
            rowBtn.Content = box;
            rowBtn.Click += (_, _) =>
            {
                if (capturedTrack is not null && controller.CurrentTrack?.FilePath != capturedTrack.FilePath)
                {
                    controller.PlayTrack(capturedTrack);
                }
                controller.Seek(capturedTime);
                HighlightActiveLyric(capturedTrack, autoScroll: true);
            };
            lyricNodes.Add((box, primary, sub, trans, capturedTime));
            LyricsLinesHost.Children.Add(rowBtn);
        }

        // 在歌词末尾附一份低调的小册子卡片
        var footerNote = new Border
        {
            CornerRadius = new CornerRadius(12),
            Background = new SolidColorBrush(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
            Padding = new Thickness(16, 13, 16, 13),
            Margin = new Thickness(14, 18, 0, 0),
        };
        var fStack = new StackPanel();
        fStack.Children.Add(new TextBlock
        {
            Text = $"{album.CatalogNumber} · LINER NOTES",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 9.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(0x90, 0xA8, 0xC0, 0xFF)),
        });
        fStack.Children.Add(new TextBlock
        {
            Text = album.LinerNotes,
            FontSize = 11.5,
            LineHeight = 19,
            Foreground = new SolidColorBrush(Color.FromArgb(0x9E, 0xD4, 0xDE, 0xF0)),
            Margin = new Thickness(0, 4, 0, 0),
            TextWrapping = TextWrapping.Wrap,
        });
        footerNote.Child = fStack;
        LyricsLinesHost.Children.Add(footerNote);

        HighlightActiveLyric(track, autoScroll: true);
    }

    private void HighlightActiveLyric(AudioTrack? track, bool autoScroll)
    {
        if (lyricNodes.Count == 0 || track is null) return;
        int newIdx = -1;
        for (int i = 0; i < lyricNodes.Count; i++)
        {
            if (controller.Position >= lyricNodes[i].Time)
            {
                newIdx = i;
            }
            else
            {
                break;
            }
        }
        if (newIdx == activeLyricIndex && !autoScroll) return;
        activeLyricIndex = newIdx;

        for (int i = 0; i < lyricNodes.Count; i++)
        {
            bool active = i == newIdx;
            var (box, primary, sub, trans, _) = lyricNodes[i];
            box.Background = active
                ? new SolidColorBrush(Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF))
                : Brushes.Transparent;
            primary.FontSize = active ? 20.5 : 16;
            primary.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
            primary.Foreground = active
                ? Brushes.White
                : new SolidColorBrush(Color.FromArgb(0x78, 0xE2, 0xE8, 0xF4));
            if (sub is not null)
            {
                sub.Foreground = new SolidColorBrush(active
                    ? Color.FromArgb(0xB8, 0xD8, 0xE4, 0xFF)
                    : Color.FromArgb(0x52, 0xC8, 0xD3, 0xE8));
            }
            if (trans is not null)
            {
                trans.FontSize = active ? 13.5 : 12;
                trans.Foreground = new SolidColorBrush(active
                    ? Color.FromArgb(0xE0, 0xF0, 0xF4, 0xFC)
                    : Color.FromArgb(0x68, 0xD4, 0xDE, 0xF0));
            }
        }

        if (autoScroll && newIdx >= 0 && newIdx < lyricNodes.Count && LyricsLinesHost.ActualHeight > 0)
        {
            try
            {
                var target = lyricNodes[newIdx].Box;
                var point = target.TransformToAncestor(LyricsLinesHost).Transform(new Point(0, 0));
                double offset = Math.Max(0, point.Y - LyricsScroll.ViewportHeight * 0.36);
                LyricsScroll.ScrollToVerticalOffset(offset);
            }
            catch (InvalidOperationException)
            {
                // Visual tree not yet measured; next state tick will align smoothly.
            }
        }
    }

    private void UpdatePlayerBar()
    {
        var cur = controller.CurrentTrack;
        var alb = cur is not null ? collection.FindAlbum(cur.AlbumId) : collection.FindAlbum(selectedAlbumId);
        BarCoverHost.Content = alb;
        BarTitleText.Text = cur?.Title ?? alb?.Title ?? "选择一张原声专辑";
        BarArtistText.Text = cur is not null
            ? $"{cur.Composer} · {cur.FormatLabel.Split(' ')[0]}"
            : alb is not null ? $"{alb.Composer} · 点击展开歌词" : "FLAC / WAV / MP3 · 点击展开歌词";

        bool isFav = cur is not null && store?.IsAudioFavorite(cur.FilePath) == true;
        BarFavIcon.SetResourceReference(Shape.StrokeProperty, isFav ? "SakuraPink" : "InkSecondary");
        BarFavIcon.Fill = isFav ? (Brush)FindResource("SakuraPink") : Brushes.Transparent;
        LyricsFavIcon.Stroke = isFav ? (Brush)FindResource("SakuraPink") : new SolidColorBrush(Color.FromRgb(0xDD, 0xE3, 0xF0));
        LyricsFavIcon.Fill = isFav ? (Brush)FindResource("SakuraPink") : Brushes.Transparent;

        var playGeom = controller.IsPlaying ? AtelierIcons.Pause : AtelierIcons.Play;
        BarPlayIcon.Data = playGeom;
        LyricsPlayIcon.Data = playGeom;

        BarShuffleBtn.Tag = controller.PlayMode == AudioPlayMode.Shuffle ? "active" : null;
        LyricsShuffleBtn.Tag = controller.PlayMode == AudioPlayMode.Shuffle ? "active" : null;
        BarRepeatBtn.Tag = controller.PlayMode == AudioPlayMode.Single ? "active" : null;
        LyricsRepeatBtn.Tag = controller.PlayMode == AudioPlayMode.Single ? "active" : null;

        string abText = controller.LoopA is null ? "A-B" : controller.LoopB is null ? "设 B" : "A-B×";
        BarAbBtn.Tag = controller.LoopA is not null ? "active" : null;
        BarAbBtn.Content = abText;
        LyricsAbBtn.Tag = controller.LoopA is not null ? "active" : null;
        LyricsAbBtn.Content = abText;

        BarLyricsBtn.Tag = BgmLyricsSheet.Visibility == Visibility.Visible ? "active" : null;
        BarMixerBtn.Tag = controller.Ambient.ActiveCount > 0 ? "active" : null;
        BarSleepBtn.Tag = controller.SleepLabel.Length > 0 ? "active" : null;

        var muteGeom = controller.IsMuted || controller.Volume == 0 ? AtelierIcons.VolumeMute : AtelierIcons.VolumeHigh;
        BarMuteIcon.Data = muteGeom;
        LyricsMuteIcon.Data = muteGeom;

        BarCurrentTime.Text = AudioLyricLine.FormatDuration(controller.Position);
        BarTotalTime.Text = AudioLyricLine.FormatDuration(controller.Duration);
        LyricsCurTime.Text = BarCurrentTime.Text;
        LyricsTotTime.Text = BarTotalTime.Text;

        UpdateProgressBars();
    }

    private void UpdateProgressBars()
    {
        double durSec = Math.Max(0.1, controller.Duration.TotalSeconds);
        double posSec = Math.Clamp(controller.Position.TotalSeconds, 0, durSec);
        double ratio = posSec / durSec;

        double barW = ProgressTrack.ActualWidth > 10 ? ProgressTrack.ActualWidth : 600;
        ProgressFillBar.Width = Math.Max(0, Math.Min(barW, barW * ratio));

        double lyrW = LyricsProgressTrack.ActualWidth > 10 ? LyricsProgressTrack.ActualWidth : 520;
        LyricsProgressFill.Width = Math.Max(0, Math.Min(lyrW, lyrW * ratio));

        if (controller.LoopA is { } a && controller.LoopB is { } b && b > a)
        {
            double l = Math.Clamp(a.TotalSeconds / durSec, 0, 1);
            double r = Math.Clamp(b.TotalSeconds / durSec, 0, 1);
            Canvas.SetLeft(AbHighlightBar, barW * l);
            AbHighlightBar.Width = Math.Max(4, barW * (r - l));
            AbHighlightBar.Visibility = Visibility.Visible;

            Canvas.SetLeft(LyricsAbHighlight, lyrW * l);
            LyricsAbHighlight.Width = Math.Max(4, lyrW * (r - l));
            LyricsAbHighlight.Visibility = Visibility.Visible;
        }
        else
        {
            AbHighlightBar.Visibility = Visibility.Collapsed;
            LyricsAbHighlight.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPlaybackStateChanged()
    {
        if (controller.CurrentTrack is { } cur)
        {
            bool isHeroPlaying = controller.IsPlaying && cur.AlbumId == selectedAlbumId;
            HeroPlayIcon.Data = isHeroPlaying ? AtelierIcons.Pause : AtelierIcons.Play;
            HeroPlayLabel.Text = isHeroPlaying ? "暂停试听" : "立即播放";
            UpdateDiscAnimations();
            UpdateLyricsDiscSlide(controller.IsPlaying);

            if (BgmLyricsSheet.Visibility == Visibility.Visible)
            {
                if (!string.Equals(cur.FilePath, renderedLyricTrackPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (collection.FindAlbum(cur.AlbumId) is { } alb)
                    {
                        RenderLyricsSheet(alb, cur, forceRebuild: true);
                    }
                }
                else
                {
                    HighlightActiveLyric(cur, autoScroll: true);
                }
            }
        }
        UpdatePlayerBar();
        EmitSummary();
        smtc.UpdateMetadata(controller.CurrentTrack, CurrentAlbum?.Cover);
        smtc.UpdatePlaybackState(controller.IsPlaying, controller.HasActiveSession);
        smtc.UpdateTimeline(controller.Position, controller.Duration);
        PlaybackChanged?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateDiscAnimations()
    {
        bool viewVisible = IsVisible && collection.Albums.Count > 0;
        bool lyricsOpen = BgmLyricsSheet.Visibility == Visibility.Visible;
        bool spinHero = viewVisible && !lyricsOpen && controller.IsPlaying && controller.CurrentTrack?.AlbumId == selectedAlbumId;
        bool spinLyrics = viewVisible && lyricsOpen && controller.IsPlaying;

        if (spinHero != isHeroSpinning)
        {
            isHeroSpinning = spinHero;
            if (spinHero)
            {
                HeroDiscRotate.BeginAnimation(RotateTransform.AngleProperty, spinAnimation);
            }
            else
            {
                double heroAngle = HeroDiscRotate.Angle;
                HeroDiscRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                HeroDiscRotate.Angle = heroAngle;
            }
        }

        if (spinLyrics != isLyricsSpinning)
        {
            isLyricsSpinning = spinLyrics;
            if (spinLyrics)
            {
                LyricsDiscRotate.BeginAnimation(RotateTransform.AngleProperty, spinAnimation);
            }
            else
            {
                double lyrAngle = LyricsDiscRotate.Angle;
                LyricsDiscRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                LyricsDiscRotate.Angle = lyrAngle;
            }
        }
    }

    private void UpdateLyricsDiscSlide(bool playing)
    {
        if (lastSlidePlayingState == playing) return;
        lastSlidePlayingState = playing;
        var anim = new DoubleAnimation(playing ? 92 : 42, TimeSpan.FromMilliseconds(380))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        LyricsDiscSlide.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    private List<AudioAlbum> FilterAlbums() =>
        collection.Albums
            .Where(a => string.Equals(activeMood, "全部原声", StringComparison.OrdinalIgnoreCase) ||
                a.Moods.Contains(activeMood, StringComparer.OrdinalIgnoreCase))
            .Where(a => searchQuery.Length == 0 ||
                a.Title.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
                a.WorkName.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
                a.Composer.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
                a.CatalogNumber.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
                a.Tracks.Any(t => MatchesSearch(t)))
            .ToList();

    private bool MatchesSearch(AudioTrack t) =>
        searchQuery.Length == 0 ||
        t.Title.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
        t.Subtitle.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
        t.Composer.Contains(searchQuery, StringComparison.OrdinalIgnoreCase) ||
        t.AlbumTitle.Contains(searchQuery, StringComparison.OrdinalIgnoreCase);

    private int FavoriteTrackCount() =>
        collection.Tracks.Count(t => store?.IsAudioFavorite(t.FilePath) == true);

    private BgmAlbumCardItem ToAlbumItem(AudioAlbum album, string? activeAlbumId) =>
        new(album.Id, album.CatalogNumber, album.Title, album.Composer, album.TypoTitle,
            album.TrackCountLabel, album.Cover,
            string.Equals(album.Id, activeAlbumId, StringComparison.OrdinalIgnoreCase), album);

    private BgmTrackRowItem ToTrackRowItem(AudioTrack track) =>
        new(track.TrackNumber, track.Title, track.Subtitle, track.Composer, track.DurationLabel,
            store?.IsAudioFavorite(track.FilePath) == true,
            string.Equals(track.FilePath, controller.CurrentTrack?.FilePath, StringComparison.OrdinalIgnoreCase),
            track);

    private void EmitSummary()
    {
        if (searchQuery.Length > 0)
        {
            SummaryChanged?.Invoke(this, $"筛选：{searchQuery}");
            return;
        }
        if (collection.Albums.Count == 0)
        {
            SummaryChanged?.Invoke(this, "0 张原声辑 · 原声唱片架");
            return;
        }
        string sleep = controller.SleepLabel;
        SummaryChanged?.Invoke(this, sleep.Length > 0
            ? $"休眠 {sleep} · {controller.Ambient.ActiveCount} 路氛围"
            : $"{collection.Albums.Count} 张原声辑 · {collection.Tracks.Count} 首精选");
    }

    private void ScheduleSaveAudioPreferences()
    {
        prefSaveDebounce.Stop();
        prefSaveDebounce.Start();
    }

    private void SaveAudioPreferences()
    {
        if (store is null) return;
        var prefs = store.AudioSettings;
        prefs.Volume = controller.Volume;
        prefs.Muted = controller.IsMuted;
        prefs.PlayMode = controller.PlayMode;
        prefs.LastTrackPath = controller.CurrentTrack?.FilePath;
        prefs.LastPositionSeconds = Math.Max(0, controller.Position.TotalSeconds);
        prefs.OutputDeviceId = controller.OutputDeviceId;
        prefs.WasapiExclusive = controller.WasapiExclusive;
        prefs.CrossfadeSeconds = controller.CrossfadeSeconds;
        prefs.ReplayGainEnabled = controller.ReplayGainEnabled;
        prefs.EqEnabled = controller.EqEnabled;
        prefs.EqBands = controller.EqBands;
        prefs.AmbientChannels = controller.Ambient.ExportConfigs();
        store.SaveAudioSettings(prefs);
    }

    private void ShowStatus(string text, bool busy = false)
    {
        statusTimer.Stop();
        BgmProgressText.Text = text;
        BgmProgressCapsule.Visibility = Visibility.Visible;
        BgmProgressBar.IsIndeterminate = busy;
        BgmProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        BgmCancelBtn.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (!busy) statusTimer.Start();
    }

    private void CancelScan()
    {
        scanToken?.Cancel();
        scanToken?.Dispose();
        scanToken = null;
        isScanning = false;
    }

    // ================= 交互事件 =================
    private void PickFolderClick(object sender, RoutedEventArgs e) => PromptPickFolder();
    private void CancelScanClick(object sender, RoutedEventArgs e) { CancelScan(); BgmProgressCapsule.Visibility = Visibility.Collapsed; }

    private void HeroPlayClick(object sender, RoutedEventArgs e)
    {
        var album = collection.FindAlbum(selectedAlbumId);
        if (album is null) return;
        controller.PlayAlbum(album);
        SaveAudioPreferences();
        RenderAll();
    }

    private void HeroCompanionClick(object sender, RoutedEventArgs e)
    {
        if (!controller.HasActiveSession && collection.FindAlbum(selectedAlbumId) is { Tracks.Count: > 0 } album)
        {
            controller.PlayTrack(album.Tracks[0]);
        }
        CompanionRequested?.Invoke(this, EventArgs.Empty);
    }

    private void AlbumCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BgmAlbumCardItem item }) return;
        selectedAlbumId = item.Id;
        if (activeRoute != BgmRoute.Shelf)
        {
            SetRoute(BgmRoute.Shelf);
            return;
        }
        RenderAll();
    }

    private void AlbumCardPlayClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BgmAlbumCardItem item }) return;
        e.Handled = true;
        selectedAlbumId = item.Id;
        controller.PlayAlbum(item.Album);
        SaveAudioPreferences();
        RenderAll();
    }

    private void TrackRowClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BgmTrackRowItem item }) return;
        selectedAlbumId = item.Track.AlbumId;
        controller.PlayTrack(item.Track);
        SaveAudioPreferences();
        RenderAll();
    }

    private void TrackFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: BgmTrackRowItem item } || store is null) return;
        bool nowFav = store.ToggleAudioFavorite(item.Track.FilePath);
        ShowStatus(nowFav ? $"已珍藏《{item.Track.Title}》" : "已移出珍藏歌单");
        RenderAll();
    }

    private void CurrentFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (controller.CurrentTrack is not { } cur || store is null) return;
        bool nowFav = store.ToggleAudioFavorite(cur.FilePath);
        ShowStatus(nowFav ? $"已珍藏《{cur.Title}》" : "已移出珍藏歌单");
        RenderAll();
    }

    private void PlayAllFavoritesClick(object sender, RoutedEventArgs e)
    {
        var favs = collection.Tracks.Where(t => store?.IsAudioFavorite(t.FilePath) == true).ToList();
        if (favs.Count == 0) return;
        controller.SetQueue(favs);
        controller.PlayTrack(favs[0]);
        RenderAll();
    }

    private void ComposerPlayClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AudioComposerEntry entry }) return;
        var album = collection.FindAlbum(entry.FirstAlbumId);
        if (album is null) return;
        selectedAlbumId = album.Id;
        controller.PlayAlbum(album);
        SetRoute(BgmRoute.Shelf);
    }

    private void TogglePlayClick(object sender, RoutedEventArgs e) => controller.TogglePlay();
    private void PrevTrackClick(object sender, RoutedEventArgs e) => controller.Previous();
    private void NextTrackClick(object sender, RoutedEventArgs e) => controller.Next();
    private void ShuffleTrackClick(object sender, RoutedEventArgs e)
    {
        controller.SetQueue(collection.Tracks);
        controller.PlayRandom();
        if (controller.CurrentTrack is { } cur) selectedAlbumId = cur.AlbumId;
        RenderAll();
    }

    private void CyclePlayModeClick(object sender, RoutedEventArgs e)
    {
        controller.CyclePlayMode();
        SaveAudioPreferences();
        ShowStatus(controller.PlayMode switch
        {
            AudioPlayMode.Single => "播放模式：单曲循环",
            AudioPlayMode.Shuffle => "播放模式：随机漫游",
            _ => "播放模式：列表循环",
        });
    }

    private void CycleAbLoopClick(object sender, RoutedEventArgs e) => controller.CycleAbLoop();

    private void ToggleMuteClick(object sender, RoutedEventArgs e)
    {
        controller.IsMuted = !controller.IsMuted;
        syncSliderGuard = true;
        int val = controller.IsMuted ? 0 : controller.Volume;
        BarVolumeSlider.Value = val;
        LyricsVolumeSlider.Value = val;
        syncSliderGuard = false;
        SaveAudioPreferences();
    }

    private void VolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncSliderGuard || LyricsVolumeSlider is null) return;
        controller.Volume = (int)Math.Round(e.NewValue);
        syncSliderGuard = true;
        LyricsVolumeSlider.Value = e.NewValue;
        syncSliderGuard = false;
        ScheduleSaveAudioPreferences();
    }

    private void LyricsVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncSliderGuard || BarVolumeSlider is null) return;
        controller.Volume = (int)Math.Round(e.NewValue);
        syncSliderGuard = true;
        BarVolumeSlider.Value = e.NewValue;
        syncSliderGuard = false;
        ScheduleSaveAudioPreferences();
    }

    private void ProgressTrackClick(object sender, MouseButtonEventArgs e)
    {
        if (controller.CurrentTrack is null || ProgressTrack.ActualWidth <= 0) return;
        double ratio = Math.Clamp(e.GetPosition(ProgressTrack).X / ProgressTrack.ActualWidth, 0, 1);
        controller.Seek(TimeSpan.FromSeconds(controller.Duration.TotalSeconds * ratio));
    }

    private void LyricsProgressClick(object sender, MouseButtonEventArgs e)
    {
        if (controller.CurrentTrack is null || LyricsProgressTrack.ActualWidth <= 0) return;
        double ratio = Math.Clamp(e.GetPosition(LyricsProgressTrack).X / LyricsProgressTrack.ActualWidth, 0, 1);
        controller.Seek(TimeSpan.FromSeconds(controller.Duration.TotalSeconds * ratio));
    }

    private void OpenLyricsClick(object sender, RoutedEventArgs e)
    {
        if (BgmLyricsSheet.Visibility == Visibility.Visible && ReferenceEquals(sender, BarLyricsBtn))
        {
            CloseLyricsSheet();
            return;
        }
        OpenLyricsSheet();
    }

    private void ToggleBilingualClick(object sender, RoutedEventArgs e)
    {
        showBilingual = !showBilingual;
        LyricsBilingualBtn.Tag = showBilingual ? "active" : null;
        foreach (var (_, _, sub, trans, _) in lyricNodes)
        {
            if (sub is not null) sub.Visibility = showBilingual ? Visibility.Visible : Visibility.Collapsed;
            if (trans is not null) trans.Visibility = showBilingual ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void OpenMixerClick(object sender, RoutedEventArgs e)
    {
        BgmDrawerTitle.Text = "混音、设备与均衡器";
        BgmDrawerContent.Content = BgmMixerDrawerBuilder.Build(
            controller,
            SaveAudioPreferences,
            ScheduleSaveAudioPreferences,
            () =>
            {
                RenderQuickAmbientPills();
                RenderLyricsAmbientChips();
                UpdatePlayerBar();
            },
            () => OpenMixerClick(sender, e));
        BgmDrawerOverlay.Visibility = Visibility.Visible;
    }

    private void OpenQueueClick(object sender, RoutedEventArgs e)
    {
        BgmDrawerTitle.Text = $"播放队列（{collection.Tracks.Count} 首）";
        var stack = new StackPanel();
        foreach (var track in collection.Tracks)
        {
            var captured = track;
            bool isCur = string.Equals(track.FilePath, controller.CurrentTrack?.FilePath, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Style = (Style)Application.Current.MainWindow.Resources["BareButton"],
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            var row = new Border
            {
                Padding = new Thickness(12, 9, 12, 9),
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(isCur ? 8 : 0),
            };
            row.SetResourceReference(Border.BackgroundProperty, isCur ? "BrandTint" : "DrawerBg");
            row.SetResourceReference(Border.BorderBrushProperty, "Hairline");
            var dock = new DockPanel();
            var dur = new TextBlock { Text = track.DurationLabel, FontFamily = new FontFamily("Consolas"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            dur.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            DockPanel.SetDock(dur, Dock.Right);
            dock.Children.Add(dur);
            var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var tName = new TextBlock { Text = track.Title, FontSize = 12.5, FontWeight = isCur ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis };
            tName.SetResourceReference(TextBlock.ForegroundProperty, isCur ? "BrandBlue" : "InkPrimary");
            var tSub = new TextBlock { Text = $"{track.Composer} · {track.WorkName}", FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
            tSub.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            info.Children.Add(tName);
            info.Children.Add(tSub);
            dock.Children.Add(info);
            row.Child = dock;
            btn.Content = row;
            btn.Click += (_, _) =>
            {
                selectedAlbumId = captured.AlbumId;
                controller.PlayTrack(captured);
                BgmDrawerOverlay.Visibility = Visibility.Collapsed;
                RenderAll();
            };
            stack.Children.Add(btn);
        }
        BgmDrawerContent.Content = stack;
        BgmDrawerOverlay.Visibility = Visibility.Visible;
    }

    private void OpenSleepClick(object sender, RoutedEventArgs e) => BgmSleepOverlay.Visibility = Visibility.Visible;

    private void SleepOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        switch (tag)
        {
            case "15": controller.SetSleepTimer(15); break;
            case "30": controller.SetSleepTimer(30); break;
            case "60": controller.SetSleepTimer(60); break;
            case "track": controller.SetSleepTimer(null, afterCurrentTrack: true); break;
            default: controller.SetSleepTimer(null); break;
        }
        BgmSleepOverlay.Visibility = Visibility.Collapsed;
        EmitSummary();
        UpdatePlayerBar();
    }

    private void CloseOverlayClick(object sender, RoutedEventArgs e) => CloseLyricsSheet();
    private void CloseSubDrawerClick(object sender, RoutedEventArgs e) => BgmDrawerOverlay.Visibility = Visibility.Collapsed;
    private void CloseSleepClick(object sender, RoutedEventArgs e) => BgmSleepOverlay.Visibility = Visibility.Collapsed;
    private void DrawerBackdropClick(object sender, MouseButtonEventArgs e) => CloseOverlays();
    private void SubDrawerBackdropClick(object sender, MouseButtonEventArgs e) => BgmDrawerOverlay.Visibility = Visibility.Collapsed;
    private void StopBubble(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
