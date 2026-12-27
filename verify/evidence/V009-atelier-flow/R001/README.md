# V009 · 雅集流光（Atelier Flow）· 实机证据 R001

返回[V009 设计归档](../../../../design/versions/V009-atelier-flow/README.md)

> 本证据于 2026-12-27 晚间按当前实现重新构建 `dist\atelier\映集.exe` 并重跑四馆验收，设计归档 14 页主图（`r01`）与 `manifest.tsv` 同步重拍 / 重算。

## 验证范围与产物哈希

- 发布路径：`dist\atelier\映集.exe`（`46,812,470` 字节）
- `EXE_SHA256`：`86120F806779A82A8E8F8A7079852412434E36E64A963A2B1E1978AC525519BE`
- 画集回归：`verify\verify-atelier.ps1 -Dataset "F:\DSH\workspace\datasets"`（退出码 `0`，`HERO_COMPACT_BOUNDS=PASS (cuts=5)`，`ATELIER_RUN=verify/runs/atelier-aa6848a7`）
- 文库与压测回归：`verify\verify-atelier.ps1 -NovelOnly -NovelStress`（退出码 `0`，`NOVELS=PASS`，`NOVEL_FIRST_VISIBLE_MS=284`、`NOVEL_FIRST_REALIZED=14`、`NOVEL_VIRTUAL_RESTORE=PASS`、`NOVEL_ILLUSTRATION=PASS`，`ATELIER_RUN=verify/runs/atelier-54e4bd7a`）
- 原声回归：`verify\verify-atelier.ps1 -BgmOnly`（退出码 `0`，`BGM=PASS`，`ATELIER_RUN=verify/runs/atelier-5f8027ce`）
- 番剧回归：`verify\verify-atelier.ps1 -AnimeOnly`（退出码 `0`，`ANIME_WEAK_NETWORK=PASS OPEN_MS=1051 FAST_LINE_MS=1652`、`ANIME_CATALOG_RECOVERY=PASS`、`ANIME=PASS`，`ATELIER_RUN=verify/runs/atelier-c759321c`）

## 分页实机截图

与设计归档逐字节相同的主图直接引用归档路径。

| 编号 | 页面 / 状态 | 分辨率 | 实机截图 |
| --- | --- | --- | --- |
| P01 | 展厅首页（晴空） | 1280×800 | [01-exhibition-home-1280.png](../../../../design/versions/V009-atelier-flow/P01-exhibition/r01/screen.png) |
| P01 | 展厅首页（宽屏适配） | 1920×1080 | [10-exhibition-1920.png](P01-exhibition/10-exhibition-1920.png) |
| P01 | 展厅首页（最小尺寸防挤压） | 960×620 | [12-exhibition-compact-960.png](P01-exhibition/12-exhibition-compact-960.png) |
| P02 | 展厅分镜画墙 | 1280×800 | [02-exhibition-wall-1280.png](../../../../design/versions/V009-atelier-flow/P02-wall/r01/screen.png) |
| P02 | 画墙 · 斜切透卡模式 | 1280×800 | [03-exhibition-cel-mode-1280.png](P02-wall/03-exhibition-cel-mode-1280.png) |
| P03 | 典藏目录总览 | 1280×800 | [04-collections-catalog-1280.png](../../../../design/versions/V009-atelier-flow/P03-collections/r01/screen.png) |
| P03 | 典藏目录详情 | 1280×800 | [05-collection-detail-1280.png](P03-collections/05-collection-detail-1280.png) |
| P04 | 我的收藏 | 1280×800 | [06-favorites-1280.png](../../../../design/versions/V009-atelier-flow/P04-favorites/r01/screen.png) |
| P05 | 灵感探索 | 1280×800 | [07-explore-1280.png](../../../../design/versions/V009-atelier-flow/P05-explore/r01/screen.png) |
| P06 | 实时下拉搜索面板 | 1280×800 | [11-search-dropdown-1280.png](../../../../design/versions/V009-atelier-flow/P06-search-dropdown/r01/screen.png) |
| P07 | 嵌入式壁纸详情页 | 1280×800 | [08-lightbox-1280.png](../../../../design/versions/V009-atelier-flow/P07-lightbox/r01/screen.png) |
| P08 | 星夜暗房深色外观 | 1280×800 | [09-starlight-theme-1280.png](../../../../design/versions/V009-atelier-flow/P08-starlight-theme/r01/screen.png) |
| P09 | 轻小说书海（晴空） | 1280×800 | [11-novel-shelf-sky.png](../../../../design/versions/V009-atelier-flow/P09-novel-shelf/r01/screen.png) |
| P09 | 轻小说珍藏分组墙 | 1280×800 | [14-novel-favorites.png](P09-novel-shelf/14-novel-favorites.png) |
| P09 | 轻小说最近阅读（星夜） | 1280×800 | [15-novel-recent-starlight.png](P09-novel-shelf/15-novel-recent-starlight.png) |
| P10 | 内置阅读器（晴空纸页） | 1280×800 | [12-novel-reading-sky.png](../../../../design/versions/V009-atelier-flow/P10-novel-reader/r01/screen.png) |
| P10 | 内置阅读器（星夜深读） | 1280×800 | [13-novel-reading-starlight.png](P10-novel-reader/13-novel-reading-starlight.png) |
| P11 | 原声唱片馆（晴空） | 1280×800 | [15-bgm-shelf-sky.png](../../../../design/versions/V009-atelier-flow/P11-bgm-shelf/r01/screen.png) |
| P11 | 原声唱片馆（星夜） | 1280×800 | [16-bgm-shelf-starlight.png](P11-bgm-shelf/16-bgm-shelf-starlight.png) |
| P12 | 跨馆伴读灵动胶囊 | 1280×800 | [17-bgm-companion.png](../../../../design/versions/V009-atelier-flow/P12-bgm-companion/r01/screen.png) |
| P13 | 在线番剧放映馆（晴空） | 1280×800 | [18-anime-hall-sky.png](../../../../design/versions/V009-atelier-flow/P13-anime-hall/r01/screen.png) |
| P13 | 在线番剧放映馆（星夜） | 1280×800 | [19-anime-hall-starlight.png](P13-anime-hall/19-anime-hall-starlight.png) |
| P13 | 追番页状态筛选 | 1280×800 | [24-anime-follow-page.png](P13-anime-hall/24-anime-follow-page.png) |
| P13 | 取消追番撤销 Toast | 1280×800 | [25-anime-follow-undo.png](P13-anime-hall/25-anime-follow-undo.png) |
| P14 | 在线多源放映室 | 1280×800 | [20-anime-player.png](../../../../design/versions/V009-atelier-flow/P14-anime-player/r01/screen.png) |
| P14 | 放映室 · 规则源抽屉挂起 | 1280×800 | [21-anime-player-drawer.png](P14-anime-player/21-anime-player-drawer.png) |
| P14 | 放映室 · 星夜选集面板 | 1280×800 | [22-anime-player-episodes-dark.png](P14-anime-player/22-anime-player-episodes-dark.png) |
| P14 | 放映室 · 窄窗适配 | 980×680 | [23-anime-player-narrow.png](P14-anime-player/23-anime-player-narrow.png) |
