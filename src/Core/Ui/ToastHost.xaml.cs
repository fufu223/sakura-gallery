using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PrismShelf.Core.Ui;

/// <summary>
/// 窗口级统一非阻塞 Toast 提示与轻量进度胶囊宿主。
/// 内部使用有界队列防重叠，支持撤销操作与后台线程安全调度。
/// </summary>
public partial class ToastHost : UserControl, IToastService
{
    private const int MaxQueueSize = 6;
    private readonly Queue<ToastEntry> queue = new();
    private readonly DispatcherTimer timer = new();
    private ToastEntry? active;
    private string? activeProgressId;
    private Action? activeProgressCancel;

    /// <summary>初始化 Toast 宿主。</summary>
    public ToastHost()
    {
        InitializeComponent();
        timer.Tick += (_, _) => DismissCurrent();
        Unloaded += (_, _) => timer.Stop();
    }

    /// <inheritdoc />
    public void Show(
        string message,
        ToastLevel level = ToastLevel.Info,
        string? actionText = null,
        Action? action = null,
        TimeSpan? duration = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Show(message, level, actionText, action, duration));
            return;
        }

        TimeSpan effectiveDuration = duration ?? (action is not null
            ? TimeSpan.FromSeconds(4.8)
            : level is ToastLevel.Warning or ToastLevel.Error
                ? TimeSpan.FromSeconds(5.5)
                : TimeSpan.FromSeconds(3.2));

        var entry = new ToastEntry(message.Trim(), level, actionText, action, effectiveDuration);
        if (active is null && activeProgressId is null)
        {
            Present(entry);
            return;
        }

        // 若队列已满，丢弃最旧条目防止堆积。
        while (queue.Count >= MaxQueueSize)
        {
            queue.Dequeue();
        }
        queue.Enqueue(entry);
    }

    /// <inheritdoc />
    public void ShowProgress(string id, string message, double? fraction = null, Action? cancel = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return;
        }
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => ShowProgress(id, message, fraction, cancel));
            return;
        }

        timer.Stop();
        active = null;
        activeProgressId = id;
        activeProgressCancel = cancel;
        LevelDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "BrandBlue");
        MessageText.Text = message;
        if (cancel is not null)
        {
            ActionBtn.Content = "取消";
            ActionBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ActionBtn.Visibility = Visibility.Collapsed;
        }

        ProgressLine.Visibility = Visibility.Visible;
        if (fraction is double value)
        {
            ProgressLine.IsIndeterminate = false;
            ProgressLine.Value = Math.Clamp(value, 0, 1);
        }
        else
        {
            ProgressLine.IsIndeterminate = true;
        }

        ShowCard();
    }

    /// <inheritdoc />
    public void CompleteProgress(string id)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => CompleteProgress(id));
            return;
        }
        if (!string.Equals(activeProgressId, id, StringComparison.Ordinal))
        {
            return;
        }
        activeProgressId = null;
        activeProgressCancel = null;
        ProgressLine.IsIndeterminate = false;
        ProgressLine.Visibility = Visibility.Collapsed;
        AdvanceQueueOrHide();
    }

    private void Present(ToastEntry entry)
    {
        active = entry;
        ProgressLine.IsIndeterminate = false;
        ProgressLine.Visibility = Visibility.Collapsed;

        string brushKey = entry.Level switch
        {
            ToastLevel.Success => "SuccessBrush",
            ToastLevel.Warning => "WarningBrush",
            ToastLevel.Error => "DangerBrush",
            _ => "BrandBlue",
        };
        LevelDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, brushKey);
        MessageText.Text = entry.Message;

        if (!string.IsNullOrWhiteSpace(entry.ActionText) && entry.Action is not null)
        {
            ActionBtn.Content = entry.ActionText;
            ActionBtn.Visibility = Visibility.Visible;
        }
        else
        {
            ActionBtn.Visibility = Visibility.Collapsed;
        }

        ShowCard();
        timer.Stop();
        timer.Interval = entry.Duration;
        timer.Start();
    }

    private void ShowCard()
    {
        Visibility = Visibility.Visible;
        BeginAnimation(OpacityProperty, new DoubleAnimation(Opacity, 1, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }

    private void DismissCurrent()
    {
        timer.Stop();
        active = null;
        AdvanceQueueOrHide();
    }

    private void AdvanceQueueOrHide()
    {
        if (queue.Count > 0)
        {
            Present(queue.Dequeue());
            return;
        }

        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(150));
        fade.Completed += (_, _) =>
        {
            if (active is null && activeProgressId is null && queue.Count == 0)
            {
                Visibility = Visibility.Collapsed;
            }
        };
        BeginAnimation(OpacityProperty, fade);
    }

    private void ActionClick(object sender, RoutedEventArgs e)
    {
        if (activeProgressId is not null)
        {
            Action? cancel = activeProgressCancel;
            string id = activeProgressId;
            CompleteProgress(id);
            cancel?.Invoke();
            return;
        }

        Action? callback = active?.Action;
        DismissCurrent();
        callback?.Invoke();
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        if (activeProgressId is not null)
        {
            CompleteProgress(activeProgressId);
            return;
        }
        DismissCurrent();
    }

    private sealed record ToastEntry(
        string Message,
        ToastLevel Level,
        string? ActionText,
        Action? Action,
        TimeSpan Duration);
}
