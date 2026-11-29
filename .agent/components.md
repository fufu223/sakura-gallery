# 组件边界与分包

本仓库使用一个 WPF 工程。应用入口位于根目录，各组件按下表分工，共用图标与字体放在 `Assets/`。[项目定义](../PrismShelf.csproj)

| 责任 | 现有入口 | 组件目录 |
| --- | --- | --- |
| 作品身份、目录读取和元数据解析 | [Library.cs](../Catalog/Library.cs) | `Catalog/` |
| 个人设置模型、读写和兼容 | [Preferences.cs](../Storage/Preferences.cs) | `Storage/` |
| 图像解码、缩略图缓存与取消 | [Pictures.cs](../Imaging/Pictures.cs) | `Imaging/` |
| 窗口、导航、切源、用户操作的协调 | [主窗口](../Shell/MainWindow.xaml.cs) · [窗口接线](../Shell/MainWindow.Shell.cs) | `Shell/` |
| 普通作品墙、标签图集、来源与设置页 | [PhotoWall.cs](../Features/Gallery/PhotoWall.cs) · [CollectionPages](../Features/Gallery/CollectionPages.xaml.cs) | `Features/Gallery/` |
| 鉴赏、翻页、缩放与标签草稿 | [Viewer](../Features/Viewer/Viewer.xaml.cs) | `Features/Viewer/` |
| 夜樱画集、专属控件与编章 | [YozakuraView](../Features/Yozakura/YozakuraView.xaml.cs) · [YozakuraControls.cs](../Features/Yozakura/YozakuraControls.cs) | `Features/Yozakura/` |
| 跨页面主题色、图形与样式 | [Theme.cs](../Presentation/Theme.cs) · [SakuraMark.cs](../Presentation/SakuraMark.cs) · [应用资源](../App.xaml) | `Presentation/` |
| 私人藏馆导航、跨页搜索与留影归档 | [StudioWindow](../Shell/StudioWindow.xaml.cs) · [藏馆目录](../Shell/StudioWindow.Library.cs) | `Shell/` |
| 场景首页、放映时间轴、画集鉴赏 | [首页](../Features/Home/StudioHome.xaml) · [放映](../Features/Theater/TheaterView.xaml.cs) · [画集](../Features/SceneGallery/SceneGalleryView.xaml.cs) | `Features/Home/`、`Features/Theater/`、`Features/SceneGallery/` |
| 读写目录、个人记录和 PNG 溯源 | [路径页](../Features/Paths/PathsView.xaml.cs) · [存储](../Storage/StudioStore.cs) | `Features/Paths/`、`Storage/` |
| EPUB、原声会话及作品版本关联 | [阅读与音乐](../Features/Reading/ReadingSession.cs) · [作品关联](../Features/Series/SeriesSession.cs) | `Features/Reading/`、`Features/Series/` |
| 无边框画集原型、缩略缓存与鉴赏层 | [AtelierWindow](../Features/Atelier/AtelierWindow.xaml.cs) · [目录与主题](../Features/Atelier/AtelierCatalog.cs) · [本地展架](../Features/Atelier/AtelierStore.cs) | `Features/Atelier/` |
| 轻小说书架、在线作品导入、内置阅读 | [书架](../Features/Novels/NovelShelf.cs) · [导入](../Features/Novels/NovelImport.cs) · [阅读器](../Features/Novels/NovelReaderView.xaml.cs) | `Features/Novels/` |

各组件沿用现有目录。新增组件时先登记 `CMP` 号，再按下列依赖规则接线。移动已登记组件时沿用原号。[分包清单](packages.json) · [包号与迁移规则](packages.md)

## 放置与依赖规则

- 单个页面特有的控件、交互、视图数据就近放在该功能目录。共享逻辑有第二个实际调用方时再提取，并按用途命名。例：新增夜樱篇章规则归夜樱模块，两种主题都使用的缩略图解码策略归 `Imaging/`。
- 窗口装配组件、订阅事件和协调保存。功能组件以输入模型、事件或回调表示选择、打开和编辑意图。数据与解码层接收路径、模型或取消令牌，不引用窗口和页面。跨功能操作由窗口协调，避免两个页面相互构造或形成循环依赖。
- 页面布局与样式优先放 XAML，控件生命周期和输入留在 code-behind。可独立验证的解析、筛选或排序规则拆为具名类型或方法。`partial` 仅用于同一窗口或控件的实现分工。
- WPF 页面及其 code-behind 成对放置。移动时核对 `x:Class`、命名空间、`StartupUri`、资源字典和 pack URI，以及界面回归使用的 AutomationId。历史类型保留命名空间，新独立类型使用 `PrismShelf.<模块>`。
- 默认使用现有工程与框架库。仅在有明确的独立复用、依赖隔离或部署需求时再提议新增程序集或包，并说明发布影响。组件路径或职责发生变化时同步此表与相关业务编号。
