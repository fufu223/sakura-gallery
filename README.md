# 映集 · Sakura Gallery

一个 Windows 桌面图片客户端，用来收藏、浏览和整理生图工作台里的插画作品，也可以直接浏览本地图片文件夹。项目名仍是「映集」，界面品牌为 Sakura Gallery。

只有一个项目、一份源码、一个构建输出位置，版本历史由 Git 记录。远端仓库：<https://github.com/fufu223/sakura-gallery>（私有）。

## 打开应用

```powershell
.\run.cmd
```

首次运行会自动构建。也可以直接双击 `dist\映集.exe`。发布版本面向 Windows x64，需要 .NET 8 Desktop Runtime。

如果习惯 PowerShell 脚本，用 `.\run.ps1`；本机执行策略较严时，`run.cmd` 会代为绕过脚本签名限制。

## 功能

- 读取生图工作台画廊，工作台里新增作品后自动刷新；按 F5 手动重新读取。
- 「来源」可以切换到任意本地图片文件夹，包含子文件夹，并记住选择。
- 按画幅、分辨率、格式筛选，分辨率按像素长边计算，竖图同样能进入高分辨率分组。
- Ctrl+F 搜索提示词、名称、模型或标签，多个词可同时匹配。
- 点开作品进入沉浸预览：方向键翻图，`Z` 切换适应窗口与原始像素，`I` 收起信息，`F11` 全屏，`Esc` 返回。
- 「多选」进入批量整理状态，可一次给多张作品加标签，操作可撤销。
- ☆ 加星标；在作品详情里用逗号分隔输入标签，按 Enter 保存。

## 目录说明

| 路径 | 用途 |
|---|---|
| `App.xaml` / `App.xaml.cs` | WPF 应用入口与全局资源 |
| `Shell/` | 主窗口、导航与跨页面操作 |
| `Features/` | `Gallery` 普通画廊、`Viewer` 作品鉴赏、`Yozakura` 夜樱画集 |
| `Catalog/` / `Storage/` / `Imaging/` | 素材目录读取、个人设置持久化、图像解码与缓存 |
| `Presentation/` / `Assets/` | 跨页面主题与绘制、应用图标和字体 |
| `dist/` | 唯一的构建输出，不纳入版本库 |
| `design/` | 界面原型图与设计参考 |
| `Assets/Fonts/` | 随包字体：Noto Serif SC（GB2312 + JIS 子集）与 Cormorant Garamond，附 OFL 许可 |
| `verify/` | 自动化界面回归脚本，运行截图写入 `verify/runs/`，不纳入版本库 |
| `DESIGN.md` | 设计规范与验收标准 |
| `build.ps1` / `run.ps1` | 构建与启动脚本 |

## 本地数据

默认读取 `%USERPROFILE%\.dsh\dsh-imagegen\gallery\index.json` 及其 `images` 文件夹；设置了 `DSH_HOME` 时优先使用该目录。画廊索引提供图片尺寸、生成时间、模型和提示词，普通文件夹则使用文件名、修改时间和图片大小。

素材始终以只读方式打开。星标、标签、照片墙大小和当前来源保存在 `%LOCALAPPDATA%\PrismShelf\library.json`，备份整理结果时复制该文件即可。缩略图只缓存在内存中。

## 构建

```powershell
.\build.cmd
```

标题与拉丁小字使用随包字体（`Assets/Fonts`，OFL），不依赖系统是否安装思源宋体；字体以 WPF Resource 嵌入单文件，许可文本见同目录 `OFL-*.txt`。

等价的原始命令：

```powershell
dotnet publish PrismShelf.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:_RequiresILLinkPack=false -o dist
```

## 版本管理

改动集中提交到 `main` 分支。发布版本用 Git 标签标记，例如：

```powershell
git tag -a v5.0 -m "画册版"
```

不再通过复制目录（`release-v2`、`release-final` 之类）保留旧版本，需要回溯时使用 `git log`、`git diff` 或标签。

## 维护约定

开发和 Agent 协作从[仓库治理入口](AGENTS.md)开始。定位具体功能时，先查[业务索引](.agent/BUSINESS.md)，按编号读取相关规则、源码入口和验收场景。

- 构建产物只写 `dist/`，不提交进仓库。
- `.ps1` 脚本必须保存为 **UTF-8 with BOM**。Windows PowerShell 5.1 没有 BOM 时会把中文按 ANSI 解析，直接报语法错误；用编辑器改完脚本后请确认编码。
- 界面回归：`powershell -ExecutionPolicy Bypass -File .\verify\verify-ui.ps1`，截图写入 `verify/runs/`。
