# 映集 · 设计契约（V009 · 雅集流光 / Atelier Flow）

> 本文件锁定当前分支**已落地**的 V009 设计契约，行为与入口以[业务索引](.agent/BUSINESS.md)和源码为准。
> 产品目标与路线图：[V009-PRD.md](docs/V009-PRD.md) · 架构拆分与任务状态：[V009-ARCHITECTURE.md](docs/V009-ARCHITECTURE.md) · 子系统协议：[V009-TECH-SPECS.md](docs/V009-TECH-SPECS.md)。
> 设计图档基线：[V009-atelier-flow](design/versions/V009-atelier-flow/README.md) · 实机证据：[R001](verify/evidence/V009-atelier-flow/R001/README.md)。

> **版本演进**：自提交 `19fb4a9` 起，线上源码切换为 **V009 · 雅集流光**（温润宣纸 / 星夜暗房双外观、左侧 `82px` 浮岛导轨、`54px` 通栏无框页眉、`1px` 发丝线、柔和圆角、零硬偏移黑阴影）。旧版 V008 赛璐璐硬边契约废止。PRD / ARCHITECTURE 中标注为规划或未落地的条目不是现状。

## 0. 业务不可破坏基线（最高优先级）

### 0.1 数据契约与只读边界

- 个人配置由 [AtelierStore.cs](src/Features/Atelier/AtelierStore.cs) 读写 `%LOCALAPPDATA%\PrismShelf\atelier.json`，`PRISMSHELF_DATA` 隔离规则不变；写盘经进程内互斥锁、临时文件原子替换，覆盖前轮转 `.bak`。读取遇损坏 JSON 时将原文件隔离为 `atelier.corrupt.<timestamp>.json`，尝试从 `.bak` 恢复，绝不静默清空后覆盖。
- 已存在字段（读取旧配置时缺失按默认值补齐，**禁止删除或重命名**）：
  - 全局与窗口：`SchemaVersion`、`WindowPlacement`、`Seeded`、`Directory`、`IncludeAllRatings`、`LightTheme`、`CelWallMode`、`Favorites`、`Shelves`、`CustomShelves`、`MultiShelves`。
  - 文库：`NovelDirectory`、`NovelWallpaperPath`、`NovelWallpaperHistory`、`NovelChapters`、`NovelPositions`（`Chapter` / `ScrollFraction` / `AnchorRow` / `RowFraction`）、`NovelFavorites`、`NovelLastRead`、`NovelSettings`（`FontSize`、`LineHeight`、`FocusMode`、`NightMode`、`PaperTheme`）。
  - 原声 `Audio`：`Directory`、`Volume`、`Muted`、`PlayMode`、`FavoritePaths`、`LastTrackPath`、`LastPositionSeconds`、`OutputDeviceId`、`WasapiExclusive`、`CrossfadeSeconds`、`ReplayGainEnabled`、`EqEnabled`、`EqBands`、`AmbientChannels`。
  - 番剧 `Anime`：`Network`、`Sources`、`DefaultSourcesSeeded`、`DefaultSourcesVersion`、`FollowedSubjects`、`WatchHistory`、`DanmakuEnabled`、`PlaybackSpeed`、`SkipIntroSeconds`、`UpscaleMode`、`AspectMode`、`PreferredSourceId`、`DanmakuApiBase`、`DanmakuAppId`、`DanmakuAppSecret`。
  - 展架：内置 `本命精选`、`壁纸候选`、`构图灵感` 三架 + `全部珍藏`；`CustomShelves` 保存自定义名单，`MultiShelves` 保存单图多展架归属，`Shelves` 保留旧单值字典兼容。
- 统一本地索引库 `prism.db`（SQLite WAL，位于数据根目录）是**可无损重建的派生缓存**：当前实际使用 `gallery_items`、`novel_books`、`audio_tracks` 索引；`kv_meta`、`gallery_user_meta`、`gallery_shelves`、`gallery_shelf_items`、`novel_annotations`、`audio_playlists`、`audio_playlist_items`、`anime_cache_meta` 表已随 Schema 建好，其中尚无 UI 入口的部分仅作后续扩展预留。数据库损坏时自动隔离为 `prism.corrupt.<timestamp>.db` 并重建。
- **只读边界**：本地画集目录、`manifest.jsonl`、自选轻小说目录与本地原声目录全程只读，绝不写回原目录。托管 EPUB 位于 `novels/epub`，按 SHA-256 去重，失败或取消不发布半成品。缓存、WebView2 运行数据、日志与番剧截图均受 `PRISMSHELF_DATA` 隔离。

### 0.2 四馆路由与已落地入口

- **画集艺术室（4 路由 + 详情）**：
  - 展厅：Hero 扉页、策展主题带、交错画框墙 / 斜切透卡墙两种墙体（内部按宽高比等高排版）、每批 56 幅增量展开、随机换展；
  - 典藏目录：类型筛选、三图拼贴目录卡、系列详情钻取；
  - 我的收藏：全部珍藏 + 三大默认展架与自定义展架（新建 / 删除）、单图多展架归属；
  - 灵感探索：评分优先 / 最新修改 / 分辨率 / 文件名排序，全部 / 横屏 / 竖屏 / 方图 / 4K+ 比例筛选，全部 / PNG / JPG / WebP / GIF 格式筛选，画师索引与双层视觉标签。
  - 嵌入式壁纸详情页（`AtelierLightbox`）：顶栏与左轨常驻；`←/→` 翻图、光标居中滚轮无级缩放（`0.25×–8×`）、`Z` 真 1:1 原像素并拖拽平移、`R` 旋转、`H` 水平镜像、`Space` 5 秒幻灯片、`I` 信息栏、`F` 收藏、多展架切换、GIF 动图、PNG AI Prompt / EXIF 摘要、定位文件、设为文库壁纸与 Windows 桌面壁纸；底部每组最多 5 张同组画作缩略带，单张作品自动收起；返回恢复原滚动位置。
- **轻小说文库（2 路由 + 原生阅读器）**：
  - 书海：`100px` 窗景壁纸横幅 + 最多 12 本手风琴「最近阅读」+ 封面精装墙 / 书脊目录表双视图 + 书名 / 作者防抖筛选 + 本地 EPUB / 链接导入与壁纸铃铛；托管目录与自选只读目录按 SHA-256 合并去重。
  - 珍藏：自定义分组筛选胶囊与大封面墙，留空归「未分组」并排末尾，支持分组编辑与移出珍藏。
  - 内置阅读器（`NovelReaderView`，原生 WPF）：按书脊流式解析长章，目录 / 左右键切章、插画放大、专注模式、字号与行距滑块、进度续读；独立于艺术室的三套纸感外观 `paper`（素笺）/ `sage`（松烟）/ `night`（星夜）与 `NightMode` 兼容。
- **原声唱片馆（4 路由 + 歌词 / 伴读）**：
  - 唱片架（CD 侧标与唱片盘扉页、伴读情绪筛选条、唱片墙、当前专辑曲目与 6 路氛围快捷卡）、专辑库、珍藏歌单（红心曲目清单）、作曲家索引。
  - 底部 `70px` 播控坞；NAudio 48kHz / 2ch / IEEE Float 单混音图；播放 / 暂停、上下曲、循环 / 单曲 / 随机、A-B 区间循环、进度与音量、双语歌词切换、歌词抽屉、6 路氛围混音抽屉、播放队列抽屉、定时休眠（渐隐、归零氛围开关）；Windows SMTC 与任务栏三键。
  - 跨馆伴读灵动胶囊 `BgmCompanionPill`（画集 / 文库路由显示，原声与番剧路由隐藏）；番剧起播时自动暂停原声。
- **在线番剧放映馆（4 路由 + 放映室）**：
  - 推荐（Hero 轮播 + 周一至周日今日新番放送条 + 热门海报墙）、全部番剧（排序 / 地区 / 风格与版本 / 年份筛选、20 部一页加载更多、320ms 防抖搜索）、放送表（周一至周日）、追番（全部 / 在看 / 想看 / 已看完筛选、进度续播、卡片状态切换、取消追番 4.8 秒撤销）。
  - 放映室（WebView2 + 离线 `hls.min.js`）：顶部 HUD 与右侧选集 / 切换资源双 Tab；首条匹配直链即播，其他源后台补齐；切源保留进度并取消旧请求；8 秒首帧看门狗与 20 秒自动起播总预算；跳过 OP（+85s）、±10s 按钮、键盘 ±5s / Shift ±15s、长按 `→` 临时 2×、0.5×–2× 倍速、HLS 多清晰度、WebGL2 超分（CAS / 均衡 / 极致）、画面比例、Canvas 轨道防重叠弹幕（真实两步弹弹play 匹配，可调不透明度 / 字号 / 区域）、影院全屏（`F` / 双击 / `Esc`）、PNG 截图（`S`）。
  - 规则源抽屉支持番剧网络代理分流与连接测试、订阅 MacCMS JSON API / Kazumi 规则、同步社区规则索引、测速、启停与删除；默认增量补齐 8 个开源源。本地代理 `/hls-proxy` 与 `/media-proxy` 只允许公网 HTTP(S) 目标并校验每跳重定向，4 MiB 分块流式转发，CORS 仅允许 `https://player.local`。
- **全局入口**：`Ctrl+K` 画集实时下拉搜索（120ms 防抖）、`Ctrl+O` 收藏空间与图源抽屉、`F1` / `?` 快捷键速查、`Alt+←/→` 与鼠标侧键（`XButton1/2`）历史前进后退、`Home/End` 跳至当前滚动容器顶 / 底、`Esc` 逐层关闭。
- **未落地入口**（不得在文档中当作现状）：设置中心、跨馆命令面板、系统托盘 / 单实例、首次运行引导、强调色预设等，详见 [V009-PRD.md](docs/V009-PRD.md)。

### 0.3 必须保留的既有 AutomationId（零删改红线）

以下为当前源码中实际存在的稳定 `AutomationId`（桌面回归脚本与无障碍契约依赖，重构不得删除或重命名）：

- 壳体 / 全局：`AtelierWindow`、`AtelierThemeToggle`、`AtelierShuffleRail`、`AtelierShuffleBtn`、`AtelierDrawerButton`、`AtelierDrawer`、`AtelierDrawerClose`、`AtelierDrawerPick`、`AtelierDrawerRescan`、`AtelierRatingSafe`、`AtelierRatingAll`、`AtelierEmpty`、`AtelierPickFolder`、`AtelierToastHost`、`AtelierToastUndoBtn`、`AtelierShortcutSheet`、`AtelierSearchBox`、`AtelierSearchDropdown`、`AtelierSearchResults`、`HeaderStatusBtn`、`RailGalleryBtn`、`RailNovelBtn`、`RailAudioBtn`、`RailAnimeBtn`、`RouteExhibition`、`RouteCollections`、`RouteFavorites`、`RouteExplore`。
- 画集：`AtelierExhibitionList`、`WallModeBento`、`WallModeCel`、`AtelierCollectionsList`、`CollectionCard`、`CollectionBackBtn`、`AtelierFavoritesList`、`AtelierAddShelfBtn`、`AtelierNewShelfInput`、`AtelierNewShelfSave`、`AtelierExploreList`、`AtelierExploreSort`、`ArtistCard`；动态 `AtelierTile`、`AtelierTileHeart`、`AtelierHeroOpen`、`AtelierHeroFav`、`AtelierHeroCut_i`、`ThemeCard_*`、`CollectionKind_*`、`ShelfFilter_*`、`TagChip_*`。
- 详情页：`AtelierLightboxClose`、`AtelierLightboxPrev`、`AtelierLightboxNext`、`AtelierLightboxCounter`、`AtelierLightboxPanel`、`AtelierLightboxInfo`、`AtelierLightboxZoom`、`AtelierLightboxFav`、`AtelierLightboxReveal`、`AtelierLightboxCopyPrompt`、`AtelierLightboxSetNovelWallpaper`、`AtelierLightboxSetDesktopWallpaper`、`AtelierLightboxStage`、`AtelierFilmstripPrev`、`AtelierFilmstripNext`、动态 `AtelierFilmstripItem_*`。
- 文库：`AtelierNovelSea`、`AtelierNovelFavorites`、`AtelierNovelSearch`、`AtelierNovelSummary`、`AtelierNovelImportTools`、`AtelierNovelLocalImport`、`AtelierNovelFolder`、`AtelierNovelRefresh`、`AtelierNovelAddress`、`AtelierNovelFetch`、`AtelierNovelProgress`、`AtelierNovelCancel`、`AtelierNovelEmptyAction`、`AtelierNovelBook`、`AtelierNovelFavoriteBook`、`AtelierNovelViewCover`、`AtelierNovelViewTable`、`AtelierNovelShelf`、`AtelierNovelRecent`、`AtelierNovelRecentOpen`、`AtelierNovelFavoriteEdit`、`AtelierNovelFavoriteSave`、`AtelierNovelFavoriteRemove`、`AtelierNovelFavoriteWall`、`AtelierNovelGroupInput`、`AtelierNovelGroupTitle`、`AtelierNovelGroupOption`、`AtelierNovelWallpaperBell`；动态 `AtelierNovelWallpaperImage`、`AtelierNovelWallpaperMenu`、`AtelierNovelWallpaperDefault`、`AtelierNovelWallpaperHistoryItem`。
- 阅读器：`AtelierNovelReader`、`AtelierNovelBookTitle`、`AtelierNovelBack`、`AtelierNovelIndex`、`AtelierNovelFocusMode`、`AtelierNovelSettings`、`AtelierNovelFontSize`、`AtelierNovelLineSpacing`、`AtelierNovelThemePaper`、`AtelierNovelThemeSage`、`AtelierNovelThemeNight`、`AtelierNovelChapters`、`AtelierNovelChapterCount`、`AtelierNovelChapterTitle`、`AtelierNovelChapterPercent`、`AtelierNovelPrevious`、`AtelierNovelNext`、`AtelierNovelReadingScroll`、`AtelierNovelReadingBody`、`AtelierNovelReaderText`、`AtelierNovelReadingStatus`、`AtelierNovelSavedProgress`、`AtelierNovelZoom`、`AtelierNovelCloseZoom`。
- 原声：`AtelierBgmView`、`AtelierBgmShelf`、`AtelierBgmAlbums`、`AtelierBgmFavorites`、`AtelierBgmComposers`、`AtelierBgmHeroPlay`、`AtelierBgmHeroLyrics`、`AtelierBgmHeroCompanion`、`AtelierBgmShuffleBtn`、`AtelierBgmSearch`、`AtelierBgmSummary`、`AtelierBgmImportBtn`、`AtelierBgmPickFolder`、`AtelierBgmEmpty`、`AtelierBgmCancel`、`AtelierBgmProgress`、`AtelierBgmPlayBtn`、`AtelierBgmPrevBtn`、`AtelierBgmNextBtn`、`AtelierBgmAbBtn`、`AtelierBgmLyricsBtn`、`AtelierBgmMixerBtn`、`AtelierBgmQueueBtn`、`AtelierBgmSleepBtn`、`AtelierBgmAlbumCard`、`AtelierBgmTrackRow`、`AtelierBgmLyricsSheet`、`AtelierBgmDrawerClose`、`AtelierBgmCompanionPill`、`AtelierBgmCompExpand`；动态 `AtelierBgmDeviceCombo`。
- 番剧：`AtelierAnimeView`、`AtelierAnimeHome`、`AtelierAnimeCatalog`、`AtelierAnimeSchedule`、`AtelierAnimeFollow`、`AtelierAnimeSearch`、`AtelierAnimeSourcePill`、`AtelierAnimeEmpty`、`AtelierAnimeLoadMore`、`AtelierAnimeMoreFilters`、`AtelierAnimePosterCard`、`AtelierAnimeCardFollow`、`AtelierAnimeWideFollow`、`AtelierAnimeFollowStatusChip`、`AtelierAnimeHeroFollow`、`AtelierAnimeHeroWatch`、`AtelierAnimeUndoUnfollow`、`AtelierAnimeProgress`、`AtelierAnimePlayer`、`AtelierAnimeBack`、`AtelierAnimePlayerFollow`、`AtelierAnimeSideFollowBtn`、`AtelierAnimePlayerSourcePill`、`AtelierAnimeTabEpisodes`、`AtelierAnimeTabSources`、`AtelierAnimeEpBtn`、`AtelierAnimeNextEp`、`AtelierAnimePlayPause`、`AtelierAnimeSkipOp`、`AtelierAnimeSeekBack`、`AtelierAnimeSeekForward`、`AtelierAnimeUpscaleBtn`、`AtelierAnimeSnapshotBtn`、`AtelierAnimeDanmakuBtn`、`AtelierAnimeSpeedBtn`、`AtelierAnimeFullscreenBtn`、`AtelierAnimePingBtn`、`AtelierAnimeRetryBtn`、`AtelierAnimeSourcesDrawer`、`AtelierAnimeDrawerClose`、`AtelierAnimeRuleInput`、`AtelierAnimeRuleAdd`；动态 `AtelierAnimeFollowFilter_*`、`AtelierAnimeDay_*`、`AnimeFilter_*`、`AtelierAnimeSourceLine`。

### 0.4 回归验证命令（全部须退出码 `0`）

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -Dataset <本地测试图库目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelBooks <本地双本 EPUB 目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelStress
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -BgmOnly
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -AnimeOnly
```

## 1. V009 风格定位与实现边界

### 1.1 风格定位

- **设计名称**：**V009 · 雅集流光（Atelier Flow）**。
- **气质关键词**：温润纸感 · 极净留白 · 克制单色强调 · 柔和浮岛 · 丝滑物理弹簧微动效。
- **核心骨架**：
  - 左侧 `82px` 留白列内约 `70px` 宽的圆角浮岛导轨（图标在上、汉字在下；顶部「映」字徽标，底部换展 / 空间 / 主题三个紧凑钮，路由入口为画集 / 文库 / 番剧 / 原声）。
  - 顶部 `54px` 通栏无框页眉（单行路由槽 + 状态胶囊 + 搜索框 + 窗控按钮），与内容区共享同一底色。
  - **材质规则**：`1px` 发丝线（`Hairline`）区分层级，禁止厚重 `2px` 黑墨线与实色错位硬偏移阴影（`CelShadowBrush` 为透明）；卡片圆角以 `14px` 为主，Hero 扉页与浮岛导轨使用 `16–18px`，胶囊为 `999px`。
  - **渲染约束**：常规浏览区不做实时高斯模糊全窗背景或列表级 `DropShadowEffect`；运行时创建的复用 `SolidColorBrush` / `Geometry` / `Pen` 冻结（`.Freeze()`）；`FufuLottieView` 等原生动效资源在不可见时停止并释放，滚动与轮播定时器在切离视图时停止。
  - **图标**：沿用 `AtelierIcons` 矢量路径（`Geometry`），不以 emoji 充当功能图标。

### 1.2 已清理的 V008 遗留与防回归约束

- `AtelierWindow.xaml` 已瘦身为纯壳体（`335` 行）：四个画集路由、搜索浮层与收藏空间抽屉拆入 `Gallery/`，文库独立为 `NovelShelfView`，原声与番剧按需创建并挂入独立宿主控件。
- 主窗口移除 `AllowsTransparency` 与自绘标题栏，改用原生 `WindowChrome` + `WM_NCHITTEST` / `WM_GETMINMAXINFO`（详见技术协议 Spec A）；`AtelierLightbox` 的缩略带、信息卡与详情边框统一为发丝线与柔和圆角，不再保留 `2px` 粗框或 `5px` 尖角阴影。
- 已删除硬编码开发者图库路径、死节点 `AmbientHost`、`BuildDotBrush` 与过期的「其他馆藏（规划中）」文案；空库直接进入首次选择目录 / 空态引导。
- 文库顶栏横幅铃铛使用随底衬对比的亮色；阅读态不加载整窗模糊壁纸；散图分组搜索词经 `AtelierCatalog.Describe` 输出可读名称，不再输出空字符乱码。
- 画集占位背景使用 `PlaceholderSurfaceBrush`（不再硬编码深蓝占位底）；缩略图按 `360 / 720 / 1280` 三档解码，WIC 失败时延迟经 SkiaSharp 降级，磁盘缓存设 2 GiB 上限并在启动后台回收到约 1.6 GiB。
- 番剧前端 `renderQualityMenu()` 等动态 DOM 一律 `document.createElement` / `textContent`（禁止远程字符串拼 `innerHTML`）；代理拒绝回环与私网目标；WebView2 禁止新窗口与离开 `https://player.local` 的顶层导航。

## 2. 全站颜色 Token 契约

> 以下色值与 [AtelierStyles.xaml](src/Features/Atelier/AtelierStyles.xaml) 的默认资源字典及 [AtelierWindow.xaml.cs](src/Features/Atelier/AtelierWindow.xaml.cs) 的 `ApplyTheme` 一致。业务控件中避免新增未登记的硬编码十六进制色值。

### 2.1 主壳体与四馆双外观（Light 晴空素笺 / Dark 星夜暗房）

| 角色 | 资源键（Token） | 晴空素笺（Light，默认） | 星夜暗房（Dark） | 用途 |
| --- | --- | --- | --- | --- |
| 主画布背景 | `CanvasBg` / `CanvasDotBrush` | `#F6F4EF` | `#0F1219` | 主工作区底色（温润宣纸 / 深蓝暗房） |
| 顶栏 | `HeaderBg` / `HeaderScrolledBg` | `#F6F4EF` | `#0F1219` | `54px` 通栏无框页眉 |
| 导轨 / 卡片底 | `RailBg` / `CardBg` | `#FFFFFF` | `#161B26` | 浮岛导轨、核心卡片、抽屉主面 |
| 发丝线 / 边框 | `Hairline` / `RailBorderBrush` / `HeaderBorderBrush` / `CardGlassBorder` | `#E5E0D6` | `#283044` | 全站 `1px` 分隔与描边 |
| 窗口外沿 | `WindowRimBrush` | `#E0DAD0` | `#283044` | 窗口外框描边 |
| 次级底 / 槽底 / 键帽 | `CardSoftBg` / `PillStripBg` / `NavDockBg` / `KeycapBg` | `#EFECE4` | `#1E2534` | 路由槽底、次级按钮、快捷键徽章 |
| 路由激活底 | `NavActiveBg` | `#FFFFFF` | `#21293B` | 分段槽内当前路由胶囊 |
| 输入框底 | `InputBg` | `#FFFFFF` | `#1E2534` | 表单输入、地址栏 |
| 搜索框 / 下拉 / 抽屉 | `SearchBg` / `DropdownBg` / `DrawerBg` | `#FFFFFF` | `#161B26` | 搜索胶囊、下拉菜单、侧滑抽屉 |
| 主文字 | `InkPrimary` | `#1C1917` | `#F1EFEA` | 标题、正文主层级 |
| 次文字 | `InkSecondary` | `#524B43` | `#B8B5AE` | 副标题、简介、次级按钮文字 |
| 弱文字 | `InkMuted` | `#8A8177` | `#8A90A0` | 元信息、时间戳、占位提示 |
| 悬停覆盖层 | `HoverSurface` | `#0D1C1917` | `#18FFFFFF` | 轻量 Hover 底色 |
| 主品牌蓝 | `BrandBlue` / `BrandSky` | `#2F5CE0` | `#6B9BFF` | 主 CTA、激活指示、焦点环 |
| 品牌浅底 | `BrandTint` | `#EBF0FC` | `#1B2A4A` | 激活导轨底、选中标签 |
| 品牌反色字 | `BrandInk` | `#FFFFFF` | `#0B1221` | `BrandBlue` 按钮文字 |
| 樱绯强调 | `SakuraPink` | `#D1496B` | `#EB6B8B` | 收藏红心、追番标识、计数高亮 |
| 樱绯浅底 | `SakuraSoft` | `#FBEBF0` | `#381D2B` | 已收藏 / 已追番按钮底 |
| 状态胶囊底 / 字 | `CelYellow` / `CelYellowInk` | `#EFECE4` / `#524B43` | `#1E2534` / `#B8B5AE` | 顶栏馆藏状态与信息徽章 |
| 灵动胶囊底 / 边框 / 进度 | `IslandBg` / `IslandBorder` / `IslandBarFill` | `#E81C1917` / `#30FFFFFF` / `#6B9BFF` | `#F01B2130` / `#2EFFFFFF` / `#6B9BFF` | 非阻塞进度与全局 Toast |
| 兼容键 | `CelBorderBrush` / `CelShadowBrush` | `#E5E0D6` / `#00000000` | `#283044` / `#00000000` | 迁移期映射至 V009 语义，禁止新增引用 |

### 2.2 语义状态与交互 Token

| 角色 | 资源键（Token） | 晴空素笺（Light） | 星夜暗房（Dark） | 用途 |
| --- | --- | --- | --- | --- |
| 成功态 | `SuccessBrush` | `#1F8A5B` | `#4ADE80` | 导入成功、源站低延迟、校验通过 |
| 警告态 | `WarningBrush` | `#C97A16` | `#FBBF24` | 缓存将满、部分源超时、损坏配置提示 |
| 危险 / 错误态 | `DangerBrush` | `#D13B4B` | `#F87171` | 删除确认、网络失败、破坏操作提示 |
| 焦点环 | `FocusRingBrush` | `#2F5CE0` | `#6B9BFF` | `AtelierFocusVisual` 键盘焦点外环 |
| 模态遮罩 | `ScrimBackdropBrush` | `#66141926` | `#99080B12` | 弹窗、抽屉、灯箱放大层背景压暗 |
| 图像占位底 | `PlaceholderSurfaceBrush` | `#E9E5DC` | `#1C2333` | 未解码完成时的底衬 |

> 可选强调色预设（绯樱 / 松青 / 琥珀 / 暮紫）属于 PRD 规划，当前未提供设置入口。

### 2.3 阅读器三套独立纸感外观（不随全局艺术室主题强制变化）

精确色表锁定自 [NovelReaderView.xaml.cs](src/Features/Novels/NovelReaderView.xaml.cs) 的 `ApplyReaderTheme`：

| 资源键 | 素笺 `paper`（默认） | 松烟 `sage` | 星夜 `night` | 用途 |
| --- | --- | --- | --- | --- |
| `RdOuterBg` | `#EFECE4` | `#DCE5DC` | `#10141E` | 阅读器外围背景 |
| `RdChromeBg` | `#F5F2EA` | `#E4ECE4` | `#151B28` | 工具栏、目录侧栏、底栏 |
| `PaperBg` | `#FAF7F0` | `#ECF2EC` | `#1A2130` | 正文纸页底色 |
| `PaperInk` | `#26211C` | `#1E2B23` | `#DDD8CE` | 正文文字 |
| `PaperMuted` | `#857A6D` | `#677A6D` | `#838B9B` | 页眉页脚、次要提示 |
| `PaperRule` / `PaperBorder` | `#E2DBD0` | `#CBD7CC` | `#273044` | 纸页边框与分隔线 |
| `RdAccent` | `#2F5CE0` | `#2D6F57` | `#7AA7FF` | 当前章标识、链接、进度条 |
| `RdAccentSoft` | `#E7EDFB` | `#D5E5DC` | `#222F48` | 目录选中底 |
| `PaperSoftBg` | `#EBE6DC` | `#D8E3D9` | `#1E2638` | 滑块轨道、控件底 |
| `PaperScrollThumb` | `#336B5E42` | `#3A3D5948` | `#50838B9B` | 极细滚动条滑块 |

## 3. 字体、圆角、层级、焦点与动效约束

### 3.1 字体族与字号阶梯

- **展示 / 标题 / 书名**：`pack://application:,,,/Assets/Fonts/#Noto Serif SC`（Hero 标题、章节标题、书名、分区主标题）。
- **界面正文**：`Microsoft YaHei UI, Segoe UI`。
- **编号 / 规格 / 快捷键**：`Consolas`。

| 层级 | 字号 / 行高 | 字重 | 适用场景 |
| --- | --- | --- | --- |
| `display` | `27–32px / 1.18` | 700 | Hero 主标题（Noto Serif SC） |
| `h1` | `20–24px / 1.25` | 600–700 | 路由页主标题、阅读器章标题 |
| `h2` | `16–18px / 1.3` | 600–700 | 分区标题（视觉艺术墙 / 最近阅读 / 今日新番） |
| `h3` | `13.5–15px / 1.35` | 600 | 卡片标题、书名、专辑名 |
| `body` | `12.5–13.5px / 1.6` | 400 | 正文、简介、表单、设置项说明 |
| `caption` | `10.5–11.5px / 1.4` | 500–600 | 徽章、参数键名、注释 |
| `mono` | `9.5–12px` | 600–700 | 快捷键徽章、延迟 `ms`、时长 `mm:ss` |

### 3.2 圆角与间距阶梯

- **基础网格**：`4px` / `8px` 基准；主工作区内边距约 `16px 22px`；卡片间距 `14px`。
- **桌面壳体**：左侧导轨列宽 `82px`（浮岛外沿圆角 `16px`），顶部无框页眉高 `54px`。
- **统一圆角**：
  - `6–10px`：键帽、行内小按钮、缩略角标；
  - `12–15px`：卡片内嵌图片、抽屉内选项卡、菜单项、核心卡片与信息卡（主卡片以 `14px` 为主）；
  - `16–18px`：Hero 扉页、左侧浮岛、胶囊路由槽外框；
  - `999px`：搜索框、状态药丸、红心圆钮、灵动胶囊。

### 3.3 统一 Esc 关闭栈（窗口级 `PreviewKeyDown` → `HandleGlobalEscape`）

按从顶到底的实际派发顺序，每次 `Esc` 只处理最顶层一项并归还焦点：

1. 画集详情页 / 阅读器内的放大与变换态（`ExitZoomIfActive` / `CloseZoomIfOpen`）；
2. 快捷键速查浮层（`ShortcutSheet`）；
3. 文库珍藏分组编辑器；
4. 原声模态遮罩（如定时休眠 / 混音浮层内层）；
5. 画集搜索下拉浮层；
6. 画集空间与图源抽屉；
7. 番剧规则源抽屉 / 原声子抽屉；
8. 文库链接导入栏；
9. 画集详情页本体（关闭并回到来源页原位置）；
10. 阅读器 / 放映室路由内 Esc 处理（目录、设置、编辑等）；
11. 原声剩余弹层 / 歌词抽屉；
12. 聚焦搜索框中的输入词（画集 / 文库 / 原声 / 番剧分别清空并移出焦点）。

### 3.4 键盘焦点环与可访问性

- 交互控件通过 `AtelierFocusVisual`（`2px` `FocusRingBrush` 圆角外环）或模板内 `IsKeyboardFocused` 触发器提供清晰键盘焦点反馈。
- 仅含图标的按钮提供 `ToolTip` 与 `AutomationProperties.Name`；截断文本尽量设置 `ToolTip` 展示全文；稳定保留 0.3 节列出的 AutomationId。
- 全局快捷键：`F1` / `?` 速查、`Ctrl+K` 当前馆搜索、`Ctrl+O` 空间 / 图源 / 规则源抽屉、`Alt+←/→` 与鼠标侧键历史导航、`Home/End` 滚动到顶 / 底、`Esc` 逐层关闭；画集详情与播放器另有各自快捷键。

### 3.5 动效与资源生命周期

- **微交互时长**：常见 `120–240ms`（`CubicEase EaseOut` 或 `FufuMotion` 物理弹簧）；抽屉与浮层进退场约 `200–240ms`。
- **Fufu 动效**：`FufuMotion` 物理弹簧、`FufuParticleLayer` 非阻塞 `DrawingVisual` 粒子层、`FufuLottieView`（SkiaSharp Skottie）标准 Lottie；不可见时停止播放并在卸载时释放原生动画对象。
- **禁用项**：滚动列表不使用 `DropShadowEffect`；主画布不使用实时 `BlurEffect` 全窗模糊；不在 UI 线程同步解码原图或全量扫描大目录；`DispatcherTimer` 在视图不可见 / 卸载时停止；运行时创建的复用笔刷与几何冻结。

## 4. 七类核心组件规范（按已落地实现）

| 类别 | V009 统一规范 | 关键交互与边界保障 |
| --- | --- | --- |
| **1. 导航与窗口壳体** | 左侧 `82px` 浮岛导轨 + `54px` 通栏页眉；原生 `WindowChrome`、`PerMonitorV2` 清单、Win11 Snap Layouts（`HTMAXBUTTON`）、最大化防遮任务栏与多屏安全位置记忆 | 恢复 Snap Layouts、DWM 圆角与暗色标题栏；`Alt+←/→`、鼠标侧键与 50 条有界历史栈；Mica 服务能力存在但当前 `useMica:false`，尚无设置开关 |
| **2. 空态设计** | 单一居中圆角引导卡（`1px Hairline` + 矢量图标 + 文案 + 唯一主 CTA） | 覆盖空画库、空收藏 / 展架、空书架、空搜索、空原声、番剧无缓存 / 空结果；画集搜索无结果提供热门主题与标签入口 |
| **3. 加载 / 进度态** | 顶部居中非阻塞胶囊（`IslandBg`）或馆内进度条；画集扫描显示 `已扫描 X / Y`，文库 / 原声 / 番剧扫描与加载支持取消或状态胶囊 | 取消操作不发布半成品；番剧加载覆盖层、进度胶囊与错误重试面板互斥；扫描完成隐藏加载态 |
| **4. 列表 / 网格与选中** | 列表统一回收虚拟化（`VirtualizationMode="Recycling"` / `VirtualizingWrapPanel`）；画集 56 幅一批增量追加（`ObservableCollection`，不重置整表）；缩略图三档与 LRU | 选中态用 `BrandBlue` 细边框、`BrandTint` 底色或 `active` Tag 标识；`SmoothScroll` 平滑滚轮；`Home/End` 定位顶底；未实现多选批量条与密度滑块 |
| **5. 核心鉴赏 / 阅读 / 播放** | 画集详情：光标居中缩放与真 1:1、旋转 / 镜像 / 幻灯片；文库：原生流式 EPUB 阅读 + 三套纸感外观；原声：NAudio 单混音图 + Gapless + 10 段 EQ + SMTC；番剧：WebView2 外置播放器 + 安全流式代理 + 真弹弹play + 多源切换 | 路由切换不泄漏后台音轨（起播番剧暂停原声，切离番剧暂停视频并保存进度）；打开浮层时挂起 WebView2 画面；进度、偏好与断点持久化并在重启恢复 |
| **6. 抽屉 / 弹层 / 提示** | 窗口级 `ToastHost`（`Info/Success/Warning/Error`，带动作 Toast 默认 `4.8s`）；统一遮罩与 `Esc` 关闭栈；抽屉从右侧滑出并归还焦点 | 画集详情嵌入内容区而非整窗遮罩；Toast 可带撤销动作（如取消追番）；详情缩略带 / 信息卡自适应单张或窄窗布局 |
| **7. 右键菜单 / 拖拽 / 表单** | 画片、详情页、番剧源等提供一致风格 `ContextMenu`；主窗口 `AllowDrop` 接收拖入文件夹，画片支持 `FileDrop` 拖出到外部应用；表单控件带聚焦环与输入校验 | 画集拖入文件夹即切换图源；`Shelf` 新建输入回车 / 取消；按钮状态与禁用态清晰；防抖搜索 `120–320ms` 与滑块写盘按需防抖 |

> 规划中但尚未落地的体验（设置中心与强调色预设、跨馆命令面板、首次运行引导、`foliate-js` 排版与批注 / 书签 / TTS、自定义歌单 / 桌面歌词 / LRCLIB、番剧详情页 / `libmpv` / Bangumi OAuth2、重复图查重与多选批量）见 [V009-PRD.md](docs/V009-PRD.md)；状态总览见 [V009-ARCHITECTURE.md](docs/V009-ARCHITECTURE.md)。
