# 映集 · 业务索引

本分支仅维护 **V008 · 赛璐璐影棚**画集艺术室与轻小说文库。每个分支对应一个版本。设计契约见 [DESIGN.md](../DESIGN.md)，当前归档见[设计索引](../design/README.md)。

| 业务编号 | 用这些词定位需求 |
| --- | --- |
| [BIZ-LAUNCH](#biz-launch) | 默认入口、构建、发布、启动参数、`--dir`、数据隔离 |
| [BIZ-ATELIER-GALLERY](#biz-atelier-gallery) | 展厅、典藏目录、我的收藏、灵感探索、搜索、空间抽屉、晴空、星夜、分镜墙 |
| [BIZ-ATELIER-LIGHTBOX](#biz-atelier-lightbox) | 嵌入式壁纸详情、翻图、缩略带、原像素缩放、收藏、展架、设为文库壁纸 |
| [BIZ-ATELIER-NOVELS](#biz-atelier-novels) | 文库、书海、珍藏分组、EPUB 导入、壁纸铃铛、虚拟化阅读、独立阅读外观、续读 |
| [BIZ-ATELIER-BGM](#biz-atelier-bgm) | 原声、BGM、OST、唱片架、专辑库、珍藏歌单、作曲家、歌词、A-B 循环、白噪音、混音、休眠、跨馆伴读胶囊 |
| [BIZ-ATELIER-ANIME](#biz-atelier-anime) | 番剧、动漫、在线播放、Bangumi、放送表、追番、开源规则、MacCMS、Kazumi、多源切线、弹幕、WebView2 |

## BIZ-LAUNCH

**构建、发布与默认启动**

- Windows x64 单文件发布物统一输出至 `dist/atelier/映集.exe`。脚本默认先发布再启动，`-Build` 仅发布，`-NoBuild` 复用已有产物，`-Dir` 指定只读图源。[构建脚本](../scripts/gallery.ps1) · [应用入口](../src/App.xaml.cs)
- 无参启动直接进入画集艺术室；支持 `--empty`、`--dir`、`--width`、`--height` 与环境变量 `PRISMSHELF_ATELIER_DIR`、`PRISMSHELF_DATA`、`PRISMSHELF_SOFTWARE_RENDER`。
- 验收需核验发布退出码 `0`、产物非空，并验证无参启动进入 `AtelierWindow`。

## BIZ-ATELIER-GALLERY

**画集艺术室主壳体、四路由与双外观**

- 采用右侧 `62px` 竖排折页索引栏与 `56px` 硬边通栏页眉，画布为 `18px` 点阵，`2px` 墨线与实色错位硬阴影；画集区关闭旧全窗大模糊玻璃。样式 Token 由 `AtelierStyles.xaml` 定义并随 `AtelierWindow.ApplyTheme` 切换晴空 / 星夜。[窗口](../src/Features/Atelier/AtelierWindow.xaml.cs) · [样式](../src/Features/Atelier/AtelierStyles.xaml)
- 四路由：展厅（40/60 Hero 扉页、策展主题带、分镜拼贴墙 / 斜切透卡墙、随机换展）、典藏目录（类型筛选、三图拼贴卡、系列详情钻取）、我的收藏（实时计数、三大默认展架）、灵感探索（画师索引、双层标签与重置）。全站按钮与导轨统一接入 `src/Features/Atelier/Motion/` 下的初音未来 Fufu 物理弹簧动效（`FufuMotion`）、无阻塞 `DrawingVisual` 辉光粒子层（`FufuParticleLayer`）与基于 `SkiaSharp.Skottie` 的标准 Lottie 矢量加载动画（`RES-006`，`fufu-loading.json` / `fufu-follow-burst.json` / `fufu-unfollow.json`）。[Hero](../src/Features/Atelier/AtelierHero.cs) · [布局](../src/Features/Atelier/AtelierLayout.cs) · [卡片](../src/Features/Atelier/AtelierCards.cs) · [动效引擎](../src/Features/Atelier/Motion/FufuMotion.cs)
- `Ctrl+K` 打开实时下拉搜索，`Ctrl+O` 打开空间与图源抽屉（切换目录、重新扫描、分级过滤、番剧 / 原声规划提示）。个人数据原子写入 `atelier.json`，源图目录全程只读。[搜索](../src/Features/Atelier/AtelierWindow.Search.cs) · [存储](../src/Features/Atelier/AtelierStore.cs)
- 验收：`verify-atelier.ps1 -Dataset <图库>` 覆盖 1280×800 四路由、搜索直达、双外观与 1920×1080 宽屏。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-LIGHTBOX

**嵌入式壁纸详情与同组画作缩略带**

- 详情页嵌入主窗口内容区，顶栏与右侧竖排索引栏常驻，不遮盖整窗；支持 `←/→` 翻图、`Z` 原像素缩放拖拽、`I` 切换信息卡、`F` 收藏、收录评分、标签跳探索、展架切换、定位文件与设为文库壁纸。[详情页](../src/Features/Atelier/AtelierLightbox.xaml) · [交互](../src/Features/Atelier/AtelierLightbox.xaml.cs)
- 底部同组画作缩略带每组最多 5 张，点选同步主图、序号与信息卡；单张作品自动隐藏翻页入口和缩略带。返回来源页恢复原滚动位置。[缩略带](../src/Features/Atelier/AtelierFilmstrip.xaml)
- 验收：核验从作品墙与搜索直达详情、缩略带翻组联动、信息卡收起与返回来源。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-NOVELS

**轻小说文库与流式虚拟化阅读**

- 「书海」合并托管目录（`novels/epub`，SHA-256 去重）与自选只读目录顶层 EPUB，支持书名 / 作者筛选。壳体跟随画集晴空 / 星夜双外观；文库壁纸在顶部 `116px` 窗景档案横幅内清晰呈现，并在阅读器下作柔和底衬，可在铃铛或横幅中切换历史或默认图。最近阅读取最多 12 本，切选封面展开手风琴续读卡，缺时间戳记录排末尾。馆藏支持「封面精装墙 / 书脊目录表」双视图切换。[壁纸](../src/Features/Atelier/AtelierWindow.NovelWallpaper.cs) · [最近阅读](../src/Features/Novels/NovelRecentStrip.xaml)
- 「珍藏」支持分组筛选胶囊并按自定义分组排列大封面，留空归入「未分组」。支持本地 EPUB 复制与轻之国度单本书籍页公开 `.epub` 直链导入，失败或取消不留半成品。[原档导入](../src/Features/Novels/NativeNovelImport.cs) · [文本导入](../src/Features/Novels/NovelImport.cs)
- 阅读器外框随全局晴空 / 星夜双外观同步，按书脊流式解析（`EpubReaderChapter`，XHTML 上限 32 MiB），视口复用控件并按需载入插画。支持目录、左右键切章、插画放大、专注、字号 / 行距，以及独立于艺术室的晴空纸页 / 星夜深读外观（`NovelReaderSettings.NightMode` 默认 `false` 兼容旧配置）。[章节核心](../src/Features/Reading/EpubReaderChapter.cs) · [阅读器](../src/Features/Novels/NovelReaderView.xaml.cs)
- 验收：`-NovelOnly -NovelBooks <目录>` 验证筛选、珍藏分组、切章、独立阅读外观与重启续读；`-NovelOnly -NovelStress` 验证首屏控件数与长章末段恢复。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-BGM

**原声唱片馆（方案 A · 赛璐璐唱片行）与跨馆伴读**

- 独立组件位于 `src/Features/Audio/`（`CMP-018`），零外部 NuGet 依赖。首次切入右侧 `RailAudioBtn` 时惰性只读扫描 `Audio.Directory`（支持 FLAC / WAV / MP3 / M4A 等与目录封面 / 同名 `.lrc` 三语歌词），全程不改写原目录。[目录扫描](../src/Features/Audio/AudioCatalog.cs) · [标签解析](../src/Features/Audio/AudioMetadataReader.cs)
- 四子路由：唱片架（40/60 CD 侧标 Obi + 旋转唱片盘扉页、伴读情绪磁带条、3 列唱片墙、当前专辑曲目清单与氛围白噪音快捷卡）、专辑库、珍藏歌单（红心曲目）、作曲家索引。[视图](../src/Features/Audio/BgmShelfView.xaml.cs) · [主窗集成](../src/Features/Atelier/AtelierWindow.Bgm.cs)
- 底部 `68px` 播控条提供播停、上下曲、循环模式、A-B 区间循环、进度跳转、静音音量、三语同步歌词与小册子抽屉（点击歌词跳时）、6 路本地合成氛围白噪音混音器（3 键伴读预设）、播放队列与定时休眠平滑淡出。[播控引擎](../src/Features/Audio/AudioPlaybackController.cs) · [氛围合成](../src/Features/Audio/AmbientAudioEngine.cs)
- 偏好持久化至 `atelier.json` 的向后兼容节点 `Audio`；切换至画集或文库时原声不中断，窗口底部居中悬浮非阻塞**跨馆伴读灵动胶囊**（`BgmCompanionPill`，在番剧馆内自动隐藏避免遮挡海报）；全屏歌词页柔焦背景与黑胶盘启用 `BitmapCache` 与 30fps 限帧，切离视图时自动暂停旋转动画。
- 验收：`verify-atelier.ps1 -BgmOnly` 验证空态、WAV `LIST/INFO` 与封面/LRC 解析、原目录只读哈希、A-B 打点、搜索过滤、歌词抽屉、双外观及跨馆伴读胶囊。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-ATELIER-ANIME

**在线番剧放映馆（B 站风番剧索引）与开源多源切线**

- 独立组件位于 `src/Features/Anime/`（`CMP-019`），离线 HLS 脚本位于 `src/Assets/Player/`（`RES-005`）。首次切入 `RailAnimeBtn` 时惰性拉取 **Bangumi 开放 API**（`api.bgm.tv`，默认 `sort=heat` 高热度排序、支持 `score` 带 `rank>0` 与 `recent` 筛选、10 分钟 JSON 缓存、并发节流去重封面缓存与 `PRISMSHELF_ANIME_API_BASE` 覆盖）。[目录客户端](../src/Features/Anime/BangumiCatalogClient.cs) · [多源引擎](../src/Features/Anime/AnimeSourceEngine.cs)
- 四子路由：推荐（Hero 轮播、最多 8 部今日新番放送、18 部自适应 3:4 热门海报墙）、全部番剧（顶置多行横向筛选：排序 / 地区 / 风格 + 可折叠版本与 `2026`~`更早` 年份，服务端分页首屏 40 部与无限滚动加载更多，320ms 去抖关键词检索自动跳转并忽略残留筛选）、放送表（周一~周日）、追番（持久化追番列表，支持「全部 / 在看 / 想看 / 已看完」状态分组、进度条续播、卡片一键切换状态与取消追番后 4.8s 撤销恢复）；海报卡、宽卡、首页 Hero（悬停切换为「取消追番」）与放映室顶栏/右侧双入口均支持追番/取消追番实时联动及 Fufu 粒子爆发。[视图](../src/Features/Anime/AnimeShelfView.xaml.cs) · [主窗集成](../src/Features/Atelier/AtelierWindow.Anime.cs)
- 嵌入式在线放映室基于官方 `Microsoft.Web.WebView2` + 离线 `hls.min.js` + 自定义 B 站风浮动控制引擎：顶部 HUD 独立于 WebView2 上方避免 HWND Airspace 遮挡，错误/重试面板与视频画布互斥显示；打开规则源抽屉或主窗收藏空间抽屉时自动挂起隐藏 WebView2 HWND（保留播放实例与缓冲不中断），放映室内状态提示优先投递播放器内 `#osd`，忙态/抽屉态胶囊自动避让到底部居中；底栏控制条与顶部 HUD 采用弹性布局及窄窗响应式规则，防止文字错位、折行或按钮溢出；网页播放器模式下自动隐藏自绘底栏并禁用仅作用于原生 `<video>` 的右侧播控按钮；放映室顶栏集成一键追番切换按钮；内置 `https://player.local/hls-proxy`（M3U8 列表改写与 CORS 注入）与 `/media-proxy`（直链 MP4 `Range` 透传与 CORS 代理），解决跨站 HLS/MP4 黑屏及画布污染；支持 **±10s/±5s 快进快退与长按 `→` 临时 2× 倍速**、**无损高清 PNG 截图**（`S` 键，超分态自动保留着色输出，写入 `PRISMSHELF_DATA\anime-snapshots` 或图片目录）、**HLS 多分辨率切换**、**GPU WebGL2 实时超分辨率**（AMD CAS / 动漫·均衡 / 动漫·极致）、画面比例（自适应/铺满/16:9/4:3）、弹幕透明度/字号/区域定制与**影院全屏**（`F` 键/双击）；预置 **8 个实测开源规则源**（`giriGiriLove`、`次元城 cyfz`、`魔都动漫`、`非凡资源`、`红牛资源`、`金鹰资源`、`淘片资源`、`优质资源`，通过 `DefaultSourcesVersion` 增量补齐并自动停用失效旧默认源）；支持 MacCMS v10 JSON 与 Kazumi 规则订阅、12 秒缓冲超时看门狗与无死循环自动切源、**同进度无缝切源**、跳过 OP（+85s）与自动暂停后台原声。[放映室](../src/Features/Anime/AnimePlayerView.xaml.cs)
- 偏好持久化至 `atelier.json` 的向后兼容节点 `Anime`（规则源、追番、观看断点、弹幕/倍速与偏好源站）；缓存与 WebView2 运行数据随 `PRISMSHELF_DATA` 隔离。
- 验收：`verify-atelier.ps1 -AnimeOnly` 通过临时本地 `HttpListener` 模拟 Bangumi + 双 MacCMS 源 + Kazumi 规则订阅，验证方案 A 首页、海报卡追番与取消/撤销、追番页状态筛选与持久化、双外观、放映室规则源抽屉遮挡挂起/恢复、星夜模式选集/切源双 Tab 与窄窗（980×680）放映室。[桌面验收](../verify/verify-atelier.ps1)
