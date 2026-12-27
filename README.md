# 映集 · Sakura Gallery

![平台](https://img.shields.io/badge/platform-Windows%20x64-0078D6)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4)
![版本](https://img.shields.io/badge/version-5.0.0-FB7299)
![设计](https://img.shields.io/badge/design-V009%20Atelier%20Flow-2F5CE0)

映集是 Windows 桌面上的二次元画集艺术室、轻小说私人文库、原声唱片馆与在线番剧放映馆。当前分支采用 **V009 · 雅集流光（Atelier Flow）** 设计：温润宣纸底与星夜暗房双外观、`1px` 发丝线、柔和圆角与原生 `WindowChrome` 无框壳体。项目按分支管理版本，本分支只保留当前版本的代码、设计与回归证据。

![展厅首页](design/versions/V009-atelier-flow/P01-exhibition/r01/screen.png)

## 功能特性

### 画集艺术室

- 四个路由：**展厅**（40/60 Hero 扉页、策展主题带、交错画框墙 / 斜切透卡墙、每批 56 幅增量展开、随机换展）、**典藏目录**（类型筛选、三图拼贴目录卡、系列详情钻取）、**我的收藏**（全部珍藏 + 本命精选 / 壁纸候选 / 构图灵感三大默认展架，支持新建与删除自定义展架、单图多展架归属）、**灵感探索**（评分优先 / 最新修改 / 分辨率 / 文件名排序，以及横竖比例、4K+、PNG / JPG / WebP / GIF 筛选、画师索引与双层视觉标签）。
- 左侧 `82px` 浮岛导轨与 `54px` 通栏无框页眉；`Ctrl+K` 120ms 防抖实时下拉搜索，`Ctrl+O` 收藏空间与图源抽屉，`F1` / `?` 快捷键速查，`Alt+←/→` 与鼠标侧键前进后退，`Home/End` 回到顶部或底部。
- 画片支持统一右键菜单、拖入文件夹切换图源、拖出图片到外部应用、`SmoothScroll` 平滑滚动；画集扫描接入 SQLite `gallery_items`（并行解码增量缓存、`已扫描 X / Y` 进度）与 500ms 防抖目录监听，缩略图按 `360 / 720 / 1280` 三档缓存，支持 SkiaSharp 现代格式降级与磁盘 2 GiB LRU（内存 320 MiB）。
- 晴空（宣纸白）与星夜（暗房蓝黑）双外观持久化；源图库全程只读。

### 嵌入式壁纸详情页

- 顶栏与左轨常驻，左画框、右信息卡、底部每组最多 5 张「同组画作」缩略带；单张作品自动收起翻页与缩略带。
- 支持 `←/→` 翻图、光标居中滚轮无级缩放（`0.25×–8×`）、`Z` 切换真 1:1 原像素并拖拽平移、`R` 旋转、`H` 水平镜像、`Space` 5 秒幻灯片、`I` 切换信息卡、`F` 收藏、多展架归属、GIF 动图播放、PNG AI Prompt（Stable Diffusion / ComfyUI / NovelAI）与 EXIF 摘要复制、真实文件名展示、标签直达探索、定位文件、设为文库壁纸与设为 Windows 桌面壁纸；返回恢复原滚动位置。

### 轻小说文库与阅读器

- **书海**合并托管目录（`novels/epub`）与自选只读目录顶层 EPUB，按 SHA-256 内容去重；复用 SQLite `novel_books` 与磁盘封面缓存，接入 500ms 防抖目录监听，支持书名 / 作者筛选、封面精装墙 / 书脊目录表双视图、最多 12 本手风琴「最近阅读」与 `100px` 窗景壁纸横幅。
- **珍藏**按用户自定义分组排列大封面，留空归入「未分组」且排末尾，可编辑分组或移出珍藏；数据写入 `atelier.json`，进度与珍藏键优先使用 `sha256:` 内容指纹并兼容旧路径键。
- 支持本地 EPUB 导入（允许纯文字 / 无封面，但须含可读章节并保持 OPF / Spine 完整）与轻之国度单本书籍页公开 `.epub` 链接导入；失败或取消不发布半成品。
- 内置原生 WPF 流式阅读器：按书脊区间解析长章（首屏先显、视口复用行控件、插画按需载入），支持目录、左右键切章、插画放大灯箱、专注模式、字号（15–24）与行距（28–46）、续读定位，以及独立于艺术室的**素笺 / 松烟 / 星夜**三套纸感外观（持久化到 `PaperTheme`，兼容旧 `NightMode`）。

### 原声唱片馆

- 四个子路由：**唱片架**（40/60 CD 侧标与旋转唱片盘扉页、伴读情绪筛选条、唱片墙、当前专辑曲目清单与 6 路氛围白噪音快捷卡）、**专辑库**、**珍藏歌单**（红心曲目清单与全部播放）、**作曲家索引**。
- 首次切入时惰性只读扫描本地原声目录，基于 `ATL.NET` 解析 FLAC / WAV / MP3 / M4A / AAC / OGG / Opus / WMA / ALAC / AIFF（并补充 WAV `LIST/INFO` 标签），读取多碟排序、ReplayGain、内嵌封面与同名 `.lrc` 歌词；复用 SQLite `audio_tracks` 与 `audio-covers` 缓存并接入目录监听，全程不改写原目录。
- 底部 `70px` 播控坞采用统一 **NAudio 48kHz / 2ch / IEEE Float** 单混音图：后台预加载与无缝切曲、0–8 秒等功率交叉淡入、ReplayGain 防削波、10 段参量 EQ（31Hz–16kHz ±12dB）、对数音量与 50ms 淡入淡出防爆音、软削波限制器、`WasapiOut` 共享 / 独占热切换（无声卡时降级虚拟时钟）；6 路氛围白噪音为纯内存 12 秒 Hann 窗闭环合成，定时休眠前平滑淡出并同步归零开关。
- 支持红心收藏、循环 / 单曲 / 随机模式、A-B 区间循环、曲目清单 / 歌词页点击跳转、双语歌词切换、播放队列抽屉与定时休眠；接入 Windows SMTC 与任务栏三键。偏好持久化至 `atelier.json` 的 `Audio` 节点（含输出设备、独占、交叉淡入、ReplayGain、EQ、播放位置与氛围通道）。
- 切至画集或文库时原声不中断，窗口底部悬浮非阻塞**跨馆伴读灵动胶囊**（番剧馆内自动隐藏）；番剧起播时自动暂停后台原声。

### 在线番剧放映馆

- 首次切入时惰性加载 **Bangumi 开放 API** 目录（放送表缓存 6 小时、搜索缓存 10 分钟，过期时先展示旧数据再后台刷新，`PRISMSHELF_ANIME_API_BASE` 可指向测试服务）；四个子路由：**推荐**（Hero 轮播、今日新番放送条、热门海报墙）、**全部番剧**（排序 / 地区 / 风格与版本 / 年份筛选、20 部一页、慢查询自动拆页、缓存更新与翻页可分别重试、320ms 防抖全网搜索）、**放送表**（周一至周日）、**追番**（全部 / 在看 / 想看 / 已看完状态筛选、续播进度、卡片一键切换状态、取消追番后 4.8 秒撤销）。
- 预置 8 个可管理的开源规则源（`giriGiriLove`、`次元城 cyfz`、`魔都动漫`、`非凡资源`、`红牛资源`、`金鹰资源`、`淘片资源`、`优质资源`），支持粘贴 MacCMS JSON API / Kazumi 规则 JSON 订阅与社区规则索引同步，可测速、启停与删除；源站规则全部保存在本机配置。打开源站抽屉 → **网络与代理**，可测试并保存系统默认、直连、HTTP 或 SOCKS5；显式代理默认覆盖目录、封面、弹幕和订阅，可另选源站解析及媒体。网页播放器仍使用 WebView2 网络设置。
- 在线放映室基于 `Microsoft.Web.WebView2` 与离线 `hls.min.js`，播放相关脚本已外置到 `src/Assets/Player/`。具备顶部 HUD、选集 / 切换资源双 Tab、首条匹配直链即播、后台补齐候选、切源保留进度、8 秒首帧看门狗与 20 秒自动起播总预算、跳过 OP（+85s）、±10s 按钮与 ±5s / Shift ±15s 键盘跳转、长按 `→` 临时 2×、0.5×–2× 倍速、HLS 多分辨率切换、WebGL2 GPU 超分（CAS / 动漫·均衡 / 动漫·极致）、画面比例、Canvas 轨道防重叠弹幕（真实两步弹弹play 匹配，可调不透明度 / 字号 / 区域）、影院全屏（`F` / 双击 / `Esc`）、无损 PNG 截图（`S`）。
- 内置本地 `/hls-proxy` 与 `/media-proxy`：仅允许公网 `http/https` 目标并逐跳校验重定向（拒绝回环与私网地址），4 MiB 分块流式转发与 `Range` / `206` 支持，白名单透传请求头，CORS 收敛至 `https://player.local`；WebView2 禁用新窗口并限制顶层导航。
- 打开规则源或主窗收藏抽屉时自动挂起隐藏 WebView2 画面（保留播放实例），切离番剧路由立即暂停并保存观看断点，空闲 5 分钟后回收 WebView2 进程。偏好持久化至 `atelier.json` 的 `Anime` 节点（规则源、追番、观看断点、弹幕 / 倍速 / 超分 / 画面比例 / 播放源偏好与弹幕接口凭据）。

> V009 规划中但当前尚未实现的能力（例如设置中心、系统托盘与单实例、跨馆命令面板、`foliate-js` 阅读器、自定义歌单与桌面歌词、番剧详情页与 `libmpv`、Bangumi OAuth2 等）统一记录在 [V009 PRD](docs/V009-PRD.md) 与 [架构拆分方案](docs/V009-ARCHITECTURE.md) 中，不代表现有功能。

## 界面预览

| 典藏目录 | 嵌入式壁纸详情页 |
| --- | --- |
| <img src="design/versions/V009-atelier-flow/P03-collections/r01/screen.png" width="420" alt="典藏目录"> | <img src="design/versions/V009-atelier-flow/P07-lightbox/r01/screen.png" width="420" alt="壁纸详情页"> |

![星夜外观](design/versions/V009-atelier-flow/P08-starlight-theme/r01/screen.png)

更多页面与逐页修订见[V009 设计归档](design/versions/V009-atelier-flow/README.md)，实机回归证据见[R001 证据](verify/evidence/V009-atelier-flow/R001/README.md)。

## 环境要求

- Windows 10 2004（Build 19041）及以上 / Windows 11（x64 桌面）
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)（框架依赖单文件发布）
- 在线番剧放映馆需要 WebView2 Runtime（Windows 11 通常已内置）
- 可选：本地只读画集目录（`manifest.jsonl` 或普通文件夹）、只读 EPUB 目录与只读原声目录

## 快速开始

```powershell
.\scripts\gallery.ps1
```

默认先发布当前源码到 `dist\atelier\映集.exe` 再启动画集艺术室；加 `-NoBuild` 跳过构建直接启动，加 `-Dir <目录>` 指定只读画集目录，加 `-Build` 仅构建发布物。

## 目录结构

| 路径 | 用途 |
| --- | --- |
| `src/App.xaml` / `src/App.xaml.cs` | WPF 应用入口、启动参数与全局日志挂载 |
| `src/Core/` | 跨馆基础设施：Serilog 日志、`WindowChromeService`、`DesktopWallpaperService`、SQLite `AppDatabase`、目录监听、`ToastHost`、`NavigationHistory`、`SmoothScroll`、快捷键速查 |
| `src/Features/Atelier/` | 画集艺术室：主壳体、四路由（`Gallery/`）、搜索、空间抽屉、详情页与缩略带、收藏与展架、缩略图缓存、Fufu 动效 |
| `src/Features/Novels/` | 轻小说书架、分组珍藏、EPUB 导入与原生 WPF 阅读器 |
| `src/Features/Reading/` | EPUB 容器解析、流式章节读取与图像读取核心 |
| `src/Features/Audio/` | 原声唱片馆：目录扫描、标签解析、播控器与 `Engine/`（NAudio 混音、氛围合成、SMTC） |
| `src/Features/Anime/` | 番剧目录与书架、Bangumi 客户端、多源引擎、HLS/媒体代理、弹弹play 客户端、WebView2 放映室 |
| `src/Assets/` | 应用图标、思源宋体（OFL）、默认文库壁纸、Fufu Lottie 动效与 `Player/` 离线播放器资源 |
| `scripts/gallery.ps1` | 唯一构建与启动入口 |
| `design/` | 当前分支设计版本（`V009-atelier-flow`）与原图清单 |
| `verify/` | 自动化桌面回归脚本 `verify-atelier.ps1` 与归档证据 |
| `dist/atelier/` | Windows x64 发布输出目录（不纳入版本库） |

## 本地数据

源画集目录、自选 EPUB 目录与本地原声目录全程只读。个人设置与缓存位于 `%LOCALAPPDATA%\PrismShelf`（可通过 `PRISMSHELF_DATA` 隔离）：

| 文件 / 目录 | 内容 |
| --- | --- |
| `atelier.json` | 收藏、展架（含 `CustomShelves` / `MultiShelves`）、图源、双外观、评分过滤、文库目录与壁纸历史、珍藏分组、阅读进度、阅读器外观、原声偏好 `Audio`、番剧偏好 `Anime` 与窗口位置 `WindowPlacement`；写盘前轮转 `.bak`，损坏文件隔离为 `atelier.corrupt.*.json` 并尝试从备份恢复 |
| `prism.db` | SQLite WAL 派生索引库：`gallery_items`、`novel_books`、`audio_tracks` 等缓存与预留扩展表；损坏时隔离为 `prism.corrupt.*.db` 并重建 |
| `atelier-thumbs/` | 画集缩略图磁盘缓存（2 GiB 预算，1.6 GiB 回收目标） |
| `novels/epub/` | 按 SHA-256 去重的托管 EPUB 原档 |
| `novels/covers/` | 文库封面缩略缓存 |
| `audio-covers/` | 原声封面缩略缓存 |
| `anime-cache/` | Bangumi JSON 与封面图片缓存（图片上限 200 MB / 14 天回收） |
| `webview2-data/` | WebView2 用户数据目录 |
| `anime-snapshots/`（隔离模式） | 番剧无损 PNG 截图；日常模式写入系统「图片\映集截图」 |
| `logs/` | 按日滚动日志 `app-*.log`（保留 14 天，单文件上限 10 MB） |

## 验证与协作

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -Dataset <测试图库目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelBooks <双本 EPUB 目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelStress
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -BgmOnly
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -AnimeOnly
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
```

开发与 Agent 协作从[仓库治理入口](AGENTS.md)开始，按 `BIZ-*` 查[业务索引](.agent/BUSINESS.md)，分包与设计归档规则见[分包规范](.agent/packages.md)。完整规格与实现状态见 [V009 PRD](docs/V009-PRD.md) · [V009 架构拆分方案](docs/V009-ARCHITECTURE.md) · [V009 技术协议](docs/V009-TECH-SPECS.md) · [设计契约](DESIGN.md)。
