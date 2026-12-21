using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Media.MacOS.Interop;
using AwAUI.Platform;
using static AwAUI.Media.MacOS.Interop.AVFoundationObjC;

namespace AwAUI.Media.MacOS;

/// <summary>
/// macOS 音视频后端（design/32，D60）：
/// 使用裸 <c>objc_msgSend</c> 驱动系统 <c>AVFoundation.framework</c>（<c>AVPlayer</c> + <c>AVPlayerLayer</c>），
/// 视频通过层托管 <c>NSView</c> 挂入 <c>MacNativeViewHostManager</c>，纯音频零视图开销。
/// </summary>
public sealed class MacMediaBackend : MediaBackend
{
    public override string Name => "macOS AVFoundation (AVPlayer)";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.CustomHttpHeaders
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

        if (!EnsureFrameworksLoaded())
        {
            throw new MediaInitializationException(
                MediaErrorCode.LibraryLoadFailed,
                "Failed to load macOS AVFoundation.framework / CoreMedia.framework.");
        }

        var instance = new MacMediaPlayerInstance(kind, events);
        return Task.FromResult<MediaPlayerInstance>(instance);
    }
}

internal sealed class MacMediaPlayerInstance : MediaPlayerInstance
{
    const long AVPlayerItemStatusUnknown = 0;
    const long AVPlayerItemStatusReadyToPlay = 1;
    const long AVPlayerItemStatusFailed = 2;

    const long AVPlayerTimeControlPaused = 0;
    const long AVPlayerTimeControlWaiting = 1;
    const long AVPlayerTimeControlPlaying = 2;

    readonly object _sync = new();
    readonly MediaKind _kind;
    readonly IMediaPlayerEvents _events;
    readonly Timer _pollTimer;

    // 预缓存高频 Objective-C 选择子指针，热路径零字典查找
    readonly IntPtr _selStatus;
    readonly IntPtr _selDuration;
    readonly IntPtr _selPresentationSize;
    readonly IntPtr _selCurrentTime;
    readonly IntPtr _selTimeControlStatus;
    readonly IntPtr _selPlay;
    readonly IntPtr _selPause;
    readonly IntPtr _selSeekToTime;
    readonly IntPtr _selSetRate;
    readonly IntPtr _selSetVolume;
    readonly IntPtr _selSetMuted;

    IntPtr _player;
    IntPtr _currentItem;
    IntPtr _videoView;
    IntPtr _playerLayer;

    MediaDataSourceSession? _sourceSession;
    float _rate = 1.0f;
    bool _looping;
    bool _isPlayingRequested;
    bool _readyNotified;
    bool _completedNotified;
    bool _failedNotified;
    bool _disposed;
    TimeSpan _lastDuration;
    TimeSpan _lastPosition = TimeSpan.MinValue;
    MediaVideoSize _lastVideoSize;
    MediaPlaybackState _lastReportedState = MediaPlaybackState.Idle;

    internal MacMediaPlayerInstance(MediaKind kind, IMediaPlayerEvents events)
    {
        _kind = kind;
        _events = events;

        _selStatus = Sel("status");
        _selDuration = Sel("duration");
        _selPresentationSize = Sel("presentationSize");
        _selCurrentTime = Sel("currentTime");
        _selTimeControlStatus = Sel("timeControlStatus");
        _selPlay = Sel("play");
        _selPause = Sel("pause");
        _selSeekToTime = Sel("seekToTime:");
        _selSetRate = Sel("setRate:");
        _selSetVolume = Sel("setVolume:");
        _selSetMuted = Sel("setMuted:");

        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            _player = Send(Send(Class("AVPlayer"), Sel("alloc")), Sel("init"));
            if (_player == IntPtr.Zero)
                throw new MediaInitializationException(MediaErrorCode.InternalError, "Failed to instantiate AVPlayer.");

            if (kind == MediaKind.Video)
            {
                _videoView = Send(Send(Class("NSView"), Sel("alloc")), Sel("initWithFrame:"), new CGRect(0, 0, 1, 1));
                _playerLayer = Send(Class("AVPlayerLayer"), Sel("playerLayerWithPlayer:"), _player);
                Retain(_playerLayer);
                SendVoid(_videoView, Sel("setLayer:"), _playerLayer);
                SendVoidBool(_videoView, Sel("setWantsLayer:"), 1);
                NativeHandle = new NativeViewHandle(_videoView, "macos_avplayer_video");
            }
            else
            {
                NativeHandle = NativeViewHandle.Empty;
            }
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }

        // 按需轮询：初始挂起，仅在加载中或播放中开启，暂停/空闲零唤醒
        _pollTimer = new Timer(PollPlaybackState, null, Timeout.Infinite, Timeout.Infinite);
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
            if (_disposed || _player == IntPtr.Zero) return;
            previousSession = _sourceSession;
            _sourceSession = null;
            _readyNotified = false;
            _completedNotified = false;
            _failedNotified = false;
            _isPlayingRequested = false;
            _lastDuration = TimeSpan.Zero;
            _lastPosition = TimeSpan.MinValue;
            _lastVideoSize = MediaVideoSize.Empty;
            _lastReportedState = MediaPlaybackState.Idle;
        }

        previousSession?.Dispose();

        MediaDataSourceSession? newSession = null;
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
            if (_disposed || _player == IntPtr.Zero)
            {
                newSession.Dispose();
                return;
            }
            _sourceSession = newSession;

            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                IntPtr nsUrl = newSession.LocalFilePath is not null
                    ? ToNSURL(newSession.LocalFilePath, isFilePath: true)
                    : ToNSURL(newSession.UriString, isFilePath: false);

                if (nsUrl == IntPtr.Zero)
                {
                    _sourceSession = null;
                    newSession.Dispose();
                    _events.OnError(MediaErrorCode.InvalidSource, $"Invalid URL for AVPlayer: {source}");
                    return;
                }

                IntPtr asset;
                if (source.Headers.Count > 0)
                {
                    IntPtr headersDict = Send(Class("NSMutableDictionary"), Sel("dictionary"));
                    foreach (var kv in source.Headers)
                    {
                        Send(headersDict, Sel("setObject:forKey:"), ToNSString(kv.Value), ToNSString(kv.Key));
                    }
                    IntPtr opts = Send(Class("NSDictionary"), Sel("dictionaryWithObject:forKey:"), headersDict, ToNSString("AVURLAssetHTTPHeaderFieldsKey"));
                    asset = Send(Class("AVURLAsset"), Sel("URLAssetWithURL:options:"), nsUrl, opts);
                }
                else
                {
                    asset = Send(Class("AVURLAsset"), Sel("URLAssetWithURL:options:"), nsUrl, IntPtr.Zero);
                }

                IntPtr item = Send(Class("AVPlayerItem"), Sel("playerItemWithAsset:"), asset);
                if (item == IntPtr.Zero)
                {
                    _sourceSession = null;
                    newSession.Dispose();
                    _events.OnError(MediaErrorCode.InvalidSource, "Failed to create AVPlayerItem.");
                    return;
                }

                Retain(item);
                if (_currentItem != IntPtr.Zero) Release(_currentItem);
                _currentItem = item;
                SendVoid(_player, Sel("replaceCurrentItemWithPlayerItem:"), item);
                SetPolling(true);
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
    }

    public override void Play()
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            _isPlayingRequested = true;
            _completedNotified = false;
            SendVoid(_player, _selPlay);
            if (Math.Abs(_rate - 1.0f) > 0.001f)
                SendVoidFloat(_player, _selSetRate, _rate);
            SetPolling(true);
        }
    }

    public override void Pause()
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            _isPlayingRequested = false;
            SendVoid(_player, _selPause);
            if (_readyNotified) SetPolling(false);
        }
        ReportState(MediaPlaybackState.Paused);
    }

    public override void Stop()
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            _isPlayingRequested = false;
            SendVoid(_player, _selPause);
            SendVoidCMTime(_player, _selSeekToTime, CMTime.Zero);
            _lastPosition = TimeSpan.Zero;
            SetPolling(false);
        }
        ReportState(MediaPlaybackState.Stopped);
    }

    public override void Seek(TimeSpan position)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            _completedNotified = false;
            SendVoidCMTime(_player, _selSeekToTime, MacMediaInteropMath.FromTimeSpan(position));
        }
    }

    public override void SetVolume(double volume)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            SendVoidFloat(_player, _selSetVolume, (float)volume);
        }
    }

    public override void SetMuted(bool muted)
    {
        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero) return;
            SendVoidBool(_player, _selSetMuted, muted ? (byte)1 : (byte)0);
        }
    }

    public override void SetPlaybackRate(double rate)
    {
        lock (_sync)
        {
            _rate = (float)rate;
            if (_disposed || _player == IntPtr.Zero || !_isPlayingRequested) return;
            SendVoidFloat(_player, _selSetRate, _rate);
        }
    }

    public override void SetLooping(bool looping) { lock (_sync) _looping = looping; }

    public override void SetVideoStretch(VideoStretch stretch)
    {
        lock (_sync)
        {
            if (_disposed || _playerLayer == IntPtr.Zero) return;
            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                SendVoid(_playerLayer, Sel("setVideoGravity:"), ToNSString(MacMediaInteropMath.ToVideoGravity(stretch)));
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
    }

    void PollPlaybackState(object? state)
    {
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            if (_disposed || _player == IntPtr.Zero || _currentItem == IntPtr.Zero) return;
            // 纯标量/结构体查询，不产生 ObjC autorelease 对象，免去每 tick push/pop 池开销
            long itemStatus = SendLong(_currentItem, _selStatus);
            if (itemStatus == AVPlayerItemStatusFailed)
            {
                SetPolling(false);
                if (!_failedNotified)
                {
                    _failedNotified = true;
                    _events.OnError(MediaErrorCode.DecodeError, "AVPlayerItem entered failed state.");
                }
                return;
            }
            if (itemStatus == AVPlayerItemStatusUnknown) return;

            var dur = MacMediaInteropMath.ToTimeSpan(SendCMTime(_currentItem, _selDuration));
            if (dur > TimeSpan.Zero && dur != _lastDuration)
            {
                _lastDuration = dur;
                _events.OnDurationChanged(dur);
            }

            if (_kind == MediaKind.Video)
            {
                var cg = SendCGSize(_currentItem, _selPresentationSize);
                var sz = new MediaVideoSize((int)Math.Round(cg.Width), (int)Math.Round(cg.Height));
                if (!sz.IsEmpty && sz != _lastVideoSize)
                {
                    _lastVideoSize = sz;
                    _events.OnVideoSizeChanged(sz);
                }
            }

            if (!_readyNotified && itemStatus == AVPlayerItemStatusReadyToPlay)
            {
                _readyNotified = true;
                ReportState(MediaPlaybackState.Ready);
                if (!_isPlayingRequested)
                {
                    // 已就绪且未请求播放，立即挂起轮询直到 Play() 被调用
                    SetPolling(false);
                    return;
                }
            }

            var pos = MacMediaInteropMath.ToTimeSpan(SendCMTime(_player, _selCurrentTime));
            if (pos != _lastPosition)
            {
                _lastPosition = pos;
                _events.OnPositionChanged(pos, _lastDuration);
            }

            if (_lastDuration > TimeSpan.Zero && pos >= _lastDuration - TimeSpan.FromMilliseconds(80) && _isPlayingRequested && !_completedNotified)
            {
                if (_looping)
                {
                    SendVoidCMTime(_player, _selSeekToTime, CMTime.Zero);
                    SendVoid(_player, _selPlay);
                    if (Math.Abs(_rate - 1.0f) > 0.001f) SendVoidFloat(_player, _selSetRate, _rate);
                }
                else
                {
                    _completedNotified = true;
                    _isPlayingRequested = false;
                    _lastReportedState = MediaPlaybackState.Completed;
                    SetPolling(false);
                    _events.OnCompleted();
                }
                return;
            }

            long tcStatus = SendLong(_player, _selTimeControlStatus);
            if (tcStatus == AVPlayerTimeControlPlaying)
                ReportState(MediaPlaybackState.Playing);
            else if (tcStatus == AVPlayerTimeControlWaiting && _isPlayingRequested)
                ReportState(MediaPlaybackState.Buffering);
            else if (tcStatus == AVPlayerTimeControlPaused && _readyNotified && !_isPlayingRequested && _lastReportedState == MediaPlaybackState.Playing)
            {
                SetPolling(false);
                ReportState(MediaPlaybackState.Paused);
            }
        }
        catch { /* 后台轮询防御 */ }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    void ReportState(MediaPlaybackState next)
    {
        if (_lastReportedState == next) return;
        _lastReportedState = next;
        _events.OnStateChanged(next);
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
        }

        // 先终止回环数据源会话，确保 AVPlayer 不会在释放时等待挂起的 HTTP Range 请求
        session?.Dispose();

        lock (_sync)
        {
            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                if (_player != IntPtr.Zero)
                {
                    SendVoid(_player, Sel("pause"));
                    SendVoid(_player, Sel("replaceCurrentItemWithPlayerItem:"), IntPtr.Zero);
                }
                if (_currentItem != IntPtr.Zero) { Release(_currentItem); _currentItem = IntPtr.Zero; }
                if (_playerLayer != IntPtr.Zero) { Release(_playerLayer); _playerLayer = IntPtr.Zero; }
                if (_videoView != IntPtr.Zero) { Release(_videoView); _videoView = IntPtr.Zero; }
                if (_player != IntPtr.Zero) { Release(_player); _player = IntPtr.Zero; }
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }
    }
}
