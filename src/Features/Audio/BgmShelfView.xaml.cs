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
/// 方案 A · 赛璐璐唱片行（Cel Record Shop）正式实现。
/// 完整提供主打唱片扉页（CD 侧标 Obi + 旋转黑胶盘）、伴读情绪磁带条、唱片墙、曲目清单、
/// 6 路氛围白噪音叠层、三语同步歌词与小册子抽屉、播放队列、A-B 循环与定时休眠。
/// </summary>
public partial class BgmShelfView : UserControl
{
    private readonly AudioPlaybackController controller = new();
    private readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };
    private readonly DoubleAnimation spinAnimation = new(0, 360, TimeSpan.FromSeconds(14))
    {
        RepeatBehavior = RepeatBehavior.Forever,
    };

    private AtelierStore? store;
    private AudioCollection collection = AudioCollection.Empty;
    private CancellationTokenSource? scanToken;
    private BgmRoute activeRoute = BgmRoute.Shelf;
    private string activeMood = "全部原声";
    private string searchQuery = "";
    private string? selectedAlbumId;
    private bool isLoadedOnce;
    private bool isScanning;
    private bool isSpinning;
    private bool syncSliderGuard;

    public BgmShelfView()
    {
        InitializeComponent();
        InitIcons();
        controller.StateChanged += (_, _) => OnPlaybackStateChanged();
        controller.StatusMessage += (_, message) => ShowStatus(message);
        statusTimer.Tick += (_, _) =>
        {
            statusTimer.Stop();
            BgmProgressCapsule.Visibility = Visibility.Collapsed;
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
        BgmDrawerOverlay.Visibility == Visibility.Visible || BgmSleepOverlay.Visibility == Visibility.Visible;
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

    /// <summary>注入主窗口存储并恢复音频偏好与 6 路环境声状态。</summary>
    internal void Initialize(AtelierStore atelierStore)
    {
        store = atelierStore;
        var prefs = store.AudioSettings;
        syncSliderGuard = true;
        BarVolumeSlider.Value = prefs.Muted ? 0 : prefs.Volume;
        syncSliderGuard = false;
        controller.Volume = prefs.Volume;
        controller.IsMuted = prefs.Muted;
        controller.PlayMode = prefs.PlayMode;
        controller.Ambient.LoadConfigs(prefs.AmbientChannels, startPlayers: false);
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

    /// <summary>供跨馆伴读胶囊转发播放/暂停、上下曲与混音操作。</summary>
    internal void TogglePlay() => controller.TogglePlay();
    internal void PlayPrevious() => controller.Previous();
    internal void PlayNext() => controller.Next();

    /// <summary>按 Esc 收起当前打开的抽屉或定时休眠弹窗。</summary>
    internal bool CloseOverlays()
    {
        if (!HasOverlayOpen) return false;
        BgmDrawerOverlay.Visibility = Visibility.Collapsed;
        BgmSleepOverlay.Visibility = Visibility.Collapsed;
        return true;
    }

    /// <summary>释放音频播放器与后台扫描令牌。</summary>
    internal void Shutdown()
    {
        CancelScan();
        SaveAudioPreferences();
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
        BarLyricsIcon.Data = AtelierIcons.Lyrics;
        BarMixerIcon.Data = AtelierIcons.Sliders;
        BarQueueIcon.Data = AtelierIcons.QueueList;
        BarSleepIcon.Data = AtelierIcons.Clock;
        BarMuteIcon.Data = AtelierIcons.VolumeHigh;
        BarFavIcon.Data = AtelierIcons.HeartOutline;
        EmptyDiscIcon.Data = AtelierIcons.Disc;
    }

    private async Task ReloadDirectoryAsync(string directory)
    {
        CancelScan();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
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
            isScanning = false;
            BgmProgressCapsule.Visibility = Visibility.Collapsed;
            RenderAll();
            EmitSummary();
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
            SetDiscSpinning(false);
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
        SetDiscSpinning(isHeroPlaying);
    }

    private void RenderMoodStrips()
    {
        MoodTapeStrip.Children.Clear();
        AlbumsMoodFilter.Children.Clear();
        foreach (string mood in AudioCatalog.DefaultMoods)
        {
            string captured = mood;
            bool selected = string.Equals(activeMood, mood, StringComparison.OrdinalIgnoreCase);

            // 唱片架横向磁带卡片
            var tape = new Button
            {
                Style = (Style)Application.Current.MainWindow.Resources["BareButton"],
                Margin = new Thickness(0, 0, 10, 4),
                Cursor = Cursors.Hand,
            };
            var outer = new Grid { MinWidth = 138 };
            var shadow = new Border
            {
                CornerRadius = new CornerRadius(4),
                Margin = new Thickness(3, 3, 0, 0),
            };
            shadow.SetResourceReference(Border.BackgroundProperty, selected ? "SakuraPink" : "CelShadowBrush");
            var body = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(2),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(0, 0, 3, 3),
            };
            body.SetResourceReference(Border.BackgroundProperty, selected ? "SakuraSoft" : "CardBg");
            body.SetResourceReference(Border.BorderBrushProperty, selected ? "SakuraPink" : "CelBorderBrush");
            var stack = new StackPanel();
            var top = new DockPanel();
            var tagBorder = new Border { Background = new SolidColorBrush(Color.FromRgb(0x14, 0x19, 0x26)), CornerRadius = new CornerRadius(2), Padding = new Thickness(5, 1, 5, 1) };
            tagBorder.Child = new TextBlock { Text = MoodCode(mood), FontFamily = new FontFamily("Consolas"), FontSize = 9, FontWeight = FontWeights.Bold, Foreground = Brushes.White };
            top.Children.Add(tagBorder);
            var side = new TextBlock { Text = "SIDE A", FontFamily = new FontFamily("Consolas"), FontSize = 9, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            side.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            top.Children.Add(side);
            stack.Children.Add(top);
            var title = new TextBlock { Text = mood, FontSize = 12, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 5, 0, 0) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
            stack.Children.Add(title);
            body.Child = stack;
            outer.Children.Add(shadow);
            outer.Children.Add(body);
            tape.Content = outer;
            tape.Click += (_, _) =>
            {
                activeMood = captured;
                RenderAll();
            };
            MoodTapeStrip.Children.Add(tape);

            // 专辑库筛选胶囊
            var chip = new Button
            {
                Content = mood,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Tag = selected ? "active" : null,
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 11.5,
                Margin = new Thickness(6, 0, 0, 0),
            };
            chip.Click += (_, _) =>
            {
                activeMood = captured;
                RenderAll();
            };
            AlbumsMoodFilter.Children.Add(chip);
        }
    }

    private void RenderQuickAmbientPills()
    {
        QuickAmbientPills.Children.Clear();
        int activeCount = controller.Ambient.ActiveCount;
        QuickMixerBtn.Content = $"打开 6 路调音 ({activeCount})";

        foreach (var ch in AmbientAudioEngine.Channels)
        {
            string key = ch.Key;
            bool on = controller.Ambient.GetChannel(key).Enabled;
            var btn = new Button
            {
                Content = ch.Label,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Tag = on ? "active" : null,
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 6, 6),
            };
            btn.Click += (_, _) =>
            {
                controller.Ambient.ToggleChannel(key);
                SaveAudioPreferences();
                RenderQuickAmbientPills();
                UpdatePlayerBar();
                PlaybackChanged?.Invoke(this, EventArgs.Empty);
                ShowStatus($"{ch.Label} · {(controller.Ambient.GetChannel(key).Enabled ? "已开启" : "已关闭")}");
            };
            QuickAmbientPills.Children.Add(btn);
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
            : alb is not null ? $"{alb.Composer} · {alb.TrackCountLabel}" : "FLAC / WAV / MP3 · 只读本地曲库";

        bool isFav = cur is not null && store?.IsAudioFavorite(cur.FilePath) == true;
        BarFavIcon.SetResourceReference(Shape.StrokeProperty, isFav ? "SakuraPink" : "InkSecondary");
        BarFavIcon.Fill = isFav ? (Brush)FindResource("SakuraPink") : Brushes.Transparent;

        BarPlayIcon.Data = controller.IsPlaying ? AtelierIcons.Pause : AtelierIcons.Play;
        BarShuffleBtn.Tag = controller.PlayMode == AudioPlayMode.Shuffle ? "active" : null;
        BarRepeatBtn.Tag = controller.PlayMode == AudioPlayMode.Single ? "active" : null;
        BarAbBtn.Tag = controller.LoopA is not null ? "active" : null;
        BarAbBtn.Content = controller.LoopA is null ? "A-B" : controller.LoopB is null ? "设 B" : "A-B×";
        BarMixerBtn.Tag = controller.Ambient.ActiveCount > 0 ? "active" : null;
        BarSleepBtn.Tag = controller.SleepLabel.Length > 0 ? "active" : null;
        BarMuteIcon.Data = controller.IsMuted || controller.Volume == 0 ? AtelierIcons.VolumeMute : AtelierIcons.VolumeHigh;

        double durSec = Math.Max(0.1, controller.Duration.TotalSeconds);
        double posSec = Math.Clamp(controller.Position.TotalSeconds, 0, durSec);
        BarCurrentTime.Text = AudioLyricLine.FormatDuration(controller.Position);
        BarTotalTime.Text = AudioLyricLine.FormatDuration(controller.Duration);

        double trackW = ProgressTrack.ActualWidth > 10 ? ProgressTrack.ActualWidth : 300;
        ProgressFillBar.Width = Math.Max(0, Math.Min(trackW, trackW * (posSec / durSec)));
        if (controller.LoopA is { } a && controller.LoopB is { } b && b > a)
        {
            double left = trackW * Math.Clamp(a.TotalSeconds / durSec, 0, 1);
            double right = trackW * Math.Clamp(b.TotalSeconds / durSec, 0, 1);
            Canvas.SetLeft(AbHighlightBar, left);
            AbHighlightBar.Width = Math.Max(4, right - left);
            AbHighlightBar.Visibility = Visibility.Visible;
        }
        else
        {
            AbHighlightBar.Visibility = Visibility.Collapsed;
        }
    }

    private void OnPlaybackStateChanged()
    {
        if (controller.CurrentTrack is { } cur)
        {
            bool isHeroPlaying = controller.IsPlaying && cur.AlbumId == selectedAlbumId;
            HeroPlayIcon.Data = isHeroPlaying ? AtelierIcons.Pause : AtelierIcons.Play;
            HeroPlayLabel.Text = isHeroPlaying ? "暂停试听" : "立即播放";
            SetDiscSpinning(isHeroPlaying);
        }
        UpdatePlayerBar();
        EmitSummary();
        PlaybackChanged?.Invoke(this, EventArgs.Empty);
    }

    private void SetDiscSpinning(bool spin)
    {
        if (spin == isSpinning) return;
        isSpinning = spin;
        if (spin)
        {
            HeroDiscRotate.BeginAnimation(RotateTransform.AngleProperty, spinAnimation);
        }
        else
        {
            double current = HeroDiscRotate.Angle;
            HeroDiscRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            HeroDiscRotate.Angle = current;
        }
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

    private void SaveAudioPreferences()
    {
        if (store is null) return;
        var prefs = store.AudioSettings;
        prefs.Volume = controller.Volume;
        prefs.Muted = controller.IsMuted;
        prefs.PlayMode = controller.PlayMode;
        prefs.LastTrackPath = controller.CurrentTrack?.FilePath;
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

    private static string MoodCode(string mood) => mood switch
    {
        "深夜阅读" => "READ",
        "雨夜独白" => "RAIN",
        "樱风午后" => "DAY",
        "治愈日常" => "CALM",
        "燃系作画" => "SYNC",
        _ => "ALL",
    };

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
        BarVolumeSlider.Value = controller.IsMuted ? 0 : controller.Volume;
        syncSliderGuard = false;
        SaveAudioPreferences();
    }

    private void VolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (syncSliderGuard) return;
        controller.Volume = (int)Math.Round(e.NewValue);
        SaveAudioPreferences();
    }

    private void ProgressTrackClick(object sender, MouseButtonEventArgs e)
    {
        if (controller.CurrentTrack is null || ProgressTrack.ActualWidth <= 0) return;
        double ratio = Math.Clamp(e.GetPosition(ProgressTrack).X / ProgressTrack.ActualWidth, 0, 1);
        controller.Seek(TimeSpan.FromSeconds(controller.Duration.TotalSeconds * ratio));
    }

    private void OpenLyricsClick(object sender, RoutedEventArgs e)
    {
        var cur = controller.CurrentTrack ?? collection.FindAlbum(selectedAlbumId)?.Tracks.FirstOrDefault();
        var alb = cur is not null ? collection.FindAlbum(cur.AlbumId) : collection.FindAlbum(selectedAlbumId);
        if (alb is null) return;

        BgmDrawerTitle.Text = "三语歌词与碟片小册子";
        var stack = new StackPanel();
        var notesBox = new Border
        {
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1.5),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, 12),
        };
        notesBox.SetResourceReference(Border.BackgroundProperty, "CardSoftBg");
        notesBox.SetResourceReference(Border.BorderBrushProperty, "CelBorderBrush");
        var notesStack = new StackPanel();
        var catText = new TextBlock { Text = $"{alb.CatalogNumber} · LINER NOTES", FontFamily = new FontFamily("Consolas"), FontSize = 10, FontWeight = FontWeights.Bold };
        catText.SetResourceReference(TextBlock.ForegroundProperty, "BrandBlue");
        var titleText = new TextBlock { Text = alb.Title, FontFamily = new FontFamily("pack://application:,,,/Assets/Fonts/#Noto Serif SC"), FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 3, 0, 5), TextWrapping = TextWrapping.Wrap };
        titleText.SetResourceReference(TextBlock.ForegroundProperty, "InkPrimary");
        var bodyText = new TextBlock { Text = alb.LinerNotes, FontSize = 12, LineHeight = 19, TextWrapping = TextWrapping.Wrap };
        bodyText.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
        notesStack.Children.Add(catText);
        notesStack.Children.Add(titleText);
        notesStack.Children.Add(bodyText);
        notesBox.Child = notesStack;
        stack.Children.Add(notesBox);

        var lyrics = cur?.Lyrics ?? [];
        if (lyrics.Count == 0)
        {
            var hint = new TextBlock { Text = "未检测到同名 .lrc 歌词文件或内嵌歌词。", FontSize = 12, Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            stack.Children.Add(hint);
        }
        else
        {
            for (int idx = 0; idx < lyrics.Count; idx++)
            {
                var line = lyrics[idx];
                var capturedTime = line.Time;
                var rowBtn = new Button
                {
                    Style = (Style)Application.Current.MainWindow.Resources["BareButton"],
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(0, 0, 0, 6),
                };
                var box = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(10, 7, 10, 7),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                };
                bool isActive = cur is not null && controller.Position >= line.Time &&
                    (idx == lyrics.Count - 1 || controller.Position < lyrics[idx + 1].Time);
                box.SetResourceReference(Border.BackgroundProperty, isActive ? "BrandTint" : "CardBg");
                box.SetResourceReference(Border.BorderBrushProperty, isActive ? "BrandBlue" : "Hairline");
                var ls = new StackPanel();
                var top = new DockPanel();
                var tLabel = new TextBlock { Text = line.TimeLabel, FontFamily = new FontFamily("Consolas"), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Right };
                tLabel.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
                DockPanel.SetDock(tLabel, Dock.Right);
                top.Children.Add(tLabel);
                var pText = new TextBlock { Text = line.Primary, FontFamily = new FontFamily("pack://application:,,,/Assets/Fonts/#Noto Serif SC"), FontSize = 13.5, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
                pText.SetResourceReference(TextBlock.ForegroundProperty, isActive ? "BrandBlue" : "InkPrimary");
                top.Children.Add(pText);
                ls.Children.Add(top);
                if (!string.IsNullOrWhiteSpace(line.Secondary))
                {
                    var sText = new TextBlock { Text = line.Secondary, FontFamily = new FontFamily("Consolas"), FontSize = 10, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
                    sText.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
                    ls.Children.Add(sText);
                }
                if (!string.IsNullOrWhiteSpace(line.Translation))
                {
                    var cnText = new TextBlock { Text = line.Translation, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap };
                    cnText.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
                    ls.Children.Add(cnText);
                }
                box.Child = ls;
                rowBtn.Content = box;
                rowBtn.Click += (_, _) =>
                {
                    if (cur is not null && controller.CurrentTrack?.FilePath != cur.FilePath)
                    {
                        controller.PlayTrack(cur);
                    }
                    controller.Seek(capturedTime);
                    BgmDrawerOverlay.Visibility = Visibility.Collapsed;
                };
                stack.Children.Add(rowBtn);
            }
        }

        BgmDrawerContent.Content = stack;
        BgmDrawerOverlay.Visibility = Visibility.Visible;
    }

    private void OpenMixerClick(object sender, RoutedEventArgs e)
    {
        BgmDrawerTitle.Text = "6 路氛围白噪音混音器";
        var stack = new StackPanel();
        var presetRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (key, label) in new[] { ("read", "雨夜读轻小说"), ("gallery", "午后逛画集"), ("focus", "深夜专注") })
        {
            string captured = key;
            var pBtn = new Button
            {
                Content = label,
                Style = (Style)Application.Current.MainWindow.Resources["SegmentChipButton"],
                Padding = new Thickness(10, 5, 10, 5),
                FontSize = 11.5,
                Margin = new Thickness(0, 0, 6, 6),
            };
            pBtn.Click += (_, _) =>
            {
                controller.Ambient.ApplyPreset(captured);
                SaveAudioPreferences();
                RenderQuickAmbientPills();
                UpdatePlayerBar();
                OpenMixerClick(sender, e);
            };
            presetRow.Children.Add(pBtn);
        }
        stack.Children.Add(presetRow);

        var grid = new UniformGrid { Columns = 2 };
        foreach (var ch in AmbientAudioEngine.Channels)
        {
            string key = ch.Key;
            var cfg = controller.Ambient.GetChannel(key);
            var box = new Border
            {
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1.5),
                Padding = new Thickness(10, 9, 10, 9),
                Margin = new Thickness(0, 0, 8, 8),
            };
            box.SetResourceReference(Border.BackgroundProperty, cfg.Enabled ? "BrandTint" : "CardSoftBg");
            box.SetResourceReference(Border.BorderBrushProperty, cfg.Enabled ? "BrandBlue" : "CelBorderBrush");
            var inner = new StackPanel();
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var volLabel = new TextBlock { Text = cfg.Enabled ? $"{cfg.Volume}%" : "OFF", FontFamily = new FontFamily("Consolas"), FontSize = 10, FontWeight = FontWeights.Bold };
            volLabel.SetResourceReference(TextBlock.ForegroundProperty, "InkMuted");
            DockPanel.SetDock(volLabel, Dock.Right);
            top.Children.Add(volLabel);
            var toggle = new Button
            {
                Content = ch.Label,
                Style = (Style)Application.Current.MainWindow.Resources["BareButton"],
                FontSize = 12,
                FontWeight = FontWeights.Bold,
            };
            toggle.SetResourceReference(Control.ForegroundProperty, "InkPrimary");
            toggle.Click += (_, _) =>
            {
                controller.Ambient.ToggleChannel(key);
                SaveAudioPreferences();
                RenderQuickAmbientPills();
                UpdatePlayerBar();
                OpenMixerClick(sender, e);
            };
            top.Children.Add(toggle);
            inner.Children.Add(top);

            var slider = new Slider { Minimum = 0, Maximum = 100, Value = cfg.Volume };
            slider.ValueChanged += (_, args) =>
            {
                controller.Ambient.SetChannelVolume(key, (int)Math.Round(args.NewValue));
                volLabel.Text = controller.Ambient.GetChannel(key).Enabled ? $"{(int)Math.Round(args.NewValue)}%" : "OFF";
                SaveAudioPreferences();
                RenderQuickAmbientPills();
                UpdatePlayerBar();
            };
            inner.Children.Add(slider);
            box.Child = inner;
            grid.Children.Add(box);
        }
        stack.Children.Add(grid);
        BgmDrawerContent.Content = stack;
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
                Padding = new Thickness(10, 8, 10, 8),
                BorderThickness = new Thickness(0, 0, 0, 1),
            };
            row.SetResourceReference(Border.BackgroundProperty, isCur ? "BrandTint" : "DrawerBg");
            row.SetResourceReference(Border.BorderBrushProperty, "Hairline");
            var dock = new DockPanel();
            var dur = new TextBlock { Text = track.DurationLabel, FontFamily = new FontFamily("Consolas"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            dur.SetResourceReference(TextBlock.ForegroundProperty, "InkSecondary");
            DockPanel.SetDock(dur, Dock.Right);
            dock.Children.Add(dur);
            var info = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            var tName = new TextBlock { Text = track.Title, FontSize = 12, FontWeight = isCur ? FontWeights.Bold : FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            tName.SetResourceReference(TextBlock.ForegroundProperty, isCur ? "BrandBlue" : "InkPrimary");
            var tSub = new TextBlock { Text = $"{track.Composer} · {track.WorkName}", FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis };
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

    private void CloseOverlayClick(object sender, RoutedEventArgs e) => CloseOverlays();
    private void DrawerBackdropClick(object sender, MouseButtonEventArgs e) => CloseOverlays();
    private void StopBubble(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
