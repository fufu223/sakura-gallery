# 映集 · 业务索引

映集（Sakura Gallery）是 Windows 本地图片收藏与浏览客户端。此文件是全仓唯一的业务事实文档。先用关键词选编号，再按编号读取该节。跨域改动沿该节的“关联”定位。

| 业务编号 | 用这些词定位需求 |
| --- | --- |
| [BIZ-SOURCE](#biz-source) | 工作台画廊、本地文件夹、作品 ID、自动刷新、素材缺失、切源 |
| [BIZ-BROWSE](#biz-browse) | 普通作品墙、搜索、画幅、长边分辨率、排序、缩略图、布局密度 |
| [BIZ-ORGANIZE](#biz-organize) | 星标、标签图集、多选、批量添加、撤销 |
| [BIZ-VIEWER](#biz-viewer) | 鉴赏、翻图、缩放、全屏、信息抽屉、草稿、重试保存 |
| [BIZ-STATE](#biz-state) | 个人设置、持久化、重启恢复、只读降级、测试数据隔离 |
| [BIZ-THEME](#biz-theme) | 樱花、夜幕、夜樱、外观切换、设置页、主题资源 |
| [BIZ-YOZAKURA](#biz-yozakura) | 夜樱画集、封面、全卷、章、题签、藏印、索引、奥付、花瓣 |

## BIZ-SOURCE

**素材来源与刷新**

- 工作台模式从 `DSH_HOME`（缺省为用户目录下的 `.dsh`）定位 `dsh-imagegen/gallery`，按 `index.json` 的 `entries[].images[]` 读取 `images` 内的文件。普通文件夹模式递归读取支持的图片，跳过隐藏、系统目录及重解析点。两种模式都只读素材。
- 作品标识参与个人整理数据关联。工作台使用 `dsh:` 加索引文件名，本地文件使用 `file:` 加大写绝对路径。更改此规则需评估已有星标和标签的兼容性。关联 [BIZ-STATE](#biz-state)。
- 画廊索引更新或本地文件变化触发合并刷新。切源取消旧扫描，清空旧来源的筛选与选择。当前来源索引暂时读坏时保留上次成功结果，缺失的作品计数提示，其余作品仍可浏览。
- 入口依次为 `Library.Load`（解析）、`MainWindow.Watch` / `Reload`（刷新）、`SwitchSource`（切源）。[Library.cs](../Catalog/Library.cs) · [MainWindow.xaml.cs](../Shell/MainWindow.xaml.cs) · [MainWindow.Shell.cs](../Shell/MainWindow.Shell.cs)
- 验收可用子文件夹放一张竖图并追加另一张，再用临时画廊制造缺图和半写索引，检查计数与上次可用结果。[界面回归](../verify/verify-ui.ps1)

## BIZ-BROWSE

**樱花与夜幕的搜索、筛选和作品墙**

- 普通画廊按画幅、格式、像素长边筛选，可按加入时间、总像素或标题排序。长边分组覆盖竖图和横图。搜索按空格拆词，每个词都须在标题、提示词、模型、文件名或个人标签中命中，忽略大小写。
- 首页在符合条件时展示焦点封面。密度调整影响排布，滚动只创建视口附近的作品控件。缩略图在内存中复用，后台解码和取消由 `Pictures.Read` 负责。
- 先找 `MainWindow.Apply`（筛选和排序）、`UpdateCover`（焦点规则）、`PhotoWall.SetItems`（呈现）。[MainWindow.xaml.cs](../Shell/MainWindow.xaml.cs) · [MainWindow.Shell.cs](../Shell/MainWindow.Shell.cs) · [PhotoWall.cs](../Features/Gallery/PhotoWall.cs) · [Pictures.cs](../Imaging/Pictures.cs)
- 验收可用一张竖向大图和一张横图组合画幅与分辨率，再用分布在标题、标签中的两个词搜索，核对结果计数与可打开的作品。夜樱索引另见 [BIZ-YOZAKURA](#biz-yozakura)。

## BIZ-ORGANIZE

**收藏、标签与批量整理**

- 星标和标签按作品 ID 记录。普通标签图集按标签聚合作品。多选后可给选中作品追加标签，忽略大小写去重。保存失败回滚内存变更，保留输入供重试。
- 撤销根据操作前后快照只移除本次新增的标签，保留之后添加的其他标签。单件编辑草稿及失败后的导航归 [BIZ-VIEWER](#biz-viewer)，存储位置归 [BIZ-STATE](#biz-state)。
- 先找 `Toggle`、`SetTags`、`BatchApply`，再按需找 `UndoClick` 与夜樱事件接线。图集由 `CollectionPages.ShowTags` 生成。[MainWindow.xaml.cs](../Shell/MainWindow.xaml.cs) · [MainWindow.Shell.cs](../Shell/MainWindow.Shell.cs) · [CollectionPages.xaml.cs](../Features/Gallery/CollectionPages.xaml.cs)
- 验收可把已有同名标签和未打标的两张作品一起批量打标，撤销后分别检查原标签与新增标签，再重启核对星标。[界面回归](../verify/verify-ui.ps1)

## BIZ-VIEWER

**鉴赏与未保存草稿**

- 从作品墙进入时，查看器沿传入的作品序列翻页。`Z` 切换适应与原始像素，`I` 控制详情，`F11` 控制全屏。退出回到对应浏览视图。
- 翻页、返回和关闭窗口都要处理标签草稿。保存失败时显示详情、保留输入并停在当前作品。显式重试成功后继续待执行的翻页或退出，也可选择放弃并退出。
- 先找 `Viewer.Commit`、`Step`、`RequestExit` 与 `SaveExplicitly`。窗口负责 `OpenSequence`、`ReturnToWall` 和全屏切换。[Viewer.xaml.cs](../Features/Viewer/Viewer.xaml.cs) · [Viewer.xaml](../Features/Viewer/Viewer.xaml) · [MainWindow.Shell.cs](../Shell/MainWindow.Shell.cs)
- 验收可在隔离设置目录模拟写入失败后尝试翻页，再恢复写入并重试，确认标签落盘且只翻一页。关联 [BIZ-ORGANIZE](#biz-organize) 与 [BIZ-STATE](#biz-state)。

## BIZ-STATE

**个人数据的保存与恢复**

- 默认以 `%LOCALAPPDATA%\PrismShelf\library.json` 保存星标、标签、当前文件夹、外观、墙面密度、封面和花瓣偏好。设置 `PRISMSHELF_DATA` 可覆盖个人数据目录，用于隔离验收。
- 缺少设置文件时使用默认值。已有设置读取失败时本次会话以只读方式浏览，保护原文件。写入时先生成同目录临时文件，再替换目标。
- 状态结构与磁盘读写找 `Preferences.Load` / `Save`，会话级读写失败处理找 `MainWindow` 构造函数与 `Save`。作品 ID 来源见 [BIZ-SOURCE](#biz-source)。[Preferences.cs](../Storage/Preferences.cs) · [MainWindow.xaml.cs](../Shell/MainWindow.xaml.cs)
- 验收可指定空的隔离目录，保存并重启核对偏好。再使用格式损坏的设置文件启动，确认能浏览，退出后原文件内容仍在。

## BIZ-THEME

**外观选择与窗口装配**

- 樱花、夜幕共享主画廊布局，夜樱切换到画集视图。`Theme.Normalize` 将旧 `minimal` 值映射为夜幕，未知值回到樱花。外观选择保存在个人设置。
- 主题色和资源更新找 `Theme.Apply`，窗口切换找 `MainWindow.ApplyAppearance`，普通设置页找 `CollectionPages.ShowSettings`。[Theme.cs](../Presentation/Theme.cs) · [MainWindow.xaml.cs](../Shell/MainWindow.xaml.cs) · [CollectionPages.xaml.cs](../Features/Gallery/CollectionPages.xaml.cs) · [MainWindow.xaml](../Shell/MainWindow.xaml)
- 验收可逐一切换三种外观、打开同一作品并返回，再重启核对外观。夜樱专属交互归 [BIZ-YOZAKURA](#biz-yozakura)。视觉参考见 [画廊设计](../DESIGN.md) 和 [夜樱设计](../design/YOZAKURA.md)。

## BIZ-YOZAKURA

**夜樱画集**

- 夜樱书脊提供「封面」「全卷」「章」「奥付」四个入口。「全卷」展示作品墙，「章」优先按用户标签编组，标签较少时补充编选分组。画集有自己的索引筛选和作品墙布局。
- 打开作品、收藏、批量打标、切换来源和外观通过事件交回窗口，沿用共享查看器和个人数据。花瓣开关作为偏好保存。关联 [BIZ-ORGANIZE](#biz-organize) 与 [BIZ-THEME](#biz-theme)。
- 先找 `YozakuraView.UpdateData` / `NavigateTo`（画集页面）、`YozakuraEditorial.BuildChapters`（编章）、`MainWindow.InitializeShell`（事件接线）。[YozakuraView.xaml.cs](../Features/Yozakura/YozakuraView.xaml.cs) · [YozakuraView.xaml](../Features/Yozakura/YozakuraView.xaml) · [YozakuraControls.cs](../Features/Yozakura/YozakuraControls.cs) · [MainWindow.Shell.cs](../Shell/MainWindow.Shell.cs)
- 验收可从封面进入篇章、打开作品墙索引、鉴赏一张作品并返回，再从「奥付」切回樱花。[界面回归](../verify/verify-ui.ps1)
