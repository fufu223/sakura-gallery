# V006 · 头部导航重塑、下拉搜索与对称轮播图标

返回[设计归档](../../README.md) · 查看[V006 实机证据 R001](../../../verify/evidence/V006-atelier-header-hero/R001/README.md) · 原图哈希清单：[manifest.tsv](manifest.tsv)

## 优化要点

- 重塑三段式顶部栏：分段路由导航坞（激活态浮起卡片 + 底部指示条）、馆藏规模/筛选状态胶囊、右侧全圆角搜索胶囊（`Ctrl K` 键帽提示与清除按钮）及原生质感窗口控制区
- 增加吸顶头部渐变阴影过渡区（`HeaderTransitionOverlay`），随主内容区纵向滚动平滑切换底色透明度与阴影深度，消除滚动时画面与头部粘连感
- 新增命令式实时下拉搜索面板（`AtelierWindow.Search.cs`）：空态提供热门主题/画师/标签快捷入口，输入即分组直达系列、画师、标签与单幅作品并支持键盘 `↑`/`↓`/`Enter`/`Esc`
- 统一 `ChevronLeft` / `ChevronRight` 对称折线图标并修复内边距裁切与位置偏移，升级为 `40×40` 圆形磨砂玻璃按钮且不遮挡主展位徽章

## 页面与修订索引

| 编号 | 页面 | 修订 | 摘要 | 截图 |
| --- | --- | --- | --- | --- |
| P01 | 展厅首页（头部与对称轮播） | r01 | 分段导航坞、状态胶囊、`40×40` 圆形对称轮播箭头与舒展顶距 | [P01 r01](P01-exhibition/r01/screen.png) |
| P02 | 作品墙与吸顶阴影过渡 | r01 | 滚动后顶栏切换实净背景并显示顶部渐变阴影过渡带 | [P02 r01](P02-wall-transition/r01/screen.png) |
| P03 | 典藏目录 | r01 | 新版顶栏适配与系列拼贴墙顶部留白 | [P03 r01](P03-collections/r01/screen.png) |
| P04 | 我的收藏 | r01 | 收藏展架与顶部计数同步 | [P04 r01](P04-favorites/r01/screen.png) |
| P05 | 灵感探索 | r01 | 画师索引与分层标签配合新版顶栏呈现 | [P05 r01](P05-explore/r01/screen.png) |
| P06 | 实时下拉搜索面板 | r01 | 右上角命令下拉浮层、缩略图预览与分类角标直达 | [P06 r01](P06-search-dropdown/r01/screen.png) |
| P07 | 沉浸看图器 | r01 | 全屏鉴赏及信息侧栏 | [P07 r01](P07-lightbox/r01/screen.png) |
| P08 | 星夜展厅深色外观 | r01 | 深色外观同步适配顶栏导航坞、搜索胶囊与过渡阴影 | [P08 r01](P08-starlight-theme/r01/screen.png) |
