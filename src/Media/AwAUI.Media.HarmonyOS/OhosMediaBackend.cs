using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.HarmonyOS;
using AwAUI.Media.HarmonyOS.Interop;
using AwAUI.Platform;
using Microsoft.Win32.SafeHandles;

namespace AwAUI.Media.HarmonyOS;

/// <summary>
/// HarmonyOS / OpenHarmony 音视频混合后端（design/32，D61）：
/// 结合 NDK API 11+ <c>libavplayer.so</c>（<c>OH_AVPlayer_*</c>）与 ArkTS <c>XComponent</c> 视频表面桥。
/// </summary>
public sealed class OhosMediaBackend : MediaBackend
{
    readonly OhosMediaHostBridge _hostBridge;
    readonly OhosAVPlayerApi _nativeApi;
    readonly ConcurrentDictionary<string, OhosMediaPlayerInstance> _instancesByTag = new(StringComparer.Ordinal);
    int _nextTagId;

    public OhosMediaBackend(OhosMediaHostBridge? hostBridge = null, OhosAVPlayerApi? nativeApi = null)
    {
        _hostBridge = hostBridge ?? new DefaultOhosMediaHostBridge();
        _nativeApi = nativeApi ?? new NativeOhosAVPlayerApi();
    }

    public override string Name => "HarmonyOS NDK AVPlayer (libavplayer + XComponent)";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.TrackSelection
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

        IntPtr avPlayer = _nativeApi.Create();
        if (avPlayer == IntPtr.Zero)
        {
            throw new MediaInitializationException(
                MediaErrorCode.LibraryLoadFailed,
                "OH_AVPlayer_Create returned null (ensure libavplayer.so is available on HarmonyOS API 11+).");
        }

        int id = Interlocked.Increment(ref _nextTagId);
        string mediaTag = kind == MediaKind.Video ? "awaui_media_v_" + id : "awaui_media_a_" + id;
        var instance = new OhosMediaPlayerInstance(this, kind, mediaTag, avPlayer, _hostBridge, _nativeApi, events);
        _instancesByTag[mediaTag] = instance;

        if (kind == MediaKind.Video)
        {
            _hostBridge.CreateVideoSurfaceSlot(mediaTag, VideoStretch.Uniform);
        }

        return Task.FromResult<MediaPlayerInstance>(instance);
    }

    /// <summary>由 ArkTS NAPI 回调：对应 <paramref name="mediaTag"/> 的 <c>XComponent</c> 表面已就绪，传入 <c>OHNativeWindow*</c>。</summary>
    public void NotifyVideoSurfaceReady(string mediaTag, IntPtr nativeWindow)
    {
        if (_instancesByTag.TryGetValue(mediaTag, out var inst))
            inst.AttachVideoSurface(nativeWindow);
    }

    /// <summary>由 NDK <c>OH_AVPlayerOnInfoCallback</c> 回调转发至对应托管实例。</summary>
    public void NotifyInfo(string mediaTag, int infoType, int extra)
    {
        if (_instancesByTag.TryGetValue(mediaTag, out var inst))
            inst.HandleOhosInfo(infoType, extra);
    }

    /// <summary>由 NDK <c>OH_AVPlayerOnErrorCallback</c> 回调转发至对应托管实例。</summary>
    public void NotifyError(string mediaTag, int errorCode, string message)
    {
        if (_instancesByTag.TryGetValue(mediaTag, out var inst))
            inst.HandleOhosError(errorCode, message);
    }

    internal void Unregister(string mediaTag) => _instancesByTag.TryRemove(mediaTag, out _);
}

internal sealed class OhosMediaPlayerInstance : MediaPlayerInstance
{
    readonly OhosMediaBackend _backend;
    readonly MediaKind _kind;
    readonly string _mediaTag;
    readonly IntPtr _player;
    readonly OhosMediaHostBridge _hostBridge;
    readonly OhosAVPlayerApi _nativeApi;
    readonly IMediaPlayerEvents _events;
    readonly object _sourceSync = new();

    IntPtr _nativeWindow;
    MediaDataSourceSession? _sourceSession;
    FileStream? _sourceFile;
    float _volume = 1.0f;
    bool _muted;
    double _rate = 1.0;
    bool _looping;
    bool _hasSource;
    bool _prepared;
    int _readyNotified;
    bool _disposed;
    TimeSpan _lastDuration;
    MediaVideoSize _lastVideoSize;
    int _lastPositionMs = -1;

    internal OhosMediaPlayerInstance(
        OhosMediaBackend backend,
        MediaKind kind,
        string mediaTag,
        IntPtr player,
        OhosMediaHostBridge hostBridge,
        OhosAVPlayerApi nativeApi,
        IMediaPlayerEvents events)
    {
        _backend = backend;
        _kind = kind;
        _mediaTag = mediaTag;
        _player = player;
        _hostBridge = hostBridge;
        _nativeApi = nativeApi;
        _events = events;
        NativeHandle = kind == MediaKind.Video
            ? new NativeViewHandle(IntPtr.Zero, mediaTag)
            : NativeViewHandle.Empty;
        _nativeApi.SetCallbacks(_player, HandleOhosInfo, HandleOhosError);
    }

    public override NativeViewHandle NativeHandle { get; }

    internal void AttachVideoSurface(IntPtr nativeWindow)
    {
        if (Volatile.Read(ref _disposed) || nativeWindow == IntPtr.Zero) return;
        _nativeWindow = nativeWindow;
        _nativeApi.SetVideoSurface(_player, nativeWindow);
        if (Volatile.Read(ref _hasSource) && !Volatile.Read(ref _prepared))
        {
            PrepareInternal();
        }
    }

    public override void Open(MediaSource source)
    {
        if (Volatile.Read(ref _disposed)) return;

        // 先停止回环 HTTP 宿主（如有），避免 Reset 阻塞在挂起的本地 HTTP 读取上
        DisposeLoopbackSourceSession();

        Volatile.Write(ref _prepared, false);
        Volatile.Write(ref _readyNotified, 0);
        Volatile.Write(ref _hasSource, false);
        _lastDuration = TimeSpan.Zero;
        _lastVideoSize = MediaVideoSize.Empty;
        _lastPositionMs = -1;

        _nativeApi.Reset(_player);

        // 在 OH_AVPlayer_Reset 完成后再释放旧的本地文件描述符与流落盘临时文件，
        // 避免底层播放器在复位前访问已关闭或被复用的 fd（Issue #327）。
        CleanupSourceResources();

        MediaDataSourceSession session;
        try
        {
            session = MediaDataSourceSession.Open(source);
        }
        catch (Exception ex)
        {
            _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
            return;
        }

        lock (_sourceSync)
        {
            if (_disposed)
            {
                session.Dispose();
                return;
            }
            _sourceSession = session;
        }

        string? localFilePath = ResolveLocalFilePath(source, session);
        if (localFilePath is not null)
        {
            if (!TrySetLocalFileSource(localFilePath))
                return;
        }
        else
        {
            int rc = _nativeApi.SetUrlSource(_player, session.UriString);
            if (rc != OhosMediaInteropMath.AV_ERR_OK)
            {
                CleanupSourceResources();
                _events.OnError(MediaErrorCode.InvalidSource, $"OH_AVPlayer_SetURLSource failed (err={rc}).");
                return;
            }
        }

        Volatile.Write(ref _hasSource, true);

        if (_kind == MediaKind.Video)
        {
            if (_nativeWindow != IntPtr.Zero)
            {
                _nativeApi.SetVideoSurface(_player, _nativeWindow);
                PrepareInternal();
            }
            // 视频模式若 XComponent 表面尚未就绪，等待 NotifyVideoSurfaceReady 后再 Prepare
            return;
        }

        // 纯音频直接 Prepare
        PrepareInternal();
    }

    static string? ResolveLocalFilePath(MediaSource source, MediaDataSourceSession session)
    {
        if (!string.IsNullOrEmpty(session.LocalFilePath))
            return session.LocalFilePath;
        if (source.Uri is { IsFile: true, IsUnc: false } fileUri)
            return !string.IsNullOrEmpty(source.FilePath) ? source.FilePath : fileUri.LocalPath;
        return null;
    }

    bool TrySetLocalFileSource(string localFilePath)
    {
        FileStream file;
        long length;
        try
        {
            file = new FileStream(
                localFilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            length = file.Length;
        }
        catch (Exception ex)
        {
            CleanupSourceResources();
            if (!_disposed)
                _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
            return false;
        }

        lock (_sourceSync)
        {
            if (_disposed)
            {
                file.Dispose();
                return false;
            }
            _sourceFile = file;
        }

        int rc;
        SafeFileHandle handle = file.SafeFileHandle;
        bool addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            long rawHandle = handle.DangerousGetHandle().ToInt64();
            if (rawHandle < 0 || rawHandle > int.MaxValue)
            {
                CleanupSourceResources();
                if (!_disposed)
                {
                    _events.OnError(
                        MediaErrorCode.InvalidSource,
                        $"Local media file descriptor is out of int32 range ({rawHandle}).");
                }
                return false;
            }
            rc = _nativeApi.SetFdSource(_player, (int)rawHandle, 0L, length);
        }
        catch (Exception ex)
        {
            CleanupSourceResources();
            if (!_disposed)
                _events.OnError(MediaErrorCode.InvalidSource, ex.Message, ex);
            return false;
        }
        finally
        {
            if (addedRef) handle.DangerousRelease();
        }

        if (rc != OhosMediaInteropMath.AV_ERR_OK)
        {
            CleanupSourceResources();
            if (!_disposed)
                _events.OnError(MediaErrorCode.InvalidSource, $"OH_AVPlayer_SetFDSource failed (err={rc}).");
            return false;
        }

        return true;
    }

    void PrepareInternal()
    {
        int rc = _nativeApi.Prepare(_player);
        if (rc != OhosMediaInteropMath.AV_ERR_OK)
        {
            Volatile.Write(ref _hasSource, false);
            _events.OnError(MediaErrorCode.DecodeError, $"OH_AVPlayer_Prepare failed (err={rc}).");
            return;
        }
        CompletePrepared();
    }

    void CompletePrepared()
    {
        Volatile.Write(ref _prepared, true);
        if (Interlocked.CompareExchange(ref _readyNotified, 1, 0) == 0)
        {
            ApplyVolume();
            _nativeApi.SetLooping(_player, _looping);
            if (Math.Abs(_rate - 1.0) > 0.001)
                _nativeApi.SetPlaybackSpeed(_player, OhosMediaInteropMath.ToOhosPlaybackSpeed(_rate));
            RefreshPreparedMetadata();
            _events.OnStateChanged(MediaPlaybackState.Ready);
        }
        else
        {
            RefreshPreparedMetadata();
        }
    }

    void RefreshPreparedMetadata()
    {
        if (_nativeApi.TryGetDuration(_player, out int durMs) && durMs > 0)
        {
            var dur = TimeSpan.FromMilliseconds(durMs);
            if (dur != _lastDuration)
            {
                _lastDuration = dur;
                _events.OnDurationChanged(dur);
            }
        }
        if (_kind == MediaKind.Video && _nativeApi.TryGetVideoSize(_player, out int w, out int h))
        {
            var size = new MediaVideoSize(w, h);
            if (size != _lastVideoSize)
            {
                _lastVideoSize = size;
                _events.OnVideoSizeChanged(size);
            }
        }
    }

    public override void Play()
    {
        if (Volatile.Read(ref _disposed) || !Volatile.Read(ref _prepared)) return;
        if (_nativeApi.Play(_player) == OhosMediaInteropMath.AV_ERR_OK)
            _events.OnStateChanged(MediaPlaybackState.Playing);
    }

    public override void Pause()
    {
        if (Volatile.Read(ref _disposed) || !Volatile.Read(ref _prepared)) return;
        if (_nativeApi.Pause(_player) == OhosMediaInteropMath.AV_ERR_OK)
            _events.OnStateChanged(MediaPlaybackState.Paused);
    }

    public override void Stop()
    {
        if (Volatile.Read(ref _disposed) || !Volatile.Read(ref _prepared)) return;
        if (_nativeApi.Stop(_player) == OhosMediaInteropMath.AV_ERR_OK)
        {
            _events.OnPositionChanged(TimeSpan.Zero, _lastDuration);
            _events.OnStateChanged(MediaPlaybackState.Stopped);
        }
    }

    public override void Seek(TimeSpan position)
    {
        if (Volatile.Read(ref _disposed) || !Volatile.Read(ref _prepared)) return;
        _nativeApi.Seek(_player, OhosMediaInteropMath.ToMilliseconds(position), OhosMediaInteropMath.AV_SEEK_CLOSEST);
    }

    public override void SetVolume(double volume)
    {
        _volume = (float)volume;
        ApplyVolume();
    }

    public override void SetMuted(bool muted)
    {
        _muted = muted;
        ApplyVolume();
    }

    public override void SetPlaybackRate(double rate)
    {
        _rate = rate;
        if (Volatile.Read(ref _disposed) || !Volatile.Read(ref _prepared)) return;
        _nativeApi.SetPlaybackSpeed(_player, OhosMediaInteropMath.ToOhosPlaybackSpeed(rate));
    }

    public override void SetLooping(bool looping)
    {
        _looping = looping;
        if (!Volatile.Read(ref _disposed)) _nativeApi.SetLooping(_player, looping);
    }

    public override void SetVideoStretch(VideoStretch stretch)
    {
        if (!Volatile.Read(ref _disposed) && _kind == MediaKind.Video)
            _hostBridge.UpdateVideoStretch(_mediaTag, stretch);
    }

    public override void SelectTrack(MediaTrack track)
    {
        if (Volatile.Read(ref _disposed) || !Volatile.Read(ref _prepared)) return;
        if (int.TryParse(track.Id, out int idx) && idx >= 0)
            _nativeApi.SelectTrack(_player, idx);
    }

    internal void HandleOhosInfo(int infoType, int extra)
    {
        if (Volatile.Read(ref _disposed)) return;
        switch (infoType)
        {
            case OhosMediaInteropMath.AV_INFO_TYPE_STATE_CHANGE:
                switch (extra)
                {
                    case OhosMediaInteropMath.AV_IDLE:
                    case OhosMediaInteropMath.AV_INITIALIZED:
                        // Reset / SetSource 的原生状态通知可能晚于 PrepareInternal 或经 UI 调度器晚于 Ready 到达，
                        // 不应将控制器状态倒退回 Idle / Opening（Issue #328）。
                        break;

                    case OhosMediaInteropMath.AV_PREPARED:
                        if (!Volatile.Read(ref _hasSource)) break;
                        CompletePrepared();
                        break;

                    case OhosMediaInteropMath.AV_ERROR:
                        _events.OnStateChanged(MediaPlaybackState.Error);
                        break;

                    case OhosMediaInteropMath.AV_RELEASED:
                        _events.OnStateChanged(MediaPlaybackState.Disposed);
                        break;

                    default:
                        if (!Volatile.Read(ref _prepared)) break;
                        _events.OnStateChanged(OhosMediaInteropMath.FromOhosState(extra));
                        break;
                }
                break;

            case OhosMediaInteropMath.AV_INFO_TYPE_POSITION_UPDATE:
                int posMs = Math.Max(0, extra);
                if (posMs != _lastPositionMs)
                {
                    _lastPositionMs = posMs;
                    _events.OnPositionChanged(TimeSpan.FromMilliseconds(posMs), _lastDuration);
                }
                break;

            case OhosMediaInteropMath.AV_INFO_TYPE_DURATION_UPDATE:
                if (extra > 0)
                {
                    _lastDuration = TimeSpan.FromMilliseconds(extra);
                    _events.OnDurationChanged(_lastDuration);
                }
                break;

            case OhosMediaInteropMath.AV_INFO_TYPE_RESOLUTION_CHANGE:
                if (_nativeApi.TryGetVideoSize(_player, out int w, out int h))
                {
                    var size = new MediaVideoSize(w, h);
                    if (size != _lastVideoSize)
                    {
                        _lastVideoSize = size;
                        _events.OnVideoSizeChanged(size);
                    }
                }
                break;

            case OhosMediaInteropMath.AV_INFO_TYPE_BUFFERING_UPDATE:
                _events.OnBufferingChanged(extra < 100, Math.Max(0, Math.Min(100, extra)) / 100.0);
                break;

            case OhosMediaInteropMath.AV_INFO_TYPE_EOS:
                if (!_looping) _events.OnCompleted();
                break;
        }
    }

    internal void HandleOhosError(int errorCode, string message)
    {
        if (!Volatile.Read(ref _disposed))
            _events.OnError(MediaErrorCode.DecodeError, $"OH_AVPlayer error ({errorCode}): {message}");
    }

    void ApplyVolume()
    {
        if (Volatile.Read(ref _disposed)) return;
        float v = _muted ? 0f : _volume;
        _nativeApi.SetVolume(_player, v, v);
    }

    void DisposeLoopbackSourceSession()
    {
        MediaDataSourceSession? loopback = null;
        lock (_sourceSync)
        {
            if (_sourceSession is { UsesLoopbackHost: true } session)
            {
                loopback = session;
                _sourceSession = null;
            }
        }
        loopback?.Dispose();
    }

    void CleanupSourceResources()
    {
        FileStream? file;
        MediaDataSourceSession? session;
        lock (_sourceSync)
        {
            file = _sourceFile;
            _sourceFile = null;
            session = _sourceSession;
            _sourceSession = null;
        }
        if (file is not null)
        {
            try { file.Dispose(); } catch { }
        }
        session?.Dispose();
    }

    public override void Dispose()
    {
        if (Volatile.Read(ref _disposed)) return;
        Volatile.Write(ref _disposed, true);
        _backend.Unregister(_mediaTag);
        _nativeApi.ClearCallbacks(_player);
        // 先终止回环数据源会话（如有），避免 Release 阻塞在挂起的本地 HTTP 读取上
        DisposeLoopbackSourceSession();
        try { _nativeApi.Release(_player); } catch { }
        // 在 OH_AVPlayer_Release 完成后再关闭本地文件描述符与临时文件会话（Issue #327）
        CleanupSourceResources();
        if (_kind == MediaKind.Video) _hostBridge.DestroyVideoSurfaceSlot(_mediaTag);
    }
}

/// <summary><see cref="OhosPlatform"/> 的音视频接入扩展方法（design/32 §4）。</summary>
public static class OhosMediaExtensions
{
    public static OhosMediaBackend UseMedia(
        this OhosPlatform platform,
        OhosMediaHostBridge? hostBridge = null,
        OhosAVPlayerApi? nativeApi = null)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        var backend = new OhosMediaBackend(hostBridge, nativeApi);
        MediaRegistry.RegisterDefault(backend);
        return backend;
    }
}
