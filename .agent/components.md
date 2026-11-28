# 组件边界与分包

本仓库发布一个 WPF 可执行文件。现有代码大多位于根目录。下表给出维护现有功能的落点，也给出新增独立组件时在同一工程内使用的目录。目录按需建立，迁移仅包含本次需求涉及的组件。[项目定义](../PrismShelf.csproj)

| 责任 | 现有入口 | 新组件建议目录 |
| --- | --- | --- |
| 作品身份、目录读取和元数据解析 | [Library.cs](../Library.cs) | `Catalog/` |
| 个人设置模型、读写和兼容 | [Preferences.cs](../Preferences.cs) | `Storage/` |
| 图像解码、缩略图缓存与取消 | [Pictures.cs](../Pictures.cs) | `Imaging/` |
| 窗口、导航、切源、用户操作的协调 | [主窗口](../MainWindow.xaml.cs) · [窗口接线](../MainWindow.Shell.cs) | `Shell/` |
| 普通作品墙、标签图集、来源与设置页 | [PhotoWall.cs](../PhotoWall.cs) · [CollectionPages](../CollectionPages.xaml.cs) | `Features/Gallery/` |
| 鉴赏、翻页、缩放与标签草稿 | [Viewer](../Viewer.xaml.cs) | `Features/Viewer/` |
| 夜樱画集、专属控件与编章 | [YozakuraView](../YozakuraView.xaml.cs) · [YozakuraControls.cs](../YozakuraControls.cs) | `Features/Yozakura/` |
| 跨页面主题色、图形与样式 | [Theme.cs](../Theme.cs) · [SakuraMark.cs](../SakuraMark.cs) · [应用资源](../App.xaml) | `Presentation/` |

## 放置与依赖规则

- 单个页面特有的控件、交互、视图数据就近放在该功能目录。共享逻辑有第二个实际调用方时再提取，并按用途命名。例：新增夜樱篇章规则归夜樱模块，两种主题都使用的缩略图解码策略归 `Imaging/`。
- 窗口装配组件、订阅事件和协调保存。功能组件以输入模型、事件或回调表示选择、打开和编辑意图。数据与解码层接收路径、模型或取消令牌，不引用窗口和页面。跨功能操作由窗口协调，避免两个页面相互构造或形成循环依赖。
- 页面布局与样式优先放 XAML，控件生命周期和输入留在 code-behind。可独立验证的解析、筛选或排序规则拆为具名类型或方法。`partial` 仅用于同一窗口或控件的实现分工。
- WPF 页面及其 code-behind 成对放置。移动时核对 `x:Class`、命名空间、`StartupUri`、资源字典和 pack URI，以及界面回归使用的 AutomationId。历史类型保留命名空间，新独立类型使用 `PrismShelf.<模块>`。
- 默认使用现有工程与框架库。仅在有明确的独立复用、依赖隔离或部署需求时再提议新增程序集或包，并说明发布影响。组件路径或职责发生变化时同步此表与相关业务编号。
