# 全仓分包与设计修订编号

从业务索引找到要改的行为，再按分包清单找代码、文档和验证的责任路径。在交接或交付中同时写业务号（如 `BIZ-STUDIO-THEATER`）和涉及的包号（如 `CMP-012`、`VER-004`）。[业务索引](BUSINESS.md) · [分包清单](packages.json) · [组件边界](components.md)

## 分配与迁移

| 类别 | 包号 | 包含的现有路径举例 |
| --- | --- | --- |
| 代码组件 | `CMP-NNN` | `CMP-006` 负责 `src/Shell/`，`CMP-010` 负责 `src/Features/Home/`，`CMP-012` 负责 `src/Features/Theater/` |
| 文档 | `DOC-NNN` | `DOC-002` 负责治理文档与登记清单，`DOC-003` 负责业务索引，`DOC-005` 负责版本方案及其页面修订 |
| 验证 | `VER-NNN` | `VER-001` 负责业务校验，`VER-002` 负责分包校验与回归，`VER-004` 负责藏馆交互回归 |
| 资源 | `RES-NNN` | `RES-002` 负责 `src/Assets/Fonts/` 及许可，`RES-003` 负责 `src/Assets/Frames/` |
| 发布 | `REL-NNN` | `REL-001` 负责构建、启动入口和生成的 `dist/atelier/映集.exe` |

1. 新增职责时，在同一类别取下一个未用的三位正整数，登记 `id`、`name` 和非空 `paths` 数组。使用相对于仓库根的 `/` 分隔路径，文件填完整文件名，目录以 `/` 结尾并包含后代。每个文件恰有一个包负责。
2. 已有包内增加文件由该目录包自然覆盖。新增同级组件（例如 `src/Features/` 下的另一个馆）要单独登记。清单同时覆盖根文件、脚本与资源。校验排除 Git、IDE、本机设置、构建中间目录、`dist/` 及 `verify/runs/`，发布交付时用 `-RequireOutputs` 检查清单的 `outputs`。
3. 职责延续而目录移动或名称改变时，保留包号，修改路径、相关文档链接和业务入口。拆包时由原职责保留原号，新增独立职责取新号。合并或退役时将停用号从 `packages` 移到 `retired`，保留历史引用，校验会拒绝复用退役号。

## 一个方案、一页、一次修订

设计档案使用 `design/versions/VNNN-slug/PNN-slug/rNN/screen.png`。例如 `V007/P01/r01` 可直接定位到艺术室展厅首页的第一稿。[首页原稿](../design/versions/V007-atelier-glass/P01-exhibition/r01/screen.png) · [设计档案入口](../design/README.md)

- 每个分支的文件树只保留一个当前设计版本及对应证据。更新设计版本时，旧版文件留在 Git 历史中。版本目录独立存放 `README.md`（本版方案和页面目录）与 `manifest.tsv`（本版原图核验清单）。将版本页链接登记到设计档案入口。
- 页号在版本内唯一，允许 `P00`，页号后的短名使用小写 ASCII 字母、数字、连字符。修订号只在本页内使用，从 `r01` 起。独立修订写入下一个目录，保留旧稿；版本间可以复用页号。
- 每个修订目录有且仅有一张主图，PNG 原件用 `screen.png`，JPEG 原件用 `screen.jpg`。说明或补充附件就近存放。将主图链接追加到本版页面目录。
- 版本清单的 UTF-8 表头依次为 `path`、`sha256`、`bytes`、`width`、`height`，列以制表符分隔，每个主图占一行。`path` 从版本目录起算，SHA-256 取原始文件字节，宽高取解码像素。校验逐图比对清单，漏记、多记或内容不符都会报告路径。

## 使用与验收

在 Windows 仓库根目录运行。全仓校验检查当前分支是否只有一个设计版本、证据是否与该版本一致，并核对包号、路径归属、文档链接、页面编号、修订主图和图清单。现行业务章节、条目锚点和大小预算由原业务工具校验。[分包校验](tools/packages.ps1) · [正反例回归](tools/test-packages.ps1) · [业务校验](tools/business.ps1)

```powershell
# 查看单个包的真实职责和路径
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -Id CMP-012
# 日常全仓校验，加 -RequireOutputs 验证发布文件已生成且非空
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1
# 在临时仓库运行正例及逐项破坏的反例
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
```

各工具成功退出 `0`，失败退出非零。测试脚本对每个反例同时断言退出码与失败原因，并在结束时清理本次临时目录。涉及设计图内容和归档来源的审阅仍需对照原稿，清单提供的是当前文件的一致性证据。
