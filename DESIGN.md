# 映集 · 设计契约（V009 · 雅集流光 / Atelier Flow）

> 本文件锁定当前分支的设计契约：**V009 · 雅集流光（Atelier Flow）**。
> 正式产品需求文档：[V009-PRD.md](docs/V009-PRD.md) · 架构拆分与分期执行手册：[V009-ARCHITECTURE.md](docs/V009-ARCHITECTURE.md) · 关键子系统技术协议：[V009-TECH-SPECS.md](docs/V009-TECH-SPECS.md)。
> 当前设计图档基线：[V009-atelier-flow](design/versions/V009-atelier-flow/README.md) · 实机证据：[R001](verify/evidence/V009-atelier-flow/R001/README.md)。

> **版本演进说明**：自提交 `19fb4a9` 起，线上源码已切换为 **V009 · 雅集流光**（温润宣纸 / 星夜暗房双外观、左侧 `82px` 浮岛导轨、`54px` 通栏无框页眉、`1px` 发丝线、`12–18px` 柔和圆角、零硬偏移黑阴影）。本文件正式废止旧版 V008 赛璐璐硬边契约，并将仍散落在源码中的 V008 残留纳入强制清旧清单（见第 1.2 节）。

## 0. 业务不可破坏基线（最高优先级）

### 0.1 数据契约与只读边界

- 个人配置仍由 [AtelierStore.cs](src/Features/Atelier/AtelierStore.cs) 读写 `%LOCALAPPDATA%\PrismShelf\atelier.json`，`PRISMSHELF_DATA` 隔离规则不变；写入保持「同目录临时文件 → 原子替换」，失败时保留会话内状态并回执。
- 既有字段结构与向后兼容不变：`Directory`、`IncludeAllRatings`、`LightTheme`、`CelWallMode`、`NovelDirectory`、`NovelWallpaperPath`、`NovelWallpaperHistory`、`NovelChapters`、`NovelPositions`、`NovelFavorites`、`NovelLastRead`、`NovelSettings`、`Seeded`、`Favorites`、`Shelves`、`Audio`（`Directory`、`Volume`、`Muted`、`PlayMode`、`FavoritePaths`、`LastTrackPath`、`AmbientChannels`）、`Anime`（`Sources`、`FollowedSubjects`、`WatchHistory`、`DanmakuEnabled`、`PlaybackSpeed`、`SkipIntroSeconds`、`PreferredSourceId`）与 `NovelReaderSettings.NightMode` / `PaperTheme`。
- **V009 安全与存储演进规则（向后兼容）**：
  - `atelier.json` 仅追加可选字段（如 `SchemaVersion`、窗口 placement、`LastPositionSeconds`、`ShelfDefs`、多展架归属兼容字段等）；旧配置缺失新字段时按默认值初始化，**严禁删除或重命名既有字段**。
  - 写盘须加进程内互斥锁，覆盖前轮转 `atelier.json.bak`；读取遇 `JsonException` 时**禁止静默返回空状态覆写用户数据**，须将损坏文件隔离重命名为 `atelier.corrupt.<timestamp>.json` 并弹出错误回执。
  - 新增统一本地索引库 `prism.db`（SQLite，位于 `%LOCALAPPDATA%\PrismShelf` 或 `PRISMSHELF_DATA`）仅作派生元数据缓存、全文检索索引与 V009 新增扩展数据（本地标签/星评、阅读批注/书签/笔记、自定义歌单、缓存配额记账），删库可无损重建。
- **只读边界**：本地画集目录、`manifest.jsonl`、自选轻小说目录与本地原声目录全程只读，绝不写回原目录。托管 EPUB 仍在 `novels/epub`，按 SHA-256 去重，失败或取消不发布半成品。WebView2 运行数据与所有缓存目录均受 `PRISMSHELF_DATA` 隔离。

### 0.2 四馆路由与 V009 业务入口

- **画集艺术室（4 路由 + 详情）**：
  - 展厅（Hero 设定扉页 + 策展主题带 + 交错画框 / 斜切透卡 / V009 扩展等高流与瀑布流 + 随机换展）；
  - 典藏目录（类型筛选 + 三图拼贴目录卡 + 系列详情钻取）；
  - 我的收藏（实时计数 + 全部珍藏 / 本命精选 / 壁纸候选 / 构图灵感 + V009 自定义展架 CRUD）；
  - 灵感探索（画师索引 + 精选 6 枚 / 展开全部双层视觉标签 + 重置筛选 + V009 多维排序筛选）；
  - 嵌入式壁纸详情页（`AtelierLightbox`）：顶栏与左侧浮岛导轨常驻，绝不改成遮盖整窗的黑幕弹窗；保留 `←/→` 翻图、`Z` 原像素缩放拖拽、`I` 切换信息卡、`F` 收藏、收录评分、标签跳转探索、展架切换、定位文件、设为文库壁纸（V009 追加：光标居中滚轮无级缩放、设为 Windows 桌面壁纸、真 1:1、旋转/镜像、幻灯片放映）、底部最多 5 张 / 组「同组画作」缩略带；单张作品自动隐藏翻页与缩略带；返回恢复原滚动位置。
- **轻小说文库（2 路由 + 阅读器）**：
  - 书海（`116px` 窗景档案壁纸横幅 + 最多 12 本手风琴「最近阅读」+ 封面精装墙 / 书脊目录表双视图 + 书名 / 作者实时搜索 + 导入书籍 + 壁纸铃铛 + V009 排序/状态筛选/拖拽导入）；
  - 珍藏（自定义分组筛选胶囊 + 分组大封面墙，留空归「未分组」且排末尾）；
  - 内置阅读器（`NovelReaderView` / V009 演进 `foliate-js` 宿主）：与书架平滑衔接，支持目录 / 书签 / 笔记、左右键与翻页热区切章、专注模式、字号 / 相对倍率行距 / 字族 / 页宽、独立于艺术室的三套表里统一纸感外观（`paper` 素笺 / `sage` 松烟 / `night` 星夜）、插画放大灯箱、进度自动保存回执（V009 追加：`<ruby>` 注音、双栏跨页 / 竖排、划词批注、书内全文检索、TTS 听书）。
- **原声唱片馆（4 路由 + 歌词 / 伴读）**：
  - 唱片架（40/60 实体 CD 侧标 Obi + 旋转唱片盘扉页 + 伴读情绪磁带条 + 唱片墙 + 曲目清单与氛围白噪音快捷卡）；
  - 专辑库（全部唱片与情绪筛选）；
  - 珍藏歌单（红心曲目清单 + 全部播放，V009 扩展自定义歌单 CRUD）；
  - 作曲家（作曲家索引卡 + 试听代表作）；
  - 底部 `68px` 播控条、三语同步歌词与小册子抽屉、6 路氛围混音器、真实播放队列、A-B 区间循环、定时休眠平滑淡出、以及画集 / 文库路由下的**跨馆伴读灵动胶囊**（`BgmCompanionPill`，番剧馆内自动隐藏）。
- **在线番剧放映馆（4 路由 + 详情页 + 放映室）**：
  - 推荐（留白 Hero + 周一~周日今日新番放送条 + 自适应热门海报墙）；
  - 全部番剧（顶部多行横向筛选 + 服务端分页无限滚动 + 防抖搜索）；
  - 放送表（每周新番切换，支持 JST 深夜档映射）；
  - 追番（持久化追番墙：全部 / 在看 / 想看 / 已看完、进度条续播与取消追番撤销）；
  - **V009 新增**：番剧详情页（卡片主点击进入，展示完整简介、评分分布、Staff/CV、关联续作与完整分集；悬停快捷播放直达续播）；
  - 嵌入式在线放映室（WebView2 + `hls.js`，中期直链内核演进至 `libmpv`）：多源并发竞速解析、同进度无缝切源、延迟测速、跳过 OP、倍速、真弹弹play 弹幕、高清截图、影院全屏，起播自动暂停后台原声。
- **全局与 V009 新增入口**：
  - `Ctrl+K` 升级为**跨馆命令面板**（检索画集 / 文库 / 原声 / 番剧 + `>` 命令），`Ctrl+F` 保留为当前页筛选；
  - `Ctrl+O` 空间与图源抽屉；
  - `?` / `F1` 快捷键速查浮层；
  - 左侧浮岛导轨底部新增独立**「设置中心」**路由（齿轮入口）。

### 0.3 必须保留的既有 AutomationId（零删改红线）

以下 ID 为既有桌面回归脚本（`verify-atelier.ps1`）与无障碍契约依赖，任何重构均不得删除或重命名：

`AtelierWindow`、`AtelierThemeToggle`、`RailGalleryBtn`、`RailAnimeBtn`、`RailNovelBtn`、`RouteExhibition`、`RouteCollections`、`RouteFavorites`、`RouteExplore`、`HeaderStatusBtn`、`AtelierSearchBox`、`AtelierSearchResults`、`AtelierExhibitionList`、`WallModeBento`、`WallModeCel`、`AtelierTile`、`AtelierHeroOpen`、`CollectionCard`、`CollectionBackBtn`、`ArtistCard`、`AtelierLightboxClose`、`AtelierLightboxPrev`、`AtelierLightboxNext`、`AtelierLightboxCounter`、`AtelierLightboxInfo`、`AtelierLightboxReveal`、`AtelierFilmstripPrev`、`AtelierFilmstripNext`、`AtelierDrawerClose`、`AtelierPickFolder`、`AtelierNovelSea`、`AtelierNovelFavorites`、`AtelierNovelSearch`、`AtelierNovelSummary`、`AtelierNovelImportTools`、`AtelierNovelAddress`、`AtelierNovelFetch`、`AtelierNovelProgress`、`AtelierNovelBook`、`AtelierNovelRecentOpen`、`AtelierNovelFavoriteEdit`、`AtelierNovelFavoriteBook`、`AtelierNovelGroupInput`、`AtelierNovelGroupTitle`、`AtelierNovelFavoriteSave`、`AtelierNovelFavoriteRemove`、`AtelierNovelBack`、`AtelierNovelFocusMode`、`AtelierNovelSettings`、`AtelierNovelFontSize`、`AtelierNovelChapters`、`AtelierNovelChapterCount`、`AtelierNovelIndex`、`AtelierNovelPrevious`、`AtelierNovelNext`、`AtelierNovelReadingScroll`、`AtelierNovelReadingBody`、`AtelierNovelReaderText`、`AtelierNovelSavedProgress`、`AtelierNovelZoom`、`AtelierNovelCloseZoom`，以及 `ShelfFilter_*`、`CollectionKind_*`、`ThemeCard_*`、`TagChip_*`、`AtelierFilmstripItem_*`、`AtelierHeroFav`、`AtelierHeroPrev`、`AtelierHeroNext`、`AtelierLightboxZoom`、`AtelierLightboxFav`、`AtelierLightboxSetNovelWallpaper`、`AtelierNovelWallpaperBell`、`AtelierNovelLocalImport`、`AtelierNovelFolder`、`AtelierNovelRefresh`、`AtelierNovelCancel`、`AtelierNovelEmptyAction`、`AtelierNovelRecent`、`AtelierNovelRecentItem`、`AtelierNovelShelf`、`AtelierNovelFavoriteWall`、`AtelierNovelGroupOption`、`AtelierSearchDropdown`、`AtelierDrawer`、`AtelierDrawerPick`、`AtelierDrawerRescan`、`AtelierRatingSafe`、`AtelierRatingAll`、`AtelierEmpty`、`AtelierShuffleBtn`、`AtelierShuffleRail`、`AtelierDrawerButton`，原声模块 `RailAudioBtn`、`AtelierBgmView`、`AtelierBgmShelf`、`AtelierBgmAlbums`、`AtelierBgmFavorites`、`AtelierBgmComposers`、`AtelierBgmSummary`、`AtelierBgmSearch`、`AtelierBgmImportBtn`、`AtelierBgmEmpty`、`AtelierBgmPickFolder`、`AtelierBgmProgress`、`AtelierBgmCancel`、`AtelierBgmHeroPlay`、`AtelierBgmHeroCompanion`、`AtelierBgmHeroLyrics`、`AtelierBgmAlbumCard`、`AtelierBgmTrackRow`、`AtelierBgmPlayBtn`、`AtelierBgmPrevBtn`、`AtelierBgmNextBtn`、`AtelierBgmAbBtn`、`AtelierBgmLyricsBtn`、`AtelierBgmMixerBtn`、`AtelierBgmQueueBtn`、`AtelierBgmSleepBtn`、`AtelierBgmDrawerClose`、`AtelierBgmShuffleBtn`、`AtelierBgmCompanionPill`、`AtelierBgmCompExpand`，以及番剧模块 `AtelierAnimeView`、`AtelierAnimeHome`、`AtelierAnimeCatalog`、`AtelierAnimeSchedule`、`AtelierAnimeFollow`、`AtelierAnimeBack`、`AtelierAnimeSourcePill`、`AtelierAnimeSearch`、`AtelierAnimeHeroWatch`、`AtelierAnimeHeroFollow`、`AtelierAnimePosterCard`、`AtelierAnimeDay_*`、`AtelierAnimeSourcesDrawer`、`AtelierAnimeRuleInput`、`AtelierAnimeRuleAdd`、`AtelierAnimeDrawerClose`、`AtelierAnimeEmpty`、`AtelierAnimeProgress`、`AtelierAnimePlayer`、`AtelierAnimePlayerSourcePill`、`AtelierAnimeTabEpisodes`、`AtelierAnimeTabSources`、`AtelierAnimePingBtn`、`AtelierAnimeSourceLine`、`AtelierAnimeEpBtn`、`AtelierAnimePlayPause`、`AtelierAnimeSkipOp`、`AtelierAnimeDanmakuBtn`、`AtelierAnimeSpeedBtn`、`AtelierAnimeNextEp`。

#### V009 规划新增 AutomationId

| 模块 | 新增 AutomationId |
| --- | --- |
| 平台壳体 / 全局基础设施 | `RailSettingsBtn`、`AtelierSettingsView`、`AtelierCommandPalette`、`AtelierCommandInput`、`AtelierToastHost`、`AtelierToastUndoBtn`、`AtelierShortcutSheet`、`AtelierNavBackBtn`、`AtelierNavForwardBtn`、`AtelierOnboardingOverlay` |
| 画集艺术室 | `AtelierLightboxSetDesktopWallpaper`、`GallerySortCombo`、`GalleryDensitySlider`、`GalleryLayout_*`、`GalleryMultiSelectBar`、`GalleryDuplicateView`、`ShelfCreateBtn` |
| 轻小说文库 | `NovelSortCombo`、`NovelStatusFilter_*`、`NovelReaderSearchBox`、`NovelReaderAnnotationsTab`、`NovelReaderBookmarksTab`、`NovelReaderTtsBtn`、`NovelReaderLayoutMode`、`NovelReaderFontFamily` |
| 原声唱片馆 | `BgmSeekSlider`、`BgmOutputDeviceCombo`、`BgmEqBtn`、`BgmReplayGainToggle`、`BgmDesktopLyricsBtn`、`BgmLyricsOffsetMinus`、`BgmLyricsOffsetPlus`、`BgmPlaylistCreateBtn` |
| 在线番剧馆 | `AnimeDetailView`、`AnimeDetailPlayBtn`、`AnimeDetailFollowBtn`、`AnimeDetailRelations`、`AnimeDetailStaff`、`AnimeSearchClearBtn`、`AnimeAutoNextCountdown`、`AnimePipBtn` |

### 0.4 回归验证命令（全部须退出码 0）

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

## 1. V009 风格定位与清旧红线

### 1.1 风格定位

- **设计名称**：**V009 · 雅集流光（Atelier Flow）**。
- **气质关键词**：温润纸感 · 极净留白 · 克制单色强调 · 柔和浮岛 · 丝滑物理弹簧微动效。
- **核心骨架**：
  - 左侧 **`82px`** 留白列内的 **`70px` 浮岛圆角导轨**（图标在上汉字在下，顶部黑色圆角「映」字徽标，底部换展 / 空间 / 主题 / 设置紧凑钮）。
  - 顶部 **`54px` 通栏无框页眉**（单行轻分段槽 + 馆藏状态胶囊 + 搜索框 + 窗控按钮），与内容区共享同一底色。
  - **材质规则**：`1px` 细发丝线（`Hairline`）区分层级，禁用厚重 `2px` 黑墨线与实色错位硬偏移阴影（`CelShadowBrush` 已归零为 `#00000000`）；卡片圆角统一 `14px`，Hero 扉页与浮岛导轨 `18px`，胶囊 `999px`。
  - **主特效约束**：全站常规浏览区**不使用实时高斯模糊与列表 `DropShadowEffect`**；沉浸歌词页柔焦背景一律在后台线程降采样生成冻结位图。动效沿用 `src/Features/Atelier/Motion/` 的 `FufuMotion` 物理弹簧与按需 Lottie。
  - **图标**：沿用 `AtelierIcons` 矢量路径，禁止用 emoji 充当功能图标。

### 1.2 强制清理的 V008 遗留清单（Sprint 1 · Task T1.2 逐项清零）

| 文件路径 | V008 遗留病灶 / 死代码 | V009 收口动作 |
| --- | --- | --- |
| `src/Features/Atelier/AtelierLightbox.xaml` | 底部缩略带仍使用 `2px` 粗框、`5px` 尖角硬阴影，与上半部 `14px` 细线画框/信息卡割裂 | 统一改为 `1px Hairline` + `12px/14px` 圆角，选中态使用 `2px BrandBlue` 描边，移除硬偏移阴影 |
| `src/Features/Atelier/AtelierLightbox.xaml.cs` | `Viewport.Clip` 硬编码 `4px` 圆角，裁穿外层 `14px` 边框 | 与外框圆角保持同步（内缩 `1px` 取 `13px`），并随尺寸变化冻结 `RectangleGeometry` |
| `src/Features/Atelier/AtelierWindow.xaml` | `NovelGroupOverlay` 残留 `6px` 纯蓝错位硬阴影；`NovelSpineTable` / `NovelGroupInput` 残留 `2px` 粗框 | 改为 V009 `14px` 圆角 + `1px Hairline` + 半透 `ScrimBackdropBrush` 遮罩（可点击关闭） |
| `src/Features/Atelier/AtelierWindow.xaml` | 死节点 `AmbientHost`（已长期 `Collapsed`）；`DrawerOverlay` 过期文案 `"其余馆藏（规划中）"` | 删除死 `AmbientHost` 与动画调用；更新抽屉文案为 `"其他馆藏"` 并展示真实状态 |
| `src/Features/Atelier/AtelierWindow.xaml` | 文库横幅「切换壁纸」铃铛图标写死暗色 `Stroke="#141926"`，叠在深色遮罩上几乎隐形 | 改为白色 `#FFFFFF`（或随横幅暗蒙版对比度固定为亮色令牌） |
| `src/Features/Atelier/AtelierWindow.xaml.cs` | 死方法 `BuildDotBrush`；硬编码开发者本机路径 `DefaultDataset = @"F:\DSH\workspace\datasets"` | 彻底删除 `BuildDotBrush` 与开发者路径；无参数且未配置目录时直接进入首次引导/空态 |
| `src/Features/Atelier/AtelierCards.cs` / `AtelierHero.cs` / `PieceTile.cs` | 大量未挂载的 V008 硬阴影与参数表死代码；`AtelierCards.cs` 深蓝占位底 `#162035` 在宣纸白下突兀 | 清理未挂载死分支；占位底改引用 `PlaceholderSurfaceBrush` |
| `src/Features/Atelier/AtelierWindow.NovelWallpaper.cs` | 注释宣称 V009 阅读器不铺模糊壁纸，但 `LoadNovelWallpaperAsync` 仍在阅读态加载 `2400px` 模糊底图 | 阅读态停止显示并释放壁纸大图，仅在书海顶部 `116px` 窗景横幅按需解码 |
| `src/Features/Atelier/AtelierWindow.Search.cs` | 散图分组常量 `"\u0000loose"` 直接拼入搜索结果文本导致空字符乱码 | 改走 `AtelierCatalog.Describe` 输出人类可读名称 |

## 2. V009 全站颜色 Token 契约

> 以下色值与 [AtelierStyles.xaml](src/Features/Atelier/AtelierStyles.xaml) 及 [AtelierWindow.xaml.cs](src/Features/Atelier/AtelierWindow.xaml.cs) 的 `ApplyTheme` 保持 1:1 严格一致。业务控件中**禁止新增未登记的硬编码十六进制色值**。

### 2.1 主壳体与四馆双外观（Light 晴空素笺 / Dark 星夜暗房）

| 角色 | 资源键（Token） | 晴空素笺（Light，默认） | 星夜暗房（Dark） | 用途 |
| --- | --- | --- | --- | --- |
| 主画布背景 | `CanvasBg` | `#F6F4EF` | `#0F1219` | 主工作区底色（温润宣纸 / 深蓝暗房） |
| 顶栏 / 滚动顶栏 | `HeaderBg` / `HeaderScrolledBg` | `#F6F4EF` | `#0F1219` | `54px` 通栏无框页眉 |
| 左侧导轨 / 卡片底 | `RailBg` / `CardBg` | `#FFFFFF` | `#161B26` | 浮岛导轨、核心卡片、抽屉主面 |
| 发丝线 / 边框 | `Hairline` / `RailBorderBrush` / `HeaderBorderBrush` / `CardGlassBorder` | `#E5E0D6` | `#283044` | 全站 `1px` 分隔与描边 |
| 窗口外框 | `WindowRimBrush` | `#E0DAD0` | `#283044` | 窗口 `1px` 外沿描边 |
| 次级底 / 槽底 / 键帽 | `CardSoftBg` / `PillStripBg` / `NavDockBg` / `KeycapBg` | `#EFECE4` | `#1E2534` | 路由槽底、次级按钮、快捷键徽章 |
| 路由激活底 | `NavActiveBg` | `#FFFFFF` | `#21293B` | 分段槽内当前路由胶囊 |
| 输入框底 | `InputBg` | `#FFFFFF` | `#1E2534` | 表单输入、地址栏 |
| 搜索框 / 下拉 / 抽屉 | `SearchBg` / `DropdownBg` / `DrawerBg` | `#FFFFFF` | `#161B26` | 搜索胶囊、下拉菜单、侧滑抽屉 |
| 主文字 | `InkPrimary` | `#1C1917` | `#F1EFEA` | 标题、正文主层级 |
| 次文字 | `InkSecondary` | `#524B43` | `#B8B5AE` | 副标题、简介、次级按钮文字 |
| 弱文字 | `InkMuted` | `#8A8177` | `#8A90A0` | 元信息、时间戳、占位提示 |
| 悬停覆盖层 | `HoverSurface` | `#0D1C1917` | `#18FFFFFF` | 轻量 Hover 底色 |
| 主品牌蓝 | `BrandBlue` / `BrandSky` | `#2F5CE0` | `#6B9BFF` | 主 CTA、激活导轨指示、焦点环 |
| 品牌浅底 | `BrandTint` | `#EBF0FC` | `#1B2A4A` | 激活导轨底、选中标签 |
| 品牌反色字 | `BrandInk` | `#FFFFFF` | `#0B1221` | `BrandBlue` 按钮文字 |
| 樱绯强调 | `SakuraPink` | `#D1496B` | `#EB6B8B` | 收藏红心、追番标识、计数高亮 |
| 樱绯浅底 | `SakuraSoft` | `#FBEBF0` | `#381D2B` | 已收藏/已追番按钮底 |
| 灵动胶囊底 / 边框 / 进度 | `IslandBg` / `IslandBorder` / `IslandBarFill` | `#E81C1917` / `#30FFFFFF` / `#6B9BFF` | `#F01B2130` / `#2EFFFFFF` / `#6B9BFF` | 非阻塞进度与全局 Toast |
| 遗留兼容键 | `CelBorderBrush` / `CelShadowBrush` | `#E5E0D6` / `#00000000` | `#283044` / `#00000000` | 迁移过渡期映射至 V009 语义，禁止新增引用 |

### 2.2 V009 新增语义状态与交互 Token（Sprint 1 · T1.2 补齐）

| 角色 | 资源键（Token） | 晴空素笺（Light） | 星夜暗房（Dark） | 用途 |
| --- | --- | --- | --- | --- |
| 成功态 | `SuccessBrush` | `#1F8A5B` | `#4ADE80` | 导入成功、源站低延迟、校验通过 |
| 警告态 | `WarningBrush` | `#C97A16` | `#FBBF24` | 缓存将满、部分源超时、损坏配置提示 |
| 危险 / 错误态 | `DangerBrush` | `#D13B4B` | `#F87171` | 删除确认、网络失败、撤销前破坏操作 |
| 焦点环 | `FocusRingBrush` | `BrandBlue` (`#2F5CE0`) | `BrandBlue` (`#6B9BFF`) | 全站键盘 `IsKeyboardFocused` 2px 外环 |
| 模态遮罩 | `ScrimBackdropBrush` | `#66141926` | `#99080B12` | 弹窗、抽屉、灯箱放大层背景压暗 |
| 图像占位底 | `PlaceholderSurfaceBrush` | `#E9E5DC` | `#1C2333` | 替代原刺眼 `#162035`，未解码完成时底衬 |

> 可选个性化强调色预设（V009 Sprint 3 设置中心）：仅覆盖 `BrandBlue` / `BrandSky` / `BrandTint` / `BrandInk` / `FocusRingBrush` 一组键值（预设：雅蓝默认、绯樱、松青、琥珀、暮紫），所有文字与背景仍须满足 WCAG AA ≥ 4.5:1 对比度。

### 2.3 阅读器三套独立纸感外观（不随全局艺术室主题强制变化）

以下精确色表锁定自 [NovelReaderView.xaml.cs](src/Features/Novels/NovelReaderView.xaml.cs)：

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

## 3. 字体、圆角、Z-Order、焦点与动效性能红线

### 3.1 字体族与字号阶梯（限 3 种字体族）

- **展示 / 标题 / 书名**：`pack://application:,,,/Assets/Fonts/#Noto Serif SC`（Hero 标题、章节标题、书名、分区主标题）。
- **界面正文**：`Microsoft YaHei UI, Segoe UI`。
- **编号 / 规格 / 快捷键**：`Consolas`。

| 层级 | 字号 / 行高 | 字重 | 适用场景 |
| --- | --- | --- | --- |
| `display` | `28–32px / 1.18` | 700 | Hero 主标题（Noto Serif SC） |
| `h1` | `20–24px / 1.25` | 600 | 路由页主标题、阅读器章标题、番剧详情标题 |
| `h2` | `16–18px / 1.3` | 600 | 分区标题（视觉艺术墙 / 最近阅读 / 今日新番） |
| `h3` | `13.5–15px / 1.35` | 600 | 卡片标题、书名、专辑名 |
| `body` | `12.5–13px / 1.6` | 400 | 正文、简介、表单、设置项说明 |
| `caption` | `10.5–11.5px / 1.4` | 500–600 | 徽章、参数键名、注释 |
| `mono` | `10–12px` | 600–700 | 快捷键徽章 `Ctrl K`、延迟 `ms`、时长 `mm:ss` |

### 3.2 圆角与间距阶梯

- **基础网格**：`4px` / `8px` 基准；主工作区内边距 `16px 24px 32px`；卡片间距 `14px`。
- **桌面壳体**：左侧导轨列宽 `82px`（内部浮岛宽 `70px`，圆角 `18px`），顶部无框页眉高 `54px`。
- **统一圆角**：
  - `8px`：行内小按钮、小标签、输入框、缩略角标；
  - `12px`：卡片内嵌图片、抽屉内选项卡、菜单项；
  - `14px`：核心卡片、详情画框、信息卡、模态弹窗、设置面板；
  - `18px`：Hero 扉页、左侧浮岛导轨、主 CTA 按钮；
  - `999px`：胶囊路由槽、搜索框、红心圆钮、状态药丸、伴读灵动胶囊。

### 3.3 统一 Z-Order 与全局 `Esc` 关闭栈

按从顶到底顺序，每次按 `Esc` **只关闭最顶层一项**并将焦点归还至触发控件：

1. `LightboxZoom` / `NovelImageOverlay`（原图放大灯箱）
2. `ModalDialog` / `NovelGroupOverlay` / `ShortcutCheatsheet`（模态对话框、快捷键速查）
3. `CommandPalette`（`Ctrl+K` 跨馆命令面板）
4. `DrawerOverlay` / `AnimeSourcesDrawer` / `BgmDrawer`（侧滑抽屉）
5. `InlineImportBar`（文库链接导入条等展开栏）
6. `AtelierLightbox` / `NovelReaderHost` / `AnimePlayer`（二级全幅沉浸视图，退回上级列表）
7. `ActiveSearchBox`（若当前搜索框有输入词，首次 `Esc` 清空并失焦）

### 3.4 键盘焦点环与可访问性

- 禁用全站无反馈 `FocusVisualStyle="{x:Null}"`；统一定义 `AtelierFocusVisual`（`2px` `FocusRingBrush` 圆角外环，`Margin="-2"`）或在按钮/芯片/导轨控件模板中显式提供 `IsKeyboardFocused` 触发器。
- 所有仅含图标的按钮（窗控三钮、铃铛、换展、目录、播控图标）必须设置 `ToolTip` 与 `AutomationProperties.Name`。
- 截断文本（`TextTrimming="CharacterEllipsis"`）须挂载 `ToolTip` 展示完整标题。

### 3.5 动效与渲染性能硬红线

- **微交互时长**：`120–220ms`（`CubicEase EaseOut` 或 `FufuMotion` 物理弹簧）；抽屉进退场 `200ms`。
- **禁用项**：列表项禁用 `DropShadowEffect`；主画布与滚动列表禁用实时 `BlurEffect`（沉浸背景模糊统一后台降采样至 `<= 64px` 模糊后生成冻结位图）；禁在 UI 线程同步阻塞解码原图或扫描大目录。
- **内存与计时器铁律**：所有运行时创建的复用 `SolidColorBrush`、`Pen`、`RectangleGeometry` 必须 `.Freeze()`；一切 `DispatcherTimer` 与循环动画（`AtelierHero` 切幕、黑胶旋转、`FufuLottieView`）必须在视图 `IsVisible == false` 或 `Unloaded` 时立即停止并释放原生资源。

## 4. 7 类核心组件商业化统一规范

| 类别 | V009 统一规范 | 关键交互与边界保障 |
| --- | --- | --- |
| **1. 导航与窗口壳体** | 左侧 `82px` 容器内 `70px` 浮岛导轨 + `54px` 通栏无框页眉；移除 `AllowsTransparency="True"` 改用原生 `WindowStyle="SingleBorderWindow"` + `WindowChrome` + `WM_NCHITTEST` + `PerMonitorV2` | 恢复 Win11 Snap Layouts、DWM 圆角阴影与双屏异 DPI 清晰度；阅读器内消除顶部多余 `44px` 空窗控条；支持 `Alt+←/→` 与鼠标侧键 `XButton1/2` 前进后退 |
| **2. 空态设计** | 单一居中 `14px` 圆角极净引导卡（`1px Hairline` + 矢量图标 + 简洁文案 + 唯一主 CTA），严禁左右双空框占位 | 覆盖空画库、空收藏、空展架、空搜索、空书架、无阅读记录、空原声、番剧断网（与「筛选无结果」明确区分，带重试按钮） |
| **3. 加载 / 进度态** | 顶部居中非阻塞胶囊（`IslandBg`），播放中在番剧放映室自动避让至播放器内 `#osd` 或底部安全区 | 取消操作不留半成品；冷启动与大库扫描采用流式进度回传（`已扫描 X / Y`），绝不假死白屏 |
| **4. 列表 / 网格与选中** | 统一虚拟化（`VirtualizingWrapPanel` + `VirtualizationMode="Recycling"`），严禁外包 `ScrollViewer` 破虚拟化与隐藏视图双重绑定 | 选中态以 `BrandBlue` 细边框或 `BrandTint` 底色清晰标识；支持方向键空间焦点导航与 `Home/End` 适配当前滚动容器 |
| **5. 核心鉴赏 / 阅读 / 播放** | 画集支持光标居中滚轮无级缩放与真 1:1；文库走 `foliate-js` 完整 EPUB3 排版与三色纸感统一外壳；原声走 `NAudio` 真 Gapless + SMTC；番剧走安全代理 + 真弹弹play + 详情页（中期 `libmpv`） | 所有模块切换路由均不泄漏后台音轨；破坏性操作保留 Undo；所有媒体进度自动持久化并在重启后准确恢复 |
| **6. 抽屉 / 弹层 / 提示** | 统一窗口级 `ToastHost`（`Info/Success/Warning/Error` + 可选 `4.8s` Undo）；弹窗/抽屉点击遮罩与 `Esc` 逐层关闭并归还焦点 | 放映室打开任何浮层抽屉时正确处理 WebView2 HWND 遮挡（中期切 `libmpv` 根治） |
| **7. 右键菜单 / 拖拽 / 表单** | 全站卡片与详情页提供统一原生风格 `ContextMenu`；主窗口开启 `AllowDrop="True"` 接收文件夹/EPUB/音频拖入；画片支持 `FileDrop` 拖出 | 所有输入框具备清晰聚焦环、防抖检索（`120–150ms`）与内置一键清除 `×` 按钮；滑块写盘防抖 `400ms` |
