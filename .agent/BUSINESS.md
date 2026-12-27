# 映集 · 业务索引

本分支设计契约已演进至 **V009 · 雅集流光**，设计图档与实机证据已迁至 `V009-atelier-flow`。参见[设计契约](../DESIGN.md) · [V009 PRD](../docs/V009-PRD.md) · [架构拆分方案](../docs/V009-ARCHITECTURE.md) · [设计索引](../design/README.md)。

| 业务编号 | 用这些词定位需求 |
| --- | --- |
| [BIZ-LAUNCH](#biz-launch) | 默认入口、构建、发布、启动参数、`--dir`、数据隔离 |
| [BIZ-ATELIER-GALLERY](#biz-atelier-gallery) | 展厅、典藏目录、我的收藏、灵感探索、搜索、空间抽屉、晴空、星夜、分镜墙 |
| [BIZ-ATELIER-LIGHTBOX](#biz-atelier-lightbox) | 嵌入式壁纸详情、翻图、缩略带、原像素缩放、收藏、展架、设为文库壁纸 |
| [BIZ-ATELIER-NOVELS](#biz-atelier-novels) | 文库、书海、珍藏分组、EPUB 导入、壁纸铃铛、虚拟化阅读、独立阅读外观、续读 |
| [BIZ-ATELIER-BGM](#biz-atelier-bgm) | 原声、BGM、OST、唱片架、专辑库、珍藏歌单、作曲家、歌词、A-B 循环、白噪音、混音、休眠、跨馆伴读胶囊 |
| [BIZ-ATELIER-ANIME](#biz-atelier-anime) | 番剧、动漫、在线播放、Bangumi、放送表、追番、开源规则、MacCMS、Kazumi、多源切线、弹幕、WebView2 |

## BIZ-LAUNCH

**构建、发布、窗口壳体与配置防损**

- Windows x64 单文件发布物统一输出至 `dist/atelier/映集.exe`。脚本默认先发布再启动，`-Build` 仅发布，`-NoBuild` 复用已有产物，`-Dir` 指定只读图源。[构建脚本](../scripts/gallery.ps1) · [应用入口](../src/App.xaml.cs)
- 声明 `PerMonitorV2` DPI 清单，移除 `AllowsTransparency` 改用原生 `WindowChrome`、`HTMAXBUTTON`（Win11 Snap Layouts）、`WM_GETMINMAXINFO` 任务栏防遮挡与多屏安全位置记忆（`WindowPlacement`）。[DPI 清单](../src/app.manifest) · [窗口服务](../src/Core/Platform/WindowChromeService.cs)
- 无参启动直接进入画集艺术室；支持 `--empty`、`--dir`、`--width`、`--height` 与环境变量 `PRISMSHELF_ATELIER_DIR`、`PRISMSHELF_DATA`、`PRISMSHELF_SOFTWARE_RENDER`。
- 全局异常与滚动文件日志写入 `logs\app-*.log`（保留 14 天）；统一 SQLite WAL 索引库 `prism.db`（`src/Core/Storage/AppDatabase.cs`）按 `(Size, MtimeUtc)` 缓存三馆派生元数据，遇库损坏自动隔离为 `prism.corrupt.*.db` 并重建；`atelier.json` 写盘加互斥锁并轮转 `.bak`，遇损坏 JSON 隔离为 `atelier.corrupt.*.json` 并尝试从 `.bak` 恢复。[日志](../src/Core/Diagnostics/AppLogger.cs) · [SQLite 索引](../src/Core/Storage/AppDatabase.cs) · [存储](../src/Features/Atelier/AtelierStore.cs)
- 验收需核验发布退出码 `0`、产物非空、日志落盘、损坏配置隔离恢复及无参启动进入 `AtelierWindow`。

## BIZ-ATELIER-GALLERY

**画集艺术室主壳体、四路由与双外观**

- 采用 V009 左侧 `82px` 浮岛导轨与 `54px` 通栏无框页眉，温润宣纸 / 星夜暗房双外观、`1px` 发丝线与柔和圆角；补齐 6 枚语义状态 Token、`AtelierFocusVisual` 键盘焦点环与窗口级统一 `ToastHost`。`AtelierWindow.xaml` 已瘦身至纯壳体（`335` 行），四路由、搜索下拉与空间抽屉拆至 `src/Features/Atelier/Gallery/` 独立控件。[窗口](../src/Features/Atelier/AtelierWindow.xaml.cs) · [样式](../src/Features/Atelier/AtelierStyles.xaml) · [Toast 宿主](../src/Core/Ui/ToastHost.xaml.cs)
- 四路由：展厅（40/60 Hero 扉页、策展主题带、`Recycling` 虚拟化分镜墙 / 斜切透卡墙、`PageStep=56` 增量追加、随机换展）、典藏目录（`VirtualizingWrapPanel` 三图并行拼贴卡、系列详情钻取）、我的收藏（实时计数、三大默认展架 + 自定义展架 CRUD 与单图多展架归属）、灵感探索（排序、比例/4K+/格式筛选、画师索引与双层标签）。画片支持统一右键菜单、拖拽文件夹入站/拖图出站、`SmoothScroll`、`Alt+←/→`/鼠标侧键、`Home/End` 与 `F1`/`?` 速查；缩略图按 `360 / 720 / 1280` 三档解码并支持 SkiaSharp 现代格式降级、`2 GiB` LRU。[右键与壁纸](../src/Features/Atelier/AtelierPieceActions.cs) · [元信息与降级](../src/Features/Atelier/AtelierImageMeta.cs) · [缩略图](../src/Features/Atelier/AtelierThumbs.cs)
- `Ctrl+K` 打开 120ms 防抖实时下拉搜索，`Ctrl+O` 打开空间与图源抽屉；画集扫描接入 `prism.db`（`gallery_items`）并行解码增量缓存与 `500ms` 防抖 `DirectoryWatchService` 实时监听，源图目录全程只读。[搜索](../src/Features/Atelier/AtelierWindow.Search.cs) · [目录监听](../src/Core/Storage/DirectoryWatchService.cs) · [存储](../src/Features/Atelier/AtelierStore.cs)
- 验收：`verify-atelier.ps1 -Dataset <图库>` 覆盖 1280×800 四路由、搜索直达、双外观与 1920×1080 宽屏。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-LIGHTBOX

**嵌入式壁纸详情与同组画作缩略带**

- 详情页嵌入主窗口内容区，顶栏与左轨常驻；支持 `MatrixTransform` 光标居中无级缩放（`0.25×–8×`）、`Z`/双击真 1:1 原像素、`R` 旋转、`H` 水平镜像、`Space` 5s 幻灯片、`←/→` 翻图、`I` 信息栏、`F` 收藏、多展架切换、GIF 动图真播放（`XamlAnimatedGif`）、PNG AI Prompt（SD/ComfyUI/NovelAI）与 EXIF 读取复制、真实文件名展示、文库/桌面壁纸及右键菜单。[详情页](../src/Features/Atelier/AtelierLightbox.xaml) · [变换逻辑](../src/Features/Atelier/AtelierLightbox.Transform.cs) · [桌面壁纸](../src/Core/Platform/DesktopWallpaperService.cs)
- 底部同组画作缩略带每组最多 5 张，点选同步主图、序号与信息卡；单张作品自动隐藏翻页入口和缩略带。返回来源页恢复原滚动位置。[缩略带](../src/Features/Atelier/AtelierFilmstrip.xaml)
- 验收：核验从作品墙与搜索直达详情、缩略带翻组联动、信息卡收起与返回来源。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-NOVELS

**轻小说文库与流式虚拟化阅读**

- 书架独立为 `NovelShelfView`（通过回调契约与主窗解耦）。「书海」通过 `NovelShelf.ScanMerged` 并行扫描托管目录（`novels/epub`）与自选只读目录顶层 EPUB，复用 `prism.db`（`novel_books`）元数据与 `novels/covers/<sha256>.jpg` 缩略封面缓存并接入 `500ms` 防抖监听，按 SHA-256 去重（托管优先、同名异版补文件名区分），进度与珍藏键优先按 `sha256:<hash>` 存储并兼容旧路径。封面墙（`VirtualizingWrapPanel`）与书脊表均启用 `Recycling` 虚拟化；支持 150ms 防抖筛选、两行书名截断、释放隐藏 `ItemsSource`、最近阅读（`Shift+滚轮` 横向切书）与窗景横幅壁纸。[书架视图](../src/Features/Novels/NovelShelfView.xaml.cs) · [书架核心](../src/Features/Novels/NovelShelf.cs) · [壁纸](../src/Features/Atelier/AtelierWindow.NovelWallpaper.cs) · [最近阅读](../src/Features/Novels/NovelRecentStrip.xaml)
- 「珍藏」支持分组筛选胶囊并按自定义分组排列大封面，留空归入「未分组」。支持本地 EPUB 复制（允许纯文字/无封面但须含至少 1 个可读章节）与轻之国度单本书籍页公开 `.epub` 直链导入，失败或取消不留半成品。[原档导入](../src/Features/Novels/NativeNovelImport.cs) · [文本导入](../src/Features/Novels/NovelImport.cs)
- 阅读器外框随全局晴空 / 星夜双外观同步，按书脊流式解析（`EpubReaderChapter`，XHTML 上限 32 MiB），视口复用控件并按需载入插画；单屏可读短章进度计为 `1.0`（文案保留「本章一屏可读」）。支持目录、左右键切章、插画放大、专注、字号 / 行距，以及独立于艺术室的晴空纸页 / 星夜深读外观（`NovelReaderSettings.NightMode` 默认 `false` 兼容旧配置）。[章节核心](../src/Features/Reading/EpubReaderChapter.cs) · [阅读器](../src/Features/Novels/NovelReaderView.xaml.cs)
- 验收：`-NovelOnly -NovelBooks <目录>` 验证筛选、珍藏分组、切章、独立阅读外观与重启续读；`-NovelOnly -NovelStress` 验证首屏控件数与长章末段恢复。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-BGM

**原声唱片馆（方案 A · 赛璐璐唱片行）与跨馆伴读**

- 独立组件位于 `src/Features/Audio/`（`CMP-018`），TFM 升级为 `net8.0-windows10.0.19041.0` 以原生解锁 WinRT SMTC。首次切入 `RailAudioBtn` 时惰性只读扫描 `Audio.Directory`（基于 `ATL.NET` 解析 FLAC / WAV / MP3 / M4A / AAC / OGG / Opus / WMA / ALAC / AIFF，保留 WAV `LIST/INFO` 补充兼容、多碟排序与 ReplayGain/内嵌封面/同名 `.lrc` 三语歌词），复用 `prism.db`（`audio_tracks`）与 `<dataRoot>\audio-covers\` 缓存并接入 `500ms` 防抖实时监听，全程不改写原目录。[目录扫描](../src/Features/Audio/AudioCatalog.cs) · [标签解析](../src/Features/Audio/AudioMetadataReader.cs)
- [歌词解析](../src/Features/Audio/Engine/LyricsParser.cs) 支持 UTF-8、UTF-16、Shift-JIS、GB18030、文件偏移与逐字时间戳；侧载歌词只读且限 2 MiB。播放专辑时按专辑曲序建立[队列快照](../src/Features/Audio/AudioPlaybackController.Queue.cs)，改序使旧预加载失效。
- 四子路由：唱片架（40/60 CD 侧标 Obi + 旋转唱片盘扉页、伴读情绪磁带条、3 列唱片墙、当前专辑曲目清单与氛围白噪音快捷卡）、专辑库、珍藏歌单（红心曲目）、作曲家索引。[视图](../src/Features/Audio/BgmShelfView.xaml.cs) · [主窗集成](../src/Features/Atelier/AtelierWindow.Bgm.cs)
- 底部 `70px` 播控坞采用统一 **NAudio 48kHz / 2ch / IEEE Float** 单混音图：`GaplessQueueSampleProvider`（后台 ≤5s 预加载、无缝切曲、0–8s 等功率交叉淡入）、`ReplayGain` 防削波、10 段参量 `EQ`（`31Hz–16kHz` ±12dB）、对数音量与 50ms 淡入淡出防爆音、`MixingSampleProvider`、软削波限制器与 `WasapiOut`（Shared/Exclusive 热切换及无声卡虚拟时钟降级）；6 路氛围白噪音改为纯内存 `12.0s` Hann 窗闭环合成（零临时 WAV），休眠归零同步复位开关；集成 Windows SMTC 与任务栏 `ThumbButtonInfo`。[音频引擎](../src/Features/Audio/Engine/NAudioEngine.cs) · [播控器](../src/Features/Audio/AudioPlaybackController.cs) · [氛围混音](../src/Features/Audio/Engine/AmbientMixerProvider.cs) · [SMTC](../src/Features/Audio/Engine/SmtcBridge.cs)
- 偏好持久化至 `atelier.json` 的向后兼容节点 `Audio`（含设备 ID、独占开关、交叉淡入、ReplayGain 与 10 段 EQ）；切换至画集或文库时原声不中断，窗口底部居中悬浮非阻塞**跨馆伴读灵动胶囊**（`BgmCompanionPill`，在番剧馆内自动隐藏）。
- 验收：`verify-atelier.ps1 -BgmOnly` 验证空态、WAV `LIST/INFO` 与封面/LRC 解析、原目录只读哈希、A-B 打点、搜索过滤、歌词抽屉、双外观及跨馆伴读胶囊。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-ANIME

**在线番剧放映馆（B 站风番剧索引）与开源多源切线**

- 独立组件位于 `src/Features/Anime/`（`CMP-019`），离线 HLS 脚本位于 `src/Assets/Player/`（`RES-005`）。首次切入 `RailAnimeBtn` 时惰性拉取 **Bangumi 开放 API**（`api.bgm.tv`，默认 `sort=heat` 高热度排序、支持 `score` 带 `rank>0` 与 `recent` 筛选、放送表 6 小时 / 搜索 10 分钟 / 分集 12 小时 JSON 缓存、并发节流去重封面缓存与 `PRISMSHELF_ANIME_API_BASE` 覆盖）。[目录客户端](../src/Features/Anime/BangumiCatalogClient.cs) · [多源引擎](../src/Features/Anime/AnimeSourceEngine.cs)
- 四子路由：推荐（Hero 轮播、最多 8 部今日新番放送、18 部自适应 3:4 热门海报墙）、全部番剧（顶置多行横向筛选：排序 / 地区 / 风格 + 可折叠版本与 `2026`~`更早` 年份，服务端分页首屏 40 部与无限滚动加载更多，320ms 去抖关键词检索自动跳转并忽略残留筛选）、放送表（周一~周日）、追番（持久化追番列表，支持「全部 / 在看 / 想看 / 已看完」状态分组、进度条续播、卡片一键切换状态与取消追番后 4.8s 撤销恢复）；海报卡、宽卡、首页 Hero（悬停切换为「取消追番」）与放映室顶栏/右侧双入口均支持追番/取消追番实时联动及 Fufu 粒子爆发。[视图](../src/Features/Anime/AnimeShelfView.xaml.cs) · [主窗集成](../src/Features/Atelier/AtelierWindow.Anime.cs)
- 嵌入式在线放映室基于官方 `Microsoft.Web.WebView2` + 离线 `hls.min.js` + 自定义 B 站风浮动控制引擎：顶部 HUD 独立于 WebView2 上方避免 HWND Airspace 遮挡，错误/重试面板与视频画布互斥显示；打开规则源抽屉或主窗收藏空间抽屉时自动挂起隐藏 WebView2 HWND（保留播放实例与缓冲不中断），放映室内状态提示优先投递播放器内 `#osd`，忙态/抽屉态胶囊自动避让到底部居中；底栏控制条与顶部 HUD 采用弹性布局及窄窗响应式规则，防止文字错位、折行或按钮溢出；网页播放器模式下自动隐藏自绘底栏并禁用仅作用于原生 `<video>` 的右侧播控按钮；放映室顶栏集成一键追番切换按钮；内置 `https://player.local/hls-proxy`（M3U8 列表改写与 CORS 注入）与 `/media-proxy`（直链 MP4 `Range` 透传与 CORS 代理），解决跨站 HLS/MP4 黑屏及画布污染；支持 **±10s/±5s 快进快退与长按 `→` 临时 2× 倍速**、**无损高清 PNG 截图**（`S` 键，超分态自动保留着色输出，写入 `PRISMSHELF_DATA\anime-snapshots` 或图片目录）、**HLS 多分辨率切换**、**GPU WebGL2 实时超分辨率**（AMD CAS / 动漫·均衡 / 动漫·极致）、画面比例（自适应/铺满/16:9/4:3）、弹幕透明度/字号/区域定制与**影院全屏**（`F` 键/双击）；预置 **8 个实测开源规则源**（`giriGiriLove`、`次元城 cyfz`、`魔都动漫`、`非凡资源`、`红牛资源`、`金鹰资源`、`淘片资源`、`优质资源`，通过 `DefaultSourcesVersion` 增量补齐并自动停用失效旧默认源）；支持 MacCMS v10 JSON 与 Kazumi 规则订阅、12 秒缓冲超时看门狗与无死循环自动切源、**同进度无缝切源**、跳过 OP（+85s）与自动暂停后台原声。[放映室](../src/Features/Anime/AnimePlayerView.xaml.cs)
- 偏好持久化至 `atelier.json` 的向后兼容节点 `Anime`（规则源、追番、观看断点、弹幕/倍速与偏好源站）；缓存与 WebView2 运行数据随 `PRISMSHELF_DATA` 隔离。
- 验收：`verify-atelier.ps1 -AnimeOnly` 通过临时本地 `HttpListener` 模拟 Bangumi + 双 MacCMS 源 + Kazumi 规则订阅，验证方案 A 首页、海报卡追番与取消/撤销、追番页状态筛选与持久化、双外观、放映室规则源抽屉遮挡挂起/恢复、星夜模式选集/切源双 Tab 与窄窗（980×680）放映室。[桌面验收](../verify/verify-atelier.ps1)
