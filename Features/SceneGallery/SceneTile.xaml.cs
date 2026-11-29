using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace PrismShelf.Features.SceneGallery;

/// <summary>一张可键盘打开的画集展签，缩略图只在卡片进入视口时读取。</summary>
public partial class SceneTile : Button
{
    private bool current;
    private bool starred;
    private bool checkedForBatch;

    /// <summary>已解码画片的实际宽高比；读取前按普通横幅布局。</summary>
    internal double Aspect { get; private set; } = 1.42;

    /// <summary>画片完成读取并取得真实画幅后，请求所在行重新分配宽度。</summary>
    internal event Action? AspectAvailable;

    /// <summary>以真实画片信息初始化当前展签，索引对应宿主传入的显示顺序。</summary>
    internal SceneTile(SceneItem item, int index, bool selected, bool favorite)
    {
        InitializeComponent();
        string title = SceneGalleryView.DisplayTitle(item);
        Caption.Text = title;
        Provenance.Text = SceneGalleryView.SourceLabel(item);
        ToolTip = title + "\n" + Provenance.Text;
        Tag = index;
        SetMarked(selected, favorite);
        AutomationProperties.SetName(this, "查看画片 · " + title);
        AutomationProperties.SetAutomationId(this, "Scene.Tile." + item.Key);
    }

    /// <summary>画片出入选中、收藏状态时更新展签与辅助功能状态。</summary>
    internal void SetMarked(bool selected, bool favorite)
    {
        current = selected;
        starred = favorite;
        FavoriteMark.Visibility = favorite ? Visibility.Visible : Visibility.Collapsed;
        UpdateFrame();
    }

    /// <summary>显示批次选中标记和画片已保存的标签。</summary>
    internal void ShowSelection(bool selecting, bool inBatch, IReadOnlyList<string> tags)
    {
        checkedForBatch = selecting && inBatch;
        Peg.Background = checkedForBatch ? Brushes.MediumSlateBlue : Brushes.WhiteSmoke;
        Check.Visibility = checkedForBatch ? Visibility.Visible : Visibility.Collapsed;
        TagCaption.Text = string.Join("  ·  ", tags);
        TagCaption.Visibility = tags.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        ToolTip = string.Join("\n", new[] { Caption.Text, Provenance.Text, TagCaption.Text }.Where(line => line.Length > 0));
        AutomationProperties.SetHelpText(this, ToolTip.ToString());
        UpdateFrame();
    }

    private void UpdateFrame()
    {
        BorderThickness = new Thickness(checkedForBatch || current ? 2 : 1);
        SetResourceReference(BorderBrushProperty, checkedForBatch || current ? "SceneAccent" : "SceneRule");
        AutomationProperties.SetItemStatus(this, string.Join(" · ", new[] { checkedForBatch ? "批量选中" : current ? "已选中" : "", starred ? "已收藏" : "" }.Where(value => value.Length > 0)));
    }

    /// <summary>异步绘制此视口内的缩略图；已滚走的画片不会再接受解码结果。</summary>
    internal async Task LoadAsync(string uri, int edge, CancellationToken token)
    {
        try
        {
            var source = await SceneImages.ReadAsync(uri, edge, token);
            if (!token.IsCancellationRequested)
            {
                Thumbnail.Source = source;
                ImageStatus.Visibility = Visibility.Collapsed;
                Aspect = Math.Clamp((double)source.PixelWidth / source.PixelHeight, .78, 2.15);
                AspectAvailable?.Invoke();
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
            {
                ImageStatus.Text = "图片无法读取";
                ToolTip = Caption.Text + "\n" + ex.Message;
                AutomationProperties.SetHelpText(this, "图片无法读取：" + ex.Message);
            }
        }
    }
}
