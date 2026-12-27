using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PrismShelf.Core.Diagnostics;
using Windows.Media;
using Windows.Storage.Streams;

namespace PrismShelf.Features.Audio.Engine;

/// <summary>
/// Windows 10/11 系统媒体传输控件（SMTC）桥接器。
/// 通过 <c>combase.dll</c> + vtable 调用 <c>ISystemMediaTransportControlsInterop::GetForWindow</c>（兼容 .NET 8），
/// 同步曲目封面/元数据/时间线，并将系统媒体键事件安全派发至 WPF Dispatcher。
/// </summary>
internal sealed class SmtcBridge : IDisposable
{
    private static readonly Guid InteropIid = new("DDB0472D-C911-4A1F-86D9-DC3D71A95F5A");
    private static readonly Guid SmtcIid = new("99FA3FF4-1742-42A6-902E-087D41F965EC"); // ISystemMediaTransportControls

    [DllImport("combase.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int WindowsCreateString(
        [MarshalAs(UnmanagedType.LPWStr)] string sourceString,
        int length,
        out IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetForWindowDelegate(IntPtr self, IntPtr appWindow, ref Guid riid, out IntPtr smtcPtr);

    private readonly Dispatcher dispatcher;
    private SystemMediaTransportControls? smtc;
    private string? cachedThumbKey;
    private DateTimeOffset lastTimelineUpdate = DateTimeOffset.MinValue;
    private bool initFailed;
    private bool disposed;

    public SmtcBridge(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
    }

    public event Action? PlayRequested;
    public event Action? PauseRequested;
    public event Action? NextRequested;
    public event Action? PreviousRequested;
    public event Action<TimeSpan>? SeekRequested;

    /// <summary>将 SMTC 绑定到指定 WPF 宿主窗口。</summary>
    public void AttachWindow(Window hostWindow)
    {
        if (disposed || smtc is not null || initFailed) return;
        try
        {
            IntPtr hwnd = new WindowInteropHelper(hostWindow).EnsureHandle();
            if (hwnd == IntPtr.Zero) return;

            IntPtr rawPtr = GetSmtcForWindow(hwnd);
            if (rawPtr == IntPtr.Zero)
            {
                initFailed = true;
                AppLogger.Warn("SMTC GetForWindow 返回空指针，已降级为无系统媒体键模式");
                return;
            }

            try
            {
                smtc = WinRT.MarshalInterface<SystemMediaTransportControls>.FromAbi(rawPtr);
            }
            finally
            {
                Marshal.Release(rawPtr);
            }

            smtc.IsEnabled = true;
            smtc.IsPlayEnabled = true;
            smtc.IsPauseEnabled = true;
            smtc.IsNextEnabled = true;
            smtc.IsPreviousEnabled = true;
            smtc.IsStopEnabled = true;
            smtc.ButtonPressed += OnButtonPressed;
            smtc.PlaybackPositionChangeRequested += OnPositionChangeRequested;
            AppLogger.Info("SMTC 系统媒体传输控件已绑定主窗口");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            initFailed = true;
            AppLogger.Warn("SMTC 初始化失败，已降级为无系统媒体键模式", ex);
        }
    }

    private static IntPtr GetSmtcForWindow(IntPtr hwnd)
    {
        const string className = "Windows.Media.SystemMediaTransportControls";
        int hr = WindowsCreateString(className, className.Length, out IntPtr hstring);
        if (hr != 0 || hstring == IntPtr.Zero) return IntPtr.Zero;

        IntPtr interopFactory = IntPtr.Zero;
        try
        {
            Guid interopIid = InteropIid;
            hr = RoGetActivationFactory(hstring, ref interopIid, out interopFactory);
            if (hr != 0 || interopFactory == IntPtr.Zero)
            {
                AppLogger.Warn($"SMTC RoGetActivationFactory 失败 hr=0x{hr:X8}");
                return IntPtr.Zero;
            }

            // IInspectable 占 0..5 共 6 个槽位，ISystemMediaTransportControlsInterop::GetForWindow 位于槽位 6。
            IntPtr vtable = Marshal.ReadIntPtr(interopFactory);
            IntPtr fnPtr = Marshal.ReadIntPtr(vtable, 6 * IntPtr.Size);
            var getForWindow = Marshal.GetDelegateForFunctionPointer<GetForWindowDelegate>(fnPtr);

            Guid smtcIid = SmtcIid;
            hr = getForWindow(interopFactory, hwnd, ref smtcIid, out IntPtr rawSmtc);
            if (hr != 0 || rawSmtc == IntPtr.Zero)
            {
                AppLogger.Warn($"SMTC GetForWindow 失败 hr=0x{hr:X8}");
                return IntPtr.Zero;
            }
            return rawSmtc;
        }
        finally
        {
            if (interopFactory != IntPtr.Zero) Marshal.Release(interopFactory);
            WindowsDeleteString(hstring);
        }
    }

    public void UpdatePlaybackState(bool isPlaying, bool hasTrack)
    {
        if (disposed || smtc is null) return;
        try
        {
            smtc.PlaybackStatus = !hasTrack
                ? MediaPlaybackStatus.Stopped
                : isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        }
        catch (Exception)
        {
        }
    }

    public void UpdateMetadata(AudioTrack? track, BitmapSource? cover)
    {
        if (disposed || smtc is null) return;
        try
        {
            var updater = smtc.DisplayUpdater;
            if (track is null)
            {
                updater.ClearAll();
                updater.Update();
                cachedThumbKey = null;
                return;
            }

            updater.Type = MediaPlaybackType.Music;
            var music = updater.MusicProperties;
            music.Title = track.Title;
            music.Artist = track.Artist;
            music.AlbumTitle = track.AlbumTitle;
            music.TrackNumber = (uint)Math.Max(0, track.TrackSort);

            string thumbKey = $"{track.AlbumId}|{cover?.PixelWidth ?? 0}";
            if (!string.Equals(thumbKey, cachedThumbKey, StringComparison.Ordinal))
            {
                cachedThumbKey = thumbKey;
                updater.Thumbnail = EncodeThumbnail(cover);
            }
            updater.Update();
        }
        catch (Exception)
        {
        }
    }

    public void UpdateTimeline(TimeSpan position, TimeSpan duration, bool force = false)
    {
        if (disposed || smtc is null) return;
        var now = DateTimeOffset.UtcNow;
        if (!force && (now - lastTimelineUpdate).TotalSeconds < 1.0) return;
        lastTimelineUpdate = now;
        try
        {
            var safeDur = duration > TimeSpan.Zero ? duration : TimeSpan.FromSeconds(1);
            var safePos = position < TimeSpan.Zero ? TimeSpan.Zero : position > safeDur ? safeDur : position;
            smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = safePos,
                MaxSeekTime = safeDur,
                EndTime = safeDur,
            });
        }
        catch (Exception)
        {
        }
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        dispatcher.BeginInvoke(() =>
        {
            if (disposed) return;
            switch (button)
            {
                case SystemMediaTransportControlsButton.Play: PlayRequested?.Invoke(); break;
                case SystemMediaTransportControlsButton.Pause:
                case SystemMediaTransportControlsButton.Stop: PauseRequested?.Invoke(); break;
                case SystemMediaTransportControlsButton.Next: NextRequested?.Invoke(); break;
                case SystemMediaTransportControlsButton.Previous: PreviousRequested?.Invoke(); break;
            }
        });
    }

    private void OnPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        var target = args.RequestedPlaybackPosition;
        dispatcher.BeginInvoke(() =>
        {
            if (!disposed) SeekRequested?.Invoke(target);
        });
    }

    private static RandomAccessStreamReference? EncodeThumbnail(BitmapSource? cover)
    {
        if (cover is null) return null;
        try
        {
            double scale = Math.Min(1.0, 256.0 / Math.Max(1, Math.Max(cover.PixelWidth, cover.PixelHeight)));
            BitmapSource scaled = scale < 0.99
                ? new TransformedBitmap(cover, new ScaleTransform(scale, scale))
                : cover;

            var encoder = new JpegBitmapEncoder { QualityLevel = 84 };
            encoder.Frames.Add(BitmapFrame.Create(scaled));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            byte[] jpeg = ms.ToArray();
            if (jpeg.Length == 0) return null;

            var ras = new InMemoryRandomAccessStream();
            ras.WriteAsync(jpeg.AsBuffer()).AsTask().GetAwaiter().GetResult();
            ras.Seek(0);
            return RandomAccessStreamReference.CreateFromStream(ras);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (smtc is not null)
        {
            try
            {
                smtc.ButtonPressed -= OnButtonPressed;
                smtc.PlaybackPositionChangeRequested -= OnPositionChangeRequested;
                smtc.IsEnabled = false;
            }
            catch (Exception)
            {
            }
            smtc = null;
        }
    }
}
