using System.Collections.Concurrent;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SkiaSharp;
using SkiaSharp.Skottie;
using SkiaSharp.Views.Desktop;
using SkiaSharp.Views.WPF;

namespace PrismShelf.Atelier.Motion;

/// <summary>
/// 基于 SkiaSharp.Skottie 的商业级 Lottie 矢量动效播放控件。
/// 仅在可见且处于播放态时订阅 <see cref="CompositionTarget.Rendering"/>，隐藏或卸载立即休眠（空载 0% CPU）。
/// </summary>
public sealed class FufuLottieView : Border
{
    public static readonly DependencyProperty SourceUriProperty =
        DependencyProperty.Register(
            nameof(SourceUri),
            typeof(string),
            typeof(FufuLottieView),
            new PropertyMetadata("", OnSourceUriChanged));

    public static readonly DependencyProperty LoopProperty =
        DependencyProperty.Register(
            nameof(Loop),
            typeof(bool),
            typeof(FufuLottieView),
            new PropertyMetadata(true));

    public static readonly DependencyProperty IsPlayingProperty =
        DependencyProperty.Register(
            nameof(IsPlaying),
            typeof(bool),
            typeof(FufuLottieView),
            new PropertyMetadata(true, OnPlaybackStateChanged));

    public static readonly DependencyProperty SpeedProperty =
        DependencyProperty.Register(
            nameof(Speed),
            typeof(double),
            typeof(FufuLottieView),
            new PropertyMetadata(1.0));

    private static readonly ConcurrentDictionary<string, byte[]> ResourceBytesCache = new(StringComparer.OrdinalIgnoreCase);

    private readonly SKElement skElement;
    private Animation? animation;
    private bool isSubscribed;
    private double elapsedSeconds;
    private TimeSpan lastRenderTime;
    private bool hasLastRenderTime;
    private bool completedFired;

    public FufuLottieView()
    {
        skElement = new SKElement
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        skElement.PaintSurface += OnPaintSurface;
        Child = skElement;
        IsHitTestVisible = false;

        Loaded += (_, _) =>
        {
            EnsureAnimationLoaded();
            SyncRenderingSubscription();
        };
        Unloaded += (_, _) => DetachRendering();
        IsVisibleChanged += (_, _) => SyncRenderingSubscription();
    }

    /// <summary>动画单次播放完成时触发（<see cref="Loop"/> 为 <c>false</c> 时生效）。</summary>
    public event EventHandler? Completed;

    public string SourceUri
    {
        get => (string)GetValue(SourceUriProperty);
        set => SetValue(SourceUriProperty, value);
    }

    public bool Loop
    {
        get => (bool)GetValue(LoopProperty);
        set => SetValue(LoopProperty, value);
    }

    public bool IsPlaying
    {
        get => (bool)GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    public double Speed
    {
        get => (double)GetValue(SpeedProperty);
        set => SetValue(SpeedProperty, value);
    }

    /// <summary>从第 0 帧开始播放一次。</summary>
    public void PlayOnce()
    {
        EnsureAnimationLoaded();
        elapsedSeconds = 0;
        completedFired = false;
        hasLastRenderTime = false;
        Loop = false;
        IsPlaying = true;
        SyncRenderingSubscription();
        skElement.InvalidateVisual();
    }

    private static void OnSourceUriChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FufuLottieView view) return;
        view.DisposeAnimation();
        view.EnsureAnimationLoaded();
        view.SyncRenderingSubscription();
    }

    private static void OnPlaybackStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FufuLottieView view)
        {
            view.hasLastRenderTime = false;
            view.SyncRenderingSubscription();
        }
    }

    private void EnsureAnimationLoaded()
    {
        if (animation is not null || string.IsNullOrWhiteSpace(SourceUri)) return;
        try
        {
            byte[] bytes = ResourceBytesCache.GetOrAdd(SourceUri, uri =>
            {
                var info = Application.GetResourceStream(new Uri(uri, UriKind.Absolute));
                if (info?.Stream is null) return [];
                using var ms = new MemoryStream();
                info.Stream.CopyTo(ms);
                return ms.ToArray();
            });
            if (bytes.Length == 0) return;

            using var stream = new MemoryStream(bytes, writable: false);
            if (Animation.TryCreate(stream, out var parsed) && parsed is not null)
            {
                animation = parsed;
                animation.SeekFrameTime(0);
                elapsedSeconds = 0;
                completedFired = false;
                skElement.InvalidateVisual();
            }
        }
        catch (Exception)
        {
            // 动画资源加载失败时静默退化为空白，绝不阻断业务界面。
            animation = null;
        }
    }

    private void DisposeAnimation()
    {
        DetachRendering();
        animation?.Dispose();
        animation = null;
        elapsedSeconds = 0;
        completedFired = false;
    }

    private void SyncRenderingSubscription()
    {
        bool shouldRun = IsLoaded && IsVisible && IsPlaying && animation is not null && !completedFired;
        if (shouldRun && !isSubscribed)
        {
            hasLastRenderTime = false;
            CompositionTarget.Rendering += OnCompositionRendering;
            isSubscribed = true;
        }
        else if (!shouldRun && isSubscribed)
        {
            DetachRendering();
        }
    }

    private void DetachRendering()
    {
        if (!isSubscribed) return;
        CompositionTarget.Rendering -= OnCompositionRendering;
        isSubscribed = false;
        hasLastRenderTime = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (animation is null || e is not RenderingEventArgs args) return;
        if (!hasLastRenderTime)
        {
            lastRenderTime = args.RenderingTime;
            hasLastRenderTime = true;
            return;
        }

        double dt = (args.RenderingTime - lastRenderTime).TotalSeconds;
        lastRenderTime = args.RenderingTime;
        if (dt <= 0) return;
        if (dt > 0.1) dt = 0.016;

        double duration = Math.Max(0.05, animation.Duration.TotalSeconds);
        elapsedSeconds += dt * Math.Clamp(Speed, 0.1, 4.0);

        if (Loop)
        {
            elapsedSeconds %= duration;
        }
        else if (elapsedSeconds >= duration)
        {
            elapsedSeconds = duration;
            completedFired = true;
            DetachRendering();
            animation.SeekFrameTime(elapsedSeconds);
            skElement.InvalidateVisual();
            Completed?.Invoke(this, EventArgs.Empty);
            return;
        }

        animation.SeekFrameTime(elapsedSeconds);
        skElement.InvalidateVisual();
    }

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        if (animation is null) return;

        float srcW = Math.Max(1f, animation.Size.Width);
        float srcH = Math.Max(1f, animation.Size.Height);
        float dstW = e.Info.Width;
        float dstH = e.Info.Height;
        float scale = Math.Min(dstW / srcW, dstH / srcH);
        float w = srcW * scale;
        float h = srcH * scale;
        var dest = SKRect.Create((dstW - w) * 0.5f, (dstH - h) * 0.5f, w, h);
        animation.Render(canvas, dest);
    }
}
