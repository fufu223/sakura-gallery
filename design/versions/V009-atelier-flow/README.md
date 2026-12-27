# V009 · 雅集流光（Atelier Flow）

返回[设计归档](../../README.md) · 查看实机证据：[R001](../../../verify/evidence/V009-atelier-flow/R001/README.md) · 原图哈希清单：[manifest.tsv](manifest.tsv) · 设计契约：[DESIGN.md](../../../DESIGN.md)

## 设计要点

- 雅集流光（Atelier Flow）：温润宣纸底 / 星夜暗房双外观、`1px` 发丝线、`12–18px` 柔和圆角、零硬偏移黑阴影，补齐 6 枚语义状态 Token、`AtelierFocusVisual` 键盘焦点环与统一 `ToastHost`。
- 左侧 `82px` 浮岛导轨 + 顶部 `54px` 通栏无框原生 `WindowChrome` 页眉（支持 `PerMonitorV2` DPI、Win11 Snap Layouts、任务栏防遮挡与多屏位置记忆）。
- `AtelierWindow.xaml` 瘦身至 `335` 行纯壳体：画集四路由/搜索/抽屉拆入 `Gallery/` 独立控件，`NovelShelfView` 独立并通过回调解耦，列表统一 `Recycling` / `VirtualizingWrapPanel`，缩略图 `360/720/1280` 三档 + 并发去重 + `2 GiB` LRU。
- 文库支持纯文字 EPUB 导入、`sha256:` 内容哈希去重与磁盘缓存；原声馆惰性加载且切离后以跨馆伴读灵动胶囊驻留；番剧馆外置播放器、SSRF/XSS/流式代理加固、弹弹play 真实两步弹幕与 `VirtualizingWrapPanel` 海报墙。

## 页面与修订索引

> 下列 14 页 `r01` 主图已于 2026-12-27 按当前实现重新构建并重拍，`manifest.tsv` 哈希、字节数与像素尺寸同步重算。

| 编号 | 页面 | 修订 | 摘要 | 截图 |
| --- | --- | --- | --- | --- |
| P01 | 展厅首页（Hero 扉页） | r01 | 晴空宣纸底、左轨浮岛、40/60 分栏 Hero 与策展主题带 | [P01 r01](P01-exhibition/r01/screen.png) |
| P02 | 展厅分镜画墙 | r01 | `1px` 发丝线分镜拼贴墙、三档缩略图与 `Recycling` 虚拟化 | [P02 r01](P02-wall/r01/screen.png) |
| P03 | 典藏目录 | r01 | `VirtualizingWrapPanel` 拼贴目录卡与并行封面解码 | [P03 r01](P03-collections/r01/screen.png) |
| P04 | 我的收藏 | r01 | 实时计数与三大默认珍藏展架 | [P04 r01](P04-favorites/r01/screen.png) |
| P05 | 灵感探索 | r01 | 画师索引卡、双层视觉标签与增量展开艺术墙 | [P05 r01](P05-explore/r01/screen.png) |
| P06 | 实时下拉搜索面板 | r01 | `Ctrl+K` 120ms 防抖下拉浮层与直达条目 | [P06 r01](P06-search-dropdown/r01/screen.png) |
| P07 | 嵌入式壁纸详情页 | r01 | 顶栏左轨常驻、信息卡与柔和发丝线同组画作缩略带 | [P07 r01](P07-lightbox/r01/screen.png) |
| P08 | 星夜暗房深色外观 | r01 | 暗房蓝黑底色、统一深色子控件与电光蓝交互高亮 | [P08 r01](P08-starlight-theme/r01/screen.png) |
| P09 | 轻小说书海（独立 `NovelShelfView`） | r01 | 晴空/星夜统一、`100px` 窗景横幅、`VirtualizingWrapPanel` 书海与哈希去重 | [P09 r01](P09-novel-shelf/r01/screen.png) |
| P10 | 内置阅读器（晴空纸页） | r01 | 流式虚拟化长章解析、目录栏与独立阅读外观 | [P10 r01](P10-novel-reader/r01/screen.png) |
| P11 | 原声唱片馆 | r01 | 温润宣纸唱片架、CD 侧标 Obi + 唱片盘、曲目清单与 6 路氛围混音 | [P11 r01](P11-bgm-shelf/r01/screen.png) |
| P12 | 跨馆伴读灵动胶囊 | r01 | 切至文库或画集时原声退居底部非阻塞悬浮灵动胶囊 | [P12 r01](P12-bgm-companion/r01/screen.png) |
| P13 | 在线番剧放映馆 | r01 | 影棚画报橱窗、今日新番放送条与虚拟化热门海报墙 | [P13 r01](P13-anime-hall/r01/screen.png) |
| P14 | 在线多源放映室 | r01 | WebView2 沙箱、外置播放器、防重叠 Canvas 弹幕与多源切线面板 | [P14 r01](P14-anime-player/r01/screen.png) |
