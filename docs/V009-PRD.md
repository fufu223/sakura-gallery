# 映集 · V009 商业化正式产品需求文档（PRD）

> 版本：**V009 · 雅集流光（Atelier Flow）**
> 关联设计契约：[DESIGN.md](../DESIGN.md) · 架构拆分与执行手册：[V009-ARCHITECTURE.md](V009-ARCHITECTURE.md) · 业务索引：[BUSINESS.md](../.agent/BUSINESS.md)
> 文档定位：面向研发的 V009 产品需求与验收目标。所有条目均以 `REQ-*` 唯一编号，标注优先级（`P0` 阻断/安全/性能地基、`P1` 商业核心体验、`P2` 完整度与护城河）及验收标准；**本文描述的是目标，不代表全部已实现**。

### 当前实现状态速览（2026-12-27）

> 当前 `feat/v009-atelier-flow` 分支的实际行为、入口与验收场景以[业务索引](../.agent/BUSINESS.md)及源码为准。未落地条目属于路线图，不得在用户文档中当作现有功能。

| 需求 | 状态 | 说明 |
| --- | --- | --- |
| `REQ-PLAT-01` | 已落地 | 原生 `WindowChrome`、`PerMonitorV2`、Snap Layouts、任务栏防遮挡、多屏位置记忆与 DWM 圆角/暗色标题栏；Mica 仅保留服务分支，未启用 UI 开关 |
| `REQ-PLAT-02` | 未落地 | 无单实例守护与系统托盘 |
| `REQ-PLAT-03` | 已落地 | Serilog 滚动日志、全局异常处理与恢复对话框、`atelier.json` 轮转 `.bak` / 隔离损坏文件、`prism.db` 损坏隔离重建 |
| `REQ-PLAT-04` | 部分落地 | 窗口级 `ToastHost`（含动作/撤销时长）、统一 `Esc` 栈、有界 `NavigationHistory`、快捷键速查与焦点环已落地；Undo 仅覆盖已有接入点 |
| `REQ-PLAT-05` | 未落地 | `Ctrl+K` 仍是画集实时下拉搜索，未升级为跨馆命令面板 |
| `REQ-PLAT-06` | 部分落地 | 番剧源站抽屉已有代理分流与目录连接测试；无统一设置中心与强调色 / Mica / 缓存清理入口 |
| `REQ-PLAT-07` | 部分落地 | 原声与番剧视图惰性创建、Fufu 动画卸载释放、部分定时器停止；无量化 SLA 实测保证 |
| `REQ-PLAT-08` | 未落地 | 无首次运行 4 馆引导 |
| `REQ-GAL-01` | 已落地 | `gallery_items` 增量索引、并行扫描与进度、500ms 防抖目录监听 |
| `REQ-GAL-02` | 部分落地 | `Recycling` + `VirtualizingWrapPanel`、增量追加与 `SmoothScroll` 已落地；无密度滑块与 4 种独立布局（仅两种墙体） |
| `REQ-GAL-03` | 已落地 | `360/720/1280` 三档、并发去重、2 GiB 磁盘 LRU（320 MiB 内存 LRU）、SkiaSharp 现代格式降级、`XamlAnimatedGif` 动图 |
| `REQ-GAL-04` | 已落地 | 光标居中缩放、真 1:1、旋转 / 镜像、5s 幻灯片、真实文件名、紧凑信息卡与缩略带视觉统一 |
| `REQ-GAL-05` | 部分落地 | 统一右键菜单、拖入文件夹与拖图出站、`Home/End` 已落地；无多选批量条与网格方向键导航 |
| `REQ-GAL-06` | 已落地 | `DesktopWallpaperService` 支持设为 Windows 桌面壁纸（含填充等模式） |
| `REQ-GAL-07` | 部分落地 | 排序、比例 / 4K+ / 格式筛选、PNG Prompt 与 EXIF 读取复制、评分展示已落地；无本地用户标签 / 星级覆盖层、主色筛选与相似图查重 |
| `REQ-GAL-08` | 已落地 | 自定义展架增删、单图多展架归属、收藏 `HashSet` 与搜索防抖 / 乱码修复 |
| `REQ-NOV-01` | 已落地 | 纯文字 EPUB 放行、SHA-256 内容去重、`sha256:` 进度 / 珍藏键兼容旧路径 |
| `REQ-NOV-02` | 已落地 | `novel_books` 元数据与封面缓存、双视图虚拟化、释放隐藏 `ItemsSource`、150ms 防抖、`RecentStrip` 滚轮修复 |
| `REQ-NOV-03` | 未落地 | 无排序 / 阅读状态筛选、TXT/PDF 拖入、元数据编辑、删书或阅读时长统计 |
| `REQ-NOV-04` | 未落地 | 未引入 `foliate-js`；当前为原生 WPF 流式阅读器（目录、切章、字号 / 行距、三套纸色） |
| `REQ-NOV-05` | 部分落地 | 字号、行距、三种纸色、单屏短章 100% 与续读已落地；无字族、首行缩进、页宽、剩余时间估算 |
| `REQ-NOV-06` | 未落地 | 无划词批注、书签、笔记与全文检索（`novel_annotations` 仅建表） |
| `REQ-NOV-07` | 未落地 | 无 TTS 听书、自动滚屏与完整翻页 / 全屏快捷键 |
| `REQ-BGM-01` | 已落地 | `NAudio` 单混音图、`ATL.NET` 标签解析、Gapless、交叉淡入、ReplayGain、10 段 EQ、WASAPI 设备 / 独占切换与降级 |
| `REQ-BGM-02` | 已落地 | 6 路氛围白噪音并入主混音图，12.0s Hann 闭环内存合成，休眠归零并同步 UI |
| `REQ-BGM-03` | 已落地 | WinRT SMTC、任务栏三键、`LastPositionSeconds` 断点恢复播放位置（暂停待播） |
| `REQ-BGM-04` | 部分落地 | `audio_tracks` 索引、封面缓存、目录监听、曲目列表不虚拟化；空闲轮询与离屏资源仍有优化空间 |
| `REQ-BGM-05` | 部分落地 | 可按专辑 / 珍藏设置播放队列并打开队列抽屉；无自定义歌单 CRUD、队列拖拽排序 / 移除或 M3U8 导入导出 |
| `REQ-BGM-06` | 部分落地 | 三语 / 双语歌词、时间戳解析、点击进度跳转、A-B 循环已落地；无拖拽 Seek、手动歌词偏移、Shift-JIS / GB18030 识别与 `<mm:ss.xx>` 增强解析 |
| `REQ-BGM-07` | 未落地 | 无桌面悬浮歌词窗、专辑主色氛围与 LRCLIB 在线歌词 |
| `REQ-ANI-01` | 已落地 | 防 DOM XSS、流式代理 4 MiB 分块、SSRF 逐跳校验、CORS 收敛、WebView2 导航 / 弹窗限制、切离番剧暂停保存 |
| `REQ-ANI-02` | 已落地 | 弹弹play 真实两步匹配、可选签名头、Canvas 轨道防重叠与 Seek 重建 |
| `REQ-ANI-03` | 部分落地 | 首条有效直链起播、后台补齐、8s 首帧看门狗、20s 起播预算、失败换源、同进度切源、快捷键 / 倍速 / 超分 / 比例 / 弹幕 / 截图 / 全屏已落地；无 5s 自动连播倒计时、PiP 与窄窗“更多”折叠 |
| `REQ-ANI-04` | 未落地 | 无番剧详情页；海报主点击直接进入放映室 |
| `REQ-ANI-05` | 部分落地 | 年份筛选、Bangumi UA、网络失败重试面板、规则源抽屉与 8 个默认源已落地；目录已支持短时 429/Retry-After 重试与慢查询拆页；无统一指数退避、分集超过 100 集分页、JST 深夜档映射 |
| `REQ-ANI-06` | 未落地 | 无搜索历史 / 清除按钮、Bangumi OAuth2 同步与更新角标 |
| `REQ-ANI-07` | 已落地 | 海报墙 `VirtualizingWrapPanel` + `Recycling`、图片 LRU 150、磁盘 200 MB / 14 天回收、海报 240 / Hero 720 解码尺寸、空闲 5 分钟回收 WebView2 |
| `REQ-ANI-08` | 未落地 | 播放内核仍为 WebView2，未接入 `libmpv` |

---

## 1. 产品定位、商业对标与核心 SLA 指标

### 1.1 产品定位与四馆商业对标

「映集（PrismShelf）」是面向 Windows 桌面的**二次元私人多媒体艺术馆**，将画集、轻小说、原声唱片与在线番剧四类高频消费整合于统一极净的「雅集流光」空间，并通过**本地原目录全程只读 + 跨馆伴读联动 + 极速响应**形成差异化壁垒。

| 业务馆 | 对标商业 / 标杆开源产品 | V009 核心补齐方向 |
| --- | --- | --- |
| **画集艺术室** | Eagle、Pixiv、Apple Photos、Wallpaper Engine | 万级图库秒开索引、光标居中真原图缩放、右键/拖拽/设桌面壁纸、多维排序筛选、自定义展架与本地元数据 |
| **轻小说文库** | 微信读书、Apple Books、Readest、Koodo Reader | 纯文 EPUB 放行、哈希去重、`foliate-js` 完整排版（`<ruby>` 注音 / 双栏 / 竖排）、划词批注与全文检索、TTS 听书 |
| **原声唱片馆** | Apple Music、Spotify、MusicBee、Dopamine | `NAudio` 真 Gapless 与全格式、单图混音白噪音、Windows SMTC 与任务栏控键、真实队列/歌单、多编码歌词与悬浮词 |
| **在线番剧放映馆** | Bilibili 番剧、Netflix Desktop、Kazumi、Animeko | 安全加固与流式代理、真弹弹play 弹幕、番剧详情页、流式竞速首帧、连播/快捷键完善、中期 `libmpv` + Anime4K |

### 1.2 量化性能与稳定性 SLA

| 指标 | 当前实测基线（V008→V009 过渡态） | V009 商业目标 SLA | 测量条件 |
| --- | --- | --- | --- |
| 冷启动首窗出现 | `1,359 ms` | **`< 500 ms`** | Release 单文件，空库/小库 |
| 首页可用时间 | `1,545 ms` | **`< 700 ms`** | 7 张图测试集，含首屏封面 |
| 空库/小库常驻内存 (WS) | `194.5 MB` | **`< 110 MB`** | 启动后仅浏览画集馆（未开 WebView2） |
| 画集冷扫（20,000 张图） | 预估 `15–45 s`（串行阻塞） | **`< 5 s` 且流式上墙** | NVMe SSD，并行扫描 + 首屏即显 |
| 画集增量重启（20,000 张图） | 全量重扫 | **`< 150 ms`** | SQLite 索引命中，仅校验变更 |
| 搜索打字响应延迟 | 预估 `60–180 ms`/键（UI 线程） | **`< 30 ms`** | 20,000 图防抖 + 后台检索 |
| 列表滚动帧率 | 无虚拟化/Standard 掉帧 | **稳锁 `60 fps+`** | 10k 图 / 500 书 / 5k 曲目连续快滚 |
| 空闲态后台 CPU | 4Hz/7s 定时器常驻空转 | **`< 1%`** | 静止无播放且非动画状态 |
| 文库启动（500 本 EPUB） | 预估 `15–40 s` + ~300MB 封面 | **`< 1 s`（缓存命中）** | 封面磁盘缓存 + 懒加载 |
| 原声启动（5,000 首曲目） | 假死 + 2GB+ 封面内存 | **`< 1 s`（缓存命中）** | SQLite 元数据缓存 + 虚拟化 |
| 番剧首帧起播 | 串行等 8 源 `10–30 s` | **`< 3 s`（首个可用源）** | 正常公网流式竞速 |
| 崩溃/数据安全性 | 无全局捕获；JSON 坏即清空 | **`0` 静默吞异常 / `0` 静默清空** | 全量异常落盘，损坏隔离备份 |

---

## 2. 跨模块平台与商业基础设施需求（`REQ-PLAT-*`）

### `REQ-PLAT-01` [P0] Win11 原生无框窗口、PerMonitorV2 DPI 与窗口位置记忆
- **现状痛点**：`AllowsTransparency="True" WindowStyle="None"` 禁用了 Win11 Snap Layouts、原生 DWM 圆角阴影和 Mica，且强制分层窗口合成拖慢滚动与 WebView2；缺 `app.manifest` 导致异 DPI 双屏拖动发糊；重启丢失窗口位置与最大化状态。
- **需求**：
  1. 移除 `AllowsTransparency="True"`，改用 `WindowStyle="SingleBorderWindow"` + `WindowChrome`（`GlassFrameThickness="-1"` 或 `1`，`CaptionHeight="54"`），实现 `WM_NCHITTEST` 返回 `HTMAXBUTTON` 恢复 **Windows 11 Snap Layouts**，调用 `DwmSetWindowAttribute` 启用圆角与可选 Mica/Acrylic 背景。
  2. 新增 `src/app.manifest` 声明 `<dpiAwareness>PerMonitorV2</dpiAwareness>`。
  3. 修正 `WM_GETMINMAXINFO` 正确设置最小追踪尺寸与自动隐藏任务栏边界。
  4. 在 `atelier.json` 持久化 `WindowPlacement`（`Left/Top/Width/Height/IsMaximized`），启动时按当前连接显示器工作区安全钳制，防止副屏拔出后窗体丢失在屏幕外。
- **验收**：最大化按钮悬停弹出 Win11 Snap Layouts；100%/150% 双屏间拖动文字与图像保持锐利；最大化不遮挡任务栏；重启恢复原尺寸位置。

### `REQ-PLAT-02` [P1] 单实例守护与系统托盘
- **需求**：
  1. 启动时通过命名 `Mutex` + `NamedPipe` 保证单实例；二次启动唤醒已有窗口至前台，并转发 `--dir` 或文件路径参数。
  2. 集成 `H.NotifyIcon.Wpf` 实现系统托盘图标；在「原声正在播放」或用户开启常驻时，点击关闭可最小化至托盘；托盘右键菜单提供「显示主窗 / 播停 / 上一曲 / 下一曲 / 退出」。
- **验收**：连续双击两次 exe 仅存单一进程且前台聚焦；关窗进入托盘后 BGM 不中断并可通过托盘切歌与彻底退出。

### `REQ-PLAT-03` [P0] 全局崩溃捕获、结构化日志与配置防损
- **需求**：
  1. 在 `App.xaml.cs` 挂载 `DispatcherUnhandledException`、`AppDomain.CurrentDomain.UnhandledException`、`TaskScheduler.UnobservedTaskException`。
  2. 接入 `Serilog.Sinks.File`（位于 `%LOCALAPPDATA%\PrismShelf\logs\`，按日滚动保留 14 天，单文件 ≤10MB），致命崩溃弹出友好恢复对话框（支持打开日志目录/重启应用）。
  3. `AtelierStore` 增加 `SchemaVersion`、写盘 `SemaphoreSlim` 互斥锁、原子覆盖前轮转 `atelier.json.bak`；读取遇 `JsonException` 时隔离原文件至 `atelier.corrupt.<timestamp>.json` 并 Toast 提示用户尝试恢复 `.bak`，**严禁静默返回空状态覆写原文件**。
- **验收**：人为破坏 `atelier.json` 后重启，原文件被保留为 `.corrupt.*` 且弹出提示，不发生无声清空；手动抛出未捕获异常可在 `logs/` 找到完整堆栈。

### `REQ-PLAT-04` [P0] 统一 Toast / Undo、Esc 栈、导航历史与焦点环
- **需求**：
  1. 封装窗口级统一非阻塞 `ToastHost` 服务（`Info / Success / Warning / Error` 四态 + 可选 `4.8s` Undo 撤销按钮 + 队列防重叠），替换各馆分散的状态条。
  2. 实现 [DESIGN.md](../DESIGN.md) 第 3.3 节规定的全局 7 层 `Esc` 栈，统一在窗口级 `PreviewKeyDown` 按 Z-Order 派发并归还焦点。
  3. 新增有界 `NavigationHistory` 服务（上限 50 条），绑定 `Alt+Left/Right` 与鼠标侧键 `XButton1/XButton2` 实现跨馆/详情/章节前进后退。
  4. 按 `?` 或 `F1` 弹出快捷键速查浮层（分画集 / 文库 / 原声 / 番剧 / 全局 5 栏）。
  5. 为所有无默认焦点框的控件补齐统一 `AtelierFocusVisual` 键盘焦点环。
- **验收**：纯键盘 `Tab` 可清晰追踪全站焦点；各模块删除/取消收藏/取消追番均弹出带撤销的统一 Toast；`Esc` 在任何叠加层下逐层退出不漏接。

### `REQ-PLAT-05` [P1] 跨馆 `Ctrl+K` 命令面板
- **需求**：将 `Ctrl+K` 升级为全局居中浮层**命令面板**，实时聚合检索：画集作品/系列/画师、文库书籍、原声专辑/曲目、在线番剧（若已拉取/追番），并支持 `>` 命令前缀（`> 切换晴空/星夜`、`> 打开设置中心`、`> 清理缩略图缓存`、`> 刷新当前目录`、`> 打开日志目录`）。`Ctrl+F` 保留为当前页面本地筛选框聚焦。
- **验收**：在文库页面按 `Ctrl+K` 可搜出原声曲目并回车直接跳转播放；输入 `> 设置` 回车直达设置中心。

### `REQ-PLAT-06` [P1] 独立「设置中心」路由
- **需求**：在左侧浮岛导轨底部新增齿轮按钮 `RailSettingsBtn`，提供独立设置页，含 5 大分组：
  1. **外观**：主题模式（跟随 Windows 系统 / 晴空素笺 / 星夜暗房）、强调色预设（雅蓝 / 绯樱 / 松青 / 琥珀 / 暮紫）、可选 Win11 Mica 材质开关、动效减弱开关。
  2. **存储与缓存**：实时扫描展示 `atelier-thumbs`、`anime-cache`、`webview2-data`、`novels/epub`、`logs`、`prism.db` 磁盘占用，提供分项一键清理与「打开数据目录」。
  3. **网络与代理**：支持系统默认 / HTTP / SOCKS5 代理配置与连通性测试，统一注入 Bangumi、番剧代理、弹弹play 与文库在线导入客户端。
  4. **行为与快捷键**：默认启动馆（上次离开 / 画集 / 文库 / 原声 / 番剧）、关闭按钮行为（退出 / 最小化到托盘）、开机自启、快捷键速查入口。
  5. **关于与更新**：版本号、开源组件许可清单（含 OFL / MIT / LGPL 声明）、基于 `Velopack` 的检查更新与增量更新入口。
- **验收**：切换 Windows 系统深浅色时应用自动跟随；一键清理缩略图缓存后占用体积归零且不影响用户收藏；代理配置对 Bangumi 请求即时生效。

### `REQ-PLAT-07` [P0] 冷启动加速与空转定时器清零
- **需求**：`BgmView`、`AnimeView`、`FufuLottieView`（内含 `SKElement`）改为**惰性实例化**（首次切入/可见时创建），避免启动期加载 9.2MB 原生 `libSkiaSharp.dll` 与初始化音视频控制器；`FufuLottieView` 在 `Unloaded` 时释放 `Skottie.Animation` 原生对象；`AtelierHero` 切幕定时器与 `AudioPlaybackController` 轮询定时器在不可见/未播放时立即停止。
- **验收**：冷启首窗 `< 500ms`，空库 WS `< 110MB`；停留在画集首页静止 10 秒 CPU `< 1%`。

### `REQ-PLAT-08` [P2] 首次运行 4 馆轻引导
- **需求**：首次启动（`!HasOnboarded`）展示可一键跳过的 4 馆快速配置卡片（画集目录 / EPUB 目录 / 原声目录 / 番剧社区源订阅），引导用户认知完整四馆能力，替代仅提示选择画集文件夹的空白卡。
- **验收**：全新 `PRISMSHELF_DATA` 启动出现 4 馆引导，跳过后不再弹出且可从设置中心重新查看。

---

## 3. 画集艺术室需求（`REQ-GAL-*`）

### `REQ-GAL-01` [P0] 大库 SQLite 增量索引、并行流式扫描与目录监听
- 基于 `prism.db` 按 `(FilePath, FileSize, LastWriteUtc)` 缓存尺寸、格式、主色、标签、评分、EXIF；冷扫改 `Parallel.ForEachAsync` 分批 `IProgress` 流式上墙并显示 `已扫描 X / Y`；接入防抖 `FileSystemWatcher` 自动同步源目录新增/删除/重命名。
- **验收**：20,000 张图冷扫 `< 5s` 且 1 秒内首屏可见；重启增量校验 `< 150ms`；外部复制新图进入图库后 2 秒内自动出现。

### `REQ-GAL-02` [P0] 虚拟化、多布局切换、密度滑块与平滑滚动
- 列表统一启用 `VirtualizationMode="Recycling"` + `VirtualizingWrapPanel` + `ObservableCollection` 增量追加（严禁加载更多时重置整表 `ItemsSource`）；收藏页与典藏详情页同样分页/虚拟化。
- 提供卡片密度滑块（列宽 `140–360px`）与 4 种布局切换：**分镜墙** / **等高流 (Justified)** / **瀑布流 (Masonry)** / **规整方格**；封装阻尼惯性平滑滚轮滚动器。
- **验收**：万级图库连续快速滚动无销毁/重建卡顿，切换布局与拖动密度滑块即时重排。

### `REQ-GAL-03` [P1] 缩略图分档、去重、磁盘 LRU 与现代格式动图
- 按实际槽位 `DIP × DPI` 细分为 `360 / 720 / 1280` 三档，避免 `ModuleManga` 过度解码 `1600px` 挤爆内存；增加 `ConcurrentDictionary` 并发请求去重；`atelier-thumbs` 设定 `2GB` LRU 上限自动后台清理；`AtelierCollectionCard` 改 `Task.WhenAll` 并行加载三图。
- 复用 `SkiaSharp` 支持 WebP / AVIF / HEIC 解码，引入 `XamlAnimatedGif`（或 Skia 帧驱动）支持动图真播放。
- **验收**：同一缩略图并发请求只解码一次；缓存超限自动回收最旧副本；WebP/GIF 正常显示与播放。

### `REQ-GAL-04` [P0] Lightbox 专业鉴赏升级
- 用 `MatrixTransform` 实现**以光标为中心**的滚轮无级缩放（`0.25x–8x`）+ 惯性平移 + 缩放倍率胶囊；`Z` 键切至**真 1:1 原分辨率**（取消 `FullAsync` `3200px` 硬截断）；新增 `R` 旋转、`H` 水平镜像、`Space` 幻灯片自动放映（默认 5s 间隔可调）。
- 右侧信息卡显示**真实文件名**（不再三重重复系列名），无标签/无参数时自动折叠空区消除大段留白；缩略带统一 V009 视觉并修正 `4px` 圆角裁穿 Bug。
- **验收**：4K/8K 图片 1:1 模式可查看到原始像素；滚轮在边角滚动时缩放锚点稳定在光标处；无标签图片右侧卡排版紧凑。

### `REQ-GAL-05` [P0] 右键菜单、拖拽进出、多选批量与网格键盘导航
- 为 `PieceTile` 与 `Lightbox` 增加统一 `ContextMenu`（复制图像、复制路径、打开方式、设为 Windows 桌面壁纸、定位文件、加入/移出展架、查看元信息）。
- 主窗口开启 `AllowDrop="True"` 支持拖入文件夹直接打开；`PieceTile` 支持 `DragDrop.DoDragDrop(DataFormats.FileDrop)` 拖出至外部软件（Photoshop / 微信 / Discord）。
- 支持 `Ctrl / Shift` 多选与底部浮动批量操作条（批量收藏 / 归类展架 / 导出复制）；网格内 `↑↓←→` 空间导航，`Home / End` 绑定当前活跃滚动容器。
- **验收**：可从画墙直接拖图进外部聊天/修图软件；选中 10 张图可一键批量归入展架。

### `REQ-GAL-06` [P0] 设为 Windows 桌面壁纸
- 在详情页与右键菜单新增「设为桌面壁纸」；通过 `IDesktopWallpaper` COM 接口（回退 `SystemParametersInfo`）支持多显示器独立设置及「填充 / 适应 / 跨屏 / 居中」模式选择。
- **验收**：点击后 Windows 桌面壁纸即时切换并弹出成功 Toast。

### `REQ-GAL-07` [P1] 排序、多维筛选、本地标签评分与 AI Prompt 读取
- 排序下拉：评分、修改时间、分辨率、文件大小、文件名、随机。
- 筛选条：横屏 / 竖屏 / 方图 / 超宽屏、4K+、文件格式（PNG/JPG/WebP/GIF）、主色调色板（扫描时 16×16 降采样提取）。
- 在 `prism.db` 维护只读覆盖层：用户自定义标签、1–5 星评分、备注（不改原图文件）；详情页解析 EXIF 与 PNG `tEXt/iTXt`（Stable Diffusion / ComfyUI prompt）并支持一键复制。
- 集成 `CoenM.ImageHash`（dHash/pHash）提供**相似/重复图检测与清理工具**（移入回收站前二次确认，绝不静默硬删）。
- **验收**：纯本地无 `manifest.jsonl` 图库仍可按分辨率/比例/主色筛选，并可手动打标供灵感探索页使用；含 SD metadata 的 PNG 可一键复制 Prompt。

### `REQ-GAL-08` [P1] 自定义展架 CRUD、多展架归属与搜索修复
- 展架升级为可变集合 `List<ShelfDef>`，支持新建 / 重命名 / 删除自定义展架（内置 3 个默认展架保留），单图支持**同时归属多个展架**（向后兼容旧 `atelier.json` 单值 `Shelves` 字典）。
- 修复 `AtelierWindow.Search.cs` 中 `"\u0000loose"` 乱码与搜索零防抖（加 `120ms` 防抖 + 后台检索 + 倒排索引）；`AtelierStore.Favorites` 维护 `HashSet<string>` 并以弱事件更新 UI，彻底移除点红心时的全窗口视觉树遍历。
- **验收**：同一幅画可同时出现在「壁纸候选」与「构图灵感」；搜索散图不再出现乱码字符。

---

## 4. 轻小说文库需求（`REQ-NOV-*`）

### `REQ-NOV-01` [P0] 纯文字 EPUB 放行与内容哈希去重
- 本地导入 `CopyAsync` 改为 `requireIllustrated: false`，仅校验 OPF / Spine 完整性（不再强拒无插画纯文字 EPUB 与本仓 `EpubWriter` 生成书籍）。
- 书库合并与 `AtelierStore` 进度/收藏主键升级为**内容哈希/快速指纹**（保留旧路径键迁移兼容），彻底解决托管目录与自选目录同时存在同一本书时的双份显示（如两本《雨棚下》）与进度割裂。同名多卷书在副标题自动追加文件名差异段，书名改为最多 2 行换行。
- **验收**：导入纯文字 EPUB 成功上架；同一本书同时存在于托管目录与外部目录时仅展示 1 张卡片且进度互通。

### `REQ-NOV-02` [P0] 书架性能重构与滚轮修复
- 建立书架元数据与封面缩略磁盘缓存（写入 `prism.db` 与封面缓存目录），按需异步懒加载封面，冷扫改限流并发。
- 真正清空隐藏视图的 `ItemsSource`（修复同时绑定封面墙与书脊表导致双倍视觉树的 Bug）；书架双视图接入 `VirtualizingWrapPanel` / 虚拟化 `ListView`；搜索加 `150ms` 防抖。
- 修复 `NovelRecentStrip` 劫持垂直滚轮（仅 `Shift+Wheel` 或横向拖动时横向滚动）。
- **验收**：500 本 EPUB 缓存命中后 `< 1s` 呈现；鼠标悬停最近阅读带时可正常上下滚书架。

### `REQ-NOV-03` [P1] 书库管理增强（排序、状态、拖拽、TXT/PDF、删书、统计）
- 新增排序下拉（最近阅读 / 添加时间 / 书名 / 作者 / 阅读进度）与阅读状态胶囊（全部 / 未读 / 在读 / 已读完）。
- 主窗支持批量拖入 `.epub`、`.txt`（自动正则分章复用 `EpubWriter` 转托管 EPUB）、`.pdf`（托管由 WebView2 PDF.js 展示）。
- 书卡右键菜单：编辑元数据与封面（写入本地覆盖层）、标记已读完、重置进度、在资源管理器显示、从托管库删除（带确认与撤销保护）；记录每本书累计阅读时长。
- **验收**：拖入一本 UTF-8/GBK TXT 自动分章上架可正常阅读；可自定义修改书名/作者/封面并持久化。

### `REQ-NOV-04` [P0/P1] 阅读器排版内核升级：WebView2 + `foliate-js`
- **架构选型**：复用项目已引入的 `Microsoft.Web.WebView2`，内置开源 MIT 的 **`foliate-js`**（Readest 同源核心），保留现有 WPF 工具栏与 `paper / sage / night` 三套表里统一纸感主题联动。
- **消除视觉冗余**：合并阅读器模式下的顶部 `44px` 空窗控条，将窗控三钮并入阅读器单行顶栏右侧，释放垂直阅读空间。
- **核心能力**：完整 EPUB3 / CSS 排版、日轻核心 **`<ruby><rt>` 注音**与行内富文本（粗/斜/上标/表格）、脚注原地弹窗、**单栏纵向滚动 / 宽屏双栏跨页仿真 / 日版竖排（`vertical-rl`）**三种版式一键切换。
- **过渡期兜底**：若 Sprint 1 暂未切入 `foliate-js`，须先修纯 WPF 阅读器的 ZIP 会话复用、64MB 插画 LRU、预设插画宽高防跳动及单屏章 `fraction = 1.0` Bug。
- **验收**：打开含 `<ruby>` 注音和脚注的日轻 EPUB 正常显示上标注音与脚注弹窗；宽屏切换双栏跨页与竖排渲染正确无截断。

### `REQ-NOV-05` [P1] 排版自由度、全书进度与预计时长
- 提供字族选择（内置思源宋体 + 系统黑体/楷体/仿宋枚举）、中文 `2em` 首行缩进开关、段距、页宽/左右边距滑块、**相对倍率行距（`1.3x–2.2x`）**消除大字号滑块死区、自定义主题调色板（含纯黑 OLED）。
- 底栏展示**全书总进度 %** 与**预计剩余阅读时间**（按 ~450 字/分钟估算），单屏可读短章进度计 `100%` 保证读毕达全书 `100%`。
- **验收**：24px 字号下调节行距倍率实时生效；读完所有章节（含单屏短后记）显示 `100%`。

### `REQ-NOV-06` [P1] 主动阅读：划词批注、书签、全文检索与查词
- 支持正文划词选中与复制；划线多色高亮、写想法笔记、添加当前位置书签（按书 SHA-256 与 CFI 锚点写入 `prism.db`）；侧栏升级为「目录 / 书签 / 笔记」三 Tab（支持导出 Markdown 笔记）。
- 绑定 `Ctrl+F` 支持书内跨章全文检索与高亮跳转；划词浮动菜单集成「复制 / 高亮 / 笔记 / 查词（本地/在线词典入口）」。
- **验收**：划词高亮与笔记重启后仍在原句精确还原；`Ctrl+F` 可搜出跨章角色出场并点击直达。

### `REQ-NOV-07` [P2] TTS 听书、自动滚屏与完整快捷键
- 接入 Windows 原生 `Windows.Media.SpeechSynthesis` TTS 朗读（语速/音色可选）与平滑自动滚屏。
- 补齐 `Space / Shift+Space / PageUp / PageDown / Home / End / F11 全屏 / Ctrl++/-` 快捷键与左中右点击翻页热区；点击工具栏后自动归还阅读区键盘焦点。
- **验收**：按 `Space` 顺畅翻页不丢焦点；`F11` 进入真全屏阅读。

---

## 5. 原声唱片馆需求（`REQ-BGM-*`）

### `REQ-BGM-01` [P0/P1] 音频引擎换代：`NAudio` + `ATL.NET`
- **引擎替换**：引入 `NAudio`（MIT，`WasapiOut` + `NAudio.Vorbis` + `MediaFoundation`）替代 WPF `MediaPlayer`，引入 `z440/atldotnet`（`ATL.NET`，MIT）替代残缺自研标签解析。
- **能力清单**：全格式播放（FLAC / WAV / MP3 / M4A / AAC / OGG / Opus / ALAC）；**真 Gapless 无缝联奏**（双缓冲预加载下一轨 PCM）；可配 Crossfade（`0–8s`）；播停 `50ms` 微淡出消除爆音；对数音量曲线（`Math.Pow(v/100.0, 2.5)`）；精确 VBR MP3 时长解析；读取 `DISCNUMBER`/`TPOS` 分碟排序；音频输出设备选择器（WASAPI 共享/独占）；ReplayGain 响度均衡与 10 段均衡器（EQ）。
- **验收**：连续播放 Live/OST 联奏曲目无 200ms 断音；M4A/OGG/Opus 标签与内嵌封面完整读取；多碟专辑曲序不交错。

### `REQ-BGM-02` [P1] 单音频图氛围白噪音混音
- 废除 6 个独立 `MediaPlayer` 播 6 秒 WAV 的实现，将 6 路氛围白噪音并入 `NAudio` 主音频图的 `MixingSampleProvider`（48kHz 立体声无缝环形缓冲），彻底消除每 6 秒停顿与首尾衔接爆音；修复定时休眠 `PauseAll()` 后 UI 开关未同步置 `false` 的 Bug。
- **验收**：开启细雨+壁炉连续播放 1 分钟无周期性停顿或爆音；休眠倒计时结束时界面开关同步关闭。

### `REQ-BGM-03` [P0/P1] Windows 系统集成（SMTC + 任务栏 + 断点续播）
- `TargetFramework` 升级至 `net8.0-windows10.0.19041.0`，接入原生 **`SystemMediaTransportControls` (SMTC)**：同步歌名/歌手/专辑/封面流与播停/上下曲/进度状态，响应硬件媒体键与蓝牙耳机触控。
- 添加 `<Window.TaskbarItemInfo>` 绑定上/播停/下 `ThumbButtonInfo` 与播放进度条；支持可选 `RegisterHotKey` 全局快捷键。
- 实现真正的**断点续播**：在 `AudioPreferences` 新增 `LastPositionSeconds`，启动重载曲库后恢复上次曲目并定位至断点（默认暂停待播）。
- **验收**：Win11 音量浮层与锁屏正确显示当前播放封面与控制键；重启应用停留在上次退出时的曲目与秒数。

### `REQ-BGM-04` [P0] 性能止血与曲库增量缓存
- `AtelierStore.AudioSettings` 移除 getter 内重复 `Normalize()`，内存维护 `HashSet<string>` 收藏实现 `O(1)` 查询；音量与氛围滑块写盘加 `400ms` 防抖。
- 曲库元数据与封面索引落入 `prism.db` + 磁盘缩略缓存，配合 `FileSystemWatcher` 自动增量同步；全列表（专辑墙/曲目/珍藏/队列）启用 UI 虚拟化。
- 播放停止且无休眠计时时停止轮询 `DispatcherTimer`；歌词高亮画刷提为静态 `.Freeze()` 常量；黑胶暂停再播延续当前旋转角度（不再硬跳回 `0°`）；全屏歌词页柔焦背景改后台 64×64 降采样高斯模糊冻结位图（移除实时 `BlurEffect Radius="44"`）。
- **验收**：拖音量滑块 2 秒内写盘 ≤ 5 次；黑胶暂停 3 秒再续播从停顿角度平滑旋转；5,000 首曲库切页无卡顿。

### `REQ-BGM-05` [P1] 真实播放队列、自定义歌单与播放历史
- 修复 `OpenQueueClick` 错读全库 `collection.Tracks` 的 Bug，绑定真实播放队列快照并支持「下一首播放 / 加入队列 / 拖拽排序 / 移除 / 清空」。
- 支持自定义歌单 CRUD（创建/重命名/删除/曲目增删排序/M3U8 导入导出）与最近播放历史。
- **验收**：点击「全部播放珍藏」后打开队列抽屉仅显示珍藏曲目；拖拽调整队列顺序后下一首按新顺序播放。

### `REQ-BGM-06` [P1] 进度交互与歌词专业化
- 进度条支持**鼠标按住拖拽 Seek** + 悬停时间预览气泡；音量区支持鼠标滚轮调节；放开全屏歌词页 `Space` 播停与 `←/→` 快进退、`↑/↓` 调音。
- 歌词自动识别 UTF-8 / UTF-16 / Shift-JIS / GB18030 编码；支持 `[offset:]` 与用户手动 `±0.5s` 偏移（按曲目持久化）；解析增强型逐字时间戳 `<mm:ss.xx>`（至少不裸露标签，支持卡拉 OK 进度高亮）；`300ms CubicEaseOut` 缓动滚动 + 手滚 3 秒防抢占与「定位当前行」按钮 + 上下边缘渐变渐隐。
- **验收**：日文 Shift-JIS `.lrc` 无乱码；拖动进度条实时预览并精准跳转；手滚查阅后面歌词时不会瞬间被下一句强行拽回。

### `REQ-BGM-07` [P2] 专辑主色氛围、桌面悬浮歌词与自适应列数
- 提取当前专辑封面主色调动态驱动全屏歌词页渐变氛围背景；新增可置顶、可锁定鼠标穿透（`WS_EX_TRANSPARENT`）的 `DesktopLyricsWindow` 桌面悬浮歌词窗；可选接入 LRCLIB 在线歌词检索；专辑墙按窗口宽度响应式调整列数。
- **验收**：不同专辑切歌时歌词页背景色自然过渡；桌面悬浮歌词锁定后鼠标可直接穿透点击下方软件。

---

## 6. 在线番剧放映馆需求（`REQ-ANI-*`）

### `REQ-ANI-01` [P0] 安全漏洞修补、流式代理与音轨防泄漏
- **防 DOM XSS**：`renderQualityMenu()` 改用 `document.createElement` + `textContent`，禁止将远程规则源返回的 `label` 拼入 `innerHTML`。
- **流式防 OOM & 防 SSRF 代理**：`/media-proxy` 与 `/hls-proxy` 改用流式转发（`ReadAsStreamAsync` + 分块 `206 Partial Content`，单次上限 4MB），彻底消灭整文件 `ReadAsByteArrayAsync()` 导致的超时/OOM；透传规则源声明的 `Headers`（`Referer`/`Origin`）；校验解析后的目标 IP，**拒绝 loopback / 私网 / link-local 地址**；CORS 收敛为 `https://player.local`。
- **WebView2 沙箱**：拦截 `NewWindowRequested`（`e.Handled = true`）与顶层非 `player.local` 导航；`<iframe id="web">` 添加 `sandbox="allow-scripts allow-same-origin allow-forms"`。
- **切 Tab 暂停**：离开 `GalleryRoute.Anime` 时立即调用 `OnRouteDeactivated()` 暂停视频并保存进度（若用户显式选择画中画则转小窗）。
- **验收**：恶意 `label` 不执行 JS；代理访问 `http://127.0.0.1` 返回 403；直链 800MB MP4 首帧正常且内存平稳；播放中切回画集立即静音暂停并保存断点。

### `REQ-ANI-02` [P0] 真实弹弹play 弹幕集成与防重叠渲染
- 替换不存在的 `api.dandanplay.net/api/v2/comment/search` 端点，接入真实两步匹配流程（`/api/v2/search/episodes` 取 `episodeId` → `/api/v2/comment/{episodeId}?withRelated=true`，支持配置弹幕源/自填凭据或社区代理）。
- 正确解析 `p` 字段中的 `time,mode,colorDecimal`，改用固定轨道碰撞检测（Canvas 渲染），并在 `seeked` 时清空并重建当前时间窗弹幕队列。
- **验收**：回拖进度条后同一时间点弹幕重新正常飘过且无大量重叠。

### `REQ-ANI-03` [P1] 源站流式竞速、播控微交互与窄窗适配
- 源站解析改 `IAsyncEnumerable`/Channel 流式竞速，**首个可用源立即起播**，其余源后台补齐供切换。
- 修复 `NextEpisodeClick` 夹紧至默认 12 集问题（改取 `Math.Max(Episodes.Count, TotalEpisodes)` 并允许试探）；新增 **5s 自动连播倒计时浮层**、**断点续播提示条**（含「从头播放」）、**音量/静音/弹幕样式持久化**、**WPF 层 `PreviewKeyDown` 转发快捷键**（解决点右侧面板后快捷键失灵）、双击全屏 `220ms` 防抖、带深色半透底衬的高对比度胶囊 OSD、置顶画中画（PiP）以及 `<640px` 窄窗底栏折叠“更多”菜单。
- **验收**：首帧不再被单个慢源卡死 10–30s；点击右侧选集栏后按空格仍可播停；960px 窄窗下播放底栏无溢出裁切。

### `REQ-ANI-04` [P1] 新增番剧详情页
- 卡片主点击不再直接跳入播放器，而是进入 **`AnimeDetailView` 详情页**（调用 `/v0/subjects/{id}`、`/relations`、`/persons`），展示完整简介（解除 64 字硬截断）、评分分布、Staff/声优表、关联前作/续作/剧场版、完整分集列表及单集标题/放送日。卡片悬停快捷播放图标直达续播。
- **验收**：点击海报可查看完整简介与关联续作，点分集或主播放按钮进入放映室。

### `REQ-ANI-05` [P1] Bangumi 目录修正、网络健壮性与合规订阅引导
- 动态推断连载/已完结状态（修正有集数有评分的热播新番误标「已完结」）；分集拉取支持分页突破 100 集限制；年份筛选与「最近开播」按当前日期动态生成；放送表支持 JST (UTC+9) 深夜档逻辑。
- 规范 Bangumi `User-Agent`；统一封装指数退避与 `429 Retry-After` 限流重试；严格区分 `NetworkError`（带重试按钮）与 `EmptyResult`；修复多源并发写 `source.LatencyMs` 的数据竞争。
- **合规演进**：客户端不再硬编码 8 个第三方采集站域名（保留导入与解析能力），首次进入通过「导入社区规则订阅」引导用户自主管理规则源，并附来源免责声明。
- **验收**：超过 100 集番剧完整显示所有分集；断网无缓存时展示明确网络错误与重试按钮。

### `REQ-ANI-06` [P2] 搜索体验、Bangumi OAuth 同步与更新角标
- 搜索框内置一键清除 `×` 按钮与最近 10 条历史记录。
- 规划 Bangumi OAuth2 登录，实现收藏与看番进度双向点格子同步；启动检测已追番剧新集数并展示 `+N` 角标。
- **验收**：清除按钮与历史下拉可用；已追番更新后在追番页与导轨显示未看角标。

### `REQ-ANI-07` [P0] 海报墙虚拟化、图片缓存上限与 WebView2 生命周期
- `CatalogPosterGrid` 切换为 `VirtualizingWrapPanel` 并对 `RectangleGeometry` 调用 `.Freeze()`。
- `BangumiCatalogClient.memoryImages` 改定容 LRU（上限 `150` 张）；磁盘缓存 `anime-cache` 增加启动异步清理（上限 `200MB` / `14 天`）；修复 `inflightImages` 首调用方取消传染导致并发封面返回 `null` 的 Bug。
- 区分海报（`240px`）与 Hero（`720px`）解码尺寸；约束 WebGL2 超分画布不超过 `stageW * devicePixelRatio`；离开番剧页空闲超过 `5` 分钟后自动回收 WebView2 进程释放 150–300MB 内存。
- **验收**：连续无限滚动至 200+ 部内存保持平稳不线性飙升；切换筛选不中断其他可见海报加载。

### `REQ-ANI-08` [P2] 直链播放内核中期演进（`libmpv`）
- 抽象 `IAnimePlaybackBackend`，直链流（HLS / MP4 / MKV）中期演进至 **`libmpv`（`Flyleaf` / `Mpv.NET` + Direct3D SwapChain）**，彻底消除 WebView2 Airspace 遮挡与本地 CORS 代理，原生硬解 10-bit HEVC、支持 ASS/SSA 特效字幕、HDR 色调映射与正版多 Pass **Anime4K** 着色器。WebView2 仅保留作网页内嵌源兜底。
- **验收**：在无本地代理条件下硬解 10-bit HEVC + ASS 字幕并挂载 Anime4K 着色器，WPF 浮层抽屉可直接叠在视频之上无需隐藏 HWND。

---

## 7. 优先级汇总与阶段验收映射

| 阶段 | 包含需求 | 退出门槛 |
| --- | --- | --- |
| **Sprint 1 · 止血、安全与丝滑地基** | `REQ-PLAT-01/03/04/07`、`REQ-GAL-02(基础虚拟化)/08(修复)`、`REQ-NOV-01/02`、`REQ-BGM-03(续播)/04`、`REQ-ANI-01/02/07` + [DESIGN.md](../DESIGN.md) 第 1.2 节清旧 | 全部 P0 缺陷与安全漏洞清零；冷启 `< 500ms`；全量回归脚本退出码 `0` |
| **Sprint 2 · 商业级核心体验跃升** | `REQ-GAL-01/02/03/04/05/06/07/08`、`REQ-NOV-03/04/05/06`、`REQ-BGM-01/02/03/05/06`、`REQ-ANI-03/04/05` | 四馆核心对标功能闭环达成；SQLite 统一索引与 `foliate-js` / `NAudio` / SMTC 稳定运行 |
| **Sprint 3 · 商业化完整度与护城河** | `REQ-PLAT-02/05/06/08`、`REQ-NOV-07`、`REQ-BGM-07`、`REQ-ANI-06/08`、相似图查重 | 独立设置中心、跨馆命令面板、系统托盘、`Velopack` 自动更新、`libmpv` 与 OAuth 生态就绪 |
