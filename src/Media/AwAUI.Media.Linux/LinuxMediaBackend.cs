using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Linux.Gtk;
using AwAUI.Media.Linux.Interop;
using AwAUI.Platform;
using AwAUI.X11;

namespace AwAUI.Media.Linux;

/// <summary>
/// Linux 音视频后端（design/32，D60 / #339）：
/// 运行时 <c>dlopen</c> 系统 GStreamer 1.0（<c>playbin</c>），支持：
/// <list type="bullet">
/// <item>纯音频模式：关闭视频管线，零显示服务器依赖（X11 / Wayland / 无头服务器通用）；</item>
/// <item>自绘合成模式（<see cref="MediaPresentationMode.Composited"/> / <see cref="MediaPresentationMode.HeadlessOrSoftware"/>）：通过 <c>videoconvert ! appsink</c> 提取 BGRA 帧进入 AwAUI 自绘合成管线（支持软件渲染、视频上方叠加 UI 及无显示服务器运行）；</item>
/// <item>X11 视频模式：创建子 XWindow 挂入 <see cref="X11Window"/> 的 <see cref="NativeViewHostManager"/> 并绑定 <c>GstVideoOverlay</c>；</item>
/// <item>Wayland / GTK 视频模式：创建 <c>gtksink</c> / <c>gtkglsink</c> 并将原生 <c>GtkWidget*</c> 挂入 <see cref="GtkWindow"/> 的 <see cref="NativeViewHostManager"/>。</item>
/// </list>
/// </summary>
public sealed class LinuxMediaBackend : MediaBackend
{
    readonly GstMediaApi _gst;

    public LinuxMediaBackend(GstMediaApi? gstApi = null)
    {
        _gst = gstApi ?? new NativeGstMediaApi();
    }

    public override string Name => "Linux GStreamer 1.0 (playbin)";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.HardwareAcceleration
        | MediaCapabilities.CustomDataSource
        | MediaCapabilities.CompositedFrames
        | MediaCapabilities.SnapshotCapture;

    public override Task<MediaPlayerInstance> CreatePlayerAsync(
        MediaKind kind,
        WindowImpl? hostWindow,
        MediaCreationOptions options,
        IMediaPlayerEvents events,
        CancellationToken ct)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (events is null) throw new ArgumentNullException(nameof(events));
        ct.ThrowIfCancellationRequested();

        if (!_gst.EnsureInitialized(out var error))
        {
            throw new MediaInitializationException(
                MediaErrorCode.LibraryLoadFailed,
                error ?? "Failed to initialize system GStreamer 1.0.");
        }

        IntPtr playbin = _gst.CreateElement("playbin", null);
        if (playbin == IntPtr.Zero)
        {
            throw new MediaInitializationException(
                MediaErrorCode.LibraryLoadFailed,
                "Failed to create GStreamer 'playbin' element (install gst-plugins-base).");
        }

        _gst.SetObjectUIntProperty(playbin, "flags", LinuxMediaInteropMath.ComputePlaybinFlags(kind));

        NativeViewHandle handle = NativeViewHandle.Empty;
        IntPtr x11Display = IntPtr.Zero;
        ulong x11ChildWindow = 0;
        IntPtr ownedGtkWidget = IntPtr.Zero;
        IntPtr appSink = IntPtr.Zero;

        bool composited = kind == MediaKind.Video
            && options.PresentationMode is MediaPresentationMode.Composited or MediaPresentationMode.HeadlessOrSoftware;

        if (composited)
        {
            if (!_gst.CreateCompositedVideoSink(out IntPtr sinkBin, out appSink)
                || sinkBin == IntPtr.Zero || appSink == IntPtr.Zero)
            {
                _gst.UnrefObject(playbin);
                throw new MediaInitializationException(
                    MediaErrorCode.LibraryLoadFailed,
                    "Failed to create GStreamer composited video appsink (install gst-plugins-base / libgstapp-1.0).");
            }
            _gst.SetObjectProperty(playbin, "video-sink", sinkBin);
        }
        else if (kind == MediaKind.Video)
        {
            if (hostWindow is X11Window x11Win)
            {
                x11Display = x11Win.DisplayHandle;
                x11ChildWindow = X11ChildWindowNative.XCreateSimpleWindow(
                    x11Display, x11Win.WindowHandle, 0, 0, 1, 1, 0, 0, 0);
                X11ChildWindowNative.XFlush(x11Display);
                _gst.SetVideoOverlayWindowHandle(playbin, (nuint)x11ChildWindow);
                handle = new NativeViewHandle(new IntPtr((long)x11ChildWindow), "linux_x11_gst_video");
            }
            else if (hostWindow is GtkWindow)
            {
                IntPtr gtkSink = _gst.CreateElement("gtksink", null);
                if (gtkSink == IntPtr.Zero) gtkSink = _gst.CreateElement("gtkglsink", null);
                if (gtkSink != IntPtr.Zero)
                {
                    _gst.SetObjectProperty(playbin, "video-sink", gtkSink);
                    IntPtr widget = _gst.GetObjectProperty(gtkSink, "widget");
                    if (widget != IntPtr.Zero)
                    {
                        ownedGtkWidget = widget;
                        handle = new NativeViewHandle(widget, "linux_gtk_gst_video");
                    }
                }
            }
        }

        var instance = new LinuxMediaPlayerInstance(
            _gst, playbin, handle, x11Display, x11ChildWindow, ownedGtkWidget, appSink, events);
        return Task.FromResult<MediaPlayerInstance>(instance);
    }
}

internal sealed class LinuxMediaPlayerInstance : MediaPlayerInstance
{
    const uint BusMask =
        LinuxMediaInteropMath.GstMessageEos
        | LinuxMediaInteropMath.GstMessageError
        | LinuxMediaInteropMath.GstMessageBuffering
        | LinuxMediaInteropMath.GstMessageDurationChanged
        | LinuxMediaInteropMath.GstMessageAsyncDone;

    readonly object _sync = new();
    readonly GstMediaApi _gst;
    readonly IMediaPlayerEvents _events;
    readonly IntPtr _playbin;
    readonly IntPtr _bus;
    readonly IntPtr _x11Display;
    readonly ulong _x11ChildWindow;
    readonly IntPtr _ownedGtkWidget;
    readonly IntPtr _appSink;
    readonly MediaBitmapFramePool? _framePool;
    readonly Timer _pollTimer;

    GpuSurface? _videoSurface;
    MediaDataSourceSession? _sourceSession;
    double _rate = 1.0;
    bool _looping;
    bool _isPlaying;
    bool _readyNotified;
    bool _needsPreroll;
    bool _disposed;
    TimeSpan _lastDuration;
    TimeSpan _lastPosition;
    MediaVideoSize _lastVideoSize;

    internal LinuxMediaPlayerInstance(
        GstMediaApi gst,
        IntPtr playbin,
        NativeViewHandle handle,
        IntPtr x11Display,
        ulong x11ChildWindow,
        IntPtr ownedGtkWidget,
        IntPtr appSink,
        IMediaPlayerEvents events)
    {
        _gst = gst;
        _playbin = playbin;
        _bus = gst.GetBus(playbin);
        _x11Display = x11Display;
        _x11ChildWindow = x11ChildWindow;
        _ownedGtkWidget = ownedGtkWidget;
        _appSink = appSink;
        _framePool = appSink != IntPtr.Zero ? new MediaBitmapFramePool(3) : null;
        _events = events;
        NativeHandle = handle;
        // 按需轮询：初始挂起，仅在 Open/Play 期间运行，空闲与暂停零 CPU 唤醒
        _pollTimer = new Timer(PollBusAndPosition, null, Timeout.Infinite, Timeout.Infinite);
    }

    public override void AttachVideoSurface(GpuSurface? surface, GpuInteropFeature? gpuInterop)
    {
        lock (_sync)
        {
            if (_disposed || _appSink == IntPtr.Zero) return;
            if (!ReferenceEquals(_videoSurface, surface))
                _framePool?.ReleasePresented();
            _videoSurface = surface;
            _needsPreroll = surface is not null;
        }
    }

    public override void OnFrameTick(TimeSpan timestamp)
    {
        if (_appSink == IntPtr.Zero || _framePool is null) return;
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            if (_disposed) return;
            var surface = _videoSurface;
            if (surface is null || surface.IsDisposed) return;

            Bitmap? frame = null;
            bool pulled = _gst.TryPullVideoFrame(_appSink, preroll: false, _framePool, out frame);
            if (!pulled && _needsPreroll)
                pulled = _gst.TryPullVideoFrame(_appSink, preroll: true, _framePool, out frame);

            if (pulled && frame is not null)
            {
                _needsPreroll = false;
                var sz = new MediaVideoSize(frame.Width, frame.Height);
                if (!sz.IsEmpty && sz != _lastVideoSize)
                {
                    _lastVideoSize = sz;
                    _events.OnVideoSizeChanged(sz);
                }
                _framePool.Present(surface, frame);
            }
        }
        catch { /* 渲染帧节拍保护 */ }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var fallback = _videoSurface?.AcquireLatestFrame()?.SoftwareFallback;
        if (fallback is { IsDisposed: false, Width: > 0, Height: > 0 })
        {
            var copy = new Bitmap(new PixelSize(fallback.Width, fallback.Height), fallback.Format);
            MediaBitmapFramePool.CopyOpaque32BitRows(fallback.Address, fallback.RowBytes, copy);
            GC.KeepAlive(fallback);
            return Task.FromResult<Bitmap?>(copy);
        }
        return Task.FromResult<Bitmap?>(null);
    }

    void SetPolling(bool active)
    {
        try
        {
            _pollTimer.Change(active ? 150 : Timeout.Infinite, active ? 150 : Timeout.Infinite);
        }
        catch (ObjectDisposedException) { }
    }

    public override NativeViewHandle NativeHandle { get; }

    public override void Open(MediaSource source)
    {
        MediaDataSourceSession? previousSession;
        lock (_sync)
        {
            if (_disposed) return;
            previousSession = _sourceSession;
            _sourceSession = null;
            _readyNotified = false;
            _needsPreroll = _appSink != IntPtr.Zero;
            _lastDuration = TimeSpan.Zero;
            _lastPosition = TimeSpan.Zero;
            _lastVideoSize = MediaVideoSize.Empty;
        }

        previousSession?.Dispose();

        MediaDataSourceSession? newSession;
        try
        {
            newSession = MediaDataSourceSession.Open(source);
        }
        catch (Exception ex)
        {
            _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
            return;
        }

        lock (_sync)
        {
            if (_disposed)
            {
                newSession.Dispose();
                return;
            }
            _sourceSession = newSession;
            _gst.SetState(_playbin, LinuxMediaInteropMath.GstStateReady);
            _gst.SetObjectStringProperty(_playbin, "uri", newSession.UriString);
            // 预滚到 PAUSED，等待 ASYNC_DONE 进入 Ready 状态
            _isPlaying = false;
            _gst.SetState(_playbin, LinuxMediaInteropMath.GstStatePaused);
            SetPolling(true);
        }
    }

    public override void Play()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _isPlaying = true;
            _gst.SetState(_playbin, LinuxMediaInteropMath.GstStatePlaying);
            SetPolling(true);
        }
        _events.OnStateChanged(MediaPlaybackState.Playing);
    }

    public override void Pause()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _isPlaying = false;
            _gst.SetState(_playbin, LinuxMediaInteropMath.GstStatePaused);
            if (_readyNotified) SetPolling(false);
        }
        _events.OnStateChanged(MediaPlaybackState.Paused);
    }

    public override void Stop()
    {
        TimeSpan dur;
        lock (_sync)
        {
            if (_disposed) return;
            _isPlaying = false;
            _gst.SetState(_playbin, LinuxMediaInteropMath.GstStateReady);
            _lastPosition = TimeSpan.Zero;
            dur = _lastDuration;
            SetPolling(false);
        }
        _events.OnPositionChanged(TimeSpan.Zero, dur);
        _events.OnStateChanged(MediaPlaybackState.Stopped);
    }

    public override void Seek(TimeSpan position)
    {
        lock (_sync)
        {
            if (_disposed) return;
            _lastPosition = position;
            _needsPreroll = _appSink != IntPtr.Zero;
            _gst.Seek(_playbin, _rate, LinuxMediaInteropMath.ToNanoseconds(position));
        }
    }

    public override void SetVolume(double volume)
    {
        lock (_sync) { if (!_disposed) _gst.SetObjectDoubleProperty(_playbin, "volume", volume); }
    }

    public override void SetMuted(bool muted)
    {
        lock (_sync) { if (!_disposed) _gst.SetObjectBooleanProperty(_playbin, "mute", muted); }
    }

    public override void SetPlaybackRate(double rate)
    {
        lock (_sync)
        {
            _rate = rate;
            if (_disposed || !_readyNotified) return;
            long posNs = _gst.QueryPosition(_playbin, out long cur) ? cur : LinuxMediaInteropMath.ToNanoseconds(_lastPosition);
            _gst.Seek(_playbin, _rate, posNs);
        }
    }

    public override void SetLooping(bool looping) { lock (_sync) _looping = looping; }

    void PollBusAndPosition(object? state)
    {
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            if (_disposed) return;
            while (_bus != IntPtr.Zero && _gst.TryPopBusMessage(_bus, BusMask, out uint msgType, out int pct))
            {
                if (msgType == LinuxMediaInteropMath.GstMessageAsyncDone)
                {
                    if (_appSink != IntPtr.Zero) _needsPreroll = true;
                    if (!_readyNotified)
                    {
                        _readyNotified = true;
                        RefreshDuration();
                        _events.OnStateChanged(MediaPlaybackState.Ready);
                        if (!_isPlaying) SetPolling(false);
                    }
                }
                else if (msgType == LinuxMediaInteropMath.GstMessageDurationChanged)
                {
                    RefreshDuration();
                }
                else if (msgType == LinuxMediaInteropMath.GstMessageBuffering)
                {
                    bool buffering = pct < 100;
                    _events.OnBufferingChanged(buffering, pct / 100.0);
                }
                else if (msgType == LinuxMediaInteropMath.GstMessageEos)
                {
                    if (_looping)
                    {
                        _gst.Seek(_playbin, _rate, 0);
                        _gst.SetState(_playbin, LinuxMediaInteropMath.GstStatePlaying);
                    }
                    else
                    {
                        _isPlaying = false;
                        SetPolling(false);
                        _events.OnCompleted();
                    }
                }
                else if (msgType == LinuxMediaInteropMath.GstMessageError)
                {
                    _isPlaying = false;
                    SetPolling(false);
                    _events.OnError(MediaErrorCode.DecodeError, "GStreamer pipeline reported a playback error.");
                }
            }

            if (_readyNotified && _gst.QueryPosition(_playbin, out long posNs))
            {
                if (_lastDuration == TimeSpan.Zero) RefreshDuration();
                var pos = LinuxMediaInteropMath.FromNanoseconds(posNs);
                if (pos != _lastPosition)
                {
                    _lastPosition = pos;
                    _events.OnPositionChanged(pos, _lastDuration);
                }
            }
        }
        catch { /* 后台轮询防御 */ }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    void RefreshDuration()
    {
        if (_gst.QueryDuration(_playbin, out long durNs))
        {
            var dur = LinuxMediaInteropMath.FromNanoseconds(durNs);
            if (dur > TimeSpan.Zero && dur != _lastDuration)
            {
                _lastDuration = dur;
                _events.OnDurationChanged(dur);
            }
        }
    }

    public override void Dispose()
    {
        _pollTimer.Dispose();
        MediaDataSourceSession? session;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            session = _sourceSession;
            _sourceSession = null;
            _videoSurface?.Clear();
            _videoSurface = null;
        }

        // 先关闭回环会话以解除 GStreamer souphttpsrc 等阻塞读取，再切换管线至 NULL
        session?.Dispose();

        lock (_sync)
        {
            _gst.SetState(_playbin, LinuxMediaInteropMath.GstStateNull);
            if (_appSink != IntPtr.Zero) _gst.UnrefObject(_appSink);
            if (_bus != IntPtr.Zero) _gst.UnrefObject(_bus);
            _gst.UnrefObject(_playbin);
            if (_ownedGtkWidget != IntPtr.Zero) _gst.UnrefObject(_ownedGtkWidget);
            _framePool?.Dispose();
            if (_x11Display != IntPtr.Zero && _x11ChildWindow != 0)
            {
                try
                {
                    X11ChildWindowNative.XDestroyWindow(_x11Display, _x11ChildWindow);
                    X11ChildWindowNative.XFlush(_x11Display);
                }
                catch { }
            }
        }
    }
}
