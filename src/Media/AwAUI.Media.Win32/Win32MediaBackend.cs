using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Media.Win32.Interop;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Media.Win32;

/// <summary>
/// Windows 音视频后端（design/32，D60 / #339）：
/// <list type="bullet">
/// <item><see cref="MediaPresentationMode.NativeOverlay"/> 与纯音频：裸 COM vtable 直连系统 <c>IMFPMediaPlayer</c>（<c>mfplay.dll</c>）；</item>
/// <item><see cref="MediaPresentationMode.Composited"/> / <see cref="MediaPresentationMode.HeadlessOrSoftware"/>：裸 COM vtable 驱动
/// <c>IMFMediaEngine</c> Frame-Server 模式 + WIC 位图拉帧，经 <see cref="MediaBitmapFramePool"/> 送入 AwAUI 自绘合成管线（无需原生子 HWND，支持软件渲染与叠层 UI）。</item>
/// </list>
/// </summary>
public sealed class Win32MediaBackend : MediaBackend
{
    // MFPlay and MediaEngine accept wide paths but may treat escaped UTF-8 as literal filenames.
    internal static string GetSource(MediaDataSourceSession session) =>
        session.LocalFilePath ?? (session.Uri.IsFile ? session.Uri.LocalPath : session.UriString);

    public override string Name => "Windows Media Foundation (MFPlay / MediaEngine COM)";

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

        _ = MediaFoundationNative.CoInitializeEx(IntPtr.Zero, MediaFoundationNative.COINIT_APARTMENTTHREADED);

        bool composited = kind == MediaKind.Video
            && options.PresentationMode is MediaPresentationMode.Composited or MediaPresentationMode.HeadlessOrSoftware;

        if (composited)
        {
            if (!MediaEngineNative.EnsureLoaded(out var mfError))
            {
                throw new MediaInitializationException(
                    MediaErrorCode.LibraryLoadFailed,
                    mfError ?? "Failed to load Windows Media Foundation (mfplat.dll).");
            }
            var compositedInstance = new Win32CompositedMediaPlayerInstance(events);
            return Task.FromResult<MediaPlayerInstance>(compositedInstance);
        }

        if (!MediaFoundationNative.EnsureLoaded(out var error))
        {
            throw new MediaInitializationException(
                MediaErrorCode.LibraryLoadFailed,
                error ?? "Failed to load Windows Media Foundation (mfplay.dll).");
        }

        IntPtr videoHwnd = IntPtr.Zero;
        if (kind == MediaKind.Video)
        {
            IntPtr parentHwnd = hostWindow is Win32Window w32 ? w32.Handle : IntPtr.Zero;
            if (parentHwnd == IntPtr.Zero)
            {
                throw new MediaInitializationException(
                    MediaErrorCode.NativeHostUnsupported,
                    "Win32 video playback requires a Win32Window host.");
            }
            videoHwnd = MediaFoundationNative.CreateWindowExW(
                0,
                "STATIC",
                string.Empty,
                MediaFoundationNative.WS_CHILD | MediaFoundationNative.WS_VISIBLE | MediaFoundationNative.WS_CLIPSIBLINGS | MediaFoundationNative.WS_CLIPCHILDREN,
                0, 0, 1, 1,
                parentHwnd,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);
            if (videoHwnd == IntPtr.Zero)
            {
                throw new MediaInitializationException(
                    MediaErrorCode.InternalError,
                    "Failed to create Win32 child HWND for Media Foundation video rendering.");
            }
        }

        try
        {
            var instance = new Win32MediaPlayerInstance(kind, videoHwnd, events);
            return Task.FromResult<MediaPlayerInstance>(instance);
        }
        catch
        {
            if (videoHwnd != IntPtr.Zero) MediaFoundationNative.DestroyWindow(videoHwnd);
            throw;
        }
    }
}

internal sealed unsafe class Win32MediaPlayerInstance : MediaPlayerInstance
{
    readonly object _sync = new();
    readonly MediaKind _kind;
    readonly IMediaPlayerEvents _events;
    readonly MfpCallbackComObject _callback;
    readonly Timer _pollTimer;

    IntPtr _videoHwnd;
    IntPtr _player;
    MediaDataSourceSession? _sourceSession;
    bool _looping;
    bool _disposed;
    TimeSpan _lastDuration;
    long _lastPositionHns = -1;

    internal Win32MediaPlayerInstance(MediaKind kind, IntPtr videoHwnd, IMediaPlayerEvents events)
    {
        _kind = kind;
        _videoHwnd = videoHwnd;
        _events = events;
        _callback = new MfpCallbackComObject(HandleMfpEvent);

        int hr = MediaFoundationNative.CreateMediaPlayer(
            url: null,
            startPlayback: false,
            creationOptions: 0,
            callbackComPtr: _callback.ComPointer,
            hwnd: videoHwnd,
            out _player);
        if (hr < 0 || _player == IntPtr.Zero)
        {
            _callback.Dispose();
            throw new MediaInitializationException(
                MediaErrorCode.InternalError,
                $"MFPCreateMediaPlayer failed with HRESULT 0x{hr:X8}.");
        }

        NativeHandle = videoHwnd != IntPtr.Zero
            ? new NativeViewHandle(videoHwnd, "win32_mf_video")
            : NativeViewHandle.Empty;

        // 按需轮询：初始挂起，仅在 Playing 状态唤醒，空闲/暂停零 CPU 占用
        _pollTimer = new Timer(PollPosition, null, Timeout.Infinite, Timeout.Infinite);
    }

    void SetPolling(bool active)
    {
        try
        {
            _pollTimer.Change(active ? 200 : Timeout.Infinite, active ? 200 : Timeout.Infinite);
        }
        catch (ObjectDisposedException) { }
    }

    public override NativeViewHandle NativeHandle { get; }

    public override void Open(MediaSource source)
    {
        MediaDataSourceSession? previousSession;
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            SetPolling(false);
            previousSession = _sourceSession;
            _sourceSession = null;
            _lastDuration = TimeSpan.Zero;
            _lastPositionHns = -1;
        }

        // 先释放旧会话以立即取消旧的渐进读取并关闭回环套接字，避免原生管线切换时阻塞
        previousSession?.Dispose();

        MediaDataSourceSession? newSession = null;
        try
        {
            newSession = MediaDataSourceSession.Open(source);
            lock (_sync)
            {
                if (_disposed || _player == IntPtr.Zero)
                {
                    newSession.Dispose();
                    return;
                }
                _sourceSession = newSession;
                int hr = MediaFoundationNative.CreateMediaItemFromURL(_player, Win32MediaBackend.GetSource(newSession), sync: false, IntPtr.Zero, out _);
                if (hr < 0)
                {
                    _sourceSession = null;
                    newSession.Dispose();
                    _events.OnError(MediaErrorCode.InvalidSource, $"CreateMediaItemFromURL failed (0x{hr:X8}).");
                }
            }
        }
        catch (Exception ex)
        {
            newSession?.Dispose();
            _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
        }
    }

    public override void Play()
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            MediaFoundationNative.Play(_player);
            if (_kind == MediaKind.Video) MediaFoundationNative.UpdateVideo(_player);
        }
    }

    public override void Pause()
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            MediaFoundationNative.Pause(_player);
        }
    }

    public override void Stop()
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            MediaFoundationNative.Stop(_player);
        }
    }

    public override void Seek(TimeSpan position)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            MediaFoundationNative.SetPosition(_player, Win32MediaInteropMath.ToHns(position));
        }
    }

    public override void SetVolume(double volume)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            MediaFoundationNative.SetVolume(_player, (float)volume);
        }
    }

    public override void SetMuted(bool muted)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            MediaFoundationNative.SetMute(_player, muted);
        }
    }

    public override void SetPlaybackRate(double rate)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            MediaFoundationNative.SetRate(_player, (float)rate);
        }
    }

    public override void SetLooping(bool looping) { lock (_sync) _looping = looping; }

    public override void SetVideoStretch(VideoStretch stretch)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero || _kind != MediaKind.Video) return;
            MediaFoundationNative.SetAspectRatioMode(_player, Win32MediaInteropMath.ToAspectRatioMode(stretch));
            MediaFoundationNative.UpdateVideo(_player);
        }
    }

    void HandleMfpEvent(IntPtr headerPtr)
    {
        if (_disposed || headerPtr == IntPtr.Zero) return;
        var header = *(MfpEventHeader*)headerPtr;
        if (header.HrEvent < 0)
        {
            _events.OnError(MediaErrorCode.DecodeError, $"Media Foundation event error (0x{header.HrEvent:X8}).");
            return;
        }

        switch (header.EventType)
        {
            case Win32MediaInteropMath.MFP_EVENT_TYPE_MEDIAITEM_CREATED:
                var created = *(MfpMediaItemCreatedEvent*)headerPtr;
                if (_player == IntPtr.Zero) return;
                if (created.MediaItem == IntPtr.Zero)
                {
                    _events.OnError(MediaErrorCode.InvalidSource, "Media Foundation returned no media item.");
                    return;
                }
                int hr = MediaFoundationNative.SetMediaItem(_player, created.MediaItem);
                if (hr < 0)
                    _events.OnError(MediaErrorCode.DecodeError, $"SetMediaItem failed (0x{hr:X8}).");
                break;

            case Win32MediaInteropMath.MFP_EVENT_TYPE_MEDIAITEM_SET:
                if (_player != IntPtr.Zero)
                {
                    if (MediaFoundationNative.TryGetDuration(_player, out long dur))
                    {
                        _lastDuration = Win32MediaInteropMath.FromHns(dur);
                        _events.OnDurationChanged(_lastDuration);
                    }
                    if (_kind == MediaKind.Video)
                    {
                        if (MediaFoundationNative.TryGetNativeVideoSize(_player, out int w, out int h))
                            _events.OnVideoSizeChanged(new MediaVideoSize(w, h));
                        MediaFoundationNative.UpdateVideo(_player);
                    }
                }
                _events.OnStateChanged(MediaPlaybackState.Ready);
                break;

            case Win32MediaInteropMath.MFP_EVENT_TYPE_PLAY:
                SetPolling(true);
                _events.OnStateChanged(MediaPlaybackState.Playing);
                break;

            case Win32MediaInteropMath.MFP_EVENT_TYPE_PAUSE:
                SetPolling(false);
                _events.OnStateChanged(MediaPlaybackState.Paused);
                break;

            case Win32MediaInteropMath.MFP_EVENT_TYPE_STOP:
                SetPolling(false);
                _lastPositionHns = 0;
                _events.OnStateChanged(MediaPlaybackState.Stopped);
                break;

            case Win32MediaInteropMath.MFP_EVENT_TYPE_PLAYBACK_ENDED:
                if (_looping && _player != IntPtr.Zero)
                {
                    MediaFoundationNative.SetPosition(_player, 0);
                    MediaFoundationNative.Play(_player);
                }
                else
                {
                    SetPolling(false);
                    _events.OnCompleted();
                }
                break;

            case Win32MediaInteropMath.MFP_EVENT_TYPE_ERROR:
                SetPolling(false);
                _events.OnError(MediaErrorCode.DecodeError, $"Media Foundation playback error (0x{header.HrEvent:X8}).");
                break;
        }
    }

    void PollPosition(object? state)
    {
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            if (_disposed || _player == IntPtr.Zero) return;
            if (MediaFoundationNative.TryGetPosition(_player, out long posHns) && posHns != _lastPositionHns)
            {
                _lastPositionHns = posHns;
                if (_lastDuration == TimeSpan.Zero && MediaFoundationNative.TryGetDuration(_player, out long durHns))
                    _lastDuration = Win32MediaInteropMath.FromHns(durHns);
                _events.OnPositionChanged(Win32MediaInteropMath.FromHns(posHns), _lastDuration);
            }
        }
        catch { /* 后台轮询防御 */ }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    public override void Dispose()
    {
        _pollTimer.Dispose();
        IntPtr player;
        IntPtr hwnd;
        MediaDataSourceSession? session;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            player = _player;
            _player = IntPtr.Zero;
            hwnd = _videoHwnd;
            _videoHwnd = IntPtr.Zero;
            session = _sourceSession;
            _sourceSession = null;
        }
        // 优先终止回环数据源会话，确保 Media Foundation 网络读取线程立刻解除阻塞
        session?.Dispose();
        if (player != IntPtr.Zero)
        {
            try { MediaFoundationNative.Shutdown(player); } catch { }
            MediaFoundationNative.Release(player);
        }
        _callback.Dispose();
        if (hwnd != IntPtr.Zero) MediaFoundationNative.DestroyWindow(hwnd);
    }
}

/// <summary>
/// Windows 自绘合成视频播放器（#339）：
/// 使用 <c>IMFMediaEngine</c> Frame-Server 模式将解码视频帧传输至复用的 WIC 32bppBGRA 位图，
/// 再经 <see cref="MediaBitmapFramePool"/> 送入 <see cref="GpuSurface"/> 参与 AwAUI 合成管线（支持 GPU 与软件渲染）。
/// </summary>
internal sealed unsafe class Win32CompositedMediaPlayerInstance : MediaPlayerInstance
{
    readonly object _sync = new();
    readonly IMediaPlayerEvents _events;
    readonly MediaEngineNotifyComObject _notify;
    readonly MediaBitmapFramePool _framePool = new(3);
    readonly Timer _pollTimer;

    IntPtr _engine;
    IntPtr _wicFactory;
    IntPtr _wicBitmap;
    int _wicWidth;
    int _wicHeight;

    GpuSurface? _videoSurface;
    MediaDataSourceSession? _sourceSession;
    bool _forceTransferNextFrame;
    bool _disposed;
    TimeSpan _lastDuration;
    TimeSpan _lastPosition = TimeSpan.MinValue;
    MediaVideoSize _lastVideoSize;

    internal Win32CompositedMediaPlayerInstance(IMediaPlayerEvents events)
    {
        _events = events;
        _notify = new MediaEngineNotifyComObject(HandleMediaEngineEvent);

        IntPtr attributes = IntPtr.Zero;
        IntPtr factory = IntPtr.Zero;
        try
        {
            int hr = MediaEngineNative.CreateAttributes(2, out attributes);
            if (hr < 0 || attributes == IntPtr.Zero)
                throw new MediaInitializationException(MediaErrorCode.InternalError, $"MFCreateAttributes failed (0x{hr:X8}).");

            hr = MediaEngineNative.AttributesSetUnknown(attributes, Win32MediaEngineConstants.MF_MEDIA_ENGINE_CALLBACK, _notify.ComPointer);
            if (hr < 0)
                throw new MediaInitializationException(MediaErrorCode.InternalError, $"SetUnknown(MF_MEDIA_ENGINE_CALLBACK) failed (0x{hr:X8}).");

            hr = MediaEngineNative.AttributesSetUInt32(
                attributes,
                Win32MediaEngineConstants.MF_MEDIA_ENGINE_VIDEO_OUTPUT_FORMAT,
                Win32MediaEngineConstants.DXGI_FORMAT_B8G8R8A8_UNORM);
            if (hr < 0)
                throw new MediaInitializationException(MediaErrorCode.InternalError, $"SetUINT32(VIDEO_OUTPUT_FORMAT) failed (0x{hr:X8}).");

            hr = MediaEngineNative.CoCreateFactory(out factory);
            if (hr < 0 || factory == IntPtr.Zero)
                throw new MediaInitializationException(MediaErrorCode.LibraryLoadFailed, $"CoCreateInstance(CLSID_MFMediaEngineClassFactory) failed (0x{hr:X8}).");

            hr = MediaEngineNative.FactoryCreateInstance(factory, 0, attributes, out _engine);
            if (hr < 0 || _engine == IntPtr.Zero)
                throw new MediaInitializationException(MediaErrorCode.InternalError, $"IMFMediaEngineClassFactory::CreateInstance failed (0x{hr:X8}).");

            hr = MediaEngineNative.CoCreateWicFactory(out _wicFactory);
            if (hr < 0 || _wicFactory == IntPtr.Zero)
                throw new MediaInitializationException(MediaErrorCode.LibraryLoadFailed, $"CoCreateInstance(CLSID_WICImagingFactory) failed (0x{hr:X8}).");
        }
        catch
        {
            if (_wicFactory != IntPtr.Zero) { MediaFoundationNative.Release(_wicFactory); _wicFactory = IntPtr.Zero; }
            if (_engine != IntPtr.Zero)
            {
                try { MediaEngineNative.Shutdown(_engine); } catch { }
                MediaFoundationNative.Release(_engine);
                _engine = IntPtr.Zero;
            }
            _notify.Dispose();
            _framePool.Dispose();
            throw;
        }
        finally
        {
            if (factory != IntPtr.Zero) MediaFoundationNative.Release(factory);
            if (attributes != IntPtr.Zero) MediaFoundationNative.Release(attributes);
        }

        _pollTimer = new Timer(PollPosition, null, Timeout.Infinite, Timeout.Infinite);
    }

    public override NativeViewHandle NativeHandle => NativeViewHandle.Empty;

    void SetPolling(bool active)
    {
        try
        {
            _pollTimer.Change(active ? 200 : Timeout.Infinite, active ? 200 : Timeout.Infinite);
        }
        catch (ObjectDisposedException) { }
    }

    public override void AttachVideoSurface(GpuSurface? surface, GpuInteropFeature? gpuInterop)
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (!ReferenceEquals(_videoSurface, surface))
                _framePool.ReleasePresented();
            _videoSurface = surface;
            _forceTransferNextFrame = surface is not null;
        }
    }

    public override void OnFrameTick(TimeSpan timestamp)
    {
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            if (_disposed || _engine == IntPtr.Zero || _wicFactory == IntPtr.Zero) return;
            var surface = _videoSurface;
            if (surface is null || surface.IsDisposed) return;

            bool hasNewFrame = MediaEngineNative.OnVideoStreamTick(_engine, out _);
            if (!hasNewFrame && !_forceTransferNextFrame) return;

            if (!MediaEngineNative.TryGetNativeVideoSize(_engine, out int w, out int h)) return;
            var sz = new MediaVideoSize(w, h);
            if (sz != _lastVideoSize)
            {
                _lastVideoSize = sz;
                _events.OnVideoSizeChanged(sz);
            }

            if (!EnsureWicBitmapLocked(w, h)) return;

            int hr = MediaEngineNative.TransferVideoFrame(_engine, _wicBitmap, w, h);
            if (hr < 0) return;
            _forceTransferNextFrame = false;

            if (MediaEngineNative.WicBitmapLockRead(_wicBitmap, w, h, out IntPtr wicLock) < 0 || wicLock == IntPtr.Zero)
                return;
            Bitmap? bmp = null;
            try
            {
                if (MediaEngineNative.WicLockGetPixels(wicLock, out IntPtr dataPtr, out int stride))
                {
                    bmp = _framePool.Rent(w, h, PixelFormat.Bgra8888);
                    MediaBitmapFramePool.CopyOpaque32BitRows(dataPtr, stride, bmp);
                }
            }
            finally
            {
                MediaFoundationNative.Release(wicLock);
            }

            if (bmp is not null)
                _framePool.Present(surface, bmp);
        }
        catch { /* 渲染帧节拍保护 */ }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    bool EnsureWicBitmapLocked(int width, int height)
    {
        if (_wicBitmap != IntPtr.Zero && _wicWidth == width && _wicHeight == height) return true;
        if (_wicBitmap != IntPtr.Zero)
        {
            MediaFoundationNative.Release(_wicBitmap);
            _wicBitmap = IntPtr.Zero;
            _wicWidth = 0;
            _wicHeight = 0;
        }
        if (MediaEngineNative.WicCreateBitmap(_wicFactory, width, height, out IntPtr bmp) < 0 || bmp == IntPtr.Zero)
            return false;
        _wicBitmap = bmp;
        _wicWidth = width;
        _wicHeight = height;
        return true;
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

    public override void Open(MediaSource source)
    {
        MediaDataSourceSession? previousSession;
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            SetPolling(false);
            previousSession = _sourceSession;
            _sourceSession = null;
            _lastDuration = TimeSpan.Zero;
            _lastPosition = TimeSpan.MinValue;
            _lastVideoSize = MediaVideoSize.Empty;
            _forceTransferNextFrame = true;
        }

        previousSession?.Dispose();

        MediaDataSourceSession? newSession = null;
        try
        {
            newSession = MediaDataSourceSession.Open(source);
            lock (_sync)
            {
                if (_disposed || _engine == IntPtr.Zero)
                {
                    newSession.Dispose();
                    return;
                }
                _sourceSession = newSession;
                int hr = MediaEngineNative.SetSource(_engine, Win32MediaBackend.GetSource(newSession));
                if (hr >= 0) hr = MediaEngineNative.Load(_engine);
                if (hr < 0)
                {
                    _sourceSession = null;
                    newSession.Dispose();
                    _events.OnError(MediaErrorCode.InvalidSource, $"IMFMediaEngine::SetSource/Load failed (0x{hr:X8}).");
                }
            }
        }
        catch (Exception ex)
        {
            newSession?.Dispose();
            _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
        }
    }

    public override void Play()
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            MediaEngineNative.Play(_engine);
            SetPolling(true);
        }
    }

    public override void Pause()
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            MediaEngineNative.Pause(_engine);
            SetPolling(false);
        }
    }

    public override void Stop()
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            MediaEngineNative.Pause(_engine);
            MediaEngineNative.SetCurrentTime(_engine, 0.0);
            _lastPosition = TimeSpan.Zero;
            _forceTransferNextFrame = true;
            SetPolling(false);
        }
        _events.OnStateChanged(MediaPlaybackState.Stopped);
    }

    public override void Seek(TimeSpan position)
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            double sec = position <= TimeSpan.Zero ? 0.0 : position.TotalSeconds;
            MediaEngineNative.SetCurrentTime(_engine, sec);
            _forceTransferNextFrame = true;
        }
    }

    public override void SetVolume(double volume)
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            MediaEngineNative.SetVolume(_engine, Math.Clamp(volume, 0.0, 1.0));
        }
    }

    public override void SetMuted(bool muted)
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            MediaEngineNative.SetMuted(_engine, muted);
        }
    }

    public override void SetPlaybackRate(double rate)
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            MediaEngineNative.SetPlaybackRate(_engine, rate);
        }
    }

    public override void SetLooping(bool looping)
    {
        lock (_sync)
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            MediaEngineNative.SetLoop(_engine, looping);
        }
    }

    void HandleMediaEngineEvent(uint eventCode, nuint param1, uint param2)
    {
        if (_disposed || _engine == IntPtr.Zero) return;

        switch (eventCode)
        {
            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_LOADEDMETADATA:
            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_DURATIONCHANGE:
                RefreshDurationAndVideoSize();
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_LOADEDDATA:
            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_FIRSTFRAMEREADY:
            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_CANPLAY:
                RefreshDurationAndVideoSize();
                _forceTransferNextFrame = true;
                _events.OnStateChanged(MediaPlaybackState.Ready);
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_PLAY:
            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_PLAYING:
                SetPolling(true);
                _events.OnStateChanged(MediaPlaybackState.Playing);
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_PAUSE:
                SetPolling(false);
                _events.OnStateChanged(MediaPlaybackState.Paused);
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_SEEKED:
                _forceTransferNextFrame = true;
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_WAITING:
            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_BUFFERINGSTARTED:
                _events.OnBufferingChanged(true, 0.0);
                _events.OnStateChanged(MediaPlaybackState.Buffering);
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_BUFFERINGENDED:
                _events.OnBufferingChanged(false, 1.0);
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_ENDED:
                SetPolling(false);
                _events.OnCompleted();
                break;

            case Win32MediaEngineConstants.MF_MEDIA_ENGINE_EVENT_ERROR:
                SetPolling(false);
                _events.OnError(MediaErrorCode.DecodeError, $"IMFMediaEngine playback error (code={param1}, hr=0x{param2:X8}).");
                break;
        }
    }

    void RefreshDurationAndVideoSize()
    {
        if (_disposed || _engine == IntPtr.Zero) return;
        double durSec = MediaEngineNative.GetDuration(_engine);
        if (durSec > 0.0 && !double.IsNaN(durSec) && !double.IsInfinity(durSec))
        {
            var dur = TimeSpan.FromSeconds(durSec);
            if (dur != _lastDuration)
            {
                _lastDuration = dur;
                _events.OnDurationChanged(dur);
            }
        }
        if (MediaEngineNative.TryGetNativeVideoSize(_engine, out int w, out int h))
        {
            var sz = new MediaVideoSize(w, h);
            if (sz != _lastVideoSize)
            {
                _lastVideoSize = sz;
                _events.OnVideoSizeChanged(sz);
            }
        }
    }

    void PollPosition(object? state)
    {
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            if (_disposed || _engine == IntPtr.Zero) return;
            double sec = MediaEngineNative.GetCurrentTime(_engine);
            if (sec >= 0.0 && !double.IsNaN(sec) && !double.IsInfinity(sec))
            {
                var pos = TimeSpan.FromSeconds(sec);
                if (pos != _lastPosition)
                {
                    _lastPosition = pos;
                    if (_lastDuration == TimeSpan.Zero) RefreshDurationAndVideoSize();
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

    public override void Dispose()
    {
        _pollTimer.Dispose();
        IntPtr engine;
        IntPtr wicBitmap;
        IntPtr wicFactory;
        MediaDataSourceSession? session;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            engine = _engine;
            _engine = IntPtr.Zero;
            wicBitmap = _wicBitmap;
            _wicBitmap = IntPtr.Zero;
            wicFactory = _wicFactory;
            _wicFactory = IntPtr.Zero;
            session = _sourceSession;
            _sourceSession = null;
            _videoSurface?.Clear();
            _videoSurface = null;
        }

        session?.Dispose();
        if (engine != IntPtr.Zero)
        {
            try { MediaEngineNative.Shutdown(engine); } catch { }
            MediaFoundationNative.Release(engine);
        }
        if (wicBitmap != IntPtr.Zero) MediaFoundationNative.Release(wicBitmap);
        if (wicFactory != IntPtr.Zero) MediaFoundationNative.Release(wicFactory);
        _notify.Dispose();
        _framePool.Dispose();
    }
}
