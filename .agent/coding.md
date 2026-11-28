# 代码格式与方法注释

格式规则作用于新增和实际修改的代码。编辑器读取根配置，Git 属性决定已约定文件的检出行尾。格式化范围限定在本次修改，方便审阅业务差异。[EditorConfig](../.editorconfig) · [Git 属性](../.gitattributes)

| 类型 | 编写规则 |
| --- | --- |
| C# | 4 空格，CRLF，文件级命名空间，`using` 放命名空间外。多行块的花括号独占一行，每行一条语句。类型、方法、属性用 `PascalCase`，参数、局部变量和普通私有字段用 `camelCase`。新增返回 `Task` 的异步方法用 `Async` 后缀。 |
| XAML 与项目文件 | 2 空格。XAML 使用 CRLF，层级反映视觉树，长属性列表按作用分行，主题色引用已有资源键。交互控件维持可访问名称及稳定的 AutomationId。 |
| PowerShell 与 CMD | CRLF。`.ps1` 使用带 BOM 的 UTF-8，兼容 Windows PowerShell 5.1。可复用脚本以 `$PSScriptRoot` 定位资源，失败返回非零退出码。 |
| Markdown | UTF-8、LF，稳定的标题与相对链接。所有文本文件保留末尾换行，清除行尾空格。 |

C# 保留可空引用类型检查。文件流、监听器和取消令牌源由创建方管理生命周期。界面事件可以使用 `async void`，其他异步流程返回 `Task` 并传递取消令牌。捕获取消时区别于读取或保存失败。

## 哪些方法需要注释

- 新增或改变的公共 API、跨组件调用的 `internal` 方法写 `/// <summary>`，说明调用意图与可观察的结果。存在单位、空值语义、特殊返回值、调用线程、取消、磁盘写入或可恢复异常时，在 `<param>`、`<returns>`、`<remarks>` 或 `<exception>` 写明相应契约。实现接口时优先用 `<inheritdoc/>`。
- 私有方法中的兼容分支、并发时序、回滚或看似可删的防护，用 `//` 就近写明原因和需要维持的条件。常规事件转发与取值器用清楚的命名表达。修改签名或失败语义时一并更新注释。
- PowerShell 工具入口用注释帮助记录用途、参数和失败条件。XAML 注释适合记录特殊资源或焦点顺序的原因。历史改动原因放在提交记录中。

以下示例基于现有的查看器关闭方法。返回值的解释告诉窗口调用方何时应取消关闭。[Viewer.xaml.cs](../Features/Viewer/Viewer.xaml.cs)

```csharp
/// <summary>尝试保存当前标签草稿并退出鉴赏。</summary>
/// <returns>已退出时为 true。保存失败时为 false，调用方应保持查看器打开。</returns>
public bool RequestExit()
```
