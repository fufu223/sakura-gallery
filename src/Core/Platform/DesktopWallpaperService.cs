using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PrismShelf.Core.Diagnostics;

namespace PrismShelf.Core.Platform;

/// <summary>Windows 桌面壁纸缩放与铺排方式。</summary>
public enum WallpaperFitMode
{
    Fill,
    Fit,
    Stretch,
    Center,
    Span,
}

/// <summary>可用显示器描述（供多屏壁纸菜单显示）。</summary>
/// <param name="Id">系统显示器设备路径 ID。</param>
/// <param name="Label">面向用户的简称（如「显示器 1」）。</param>
public sealed record MonitorInfo(string Id, string Label);

/// <summary>
/// Windows 桌面壁纸设置服务：优先通过 <c>IDesktopWallpaper</c> COM 接口支持多屏独立设置与铺排模式，
/// 失败时安全回退至 Win32 <c>SystemParametersInfoW</c> + 注册表样式设置。
/// </summary>
public static class DesktopWallpaperService
{
    private const int SpiSetDeskWallpaper = 0x0014;
    private const int SpifUpdateIniFile = 0x01;
    private const int SpifSendChange = 0x02;

    private static readonly Guid DesktopWallpaperClsid = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");

    /// <summary>枚举当前已连接的显示器（COM 不可用时返回空列表）。</summary>
    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        IDesktopWallpaper? com = null;
        try
        {
            com = CreateCom();
            if (com is null) return [];
            com.GetMonitorDevicePathCount(out uint count);
            var list = new List<MonitorInfo>((int)count);
            for (uint i = 0; i < count; i++)
            {
                com.GetMonitorDevicePathAt(i, out string id);
                if (!string.IsNullOrWhiteSpace(id))
                {
                    list.Add(new MonitorInfo(id, $"显示器 {i + 1}"));
                }
            }
            return list;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            AppLogger.Warn("枚举显示器失败，回退单屏壁纸模式", ex);
            return [];
        }
        finally
        {
            ReleaseCom(com);
        }
    }

    /// <summary>将指定本地图片设为 Windows 桌面壁纸。</summary>
    public static (bool Success, string Message) SetWallpaper(
        string imagePath,
        WallpaperFitMode mode = WallpaperFitMode.Fill,
        string? monitorId = null)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || !File.Exists(imagePath))
        {
            return (false, "找不到指定的图片文件，无法设为桌面壁纸。");
        }

        string fullPath = Path.GetFullPath(imagePath);
        string modeLabel = DescribeMode(mode);

        IDesktopWallpaper? com = null;
        try
        {
            com = CreateCom();
            if (com is not null)
            {
                com.SetPosition(ToComPosition(mode));
                com.SetWallpaper(monitorId, fullPath);
                return (true, monitorId is null
                    ? $"已设为桌面壁纸（{modeLabel}）。"
                    : $"已设为指定显示器壁纸（{modeLabel}）。");
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or PlatformNotSupportedException or UnauthorizedAccessException)
        {
            AppLogger.Warn("IDesktopWallpaper 设置失败，尝试 Win32 SystemParametersInfo 回退", ex);
        }
        finally
        {
            ReleaseCom(com);
        }

        return SetWallpaperFallback(fullPath, mode, modeLabel);
    }

    private static (bool Success, string Message) SetWallpaperFallback(string fullPath, WallpaperFitMode mode, string modeLabel)
    {
        try
        {
            string style = mode switch
            {
                WallpaperFitMode.Fill => "10",
                WallpaperFitMode.Fit => "6",
                WallpaperFitMode.Stretch => "2",
                WallpaperFitMode.Span => "22",
                _ => "0",
            };
            using (var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop", writable: true))
            {
                key?.SetValue("WallpaperStyle", style, RegistryValueKind.String);
                key?.SetValue("TileWallpaper", "0", RegistryValueKind.String);
            }
            bool ok = SystemParametersInfoW(SpiSetDeskWallpaper, 0, fullPath, SpifUpdateIniFile | SpifSendChange);
            return ok
                ? (true, $"已设为桌面壁纸（{modeLabel}）。")
                : (false, "系统拒绝更新桌面壁纸。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLogger.Warn("Win32 回退设置桌面壁纸失败", ex);
            return (false, $"设置桌面壁纸失败：{ex.Message}");
        }
    }

    private static IDesktopWallpaper? CreateCom()
    {
        var type = Type.GetTypeFromCLSID(DesktopWallpaperClsid);
        return type is null ? null : Activator.CreateInstance(type) as IDesktopWallpaper;
    }

    private static void ReleaseCom(object? instance)
    {
        if (instance is not null && Marshal.IsComObject(instance))
        {
            try
            {
                Marshal.ReleaseComObject(instance);
            }
            catch (Exception)
            {
            }
        }
    }

    private static DesktopWallpaperPosition ToComPosition(WallpaperFitMode mode) => mode switch
    {
        WallpaperFitMode.Fill => DesktopWallpaperPosition.Fill,
        WallpaperFitMode.Fit => DesktopWallpaperPosition.Fit,
        WallpaperFitMode.Stretch => DesktopWallpaperPosition.Stretch,
        WallpaperFitMode.Span => DesktopWallpaperPosition.Span,
        _ => DesktopWallpaperPosition.Center,
    };

    private static string DescribeMode(WallpaperFitMode mode) => mode switch
    {
        WallpaperFitMode.Fill => "填充",
        WallpaperFitMode.Fit => "适应",
        WallpaperFitMode.Stretch => "拉伸",
        WallpaperFitMode.Span => "跨屏",
        _ => "居中",
    };

    private enum DesktopWallpaperPosition
    {
        Center = 0,
        Tile = 1,
        Stretch = 2,
        Fit = 3,
        Fill = 4,
        Span = 5,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [ComImport]
    [Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] out string wallpaper);
        void GetMonitorDevicePathAt(uint monitorIndex, [MarshalAs(UnmanagedType.LPWStr)] out string monitorID);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID, out NativeRect displayRect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(DesktopWallpaperPosition position);
        void GetPosition(out DesktopWallpaperPosition position);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(int uAction, int uParam, string lpvParam, int fuWinIni);
}
