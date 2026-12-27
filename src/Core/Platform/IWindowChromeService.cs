using System.Windows;

namespace PrismShelf.Core.Platform;

/// <summary>
/// Windows 原生无框窗口壳体服务：负责 <c>WindowChrome</c>、Snap Layouts、
/// 任务栏防遮挡、DWM 外观属性与多屏安全窗口位置记忆。
/// </summary>
public interface IWindowChromeService
{
    /// <summary>将原生无框窗口行为挂载到指定主窗口。</summary>
    void Attach(Window window);

    /// <summary>更新 DWM 暗色标题栏、圆角偏好与可选 Mica 背景材质。</summary>
    void ApplyBackdrop(bool lightTheme, bool useMica);

    /// <summary>动态调整标题栏拖动热区高度（例如影院全屏时置 0）。</summary>
    void SetCaptionHeight(double height);

    /// <summary>保存当前窗口的正常尺寸位置与最大化状态。</summary>
    void SavePlacement(Window window);

    /// <summary>恢复窗口位置并在副屏移除或越界时自动钳制回主屏。</summary>
    void RestorePlacement(Window window);
}
