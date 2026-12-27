# 组件边界与分包

本仓库使用一个 WPF 工程，按分支维护单一版本。应用工程位于 `src/`，各组件按下表分工，共用图标、字体与默认壁纸放在 `src/Assets/`。[项目定义](../src/PrismShelf.csproj)

| 责任 | 现有入口 | 组件目录 |
| --- | --- | --- |
| 应用入口、启动参数与工程约束 | [App.xaml.cs](../src/App.xaml.cs) · [App.xaml](../src/App.xaml) | `src/` |
| 跨馆核心平台、诊断、SQLite 索引、监听与桌面交互（不依赖 `Features/*`） | [AppLogger](../src/Core/Diagnostics/AppLogger.cs) · [WindowChromeService](../src/Core/Platform/WindowChromeService.cs) · [DesktopWallpaperService](../src/Core/Platform/DesktopWallpaperService.cs) · [AppDatabase](../src/Core/Storage/AppDatabase.cs) · [DirectoryWatchService](../src/Core/Storage/DirectoryWatchService.cs) · [ToastHost](../src/Core/Ui/ToastHost.xaml.cs) · [NavigationHistory](../src/Core/Ui/NavigationHistory.cs) · [SmoothScroll](../src/Core/Ui/SmoothScroll.cs) · [ShortcutSheetOverlay](../src/Core/Ui/ShortcutSheetOverlay.xaml.cs) | `src/Core/` |
| 画集艺术室主窗口、四路由、搜索、空间抽屉、缩略缓存与嵌入式详情 | [AtelierWindow](../src/Features/Atelier/AtelierWindow.xaml.cs) · [AtelierCatalog](../src/Features/Atelier/AtelierCatalog.cs) · [AtelierStore](../src/Features/Atelier/AtelierStore.cs) · [AtelierLightbox](../src/Features/Atelier/AtelierLightbox.xaml.cs) | `src/Features/Atelier/` |
| 轻小说书海、珍藏分组、原版 EPUB 导入与内置阅读器 | [NovelShelf](../src/Features/Novels/NovelShelf.cs) · [NativeNovelImport](../src/Features/Novels/NativeNovelImport.cs) · [NovelReaderView](../src/Features/Novels/NovelReaderView.xaml.cs) | `src/Features/Novels/` |
| 原声唱片馆、无损标签解析、伴读播控与 6 路氛围混音 | [BgmShelfView](../src/Features/Audio/BgmShelfView.xaml.cs) · [AudioCatalog](../src/Features/Audio/AudioCatalog.cs) · [AudioMetadataReader](../src/Features/Audio/AudioMetadataReader.cs) · [AudioPlaybackController](../src/Features/Audio/AudioPlaybackController.cs) · [NAudioEngine](../src/Features/Audio/Engine/NAudioEngine.cs) | `src/Features/Audio/` |
| 在线番剧放映馆、Bangumi 开放目录、开源多源解析与 WebView2 播放器 | [AnimeShelfView](../src/Features/Anime/AnimeShelfView.xaml.cs) · [AnimePlayerView](../src/Features/Anime/AnimePlayerView.xaml.cs) · [BangumiCatalogClient](../src/Features/Anime/BangumiCatalogClient.cs) · [AnimeSourceEngine](../src/Features/Anime/AnimeSourceEngine.cs) · [AnimeProxyServer](../src/Features/Anime/AnimeProxyServer.cs) · [DandanPlayClient](../src/Features/Anime/DandanPlayClient.cs) | `src/Features/Anime/` |
| EPUB 容器解析、流式章节读取与位图安全解码核心 | [EpubBook](../src/Features/Reading/EpubBook.cs) · [EpubReaderChapter](../src/Features/Reading/EpubReaderChapter.cs) · [LocalShelf](../src/Features/Reading/LocalShelf.cs) | `src/Features/Reading/` |

各组件沿用现有目录。新增独立组件时先登记 `CMP` 号，再按下列依赖规则接线。移动或退役已登记组件时遵守迁移规则。[分包清单](packages.json) · [包号与迁移规则](packages.md)

## 放置与依赖规则

- 单个页面特有的控件、交互、视图数据就近放在该功能目录。共享逻辑有第二个实际调用方时再提取，并按用途命名。
- 窗口装配组件、订阅事件和协调保存。功能组件以输入模型、事件或回调表示选择、打开和编辑意图。解析与解码层（`src/Features/Reading/`）接收路径、流或取消令牌，不引用窗口和页面。
- 页面布局与样式优先放 XAML，控件生命周期和输入留在 code-behind。可独立验证的解析、筛选或排序规则拆为具名类型或方法。`partial` 仅用于同一窗口或控件的实现分工。
- WPF 页面及其 code-behind 成对放置。移动时核对 `x:Class`、命名空间、资源字典和 pack URI，以及界面回归使用的 AutomationId。
- 默认使用现有工程与框架库。组件路径或职责发生变化时同步此表与相关业务编号。
