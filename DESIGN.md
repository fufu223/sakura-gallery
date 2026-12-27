# 映集 · 设计契约（L3 · Stage B）

> 本文件锁定当前分支版本（**V008 · 赛璐璐影棚 / Cel Studio**）的设计契约。
> 设计归档：[V008-atelier-cel](design/versions/V008-atelier-cel/README.md) · 实机证据：[R001](verify/evidence/V008-atelier-cel/R001/README.md) · [R002（文库方案 B）](verify/evidence/V008-atelier-cel/R002/README.md)。

> **轻小说文库专项拍板（L3 · Stage B）**：**方案 B · 窗景档案 × 手风琴双视图架**（归档主图：[P09 r02](design/versions/V008-atelier-cel/P09-novel-shelf/r02/screen.png) · [P10 r02](design/versions/V008-atelier-cel/P10-novel-reader/r02/screen.png) · 实机证据：[R002](verify/evidence/V008-atelier-cel/R002/README.md)）。彻底拆除旧版强制深靛糊底壳体；顶栏、右轨与阅读器外框 100% 跟随画集晴空 / 星夜双外观；`116px` 窗景档案横幅承载文库壁纸；赛璐璐立体手风琴最近阅读带；出版物封装卡支持「封面精装墙 / 书脊目录表」双视图切换。

> **原声唱片馆专项拍板（Stage B）**：**方案 A · 赛璐璐唱片行**（归档主图：[P11 r01](design/versions/V008-atelier-cel/P11-bgm-shelf/r01/screen.png) · [P12 r01](design/versions/V008-atelier-cel/P12-bgm-companion/r01/screen.png)）。纯 .NET 8 / WPF 零外部依赖实现 FLAC / WAV / MP3 只读标签与同名 `.lrc` 三语歌词解析；实体 CD 侧标 Obi + 露半截旋转唱片盘扉页、伴读情绪磁带条、唱片墙、6 路本地合成氛围白噪音混音器、A-B 区间循环、定时休眠平滑淡出与底部跨馆伴读灵动胶囊。

> **在线番剧放映馆专项拍板（Stage B）**：**方案 A · 影棚画报橱窗**（归档主图：[P13 r01](design/versions/V008-atelier-cel/P13-anime-hall/r01/screen.png) · [P14 r01](design/versions/V008-atelier-cel/P14-anime-player/r01/screen.png)）。低信息密度呈现；接入 Bangumi 开放 API 目录与放送表，引入微软官方 `Microsoft.Web.WebView2` + 离线 `hls.min.js`，同时支持 **MacCMS v10 JSON** 与 **Kazumi 开源规则 JSON** 多源并发解析、同进度无缝切源、测速与轻量弹幕开关。

## 0. 业务不可破坏基线（最高优先级）

### 0.1 数据契约与只读边界

- 个人数据仍由 [AtelierStore.cs](src/Features/Atelier/AtelierStore.cs) 读写 `%LOCALAPPDATA%\PrismShelf\atelier.json`，`PRISMSHELF_DATA` 隔离规则不变；写入仍是「同目录临时文件 → 原子替换」，失败时保留会话内状态并回执。
- 既有字段结构、读写兼容不变：`Directory`、`IncludeAllRatings`、`LightTheme`、`CelWallMode`、`NovelDirectory`、`NovelWallpaperPath`、`NovelWallpaperHistory`、`NovelChapters`、`NovelPositions`、`NovelFavorites`、`NovelLastRead`、`NovelSettings`、`Seeded`、`Favorites`、`Shelves`。旧版章号 / 滚动比例记录继续可读。
- 阅读器独立外观为**向后兼容的追加字段**：`NovelReaderSettings.NightMode`（默认 `false` = 晴空纸页）。旧 `atelier.json` 缺少该字段时按晴空纸页读取；其余字段、原子写入与隔离不变。
- 原声唱片馆偏好为**向后兼容的追加字段**：`Audio`（`Directory`、`Volume`、`Muted`、`PlayMode`、`FavoritePaths`、`LastTrackPath`、`AmbientChannels`）。旧 `atelier.json` 缺少时按默认值初始化；本地原声目录全程只读，绝不改写原文件。
- 在线番剧馆偏好为**向后兼容的追加字段**：`Anime`（`Sources`、`FollowedSubjects`、`WatchHistory`、`DanmakuEnabled`、`PlaybackSpeed`、`SkipIntroSeconds`、`PreferredSourceId`）。缓存与 WebView2 运行数据均隔离在 `PRISMSHELF_DATA` 下。
- 本地画集目录、`manifest.jsonl`、自选轻小说目录全程只读，绝不写回原目录。托管 EPUB 仍在 `novels/epub`，按 SHA-256 去重，失败或取消不发布半成品。

### 0.2 路由与业务入口（全部保留）

- 画集四路由：**展厅**（Hero 多图直选 + 策展主题带 + 交错画框墙 / 斜切透卡墙 + 随机换展）/ **典藏目录**（类型筛选 + 三图拼贴目录卡 + 画集详情钻取）/ **我的收藏**（实时计数 + 全部珍藏 / 本命精选 / 壁纸候选 / 构图灵感）/ **灵感探索**（画师索引 + 精选 6 枚 / 展开全部双层视觉标签 + 重置筛选）。
- 文库双路由：**书海**（`112px` 窗景档案壁纸横幅 + 最多 12 本赛璐璐立体手风琴「最近阅读」+ 封面精装墙 / 书脊目录表双视图 + 书名 / 作者实时搜索 + 导入书籍 + 壁纸铃铛）/ **珍藏**（自定义分组筛选胶囊 + 分组大封面墙，留空归「未分组」且排末尾）。
- 嵌入式壁纸详情页（`AtelierLightbox`）：顶栏与右侧竖排索引栏常驻，绝不改成遮盖整窗的黑幕弹窗；保留 `←/→` 翻图、`Z` 原像素缩放拖拽、`I` 切换信息卡、`F` 收藏、收录评分、标签跳转探索、展架切换、定位文件、设为文库壁纸、底部最多 5 张 / 组「同组画作」缩略带；单张作品自动隐藏翻页与缩略带；返回恢复原滚动位置。
- 阅读器（`NovelReaderView`）：与书架共用同一文库壁纸并平滑压暗（`NovelReadingScrim`，零白闪）；虚拟化流式解析、目录、左右键切章、专注模式、字号 / 行距调节、**独立于艺术室的晴空纸页 / 星夜深读双外观**、插画放大灯箱、进度自动保存回执。
- 原声唱片馆四路由：**唱片架**（40/60 实体 CD 侧标 Obi + 旋转黑胶盘扉页 + 伴读情绪磁带条 + 左 3 列唱片墙 / 右曲目清单与氛围白噪音快捷卡）/ **专辑库**（全部唱片与情绪筛选）/ **珍藏歌单**（红心曲目清单 + 全部播放）/ **作曲家**（作曲家索引卡 + 试听代表作），并配备底部 `68px` 播控条、三语歌词与小册子抽屉、6 路氛围混音器、播放队列、A-B 区间循环、定时休眠平滑淡出及画集/文库路由下的**跨馆伴读灵动胶囊**。
- 在线番剧馆四路由：**推荐**（低密度留白 Hero + 周一~周日今日新番放送条 + 5 列极净海报墙）/ **全部番剧**（左侧类型 / 年份 / 状态筛选栏 + 4 列海报墙）/ **放送表**（每周新番切换）/ **追番**（持久化追番墙）；内嵌 **WebView2 + 离线 `hls.js` 多源放映室**（MacCMS JSON + Kazumi 规则 JSON 并发解析、同进度切源、延迟测速、跳过 OP、倍速、轻量弹幕），起播时自动暂停后台原声。
- 全局：`Ctrl+K` 跨馆搜索面板、`Ctrl+O` 空间与图源抽屉（含画集、文库、原声与在线番剧规则源入口）、顶栏筛选状态胶囊（显示筛选词并可一键清除）、晴空 / 星夜双外观持久化。
- 版本模型：每个分支只维护一个当前版本，本分支不再包含旧版兼容入口。

### 0.3 必须保留的 AutomationId

`AtelierWindow`、`AtelierThemeToggle`、`RailGalleryBtn`、`RailAnimeBtn`、`RailNovelBtn`、`RouteExhibition`、`RouteCollections`、`RouteFavorites`、`RouteExplore`、`HeaderStatusBtn`、`AtelierSearchBox`、`AtelierSearchResults`、`AtelierExhibitionList`、`WallModeBento`、`WallModeCel`、`AtelierTile`、`AtelierHeroOpen`、`CollectionCard`、`CollectionBackBtn`、`ArtistCard`、`AtelierLightboxClose`、`AtelierLightboxPrev`、`AtelierLightboxNext`、`AtelierLightboxCounter`、`AtelierLightboxInfo`、`AtelierLightboxReveal`、`AtelierFilmstripPrev`、`AtelierFilmstripNext`、`AtelierDrawerClose`、`AtelierPickFolder`、`AtelierNovelSea`、`AtelierNovelFavorites`、`AtelierNovelSearch`、`AtelierNovelSummary`、`AtelierNovelImportTools`、`AtelierNovelAddress`、`AtelierNovelFetch`、`AtelierNovelProgress`、`AtelierNovelBook`、`AtelierNovelRecentOpen`、`AtelierNovelFavoriteEdit`、`AtelierNovelFavoriteBook`、`AtelierNovelGroupInput`、`AtelierNovelGroupTitle`、`AtelierNovelFavoriteSave`、`AtelierNovelFavoriteRemove`、`AtelierNovelBack`、`AtelierNovelFocusMode`、`AtelierNovelSettings`、`AtelierNovelFontSize`、`AtelierNovelChapters`、`AtelierNovelChapterCount`、`AtelierNovelIndex`、`AtelierNovelPrevious`、`AtelierNovelNext`、`AtelierNovelReadingScroll`、`AtelierNovelReadingBody`、`AtelierNovelReaderText`、`AtelierNovelSavedProgress`、`AtelierNovelZoom`、`AtelierNovelCloseZoom`，以及 `ShelfFilter_*`、`CollectionKind_*`、`ThemeCard_*`、`TagChip_*`、`AtelierFilmstripItem_*`、`AtelierHeroFav`、`AtelierHeroPrev`、`AtelierHeroNext`、`AtelierLightboxZoom`、`AtelierLightboxFav`、`AtelierLightboxSetNovelWallpaper`、`AtelierNovelWallpaperBell`、`AtelierNovelLocalImport`、`AtelierNovelFolder`、`AtelierNovelRefresh`、`AtelierNovelCancel`、`AtelierNovelEmptyAction`、`AtelierNovelRecent`、`AtelierNovelRecentItem`、`AtelierNovelShelf`、`AtelierNovelFavoriteWall`、`AtelierNovelGroupOption`、`AtelierSearchDropdown`、`AtelierDrawer`、`AtelierDrawerPick`、`AtelierDrawerRescan`、`AtelierRatingSafe`、`AtelierRatingAll`、`AtelierEmpty`、`AtelierShuffleBtn`、`AtelierShuffleRail`、`AtelierDrawerButton`，以及原声模块新增 `RailAudioBtn`、`AtelierBgmView`、`AtelierBgmShelf`、`AtelierBgmAlbums`、`AtelierBgmFavorites`、`AtelierBgmComposers`、`AtelierBgmSummary`、`AtelierBgmSearch`、`AtelierBgmImportBtn`、`AtelierBgmEmpty`、`AtelierBgmPickFolder`、`AtelierBgmProgress`、`AtelierBgmCancel`、`AtelierBgmHeroPlay`、`AtelierBgmHeroCompanion`、`AtelierBgmHeroLyrics`、`AtelierBgmAlbumCard`、`AtelierBgmTrackRow`、`AtelierBgmPlayBtn`、`AtelierBgmPrevBtn`、`AtelierBgmNextBtn`、`AtelierBgmAbBtn`、`AtelierBgmLyricsBtn`、`AtelierBgmMixerBtn`、`AtelierBgmQueueBtn`、`AtelierBgmSleepBtn`、`AtelierBgmDrawerClose`、`AtelierBgmShuffleBtn`、`AtelierBgmCompanionPill`、`AtelierBgmCompExpand`，以及番剧模块新增 `AtelierAnimeView`、`AtelierAnimeHome`、`AtelierAnimeCatalog`、`AtelierAnimeSchedule`、`AtelierAnimeFollow`、`AtelierAnimeBack`、`AtelierAnimeSourcePill`、`AtelierAnimeSearch`、`AtelierAnimeHeroWatch`、`AtelierAnimeHeroFollow`、`AtelierAnimePosterCard`、`AtelierAnimeDay_*`、`AtelierAnimeSourcesDrawer`、`AtelierAnimeRuleInput`、`AtelierAnimeRuleAdd`、`AtelierAnimeDrawerClose`、`AtelierAnimeEmpty`、`AtelierAnimeProgress`、`AtelierAnimePlayer`、`AtelierAnimePlayerSourcePill`、`AtelierAnimeTabEpisodes`、`AtelierAnimeTabSources`、`AtelierAnimePingBtn`、`AtelierAnimeSourceLine`、`AtelierAnimeEpBtn`、`AtelierAnimePlayPause`、`AtelierAnimeSkipOp`、`AtelierAnimeDanmakuBtn`、`AtelierAnimeSpeedBtn`、`AtelierAnimeNextEp`。

### 0.4 回归验证命令（全部须退出码 0）

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -Dataset <本地测试图库目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelBooks <本地双本 EPUB 目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelStress
```

## 1. 风格定位与来源

- **产品**：映集 · 画集艺术室与轻小说文库（WPF 桌面客户端）。
- **任务模式**：L3 体验重塑 · Stage B 正式落地（Stage A 已拍板方案 E）。
- **归类**：沉浸创意型 / 内容型。
- **拍板方案**：**方案 E · 赛璐璐影棚（Cel Studio）**——日系动画原画设定集（Key-Animation Production Book）的高反差极净质感：纸白原画板 + `2px` 墨线描边 + 实色错位硬阴影 + 极小圆角 + 电光蓝 / 樱绯 / 晴黄原画色标。
- **唯一主特效**：画集区与文库书架区不使用大面积模糊玻璃，统一采用 `18px` 点阵 + `2px` 墨线 + 实色错位硬阴影；仅保留阅读器打开时低饱和柔和壁纸底衬（避免开书白闪）。其余全部为实色硬边与 `120–220ms` 微动效。
- **图标**：沿用 `AtelierIcons` 矢量路径，不用 emoji 充当图标。

### 1.1 旧版（V007）结构病灶 → 新骨架映射

| 旧版病灶 | 旧骨架 | 方案 E 新骨架 |
| --- | --- | --- |
| 左侧 `76px` 导轨 + 顶栏胶囊 + 全窗 `AmbientHost` 大模糊，画集区被柔光雾化稀释 | `AtelierWindow.xaml`：`RailColumn=76`、`AmbientHost`、`RailTransitionOverlay` / `HeaderTransitionOverlay` / `FooterTransitionOverlay` | `Grid.ColumnDefinitions = * + 62`；右侧 `62px` 竖排折页索引栏；`56px` 硬边通栏页眉；画集区隐藏 `AmbientHost`，画布改为极淡 `18px` 原画点阵；移除三条雾化过渡带 |
| 单行大轮播 Hero 以图压字，缺少设定集信息层级 | `AtelierHero.cs`：全幅图 + 左下叠字 + 五格缩略条 | 左右分栏官方设定集扉页：左 40% `KEY VISUAL` / 类别印章 → `CUT 01` → 标题简介 → 立即鉴赏 / 收藏 → `ARTIST / SIZE / SCORE` 三格参数表 → `01/02/03` 切幕；右 60% 斜切原画视窗 + `#postId` 贴纸 |
| 规则交错画框墙，视觉节奏平均 | `AtelierLayout.cs`：Spotlight / Triptych 模块 | 漫画分镜不规则拼贴墙：首格（及每 7 幅的周期焦点）跨 2 列 `2×2` 大分镜，其余 `1×1` / `2×1` 紧密拼贴；每格 `2px` 墨线 + 硬阴影 + `#postId` 标牌 + 渐变题签 + 圆形红心 |
| 居中 `LoadingBanner` 与文库导入横条打断心流 | `AtelierWindow.xaml`：居中 Border、`NovelProgressText` 占行 | 顶部居中非阻塞灵动状态胶囊：深墨蓝底 + 亮边框 + 阶段文案 + 细进度条 + 取消按钮；不遮挡主画面、不拦截其余区域交互 |
| 画集 / 文库顶栏语法割裂，文库强切暗黑糊底且丢全局搜索入口 | `ApplyNovelChrome` 强覆暗黑 + `NovelHeader` 隐藏状态/搜索 + 页内全宽黑透长条 | 彻底移除强制暗黑覆盖，顶栏与右轨 100% 跟随晴空 / 星夜双外观；`56px` 硬边页眉同位显示 `书海 / 珍藏` 分段槽（带计数角标）、晴黄馆藏胶囊、硬边搜索框、紧凑「导入」与「壁纸铃铛」方钮 |
| 玻璃圆角 + 柔边大阴影，书卡裸封面飘字、缺乏装帧质感 | `NovelShelfVisuals.xaml` 深靛玻璃 + `NovelBookCard` 裸封面飘字 | 方案 B `112px` 窗景档案横幅 + 赛璐璐立体手风琴最近阅读带 + 出版物封装卡（书脊折痕、和风双线兜底书衣、`CH` 黑底贴纸、书签星标、分段进度条）+「封面精装墙 / 书脊目录表」双视图切换；阅读器外框随全局双外观，中央纸页独立晴空纸页 / 星夜深读 |

## 2. 7 类组件与交互精细化改造对照表

| 类别 | 旧方案痛点 | 新版现代化设计（方案 E） | 业务逻辑保持说明 |
| --- | --- | --- | --- |
| **1. 导航与环境上下文** | 左侧导轨占宽、顶栏胶囊与文库大字割裂、全窗雾化 | 右侧 `62px` 竖排折页索引（画集 / 文库 / 番剧 / 原声，`46px` 宽、最小高 `56px`、图标在上汉字竖排；底部换展 / 空间 / 晴空·星夜三枚紧凑方钮）；`56px` 硬边通栏页眉：硬边「映」徽标 + 路由分段槽 + 晴黄馆藏状态胶囊 + 硬边搜索框 + 窗控；详情页页眉显示系列标题与画师上下文 | 保留全部 6 路由、番剧 / 原声规划入口、`Ctrl+K` / `Ctrl+O`、筛选胶囊与双外观 |
| **2. 空态设计** | 文字堆叠或左右双空框，缺明确视觉重心 | 单一居中硬边引导卡：`2px` 墨线 + `4px` 硬阴影 + 矢量图标 + 简短说明 + 唯一主 CTA；覆盖空收藏、空展架、空搜索、无阅读记录、空书架、空珍藏、空探索结果 | 保留空态文案语义与主 CTA 行为（回展厅 / 清空搜索 / 去书海 / 导入第一本书） |
| **3. 加载 / 思考 / 扫描态** | 居中 `LoadingBanner` 遮挡画面；文库导入展开占行横条 | 顶部居中悬浮**非阻塞灵动状态胶囊**：深墨蓝底 `#E60C1426` + 亮边框 `#66B8FF` + 阶段文案 + 细进度条 + 「取消」；重新扫描图库与导入 EPUB 实时反馈，不拦截其余区域交互 | 保留 `LoadingBanner` / `AtelierNovelProgress` / `AtelierNovelCancel` 等 AutomationId 与取消语义；扫描取消不留半成品 |
| **4. 列表 / 索引与选中反馈** | 卡片层次平、选中指示弱、主题带与标签云缺硬边节奏 | 带封面策展主题带（`2px` 墨线 + `3px` 硬阴影 + 右上角黑底数字角标，选中态边框与阴影切 `SakuraPink`）；三图拼贴典藏卡（`2px` 墨线 + `4px` 硬阴影，Hover 左上抬起 `2px` 且阴影变 `BrandBlue`）；画师索引卡 + 双层视觉标签（精选 6 枚 + 展开全部）；最多 12 本手风琴「最近阅读」白边 + 电光蓝硬阴影 | 保留主题筛选、随机换展、交错 / 斜切两墙、画集详情钻取、实时计数、3 个个人展架、标签展开 / 收起、旧进度无时间戳排末尾 |
| **5. 核心数据 / 鉴赏与阅读呈现** | 详情与阅读器材质各自漂移；阅读器外观被艺术室主题绑死 | 嵌入式壁纸详情：左画框 / 右信息卡 / 底部缩略带统一 `2px` 墨线 + `4px` 硬阴影；信息卡全字段（画师 / 分辨率 / 文件 / 收录评分 / 标签 / 珍藏展架）与收藏 / 定位文件 / 设为文库壁纸；阅读器：同一文库壁纸压暗连续空间 + 独立「晴空纸页 / 星夜深读」切换（存 `NovelReaderSettings.NightMode`）+ 虚拟化流式正文 + 插画灯箱 | 详情顶栏与右轨常驻、`←/→/Z/I/F`、单张自动收起翻页与缩略带、返回恢复滚动；阅读器目录 / 左右键切章 / 专注 / 字号行距 / 进度回执全部保留 |
| **6. 抽屉 / 弹层 / 浮层动效** | 弹层圆角与阴影不统一、焦点归还细节弱 | `Ctrl+K` 搜索面板、`Ctrl+O` 空间抽屉、导入 / 珍藏分组 / 壁纸历史选择器统一 `6px` 圆角 + `2px` 墨线 + `4px` 硬阴影；`180–220ms` 进退场、遮罩点击与 `Esc` 逐层关闭、焦点归还 | 保留全部系统回执、只读边界提示、珍藏增删改、历史壁纸回退默认图与键盘导航 |
| **7. 按钮 / 表单 / 微反馈** | 控件高度 / 圆角 / 边框跨页漂移 | 统一硬边按钮：`2px` 墨线 + `4px` 圆角 + `3px` 硬阴影，主 CTA 电光蓝底反色字；芯片 `2px` 墨线 + `2px` 硬阴影；输入框 `2px` 墨线 + `4px` 圆角；`IsKeyboardFocused` 焦点环；Hover 上移 `-2,-2` 并切 `BrandBlue` 阴影；轻量状态回执 | 保留禁用态、空链接 / 非法 URL 校验提示、收藏展架即时联动计数、导入取消与失败回执 |

## 3. 颜色 Token（全部登记于 `AtelierStyles.xaml`，`AtelierWindow.ApplyTheme` 同步切换）

| 角色 | Token（资源键） | 晴空 · 原画白（Light，默认） | 星夜 · 暗房蓝黑（Dark） | 用途 |
| --- | --- | --- | --- | --- |
| 主画布背景 | `CanvasBg` | `#F7F8FC` + 18px 点阵（墨点 8%） | `#0B0E18` + 18px 点阵（亮蓝点 7%） | 画集主工作区底色；画集区关闭旧全窗大模糊 `AmbientHost` |
| 顶栏 / 右侧导轨 | `HeaderBg` / `RailBg` | `#FFFFFF` | `#111626` | 硬边通栏页眉与右侧索引栏 |
| 卡片主表面 | `CardBg` | `#FFFFFF` | `#141A2E` | Hero 扉页、卡片、详情信息卡、弹层 |
| 次级表面 | `CardSoftBg` | `#EEF2FA` | `#1B243D` | 规格表底色、路由槽底色、未选态容器 |
| 赛璐璐墨线 | `CelBorderBrush` | `#141926`（2px） | `#C8D8FA`（2px） | 所有核心卡片、按钮、输入框、导轨外框 |
| 赛璐璐硬阴影 | `CelShadowBrush` | `#141926` | `#25375F` | 实色错位偏移硬阴影（禁止柔边大高斯模糊） |
| 主文字 | `InkPrimary` | `#141926` | `#F4F7FF` | 标题、正文 |
| 次文字 | `InkSecondary` | `#364158` | `#C6D4F0` | 简介、次级信息 |
| 弱文字 | `InkMuted` | `#5B6780` | `#8DA0C7` | 注释、参数键名 |
| 主品牌电光蓝 | `BrandBlue` | `#1C6BFF`（反色字 `#FFFFFF`） | `#39B4FF`（反色字 `#071222`） | 主 CTA、选中路由、编号 `CUT 01` |
| 樱绯印记 | `SakuraPink` | `#FF3B7F`（浅底 `#FFE6EF`） | `#FF5C98`（浅底 `#3B192B`） | 收藏红心、类型印章、文库右侧活跃折页、筛选中胶囊 |
| 晴黄高光 | `CelYellow` | `#FFC72C`（墨字 `#141926`） | `#FFC72C`（墨字 `#141926`） | `KEY VISUAL` 印章、馆藏数量胶囊、Hover 点亮 |
| 反色文字 | `BrandInk` / `CelYellowInk` | `#FFFFFF` / `#141926` | `#071222` / `#141926` | 品牌蓝 / 晴黄上的文字 |
| 樱绯浅底 | `SakuraSoft` | `#FFE6EF` | `#3B192B` | 已收藏按钮、类型印章浅底 |
| 品牌浅底 | `BrandTint` | `#E7F0FF` | `#172D4B` | 选中芯片、搜索高亮 |
| 悬停表面 | `HoverSurface` | `#0F141926` | `#1EFFFFFF` | 轻量 Hover 底色 |
| 输入底色 | `InputBg` | `#FFFFFF` | `#1B243D` | 文本框、地址栏 |
| 键帽底色 | `KeycapBg` | `#F0F3FA` | `#1D2742` | `Ctrl K` 快捷键徽章 |
| 抽屉 / 下拉 | `DrawerBg` / `DropdownBg` | `#FFFFFF` / `#FFFFFF` | `#13192C` / `#13192C` | 空间抽屉、搜索下拉、分组弹层 |
| 窗口外框 | `WindowRimBrush` | `#141926` | `#C8D8FA` | 外窗壳 2px 墨线 |
| 分隔线 | `Hairline` | `#141926`（低透明变体） | `#465985` | 分隔线、次级描边 |
| 文库深靛页眉 / 右轨 | `NovelChromeBg` / `NovelChromeBorder` | `#C80C111E` / `#B8FFFFFF` | 同左 | 文库模式高对比半透硬边态（两种主题一致） |
| 文库白边 | `NovelRim` | `#F2FFFFFF` | 同左 | 书卡封面框、最近阅读卡、工具条 |
| 文库电光蓝硬阴影 | `NovelShadow` | `#A61C6BFF` | 同左 | 书卡 / 最近阅读卡 / 工具条硬阴影 |
| 文库正文 | `NovelInk` / `NovelByline` | `#FFF7FAFF` / `#E6DCE6FB` | 同左 | 壁纸上的高可读文字 |
| 阅读器纸页 | `PaperBg` / `PaperInk` / `PaperMuted` / `PaperRule` | `#F9F4E8` / `#2A241E` / `#857966` / `#DDD2BE` | `#141A29` / `#E8E2D7` / `#94A0B8` / `#28344E` | 阅读器独立外观（不随艺术室主题变化） |
| 状态胶囊 | `IslandBg` / `IslandBorder` | `#E60C1426` / `#66B8FF` | 同左 | 非阻塞加载 / 导入状态胶囊 |

> 组件中不写死未登记的十六进制颜色；文库与阅读器专用色以 `Novel*` / `Paper*` / `Island*` 前缀登记在对应资源字典。

## 4. 字体与字号阶梯

- **展示 / 书名**：`pack://application:,,,/Assets/Fonts/#Noto Serif SC`（Hero 标题、章节标题、书名、分区标题）。
- **界面正文**：`Microsoft YaHei UI, Segoe UI`。
- **编号 / 规格 / 快捷键**：`Consolas`。

| 层级 | 字号 / 行高 | 字重 | 适用场景 |
| --- | --- | --- | --- |
| `cut` | `44px / 0.92` | 700 | Hero `CUT 01` 等宽编号 |
| `display` | `28px / 1.18` | 700 | Hero 标题（Noto Serif SC） |
| `h1` | `22–24px / 1.25` | 600 | 路由页标题、阅读器章节标题 |
| `h2` | `17–18px / 1.3` | 600 | 分区标题（策展主题 / 分镜画墙 / 最近阅读） |
| `h3` | `14–15px / 1.35` | 600 | 卡片标题、书名 |
| `body` | `12.5–13px / 1.6` | 400 | 正文、简介、表单 |
| `caption` | `10.5–11.5px / 1.4` | 500–600 | 印章、编号标牌、参数键名、注释 |
| `mono` | `10–12px` | 700 | `#postId`、`ARTIST / SIZE / SCORE`、`Ctrl K` |

## 5. 间距、圆角与阴影

- **基础间距**：`4px` / `8px`；主区 `padding: 16px 22px 36px`；卡片间隙 `14px`；Hero 内边距 `18px`。
- **桌面顶部 chrome**：页眉 `56px` + 右侧导轨 `62px`；画集首屏非内容区仅 `56px`。
- **圆角**：`4px`（按钮 / 卡片 / 芯片 / 折页 / 缩略图）、`6px`（Hero 扉页 / 弹层 / 窗口内框 / 阅读器纸页）、外窗壳 `10–12px` + `2px` 墨线外框。
- **硬阴影**：`2px`（芯片 / 折页 / 搜索框）、`3px`（按钮 / 主题卡）、`4px`（卡片 / 详情 / 缩略带 / 书卡）、`6px`（Hero 扉页）。全部为实色错位偏移，**禁止 `DropShadowEffect` 铺列表**。
- **WPF 实现**：控件模板外层 `Grid` 放底层偏移 `Border`（`Margin="4,4,0,0"` 或 `RenderTransform Translate(4,4)`）作纯色硬阴影，上层主体 `Border`；Hover 时主体 `RenderTransform` 微移 `-2,-2` 并把阴影色切 `BrandBlue`。零 GPU 模糊开销。
- **动效**：微交互 `120–220ms`，`CubicEase EaseOut`；手风琴展开 `220ms`；主题切换即时；画集区不做大面积模糊。

## 6. 组件选型与禁用项

- **基础组件**：原生 WPF 控件 + 自绘 `ControlTemplate`（不引入外部组件库）。
- **图标**：`AtelierIcons` 矢量路径（`Path` / `Geometry`）。
- **禁用**：emoji 充当图标；CSS / SVG 手绘复杂插画；混用两套组件库外观；在画集列表铺 `DropShadowEffect`；画集区大面积模糊玻璃；超出 3 种字体族。

## 7. 验收与证据

- 构建：`scripts/gallery.ps1 -Build` → `dist/atelier/映集.exe`。
- 画集回归：`verify/verify-atelier.ps1 -Dataset <本地测试图库>`（1280×800 多路由 + 双外观 + 1920×1080 宽屏）。
- 文库回归：`verify/verify-atelier.ps1 -NovelOnly -NovelBooks <本地双本 EPUB>` 与 `-NovelOnly -NovelStress`。
- 实机截图位于 `verify/runs/atelier-*/shots/` 与 `verify/evidence/V008-atelier-cel/R001/`；逐项读图验收：晴空 / 星夜双外观、展厅分镜墙、三图拼贴典藏、嵌入式详情页、轻小说文库与阅读器（含独立晴空纸页 / 星夜深读），无文字截断、无对比度缺陷、无破图、无重叠遮挡。
- 业务文档同步：`.agent/BUSINESS.md`、`design/README.md`、`design/versions/V008-atelier-cel/README.md` 与 `.agent/packages.json` 分包登记。
