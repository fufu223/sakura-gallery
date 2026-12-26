using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;

namespace PrismShelf.Atelier;

public partial class AtelierWindow
{
    private static readonly Uri defaultNovelWallpaper = new("pack://application:,,,/Assets/Frames/novel-dusk.jpg");
    private readonly SemaphoreSlim wallpaperDecoder = new(1);
    private CancellationTokenSource? wallpaperWork;
    private ContextMenu? wallpaperMenu;
    private bool wallpaperShelfVisible;
    private BitmapSource? defaultWallpaperImage;
    private readonly Dictionary<string, DateTime?> unavailableWallpapers = new(StringComparer.OrdinalIgnoreCase);

    private void InitializeNovelWallpaper()
    {
        Lightbox.NovelWallpaperRequested += path => store.SelectNovelWallpaper(path, fromGallery: true);
        AutomationProperties.SetAutomationId(NovelWallpaperImage, "AtelierNovelWallpaperImage");
        NovelView.IsVisibleChanged += (_, _) => SyncNovelWallpaper();
        Closed += (_, _) => HideNovelWallpaper();
    }

    private void SyncNovelWallpaper()
    {
        bool onNovelRoute = currentRoute == GalleryRoute.Novel;
        bool shelf = onNovelRoute && NovelView.IsVisible && NovelReaderHost.Content == null;
        NovelHeaderTools.Visibility = shelf ? Visibility.Visible : Visibility.Collapsed;
        NovelWallpaperBell.Visibility = shelf ? Visibility.Visible : Visibility.Collapsed;
        SetReadingScrim(onNovelRoute && !shelf);
        ApplyNovelChrome(onNovelRoute);
        if (onNovelRoute == wallpaperShelfVisible)
        {
            return;
        }
        if (onNovelRoute)
        {
            wallpaperShelfVisible = true;
            _ = LoadNovelWallpaperAsync(store.NovelWallpaperPath, persist: false);
        }
        else
        {
            HideNovelWallpaper();
        }
    }

    // 方案 B：书架壁纸在窗景档案横幅内清晰呈现，阅读器打开时才显现低饱和模糊底衬避免白闪。
    private void SetReadingScrim(bool reading)
    {
        if (NovelWallpaperLayer is null || NovelReadingScrim is null)
        {
            return;
        }
        if (reading)
        {
            NovelWallpaperLayer.Visibility = Visibility.Visible;
            NovelReadingScrim.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(
                1, TimeSpan.FromMilliseconds(220))
            {
                FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop,
                EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut }
            });
            NovelReadingScrim.Opacity = 1;
        }
        else
        {
            NovelReadingScrim.BeginAnimation(UIElement.OpacityProperty, null);
            NovelReadingScrim.Opacity = 0;
            NovelWallpaperLayer.Visibility = Visibility.Collapsed;
        }
    }

    private void HideNovelWallpaper()
    {
        wallpaperShelfVisible = false;
        wallpaperWork?.Cancel();
        if (wallpaperMenu != null)
        {
            wallpaperMenu.IsOpen = false;
        }
        NovelWallpaperLayer.Visibility = Visibility.Collapsed;
        NovelWallpaperImage.Source = null;
        NovelReaderBackdropImage.Source = null;
        if (NovelReadingScrim is not null)
        {
            NovelReadingScrim.BeginAnimation(UIElement.OpacityProperty, null);
            NovelReadingScrim.Opacity = 0;
        }
    }

    private void NovelWallpaperClick(object sender, RoutedEventArgs e)
    {
        if (!wallpaperShelfVisible || wallpaperMenu is { IsOpen: true })
        {
            return;
        }
        var menu = new ContextMenu
        {
            PlacementTarget = sender as UIElement ?? NovelWallpaperBell,
            Placement = PlacementMode.Bottom,
            MinWidth = 200,
            MaxWidth = 400,
            MaxHeight = Math.Max(160, ActualHeight * 0.65)
        };
        menu.SetResourceReference(Control.BackgroundProperty, "DrawerBg");
        menu.SetResourceReference(Control.ForegroundProperty, "InkPrimary");
        AutomationProperties.SetAutomationId(menu, "AtelierNovelWallpaperMenu");
        AutomationProperties.SetName(menu, "文库壁纸");
        menu.Items.Add(WallpaperOption(null));
        if (store.NovelWallpaperHistory.Count > 0)
        {
            menu.Items.Add(new Separator());
        }
        foreach (string path in store.NovelWallpaperHistory)
        {
            menu.Items.Add(WallpaperOption(path));
        }
        wallpaperMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(wallpaperMenu, menu))
            {
                wallpaperMenu = null;
            }
        };
        menu.IsOpen = true;
    }

    private MenuItem WallpaperOption(string? path)
    {
        string title = path == null ? "默认壁纸" : Path.GetFileName(path);
        bool available = path == null || ReadWallpaperTimestamp(path) is { } current &&
            (!unavailableWallpapers.TryGetValue(path, out var failed) || current != failed);
        var item = new MenuItem
        {
            Header = available ? title : $"{title}（已失效）",
            IsCheckable = true,
            IsChecked = string.Equals(path, store.NovelWallpaperPath, StringComparison.OrdinalIgnoreCase),
            IsEnabled = available,
            ToolTip = path
        };
        AutomationProperties.SetAutomationId(item, path == null ? "AtelierNovelWallpaperDefault" : "AtelierNovelWallpaperHistoryItem");
        AutomationProperties.SetName(item, title);
        AutomationProperties.SetHelpText(item, path ?? "内置壁纸");
        item.Click += async (_, _) => await LoadNovelWallpaperAsync(path, persist: true);
        return item;
    }

    private async Task LoadNovelWallpaperAsync(string? path, bool persist)
    {
        wallpaperWork?.Cancel();
        using var work = new CancellationTokenSource();
        wallpaperWork = work;
        var token = work.Token;
        try
        {
            string status = "切换文库壁纸";
            BitmapSource image;
            try
            {
                image = await DecodeNovelWallpaperAsync(path, token);
            }
            catch (Exception error) when (path != null && IsWallpaperError(error))
            {
                token.ThrowIfCancellationRequested();
                unavailableWallpapers[path] = ReadWallpaperTimestamp(path);
                path = null;
                persist = true;
                image = await DecodeNovelWallpaperAsync(null, token);
                status = "原图已失效，已切换到默认壁纸";
            }
            // WIC 的解码无法中断，只有仍持有本次选择的页面能发布并保存结果。
            token.ThrowIfCancellationRequested();
            if (persist && !store.SelectNovelWallpaper(path))
            {
                status += "（仅在本次会话生效）";
            }
            string wallpaperLabel = path == null ? "默认壁纸" : Path.GetFileName(path);
            NovelWallpaperImage.Source = image;
            NovelReaderBackdropImage.Source = image;
            NovelBannerWallpaperName.Text = wallpaperLabel;
            AutomationProperties.SetName(NovelWallpaperImage, wallpaperLabel);
            bool reading = currentRoute == GalleryRoute.Novel && NovelReaderHost.Content != null;
            NovelWallpaperLayer.Visibility = reading ? Visibility.Visible : Visibility.Collapsed;
            SetWallpaperStatus(status);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsWallpaperError(error))
        {
            if (!token.IsCancellationRequested)
            {
                SetWallpaperStatus("壁纸无法读取：" + error.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(wallpaperWork, work))
            {
                wallpaperWork = null;
            }
        }
    }

    private async Task<BitmapSource> DecodeNovelWallpaperAsync(string? path, CancellationToken token)
    {
        if (path == null && defaultWallpaperImage != null)
        {
            return defaultWallpaperImage;
        }
        await wallpaperDecoder.WaitAsync(token);
        try
        {
            var image = await Task.Run(() =>
            {
                using var stream = path == null ? Application.GetResourceStream(defaultNovelWallpaper)?.Stream ??
                    throw new FileNotFoundException("找不到内置文库壁纸。") :
                    new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.CanSeek)
                {
                    return Features.Reading.LocalShelf.Decode(stream, 2400);
                }
                // 某些 WPF 打包资源流不支持解码器要求的回读。
                using var seekable = new MemoryStream();
                stream.CopyTo(seekable);
                seekable.Position = 0;
                return Features.Reading.LocalShelf.Decode(seekable, 2400);
            }, token);
            if (path == null)
            {
                defaultWallpaperImage = image;
            }
            return image;
        }
        finally
        {
            wallpaperDecoder.Release();
        }
    }

    private static DateTime? ReadWallpaperTimestamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? info.LastWriteTimeUtc : null;
        }
        catch (Exception error) when (IsWallpaperError(error))
        {
            return null;
        }
    }

    private static bool IsWallpaperError(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException or
        NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException;

    private void SetWallpaperStatus(string status)
    {
        NovelWallpaperBell.ToolTip = status;
        AutomationProperties.SetHelpText(NovelWallpaperBell, status);
    }
}
