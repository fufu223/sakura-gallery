# 映集 · 业务索引

映集默认打开 V007 画集艺术室。`--studio` 打开私人藏馆兼容入口，`--classic` 打开经典图片整理界面。现行设计见[艺术室设计索引](../design/README.md)。

| 业务编号 | 用这些词定位需求 |
| --- | --- |
| [BIZ-SOURCE](#biz-source) | 工作台画廊、本地文件夹、作品 ID、自动刷新、素材缺失、切源 |
| [BIZ-BROWSE](#biz-browse) | 普通作品墙、搜索、画幅、长边分辨率、排序、缩略图、布局密度 |
| [BIZ-ORGANIZE](#biz-organize) | 星标、标签图集、多选、批量添加、撤销 |
| [BIZ-VIEWER](#biz-viewer) | 鉴赏、翻图、缩放、全屏、信息抽屉、草稿、重试保存 |
| [BIZ-STATE](#biz-state) | 个人设置、持久化、重启恢复、只读降级、测试数据隔离 |
| [BIZ-THEME](#biz-theme) | 樱花、夜幕、夜樱、晴空、星夜、外观切换、设置页、主题资源 |
| [BIZ-YOZAKURA](#biz-yozakura) | 夜樱画集、已冻结、不再维护、待替换 |
| [BIZ-STUDIO-HOME](#biz-studio-home) | 藏馆首页、续看、分馆、全局搜索、样片 |
| [BIZ-STUDIO-PATHS](#biz-studio-paths) | 自选路径、留影、彩页、记录目录、只读来源 |
| [BIZ-STUDIO-THEATER](#biz-studio-theater) | 放映台、时间轴分镜、保存截图、跳回原片 |
| [BIZ-STUDIO-GALLERY](#biz-studio-gallery) | 画片、收藏、手记、原像素、翻图与回原章 |
| [BIZ-STUDIO-READING](#biz-studio-reading) | EPUB、原声、伴读、歌词和音频焦点 |
| [BIZ-STUDIO-SERIES](#biz-studio-series) | 作品关联、版本候选、手动改绑与撤销 |
| [BIZ-ATELIER-NOVELS](#biz-atelier-novels) | 艺术室、轻小说文库、书海、珍藏分组、EPUB 导入、虚拟化阅读、续读 |
| [BIZ-LAUNCH](#biz-launch) | 默认入口、构建、发布、启动参数、兼容模式 |

## BIZ-LAUNCH

**当前版本的启动与发布**

- Windows x64 发布物统一生成到 `dist/atelier/映集.exe`。统一脚本默认先发布再启动，`-Build` 只发布，`-NoBuild` 复用已发布文件。应用默认打开艺术室，`--atelier` 也可显式打开，`--studio` 和 `--classic` 保留原有界面及本地数据入口。[统一入口](../scripts/gallery.ps1) · [应用入口](../src/App.xaml.cs)
- 验收需检查重复启动时的发布路径，并验证默认艺术室和各显式启动参数进入对应窗口。

## BIZ-ATELIER-NOVELS

**画集艺术室的轻小说文库**

- 「文库」内的「书海」合并托管目录与自选目录顶层的 EPUB，可按书名、作者筛选。最近阅读取最多 12 本已读过的书，切换封面即展开续读卡。旧进度缺少时间时排在有时间的记录之后。自选目录只读，单本异常独立处理。[窗口](../src/Features/Atelier/AtelierWindow.xaml.cs) · [最近阅读](../src/Features/Novels/NovelRecentStrip.xaml)
- 书架在全窗壁纸上使用渐进虚化。画集作品详情可将原图设为文库壁纸，书架铃铛可切换默认图或历史图。当前选择随设置保存，源文件失效时回到默认图。[文库壁纸](../src/Features/Atelier/AtelierWindow.NovelWallpaper.cs)
- 「珍藏」按用户命名的分组排列大封面。书卡星标可收藏、改组或移除，留空归入「未分组」。分组、成员和最近阅读时间按 EPUB 路径持久化于 `atelier.json`。[本地设置](../src/Features/Atelier/AtelierStore.cs)
- 支持复制本地 EPUB，或从轻之国度单本书籍页的公开同站 `.epub` 链接导入。只收原档，不爬阅读页、不跟踪外站或解锁资源，不保存账号、用户、评论；线上文件须通过书脊及正文、内嵌位图检查。站点当前公开抽查未找到合格直链。兼容既有カクヨム及青空文库文本转换入口。[原档导入](../src/Features/Novels/NativeNovelImport.cs) · [文本导入](../src/Features/Novels/NovelImport.cs)
- 新导入集中存放在 `%LOCALAPPDATA%\PrismShelf\novels\epub`（可用 `PRISMSHELF_DATA` 隔离）。原档按 SHA-256 去重；失败或取消不发布半成品。阅读器支持目录、左右键切章、插画放大、专注、字号和行距、晴空与星夜。`atelier.json` 按文件路径保存章节、正文块位置及滚动比例，兼容旧版章号和比例记录。[阅读器](../src/Features/Novels/NovelReaderView.xaml) · [本地设置](../src/Features/Atelier/AtelierStore.cs)
- 阅读时按当前书脊条目流式解析，首屏先展示。长段落分块，正文缓存随章释放，视口复用控件并按需载入插画。当前章节的 XHTML 上限为 32 MiB。[章节缓存](../src/Features/Reading/EpubReaderChapter.cs) · [阅读器](../src/Features/Novels/NovelReaderView.xaml.cs)
- `-NovelOnly -NovelBooks <目录>` 验证筛选、收藏分组、切章、双外观和重启续读。`-NovelOnly -NovelStress` 自动生成大章节，核验首屏控件数量、末段可达及恢复、原 EPUB 内容完整。[桌面验收](../verify/verify-atelier.ps1)

## BIZ-STUDIO-HOME

**进入藏馆与搜索**

- `--studio` 窗口按已选来源展示首页。空配置内置三镜 18 秒的《雨停之前》，选定本地图源后可直接进入画集。`Ctrl+K` 搜索已索引的各馆作品，方向键与 Enter 可打开，Esc 收起；F5 重扫已选来源。[首页](../src/Features/Home/StudioHome.xaml) · [目录与搜索](../src/Shell/StudioWindow.Library.cs)
- 首页以片边显示实际断点，最近留影可直达画集。搜索列出媒介名称、可用的作品缩略图与标题。
- `--classic` 或 `PRISMSHELF_CLASSIC=1` 打开经典图片客户端与原有整理记录。[应用入口](../src/App.xaml.cs)
- 验收：空配置打开样片、从搜索直达作品、退出搜索后返回原位置。[藏馆回归](../verify/verify-studio.ps1)

## BIZ-STUDIO-PATHS

**用户选择所有媒体来源与输出**

- 读取页分别注册番剧、EPUB、图片、原声目录与工作台索引。保存页分别注册留影、彩页、个人记录。初次均未选择，目录修改在应用后生效，输出和输入不得重叠。[设置页](../src/Features/Paths/PathsView.xaml.cs)
- 选择分类后只展开该项的当前位置。工作台索引使用文件选择器，其余位置使用目录选择器。首次留影可在设置中看到刚截取的帧、标题与时间，应用目录选择后保存该帧。
- 仅路径引导存在应用目录（`PRISMSHELF_DATA` 可隔离）。收藏、手记与进度未选记录目录时留在会话，注册后在选定目录原子写入。溯源随 PNG 保存，选取保存位置后可重新读取。[StudioStore](../src/Storage/StudioStore.cs)
- 验收：清空隔离配置，检查八个位置；在选定输出保存，再重启核对留影与记录。

## BIZ-STUDIO-THEATER

**时间轴、留影与回看**

- `TheaterView` 支持原创分镜样片与 Windows 可解码的本地视频。时间轴可预览，点击或拖动完成时定位；空格播放暂停，方向键前后五秒，S 留影。[放映台](../src/Features/Theater/TheaterView.xaml.cs) · [输入](../src/Features/Theater/TheaterView.Input.cs)
- 控制层支持音量、静音和本地选集，可选择外挂 SRT 字幕。在系统播放接口未提供可选内封轨道时显示对应能力状态。
- 留影交给窗口保存。未选路径时保留当前帧，存盘成功后生成画集入口。回看留影定位到保存时刻并暂停，退出可回同一幅画片，回看不覆盖原追番进度。[窗口](../src/Shell/StudioWindow.xaml.cs)
- 验收：在隔离目录定位样片到指定秒数、留影、打开画片、回到原时刻，重启再验。

## BIZ-STUDIO-GALLERY

**画集和有出处的收藏**

- 画集汇总选定的本地图库、工作台索引、留影与彩页，并附原创分镜。大图双击锚点缩放、拖拽平移，键盘与边缘入口翻图。收藏状态与作品手记按标识保存，留影回原片，含来源的彩页可回原章。[画集](../src/Features/SceneGallery/SceneGalleryView.xaml.cs)
- 墙上可按来源筛选、多选作品并追加标签。批量操作返回每张图片实际新增的标签，撤销时保留此前存在的标签。
- 默认入口或 `--atelier` 打开画集艺术室：只读读取 `manifest.jsonl` 或文件夹，包含「展厅 / 典藏目录 / 我的收藏 / 灵感探索」四路由、命令式下拉搜索（`Ctrl+K`）、全窗柔焦磨砂玻璃与晴空/星夜双外观持久化。[画集原型](../src/Features/Atelier/AtelierWindow.xaml.cs) · [V007 设计归档](../design/versions/V007-atelier-glass/README.md) · [原型验收](../verify/verify-atelier.ps1)
- 艺术室的[壁纸详情](../src/Features/Atelier/AtelierLightbox.xaml)沿用侧栏、搜索框和双外观。左侧画框与右侧信息卡并排，画面两侧箭头和方向键沿当前序列翻页。底部[同组画作](../src/Features/Atelier/AtelierFilmstrip.xaml)每组最多五张，点选缩略图同步主图、序号及信息卡。单张作品收起翻页入口和缩略带。返回时恢复来源页面。
- 验收：从墙打开、翻图、返回，检查当前画片位置；收藏、写手记并重启；从已保存的留影回放。

## BIZ-STUDIO-READING

**轻量 EPUB 与音频会话**

- 阅读器解析 EPUB 容器、书脊、正文与内嵌插画；内置原创试读。保存彩页保留书籍相对路径与章节身份。[EPUB](../src/Features/Reading/EpubBook.cs) · [会话](../src/Features/Reading/ReadingSession.cs)
- 原声页读取已选本地音轨，可在会话内为章节选伴读，离开页面继续播放。进入放映台暂停原声，离开后按进入前的状态恢复。未配置音乐库时显示设置入口。
- 未读章节纸封首次点按只揭开预览，再次点按才进入章节。跨页播放时显示共用的迷你音签，可调音量、暂停或回到原声页。
- 验收：打开试读与本地 EPUB、导出插图，从画集返回原章；切换原声、文库和放映台检查声音交接。

## BIZ-STUDIO-SERIES

**由用户确认作品关联**

- 从番剧页「作品关联」或全局搜索进入。按用户所选目录推荐同名作品，显示来源与可识别的年份。选择后再确认，允许改绑、忽略及撤销。会话关联与已选记录目录分别保存。[匹配](../src/Features/Series/SeriesCatalog.cs) · [记录](../src/Features/Series/SeriesSession.cs)
- 验收：以两个版本匹配相同书目，确认第二版、撤销，检查两次结果及磁盘源文件。

## BIZ-SOURCE

**素材来源与刷新**

- 工作台模式从 `DSH_HOME`（缺省为用户目录下的 `.dsh`）定位 `dsh-imagegen/gallery`，按 `index.json` 的 `entries[].images[]` 读取 `images` 内的文件。普通文件夹模式递归读取支持的图片，跳过隐藏、系统目录及重解析点。两种模式都只读素材。
- 作品标识参与个人整理数据关联。工作台使用 `dsh:` 加索引文件名，本地文件使用 `file:` 加大写绝对路径。更改此规则需评估已有星标和标签的兼容性。关联 [BIZ-STATE](#biz-state)。
- 画廊索引更新或本地文件变化触发合并刷新。切源取消旧扫描，清空旧来源的筛选与选择。当前来源索引暂时读坏时保留上次成功结果，缺失的作品计数提示，其余作品仍可浏览。
- 入口依次为 `Library.Load`（解析）、`MainWindow.Watch` / `Reload`（刷新）、`SwitchSource`（切源）。[Library.cs](../src/Catalog/Library.cs) · [MainWindow.xaml.cs](../src/Shell/MainWindow.xaml.cs) · [MainWindow.Shell.cs](../src/Shell/MainWindow.Shell.cs)
- 验收可用子文件夹放一张竖图并追加另一张，再用临时画廊制造缺图和半写索引，检查计数与上次可用结果。[界面回归](../verify/verify-ui.ps1)

## BIZ-BROWSE

**樱花与夜幕的搜索、筛选和作品墙**

- 普通画廊按画幅、格式、像素长边筛选，可按加入时间、总像素或标题排序。长边分组覆盖竖图和横图。搜索按空格拆词，每个词都须在标题、提示词、模型、文件名或个人标签中命中，忽略大小写。
- 首页在符合条件时展示焦点封面。密度调整影响排布，滚动只创建视口附近的作品控件。缩略图在内存中复用，后台解码和取消由 `Pictures.Read` 负责。
- 先找 `MainWindow.Apply`（筛选和排序）、`UpdateCover`（焦点规则）、`PhotoWall.SetItems`（呈现）。[MainWindow.xaml.cs](../src/Shell/MainWindow.xaml.cs) · [MainWindow.Shell.cs](../src/Shell/MainWindow.Shell.cs) · [PhotoWall.cs](../src/Features/Gallery/PhotoWall.cs) · [Pictures.cs](../src/Imaging/Pictures.cs)
- 验收可用一张竖向大图和一张横图组合画幅与分辨率，再用分布在标题、标签中的两个词搜索，核对结果计数与可打开的作品。夜樱索引另见 [BIZ-YOZAKURA](#biz-yozakura)。

## BIZ-ORGANIZE

**收藏、标签与批量整理**

- 星标和标签按作品 ID 记录。普通标签图集按标签聚合作品。多选后可给选中作品追加标签，忽略大小写去重。保存失败回滚内存变更，保留输入供重试。
- 撤销根据操作前后快照只移除本次新增的标签，保留之后添加的其他标签。单件编辑草稿及失败后的导航归 [BIZ-VIEWER](#biz-viewer)，存储位置归 [BIZ-STATE](#biz-state)。
- 先找 `Toggle`、`SetTags`、`BatchApply`，再按需找 `UndoClick` 与夜樱事件接线。图集由 `CollectionPages.ShowTags` 生成。[MainWindow.xaml.cs](../src/Shell/MainWindow.xaml.cs) · [MainWindow.Shell.cs](../src/Shell/MainWindow.Shell.cs) · [CollectionPages.xaml.cs](../src/Features/Gallery/CollectionPages.xaml.cs)
- 验收可把已有同名标签和未打标的两张作品一起批量打标，撤销后分别检查原标签与新增标签，再重启核对星标。[界面回归](../verify/verify-ui.ps1)

## BIZ-VIEWER

**鉴赏与未保存草稿**

- 从作品墙进入时，查看器沿传入的作品序列翻页。`Z` 切换适应与原始像素，`I` 控制详情，`F11` 控制全屏。退出回到对应浏览视图。
- 翻页、返回和关闭窗口都要处理标签草稿。保存失败时显示详情、保留输入并停在当前作品。显式重试成功后继续待执行的翻页或退出，也可选择放弃并退出。
- 先找 `Viewer.Commit`、`Step`、`RequestExit` 与 `SaveExplicitly`。窗口负责 `OpenSequence`、`ReturnToWall` 和全屏切换。[Viewer.xaml.cs](../src/Features/Viewer/Viewer.xaml.cs) · [Viewer.xaml](../src/Features/Viewer/Viewer.xaml) · [MainWindow.Shell.cs](../src/Shell/MainWindow.Shell.cs)
- 验收可在隔离设置目录模拟写入失败后尝试翻页，再恢复写入并重试，确认标签落盘且只翻一页。关联 [BIZ-ORGANIZE](#biz-organize) 与 [BIZ-STATE](#biz-state)。

## BIZ-STATE

**个人数据的保存与恢复**

- 默认以 `%LOCALAPPDATA%\PrismShelf\library.json` 保存星标、标签、当前文件夹、外观、墙面密度、封面和花瓣偏好。设置 `PRISMSHELF_DATA` 可覆盖个人数据目录，用于隔离验收。
- 缺少设置文件时使用默认值。已有设置读取失败时本次会话以只读方式浏览，保护原文件。写入时先生成同目录临时文件，再替换目标。
- 状态结构与磁盘读写找 `Preferences.Load` / `Save`，会话级读写失败处理找 `MainWindow` 构造函数与 `Save`。作品 ID 来源见 [BIZ-SOURCE](#biz-source)。[Preferences.cs](../src/Storage/Preferences.cs) · [MainWindow.xaml.cs](../src/Shell/MainWindow.xaml.cs)
- 验收可指定空的隔离目录，保存并重启核对偏好。再使用格式损坏的设置文件启动，确认能浏览，退出后原文件内容仍在。

## BIZ-THEME

**外观选择与窗口装配**

- 当前运行版本中樱花、夜幕共享主画廊布局，夜樱切换到画集视图。`Theme.Normalize` 将旧 `minimal` 值映射为夜幕，未知值回到樱花。外观选择保存在个人设置。
- 艺术室使用晴空、星夜双外观，当前视觉基准见 [V007 艺术室设计](../design/versions/V007-atelier-glass/README.md)。
- 主题色和资源更新找 `Theme.Apply`，窗口切换找 `MainWindow.ApplyAppearance`，普通设置页找 `CollectionPages.ShowSettings`。[Theme.cs](../src/Presentation/Theme.cs) · [MainWindow.xaml.cs](../src/Shell/MainWindow.xaml.cs) · [CollectionPages.xaml.cs](../src/Features/Gallery/CollectionPages.xaml.cs) · [MainWindow.xaml](../src/Shell/MainWindow.xaml)
- 验收可逐一切换三种外观、打开同一作品并返回，再重启核对外观。夜樱现状归 [BIZ-YOZAKURA](#biz-yozakura)。

## BIZ-YOZAKURA

**夜樱画集（已冻结 · 不再维护）**

- 夜樱画集是经典模式的兼容主题，功能及视觉方案已冻结。
- 现存行为：书脊提供「封面」「全卷」「章」「奥付」四个入口；打开作品、收藏、批量打标、切换来源和外观通过事件交回窗口，沿用共享查看器和个人数据。关联 [BIZ-ORGANIZE](#biz-organize) 与 [BIZ-THEME](#biz-theme)。
- 入口位于 `YozakuraView.UpdateData` / `NavigateTo`、`YozakuraEditorial.BuildChapters` 与 `MainWindow.InitializeShell`。[YozakuraView.xaml.cs](../src/Features/Yozakura/YozakuraView.xaml.cs) · [YozakuraView.xaml](../src/Features/Yozakura/YozakuraView.xaml) · [YozakuraControls.cs](../src/Features/Yozakura/YozakuraControls.cs) · [MainWindow.Shell.cs](../src/Shell/MainWindow.Shell.cs)
- 过渡期回归仍沿用 [界面回归](../verify/verify-ui.ps1) 确认无回退。
