# V007 · 画集梦幻磨砂玻璃视觉升级

返回[设计归档](../../README.md) · 查看[V007 实机证据 R001](../../../verify/evidence/V007-atelier-glass/R001/README.md) · [R002（壁纸详情页）](../../../verify/evidence/V007-atelier-glass/R002/README.md) · 原图哈希清单：[manifest.tsv](manifest.tsv)

## 优化要点

- 应用外框改为 `16px` 圆角（`AllowsTransparency` + `WindowShell.Clip` + `WM_GETMINMAXINFO` 最大化贴边不遮任务栏）
- 补齐左右分栏柔光渐变过渡（`RailBg` 水平渐变 + `RailTransitionOverlay`）与上下滚动渐变雾化过渡（`HeaderTransitionOverlay` + `FooterTransitionOverlay`）
- 修复点击「番剧」后置图层及切回「画集」残留 Bug，将 `DrawerOverlay` 置为 `ZIndex=60`、`Lightbox` 置为 `ZIndex=80` 并在路由切换时主动收起抽屉
- 轮播切图驱动全窗模糊背景 `480ms` 平滑交叉淡入淡出（轮播内保持清晰锐利、整窗背景随当前主图同步柔焦渐变）

## 页面与修订索引

| 编号 | 页面 | 修订 | 摘要 | 截图 |
| --- | --- | --- | --- | --- |
| P01 | 展厅首页（圆角与全窗模糊联动） | r01 | `16px` 圆角窗口、左右/底端渐变过渡、轮播清晰与整窗模糊联动 | [P01 r01](P01-exhibition/r01/screen.png) |
| P02 | 作品墙与上下滚动过渡 | r01 | 滚动时顶栏实净磨砂 + 顶部/底部双端渐隐雾化过渡 | [P02 r01](P02-wall-transition/r01/screen.png) |
| P03 | 典藏目录 | r01 | `14px` 半透磨砂拼贴目录卡与实心天蓝筛选胶囊 | [P03 r01](P03-collections/r01/screen.png) |
| P04 | 我的收藏 | r01 | 收藏展架与磨砂标签同步适配全域柔光背景 | [P04 r01](P04-favorites/r01/screen.png) |
| P05 | 灵感探索 | r01 | 画师索引与分层标签配合半透背景渲染 | [P05 r01](P05-explore/r01/screen.png) |
| P06 | 实时下拉搜索面板 | r01 | 磨砂下拉浮层与缩略图直达条目 | [P06 r01](P06-search-dropdown/r01/screen.png) |
| P07 | 沉浸看图器 | r01 | 修复层级置顶全屏覆盖鉴赏与右侧信息面板 | [P07 r01](P07-lightbox/r01/screen.png) |
| P08 | 星夜展厅深色外观 | r01 | 深靛星夜柔光背景、深透玻璃导轨与高亮蓝发光缩略图 | [P08 r01](P08-starlight-theme/r01/screen.png) |
| P09 | 壁纸详情页 | r01 | 侧栏与顶栏常驻的嵌入式详情：主图配半透信息卡，底部同组画作缩略带 | [P09 r01](P09-wallpaper-detail/r01/screen.png) |
