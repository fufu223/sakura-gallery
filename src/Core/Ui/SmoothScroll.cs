using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PrismShelf.Core.Ui;

/// <summary>
/// 附加式阻尼平滑滚轮滚动器。仅在插值运动期间订阅 <see cref="CompositionTarget.Rendering"/>，
/// 静止状态零 CPU 占用；按住 <c>Ctrl</c>/<c>Shift</c> 或外部拖动滚动条时不抢占。
/// </summary>
public static class SmoothScroll
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(SmoothScroll),
        new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State",
        typeof(ScrollState),
        typeof(SmoothScroll),
        new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if ((bool)e.NewValue)
        {
            element.Loaded += OnElementLoaded;
            element.Unloaded += OnElementUnloaded;
            if (element.IsLoaded) Attach(element);
        }
        else
        {
            element.Loaded -= OnElementLoaded;
            element.Unloaded -= OnElementUnloaded;
            Detach(element);
        }
    }

    private static void OnElementLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element) Attach(element);
    }

    private static void OnElementUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element) Detach(element);
    }

    private static void Attach(FrameworkElement element)
    {
        if (element.GetValue(StateProperty) is ScrollState) return;
        var viewer = FindScrollViewer(element);
        if (viewer is null) return;
        var state = new ScrollState(viewer);
        element.SetValue(StateProperty, state);
        viewer.PreviewMouseWheel += state.OnPreviewMouseWheel;
        viewer.ScrollChanged += state.OnScrollChanged;
    }

    private static void Detach(FrameworkElement element)
    {
        if (element.GetValue(StateProperty) is not ScrollState state) return;
        state.Dispose();
        element.ClearValue(StateProperty);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer) return viewer;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (FindScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        }
        return null;
    }

    private sealed class ScrollState(ScrollViewer viewer) : IDisposable
    {
        private double targetOffset;
        private double lastAppliedOffset;
        private bool animating;

        public void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0 || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) != 0) return;
            if (viewer.ScrollableHeight <= 0) return;

            if (!animating)
            {
                targetOffset = viewer.VerticalOffset;
            }
            double step = -e.Delta * 0.92;
            targetOffset = Math.Clamp(targetOffset + step, 0, viewer.ScrollableHeight);
            lastAppliedOffset = viewer.VerticalOffset;
            if (!animating)
            {
                animating = true;
                CompositionTarget.Rendering += OnRendering;
            }
            e.Handled = true;
        }

        public void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!animating)
            {
                targetOffset = viewer.VerticalOffset;
                return;
            }
            // 用户拖动滚动条或外部代码跳转时立即放弃当前动画避免回弹抢占。
            if (Math.Abs(viewer.VerticalOffset - lastAppliedOffset) > 2.0 && Math.Abs(e.VerticalChange) > 0)
            {
                Stop();
                targetOffset = viewer.VerticalOffset;
            }
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            double max = viewer.ScrollableHeight;
            if (max <= 0)
            {
                Stop();
                return;
            }
            targetOffset = Math.Clamp(targetOffset, 0, max);
            double current = viewer.VerticalOffset;
            double delta = targetOffset - current;
            if (Math.Abs(delta) < 0.6)
            {
                lastAppliedOffset = targetOffset;
                viewer.ScrollToVerticalOffset(targetOffset);
                Stop();
                return;
            }
            double next = current + delta * 0.24;
            lastAppliedOffset = next;
            viewer.ScrollToVerticalOffset(next);
        }

        private void Stop()
        {
            if (!animating) return;
            animating = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        public void Dispose()
        {
            Stop();
            viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
            viewer.ScrollChanged -= OnScrollChanged;
        }
    }
}
