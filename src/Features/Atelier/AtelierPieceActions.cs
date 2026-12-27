using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PrismShelf.Core.Diagnostics;
using PrismShelf.Core.Platform;
using PrismShelf.Core.Ui;

namespace PrismShelf.Atelier;

/// <summary>画集右键菜单宿主回调（供 <see cref="PieceTile"/> 与 <see cref="AtelierLightbox"/> 复用）。</summary>
internal sealed record PieceActionContext(
    AtelierStore Store,
    IToastService? Toast,
    Action? FavoritesChanged,
    Func<string, bool>? SetNovelWallpaper);

/// <summary>
/// 统一构建画作右键操作菜单并提供复制图像、复制路径、设为桌面壁纸与资源管理器定位动作。
/// </summary>
internal static class AtelierPieceActions
{
    /// <summary>供 <see cref="PieceTile"/> 按需弹出右键菜单的共享宿主回调。</summary>
    internal static PieceActionContext? SharedContext { get; set; }

    /// <summary>按当前作品与收藏状态动态填充右键菜单。</summary>
    internal static void PopulateMenu(ContextMenu menu, AtelierPiece piece, PieceActionContext ctx)
    {
        menu.Items.Clear();
        menu.SetResourceReference(Control.BackgroundProperty, "DrawerBg");
        menu.SetResourceReference(Control.ForegroundProperty, "InkPrimary");
        menu.SetResourceReference(Control.BorderBrushProperty, "Hairline");

        AddItem(menu, "复制图像", () => _ = CopyImageToClipboardAsync(piece, ctx.Toast));
        AddItem(menu, "复制文件路径", () => CopyPathToClipboard(piece.FilePath, ctx.Toast));
        AddItem(menu, "使用默认程序打开", () => OpenWithDefaultApp(piece.FilePath, ctx.Toast));
        menu.Items.Add(new Separator());

        var desktopMenu = BuildDesktopWallpaperMenu(piece.FilePath, ctx.Toast);
        menu.Items.Add(desktopMenu);

        if (ctx.SetNovelWallpaper is not null)
        {
            AddItem(menu, "设为文库壁纸", () =>
            {
                bool saved = ctx.SetNovelWallpaper(piece.FilePath);
                ctx.Toast?.Show(saved ? "已设为轻小说文库壁纸。" : "已设为文库壁纸（仅当前会话有效）。",
                    saved ? ToastLevel.Success : ToastLevel.Warning);
            });
        }

        menu.Items.Add(new Separator());
        bool isFav = ctx.Store.IsFavorite(piece.FilePath);
        AddItem(menu, isFav ? "取消收藏" : "收藏画作", () =>
        {
            bool nowFav = ctx.Store.ToggleFavorite(piece.FilePath);
            ctx.FavoritesChanged?.Invoke();
            ctx.Toast?.Show(nowFav ? "已加入我的收藏。" : "已移出收藏。", ToastLevel.Info);
        });

        var shelfMenu = new MenuItem { Header = "归入珍藏展架" };
        foreach (string shelf in ctx.Store.ShelfNames)
        {
            string captured = shelf;
            var item = new MenuItem
            {
                Header = shelf,
                IsCheckable = true,
                IsChecked = ctx.Store.IsInShelf(piece.FilePath, shelf),
            };
            item.Click += (_, _) =>
            {
                bool added = ctx.Store.ToggleShelfMembership(piece.FilePath, captured);
                ctx.FavoritesChanged?.Invoke();
                ctx.Toast?.Show(added ? $"已加入展架「{captured}」。" : $"已移出展架「{captured}」。", ToastLevel.Success);
            };
            shelfMenu.Items.Add(item);
        }
        menu.Items.Add(shelfMenu);

        menu.Items.Add(new Separator());
        AddItem(menu, "在资源管理器中定位", () => RevealInExplorer(piece.FilePath, ctx.Toast));
    }

    /// <summary>构建「设为 Windows 桌面壁纸」铺排方式与多显示器子菜单。</summary>
    internal static MenuItem BuildDesktopWallpaperMenu(string filePath, IToastService? toast)
    {
        var root = new MenuItem { Header = "设为 Windows 桌面壁纸" };
        foreach (var (mode, label) in new[]
        {
            (WallpaperFitMode.Fill, "填充"),
            (WallpaperFitMode.Fit, "适应"),
            (WallpaperFitMode.Span, "跨屏"),
            (WallpaperFitMode.Center, "居中"),
        })
        {
            var captured = mode;
            AddItem(root, label, () => ApplyDesktopWallpaper(filePath, captured, null, toast));
        }

        var monitors = DesktopWallpaperService.GetMonitors();
        if (monitors.Count > 1)
        {
            root.Items.Add(new Separator());
            foreach (var mon in monitors)
            {
                var capturedId = mon.Id;
                AddItem(root, $"仅设为 {mon.Label}（填充）", () =>
                    ApplyDesktopWallpaper(filePath, WallpaperFitMode.Fill, capturedId, toast));
            }
        }

        return root;
    }

    /// <summary>异步解码原图并写入系统剪贴板。</summary>
    internal static async Task CopyImageToClipboardAsync(AtelierPiece piece, IToastService? toast)
    {
        try
        {
            var bmp = await AtelierThumbs.FullAsync(piece, 0, CancellationToken.None);
            Clipboard.SetImage(bmp);
            toast?.Show("已复制图像到剪贴板。", ToastLevel.Success);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLogger.Warn($"复制图像失败：{piece.FilePath}", ex);
            toast?.Show($"复制图像失败：{ex.Message}", ToastLevel.Error);
        }
    }

    /// <summary>复制文件路径到系统剪贴板。</summary>
    internal static void CopyPathToClipboard(string filePath, IToastService? toast)
    {
        try
        {
            Clipboard.SetText(filePath);
            toast?.Show("已复制文件路径。", ToastLevel.Success);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            toast?.Show($"复制路径失败：{ex.Message}", ToastLevel.Error);
        }
    }

    /// <summary>调用系统默认程序打开原图。</summary>
    internal static void OpenWithDefaultApp(string filePath, IToastService? toast)
    {
        if (!File.Exists(filePath))
        {
            toast?.Show("文件已不存在，无法打开。", ToastLevel.Warning);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            toast?.Show($"无法打开文件：{ex.Message}", ToastLevel.Error);
        }
    }

    /// <summary>设置 Windows 桌面壁纸并弹出统一 Toast 反馈。</summary>
    internal static void ApplyDesktopWallpaper(
        string filePath,
        WallpaperFitMode mode,
        string? monitorId,
        IToastService? toast)
    {
        var (ok, message) = DesktopWallpaperService.SetWallpaper(filePath, mode, monitorId);
        toast?.Show(message, ok ? ToastLevel.Success : ToastLevel.Error);
    }

    /// <summary>在 Windows 资源管理器中选中目标文件。</summary>
    internal static void RevealInExplorer(string filePath, IToastService? toast)
    {
        if (!File.Exists(filePath))
        {
            toast?.Show("文件已不存在，无法定位。", ToastLevel.Warning);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            toast?.Show($"无法定位文件：{ex.Message}", ToastLevel.Error);
        }
    }

    private static void AddItem(ItemsControl parent, string header, Action onClick)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => onClick();
        parent.Items.Add(item);
    }
}
