# 映集 · Sakura Gallery

![平台](https://img.shields.io/badge/platform-Windows%20x64-0078D6)
![.NET](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4)
![版本](https://img.shields.io/badge/version-5.0.0-FB7299)
![设计](https://img.shields.io/badge/design-V009%20Atelier%20Flow-2F5CE0)

映集是 Windows 桌面上的二次元画集艺术室、轻小说私人文库、原声唱片馆与在线番剧放映馆。当前分支采用 **V009 · 雅集流光（Atelier Flow）** 设计：温润宣纸底与星夜暗房双外观、`1px` 发丝线、`12–18px` 柔和圆角与原生无框 `WindowChrome`。项目按分支管理版本，本分支只保留当前版本的代码、设计与回归证据。

![展厅首页](design/versions/V009-atelier-flow/P01-exhibition/r01/screen.png)

## 功能特性

### 画集艺术室

- 四个路由：**展厅**（40/60 设定集扉页 Hero + 策展主题带 + 漫画分镜墙 / 斜切透卡墙 + 随机换展）、**典藏目录**（类型筛选 + 三图拼贴目录卡 + 系列详情钻取）、**我的收藏**（实时计数 + 本命精选 / 壁纸候选 / 构图灵感）、**灵感探索**（画师索引 + 双层视觉标签）。
- 顶部硬边通栏页眉与右侧 `62px` 竖排折页索引栏；`Ctrl+K` 跨馆实时下拉搜索，`Ctrl+O` 空间与图源抽屉，支持分级过滤与目录重扫。
- 晴空（原画白）与星夜（暗房蓝黑）双外观持久化，画集区不使用大面积模糊玻璃。

### 嵌入式壁纸详情页

- 顶栏与右轨常驻，左画框、右信息卡、底部最多 5 张 / 组「同组画作」缩略带；单张作品自动收起翻页与缩略带。
- 支持 `←/→` 翻图、`Z` 原像素缩放拖拽、`I` 切换信息卡、`F` 收藏、标签直达探索、展架切换、定位文件与设为文库壁纸；返回恢复原滚动位置。

### 轻小说文库与阅读器

- **书海**合并托管目录与自选只读目录顶层的 EPUB，支持书名 / 作者实时筛选、全窗渐进虚化壁纸、最多 12 本手风琴展开「最近阅读」，以及壁纸铃铛切换默认图或历史图。
- **珍藏**按用户自定义分组排列大封面，留空归入「未分组」且排末尾；数据按路径写入 `atelier.json`。
- 支持复制本地 EPUB 与轻之国度单本书籍页公开同站 `.epub` 链接导入，托管文件按 SHA-256 去重；失败或取消不发布半成品。
- 内置阅读器与书架共用同一壁纸压暗连续空间，流式虚拟化解析长章（首屏先显、插画按需载入），支持目录、左右键切章、专注模式、字号 / 行距与**独立于艺术室的晴空纸页 / 星夜深读外观**。

## 界面预览

| 典藏目录 | 嵌入式壁纸详情页 |
| --- | --- |
| <img src="design/versions/V009-atelier-flow/P03-collections/r01/screen.png" width="420" alt="典藏目录"> | <img src="design/versions/V009-atelier-flow/P07-lightbox/r01/screen.png" width="420" alt="壁纸详情页"> |

![星夜外观](design/versions/V009-atelier-flow/P08-starlight-theme/r01/screen.png)

更多页面与逐页修订见[V009 设计归档](design/versions/V009-atelier-flow/README.md)，实机回归证据见[R001 证据](verify/evidence/V009-atelier-flow/R001/README.md)。

## 环境要求

- Windows 10 / 11（x64 桌面）
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)（框架依赖单文件发布）
- 可选：本地只读画集目录（`manifest.jsonl` 或普通文件夹）与只读 EPUB 目录

## 快速开始

```powershell
.\scripts\gallery.ps1
```

默认先发布当前源码到 `dist\atelier\映集.exe` 并启动画集艺术室；加 `-NoBuild` 跳过构建直接启动，加 `-Dir <目录>` 指定只读画集目录，加 `-Build` 仅构建发布物。

## 目录结构

| 路径 | 用途 |
| --- | --- |
| `src/App.xaml` / `src/App.xaml.cs` | WPF 应用入口与启动参数解析 |
| `src/Features/Atelier/` | 画集艺术室：展厅、目录、收藏、探索、搜索、空间抽屉、详情与缩略带 |
| `src/Features/Novels/` | 轻小说书海、珍藏、原版 EPUB 导入与内置阅读器 |
| `src/Features/Reading/` | EPUB 容器解析、流式章节读取与位图安全解码核心 |
| `src/Assets/` | 应用图标、思源宋体（OFL）与默认文库壁纸 |
| `scripts/gallery.ps1` | 唯一构建与启动入口 |
| `design/` | 当前分支设计版本（`V009-atelier-flow`）与原图清单 |
| `verify/` | 自动化桌面回归脚本 `verify-atelier.ps1` 与归档证据 |
| `dist/atelier/` | Windows x64 发布输出目录（不纳入版本库） |

## 本地数据

源画集目录与自选 EPUB 目录全程只读。个人设置与缓存位于 `%LOCALAPPDATA%\PrismShelf`（可通过 `PRISMSHELF_DATA` 隔离）：

| 文件 / 目录 | 内容 |
| --- | --- |
| `atelier.json` | 收藏、展架、图源、双外观、分级、文库目录、壁纸历史、珍藏分组、阅读进度与阅读器外观 |
| `atelier-thumbs/` | 画集缩略图磁盘缓存 |
| `novels/epub/` | 按 SHA-256 去重的托管 EPUB 原档 |

## 验证与协作

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -Dataset <测试图库目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelBooks <双本 EPUB 目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelStress
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
```

开发与 Agent 协作从[仓库治理入口](AGENTS.md)开始，按 `BIZ-*` 查[业务索引](.agent/BUSINESS.md)，分包与设计归档规则见[分包规范](.agent/packages.md)。
