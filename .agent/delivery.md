# 验证、提交与交付

## 提交格式

一次提交表达一个可独立审阅和回退的目的。将实现、对应验证和业务文档放在同一次提交中。标题使用 `图标 type(scope): 中文动宾短句`。从下表按类型选一个图标，图标后留一个空格。scope 采用受影响组件的稳定名称，如 `atelier`、`novels`、`reading`、`agent`。例如 `🐛 fix(novels): 修复长章恢复时未保留独立夜读外观的问题`。

| 图标与类型 | 用途 |
| --- | --- |
| ✨ `feat` | 增加用户能力 |
| 🐛 `fix` | 修复偏离预期的行为 |
| ♻️ `refactor` | 调整代码结构 |
| ⚡ `perf` | 改进性能 |
| 📝 `docs` | 更新文档 |
| 🎨 `style` | 调整代码格式 |
| ✅ `test` | 增补验证 |
| 📦 `build` | 调整构建或依赖 |
| 🔧 `chore` | 维护工程配置与工具 |

对外契约不兼容时保留类型对应的图标，使用 `图标 type(scope)!: 摘要`，正文用 `BREAKING CHANGE:` 说明旧数据或调用方的迁移方式。涉及持久化、跨组件或非直观修复时，正文交代原因、影响的 `BIZ-*` 编号和验证结果。提交、打标签和推送按用户授权执行。

## 多人或多 Agent 协作

按业务编号与文件划分修改范围。跨组件任务指定一人负责集成，共享文件和业务索引由同一人回写。交接时列出已改文件、受影响编号、验证命令与结果。集成人复核合并后的差异，执行跨组件场景的验证。

## 验证范围

| 改动 | 最小验证与证据 |
| --- | --- |
| 文档、入口、业务索引 | 运行索引工具的 `-Check`，用相关编号实际读取一次，核对指向的源码符号或脚本。 |
| 包号、责任路径、设计版本或页面修订 | 运行[分包校验](tools/packages.ps1)。修改校验逻辑时同时运行[分包正反例](tools/test-packages.ps1)，交付发布包时加 `-RequireOutputs`。 |
| C#、XAML、资源、项目或构建参数 | 用下列发布命令构建。产物写入 `dist/atelier/`，记录退出码与哈希。 |
| 可见交互、素材装载、设置恢复 | 构建后在可交互的 Windows 桌面运行 `verify-atelier.ps1`（画集、双书、压测）。 |
| 数据格式或兼容性 | 在 `PRISMSHELF_DATA` 隔离目录验证旧配置兼容、保存和重启恢复。 |

```powershell
# 从仓库根目录按验证范围选择命令
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Check
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\packages.ps1 -RequireOutputs
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\test-packages.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\gallery.ps1 -Build
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -Dataset <测试图库目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelBooks <双本 EPUB 目录>
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -NovelOnly -NovelStress
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -BgmOnly
powershell -NoProfile -ExecutionPolicy Bypass -File .\verify\verify-atelier.ps1 -AnimeOnly
```

当前版本使用[四馆桌面验收](../verify/verify-atelier.ps1)（画集 / 文库 / 原声 / 番剧），交付记录发布路径、退出码、产物哈希与证据位置。[构建入口](../scripts/gallery.ps1) · [V009 实机证据](../verify/evidence/V009-atelier-flow/R001/README.md)

## 交付前核对

1. 对照需求检查改动范围、组件依赖、方法契约与失败路径。
2. 对照涉及的业务编号检查规则、索引词、源码符号和验收场景，并在同一变更中回写。
3. 检查 `git status --short` 和本次差异，逐项选择本次文件，排除构建产物、临时运行目录和个人数据。
4. 交付说明写明**改变了什么、关联的编号、实际验证结果**。
