# 映集 · Agent 工作入口

本约定适用于整个仓库。项目按分支管理版本，当前分支仅维护 **V009 · 雅集流光**的画集艺术室、轻小说文库、原声唱片馆与在线番剧放映馆。开始改动前先从业务索引选定主题，按编号读取相关章节，再打开章节指向的源码或验证脚本。

```powershell
# 在仓库根目录运行。第一条只返回索引，第二条只返回一个主题。
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\.agent\tools\business.ps1 -Id BIZ-ATELIER-GALLERY
```

| 需要做什么 | 读哪里 |
| --- | --- |
| 定位业务、核对当前行为或更新代码入口 | [唯一业务文档](.agent/BUSINESS.md) |
| 索引未命中、变更后回写、控制文档大小 | [文档维护规则](.agent/knowledge.md) |
| 查代码、文档、验证、资源或发布物的稳定包号，登记设计版本与页面修订 | [全仓分包规则与校验](.agent/packages.md) · [分包清单](.agent/packages.json) |
| 决定代码放在哪里、组件间怎样调用 | [组件分包规范](.agent/components.md) |
| 写 C#、XAML、脚本或方法注释 | [编码规范](.agent/coding.md) |
| 选择验证范围、写提交说明和交付结果 | [提交流程](.agent/delivery.md) |

工具受限时只读业务文档开头的索引，再按 `## BIZ-…` 标题截取相应章节。按索引定位失败时先在相关文件中查符号，确认新入口后补回索引。行为、数据契约、入口或验收发生变化时，在同一变更中同步业务文档，再完成验证。
