using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PrismShelf.Features.SceneGallery;

/// <summary>在同一画集墙上陈列本地图片与留影，可进入纯净大图并返回当前画片。</summary>
public partial class SceneGalleryView : UserControl
{
    private readonly SceneItem[] allItems;
    private SceneItem[] items;
    private readonly Func<string, bool> isFavorite;
    private readonly Action<string> toggleFavorite;
    private readonly DispatcherTimer feedbackTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private int index = -1;
    private int initialIndex = -1;
    private string? sourceError;
    private string? wallMessage;
    private bool pinnedTools;
    private string savedNote = "";
    private SceneItem Current => items[index];
    private bool Viewing => Viewer.Visibility == Visibility.Visible;

    /// <summary>请求回到原片的精确时刻或小说彩页的所属章节，传递原始画片记录。</summary>
    public event Action<SceneItem>? ReturnToSource;

    /// <summary>用户从画集墙请求返回宿主页。</summary>
    public event Action? ExitRequested;

    /// <summary>请求宿主展示路径设置。</summary>
    public event Action? PathsRequested;

    /// <summary>打开或翻到一幅画片后通知宿主记录其稳定标识；初次直达在 Loaded 时通知。</summary>
    public event Action<string>? ItemOpened;

    /// <summary>按画片标识读取手记，在打开编辑器时调用；未写过返回空字符串。</summary>
    public Func<string, string>? ReadNote { get; set; }

    /// <summary>在 UI 线程保存手记。失败可以抛出异常，编辑器会保留草稿并提示重试。</summary>
    public Action<string, string>? SaveNote { get; set; }

    /// <summary>宿主最近一次来源读取错误。空值清除来源错误，已有画片仍可浏览。</summary>
    public string? SourceError
    {
        get => sourceError;
        set
        {
            sourceError = value;
            RefreshWallNotice();
        }
    }

    /// <summary>按传入顺序建立画集。只有实际展示的缩略图会进入解码队列。</summary>
    /// <param name="items">来自宿主的真实画片；空集合显示路径设置入口。</param>
    /// <param name="openKey">直接鉴赏此标识对应的画片；空值展示墙，未命中时展示墙和提示。</param>
    /// <param name="isFavorite">在 UI 线程查询指定画片的已保存收藏状态。</param>
    /// <param name="toggleFavorite">在 UI 线程切换并持久化收藏，失败可以抛出异常；完成后重新查询状态。</param>
    public SceneGalleryView(IReadOnlyList<SceneItem> items, string? openKey, Func<string, bool> isFavorite, Action<string> toggleFavorite)
    {
        ArgumentNullException.ThrowIfNull(items);
        allItems = items.ToArray();
        this.items = allItems;
        this.isFavorite = isFavorite ?? throw new ArgumentNullException(nameof(isFavorite));
        this.toggleFavorite = toggleFavorite ?? throw new ArgumentNullException(nameof(toggleFavorite));
        InitializeComponent();
        SetFilter("All");
        if (!string.IsNullOrEmpty(openKey))
        {
            initialIndex = Array.FindIndex(this.items, item => StringComparer.Ordinal.Equals(item.Key, openKey));
            if (initialIndex < 0)
            {
                wallMessage = "未在当前来源中找到上次的画片。";
                RefreshWallNotice();
            }
        }
        feedbackTimer.Tick += (_, _) => HideFeedback();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshSelection();
        if (initialIndex >= 0)
        {
            int start = initialIndex;
            initialIndex = -1;
            OpenItem(start);
        }
        else if (Viewing)
        {
            BeginPictureLoad();
            Stage.Focus();
        }
        else
        {
            QueueWall();
            Focus();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ClearTiles();
        ClearPicture();
        HideFeedback();
    }

    private static bool IsStill(SceneItem item) => string.IsNullOrWhiteSpace(item.Chapter)
        && (!string.IsNullOrWhiteSpace(item.Episode) || item.At.HasValue);

    /// <summary>优先采用真实标题；只有缺少标题时才回退至图片文件名。</summary>
    internal static string DisplayTitle(SceneItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Title))
        {
            return item.Title.ReplaceLineEndings(" ").Trim();
        }
        string? file = Path.GetFileName(item.ImageUri);
        return string.IsNullOrWhiteSpace(file) ? "缺少图片名称" : file;
    }

    private static string TimeLabel(TimeSpan at) => at.TotalHours >= 1
        ? $"{(long)at.TotalHours}:{at.Minutes:00}:{at.Seconds:00}"
        : $"{at.Minutes:00}:{at.Seconds:00}";

    /// <summary>根据记录中的来源与时间生成展签；缺少的信息不补造。</summary>
    internal static string SourceLabel(SceneItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Chapter))
        {
            return "小说彩页  ·  " + item.Chapter;
        }
        if (SourceGroup(item) == "Pages") return "小说彩页";
        if (SourceGroup(item) == "Workbench") return "工作台";
        if (!IsStill(item))
        {
            return item.ImageUri?.StartsWith("pack://application:,,,/", StringComparison.OrdinalIgnoreCase) == true ? "馆藏画片" : "本地图片";
        }
        string episode = string.IsNullOrWhiteSpace(item.Episode) ? "缺少原片来源" : Path.GetFileName(item.Episode);
        string time = item.At is { } at && at >= TimeSpan.Zero ? TimeLabel(at) : "未记录时刻";
        return $"留影  ·  {episode}  ·  {time}";
    }

    private void OpenItem(int next)
    {
        if ((uint)next >= (uint)items.Length)
        {
            return;
        }
        if (!Viewing)
        {
            savedWallOffset = WallScroll.VerticalOffset;
        }
        index = next;
        HideFeedback();
        ClearPicture();
        Wall.Visibility = Visibility.Collapsed;
        Viewer.Visibility = Visibility.Visible;
        StageTitle.Text = DisplayTitle(Current);
        StageSource.Text = SourceLabel(Current);
        Position.Text = $"{index + 1} / {items.Length}";
        PreviousTitle.Text = index > 0 ? DisplayTitle(items[index - 1]) : "";
        NextTitle.Text = index + 1 < items.Length ? DisplayTitle(items[index + 1]) : "";
        AutomationProperties.SetName(Previous, "上一幅 · " + PreviousTitle.Text);
        AutomationProperties.SetName(Next, "下一幅 · " + NextTitle.Text);
        AutomationProperties.SetName(Picture, StageTitle.Text);
        RefreshFavorite();
        bool fromChapter = !string.IsNullOrWhiteSpace(Current.Chapter);
        Source.Visibility = fromChapter || IsStill(Current) ? Visibility.Visible : Visibility.Collapsed;
        Source.IsEnabled = fromChapter || (!string.IsNullOrWhiteSpace(Current.Episode) && Current.At is { } at && at >= TimeSpan.Zero);
        Source.Content = fromChapter ? "回到原章" : Source.IsEnabled ? "回到原片  " + TimeLabel(Current.At!.Value) : "来源信息不完整";
        LoadNeighbors();
        pinnedTools = false;
        ShowTools(null);
        Stage.Focus();
        BeginPictureLoad();
        try
        {
            ItemOpened?.Invoke(Current.Key);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFeedback("无法记录上次浏览位置：" + ex.Message);
        }
    }

    private void ReturnToWall()
    {
        ClearPicture();
        HideFeedback();
        Viewer.Visibility = Visibility.Collapsed;
        Wall.Visibility = Visibility.Visible;
        RefreshWallNotice();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RestoreWall));
    }

    private void ShowTools(Point? pointer)
    {
        bool left = false;
        bool right = false;
        bool bars = pinnedTools;
        if (pointer is Point point && dragStart == null)
        {
            double edge = Math.Min(172, Math.Max(64, Stage.ActualWidth * .16));
            left = point.X <= edge;
            right = point.X >= Stage.ActualWidth - edge;
            bars |= left || right || point.Y < 60 || point.Y > Stage.ActualHeight - 100;
        }
        TopBar.Visibility = bars ? Visibility.Visible : Visibility.Collapsed;
        BottomBar.Visibility = TopBar.Visibility;
        Note.IsEnabled = ReadNote != null && SaveNote != null;
        Previous.Visibility = left && index > 0 ? Visibility.Visible : Visibility.Collapsed;
        Next.Visibility = right && index + 1 < items.Length ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshFavorite(bool animate = false)
    {
        try
        {
            bool marked = isFavorite(Current.Key);
            FavoriteText.Text = marked ? "已收藏" : "收藏画片";
            FrontCel.Fill = marked ? (Brush)FindResource("SceneAccent") : Brushes.Transparent;
            BackCel.Fill = marked ? Brushes.Lavender : Brushes.Transparent;
            double fromAngle = CelTilt.Angle;
            double angle = marked ? -20 : -4;
            CelTilt.BeginAnimation(RotateTransform.AngleProperty, null);
            CelTilt.Angle = angle;
            if (animate && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
            {
                CelTilt.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(fromAngle, angle, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
            }
            AutomationProperties.SetName(Favorite, marked ? "取消收藏" : "收藏画片");
            AutomationProperties.SetItemStatus(Favorite, marked ? "已收藏" : "未收藏");
            if (tiles.TryGetValue(index, out var tile))
            {
                tile.Button.SetMarked(true, marked);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            FavoriteText.Text = "重试收藏";
            AutomationProperties.SetName(Favorite, "重试收藏");
            AutomationProperties.SetItemStatus(Favorite, "读取失败");
            ShowFeedback("无法读取收藏状态：" + ex.Message);
        }
    }

    private void FavoriteClick(object sender, RoutedEventArgs e)
    {
        try
        {
            bool before = isFavorite(Current.Key);
            toggleFavorite(Current.Key);
            bool after = isFavorite(Current.Key);
            RefreshFavorite(animate: true);
            ShowFeedback(before == after ? "收藏状态未能保存，请重试。" : after ? "已收藏这幅画片" : "已取消收藏");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            RefreshFavorite();
            ShowFeedback("收藏未能保存：" + ex.Message);
        }
    }

    private void SourceClick(object sender, RoutedEventArgs e)
    {
        string sourceKind = string.IsNullOrWhiteSpace(Current.Chapter) ? "原片" : "原章";
        try
        {
            if (ReturnToSource == null)
            {
                ShowFeedback($"当前无法打开{sourceKind}，请检查路径设置。");
                return;
            }
            ReturnToSource.Invoke(Current);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFeedback($"{sourceKind}无法打开：" + ex.Message);
        }
    }

    private void NoteClick(object sender, RoutedEventArgs e)
    {
        if (ReadNote == null || SaveNote == null)
        {
            return;
        }
        try
        {
            NoteText.Text = ReadNote(Current.Key) ?? "";
            savedNote = NoteText.Text;
            NoteError.Text = "";
            NotePanel.Visibility = Visibility.Visible;
            NoteText.Focus();
            NoteText.CaretIndex = NoteText.Text.Length;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFeedback("无法读取手记：" + ex.Message);
        }
    }

    /// <summary>宿主切页或关闭前尝试保存当前手记的改动。在 UI 线程调用。</summary>
    /// <returns>允许离开时为 true；保存失败时保留草稿、显示错误并返回 false。</returns>
    public bool CanNavigateAway()
    {
        if (NotePanel.Visibility != Visibility.Visible || string.Equals(savedNote, NoteText.Text, StringComparison.Ordinal))
        {
            return true;
        }
        return TrySaveNote();
    }

    private bool TrySaveNote()
    {
        try
        {
            var save = SaveNote ?? throw new InvalidOperationException("手记保存服务不可用。");
            save(Current.Key, NoteText.Text);
            savedNote = NoteText.Text;
            CloseNote();
            ShowFeedback("手记已保存");
            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            NoteError.Text = "手记未能保存，可重试：" + ex.Message;
            NoteText.Focus();
            return false;
        }
    }

    private void NoteSaveClick(object sender, RoutedEventArgs e) => TrySaveNote();

    private void CloseNote()
    {
        NotePanel.Visibility = Visibility.Collapsed;
        Stage.Focus();
    }

    private void RefreshWallNotice()
    {
        WallNotice.Text = string.Join("\n", new[] { sourceError, wallMessage }.Where(message => !string.IsNullOrWhiteSpace(message)));
        WallNotice.Visibility = WallNotice.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowFeedback(string message)
    {
        FeedbackText.Text = message;
        Feedback.Visibility = Visibility.Visible;
        feedbackTimer.Stop();
        feedbackTimer.Start();
    }

    private void HideFeedback()
    {
        feedbackTimer.Stop();
        Feedback.Visibility = Visibility.Collapsed;
    }

    private void OnGalleryKey(object sender, KeyEventArgs e)
    {
        if (NotePanel.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape)
            {
                CloseNote();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                NoteSaveClick(sender, e);
                e.Handled = true;
            }
            return;
        }
        if (!Viewing && selecting)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z && !TagInput.IsKeyboardFocusWithin)
            {
                if (!e.IsRepeat) UndoTagsClick(sender, e);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape)
            {
                if (!e.IsRepeat) SelectModeClick(sender, e);
                SelectMode.Focus();
                e.Handled = true;
                return;
            }
            if (TagInput.IsKeyboardFocusWithin)
            {
                if (e.Key == Key.Enter)
                {
                    if (!e.IsRepeat) ApplyTagsClick(sender, e);
                    e.Handled = true;
                }
                return;
            }
        }
        if (Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }
        if (!Viewing)
        {
            if (e.Key == Key.Escape && !e.IsRepeat)
            {
                ExitRequested?.Invoke();
                e.Handled = true;
            }
            else
            {
                HandleWallKey(e);
            }
            return;
        }
        switch (e.Key)
        {
            case Key.Left:
                OpenItem(index - 1);
                break;
            case Key.Right:
                OpenItem(index + 1);
                break;
            case Key.Escape:
                if (!e.IsRepeat) ReturnToWall();
                break;
            case Key.Z:
                if (!e.IsRepeat) ToggleZoom(new Point(Stage.ActualWidth / 2, Stage.ActualHeight / 2));
                break;
            case Key.S:
                if (!e.IsRepeat) FavoriteClick(sender, e);
                break;
            case Key.I:
                if (!e.IsRepeat) pinnedTools = !pinnedTools;
                Stage.Focus();
                ShowTools(null);
                break;
            case Key.Tab:
                pinnedTools = true;
                ShowTools(null);
                return;
            default:
                return;
        }
        e.Handled = true;
    }

    private void BackClick(object sender, RoutedEventArgs e) => ReturnToWall();
    private void PreviousClick(object sender, RoutedEventArgs e) => OpenItem(index - 1);
    private void NextClick(object sender, RoutedEventArgs e) => OpenItem(index + 1);
    private void ExitClick(object sender, RoutedEventArgs e) => ExitRequested?.Invoke();
    private void PathsClick(object sender, RoutedEventArgs e) => PathsRequested?.Invoke();
    private void NoteCancelClick(object sender, RoutedEventArgs e) => CloseNote();
}
