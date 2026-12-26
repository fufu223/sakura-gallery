# V008 · 轻小说文库方案 B 重构 · 实机证据 R002

返回[V008 设计归档](../../../../design/versions/V008-atelier-cel/README.md) · 对比首轮[实机证据 R001](../R001/README.md)

## 验证范围与产物哈希

- 发布路径：`dist\atelier\映集.exe`（`5,205,103` 字节）
- `EXE_SHA256`：`1BF36081CEC9EC8E677B6564F822144DCA972147266646A7D8FAD72D79C79DB5`
- 业务索引校验：`.agent\tools\business.ps1 -Check`（退出码 `0`，共 4 个业务章节）
- 画集回归：`verify\verify-atelier.ps1 -Dataset "F:\DSH\workspace\datasets"`（退出码 `0`，`HERO_COMPACT_BOUNDS=PASS (cuts=5)`，`ATELIER_RUN=verify/runs/atelier-b7b6475d`）
- 文库长章压力与全流程回归：`verify\verify-atelier.ps1 -NovelOnly -NovelStress`（退出码 `0`，`NOVEL_FIRST_VISIBLE_MS=283`、`NOVEL_FIRST_REALIZED=14`、`NOVEL_VIRTUAL_RESTORE=PASS`、`NOVEL_ILLUSTRATION=PASS`、`NOVELS=PASS`，`ATELIER_RUN=verify/runs/atelier-bf1d1ad0`）

## 分页实机截图

与设计归档 `r02` 主图逐字节相同的截图直接引用归档主图。

| 编号 | 页面 / 状态 | 分辨率 | 实机截图 |
| --- | --- | --- | --- |
| P09 | 轻小说书海（方案 B · 晴空） | 1280×800 | [11-novel-shelf-sky.png](../../../../design/versions/V008-atelier-cel/P09-novel-shelf/r02/screen.png) |
| P09 | 轻小说珍藏分组墙（晴空 + 灵动胶囊） | 1280×800 | [14-novel-favorites.png](P09-novel-shelf/14-novel-favorites.png) |
| P09 | 轻小说最近阅读手风琴（星夜） | 1280×800 | [15-novel-recent-starlight.png](P09-novel-shelf/15-novel-recent-starlight.png) |
| P10 | 内置阅读器（晴空外框 + 晴空纸页） | 1280×800 | [12-novel-reading-sky.png](../../../../design/versions/V008-atelier-cel/P10-novel-reader/r02/screen.png) |
| P10 | 内置阅读器（晴空外框 + 独立星夜深读） | 1280×800 | [13-novel-reading-starlight.png](P10-novel-reader/13-novel-reading-starlight.png) |
