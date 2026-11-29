using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PrismShelf.Storage;

namespace PrismShelf.Features.Paths;

/// <summary>用片耳选择读取来源和保存位置，应用前只编辑草稿。</summary>
public partial class PathsView : UserControl
{
    private readonly StudioStore store;
    private readonly PathEntry[] sources =
    [
        new(nameof(StudioPaths.Anime), "番剧", "番剧文件夹", "从这个文件夹读取本地视频。", "M3,7 L21,7 21,21 3,21 Z M8,2 L12,6 16,2 M10,11 L15,14 10,17 Z"),
        new(nameof(StudioPaths.Novel), "文库", "文库文件夹", "从这个文件夹读取 EPUB 轻小说。", "M2,8 L12,3 22,8 12,13 Z M2,12 L12,17 22,12 M2,16 L12,21 22,16"),
        new(nameof(StudioPaths.Gallery), "本地画集", "画集文件夹", "从这个文件夹浏览原图。", "M2,3 L22,3 22,21 2,21 Z M3,18 L9,12 13,16 16,11 21,18 M8,7 A1.5,1.5 0 1 1 7.9,7 Z"),
        new(nameof(StudioPaths.Music), "原声", "原声文件夹", "读取本地音轨，供聆听和伴读。", "M8,17 L8,5 20,2 20,15 M8,8 L20,5 M8,17 A3.5,2.5 0 1 1 7.9,17 Z M20,15 A3.5,2.5 0 1 1 19.9,15 Z"),
        new(nameof(StudioPaths.Index), "工作台索引", "索引文件", "读取工作台的 index.json。", "M3,3 L10,3 10,10 3,10 Z M14,3 L21,3 21,10 14,10 Z M3,14 L10,14 10,21 3,21 Z M14,14 L21,14 21,21 14,21 Z")
    ];
    private readonly PathEntry[] outputs =
    [
        new(nameof(StudioPaths.Stills), "番剧留影", "留影文件夹", "保存截下的原片画面与播放时刻。", "M2,3 L22,3 22,21 2,21 Z M6,3 L6,21 M18,3 L18,21 M2,8 L6,8 M2,16 L6,16 M18,8 L22,8 M18,16 L22,16 M10,8 L15,12 10,16 Z", true),
        new(nameof(StudioPaths.Pages), "小说彩页", "彩页文件夹", "保存小说插画及其来源章节。", "M2,4 Q8,2 12,6 Q16,2 22,4 L22,20 Q16,18 12,22 Q8,18 2,20 Z M12,6 L12,22", true),
        new(nameof(StudioPaths.Records), "藏馆记录", "记录文件夹", "保存收藏、进度与手记。未选择时仅在本次会话保留。", "M2,9 L12,3 22,9 2,9 Z M4,20 L20,20 M3,23 L21,23 M6,11 L6,18 M12,11 L12,18 M18,11 L18,18", true)
    ];
    private PathEntry? lastSource;
    private PathEntry? lastOutput;
    private PathEntry? captureOutput;
    private static readonly DependencyPropertyKey IsCaptureDetailPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsCaptureDetail), typeof(bool), typeof(PathsView), new PropertyMetadata(false));
    public static readonly DependencyProperty IsCaptureDetailProperty = IsCaptureDetailPropertyKey.DependencyProperty;

    /// <summary>指示是否正在显示待存画片，用于切换到紧凑的输出选择器。</summary>
    public bool IsCaptureDetail => (bool)GetValue(IsCaptureDetailProperty);

    /// <summary>草稿成功保存并生效时通知宿主。待存帧由宿主按原保存操作继续处理。</summary>
    public event Action? Applied;

    /// <summary>放弃路径草稿并返回之前的页面。暂存画片由宿主继续持有。</summary>
    public event Action? ExitRequested;

    /// <summary>从给定存储的已注册位置创建设置页。</summary>
    public PathsView(StudioStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        this.store = store;
        InitializeComponent();
        ResetDraft();
        UpdateSelectors();
    }

    /// <summary>进入保存页，保留两个页签的路径草稿。</summary>
    public void ShowStorageTab()
    {
        Tabs.SelectedItem = StorageTab;
        if (IsVisible)
        {
            StorageTab.Focus();
        }
    }

    /// <summary>预览暂存画片的真实图像、来源标题与时间或章标，并定位到所需保存目录。</summary>
    /// <param name="pendingFrame">宿主持有的待存帧，请从界面线程传入。</param>
    /// <param name="title">作品或书籍的可展示标题。</param>
    /// <param name="stamp">原片时刻或章节标记。</param>
    /// <param name="illustration">小说插画为 true，番剧留影为 false。</param>
    public void ShowCapture(BitmapSource pendingFrame, string title, string stamp, bool illustration)
    {
        ArgumentNullException.ThrowIfNull(pendingFrame);
        captureOutput = illustration ? outputs[1] : outputs[0];
        CaptureImage.Source = pendingFrame;
        CaptureTitle.Text = title;
        CaptureTitle.ToolTip = title;
        CaptureStamp.Text = stamp;
        CaptureStamp.ToolTip = stamp;
        StampBack.Visibility = string.IsNullOrWhiteSpace(stamp) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(CaptureImage, $"{title} {stamp}".Trim());
        lastOutput = captureOutput;
        ShowStorageTab();
        Selectors.SelectedItem = captureOutput;
        RefreshDetail();
    }

    private void ResetDraft()
    {
        StudioPaths p = store.Paths;
        sources[0].Value = p.Anime;
        sources[1].Value = p.Novel;
        sources[2].Value = p.Gallery;
        sources[3].Value = p.Music;
        sources[4].Value = p.Index;
        outputs[0].Value = p.Stills;
        outputs[1].Value = p.Pages;
        outputs[2].Value = p.Records;
        RefreshActions();
        SetStatus(store.Warning ?? "");
    }

    private StudioPaths Draft() => new()
    {
        Anime = sources[0].Value,
        Novel = sources[1].Value,
        Gallery = sources[2].Value,
        Music = sources[3].Value,
        Index = sources[4].Value,
        Stills = outputs[0].Value,
        Pages = outputs[1].Value,
        Records = outputs[2].Value
    };

    private void UpdateSelectors()
    {
        bool saving = Tabs.SelectedItem == StorageTab;
        Selectors.ItemsSource = saving ? outputs : sources;
        Selectors.SelectedItem = saving ? lastOutput ?? outputs[0] : lastSource ?? sources[0];
        ArrangeDetail();
    }

    private void TabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Selectors is not null && ReferenceEquals(e.OriginalSource, Tabs))
        {
            UpdateSelectors();
        }
    }

    private void EntryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Selectors.SelectedItem is not PathEntry entry || Inspector is null)
        {
            return;
        }
        if (entry.IsOutput)
        {
            lastOutput = entry;
        }
        else
        {
            lastSource = entry;
        }
        RefreshDetail();
        Scroller.ScrollToTop();
    }

    private void RefreshDetail()
    {
        if (Selectors.SelectedItem is not PathEntry entry)
        {
            return;
        }
        Inspector.DataContext = entry;
        bool capture = entry == captureOutput;
        bool illustration = entry == outputs[1];
        SamplePlate.Visibility = capture ? Visibility.Collapsed : Visibility.Visible;
        PlateHole.Visibility = SamplePlate.Visibility;
        CapturePlate.Visibility = capture ? Visibility.Visible : Visibility.Collapsed;
        Heading.Text = capture ? (illustration ? "保存这张彩页" : "保存这一帧") : entry.Title;
        DescriptionText.Text = capture ? (illustration ? "这张彩页已暂存。" : "这张留影已暂存。") : entry.Description;
        LocationCaption.Text = entry.Location;
        CancelButton.Content = capture ? "稍后再选" : "取消更改";
        bool strip = entry == sources[2] || entry == sources[4];
        bool music = entry == sources[3];
        bool records = entry == outputs[2];
        Strip.Visibility = strip ? Visibility.Visible : Visibility.Collapsed;
        SingleSample.Visibility = !strip && !music && !records ? Visibility.Visible : Visibility.Collapsed;
        RecordSleeve.Visibility = music ? Visibility.Visible : Visibility.Collapsed;
        RecordsMark.Visibility = records ? Visibility.Visible : Visibility.Collapsed;
        SampleCaption.Visibility = music || records ? Visibility.Collapsed : Visibility.Visible;
        SampleCaption.Text = strip ? "示例分镜 · 内置样片" : "示例画片 · 内置样片";
        RefreshActions();
        ArrangeDetail();
    }

    private void RefreshActions()
    {
        ApplyButton.IsEnabled = Draft() != store.Paths;
        ClearButton.IsEnabled = Selectors.SelectedItem is PathEntry { Value: not null };
    }

    private void PickClick(object sender, RoutedEventArgs e)
    {
        if (Selectors.SelectedItem is not PathEntry entry)
        {
            return;
        }
        try
        {
            Window? owner = Window.GetWindow(this);
            string? selected;
            if (entry.IsIndex)
            {
                var picker = new OpenFileDialog
                {
                    Title = "选择工作台 index.json", Filter = "工作台索引 (index.json)|index.json",
                    CheckFileExists = true, Multiselect = false, AddToRecent = false
                };
                if (entry.Value is not null)
                {
                    picker.InitialDirectory = Path.GetDirectoryName(entry.Value);
                }
                selected = picker.ShowDialog(owner) == true ? picker.FileName : null;
            }
            else
            {
                var picker = new OpenFolderDialog { Title = entry.PickName, Multiselect = false, AddToRecent = false };
                if (entry.Value is not null)
                {
                    picker.InitialDirectory = entry.Value;
                }
                selected = picker.ShowDialog(owner) == true ? picker.FolderName : null;
            }
            if (selected is not null)
            {
                entry.Value = selected;
                RefreshActions();
                SetStatus(ApplyButton.IsEnabled ? "位置已修改，保存并应用后生效。" : store.Warning ?? "");
            }
        }
        catch (Exception error) when (IsActionError(error))
        {
            SetStatus($"无法选择该位置。{error.Message}");
        }
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        if (Selectors.SelectedItem is PathEntry entry)
        {
            entry.Value = null;
            RefreshActions();
            SetStatus(ApplyButton.IsEnabled ? "清除选择后，原文件会保留。保存并应用后生效。" : store.Warning ?? "");
        }
    }

    private void ApplyClick(object sender, RoutedEventArgs e) => ApplyDraft();

    private void ApplyDraft()
    {
        if (!ApplyButton.IsEnabled)
        {
            return;
        }
        try
        {
            store.ApplyPaths(Draft());
        }
        catch (Exception error) when (IsActionError(error))
        {
            SetStatus($"未应用。{error.Message}");
            return;
        }
        ResetDraft();
        SetStatus(store.Warning ?? "路径设置已应用。");
        Applied?.Invoke();
    }

    private void CancelClick(object sender, RoutedEventArgs e) => CancelDraft();

    private void CancelDraft()
    {
        ResetDraft();
        ExitRequested?.Invoke();
    }

    private void SetStatus(string text)
    {
        StatusText.Text = text;
        StatusText.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length != 0 && UIElementAutomationPeer.FromElement(StatusText) is { } peer)
        {
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void ArrangeDetail()
    {
        bool saving = Tabs.SelectedItem == StorageTab;
        bool compact = ActualWidth > 0 && ActualWidth < 690;
        bool capture = Selectors.SelectedItem is not null && Selectors.SelectedItem == captureOutput;
        SetValue(IsCaptureDetailPropertyKey, capture);
        bool headerChips = capture && ActualWidth >= 890;
        Grid.SetRow(Selectors, headerChips ? 0 : 1);
        Selectors.Margin = headerChips ? new Thickness(248, 0, 0, 0) : new Thickness(0, 16, -8, 0);
        Selectors.HorizontalAlignment = headerChips ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        Selectors.Tag = compact ? (ActualWidth < 420 ? 2 : 3) : (saving ? outputs.Length : sources.Length);
        Surface.Margin = compact ? new Thickness(15, 9, 15, 12) : new Thickness(34, 16, 34, 18);
        Crumb.Visibility = ActualWidth is > 0 and < 520 ? Visibility.Collapsed : Visibility.Visible;
        ArtColumn.Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(capture ? 1.25 : 1.05, GridUnitType.Star);
        TextColumn.Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(Inspector, compact ? 1 : 0);
        Grid.SetColumn(Inspector, compact ? 0 : 1);
        Inspector.Margin = compact ? new Thickness(0, 14, 0, 0) : new Thickness(capture ? 34 : 26, 0, 0, 0);
        Heading.FontSize = capture && !compact ? 46 : compact ? 26 : 33;
        Art.Height = compact ? Math.Clamp(ActualWidth * 0.45, 145, 210)
            : Math.Clamp(ActualWidth * (capture ? 0.32 : 0.23), 170, capture ? 410 : 310);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Inspector is not null)
        {
            ArrangeDetail();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            CancelDraft();
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            ApplyDraft();
        }
    }

    private static bool IsActionError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException
        or System.Text.Json.JsonException or FormatException or System.Runtime.InteropServices.COMException
        or System.Security.SecurityException;

    private sealed class PathEntry(string key, string title, string location, string description, string icon, bool isOutput = false)
        : INotifyPropertyChanged
    {
        private string? value;
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Title => title;
        public string Location => location;
        public string Description => description;
        public string Icon => icon;
        public bool IsOutput => isOutput;
        public bool IsIndex => key == nameof(StudioPaths.Index);
        public string PickLabel => IsIndex ? "选择索引文件" : "选择文件夹";
        public string PickName => IsIndex ? "选择工作台 index.json 文件" : "选择" + location;
        public string SelectId => "PathsSelect" + key;
        public string PickId => "PathsPick" + key;
        public string ValueId => "PathsValue" + key;
        public string ClearId => "PathsClear" + key;
        public string ClearName => "清除" + location;
        public string Display => Value ?? "未选择";
        public string? Value
        {
            get => value;
            set
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(this.value, value))
                {
                    return;
                }
                this.value = value;
                PropertyChanged?.Invoke(this, new(nameof(Display)));
            }
        }
    }
}
