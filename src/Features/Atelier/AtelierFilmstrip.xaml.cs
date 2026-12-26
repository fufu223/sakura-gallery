using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrismShelf.Atelier;

/// <summary>按详情页传入的顺序分组展示画作缩略图，并报告用户点选的作品位置。</summary>
public partial class AtelierFilmstrip : UserControl
{
    private const int PageSize = 5;
    private readonly SemaphoreSlim decodeSlots = new(PageSize);
    private IReadOnlyList<AtelierPiece> sequence = [];
    private CancellationTokenSource? pageLoad;
    private int pageStart = -1;
    private int selectedIndex = -1;

    /// <summary>创建随父窗口切换外观的缩略图条。</summary>
    public AtelierFilmstrip()
    {
        InitializeComponent();
        Thumbnails.Columns = PageSize;
        IsVisibleChanged += (_, _) => RefreshPage();
    }

    /// <summary>用户点击或用键盘激活缩略图时报告其在完整序列中的零基索引。</summary>
    internal event Action<int>? IndexRequested;

    /// <summary>在界面线程替换当前画集，清除上一组图像与选中状态。</summary>
    /// <param name="items">与详情主图顺序一致的稳定序列。空序列或单幅作品收起整条。</param>
    internal void SetSequence(IReadOnlyList<AtelierPiece> items)
    {
        ClearPage();
        sequence = items;
        pageStart = -1;
        selectedIndex = -1;
        PreviousPage.IsEnabled = false;
        NextPage.IsEnabled = false;
        Visibility = items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        CountLabel.Text = items.Count > 1 ? $"同组画作 · {items.Count} 幅" : "同组画作";
    }

    /// <summary>在界面线程同步主图选中状态，并展示该索引所在的一组缩略图。</summary>
    /// <param name="index">完整序列中的零基索引，越界时忽略。</param>
    internal void SelectIndex(int index)
    {
        if (index < 0 || index >= sequence.Count || sequence.Count <= 1) return;
        selectedIndex = index;
        int first = index - index % PageSize;
        if (pageStart != first)
        {
            ShowPage(first);
        }
        else
        {
            MarkSelection();
        }
    }

    private void ShowPage(int first)
    {
        pageStart = first;
        PreviousPage.IsEnabled = first > 0;
        NextPage.IsEnabled = sequence.Count - first > PageSize;
        RefreshPage();
    }

    private void RefreshPage()
    {
        ClearPage();
        if (!IsVisible || pageStart < 0) return;

        pageLoad = new CancellationTokenSource();
        int count = Math.Min(PageSize, sequence.Count - pageStart);
        for (int offset = 0; offset < count; offset++)
        {
            int index = pageStart + offset;
            var piece = sequence[index];
            var button = new Button
            {
                Style = (Style)Resources["FilmstripItem"],
                DataContext = index,
            };
            AutomationProperties.SetAutomationId(button, $"AtelierFilmstripItem_{index}");
            AutomationProperties.SetName(button, $"第 {index + 1} 幅，{Path.GetFileNameWithoutExtension(piece.FilePath)}");
            Thumbnails.Children.Add(button);
            _ = LoadThumbnailAsync(button, piece, pageLoad.Token);
        }

        MarkSelection();
    }

    private void MarkSelection()
    {
        foreach (Button button in Thumbnails.Children)
        {
            bool selected = button.DataContext is int index && index == selectedIndex;
            button.Tag = selected ? "active" : null;
            AutomationProperties.SetItemStatus(button, selected ? "当前画作" : string.Empty);
        }
    }

    private async Task LoadThumbnailAsync(Button button, AtelierPiece piece, CancellationToken token)
    {
        try
        {
            // 已开始的解码可能晚于翻组返回，两页共用五个名额以限制实际并发数。
            await decodeSlots.WaitAsync(token);
            try
            {
                var bitmap = await AtelierThumbs.GetAsync(piece, AtelierThumbs.Small, token);
                token.ThrowIfCancellationRequested();
                button.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
            }
            finally
            {
                decodeSlots.Release();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            // 文件缺失或解码失败时保留主题占位底色，仍可按原索引切图。
        }
    }

    private void ClearPage()
    {
        pageLoad?.Cancel();
        pageLoad?.Dispose();
        pageLoad = null;
        Thumbnails.Children.Clear();
    }

    private void PreviousClick(object sender, RoutedEventArgs e) => ShowPage(pageStart - PageSize);

    private void NextClick(object sender, RoutedEventArgs e) => ShowPage(pageStart + PageSize);

    private void ThumbnailClick(object sender, RoutedEventArgs e)
    {
        if (e.Source is Button { DataContext: int index })
        {
            e.Handled = true;
            IndexRequested?.Invoke(index);
        }
    }

    private void ThumbnailsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        double cellWidth = e.NewSize.Width / PageSize - 6;
        Thumbnails.Height = Math.Clamp(cellWidth * 9 / 16, 1, 80);
    }
}
