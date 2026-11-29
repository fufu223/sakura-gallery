using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrismShelf.Features.SceneGallery;

public partial class SceneGalleryView
{
    private const double Gutter = 18;
    private readonly Dictionary<int, (SceneTile Button, CancellationTokenSource Life)> tiles = new();
    private int columns = 1;
    private double cellWidth;
    private double rowHeight;
    private double savedWallOffset;
    private bool wallQueued;

    private void QueueWall()
    {
        if (!IsLoaded || wallQueued || Viewing)
        {
            return;
        }
        wallQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            wallQueued = false;
            if (IsLoaded && !Viewing)
            {
                RenderWall();
            }
        }));
    }

    private void RenderWall()
    {
        double width = Math.Floor(WallScroll.ViewportWidth);
        double viewport = WallScroll.ViewportHeight;
        if (width < 1 || viewport < 1)
        {
            return;
        }
        columns = Math.Clamp((int)((width + Gutter) / (232 + Gutter)), 1, 8);
        cellWidth = (width - (columns - 1) * Gutter) / columns;
        double cellHeight = Math.Clamp(cellWidth * .62, 100, 240) + 62;
        rowHeight = cellHeight + Gutter;
        WallCanvas.Width = width;
        int rows = (int)Math.Ceiling((double)items.Length / columns);
        WallCanvas.Height = rows * rowHeight;
        int start = Math.Clamp((int)(WallScroll.VerticalOffset / rowHeight) - 1, 0, rows) * columns;
        int end = Math.Min(items.Length, (int)Math.Min(rows, Math.Ceiling((WallScroll.VerticalOffset + viewport) / rowHeight) + 1) * columns);
        foreach (int number in tiles.Keys.Where(number => number < start || number >= end).ToArray())
        {
            RemoveTile(number);
        }
        for (int number = start; number < end; number++)
        {
            if (!tiles.TryGetValue(number, out var entry))
            {
                var item = items[number];
                var tile = new SceneTile(item, number, number == index, TileFavorite(item));
                DecorateTile(tile, item);
                tile.Click += OnTileClick;
                tile.AspectAvailable += QueueWall;
                WallCanvas.Children.Add(tile);
                entry = (tile, new CancellationTokenSource());
                tiles.Add(number, entry);
                int edge = Math.Clamp((int)Math.Ceiling(cellWidth * VisualTreeHelper.GetDpi(this).DpiScaleX * 1.2), 256, 640);
                _ = tile.LoadAsync(item.ImageUri, edge, entry.Life.Token);
            }
        }
        // 整行按真实画幅分配宽度，行高固定，解码或翻图返回时滚动锚点不会改变。
        for (int first = start; first < end; first += columns)
        {
            int count = Math.Min(columns, end - first);
            double totalAspect = 0;
            for (int slot = first; slot < first + count; slot++)
            {
                totalAspect += tiles[slot].Button.Aspect;
            }
            double available = count * cellWidth;
            double left = 0;
            for (int slot = first; slot < first + count; slot++)
            {
                var tile = tiles[slot].Button;
                tile.Width = available * tile.Aspect / totalAspect;
                tile.Height = cellHeight;
                Canvas.SetLeft(tile, left);
                Canvas.SetTop(tile, first / columns * rowHeight);
                left += tile.Width + Gutter;
            }
        }
    }

    private bool TileFavorite(SceneItem item)
    {
        try
        {
            return isFavorite(item.Key);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            wallMessage = "无法读取收藏标记：" + ex.Message;
            RefreshWallNotice();
            return false;
        }
    }

    private void RemoveTile(int number)
    {
        var entry = tiles[number];
        entry.Life.Cancel();
        entry.Life.Dispose();
        WallCanvas.Children.Remove(entry.Button);
        tiles.Remove(number);
    }

    private void ClearTiles()
    {
        foreach (int number in tiles.Keys.ToArray())
        {
            RemoveTile(number);
        }
    }

    private void RestoreWall()
    {
        if (!IsLoaded || Viewing || index < 0)
        {
            return;
        }
        WallScroll.UpdateLayout();
        RenderWall();
        RevealTile(index, savedWallOffset);
        foreach (var tile in tiles)
        {
            tile.Value.Button.SetMarked(tile.Key == index, TileFavorite(items[tile.Key]));
        }
    }

    private void RevealTile(int number, double preferredOffset)
    {
        // 若翻过的当前画片仍在原视口内，保持滚动位置；否则只滚动到最近可见边界。
        double top = number / columns * rowHeight;
        double bottom = top + rowHeight - Gutter;
        double offset = preferredOffset;
        if (top < offset)
        {
            offset = top;
        }
        else if (bottom > offset + WallScroll.ViewportHeight)
        {
            offset = bottom - WallScroll.ViewportHeight;
        }
        WallScroll.ScrollToVerticalOffset(Math.Max(0, offset));
        WallScroll.UpdateLayout();
        RenderWall();
        if (tiles.TryGetValue(number, out var item))
        {
            item.Button.Focus();
        }
    }

    private void HandleWallKey(KeyEventArgs e)
    {
        if (e.Key == Key.Down && FilterPanel.IsKeyboardFocusWithin && items.Length > 0)
        {
            RevealTile(Math.Max(0, index), WallScroll.VerticalOffset);
            e.Handled = true;
            return;
        }
        if (Keyboard.FocusedElement is not SceneTile { Tag: int number } || items.Length == 0)
        {
            return;
        }
        int step = e.Key switch
        {
            Key.Left => -1,
            Key.Right => 1,
            Key.Up => -columns,
            Key.Down => columns,
            _ => 0
        };
        if (step != 0)
        {
            RevealTile(Math.Clamp(number + step, 0, items.Length - 1), WallScroll.VerticalOffset);
            e.Handled = true;
        }
    }

    private void OnTileClick(object sender, RoutedEventArgs e)
    {
        if (sender is SceneTile { Tag: int number })
        {
            if (selecting)
            {
                ToggleSelected(number);
            }
            else
            {
                OpenItem(number);
            }
        }
    }

    private void OnWallSize(object sender, SizeChangedEventArgs e) => QueueWall();
    private void OnWallScroll(object sender, ScrollChangedEventArgs e) => QueueWall();
}
