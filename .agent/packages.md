# 全仓分包与设计修订编号

从业务索引找到要改的行为，再按分包清单找代码、文档和验证的责任路径。在交接或交付中同时写业务号（如 `BIZ-ATELIER-NOVELS`）和涉及的包号（如 `CMP-017`、`VER-006`）。[业务索引](BUSINESS.md) · [分包清单](packages.json) · [组件边界](components.md)

## 分配与迁移

| 类别 | 包号 | 包含的现有路径举例 |
| --- | --- | --- |
| 代码组件 | `CMP-NNN` | `CMP-014` 负责 `src/Features/Reading/`，`CMP-016` 负责 `src/Features/Atelier/`，`CMP-017` 负责 `src/Features/Novels/` |
| 文档 | `DOC-NNN` | `DOC-002` 负责治理文档与登记清单，`DOC-003` 负责业务索引，`DOC-005` 负责 `DESIGN.md` 与当前版本设计归档 |
| 验证 | `VER-NNN` | `VER-001` 负责业务校验，`VER-002` 负责分包校验与回归，`VER-006` 负责艺术室与文库桌面回归 |
| 资源 | `RES-NNN` | `RES-002` 负责 `src/Assets/Fonts/` 及许可，`RES-003` 负责 `src/Assets/Frames/` |
| 发布 | `REL-NNN` | `REL-001` 负责构建、启动入口和生成的 `dist/atelier/映集.exe` |

1. 新增职责时，在同一类别取下一个未用的三位正整数，登记 `id`、`name` 和非空 `paths` 数组。使用相对于仓库根的 `/` 分隔路径，文件填完整文件名，目录以 `/` 结尾并包含后代。每个文件恰有一个包负责。
2. 已有包内增加文件由该目录包自然覆盖。新增同级组件要单独登记。校验排除 Git、IDE、本机设置、构建中间目录、`dist/` 及 `verify/runs/`，发布交付时用 `-RequireOutputs` 检查清单的 `outputs`。
3. 职责延续而目录移动或名称改变时，保留包号，修改路径、相关文档链接和业务入口。合并或退役时将停用号从 `packages` 移到 `retired`，保留历史引用，校验会拒绝复用退役号。

## 一个方案、一页、一次修订

设计档案使用 `design/versions/VNNN-slug/PNN-slug/rNN/screen.png`。例如 `V009/P01/r01` 定位到当前版展厅首页主图。[首页主图](../design/versions/V009-atelier-flow/P01-exhibition/r01/screen.png) · [设计档案入口](../design/README.md)

- 每个分支的文件树只保留一个当前设计版本及对应证据。更新设计版本时，旧版留在历史分支或 Git 历史中。版本目录独立存放 `README.md` 与 `manifest.tsv`。
- 页号在版本内唯一，修订号从 `r01` 起。每个修订目录有且仅有一张主图（`screen.png` 或 `screen.jpg`）。
- 版本清单的 UTF-8 表头依次为 `path`、`sha256`、`bytes`、`width`、`height`，列以制表符分隔。校验逐图比对清单，漏记、多记或内容不符都会报告路径。

## 使用与验收

在 Windows 仓库根目录运行。[分包校验](tools/packages.ps1) · [正反例回归](tools/test-packages.ps1) · [业务校验](tools/business.ps1)

```powershell
# 查看单个包的真实职责和路径
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -Id CMP-016
# 日常全仓校验，加 -RequireOutputs 验证发布文件已生成且非空
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs
# 在临时仓库运行正例及逐项破坏的反例
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
```
