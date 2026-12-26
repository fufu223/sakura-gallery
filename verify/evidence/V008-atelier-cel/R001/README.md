# V008 · 赛璐璐影棚画集艺术室与轻小说文库 · 实机证据 R001

返回[V008 设计归档](../../../../design/versions/V008-atelier-cel/README.md)

## 验证范围与产物哈希

- 发布路径：`dist\atelier\映集.exe`（`5,187,695` 字节）
- `EXE_SHA256`：`80A7686975528D3BF7E6305E479591DDA78B2E2D533CDFDE4A9BFAA33AAAD81A`
- 画集回归：`verify\verify-atelier.ps1 -Dataset "F:\DSH\workspace\datasets"`（退出码 `0`，含 `HERO_COMPACT_BOUNDS=PASS (cuts=5)`，`ATELIER_RUN=verify/runs/atelier-83803762`）
- 文库真实双书回归：`verify\verify-atelier.ps1 -NovelOnly -NovelBooks <双本 EPUB 目录>`（退出码 `0`，`NOVELS=PASS`，`ATELIER_RUN=verify/runs/atelier-9f0fb4c7`）
- 长章虚拟化压测：`verify\verify-atelier.ps1 -NovelOnly -NovelStress`（退出码 `0`，`NOVEL_FIRST_VISIBLE_MS=273`、`NOVEL_FIRST_REALIZED=14`、`NOVEL_VIRTUAL_RESTORE=PASS`、`NOVEL_ILLUSTRATION=PASS`、`ATELIER_RUN=verify/runs/atelier-72a14ca7`）

## 分页实机截图

与设计归档逐字节相同的截图直接引用归档主图。

| 编号 | 页面 / 状态 | 分辨率 | 实机截图 |
| --- | --- | --- | --- |
| P01 | 展厅首页（晴空） | 1280×800 | [01-exhibition-home-1280.png](../../../../design/versions/V008-atelier-cel/P01-exhibition/r01/screen.png) |
| P01 | 展厅首页（宽屏适配） | 1920×1080 | [10-exhibition-1920.png](P01-exhibition/10-exhibition-1920.png) |
| P01 | 展厅首页（最小尺寸长标题 `CUT 02` 防挤压） | 960×620 | [12-exhibition-compact-960.png](P01-exhibition/12-exhibition-compact-960.png) |
| P02 | 展厅分镜画墙 | 1280×800 | [02-exhibition-wall-1280.png](../../../../design/versions/V008-atelier-cel/P02-wall/r01/screen.png) |
| P02 | 画墙 · 斜切透卡模式 | 1280×800 | [03-exhibition-cel-mode-1280.png](P02-wall/03-exhibition-cel-mode-1280.png) |
| P03 | 典藏目录总览 | 1280×800 | [04-collections-catalog-1280.png](../../../../design/versions/V008-atelier-cel/P03-collections/r01/screen.png) |
| P03 | 典藏目录详情 | 1280×800 | [05-collection-detail-1280.png](P03-collections/05-collection-detail-1280.png) |
| P04 | 我的收藏 | 1280×800 | [06-favorites-1280.png](../../../../design/versions/V008-atelier-cel/P04-favorites/r01/screen.png) |
| P05 | 灵感探索 | 1280×800 | [07-explore-1280.png](../../../../design/versions/V008-atelier-cel/P05-explore/r01/screen.png) |
| P06 | 实时下拉搜索面板 | 1280×800 | [11-search-dropdown-1280.png](../../../../design/versions/V008-atelier-cel/P06-search-dropdown/r01/screen.png) |
| P07 | 嵌入式壁纸详情页 | 1280×800 | [08-lightbox-1280.png](../../../../design/versions/V008-atelier-cel/P07-lightbox/r01/screen.png) |
| P08 | 星夜展厅深色外观 | 1280×800 | [09-starlight-theme-1280.png](../../../../design/versions/V008-atelier-cel/P08-starlight-theme/r01/screen.png) |
| P09 | 轻小说书海（晴空） | 1280×800 | [11-novel-shelf-sky.png](../../../../design/versions/V008-atelier-cel/P09-novel-shelf/r01/screen.png) |
| P09 | 轻小说珍藏分组墙 | 1280×800 | [14-novel-favorites.png](P09-novel-shelf/14-novel-favorites.png) |
| P09 | 轻小说最近阅读（星夜） | 1280×800 | [15-novel-recent-starlight.png](P09-novel-shelf/15-novel-recent-starlight.png) |
| P10 | 内置阅读器（晴空纸页） | 1280×800 | [12-novel-reading-sky.png](../../../../design/versions/V008-atelier-cel/P10-novel-reader/r01/screen.png) |
| P10 | 内置阅读器（星夜深读） | 1280×800 | [13-novel-reading-starlight.png](P10-novel-reader/13-novel-reading-starlight.png) |
