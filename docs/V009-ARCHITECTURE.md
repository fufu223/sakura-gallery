# 映集 · V009 架构拆分方案与执行手册

> 版本：**V009 · 雅集流光（Atelier Flow）**
> 配套文档：[DESIGN.md](../DESIGN.md) · [V009-PRD.md](V009-PRD.md) · [V009-TECH-SPECS.md](V009-TECH-SPECS.md) · 组件规则：[components.md](../.agent/components.md) · 编码规范：[coding.md](../.agent/coding.md) · 分包规则：[packages.md](../.agent/packages.md)
> **状态说明（2026-12-27）**：本文既是架构规划也是执行手册。当前 `feat/v009-atelier-flow` 分支已落地的模块与任务在下文标注为 **已落地 / 部分落地**；标注 **规划 / 未落地** 的路径与接口尚未创建，不应作为现有能力引用。实际行为、数据边界与验收入口以[业务索引](../.agent/BUSINESS.md)和源码为准，产品目标见 [V009-PRD.md](V009-PRD.md)。

---

## 1. 当前架构与拆分红线

### 1.1 源码现状（按 2026-12-27 实测）

| 文件 | 原始行数 | 现状 |
| --- | --- | --- |
| `src/Features/Atelier/AtelierWindow.xaml` | `335` | 已拆为纯壳体：左轨 + 54px 顶栏 + 路由宿主 + 浮层宿主 + 灵动胶囊；四路由 / 搜索 / 空间抽屉已抽到 `Gallery/` 与 `AtelierWindow.Search.cs` |
| `src/Features/Atelier/AtelierWindow.xaml.cs` | `1500` | 仍承担窗口装配、主题、画集状态、文库 / 原声 / 番剧协调与全局快捷键，是后续拆分重点 |
| `src/Features/Atelier/AtelierWindow.Search.cs` | `495` | 画集搜索防抖、下拉、缩略图加载与直达 |
| `src/Features/Audio/BgmShelfView.xaml.cs` | `1418` | 唱片架、专辑库、珍藏、作曲家、播控条、歌词页、混音 / 休眠 / 队列浮层与渲染仍在同一控件 |
| `src/Features/Anime/AnimeShelfView.xaml.cs` | `1453` | 番剧目录、放送表、追番、源站抽屉与海报墙渲染 |
| `src/Features/Anime/AnimePlayerView.xaml.cs` | `1105` | WebView2 生命周期、选集 / 切源、看门狗、弹幕与播放状态桥接 |
| `src/Features/Anime/AnimeSourceEngine.cs` | `820` | MacCMS / Kazumi 规则解析、默认 8 源、测速与并发查询 |
| `src/Features/Anime/BangumiCatalogClient.cs` | `771` | Bangumi 目录、搜索分页、放送表、图片 LRU / 磁盘缓存 |
| `src/Features/Novels/NovelReaderView.xaml.cs` | `621` | 原生 WPF 阅读器：流式行、目录、纸色、排版面板与续读 |
| `src/Core/Storage/AppDatabase.cs` | `663` | SQLite WAL 索引库、隔离重建与三馆缓存同步 |
| `src/Features/Atelier/AtelierStore.cs` | `745` | `atelier.json` 配置、备份 / 隔离恢复、收藏 / 展架 / 偏好读写 |

已完成的实际拆分：
- `src/Features/Atelier/Gallery/`：`GalleryExhibitionView`、`GalleryCollectionsView`、`GalleryFavoritesView`、`GalleryExploreView`、`AtelierSearchOverlay`、`AtelierDrawerView`；`AtelierWindow.NovelWallpaper.cs` / `NovelChrome.cs` / `Anime.cs` / `Bgm.cs` 分文件承载集成。
- `src/Features/Novels/NovelShelfView.xaml(.cs)` 独立于主窗，通过回调契约接入。
- `src/Features/Audio/Engine/`：`NAudioEngine`、`GaplessQueueSampleProvider`、`AmbientMixerProvider`、`AudioDspProviders`、`SmtcBridge`；`BgmMixerDrawerBuilder` 独立构建混音抽屉。
- `src/Features/Anime/`：`AnimeProxyServer`、`DandanPlayClient`、`AnimeSourceEngine`、`BangumiCatalogClient` 分文件；播放器前端已外置至 `src/Assets/Player/`（`player.html` / `player.css` / `player.js` + `hls.min.js`，`RES-005`）。
- `src/Core/`：日志、窗口、桌面壁纸、SQLite、目录监听、Toast、导航历史、快捷键速查、平滑滚动（`CMP-020`）。

**尚未创建（规划）**：`src/Features/Settings/`（设置中心）、`src/Core/Ui/CommandPalette.*`、`src/Core/Platform/SingleInstanceGuard.cs` / `TrayService.cs`、`src/Core/Net/`、`src/Assets/Reader/`（`foliate-js` 宿主）、`src/Features/Anime/LibMpvBackend.cs` / `BangumiOAuthService.cs`、`DesktopLyricsWindow` / `LrclibClient`、`GalleryDuplicateView` 等。

### 1.2 拆分硬红线

1. **单文件规模**：新增或重构拆分后的 C# / XAML 文件原则上 **`≤ 500` 行**；超过 `700` 行必须按职责拆出独立 `UserControl`、服务类或 `partial`（仅限同一控件分工）。既有超标文件在功能改动范围内逐步瘦身。
2. **禁止内联巨型前端资源**：HTML / CSS / JS 外置到 `src/Assets/` 下作为独立文件维护，禁止往 `.cs` 字符串中继续塞网页代码。
3. **依赖单向**：`App / 窗口装配` → `Features/*` → `Core/*`；`Core` 不引用 `Features`；功能组件之间不直接访问彼此私有控件，跨馆协同（伴读胶囊、番剧起播停原声、设为文库壁纸等）由主窗通过回调 / 事件与公开方法协调。
4. **既有契约零破坏**：不得删除或重命名 [DESIGN.md](../DESIGN.md) 0.3 节列出的当前 `AutomationId`；不得删除或重命名 `atelier.json` 既有字段；`src/Features/Reading/` 解析层不引用窗口或控件。

---

## 2. 目标分层架构与分包登记

```mermaid
flowchart TD
  App["App.xaml.cs / 窗口装配（AtelierWindow）"]
  Core["src/Core/（CMP-020 已建，部分能力）"]
  Gallery["src/Features/Atelier/（CMP-016）"]
  Novels["src/Features/Novels/ + Reading/（CMP-017 / CMP-014）"]
  Audio["src/Features/Audio/（CMP-018）"]
  Anime["src/Features/Anime/（CMP-019）"]
  Settings["src/Features/Settings/（CMP-021 规划，未创建）"]

  App --> Core
  App --> Gallery
  App --> Novels
  App --> Audio
  App --> Anime
  App -. 规划 .-> Settings

  Gallery --> Core
  Novels --> Core
  Audio --> Core
  Anime --> Core
  Settings -. 规划 .-> Core
```

### 2.1 分包现状（对照 `.agent/packages.json`）

| 包号 | 责任路径 | 状态 | 已落地职责 / 缺口 |
| --- | --- | --- | --- |
| `CMP-020` | `src/Core/` | 已创建（部分能力） | 已落地：`AppLogger`、`WindowChromeService` / `IWindowChromeService` / `WindowPlacement`、`DesktopWallpaperService`、`AppDatabase`（SQLite WAL）、`DirectoryWatchService`、`ToastHost` / `IToastService`、`NavigationHistory`、`ShortcutSheetOverlay`、`SmoothScroll`。缺口：统一网络 / 代理工厂、设置存储、命令面板、首次引导、单实例与托盘 |
| `CMP-021` | `src/Features/Settings/` | 规划，未创建 | 设置中心（外观 / 存储清理 / 代理 / 行为 / 关于更新）无 UI 入口 |
| `CMP-016` | `src/Features/Atelier/` | 已有拆分 | 壳体 `AtelierWindow.xaml` 335 行；`Gallery/` 四路由 + 搜索浮层 + 空间抽屉；`AtelierLightbox`、`AtelierFilmstrip`、`AtelierStore`、`AtelierCatalog`、`AtelierImageMeta`、`AtelierThumbs`、`AtelierPieceActions`、缩略图 LRU、`Motion/`。缺口：主窗 .cs 仍 1500 行，详情页内部变换与右键仍集中 |
| `CMP-017` | `src/Features/Novels/` | 已拆分 | `NovelShelfView` 独立、`NovelShelf` 扫描 / 哈希去重 / 封面缓存、`NativeNovelImport` / `NovelImport`、`EpubWriter`、原生 WPF `NovelReaderView`。规划：`FoliateReaderHost` 与 `src/Assets/Reader/` 未创建 |
| `CMP-018` | `src/Features/Audio/` | 已拆分引擎 | `AudioCatalog`、`AudioMetadataReader`、`AudioModels`、`AudioPlaybackController`、`BgmShelfView(.xaml)`、`BgmMixerDrawerBuilder`、`Engine/`（NAudio / Gapless / Ambient / DSP / SMTC）。规划：视图按 `Views/` 拆分、桌面歌词窗、LRCLIB |
| `CMP-019` | `src/Features/Anime/` | 已拆分 | `AnimeModels`、`AnimeShelfView`、`AnimePlayerView`、`AnimeSourceEngine`、`BangumiCatalogClient`、`AnimeProxyServer`、`DandanPlayClient`；播放器前端资源 `RES-005`。规划：`AnimeDetailView`、`IAnimePlaybackBackend` / `LibMpvBackend`、`BangumiOAuthService` |

其余 `CMP-001`、`CMP-014`、`DOC-*`、`VER-*`、`RES-*`、`REL-001` 及具体路径以 [packages.json](../.agent/packages.json) 为准。

---

## 3. 核心类型与 SQLite Schema

### 3.1 已落地核心类型（节选）

```csharp
// src/Core/Storage/AppDatabase.cs
internal sealed class AppDatabase : IAppDatabase
{
    Task InitializeAsync(CancellationToken ct = default);
    string? GetKv(string key);
    Dictionary<string, GalleryIndexRow> LoadGalleryRows(string rootFolder);
    void SyncGalleryRows(IReadOnlyList<GalleryIndexRow> upserts, IReadOnlyList<string> removedPaths);
    Dictionary<string, NovelIndexRow> LoadNovelRowsByPath();
    void SyncNovelRows(IReadOnlyList<NovelIndexRow> upserts, IReadOnlyList<string> removedHashes);
    Dictionary<string, AudioIndexRow> LoadAudioRows(string rootFolder);
    void SyncAudioRows(IReadOnlyList<AudioIndexRow> upserts, IReadOnlyList<string> removedPaths);
}

// src/Core/Ui/ToastHost.xaml.cs + IToastService.cs
public interface IToastService
{
    void Show(string message, ToastLevel level = ToastLevel.Info,
        string? actionText = null, Action? action = null, TimeSpan? duration = null);
    void ShowProgress(string id, string message, double? fraction = null, Action? cancel = null);
    void CompleteProgress(string id);
}

// src/Core/Platform/WindowChromeService.cs
public interface IWindowChromeService
{
    void Attach(Window window);
    void ApplyBackdrop(bool lightTheme, bool useMica);
    void SetCaptionHeight(double height);
    void SavePlacement(Window window);
    void RestorePlacement(Window window);
}

// src/Core/Ui/NavigationHistory.cs：有界 50 条历史（Push / GoBack / GoForward / Clear）
```

功能组件不通过虚构的跨馆接口通信，当前采用：
- `Gallery*View` 向主窗暴露路由事件与输入模型（如 `SortChanged`、`ShelfSelected`、`AddShelfRequested`）；主窗负责状态、持久化与视图刷新。
- `NovelShelfView` 通过 `NovelShelfCallbacks` 回调契约接入打开 / 导入 / 收藏 / 进度。
- `BgmShelfView` / `AnimeShelfView` 由主窗按需创建（惰性），暴露 `PlaybackChanged` / `PlaybackStarted` / `SearchCleared` / `CinemaFullscreenChanged` 等事件；`AtelierWindow.Bgm.cs` / `Anime.cs` / `NovelWallpaper.cs` 负责协调。
- `AppLogger` 提供 `Initialize()`、`AttachGlobalHandlers(Application)`、`Info/Warn/Error/Fatal` 与 `CloseAndFlush()`。

**规划中未落地的接口**（勿当作现状）：`ICommandPaletteProvider`、`IAnimePlaybackBackend` / `LibMpvBackend`、`INovelReaderBackend` / `FoliateReaderHost`、`BangumiOAuthService`、`SingleInstanceGuard` / `TrayService`、`ProxyHttpClientFactory`。

### 3.2 `prism.db`（SQLite WAL）Schema

以下 Schema 已由 `AppDatabase.SchemaSql` 实际创建；`gallery_items`、`novel_books`、`audio_tracks` 为活跃索引表，其余为已建好供后续能力使用的扩展表。删除此库可无损重建索引缓存。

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
    status INTEGER NOT NULL DEFAULT 0,
    reading_seconds INTEGER NOT NULL DEFAULT 0,
    added_at INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS novel_annotations (
    id TEXT PRIMARY KEY,
    content_hash TEXT NOT NULL,
    kind TEXT NOT NULL,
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
    cover_cache_path TEXT,
    extra_json TEXT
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
    kind TEXT NOT NULL,
    file_path TEXT NOT NULL,
    bytes INTEGER NOT NULL,
    last_access_utc INTEGER NOT NULL
);
```

后台实际使用 `nv-` / `gallery_items` / `novel_books` / `audio_tracks` 与 `PRAGMA journal_mode=WAL`；损坏数据库隔离为 `prism.corrupt.<timestamp>.db` 后重建（`AppDatabase.ResolveDataRoot` 受 `PRISMSHELF_DATA` 隔离）。

---

## 4. 依赖与开源组件落地矩阵

### 4.1 工程配置（已落地）

- `src/PrismShelf.csproj`：`TargetFramework=net8.0-windows10.0.19041.0`，`UseWPF=true`，`ApplicationManifest=app.manifest`，`IncludeNativeLibrariesForSelfExtract=true`，`Version=5.0.0`。
- `src/app.manifest`：声明 Windows 10/11 兼容与 `PerMonitorV2` DPI 感知、`longPathAware`。
- 发布输出：`dist\atelier\映集.exe`（由 `scripts/gallery.ps1 -Build` 生成）。

### 4.2 实际引用的 NuGet 包（`src/PrismShelf.csproj`）

| 包 | 版本 | 当前用途 |
| --- | --- | --- |
| `Serilog` + `Serilog.Sinks.File` | `4.2.0` / `6.0.0` | 按日滚动日志（保留 14 天、单文件 10 MB） |
| `Microsoft.Data.Sqlite` | `8.0.11` | `prism.db` 三馆元数据缓存 |
| `VirtualizingWrapPanel` | `2.1.0` | 典藏目录、番剧海报墙等虚拟化网格 |
| `XamlAnimatedGif` | `2.3.1` | 画集详情页 GIF 动图播放 |
| `NAudio` + `NAudio.Vorbis` | `2.2.1` / `1.5.0` | 原声单混音图、Gapless、EQ、氛围合成、WASAPI、虚拟时钟 |
| `z440.atl.core`（`ATL.NET`） | `6.14.0` | FLAC / MP3 / M4A / OGG / Opus / WMA / AIFF 等标签、封面与 ReplayGain |
| `Microsoft.Web.WebView2` | `1.0.2903.40` | 番剧放映室（本地 `player.local` + 代理） |
| `SkiaSharp.Skottie` + `SkiaSharp.Views.WPF` | `2.88.9` | Fufu Lottie 动效；`AtelierImageMeta` 中 WebP / AVIF / HEIC 等延迟降级解码 |

**规划但尚未引入**：`foliate-js`（静态资源）、`CommunityToolkit.Mvvm`、`H.NotifyIcon.Wpf`、`Velopack`、`CoenM.ImageHash`、`Flyleaf` / `Mpv.NET`。
**不采用**：整套 `WPF-UI` / `HandyControl` 等重型控件皮肤框架；Win11 窗口细节由 `WindowChromeService` 的轻量 P/Invoke 完成。

---

## 5. 分期任务与当前状态

> 任务卡目标详见 [V009-PRD.md](V009-PRD.md) 与 [V009-TECH-SPECS.md](V009-TECH-SPECS.md)。以下为当前分支的实际完成度。

### Sprint 1 · 止血、安全与丝滑地基

| 任务 | 状态 | 已落地内容 / 缺口 |
| --- | --- | --- |
| `T1.1` Win11 原生窗口、DPI、崩溃捕获与配置防损 | 已落地 | `WindowChromeService`（Snap Layouts、任务栏防遮挡、DWM 圆角 / 暗色标题栏、多屏位置记忆）、`PerMonitorV2` 清单、`AppLogger` 全局异常与日志、`AtelierStore` 备份轮转与损坏隔离、`AppDatabase` 损坏隔离重建 |
| `T1.2` 全站 V009 视觉清旧、Toast 与焦点环 | 已落地 | 颜色 / 语义 Token、`AtelierFocusVisual`、`ToastHost`、Lightbox 发丝线与圆角、删除硬编码路径 / 死节点 / 过期文案、文库横幅铃铛对比、阅读态不加载整窗壁纸 |
| `T1.3` 冷启动加速、空转定时器与 Esc 栈 | 部分落地 | 原声 / 番剧视图惰性创建、Fufu 动画卸载释放、`Esc` 统一逐层关闭栈与部分定时器停止；未做完整启动 SLA 与全量空闲 CPU 采样固化 |
| `T1.4` 番剧安全、真实弹幕与海报墙虚拟化 | 已落地 | `AnimeProxyServer`（SSRF 校验、4 MiB 流式转发、`Range` / `206`、CORS 收敛、HLS 改写）、`player.html` 外置与沙箱、防 XSS、`DandanPlayClient` 两步匹配 + 签名、Canvas 弹幕、海报墙虚拟化与内存 / 磁盘 LRU |
| `T1.5` 文库止血（纯文字、哈希去重、缓存、虚拟化） | 已落地 | 纯文字 EPUB 放行、SHA-256 去重、`sha256:` 进度 / 珍藏键、`novel_books` + 封面缓存、双视图虚拟化、150ms 防抖、滚轮修复、单屏章 100% |
| `T1.6` 画集止血与主窗瘦身 | 部分落地 | 三档缩略图 + 并发去重 + 2 GiB 磁盘 LRU + 内存 LRU + Skia 降级、`SmoothScroll`、`PageStep=56` 增量追加、`Gallery/` 视图与 `NovelShelfView` 拆分、`AtelierWindow.xaml` 335 行；`AtelierWindow.xaml.cs` 仍 1500 行，未达到整体 ≤350 行目标 |
| `T1.7` V009 设计图档迁档与证据封版 | 已落地 | `design/versions/V009-atelier-flow/` 与 `verify/evidence/V009-atelier-flow/R001/` 为当前唯一版本，`V008` 目录已移除，清单可经 `packages.ps1` 校验 |

### Sprint 2 · 商业级核心体验跃升

| 任务 | 状态 | 已落地内容 / 缺口 |
| --- | --- | --- |
| `T2.1` SQLite 统一索引与目录监听 | 已落地 | `AppDatabase` 全量 Schema、画集 / 文库 / 原声缓存读写、`DirectoryWatchService` 500ms 防抖只读监听 |
| `T2.2` 右键、拖拽、桌面壁纸、历史栈与平滑滚动 | 已落地 | `AtelierPieceActions` 右键菜单、拖入文件夹 / 拖图出站、`DesktopWallpaperService`、`NavigationHistory`（`Alt+←/→`、鼠标侧键）、`F1` / `?` 速查、`SmoothScroll` |
| `T2.3` 画集专业化（缩放 / 筛选 / 展架 / 现代格式 / Prompt） | 部分落地 | 光标居中 0.25×–8×、真 1:1、`R` 旋转、`H` 镜像、5s 幻灯片、GIF、排序 / 比例 / 4K+ / 格式筛选、PNG Prompt / EXIF、自定义展架与多归属、Skia 降级；缺本地用户标签 / 星级编辑、主色筛选、密度滑块 / 4 布局、多选批量与查重 |
| `T2.4` 原声引擎换代与 SMTC | 已落地 | `NAudio` 单混音图、Gapless、交叉淡入、ReplayGain、10 段 EQ、WASAPI 共享 / 独占与虚拟时钟、SMTC 与任务栏三键、`LastPositionSeconds` 断点恢复 |
| `T2.5` 原声队列、歌单、进度与多编码歌词 | 部分落地 | 播放队列抽屉（收藏 / 专辑 / 全库集合）、A-B 循环、定时休眠渐隐、氛围 6 路内存合成、三语 / 双语歌词页；缺自定义歌单 CRUD / M3U8、拖拽 Seek、手滚防抢占、歌词偏移与多编码识别 |
| `T2.6` 阅读器换代（`foliate-js`）与书库增强 | 未落地 | 未引入 `foliate-js`、WebView2 阅读宿主、注音 / 双栏 / 竖排、批注 / 书签 / 全文检索、TTS、书库排序 / 状态 / TXT·PDF 导入；现有原生 WPF 阅读器可继续演进 |
| `T2.7` 番剧详情页、源站流式竞速与播控增强 | 部分落地 | Bangumi 年份 / 筛选修复、UA、目录分段查询与按页重试、开源源抽屉 + 8 默认源、MacCMS / Kazumi 订阅、业务测速、首源竞速、8s 首帧看门狗、失败换源、同进度切源、跳过 OP、±10s / ±5s / 长按 2×、倍速、超分、比例、弹幕样式、全屏、PNG 截图；缺番剧详情页、5s 自动连播、PiP、>100 集分页、统一指数退避与社区源订阅引导 |

### Sprint 3 · 商业化完整度与护城河（全部未落地）

| 任务 | 状态 | 规划范围 |
| --- | --- | --- |
| `T3.1` 设置中心、托盘、单实例与自动更新 | 未落地 | `SettingsView`、系统托盘、`SingleInstanceGuard`、缓存治理、强调色 / Mica 开关、`Velopack` |
| `T3.2` 跨馆命令面板与首次运行引导 | 未落地 | `Ctrl+K` 升级为跨馆命令面板（`>` 命令）、4 馆轻引导 |
| `T3.3` 相似 / 重复图查重与本地元数据覆盖层 | 未落地 | pHash / dHash、`gallery_user_meta` / `gallery_shelves` UI、回收站安全清理 |
| `T3.4` 桌面悬浮歌词、主色氛围与 LRCLIB | 未落地 | 置顶 / 穿透桌面歌词窗、封面色氛围、在线歌词 |
| `T3.5` `libmpv` 双后端与 Bangumi OAuth2 | 未落地 | `IAnimePlaybackBackend` / `LibMpvBackend`、Anime4K / ASS 字幕、DPAPI 加密 Token 与双向同步 |

### 5.1 阶段闸门核对

| 闸门 | 当前状态与尚未满足的退出条件 |
| --- | --- |
| Sprint 1 Gate（`T1.1`–`T1.7`） | 功能主体已落地；`T1.3` 的量化启动 / CPU SLA 与 `T1.6` 的主窗 .cs 瘦身未收口；量化指标须按 PRD 实测后另行登记 |
| Sprint 2 Gate（`T2.1`–`T2.7`） | `T2.1/T2.2/T2.4` 已落地，`T2.3/T2.5/T2.7` 部分落地，`T2.6` 未落地；不得宣称 Sprint 2 通过 |
| Sprint 3 Gate（`T3.1`–`T3.5`） | 全部未落地 |

---

## 6. 执行流程、验收闸门与派单模板

### 6.1 每次接单标准流程

1. 先查业务索引：`powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1` 与 `-Id <BIZ-*>`。
2. 必读契约：[DESIGN.md](../DESIGN.md)（视觉 Token 与当前 AutomationId 禁删表）+ [V009-PRD.md](V009-PRD.md) 对应 `REQ-*` + 本文对应任务状态 + 涉及的 [V009-TECH-SPECS.md](V009-TECH-SPECS.md) 协议。
3. 小步实现：单次提交只做一个可独立审阅的目的；新增文件控制 `≤ 500` 行；遵循 [.agent/coding.md](../.agent/coding.md)（C# 4 空格 CRLF、XAML 2 空格 CRLF、新增公共方法写 `/// <summary>`、PowerShell UTF-8 BOM）。
4. 同步治理：新建目录时登记 `.agent/packages.json`；行为 / 入口变化同步更新 `.agent/BUSINESS.md`（每节 `≤ 40` 行且 `≤ 4 KiB`）；未落地规划与现状分开记录。
5. 强制验证（按改动范围选择，文档 / 包号 / 设计归档类改动也必须通过治理脚本）：
   - `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build`
   - 对应模块 `verify\verify-atelier.ps1`（画集 / 文库 / 压测 / `-BgmOnly` / `-AnimeOnly`）
   - `business.ps1 -Check`、`packages.ps1 -RequireOutputs`、`test-packages.ps1`
6. 提交交付：使用约定提交格式（如 `📝 docs(atelier): 按当前实现更新 V009 文档`），说明涉及 `BIZ-*`、`CMP-*` 与实测退出码。

### 6.2 闸门退出标准

| 闸门 | 退出标准 |
| --- | --- |
| **Sprint 1 Gate** | 全部 P0 缺陷与安全漏洞清零；冷启首窗 `< 500ms`、空库 WS `< 110MB`；设计图档迁档完成；`-Build` + 五套 `verify-atelier.ps1` + 三个治理脚本全绿 |
| **Sprint 2 Gate** | SQLite 增量索引、`NAudio` + SMTC、`foliate-js`（注音 / 双栏 / 竖排 / 批注）、番剧详情页与流式竞速稳定；`-Build` + 五套回归 + 三个治理脚本全绿 |
| **Sprint 3 Gate** | 设置中心、单实例、系统托盘、`Velopack`、跨馆 `Ctrl+K`、查重、桌面歌词、`libmpv` 双后端与 OAuth2 全闭环；达成 PRD 第 1.2 节量化 SLA；三个治理脚本与 `-RequireOutputs` 全绿 |

### 6.3 派单 Prompt 模板

```markdown
请严格按仓库治理约定执行「映集」V009 开发任务：<填入任务编号，如 T1.1 / T2.4 / T3.1>。

1. 先阅读：
   - AGENTS.md
   - DESIGN.md（0.3 节 AutomationId 禁删表、1.2 节防回归约束、2 节颜色 Token）
   - docs/V009-PRD.md 中对应的 REQ-* 条目
   - docs/V009-ARCHITECTURE.md 中的任务状态与闸门、docs/V009-TECH-SPECS.md 中对应的 Spec
   - .agent/BUSINESS.md 中涉及的业务编号

2. 硬约束：
   - 一次只完成本任务卡范围内可独立审阅的改动；
   - 严禁删除或重命名任何既有 AutomationId 与 atelier.json 既有字段；
   - 源图库、自选 EPUB 目录、本地原声目录全程只读；
   - 严禁在业务控件中写死未登记的十六进制色值；运行时创建的复用 Brush/Geometry 必须 .Freeze()；
   - 若新建顶层目录或组件包，须同步登记 .agent/packages.json；若行为/入口/数据契约变动，须同步回写 .agent/BUSINESS.md 与文档状态表。

3. 完成后必须依次执行并报告真实结果与退出码（按改动范围）：
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build
   - 对应模块的 verify\verify-atelier.ps1 回归
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs
   - powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
```
