using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Core.Platform;

/// <summary>
/// Windows 10/11 原生无框窗口壳体实现：
/// 移除 <c>AllowsTransparency</c> 后通过 <c>WindowChrome</c> 与 Win32 消息恢复
/// Snap Layouts（<c>HTMAXBUTTON</c>）、任务栏防遮挡、DWM 圆角/暗色标题栏及多屏安全位置记忆。
/// </summary>
public sealed class WindowChromeService : IWindowChromeService
{
    private const double DefaultCaptionHeight = 54;
    private const double MinWindowWidthDip = 960;
    private const double MinWindowHeightDip = 640;
    private const double MinVisibleIntersectionArea = 240 * 120;

    private const int WmGetMinMaxInfo = 0x0024;
    private const int WmNcHitTest = 0x0084;
    private const int WmNcLButtonDown = 0x00A1;
    private const int WmNcLButtonUp = 0x00A2;
    private const int WmNcMouseLeave = 0x02A2;
    private const int HtMaxButton = 9;

    private const uint MonitorDefaultToNearest = 0x00000002;
    private const uint MonitorInfoPrimaryFlag = 0x00000001;
    private const uint AbmGetState = 0x00000004;
    private const uint AbmGetTaskbarPos = 0x00000005;
    private const int AbsAutoHide = 0x00000001;

    private const int AbeLeft = 0;
    private const int AbeTop = 1;
    private const int AbeRight = 2;
    private const int AbeBottom = 3;

    private const int DwmWaUseImmersiveDarkMode = 20;
    private const int DwmWaWindowCornerPreference = 33;
    private const int DwmWaSystemBackdropType = 38;
    private const int DwmWcpRound = 2;
    private const int DwmSbtNone = 1;
    private const int DwmSbtMainWindow = 2;

    private readonly Func<FrameworkElement?> maxButtonProvider;
    private readonly Func<bool>? isOverlayCoveringChrome;
    private readonly Func<WindowPlacement?> loadPlacement;
    private readonly Action<WindowPlacement> savePlacement;
    private readonly bool allowRestorePlacement;

    private Window? attachedWindow;
    private WindowChrome? chrome;
    private bool maxButtonPressed;
    private bool maxButtonHovered;
    private bool pendingMaximizeRestore;
    private bool lastLightTheme = true;
    private bool lastUseMica;
    private Rect lastNormalBounds = Rect.Empty;

    /// <summary>创建原生窗口壳体服务。</summary>
    public WindowChromeService(
        Func<FrameworkElement?> maxButtonProvider,
        Func<WindowPlacement?> loadPlacement,
        Action<WindowPlacement> savePlacement,
        bool allowRestorePlacement,
        Func<bool>? isOverlayCoveringChrome = null)
    {
        this.maxButtonProvider = maxButtonProvider;
        this.loadPlacement = loadPlacement;
        this.savePlacement = savePlacement;
        this.allowRestorePlacement = allowRestorePlacement;
        this.isOverlayCoveringChrome = isOverlayCoveringChrome;
    }

    /// <inheritdoc />
    public void Attach(Window window)
    {
        attachedWindow = window;
        chrome = new WindowChrome
        {
            CaptionHeight = DefaultCaptionHeight,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false,
        };
        WindowChrome.SetWindowChrome(window, chrome);

        window.SourceInitialized += OnSourceInitialized;
        window.LocationChanged += (_, _) => CaptureNormalBounds();
        window.SizeChanged += (_, _) => CaptureNormalBounds();
        window.StateChanged += (_, _) => CaptureNormalBounds();
        window.Loaded += OnWindowLoaded;
        window.Closing += (_, _) => SavePlacement(window);

        if (allowRestorePlacement)
        {
            RestorePlacement(window);
        }
        CaptureNormalBounds();
    }

    /// <inheritdoc />
    public void ApplyBackdrop(bool lightTheme, bool useMica)
    {
        lastLightTheme = lightTheme;
        lastUseMica = useMica;
        if (attachedWindow is null)
        {
            return;
        }

        IntPtr hwnd = new WindowInteropHelper(attachedWindow).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int build = Environment.OSVersion.Version.Build;
        try
        {
            if (build >= 19041)
            {
                int darkMode = lightTheme ? 0 : 1;
                DwmSetWindowAttribute(hwnd, DwmWaUseImmersiveDarkMode, ref darkMode, sizeof(int));
            }
            if (build >= 22000)
            {
                int cornerPreference = DwmWcpRound;
                DwmSetWindowAttribute(hwnd, DwmWaWindowCornerPreference, ref cornerPreference, sizeof(int));
            }
            if (build >= 22621)
            {
                int backdrop = useMica ? DwmSbtMainWindow : DwmSbtNone;
                DwmSetWindowAttribute(hwnd, DwmWaSystemBackdropType, ref backdrop, sizeof(int));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            AppLogger.Warn("当前系统不支持部分 DWM 外观属性，已回退纯实色背景", ex);
        }
    }

    /// <inheritdoc />
    public void SetCaptionHeight(double height)
    {
        if (chrome is not null)
        {
            chrome.CaptionHeight = Math.Max(0, height);
        }
    }

    /// <inheritdoc />
    public void SavePlacement(Window window)
    {
        CaptureNormalBounds();
        if (lastNormalBounds.IsEmpty || !IsValidSize(lastNormalBounds.Width, lastNormalBounds.Height))
        {
            double w = window.RestoreBounds.IsEmpty ? window.Width : window.RestoreBounds.Width;
            double h = window.RestoreBounds.IsEmpty ? window.Height : window.RestoreBounds.Height;
            double l = window.RestoreBounds.IsEmpty ? window.Left : window.RestoreBounds.Left;
            double t = window.RestoreBounds.IsEmpty ? window.Top : window.RestoreBounds.Top;
            if (!IsValidSize(w, h) || double.IsNaN(l) || double.IsNaN(t))
            {
                return;
            }
            lastNormalBounds = new Rect(l, t, w, h);
        }

        var placement = new WindowPlacement
        {
            Left = Math.Round(lastNormalBounds.Left, 1),
            Top = Math.Round(lastNormalBounds.Top, 1),
            Width = Math.Round(lastNormalBounds.Width, 1),
            Height = Math.Round(lastNormalBounds.Height, 1),
            IsMaximized = window.WindowState == WindowState.Maximized,
        };
        savePlacement(placement);
    }

    /// <inheritdoc />
    public void RestorePlacement(Window window)
    {
        WindowPlacement? placement = loadPlacement();
        if (placement is null || !IsValidSize(placement.Width, placement.Height))
        {
            return;
        }

        var savedRect = new Rect(placement.Left, placement.Top, placement.Width, placement.Height);
        var (workAreas, primaryWorkArea) = GetMonitorWorkAreasDip();

        double maxOverlapArea = 0;
        foreach (Rect workArea in workAreas)
        {
            Rect intersection = Rect.Intersect(savedRect, workArea);
            if (!intersection.IsEmpty)
            {
                maxOverlapArea = Math.Max(maxOverlapArea, intersection.Width * intersection.Height);
            }
        }

        if (maxOverlapArea < MinVisibleIntersectionArea)
        {
            // 副屏已拔出或坐标严重越界：钳制宽高不超过主屏工作区并居中显示。
            if (!primaryWorkArea.IsEmpty)
            {
                window.Width = Math.Max(MinWindowWidthDip, Math.Min(placement.Width, primaryWorkArea.Width));
                window.Height = Math.Max(MinWindowHeightDip, Math.Min(placement.Height, primaryWorkArea.Height));
            }
            else
            {
                window.Width = Math.Max(MinWindowWidthDip, placement.Width);
                window.Height = Math.Max(MinWindowHeightDip, placement.Height);
            }
            window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            AppLogger.Info($"窗口记忆位置越界（保存={placement.Left},{placement.Top}），已钳制并居中至主屏");
        }
        else
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = placement.Left;
            window.Top = placement.Top;
            window.Width = Math.Max(MinWindowWidthDip, placement.Width);
            window.Height = Math.Max(MinWindowHeightDip, placement.Height);
        }

        lastNormalBounds = new Rect(window.Left, window.Top, window.Width, window.Height);
        pendingMaximizeRestore = placement.IsMaximized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (attachedWindow is null)
        {
            return;
        }
        if (PresentationSource.FromVisual(attachedWindow) is HwndSource source)
        {
            source.AddHook(WndProcHook);
        }
        ApplyBackdrop(lastLightTheme, lastUseMica);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (pendingMaximizeRestore && attachedWindow is not null)
        {
            pendingMaximizeRestore = false;
            attachedWindow.WindowState = WindowState.Maximized;
        }
    }

    private void CaptureNormalBounds()
    {
        if (attachedWindow is null || attachedWindow.WindowState != WindowState.Normal)
        {
            return;
        }
        double width = attachedWindow.ActualWidth > 0 ? attachedWindow.ActualWidth : attachedWindow.Width;
        double height = attachedWindow.ActualHeight > 0 ? attachedWindow.ActualHeight : attachedWindow.Height;
        if (IsValidSize(width, height) && double.IsFinite(attachedWindow.Left) && double.IsFinite(attachedWindow.Top))
        {
            lastNormalBounds = new Rect(attachedWindow.Left, attachedWindow.Top, width, height);
        }
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WmGetMinMaxInfo:
                ApplyMonitorWorkArea(hwnd, lParam);
                handled = true;
                return IntPtr.Zero;
            case WmNcHitTest:
                return HandleNcHitTest(lParam, ref handled);
            case WmNcLButtonDown:
                if (wParam.ToInt32() == HtMaxButton)
                {
                    maxButtonPressed = true;
                    handled = true;
                }
                return IntPtr.Zero;
            case WmNcLButtonUp:
                if (wParam.ToInt32() == HtMaxButton && maxButtonPressed && attachedWindow is not null)
                {
                    maxButtonPressed = false;
                    attachedWindow.WindowState = attachedWindow.WindowState == WindowState.Maximized
                        ? WindowState.Normal
                        : WindowState.Maximized;
                    handled = true;
                }
                return IntPtr.Zero;
            case WmNcMouseLeave:
                maxButtonPressed = false;
                SetMaxButtonHover(false);
                return IntPtr.Zero;
            default:
                return IntPtr.Zero;
        }
    }

    private IntPtr HandleNcHitTest(IntPtr lParam, ref bool handled)
    {
        if (isOverlayCoveringChrome?.Invoke() == true)
        {
            SetMaxButtonHover(false);
            return IntPtr.Zero;
        }

        FrameworkElement? maxButton = maxButtonProvider();
        if (maxButton is null || !maxButton.IsVisible || !maxButton.IsLoaded || maxButton.ActualWidth <= 0 || maxButton.ActualHeight <= 0)
        {
            SetMaxButtonHover(false);
            return IntPtr.Zero;
        }

        // 带符号 16 位解包，防止副屏负坐标溢出成大整数。
        int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));

        try
        {
            Point topLeft = maxButton.PointToScreen(new Point(0, 0));
            Point bottomRight = maxButton.PointToScreen(new Point(maxButton.ActualWidth, maxButton.ActualHeight));
            if (x >= topLeft.X && x <= bottomRight.X && y >= topLeft.Y && y <= bottomRight.Y)
            {
                SetMaxButtonHover(true);
                handled = true;
                return new IntPtr(HtMaxButton);
            }
        }
        catch (InvalidOperationException)
        {
            // 控件尚未挂载到有效 PresentationSource 时安全跳过。
        }

        SetMaxButtonHover(false);
        return IntPtr.Zero;
    }

    private void SetMaxButtonHover(bool hovered)
    {
        if (maxButtonHovered == hovered)
        {
            return;
        }
        maxButtonHovered = hovered;
        FrameworkElement? maxButton = maxButtonProvider();
        if (maxButton is not null)
        {
            maxButton.Tag = hovered ? "nc-hover" : null;
        }
    }

    private void ApplyMonitorWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        IntPtr monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (monitor == IntPtr.Zero)
        {
            return;
        }

        var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
        {
            return;
        }

        var mmi = Marshal.PtrToStructure<MinMaxInfo>(lParam);
        int left = info.rcWork.left - info.rcMonitor.left;
        int top = info.rcWork.top - info.rcMonitor.top;
        int width = info.rcWork.right - info.rcWork.left;
        int height = info.rcWork.bottom - info.rcWork.top;

        // 启用任务栏自动隐藏时内缩 2px，确保鼠标贴边能正常唤出任务栏。
        var stateData = new AppBarData { cbSize = Marshal.SizeOf<AppBarData>() };
        if ((SHAppBarMessage(AbmGetState, ref stateData).ToInt64() & AbsAutoHide) != 0)
        {
            var posData = new AppBarData { cbSize = Marshal.SizeOf<AppBarData>() };
            if (SHAppBarMessage(AbmGetTaskbarPos, ref posData) != IntPtr.Zero)
            {
                switch (posData.uEdge)
                {
                    case AbeLeft: left += 2; width -= 2; break;
                    case AbeTop: top += 2; height -= 2; break;
                    case AbeRight: width -= 2; break;
                    default: height -= 2; break;
                }
            }
            else
            {
                height -= 2;
            }
        }

        mmi.ptMaxPosition.x = left;
        mmi.ptMaxPosition.y = top;
        mmi.ptMaxSize.x = Math.Max(0, width);
        mmi.ptMaxSize.y = Math.Max(0, height);

        if (attachedWindow is not null)
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(attachedWindow);
            mmi.ptMinTrackSize.x = (int)Math.Round(MinWindowWidthDip * dpi.DpiScaleX);
            mmi.ptMinTrackSize.y = (int)Math.Round(MinWindowHeightDip * dpi.DpiScaleY);
        }

        Marshal.StructureToPtr(mmi, lParam, fDeleteOld: true);
    }

    private static (List<Rect> WorkAreas, Rect PrimaryWorkArea) GetMonitorWorkAreasDip()
    {
        var areas = new List<Rect>();
        Rect primary = Rect.Empty;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr _, ref NativeRect _, IntPtr _) =>
        {
            var info = new MonitorInfo { cbSize = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(hMonitor, ref info))
            {
                double scaleX = 1.0;
                double scaleY = 1.0;
                try
                {
                    if (GetDpiForMonitor(hMonitor, 0, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
                    {
                        scaleX = dpiX / 96.0;
                        scaleY = dpiY / 96.0;
                    }
                }
                catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
                {
                    // 旧版系统回退 96 DPI。
                }

                var rect = new Rect(
                    info.rcWork.left / scaleX,
                    info.rcWork.top / scaleY,
                    (info.rcWork.right - info.rcWork.left) / scaleX,
                    (info.rcWork.bottom - info.rcWork.top) / scaleY);
                areas.Add(rect);
                if ((info.dwFlags & MonitorInfoPrimaryFlag) != 0)
                {
                    primary = rect;
                }
            }
            return true;
        }, IntPtr.Zero);

        if (primary.IsEmpty && areas.Count > 0)
        {
            primary = areas[0];
        }
        return (areas, primary);
    }

    private static bool IsValidSize(double width, double height) =>
        double.IsFinite(width) && double.IsFinite(height) && width >= MinWindowWidthDip && height >= MinWindowHeightDip;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref NativeRect lprcMonitor, IntPtr dwData);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("shell32.dll")]
    private static extern IntPtr SHAppBarMessage(uint dwMessage, ref AppBarData pData);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int x;
        public int y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public NativeRect rcMonitor;
        public NativeRect rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint ptReserved;
        public NativePoint ptMaxSize;
        public NativePoint ptMaxPosition;
        public NativePoint ptMinTrackSize;
        public NativePoint ptMaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AppBarData
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public NativeRect rc;
        public IntPtr lParam;
    }
}
