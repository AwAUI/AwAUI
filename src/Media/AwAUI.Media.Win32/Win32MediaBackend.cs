using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Media.Win32.Interop;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Media.Win32;

/// <summary>
/// Windows 音视频后端（design/32，D60）：
/// 纯 C# COM 裸 vtable 直连系统 Media Foundation（<c>mfplay.dll</c>），支持视频（嵌套子 <c>HWND</c>）与纯音频（无窗口）。
/// </summary>
public sealed class Win32MediaBackend : MediaBackend
{
    public override string Name => "Windows Media Foundation (MFPlay COM)";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.HardwareAcceleration
        | MediaCapabilities.CustomDataSource;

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

        if (!MediaFoundationNative.EnsureLoaded(out var error))
        {
            throw new MediaInitializationException(
                MediaErrorCode.LibraryLoadFailed,
                error ?? "Failed to load Windows Media Foundation (mfplay.dll).");
        }

        _ = MediaFoundationNative.CoInitializeEx(IntPtr.Zero, MediaFoundationNative.COINIT_APARTMENTTHREADED);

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
                int hr = MediaFoundationNative.CreateMediaItemFromURL(_player, newSession.UriString, sync: false, IntPtr.Zero, out _);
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
