# 映集 · Sakura Gallery

![平台](https://img.shields.io/badge/platform-Windows%20x64-0078D6)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4)
![版本](https://img.shields.io/badge/version-5.0.0-FB7299)
![界面](https://img.shields.io/badge/UI-%E6%99%B4%E7%A9%BA%20%C2%B7%20%E6%98%9F%E5%A4%9C-327FEA)

映集是 Windows 桌面上的私人藏馆。它把本地图片、番剧、EPUB 与音频收进同一套只读浏览体验里，用画集、画师与标签做策展，并把收藏、手记、进度和外观保存在自己的数据目录。当前版本默认打开画集艺术室，私人藏馆和经典图片整理界面可通过兼容入口打开。

![展厅首页](design/versions/V007-atelier-glass/P01-exhibition/r01/screen.png)

## 功能特性

### 私人藏馆（`--studio`）

- 首页以《雨停之前》18 秒分镜开场，续看、分馆与最近留影集中在一处。
- 放映台沿时间轴留影、保存截图，画集里的留影可回到原片对应时刻。
- 读取页分别配置番剧、EPUB、本地图片、原声与工作台索引；留影、彩页和个人记录另选保存位置。
- `Ctrl+K` 搜索已索引的各馆作品，`F5` 重新扫描，`F11` 切换专注显示；本地影音使用 Windows 系统解码器。

### 画集艺术室（默认入口）

- 四个路由：展厅、典藏目录、我的收藏、灵感探索，配合命令式实时下拉搜索（`Ctrl+K`）。
- 晴空与星夜双外观，全窗柔焦背景随当前画作淡入淡出，磨砂玻璃导轨与顶栏胶囊保持一致。
- 典藏目录按系列成章，可继续钻取整个系列；灵感探索按画师与高频标签横向索引。
- 壁纸详情页沿用侧栏与顶栏：主图配半透信息卡，底部同组画作缩略带，圆钮与方向键沿当前序列翻页。
- 收藏写入三个默认展架（本命精选、壁纸候选、构图灵感），缩略图缓存独立保存在个人数据目录。
- 进入「文库 → 书海」可浏览全部 EPUB，按书名或作者搜索。移到最近阅读的封面上即可展开续读卡。点击书卡星标，可将书收入「珍藏」，按自己的分组排列大封面。
- 在画集作品详情中选择「设为文库壁纸」，再点书架右上角的铃铛，可在默认壁纸和已选画作之间切换。重启后会恢复上次选择。
- 阅读器先显示当前章的首屏，滚动时按需排版正文和载入插画。支持目录、方向键切章、插画放大、专注模式、字号和行距，可在重启后恢复章内位置。
- 「从链接导入」接受轻之国度单本书籍页或同站公开 EPUB 直链。只保存通过检查的原档，不收录试读、用户或评论，也不会访问轻币解锁或第三方网盘。当前抽查[源站 EPUB 分类](https://www.lightnovel.fun/category/epub)未发现合格直链；可用已获授权的完整 EPUB 本地导入。旧版カクヨム、青空文库链接仍可走原有文本导入。

### 经典整理界面（`--classic`）

- 读取生图工作台画廊，新作品自动出现在列表中；「来源」可切换任意本地图片文件夹并记住选择。
- 按画幅、分辨率与格式筛选，`Ctrl+F` 搜索提示词、名称、模型或标签。
- 多选批量加标签并可撤销；鉴赏页方向键翻图、`Z` 切换原始像素、`I` 收起信息、`F11` 全屏。

## 界面预览

| 典藏目录 | 壁纸详情页 |
| --- | --- |
| <img src="design/versions/V007-atelier-glass/P03-collections/r01/screen.png" width="420" alt="典藏目录"> | <img src="design/versions/V007-atelier-glass/P09-wallpaper-detail/r01/screen.png" width="420" alt="壁纸详情页"> |

![星夜外观](design/versions/V007-atelier-glass/P08-starlight-theme/r01/screen.png)

更多页面与逐页修订见[设计归档](design/versions/V007-atelier-glass/README.md)，实机回归截图见 [V007 证据](verify/evidence/V007-atelier-glass/R001/README.md)。

## 环境要求

- Windows 10 / 11（x64 桌面）
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)（发布包为框架依赖的单文件，不随包附带运行时）
- 可选：本地图片目录，或 DSH 生图工作台画廊（`%USERPROFILE%\.dsh\dsh-imagegen\gallery`）

## 快速开始

```powershell
git clone https://github.com/fufu223/sakura-gallery.git
cd sakura-gallery
.\scripts\gallery.ps1
```

从源码启动需要 .NET 8 SDK。启动脚本默认先发布当前源码，再打开 `dist\atelier\映集.exe`。已有发布物可双击打开艺术室，也可显式用 `-NoBuild` 跳过发布。

| 入口 | 打开 |
| --- | --- |
| `.\scripts\gallery.ps1` | 画集艺术室（默认） |
| `.\scripts\gallery.ps1 -Studio` | 私人藏馆兼容入口 |
| `.\scripts\gallery.ps1 -Classic` | 经典图片整理兼容入口 |

执行策略较严时可用 `powershell -ExecutionPolicy Bypass -File .\scripts\gallery.ps1`。

## 目录结构

| 路径 | 用途 |
| --- | --- |
| `src/App.xaml` / `src/App.xaml.cs` | WPF 应用入口、全局资源与启动模式 |
| `src/Shell/` | 藏馆窗口、主窗口、导航与跨页面协调 |
| `src/Features/Home` `Theater` `SceneGallery` `Reading` `Series` `Paths` | 私人藏馆各馆页面 |
| `src/Features/Atelier/` | 画集艺术室：展厅、目录、收藏、探索、壁纸详情与同组画作缩略带 |
| `src/Features/Gallery` `Viewer` `Yozakura` | 经典作品墙、鉴赏与夜樱画集 |
| `src/Catalog/` `src/Storage/` `src/Imaging/` | 目录读取与作品身份、设置持久化、图像解码与缓存 |
| `src/Presentation/` `src/Assets/` | 跨页主题绘制、应用图标、放映样片与随包字体 |
| [统一脚本](scripts/gallery.ps1) | 构建或启动 Windows 桌面客户端 |
| `design/` | 当前设计版本、逐页修订与原图哈希清单 |
| `verify/` | 自动化界面回归脚本与归档证据；运行截图写入 `verify/runs/`，不纳入版本库 |
| `dist/atelier/` | Windows x64 发布目录，由构建生成 |

## 本地数据

已有素材以只读方式打开。艺术室文库把通过验收的原版 EPUB 集中保存到 `%LOCALAPPDATA%\PrismShelf\novels\epub`，自选 EPUB 目录保持只读；可用 `PRISMSHELF_DATA` 指向隔离目录。

| 文件 / 目录 | 内容 |
| --- | --- |
| `library.json` | 经典界面的星标、标签、当前来源、外观与墙面密度 |
| `atelier.json` | 画集艺术室的收藏、展架、图源、外观、分级偏好、EPUB 目录和各册阅读章节 |
| `atelier-thumbs/` | 画集缩略图磁盘副本，源目录保持不变 |

私人藏馆兼容入口的作品手记和阅读进度写入所选个人记录目录，留影另存到所选留影目录。

## 构建

```powershell
.\scripts\gallery.ps1 -Build
```

等价的原始命令：

```powershell
dotnet publish src\PrismShelf.csproj -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:_RequiresILLinkPack=false `
  -o dist/atelier
```

标题与拉丁小字使用随包字体（`src/Assets/Fonts`，OFL 许可），以 WPF Resource 嵌入单文件，不依赖系统是否安装思源宋体。

## 验证与回归

| 范围 | 命令 |
| --- | --- |
| 业务索引与文档预算 | `powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check` |
| 分包、设计归档与断链 | `powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1` |
| 藏馆交互回归 | `powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-studio.ps1` |
| 画集艺术室回归 | `powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -Dataset <测试图库目录>` |
| 经典模式专项回归 | `powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-ui.ps1` |

回归脚本使用隔离数据目录，在可交互的 Windows 桌面上运行并保存截图；最近一轮产物在 `verify/runs/`，归档证据在 `verify/evidence/`。

## 设计与协作

开发与 Agent 协作从[仓库治理入口](AGENTS.md)开始，定位功能时先查[业务索引](.agent/BUSINESS.md)，按 `BIZ-*` 编号读取规则、源码入口与验收场景。[设计归档](design/README.md)保存当前分支的视觉方案、逐页修订和原图哈希，分包与编号规则见[分包规范](.agent/packages.md)。

```text
✨ feat(scope): 中文动宾短句      🐛 fix(scope): …      📝 docs: …
```

- 每个分支只保留与当前版本对应的设计与验收证据，早期版本通过 Git 历史查阅。
- `src/` 保存 WPF 应用源码，`scripts/gallery.ps1` 是唯一构建和启动入口；`bin/`、`obj/`、`dist/` 与 `verify/runs/` 均为本地生成目录，不纳入版本库。
- `scripts/gallery.ps1` 与 `verify/*.ps1` 必须保存为 UTF-8 with BOM，否则 Windows PowerShell 5.1 会按 ANSI 解析中文并报语法错误。
- 功能开发走 `feat/*` 分支，合入后打标签记录发布版本，例如 `git tag -a v5.0 -m "画册版"`。

## 许可证

本仓库为个人项目，未附开源许可证；随包字体遵循各自 OFL 许可（见 `src/Assets/Fonts/OFL-*.txt`）。
