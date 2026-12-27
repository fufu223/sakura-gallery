namespace PrismShelf.Core.Platform;

/// <summary>
/// 主窗口位置与状态持久化模型（DIP 逻辑坐标）。
/// 字段名与 <c>atelier.json</c> 的 <c>WindowPlacement</c> 节点保持严格一致。
/// </summary>
public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool IsMaximized { get; set; }
}
