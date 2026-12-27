using System.Collections.Concurrent;
using System.IO;
using System.Runtime.CompilerServices;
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
/// 冷启动隐藏态不加载原生 <c>libSkiaSharp.dll</c>；仅在可见且处于播放态时惰性创建宿主并订阅
/// <see cref="CompositionTarget.Rendering"/>，卸载时释放原生 <see cref="Animation"/> 资源。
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
            new PropertyMetadata(true, OnPlaybackStateChanged));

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

    private SkiaLottieHost? host;

    public FufuLottieView()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) => SyncHostState();
        Unloaded += (_, _) => ReleaseHost();
        IsVisibleChanged += (_, _) => SyncHostState();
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
        Loop = false;
        IsPlaying = true;
        EnsureHostCreated();
        host?.PlayOnce(SourceUri, Speed);
    }

    private static void OnSourceUriChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FufuLottieView view) return;
        if (view.host is not null)
        {
            view.host.SetSource(view.SourceUri);
            view.SyncHostState();
        }
        else if (view.IsLoaded && view.IsVisible)
        {
            view.SyncHostState();
        }
    }

    private static void OnPlaybackStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is FufuLottieView view)
        {
            view.SyncHostState();
        }
    }

    private void SyncHostState()
    {
        if (!IsLoaded || !IsVisible)
        {
            host?.PauseAndDetach();
            return;
        }
        if (string.IsNullOrWhiteSpace(SourceUri))
        {
            return;
        }
        EnsureHostCreated();
        host?.Sync(SourceUri, Loop, IsPlaying, Speed, isVisible: true);
    }

    // 禁止内联，避免冷启动编译 FufuLottieView 时提前触发 SkiaSharp / libSkiaSharp.dll 加载。
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EnsureHostCreated()
    {
        if (host is not null) return;
        host = new SkiaLottieHost(() => Completed?.Invoke(this, EventArgs.Empty));
        Child = host.Element;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReleaseHost()
    {
        if (host is null) return;
        host.Dispose();
        host = null;
        Child = null;
    }

    private sealed class SkiaLottieHost : IDisposable
    {
        private static readonly ConcurrentDictionary<string, byte[]> ResourceBytesCache = new(StringComparer.OrdinalIgnoreCase);

        private readonly SKElement skElement;
        private readonly Action onCompleted;
        private Animation? animation;
        private string loadedUri = "";
        private bool isSubscribed;
        private bool loop = true;
        private bool isPlaying = true;
        private double speed = 1.0;
        private double elapsedSeconds;
        private TimeSpan lastRenderTime;
        private bool hasLastRenderTime;
        private bool completedFired;
        private bool disposed;

        public SkiaLottieHost(Action onCompleted)
        {
            this.onCompleted = onCompleted;
            skElement = new SKElement
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
            };
            skElement.PaintSurface += OnPaintSurface;
        }

        public UIElement Element => skElement;

        public void SetSource(string uri)
        {
            if (string.Equals(loadedUri, uri, StringComparison.OrdinalIgnoreCase)) return;
            DisposeAnimation();
            loadedUri = uri;
            EnsureAnimationLoaded();
        }

        public void Sync(string uri, bool loopFlag, bool playingFlag, double speedValue, bool isVisible)
        {
            if (disposed) return;
            loop = loopFlag;
            isPlaying = playingFlag;
            speed = speedValue;
            SetSource(uri);
            bool shouldRun = isVisible && isPlaying && animation is not null && !completedFired;
            if (shouldRun && !isSubscribed)
            {
                hasLastRenderTime = false;
                CompositionTarget.Rendering += OnCompositionRendering;
                isSubscribed = true;
            }
            else if (!shouldRun)
            {
                DetachRendering();
            }
        }

        public void PlayOnce(string uri, double speedValue)
        {
            if (disposed) return;
            loop = false;
            isPlaying = true;
            speed = speedValue;
            SetSource(uri);
            elapsedSeconds = 0;
            completedFired = false;
            hasLastRenderTime = false;
            if (animation is not null && !isSubscribed)
            {
                CompositionTarget.Rendering += OnCompositionRendering;
                isSubscribed = true;
            }
            skElement.InvalidateVisual();
        }

        public void PauseAndDetach() => DetachRendering();

        private void EnsureAnimationLoaded()
        {
            if (animation is not null || string.IsNullOrWhiteSpace(loadedUri)) return;
            try
            {
                byte[] bytes = ResourceBytesCache.GetOrAdd(loadedUri, uri =>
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
                animation = null;
            }
        }

        private void DetachRendering()
        {
            if (!isSubscribed) return;
            CompositionTarget.Rendering -= OnCompositionRendering;
            isSubscribed = false;
            hasLastRenderTime = false;
        }

        private void DisposeAnimation()
        {
            DetachRendering();
            animation?.Dispose();
            animation = null;
            elapsedSeconds = 0;
            completedFired = false;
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
            elapsedSeconds += dt * Math.Clamp(speed, 0.1, 4.0);

            if (loop)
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
                onCompleted();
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

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            skElement.PaintSurface -= OnPaintSurface;
            DisposeAnimation();
        }
    }
}
