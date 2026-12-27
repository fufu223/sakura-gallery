using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PrismShelf.Atelier.Motion;

/// <summary>按钮 Fufu 物理微交互强度预设。</summary>
public enum FufuEffectKind
{
    None,
    Squish,
    Primary,
    Burst,
}

/// <summary>
/// 全站统一初音 Fufu 软弹弹簧物理附加行为。
/// 通过二阶阻尼弹簧（刚度 460、阻尼 18）驱动按钮 ScaleTransform，可任意连点打断且不破坏现有位移/悬停动画。
/// </summary>
public static class FufuMotion
{
    public static readonly DependencyProperty EffectProperty =
        DependencyProperty.RegisterAttached(
            "Effect",
            typeof(FufuEffectKind),
            typeof(FufuMotion),
            new PropertyMetadata(FufuEffectKind.None, OnEffectChanged));

    public static readonly DependencyProperty BurstKindProperty =
        DependencyProperty.RegisterAttached(
            "BurstKind",
            typeof(FufuBurstKind),
            typeof(FufuMotion),
            new PropertyMetadata(FufuBurstKind.Sparkle));

    private static readonly DependencyProperty SpringStateProperty =
        DependencyProperty.RegisterAttached(
            "SpringState",
            typeof(SpringState),
            typeof(FufuMotion));

    private static readonly List<SpringState> ActiveSprings = [];
    private static bool isTickSubscribed;
    private static TimeSpan lastTick;
    private static bool hasLastTick;

    public static FufuEffectKind GetEffect(DependencyObject obj) => (FufuEffectKind)obj.GetValue(EffectProperty);
    public static void SetEffect(DependencyObject obj, FufuEffectKind value) => obj.SetValue(EffectProperty, value);

    public static FufuBurstKind GetBurstKind(DependencyObject obj) => (FufuBurstKind)obj.GetValue(BurstKindProperty);
    public static void SetBurstKind(DependencyObject obj, FufuBurstKind value) => obj.SetValue(BurstKindProperty, value);

    /// <summary>在指定控件中心点发射全窗 Fufu 粒子特效。</summary>
    public static void EmitAt(FrameworkElement? element, FufuBurstKind kind)
    {
        if (element is null || !element.IsVisible) return;
        var win = Window.GetWindow(element) as AtelierWindow;
        var layer = win?.ParticleLayer;
        if (layer is null || !layer.IsLoaded) return;

        try
        {
            var center = new Point(element.ActualWidth * 0.5, element.ActualHeight * 0.5);
            var mapped = element.TranslatePoint(center, layer);
            layer.EmitBurst(mapped, kind);
        }
        catch (InvalidOperationException)
        {
        }
    }

    /// <summary>对计数徽章执行一次 Q 弹过冲跳动（如追番数 / 收藏数变更）。</summary>
    public static void PopBadge(FrameworkElement? badge)
    {
        if (badge is null || !SystemParameters.ClientAreaAnimation) return;
        var state = EnsureSpringState(badge);
        state.ScaleX = 1.32;
        state.ScaleY = 1.24;
        state.VelX = 1.8;
        state.VelY = 1.6;
        state.TargetX = 1.0;
        state.TargetY = 1.0;
        state.Stiffness = 380;
        state.Damping = 14;
        Activate(state);
    }

    private static void OnEffectChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase btn) return;

        btn.PreviewMouseLeftButtonDown -= OnPointerDown;
        btn.PreviewMouseLeftButtonUp -= OnPointerUp;
        btn.MouseLeave -= OnPointerLeave;
        btn.Click -= OnButtonClick;

        if (e.NewValue is FufuEffectKind kind && kind != FufuEffectKind.None)
        {
            btn.PreviewMouseLeftButtonDown += OnPointerDown;
            btn.PreviewMouseLeftButtonUp += OnPointerUp;
            btn.MouseLeave += OnPointerLeave;
            if (kind is FufuEffectKind.Primary or FufuEffectKind.Burst)
            {
                btn.Click += OnButtonClick;
            }
        }
    }

    private static void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement el || !el.IsEnabled || !SystemParameters.ClientAreaAnimation) return;
        bool compact = el.ActualWidth > 0 && el.ActualWidth <= 42;
        var state = EnsureSpringState(el);
        state.TargetX = compact ? 1.10 : 1.055;
        state.TargetY = compact ? 0.86 : 0.91;
        state.Stiffness = 620;
        state.Damping = 26;
        Activate(state);
    }

    private static void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement el || !SystemParameters.ClientAreaAnimation) return;
        ReleaseSpring(el, bounce: true);
    }

    private static void OnPointerLeave(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        if (el.GetValue(SpringStateProperty) is SpringState state && (Math.Abs(state.TargetX - 1.0) > 0.001 || Math.Abs(state.TargetY - 1.0) > 0.001))
        {
            ReleaseSpring(el, bounce: false);
        }
    }

    private static void OnButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement el) return;
        var effect = GetEffect(el);
        if (effect == FufuEffectKind.Primary)
        {
            EmitAt(el, FufuBurstKind.Sparkle);
        }
        else if (effect == FufuEffectKind.Burst)
        {
            EmitAt(el, GetBurstKind(el));
        }
    }

    private static void ReleaseSpring(FrameworkElement el, bool bounce)
    {
        var state = EnsureSpringState(el);
        state.TargetX = 1.0;
        state.TargetY = 1.0;
        state.Stiffness = 460;
        state.Damping = bounce ? 16 : 24;
        if (bounce)
        {
            state.VelX += 0.95;
            state.VelY += 1.65;
        }
        Activate(state);
    }

    private static SpringState EnsureSpringState(FrameworkElement el)
    {
        if (el.GetValue(SpringStateProperty) is SpringState existing)
        {
            return existing;
        }

        el.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1.0, 1.0);
        if (el.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            group.Children.Add(scale);
        }
        else if (el.RenderTransform is null || el.RenderTransform == Transform.Identity)
        {
            el.RenderTransform = scale;
        }
        else
        {
            var merged = new TransformGroup();
            merged.Children.Add(el.RenderTransform);
            merged.Children.Add(scale);
            el.RenderTransform = merged;
        }

        var state = new SpringState(scale);
        el.SetValue(SpringStateProperty, state);
        return state;
    }

    private static void Activate(SpringState state)
    {
        if (!ActiveSprings.Contains(state))
        {
            ActiveSprings.Add(state);
        }
        if (!isTickSubscribed)
        {
            hasLastTick = false;
            CompositionTarget.Rendering += OnTick;
            isTickSubscribed = true;
        }
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs args) return;
        if (!hasLastTick)
        {
            lastTick = args.RenderingTime;
            hasLastTick = true;
            return;
        }

        double dt = (args.RenderingTime - lastTick).TotalSeconds;
        lastTick = args.RenderingTime;
        if (dt <= 0) return;
        if (dt > 0.04) dt = 0.016;

        for (int i = ActiveSprings.Count - 1; i >= 0; i--)
        {
            var s = ActiveSprings[i];
            double ax = ((s.TargetX - s.ScaleX) * s.Stiffness) - (s.VelX * s.Damping);
            double ay = ((s.TargetY - s.ScaleY) * s.Stiffness) - (s.VelY * s.Damping);
            s.VelX += ax * dt;
            s.VelY += ay * dt;
            s.ScaleX += s.VelX * dt;
            s.ScaleY += s.VelY * dt;

            s.Transform.ScaleX = Math.Clamp(s.ScaleX, 0.72, 1.48);
            s.Transform.ScaleY = Math.Clamp(s.ScaleY, 0.72, 1.48);

            bool settled = Math.Abs(s.ScaleX - s.TargetX) < 0.002 &&
                           Math.Abs(s.ScaleY - s.TargetY) < 0.002 &&
                           Math.Abs(s.VelX) < 0.02 &&
                           Math.Abs(s.VelY) < 0.02;
            if (settled)
            {
                s.ScaleX = s.TargetX;
                s.ScaleY = s.TargetY;
                s.VelX = 0;
                s.VelY = 0;
                s.Transform.ScaleX = s.TargetX;
                s.Transform.ScaleY = s.TargetY;
                ActiveSprings.RemoveAt(i);
            }
        }

        if (ActiveSprings.Count == 0 && isTickSubscribed)
        {
            CompositionTarget.Rendering -= OnTick;
            isTickSubscribed = false;
            hasLastTick = false;
        }
    }

    private sealed class SpringState(ScaleTransform transform)
    {
        public ScaleTransform Transform { get; } = transform;
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public double VelX { get; set; }
        public double VelY { get; set; }
        public double TargetX { get; set; } = 1.0;
        public double TargetY { get; set; } = 1.0;
        public double Stiffness { get; set; } = 460;
        public double Damping { get; set; } = 18;
    }
}
