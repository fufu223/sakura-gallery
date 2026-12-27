# 映集 · V009 架构拆分方案与 DeepSeek 执行手册

> 版本：**V009 · 雅集流光（Atelier Flow）**  
> 配套文档：[DESIGN.md](../DESIGN.md) · [V009-PRD.md](V009-PRD.md) · [V009-TECH-SPECS.md](V009-TECH-SPECS.md) · 组件规则：[components.md](../.agent/components.md) · 编码规范：[coding.md](../.agent/coding.md) · 分包规则：[packages.md](../.agent/packages.md)  
> **阅读提醒**：本文中所有标注为规划新增的目录与文件（如 `src/Core/...`、`src/Features/Settings/...`）目前尚未创建，正文统一以反引号标示路径，待对应 Task 落地时同步登记 `.agent/packages.json`。

---

## 1. 当前架构病灶盘点与拆分硬红线

### 1.1 超大“上帝文件”现状

| 文件 | 体积 | 痛点 |
| --- | --- | --- |
| `src/Features/Atelier/AtelierWindow.xaml` | `~117 KB` | 同时塞入主壳体、画集 4 路由、文库 2 路由、导入栏、空间抽屉与死 `AmbientHost` |
| `src/Features/Anime/AnimePlayerView.xaml.cs` | `~96 KB` | 内联 700+ 行 HTML/CSS/JS 播放器、HTTP 代理服务、WebGL 着色器与 WPF 事件 |
| `src/Features/Atelier/AtelierWindow.xaml.cs` | `~87 KB` | 混杂主题、窗体消息、画集状态、文库导入、快捷键与跨馆协调 |
| `src/Features/Audio/BgmShelfView.xaml` / `.cs` | `~70 KB` / `~59 KB` | 唱片架、专辑库、珍藏、作曲家、播控条、歌词页、混音器、队列全挤在一个控件 |
| `src/Features/Anime/AnimeShelfView.xaml.cs` | `~59 KB` | 目录筛选、追番逻辑、海报墙管理与动画耦合 |

### 1.2 拆分硬红线（DeepSeek 强制遵守）

1. **单文件规模上限**：新增或重构拆分后的 C# / XAML 文件原则上 **`≤ 500 行`**；超过 `700` 行必须按职责拆出独立 `UserControl`、服务类或 `partial`（仅限同一控件分工）。
2. **禁止内联巨型前端资源**：HTML / CSS / JS 一律外置到 `src/Assets/Player/` 或 `src/Assets/Reader/` 作为独立文件维护，禁止继续往 `.cs` 字符串里塞网页代码。
3. **依赖单向铁律**：`App / Shell` → `Features/*` → `Core/*`。**严禁 `Core` 引用任何 `Features`**；**严禁 `Features` 之间直接访问彼此的私有控件或内部实现**，跨馆协同（伴读胶囊、切番停歌、设为文库壁纸、跨馆命令面板）一律经由 `Core` 接口或轻量事件总线通信。
4. **既有契约零破坏**：严禁删改 [DESIGN.md](../DESIGN.md) 第 0.3 节的任何 `AutomationId`；严禁破坏 `atelier.json` 既有字段读写兼容；所有 `src/Features/Reading/` 解析层保持不依赖窗口/控件。

---

## 2. 目标分层架构与分包规划

```mermaid
flowchart TD
  App["App.xaml.cs / Shell (AtelierWindow <= 350L)"]
  Core["src/Core/ (CMP-020 规划)"]
  Gallery["src/Features/Atelier/ (CMP-016 瘦身)"]
  Novels["src/Features/Novels/ + Reading/ (CMP-017 / CMP-014)"]
  Audio["src/Features/Audio/ (CMP-018)"]
  Anime["src/Features/Anime/ (CMP-019)"]
  Settings["src/Features/Settings/ (CMP-021 规划)"]

  App --> Core
  App --> Gallery
  App --> Novels
  App --> Audio
  App --> Anime
  App --> Settings

  Gallery --> Core
  Novels --> Core
  Audio --> Core
  Anime --> Core
  Settings --> Core
```

### 2.1 分包扩展与内部目录规划（待对应 Sprint 创建目录时登记 `.agent/packages.json`）

| 包号 | 责任路径 | 状态 | 职责拆分说明 |
| --- | --- | --- | --- |
| `CMP-020` | `src/Core/` | 规划新建 | 跨馆基础设施：`Storage/`（`AppDatabase` SQLite + `SafeJsonStore`）、`Platform/`（`WindowChromeService`、`DpiHelper`、`DesktopWallpaperService`、`SingleInstanceGuard`、`TrayService`）、`Ui/`（`ToastHost`、`CommandPalette`、`NavigationHistory`、`ShortcutSheet`、`SmoothScroll`、`ThemeManager`）、`Net/`（统一 `HttpClient` + 代理）、`Diagnostics/`（`Serilog` 初始化与崩溃处理） |
| `CMP-021` | `src/Features/Settings/` | 规划新建 | 独立「设置中心」`SettingsView.xaml(.cs)` 与 `SettingsViewModel.cs`（外观、存储清理、代理、行为、关于/更新） |
| `CMP-016` | `src/Features/Atelier/` | 既有瘦身 | 保留纯壳体 `AtelierWindow.xaml(.cs)`（左轨 + 顶栏 + 路由宿主 + 浮层宿主，`≤ 350 行`）；抽离 `Gallery/`（`GalleryExhibitionView`、`GalleryCollectionsView`、`GalleryFavoritesView`、`GalleryExploreView`）与 `AtelierLightbox` |
| `CMP-017` | `src/Features/Novels/` | 既有拆分 | 从 `AtelierWindow.xaml` 独立出 `NovelShelfView.xaml(.cs)`；阅读器新增 `FoliateReaderHost` 托管 `src/Assets/Reader/foliate-js/`（新增资源包号按规则取 `RES-007`），保留 `INovelReaderBackend` 抽象 |
| `CMP-018` | `src/Features/Audio/` | 既有分层 | 拆分为 `Engine/`（`NAudioEngine`、`AmbientMixerProvider`、`SmtcBridge`、`AtlTagReader`、`LyricsParser`）与 `Views/`（`BgmShelfView`、`BgmLyricsSheet`、`BgmQueueDrawer`、`DesktopLyricsWindow`） |
| `CMP-019` | `src/Features/Anime/` | 既有拆解 | 内联 HTML/CSS/JS 外置至 `src/Assets/Player/player.html`、`player.css`、`player.js`（复用 `RES-005`）；拆出 `AnimeProxyServer.cs`、`DandanPlayClient.cs`、`AnimeDetailView.xaml(.cs)`；抽象 `IAnimePlaybackBackend`（`WebView2Backend` / 中期 `LibMpvBackend`） |

---

## 3. 核心 C# 接口与 SQLite Schema 契约

### 3.1 跨馆核心接口契约（放置于 `src/Core/`）

```csharp
namespace PrismShelf.Core;

public interface IAppDatabase : IDisposable
{
    Task InitializeAsync(CancellationToken ct = default);
    // 各馆仓储按接口隔离取得，共享 WAL 模式单连接写入序列化
}

public enum ToastLevel { Info, Success, Warning, Error }

public interface IToastService
{
    void Show(string message, ToastLevel level = ToastLevel.Info,
        string? actionText = null, Action? action = null,
        TimeSpan? duration = null);
    void ShowProgress(string id, string message, double? fraction = null, Action? cancel = null);
    void CompleteProgress(string id);
}

public interface INavigationService
{
    bool CanGoBack { get; }
    bool CanGoForward { get; }
    void Push(NavEntry entry);
    NavEntry? GoBack();
    NavEntry? GoForward();
    void NavigateTo(string module, string? route = null, object? payload = null);
}

public interface ICommandPaletteProvider
{
    string ProviderId { get; }
    Task<IReadOnlyList<PaletteItem>> QueryAsync(string query, CancellationToken ct);
}

public interface IWindowChromeService
{
    void Attach(System.Windows.Window window);
    void ApplyBackdrop(bool lightTheme, bool useMica);
    void SavePlacement(System.Windows.Window window);
    void RestorePlacement(System.Windows.Window window);
}

public interface IAudioPlaybackEngine : IDisposable
{
    event Action<PlaybackSnapshot>? StateChanged;
    Task LoadAndPlayAsync(string path, TimeSpan? startAt = null, CancellationToken ct = default);
    Task PreloadNextAsync(string? path, CancellationToken ct = default); // Gapless
    void Play();
    void Pause(); // 50ms micro-fade
    void Seek(TimeSpan position);
    void SetVolume(double normalized01); // 内部对数映射
    void SetEqBandGain(int bandIndex, float gainDb); // 10-band
    void SetOutputDevice(string? deviceId, bool exclusive);
    void SetAmbientLevel(string channelId, float gain01);
}

public interface INovelReaderBackend
{
    Task OpenAsync(string epubPath, string? initialAnchor, CancellationToken ct);
    Task NavigateAsync(string target, CancellationToken ct);
    Task ApplySettingsAsync(ReaderTypographyOptions options, string paperTheme);
    Task<IReadOnlyList<BookSearchHit>> SearchAsync(string keyword, CancellationToken ct);
    Task DisposeAsync();
}

public interface IAnimePlaybackBackend : IDisposable
{
    string BackendName { get; }
    Task LoadAsync(AnimeStreamLine line, TimeSpan startAt, CancellationToken ct);
    void PlayPause(bool? play = null);
    void Seek(TimeSpan position);
    void SetSpeed(double rate);
    void SetVolume(double normalized01, bool muted);
    void SetUpscaleMode(string mode);
    Task<string?> CaptureSnapshotAsync(string outputPath);
    void Suspend();
    void Resume();
}
```

### 3.2 `prism.db`（SQLite WAL）核心表结构

```sql
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;

CREATE TABLE IF NOT EXISTS kv_meta (
    key TEXT PRIMARY KEY,
    value TEXT NOT NULL,
    updated_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS gallery_items (
    path TEXT PRIMARY KEY,
    size INTEGER NOT NULL,
    mtime_utc INTEGER NOT NULL,
    width INTEGER NOT NULL DEFAULT 0,
    height INTEGER NOT NULL DEFAULT 0,
    format TEXT NOT NULL,
    dominant_rgb INTEGER,
    phash INTEGER,
    exif_json TEXT,
    png_prompt TEXT,
    score REAL NOT NULL DEFAULT 0,
    tags_json TEXT,
    author TEXT,
    series TEXT
);
CREATE INDEX IF NOT EXISTS idx_gallery_mtime ON gallery_items(mtime_utc DESC);
CREATE INDEX IF NOT EXISTS idx_gallery_phash ON gallery_items(phash);

CREATE TABLE IF NOT EXISTS gallery_user_meta (
    path TEXT PRIMARY KEY,
    rating INTEGER NOT NULL DEFAULT 0,
    user_tags_json TEXT,
    note TEXT,
    updated_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS gallery_shelves (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS gallery_shelf_items (
    shelf_id TEXT NOT NULL,
    piece_path TEXT NOT NULL,
    added_at INTEGER NOT NULL,
    PRIMARY KEY (shelf_id, piece_path)
);

CREATE TABLE IF NOT EXISTS novel_books (
    content_hash TEXT PRIMARY KEY,
    primary_path TEXT NOT NULL,
    size INTEGER NOT NULL,
    mtime_utc INTEGER NOT NULL,
    title TEXT NOT NULL,
    author TEXT,
    chapter_count INTEGER NOT NULL DEFAULT 0,
    total_chars INTEGER NOT NULL DEFAULT 0,
    cover_cache_path TEXT,
    custom_title TEXT,
    custom_author TEXT,
    custom_cover_path TEXT,
    status INTEGER NOT NULL DEFAULT 0, -- 0=未读 1=在读 2=已读完
    reading_seconds INTEGER NOT NULL DEFAULT 0,
    added_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS novel_annotations (
    id TEXT PRIMARY KEY,
    content_hash TEXT NOT NULL,
    kind TEXT NOT NULL, -- bookmark | highlight | note
    cfi_or_anchor TEXT NOT NULL,
    chapter_index INTEGER NOT NULL,
    excerpt TEXT,
    note TEXT,
    color TEXT,
    created_at INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS idx_novel_ann_book ON novel_annotations(content_hash, chapter_index);

CREATE TABLE IF NOT EXISTS audio_tracks (
    path TEXT PRIMARY KEY,
    size INTEGER NOT NULL,
    mtime_utc INTEGER NOT NULL,
    title TEXT NOT NULL,
    artist TEXT,
    album TEXT,
    album_artist TEXT,
    disc_no INTEGER NOT NULL DEFAULT 1,
    track_no INTEGER NOT NULL DEFAULT 0,
    year INTEGER,
    duration_ms INTEGER NOT NULL DEFAULT 0,
    sample_rate INTEGER NOT NULL DEFAULT 0,
    bit_depth INTEGER NOT NULL DEFAULT 0,
    bitrate_kbps INTEGER NOT NULL DEFAULT 0,
    replay_gain_track REAL,
    cover_cache_path TEXT
);
CREATE INDEX IF NOT EXISTS idx_audio_album ON audio_tracks(album, disc_no, track_no);

CREATE TABLE IF NOT EXISTS audio_playlists (
    id TEXT PRIMARY KEY,
    name TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    created_at INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS audio_playlist_items (
    playlist_id TEXT NOT NULL,
    track_path TEXT NOT NULL,
    sort_order INTEGER NOT NULL DEFAULT 0,
    PRIMARY KEY (playlist_id, track_path)
);

CREATE TABLE IF NOT EXISTS anime_cache_meta (
    cache_key TEXT PRIMARY KEY,
    kind TEXT NOT NULL, -- img | json
    file_path TEXT NOT NULL,
    bytes INTEGER NOT NULL,
    last_access_utc INTEGER NOT NULL
);
```

---

## 4. 成熟开源技术选型与 NuGet 迁移清单

### 4.1 工程文件变更（`src/PrismShelf.csproj`）

- `TargetFramework`：`net8.0-windows` → **`net8.0-windows10.0.19041.0`**（启用原生 Windows SMTC、WinRT `SpeechSynthesis` 等 API；保留 Windows 10/11 x64 兼容）。
- 新增 `<ApplicationManifest>app.manifest</ApplicationManifest>`，声明 `PerMonitorV2` DPI 感知。
- 保留 `IncludeNativeLibrariesForSelfExtract=true`，新增原生 DLL 包后须验证 `scripts/gallery.ps1 -Build` 单文件自解压启动无缺失。

### 4.2 引入库矩阵

| 库 / 组件 | 协议 | 用途 | 引入阶段 | 备注 / 风险控制 |
| --- | --- | --- | --- | --- |
| `Serilog` + `Serilog.Sinks.File` | Apache-2.0 | 结构化滚动文件日志与崩溃排错 | Sprint 1 | 零 UI 侵入，极小体积 |
| `VirtualizingWrapPanel` (sbaeumlisberger) | MIT | 画集 / 文库 / 番剧大网格虚拟化 | Sprint 1 | 仅替换滚动面板容器，不影响模板样式 |
| `Microsoft.Data.Sqlite` | MIT | 四馆统一元数据/检索/批注/缓存索引 | Sprint 2 | 注意单文件自解压 `e_sqlite3.dll` |
| `XamlAnimatedGif` | Apache-2.0 | 画集动图 GIF/动态图真播放 | Sprint 2 | 仅在检测到 GIF 时启用 |
| `NAudio` + `NAudio.Vorbis` | MIT | 全格式、Gapless、Crossfade、WASAPI、EQ、单图白噪音 | Sprint 2 | 若需 Opus 可补 `Concentus` (BSD) |
| `z440.atl.core` (`ATL.NET`) | MIT | 替代 LGPL 的 TagLibSharp，读取 ID3/Vorbis/MP4/FLAC/分碟/内嵌封面 | Sprint 2 | 100% 商业友好 MIT |
| `foliate-js`（内置静态资源，托管于已有 WebView2） | MIT | 完整 EPUB3/CSS、`<ruby>` 注音、双栏/竖排、CFI 批注、全文检索 | Sprint 2 | 零新增 NuGet 与安装体积，Readest 同源 |
| `CommunityToolkit.Mvvm` | MIT | 新增设置中心、命令面板、番剧详情页 ViewModel | Sprint 2/3 | 渐进式引入，不强迫重写既有 code-behind |
| `H.NotifyIcon.Wpf` | MIT | 系统托盘图标与后台听歌常驻 | Sprint 3 | 纯 WPF，不引入 WinForms 依赖 |
| `Velopack` | MIT | 商业级桌面增量自动更新与快捷方式管理 | Sprint 3 | Squirrel 现代继任者 |
| `CoenM.ImageHash` | Apache-2.0 | 画集相似/重复图 dHash/pHash 感知哈希查重 | Sprint 3 | 依赖小，配合 `SkiaSharp` 计算 |
| `Flyleaf` / `Mpv.NET` (`libmpv`) | LGPL-2.1 / MIT | 番剧直链原生硬解、ASS 特效字幕、正版 Anime4K、无 Airspace | Sprint 3 | 仅负责直链；WebView2 保留网页兜底 |

> **明确不采用的库**：**不整套引入 `WPF-UI` / `HandyControl` 等重型控件皮肤框架**，以免覆盖 V009 原创「雅集流光」视觉并破坏大量既有 `AutomationId` 契约；Win11 Mica / 圆角 / Snap Layouts 直接通过 ~80 行轻量 Win32 P/Invoke（`DwmSetWindowAttribute` + `WM_NCHITTEST`）实现。

---

## 5. 分期原子开发任务清单（DeepSeek 执行卡）

> 每张任务卡为一次独立可验证的最小交付单元。完成后务必跑通该卡指定验证命令并检查 `git diff`。

### Sprint 1 · 止血、安全与丝滑地基（P0 全清）

#### `T1.1` Win11 原生窗口、PerMonitorV2、崩溃捕获与配置防损
- **目标**：落地 `REQ-PLAT-01`、`REQ-PLAT-03`；代码级协议见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec A**。
- **前置依赖**：无。
- **涉及包号与路径**：`CMP-001`（`src/PrismShelf.csproj`、`src/app.manifest`、`src/App.xaml.cs`）、`CMP-016`（`AtelierWindow.xaml`、`AtelierWindow.xaml.cs`、`AtelierStore.cs`）、规划新建 `CMP-020`（`src/Core/Platform/WindowChromeService.cs`、`src/Core/Diagnostics/AppLogger.cs`）。
- **关键契约与禁动红线**：移除 `AllowsTransparency="True"` 后确保最大化不遮挡任务栏且悬停最大化触发 Snap Layouts；`AtelierStore` 绝不删改旧字段，读坏 JSON 必须隔离成 `.corrupt.<ts>.json` 而非静默清空。
- **验证命令**：`scripts/gallery.ps1 -Build` + `verify-atelier.ps1 -Dataset <图库>` + 手动测坏 `atelier.json` 恢复。

#### `T1.2` 全站 V009 视觉清旧、统一 `ToastHost` 与键盘焦点环
- **目标**：按 [DESIGN.md](../DESIGN.md) 第 1.2 节逐项清理 V008 残留，落地 `REQ-PLAT-04`（Toast/Undo + 焦点环）并补齐 2.2 节新增语义 Token。
- **前置依赖**：`T1.1`。
- **涉及包号与路径**：`CMP-016`（`AtelierStyles.xaml`、`AtelierLightbox.xaml(.cs)`、`AtelierWindow.xaml(.cs)`、`AtelierWindow.Search.cs`、`AtelierCards.cs`、`AtelierHero.cs`、`PieceTile.cs`、`AtelierWindow.NovelWallpaper.cs`）、规划 `CMP-020`（`src/Core/Ui/ToastHost.xaml(.cs)`）。
- **关键契约与禁动红线**：严禁删除任何既有 `AutomationId`；删除 `DefaultDataset = @"F:\DSH\workspace\datasets"` 与 `BuildDotBrush`；修正 `\u0000loose` 搜索乱码与文库横幅铃铛色；移除过期 `"规划中"` 文案。
- **验证命令**：`scripts/gallery.ps1 -Build` + 四套 `verify-atelier.ps1` 回归 + 读图确认 Lightbox 缩略带/弹窗/铃铛/抽屉视觉统一。

#### `T1.3` 冷启动加速、空转定时器清零与全局 `Esc` 栈
- **目标**：落地 `REQ-PLAT-07` 与 `REQ-PLAT-04` 的 7 层 `Esc` 栈。
- **前置依赖**：`T1.2`。
- **涉及包号与路径**：`CMP-016`（`AtelierWindow.xaml(.cs)`、`AtelierHero.cs`、`AtelierStore.cs`、`Motion/FufuLottieView.cs`）、`CMP-018`（`AudioPlaybackController.cs`、`BgmShelfView.xaml.cs`）。
- **关键契约与禁动红线**：`BgmView`/`AnimeView`/`FufuLottieView` 惰性创建；`FufuLottieView` 卸载释放 `Skottie.Animation`；`AtelierHero` 与 `AudioPlaybackController` 不可见/空闲停表；`AtelierStore` 收藏维护 `HashSet<string>` 并移除 getter 中的 `Normalize()`；音量/氛围滑块写盘防抖 `400ms`。
- **验证命令**：实机采样冷启首窗 `< 500ms`、空库 WS `< 110MB`；`verify-atelier.ps1 -BgmOnly`。

#### `T1.4` 番剧 P0 安全加固、真实弹幕与海报墙虚拟化
- **目标**：落地 `REQ-ANI-01`、`REQ-ANI-02`、`REQ-ANI-07`；安全代理与弹弹play 协议见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec D**（D.1 / D.2）。
- **前置依赖**：`T1.1`。
- **涉及包号与路径**：`CMP-019`（`AnimePlayerView.xaml.cs`、`BangumiCatalogClient.cs`、`AnimeShelfView.xaml(.cs)`）、`RES-005`（外置 `src/Assets/Player/player.html` / `player.css` / `player.js`）。
- **关键契约与禁动红线**：彻底消除 `qualityMenu` XSS；代理流式 `206` 分块 + 透传 `Headers` + 禁私网/回环 SSRF + 收敛 CORS；WebView2 禁弹窗与非白名单导航 + `iframe` 加 `sandbox`；切离番剧 Tab 自动暂停保存进度；接入弹弹play 真实两步 API；海报墙改 `VirtualizingWrapPanel` + 图片 LRU(150) / 磁盘上限(200MB) + 修复取消令牌传染。
- **验证命令**：`scripts/gallery.ps1 -Build` + `verify-atelier.ps1 -AnimeOnly`。

#### `T1.5` 文库 P0 止血（放行纯文、哈希去重、缓存与虚拟化）
- **目标**：落地 `REQ-NOV-01`、`REQ-NOV-02`。
- **前置依赖**：`T1.1`。
- **涉及包号与路径**：`CMP-017`（`NativeNovelImport.cs`、`NovelShelf.cs`、`NovelRecentStrip.xaml.cs`、`NovelReaderView.xaml.cs`）、`CMP-014`（`EpubBook.cs`）、`CMP-016`（`AtelierWindow.xaml(.cs)`）。
- **关键契约与禁动红线**：`CopyAsync` 改 `requireIllustrated: false`；书库按内容指纹去重并兼容旧进度键；封面写入磁盘缓存懒加载；清空隐藏视图 `ItemsSource` + 虚拟化 + 搜索 `150ms` 防抖；修 `NovelRecentStrip` 劫持垂直滚轮与单屏章进度 `0%`。
- **验证命令**：`verify-atelier.ps1 -NovelOnly -NovelBooks <目录>` + `-NovelStress` + 自测导入纯文字 EPUB 与双目录同书去重。

#### `T1.6` 画集 P0 止血与 `AtelierWindow` 瘦身预拆
- **目标**：落地 `REQ-GAL-02`（基础虚拟化）、`REQ-GAL-03`（分档/去重/LRU）并从 `AtelierWindow` 抽离画集与文库视图。
- **前置依赖**：`T1.2`、`T1.3`。
- **涉及包号与路径**：`CMP-016`（拆分 `src/Features/Atelier/Gallery/*`，`AtelierWindow.xaml` 瘦身至 `≤ 350 行`、`AtelierThumbs.cs`）、`CMP-017`（独立 `NovelShelfView.xaml(.cs)`）。
- **关键契约与禁动红线**：列表切 `VirtualizationMode="Recycling"` + `VirtualizingWrapPanel`；缩略图按 `360/720/1280` 分档 + 并发去重 + `2GB` 磁盘 LRU；搜索加 `120ms` 防抖；完整保留所有既有 `AutomationId`。
- **验证命令**：`scripts/gallery.ps1 -Build` + `verify-atelier.ps1 -Dataset <图库>` + `-NovelOnly`。

#### `T1.7` V009 实机设计图档迁档与证据封版
- **目标**：将设计归档与实机证据由 V008 正式迁至 `V009-atelier-flow`；完整步骤见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec E**。
- **前置依赖**：`T1.1`–`T1.6` 全部验收通过。
- **涉及包号与路径**：`DOC-005`（`design/README.md`、`design/versions/`、`DESIGN.md`）、`DOC-001`（`README.md`）、`VER-005`（`verify/evidence/`）。
- **关键契约与禁动红线**：`design/versions/` 与 `verify/evidence/` 必须同步只保留唯一目录名 `V009-atelier-flow`；`manifest.tsv` 表头严格 `path\tsha256\tbytes\twidth\theight` 且逐图哈希/尺寸完全匹配；`README.md` 须链接全部主图。
- **验证命令**：`powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs` + `test-packages.ps1`。

---

### Sprint 2 · 商业级核心体验跃升（P1 主力）

#### `T2.1` SQLite 统一索引层与目录实时监听
- **目标**：落地 `REQ-GAL-01` 及文库/原声 SQLite 增量索引基座。
- **前置依赖**：`T1.5`、`T1.6`。
- **涉及包号与路径**：`CMP-001`（引入 `Microsoft.Data.Sqlite`）、`CMP-020`（`src/Core/Storage/AppDatabase.cs`）、`CMP-016/017/018` 各目录扫描器。
- **关键契约**：按第 3.2 节建表；源目录保持绝对只读；`FileSystemWatcher` 防抖 `500ms` 增量同步。
- **验证命令**：大库冷扫/二次重启基准对比 + 全套 `verify-atelier.ps1`。

#### `T2.2` 全站桌面高频交互（右键、拖拽、桌面壁纸、历史栈、平滑滚动）
- **目标**：落地 `REQ-GAL-05`、`REQ-GAL-06`、`REQ-PLAT-04`（导航历史与快捷键速查）。
- **前置依赖**：`T1.6`。
- **涉及包号与路径**：`CMP-020`（`DesktopWallpaperService.cs`、`NavigationHistory.cs`、`SmoothScroll.cs`）、`CMP-016`（`PieceTile.cs`、`AtelierLightbox.xaml(.cs)`）。
- **验证命令**：实测拖图出站、拖文件夹入站、设为桌面壁纸、鼠标侧键返回与右键菜单。

#### `T2.3` 画集专业化（缩放/多维筛选/自定义展架/现代格式/AI Prompt）
- **目标**：落地 `REQ-GAL-03`（SkiaSharp WebP/AVIF + `XamlAnimatedGif`）、`REQ-GAL-04`、`REQ-GAL-07`、`REQ-GAL-08`。
- **前置依赖**：`T2.1`、`T2.2`。
- **涉及包号与路径**：`CMP-016`、`CMP-001`（引入 `XamlAnimatedGif`）。
- **验证命令**：`verify-atelier.ps1 -Dataset <图库>` + 手动核验 4K 真 1:1 光标缩放、自定义展架多归属、WebP/GIF 与 PNG Prompt 复制。

#### `T2.4` 原声引擎换代（`NAudio` + `ATL.NET`）与 Windows SMTC
- **目标**：落地 `REQ-BGM-01`、`REQ-BGM-02`、`REQ-BGM-03`；单图拓扑、Gapless、Hann 窗环形缓冲与 SMTC Interop 协议见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec B**。
- **前置依赖**：`T1.3`、`T2.1`。
- **涉及包号与路径**：`CMP-001`（TFM 升 `net8.0-windows10.0.19041.0`，引入 `NAudio`、`NAudio.Vorbis`、`z440.atl.core`）、`CMP-018`（拆分 `Engine/`）。
- **验证命令**：`verify-atelier.ps1 -BgmOnly` + 实机测试 Win11 SMTC 封面卡片、Gapless 联奏、M4A/OGG 标签与 60s 白噪音无停顿。

#### `T2.5` 原声真实队列、自定义歌单、进度拖拽与多编码歌词
- **目标**：落地 `REQ-BGM-04`（离屏柔焦、冻结画刷、黑胶续转）、`REQ-BGM-05`、`REQ-BGM-06`；衔接 Spec B 的播控状态事件与断点续播。
- **前置依赖**：`T2.4`。
- **涉及包号与路径**：`CMP-018`（拆分 `Views/BgmLyricsSheet`、`Views/BgmQueueDrawer`）。
- **验证命令**：`verify-atelier.ps1 -BgmOnly` + 实测队列拖拽、Shift-JIS LRC、歌词页 `Space` 与进度拖拽。

#### `T2.6` 轻小说阅读器换代（WebView2 + `foliate-js`）与书库增强
- **目标**：落地 `REQ-NOV-03`、`REQ-NOV-04`、`REQ-NOV-05`、`REQ-NOV-06`；流式 EPUB、`postMessage` 协议与 17 个阅读器 AutomationId 兼容方案见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec C**。
- **前置依赖**：`T1.5`、`T2.1`。
- **涉及包号与路径**：`CMP-017`（`FoliateReaderHost`）、规划 `RES-007`（`src/Assets/Reader/foliate-js/`）、`CMP-014`（`EpubWriter` 支持 TXT 转 EPUB）。
- **关键契约**：阅读器三色主题联动；消除顶部 `44px` 空窗控条；批注按 SHA-256 写入 `prism.db`；完整保留 Spec C.3 列出的全部 17 个阅读器 `AutomationId` 并在 `INovelReaderBackend` 下保留原 `NativeWpfReaderBackend` 降级兜底。
- **验证命令**：`verify-atelier.ps1 -NovelOnly -NovelBooks <目录>` + `-NovelStress` + 日轻 `<ruby>` 注音、双栏、竖排与划词高亮实测。

#### `T2.7` 番剧详情页、源站流式竞速与播控/合规跃升
- **目标**：落地 `REQ-ANI-03`、`REQ-ANI-04`、`REQ-ANI-05`；源站流式竞速协议见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec D**（D.3）。
- **前置依赖**：`T1.4`。
- **涉及包号与路径**：`CMP-019`（新增 `AnimeDetailView.xaml(.cs)`、`AnimeSourceEngine.cs`、`BangumiCatalogClient.cs`、`AnimePlayerView.xaml.cs`）。
- **关键契约**：不再内置 8 个采集站域名，改为首次引导导入社区订阅；保持 `verify-atelier.ps1 -AnimeOnly` 本地模拟源测试通过。
- **验证命令**：`verify-atelier.ps1 -AnimeOnly` + 960px 窄窗底栏与 100+ 集分页验证。

---

### Sprint 3 · 商业化完整度与护城河（P2）

#### `T3.1` 独立「设置中心」、系统托盘、单实例守护与 `Velopack` 自动更新
- **目标**：落地 `REQ-PLAT-02`、`REQ-PLAT-06`；单实例命名隔离与管道唤醒协议见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec A**（A.7）。
- **前置依赖**：`T1.1`、`T2.1`（`prism.db` 存储统计）。
- **涉及包号与路径**：规划新建 `CMP-021`（`src/Features/Settings/SettingsView.xaml(.cs)`、`SettingsViewModel.cs`）、`CMP-020`（`src/Core/Platform/SingleInstanceGuard.cs`、`TrayService.cs`、`src/Core/Net/ProxyHttpClientFactory.cs`）、`CMP-001`（引入 `H.NotifyIcon.Wpf`、`CommunityToolkit.Mvvm`、`Velopack`）。
- **关键契约与禁动红线**：单实例 `Mutex`/`NamedPipe` 必须按 `PRISMSHELF_DATA` 哈希隔离，绝不阻断自动化测试多实例；外观跟随 Windows `AppsUseLightTheme` 实时响应；清理缓存绝不动收藏/进度/源目录；保留 `RailSettingsBtn`、`AtelierSettingsView`。
- **验证命令**：`scripts/gallery.ps1 -Build` + 双击双开仅存单实例 + 切换系统深浅色联动 + 缓存分项体积归零测试 + 代理对 Bangumi 生效验证。

#### `T3.2` 全站跨馆 `Ctrl+K` 命令面板与首次运行 4 馆轻引导
- **目标**：落地 `REQ-PLAT-05`、`REQ-PLAT-08`。
- **前置依赖**：`T1.6`、`T2.1`、`T3.1`。
- **涉及包号与路径**：`CMP-020`（`src/Core/Ui/CommandPalette.xaml(.cs)`、`OnboardingOverlay.xaml(.cs)`）、`CMP-016/017/018/019` 各馆实现 `ICommandPaletteProvider` 注册。
- **关键契约与禁动红线**：`Ctrl+K` 统一唤起跨馆面板，支持 `>` 命令前缀（切换主题 / 打开设置 / 清缓存 / 刷新目录 / 打开日志）；`Ctrl+F` 保留为当前页本地筛选；首次引导（`!HasOnboarded`）可一键跳过且绝不覆盖用户已有目录配置。
- **验证命令**：`scripts/gallery.ps1 -Build` + 空 `PRISMSHELF_DATA` 启动出现 `AtelierOnboardingOverlay` + 文库页 `Ctrl+K` 跨馆搜索并直达原声播放/设置页。

#### `T3.3` 画集相似/重复图查重与本地打标/星评覆盖层
- **目标**：落地 `REQ-GAL-07`（重复图查重与本地元数据闭环）。
- **前置依赖**：`T2.1`、`T2.3`。
- **涉及包号与路径**：`CMP-001`（引入 `CoenM.ImageHash`）、`CMP-016`（`src/Features/Atelier/Gallery/GalleryDuplicateView.xaml(.cs)`、元数据编辑侧栏）。
- **关键契约与禁动红线**：源图目录全程只读（用户标签/星评/备注仅写 `prism.db` `gallery_user_meta` 表）；查重清理须弹出二次确认并仅移入 Windows 回收站（`Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(..., SendToRecycleBin)`），严禁静默硬删；无 `manifest.jsonl` 图库打标后可在探索页正常检索。
- **验证命令**：`verify-atelier.ps1 -Dataset <图库>` + 复制同图/缩放图验证相似组检出及回收站确认流程。

#### `T3.4` 原声桌面悬浮歌词窗、封面主色氛围与 LRCLIB 在线歌词
- **目标**：落地 `REQ-BGM-07`。
- **前置依赖**：`T2.5`。
- **涉及包号与路径**：`CMP-018`（`src/Features/Audio/Views/DesktopLyricsWindow.xaml(.cs)`、`Engine/AlbumAccentExtractor.cs`、`Engine/LrclibClient.cs`）。
- **关键契约与禁动红线**：悬浮歌词窗支持置顶、字号/透明度、锁定鼠标穿透（Win32 `WS_EX_TRANSPARENT | WS_EX_LAYERED`）及从托盘/播控条一键解锁；主色提取在后台线程降采样计算并确保与前景字对比度 ≥ 4.5:1；LRCLIB 检索须可关闭且受 `ProxyHttpClientFactory` 统一代理与超时约束。
- **验证命令**：`verify-atelier.ps1 -BgmOnly` + 实测锁定穿透点击底层应用 + 切专辑背景渐变过渡 + 无本地 `.lrc` 曲目在线拉取。

#### `T3.5` 番剧直链 `libmpv` 双后端与 Bangumi OAuth2 双向同步
- **目标**：落地 `REQ-ANI-06`、`REQ-ANI-08`；双后端与 OAuth2/DPAPI 协议见 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) **Spec D**（D.4 / D.5）。
- **前置依赖**：`T2.7`、`T3.1`（代理与设置页 OAuth 入口）。
- **涉及包号与路径**：`CMP-001`（按选型引入 `Flyleaf` 或 `Mpv.NET`）、`CMP-019`（`IAnimePlaybackBackend`、`LibMpvBackend.cs`、`WebView2Backend.cs`、`BangumiOAuthService.cs`）。
- **关键契约与禁动红线**：直链 `HLS/MP4/MKV` 走 `LibMpvBackend`（无 Airspace 遮挡、支持 ASS 字幕与正版 Anime4K），网页 `iframe` 保留 `WebView2Backend`；缺乏 `libmpv` 原生库时自动降级；OAuth Token 必须经 DPAPI `DataProtectionScope.CurrentUser` 加密落盘，严禁明文写入 `atelier.json`。
- **验证命令**：`verify-atelier.ps1 -AnimeOnly` + 实机测试 10-bit HEVC + ASS 字幕 + Anime4K 着色器 + 抽屉叠在视频上方无遮挡 + OAuth 令牌加密存储核验。

---

## 6. 全周期执行拓扑、总验闸门与 DeepSeek 派单 SOP

### 6.1 全周期 19 卡串/并行拓扑与三阶段总验闸门

```mermaid
flowchart LR
  T11["T1.1 壳体/DPI/防损"] --> T12["T1.2 V009清旧/Toast"]
  T11 --> T14["T1.4 番剧安全/弹幕"]
  T11 --> T15["T1.5 文库止血/缓存"]
  T12 --> T13["T1.3 冷启/停表/Esc"]
  T13 --> T16["T1.6 画集虚拟化/拆壳"]
  T14 --> G1{{"Sprint 1 Gate"}}
  T15 --> G1
  T16 --> G1
  G1 --> T17["T1.7 V009图档迁档"]

  T17 --> T21["T2.1 SQLite统一索引"]
  T17 --> T22["T2.2 右键/拖拽/壁纸"]
  T17 --> T27["T2.7 番剧详情/竞速"]
  T21 --> T23["T2.3 画集专业化"]
  T22 --> T23
  T21 --> T24["T2.4 NAudio/SMTC"]
  T24 --> T25["T2.5 真实队列/歌词"]
  T21 --> T26["T2.6 foliate-js阅读器"]
  T23 --> G2{{"Sprint 2 Gate"}}
  T25 --> G2
  T26 --> G2
  T27 --> G2

  G2 --> T31["T3.1 设置中心/托盘/更新"]
  G2 --> T33["T3.3 查重/本地打标"]
  G2 --> T34["T3.4 桌面歌词/LRCLIB"]
  T31 --> T32["T3.2 跨馆Ctrl+K/引导"]
  T31 --> T35["T3.5 libmpv/OAuth2"]
  T32 --> G3{{"Sprint 3 Gate"}}
  T33 --> G3
  T34 --> G3
  T35 --> G3
```

| 总验闸门 | 强制退出标准（全部退出码 `0` 方可进入下一阶段） |
| --- | --- |
| **`Sprint 1 Gate`**（`T1.1`–`T1.7`） | 全部 P0 缺陷与安全漏洞清零；冷启首窗 `< 500ms`、空库 WS `< 110MB`；`V009-atelier-flow` 实机图档迁档完成；`-Build` + 全部 5 套 `verify-atelier.ps1` + 3 个治理脚本全绿 |
| **`Sprint 2 Gate`**（`T2.1`–`T2.7`） | SQLite 增量索引、`NAudio` + SMTC、`foliate-js`（`<ruby>`/双栏/竖排/批注）、番剧详情页与流式竞速稳定；`-Build` + 全部 5 套 `verify-atelier.ps1` + 3 个治理脚本全绿 |
| **`Sprint 3 Gate`**（`T3.1`–`T3.5`） | 设置中心、单实例、系统托盘、`Velopack`、跨馆 `Ctrl+K`、查重、桌面歌词、`libmpv` 双后端与 OAuth2 全闭环；达成 [V009-PRD.md](V009-PRD.md) 第 1.2 节全部量化 SLA；3 个治理脚本与 `-RequireOutputs` 全绿 |

### 6.2 每次接单标准流程（6 步闭环）

1. 先查业务索引：`powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1` 与 `-Id <BIZ-*>`。
2. 必读契约：[DESIGN.md](../DESIGN.md)（锁定视觉 Token 与 AutomationId 禁删表）+ 本文档对应 `T*` 任务卡 + 涉及的 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) Spec。
3. 小步实现：单次 PR/提交只做一个 `T*`；新文件控制 `≤ 500 行`；遵循 [.agent/coding.md](../.agent/coding.md)（C# 4 空格 CRLF、XAML 2 空格 CRLF、新增公共方法写 `/// <summary>`、PowerShell UTF-8 BOM）。
4. 同步治理：新建目录时登记 `.agent/packages.json`；行为/入口变化同步更新 `.agent/BUSINESS.md`（每节 `≤ 40 行且 ≤ 4 KiB`）。
5. 强制验证：
   - `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build`
   - 对应模块 `verify-atelier.ps1`（画集 / 文库 / 压测 / `-BgmOnly` / `-AnimeOnly`）
   - `business.ps1 -Check`、`packages.ps1 -RequireOutputs`、`test-packages.ps1`
6. 提交交付：使用约定提交格式（如 `🐛 fix(novels): 放行纯文字 EPUB 导入并按内容哈希去重`），说明涉及 `BIZ-*`、`CMP-*` 与实测退出码。

### 6.3 可直接复制的 DeepSeek 派单 Prompt 模板

```markdown
请严格按仓库治理约定执行「映集」V009 开发任务：<填入任务编号，如 T1.1 / T2.4 / T3.1>。

1. 先阅读：
   - AGENTS.md
   - DESIGN.md（第 0.3 节 AutomationId 禁删清单、第 1.2 节清旧清单、第 2 节 V009 颜色 Token）
   - docs/V009-PRD.md 中对应的 REQ-* 条目
   - docs/V009-ARCHITECTURE.md 中的任务卡 <T*.*>、第 1.2 节拆分硬红线与第 6.1 节闸门
   - docs/V009-TECH-SPECS.md 中本卡引用的 Spec <A/B/C/D/E>（严格按协议常量、接口与边界实现，勿自行另发明方案）

2. 硬约束：
   - 一次只完成本任务卡范围，不顺手重写无关模块；
   - 严禁删除或重命名任何既有 AutomationId 与 atelier.json 既有字段；
   - 源图库、自选 EPUB 目录、本地原声目录全程只读；
   - 严禁在业务控件中写死未登记的十六进制色值；运行时创建的复用 Brush/Geometry 必须 .Freeze()；
   - 若新建顶层目录或组件包，须同步登记 .agent/packages.json；若行为/入口变动，须同步回写 .agent/BUSINESS.md（单节 <=40 行、<=4KiB）。

3. 完成后必须依次执行并报告真实结果与退出码：
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build
   - 对应模块的 verify\verify-atelier.ps1 回归
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
```
