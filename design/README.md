# 映集设计归档

从紫色画片体系的留影页进入本轮设计。每个版本页都列出页面主题、修订顺序和可直接打开的原图。[当前版本 V003](versions/V003-cel/README.md) · [首次保存留影](versions/V003-cel/P00-still/r02/screen.png)

| 版本 | 本轮关注的设计问题 | 入口 |
| --- | --- | --- |
| V001 · 动画电影特刊 | 用《雨停之前》串起首页、路径、放映、阅读、伴读、画集和作品关联 | [七张页面原型](versions/V001-editorial/README.md) |
| V002 · 深靛设置双联稿 | 对照同一设置页的读取来源与保存位置 | [两种状态](versions/V002-indigo/README.md) |
| V003 · 赛璐璐画片 | 从用户实际截下的帧出发，以片耳、时间码和来源表达收藏与回看 | [页面与修订索引](versions/V003-cel/README.md) |
| V004 · 画集艺术室客户端 | 以个人二次元艺术收藏室重构画集：四路由导航、定制矢量图标、策展主题墙与双外观 | [页面与修订索引](versions/V004-atelier/README.md) |
| V005 · 画集视觉统一打磨 | 提取共享 Design Tokens 与控件样式，默认「晴空蓝白」、导航层级对齐与分级标签探索 | [页面与修订索引](versions/V005-atelier-polish/README.md) |
| V006 · 头部导航重塑与下拉搜索 | 分段导航坞、命令式实时下拉搜索（Ctrl+K）、吸顶阴影过渡与对称圆形轮播箭头 | [页面与修订索引](versions/V006-atelier-header-hero/README.md) |
| V007 · 画集梦幻磨砂玻璃视觉升级 | 全窗柔焦背景、半透玻璃导轨与顶栏胶囊、柔和投影舞台、实心渐变激活钮与壁纸详情页 | [页面与修订索引](versions/V007-atelier-glass/README.md) |

## 历史设计入口

- 图片浏览、整理与鉴赏的早期规范见[画廊设计](../DESIGN.md)。
- 夜樱的艺术方向、页面分工与实图见[夜樱设计](YOZAKURA.md)和[原型总览](yozakura/00-overview.jpg)。
- 四馆、播放器和作品关联的前期设计见[星彩剧场设计](ASTRAL_CEL.md)。

## 如何找到原图

路径按 `versions/<版本>/Pnn-<页面>/rnn/screen.<扩展名>` 排列。`Pnn` 是版本内页号，`rnn` 按有图的修订顺序编号。双联图完整保存在一份原稿中。每个版本的 `manifest.tsv` 记录原图的相对路径、SHA256、字节数、像素宽度和像素高度。JPEG 原件使用 `.jpg`，PNG 原件使用 `.png`。

原型描述设计意图。运行版本的功能和验证入口见[业务索引](../.agent/BUSINESS.md)。
