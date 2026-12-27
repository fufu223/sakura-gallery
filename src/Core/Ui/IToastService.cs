namespace PrismShelf.Core.Ui;

/// <summary>统一非阻塞提示的语义级别。</summary>
public enum ToastLevel
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>窗口级统一非阻塞 Toast 与轻量进度条服务契约。</summary>
public interface IToastService
{
    /// <summary>弹出一条非阻塞提示；可选附带操作/撤销按钮。</summary>
    void Show(
        string message,
        ToastLevel level = ToastLevel.Info,
        string? actionText = null,
        Action? action = null,
        TimeSpan? duration = null);

    /// <summary>显示或更新一条带标识的进行中提示。</summary>
    void ShowProgress(string id, string message, double? fraction = null, Action? cancel = null);

    /// <summary>结束并收起指定标识的进度提示。</summary>
    void CompleteProgress(string id);
}
