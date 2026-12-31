using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Media.MacOS.Interop;
using AwAUI.Platform;
using static AwAUI.Media.MacOS.Interop.AVFoundationObjC;

namespace AwAUI.Media.MacOS;

/// <summary>
/// macOS 音视频后端（design/32，D60 / #339）：
/// 使用裸 <c>objc_msgSend</c> 驱动系统 <c>AVFoundation.framework</c>：
/// <list type="bullet">
/// <item><see cref="MediaPresentationMode.NativeOverlay"/>：<c>AVPlayer</c> + <c>AVPlayerLayer</c> 挂入 <c>MacNativeViewHostManager</c>；</item>
/// <item><see cref="MediaPresentationMode.Composited"/> / <see cref="MediaPresentationMode.HeadlessOrSoftware"/>：通过 <c>AVPlayerItemVideoOutput</c>
/// 提取 <c>CVPixelBufferRef</c>，在 Metal 后端零拷贝导入 <c>IOSurfaceRef</c>，在软件渲染后端经 <see cref="MediaBitmapFramePool"/> 送入自绘合成管线。</item>
/// </list>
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
        | MediaCapabilities.CustomDataSource
        | MediaCapabilities.CompositedFrames
        | MediaCapabilities.GpuZeroCopyFrames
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

        if (!EnsureFrameworksLoaded())
        {
            throw new MediaInitializationException(
                MediaErrorCode.LibraryLoadFailed,
                "Failed to load macOS AVFoundation.framework / CoreMedia.framework.");
        }

        var instance = new MacMediaPlayerInstance(kind, options.PresentationMode, events);
        return Task.FromResult<MediaPlayerInstance>(instance);
    }
}

internal sealed unsafe class MacMediaPlayerInstance : MediaPlayerInstance
{
    const long AVPlayerItemStatusUnknown = 0;
    const long AVPlayerItemStatusReadyToPlay = 1;
    const long AVPlayerItemStatusFailed = 2;

    const long AVPlayerTimeControlPaused = 0;
    const long AVPlayerTimeControlWaiting = 1;
    const long AVPlayerTimeControlPlaying = 2;

    readonly object _sync = new();
    readonly MediaKind _kind;
    readonly bool _composited;
    readonly IMediaPlayerEvents _events;
    readonly Timer _pollTimer;
    readonly MediaBitmapFramePool? _framePool;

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
    readonly IntPtr _selHasNewPixelBuffer;
    readonly IntPtr _selCopyPixelBuffer;
    readonly IntPtr _selAddOutput;
    readonly IntPtr _selRemoveOutput;

    IntPtr _player;
    IntPtr _currentItem;
    IntPtr _videoView;
    IntPtr _playerLayer;
    IntPtr _videoOutput;

    GpuSurface? _videoSurface;
    GpuInteropFeature? _gpuInterop;
    bool _supportsIoSurfaceImport;
    bool _forcePullNextFrame;

    // GPU 零拷贝帧的 2 槽保留窗口：保持当前展示帧及上一帧的 IOSurface / CVPixelBuffer 存活直至安全替换
    ImportedGpuTexture? _currentGpuTexture;
    IntPtr _currentGpuPixelBuffer;
    ImportedGpuTexture? _retiringGpuTexture;
    IntPtr _retiringGpuPixelBuffer;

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

    internal MacMediaPlayerInstance(MediaKind kind, MediaPresentationMode presentationMode, IMediaPlayerEvents events)
    {
        _kind = kind;
        _composited = kind == MediaKind.Video
            && presentationMode is MediaPresentationMode.Composited or MediaPresentationMode.HeadlessOrSoftware;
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
        _selHasNewPixelBuffer = Sel("hasNewPixelBufferForItemTime:");
        _selCopyPixelBuffer = Sel("copyPixelBufferForItemTime:itemTimeForDisplay:");
        _selAddOutput = Sel("addOutput:");
        _selRemoveOutput = Sel("removeOutput:");

        IntPtr pool = objc_autoreleasePoolPush();
        try
        {
            _player = Send(Send(Class("AVPlayer"), Sel("alloc")), Sel("init"));
            if (_player == IntPtr.Zero)
                throw new MediaInitializationException(MediaErrorCode.InternalError, "Failed to instantiate AVPlayer.");

            if (_composited)
            {
                _framePool = new MediaBitmapFramePool(3);
                _videoOutput = CreateVideoOutput();
                NativeHandle = NativeViewHandle.Empty;
            }
            else if (kind == MediaKind.Video)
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

    static IntPtr CreateVideoOutput()
    {
        IntPtr cls = Class("AVPlayerItemVideoOutput");
        if (cls == IntPtr.Zero) return IntPtr.Zero;

        IntPtr dict = Send(Class("NSMutableDictionary"), Sel("dictionary"));
        IntPtr bgraNum = SendUInt(Class("NSNumber"), Sel("numberWithUnsignedInt:"), MacMediaInteropMath.CVPixelFormatType32BGRA);
        Send(dict, Sel("setObject:forKey:"), bgraNum, PixelBufferPixelFormatTypeKey);

        // 要求 IOSurface 支撑，既支持 Metal 零拷贝导入，也可直接锁内存做软件渲染拷贝
        IntPtr emptyDict = Send(Class("NSDictionary"), Sel("dictionary"));
        Send(dict, Sel("setObject:forKey:"), emptyDict, PixelBufferIOSurfacePropertiesKey);

        return Send(Send(cls, Sel("alloc")), Sel("initWithPixelBufferAttributes:"), dict);
    }

    static bool CheckSupportsIoSurface(GpuInteropFeature? interop)
    {
        if (interop is null || !interop.IsAvailable) return false;
        var kinds = interop.SupportedHandleKinds;
        for (int i = 0; i < kinds.Count; i++)
        {
            if (kinds[i] == ExternalGpuHandleKind.IOSurface) return true;
        }
        return false;
    }

    public override void AttachVideoSurface(GpuSurface? surface, GpuInteropFeature? gpuInterop)
    {
        lock (_sync)
        {
            if (_disposed || !_composited) return;
            if (!ReferenceEquals(_videoSurface, surface) || !ReferenceEquals(_gpuInterop, gpuInterop))
            {
                ReleaseRetainedGpuFramesLocked();
                _framePool?.ReleasePresented();
            }
            _videoSurface = surface;
            _gpuInterop = gpuInterop;
            _supportsIoSurfaceImport = CheckSupportsIoSurface(gpuInterop);
            _forcePullNextFrame = surface is not null;
        }
    }

    public override void OnGpuResourcesInvalidated()
    {
        lock (_sync)
        {
            if (_disposed || !_composited) return;
            _videoSurface?.Clear();
            ReleaseRetainedGpuFramesLocked();
            _supportsIoSurfaceImport = CheckSupportsIoSurface(_gpuInterop);
            _forcePullNextFrame = true;
        }
    }

    public override void OnFrameTick(TimeSpan timestamp)
    {
        if (!_composited || !HasCoreVideo) return;
        if (!Monitor.TryEnter(_sync)) return;
        try
        {
            PullCompositedFrameLocked(force: _forcePullNextFrame);
        }
        catch { /* 渲染帧节拍保护，避免原生异常打断主渲染循环 */ }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    void PullCompositedFrameLocked(bool force)
    {
        if (_disposed || _player == IntPtr.Zero || _currentItem == IntPtr.Zero || _videoOutput == IntPtr.Zero) return;
        var surface = _videoSurface;
        if (surface is null || surface.IsDisposed) return;

        CMTime itemTime = SendCMTime(_player, _selCurrentTime);
        if (!itemTime.IsNumeric) return;
        if (!force && SendByteCMTime(_videoOutput, _selHasNewPixelBuffer, itemTime) == 0) return;

        IntPtr pb = SendCMTimeOutCMTime(_videoOutput, _selCopyPixelBuffer, itemTime, null);
        if (pb == IntPtr.Zero) return;
        _forcePullNextFrame = false;

        int w = CVPixelBufferGetWidth(pb);
        int h = CVPixelBufferGetHeight(pb);
        if (w <= 0 || h <= 0)
        {
            CVPixelBufferRelease(pb);
            return;
        }

        var sz = new MediaVideoSize(w, h);
        if (sz != _lastVideoSize)
        {
            _lastVideoSize = sz;
            _events.OnVideoSizeChanged(sz);
        }

        // 优先走 Metal IOSurface 零拷贝路径；失败或处于软件后端时无缝降级至 CPU 环形帧池
        if (_supportsIoSurfaceImport && _gpuInterop is { IsAvailable: true } interop)
        {
            IntPtr ioSurface = CVPixelBufferGetIOSurface(pb);
            if (ioSurface != IntPtr.Zero)
            {
                try
                {
                    var imported = interop.ImportTexture(new ExternalGpuTextureDesc
                    {
                        HandleKind = ExternalGpuHandleKind.IOSurface,
                        Handle = ioSurface,
                        Width = w,
                        Height = h,
                        Format = ExternalGpuPixelFormat.Bgra8Unorm,
                        TopLeftOrigin = true,
                        IsPremultiplied = true,
                    });
                    surface.Present(imported, default);
                    RotateRetainedGpuFrameLocked(imported, pb);
                    return;
                }
                catch
                {
                    // 设备不支持或临时失效，退回软件位图路径
                    _supportsIoSurfaceImport = CheckSupportsIoSurface(interop);
                }
            }
        }

        PresentPixelBufferAsSoftwareBitmapLocked(surface, pb, w, h);
    }

    void PresentPixelBufferAsSoftwareBitmapLocked(GpuSurface surface, IntPtr pb, int w, int h)
    {
        var pool = _framePool;
        if (pool is null)
        {
            CVPixelBufferRelease(pb);
            return;
        }

        Bitmap? bmp = null;
        try
        {
            if (CVPixelBufferLockBaseAddress(pb, MacMediaInteropMath.CVPixelBufferLockReadOnly) != 0)
                return;
            try
            {
                IntPtr baseAddr = CVPixelBufferGetBaseAddress(pb);
                int rowBytes = CVPixelBufferGetBytesPerRow(pb);
                if (baseAddr == IntPtr.Zero || rowBytes <= 0) return;

                bmp = pool.Rent(w, h, PixelFormat.Bgra8888);
                MediaBitmapFramePool.CopyOpaque32BitRows(baseAddr, rowBytes, bmp);
            }
            finally
            {
                CVPixelBufferUnlockBaseAddress(pb, MacMediaInteropMath.CVPixelBufferLockReadOnly);
            }
        }
        finally
        {
            CVPixelBufferRelease(pb);
        }

        if (bmp is not null)
            pool.Present(surface, bmp);
    }

    void RotateRetainedGpuFrameLocked(ImportedGpuTexture nextTexture, IntPtr nextPixelBuffer)
    {
        var oldTex = _retiringGpuTexture;
        var oldPb = _retiringGpuPixelBuffer;
        _retiringGpuTexture = _currentGpuTexture;
        _retiringGpuPixelBuffer = _currentGpuPixelBuffer;
        _currentGpuTexture = nextTexture;
        _currentGpuPixelBuffer = nextPixelBuffer;

        if (oldTex is not null)
        {
            try { oldTex.Dispose(); } catch { }
        }
        if (oldPb != IntPtr.Zero) CVPixelBufferRelease(oldPb);
    }

    void ReleaseRetainedGpuFramesLocked()
    {
        var curTex = _currentGpuTexture;
        var curPb = _currentGpuPixelBuffer;
        var retTex = _retiringGpuTexture;
        var retPb = _retiringGpuPixelBuffer;
        _currentGpuTexture = null;
        _currentGpuPixelBuffer = IntPtr.Zero;
        _retiringGpuTexture = null;
        _retiringGpuPixelBuffer = IntPtr.Zero;

        if (curTex is not null) { try { curTex.Dispose(); } catch { } }
        if (curPb != IntPtr.Zero) CVPixelBufferRelease(curPb);
        if (retTex is not null) { try { retTex.Dispose(); } catch { } }
        if (retPb != IntPtr.Zero) CVPixelBufferRelease(retPb);
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_composited || !HasCoreVideo) return Task.FromResult<Bitmap?>(null);

        lock (_sync)
        {
            if (_disposed || _player == IntPtr.Zero || _videoOutput == IntPtr.Zero)
                return Task.FromResult<Bitmap?>(null);

            CMTime itemTime = SendCMTime(_player, _selCurrentTime);
            if (!itemTime.IsNumeric) return Task.FromResult<Bitmap?>(null);

            IntPtr pb = SendCMTimeOutCMTime(_videoOutput, _selCopyPixelBuffer, itemTime, null);
            if (pb == IntPtr.Zero) return Task.FromResult<Bitmap?>(null);

            try
            {
                int w = CVPixelBufferGetWidth(pb);
                int h = CVPixelBufferGetHeight(pb);
                if (w <= 0 || h <= 0) return Task.FromResult<Bitmap?>(null);
                if (CVPixelBufferLockBaseAddress(pb, MacMediaInteropMath.CVPixelBufferLockReadOnly) != 0)
                    return Task.FromResult<Bitmap?>(null);
                try
                {
                    IntPtr baseAddr = CVPixelBufferGetBaseAddress(pb);
                    int rowBytes = CVPixelBufferGetBytesPerRow(pb);
                    if (baseAddr == IntPtr.Zero || rowBytes <= 0) return Task.FromResult<Bitmap?>(null);

                    var copy = new Bitmap(new PixelSize(w, h), PixelFormat.Bgra8888);
                    MediaBitmapFramePool.CopyOpaque32BitRows(baseAddr, rowBytes, copy);
                    return Task.FromResult<Bitmap?>(copy);
                }
                finally
                {
                    CVPixelBufferUnlockBaseAddress(pb, MacMediaInteropMath.CVPixelBufferLockReadOnly);
                }
            }
            finally
            {
                CVPixelBufferRelease(pb);
            }
        }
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
            _forcePullNextFrame = _composited;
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
                if (_currentItem != IntPtr.Zero)
                {
                    if (_videoOutput != IntPtr.Zero)
                        SendVoid(_currentItem, _selRemoveOutput, _videoOutput);
                    Release(_currentItem);
                }
                _currentItem = item;
                if (_videoOutput != IntPtr.Zero)
                    SendVoid(_currentItem, _selAddOutput, _videoOutput);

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
            _forcePullNextFrame = _composited;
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
            _forcePullNextFrame = _composited;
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
                if (_composited) _forcePullNextFrame = true;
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
            _videoSurface?.Clear();
            _videoSurface = null;
            _gpuInterop = null;
        }

        // 先终止回环数据源会话，确保 AVPlayer 不会在释放时等待挂起的 HTTP Range 请求
        session?.Dispose();

        lock (_sync)
        {
            ReleaseRetainedGpuFramesLocked();
            _framePool?.Dispose();

            IntPtr pool = objc_autoreleasePoolPush();
            try
            {
                if (_player != IntPtr.Zero)
                {
                    SendVoid(_player, Sel("pause"));
                    SendVoid(_player, Sel("replaceCurrentItemWithPlayerItem:"), IntPtr.Zero);
                }
                if (_currentItem != IntPtr.Zero)
                {
                    if (_videoOutput != IntPtr.Zero)
                        SendVoid(_currentItem, _selRemoveOutput, _videoOutput);
                    Release(_currentItem);
                    _currentItem = IntPtr.Zero;
                }
                if (_videoOutput != IntPtr.Zero) { Release(_videoOutput); _videoOutput = IntPtr.Zero; }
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
