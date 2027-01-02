using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Platform;
using AwAUI.Threading;
using AwAUI.UI;

namespace AwAUI.Media;

/// <summary>
/// 跨平台命令式音视频播放器控制器（design/32 §2.2）：
/// 维护统一状态机（<see cref="MediaPlaybackState"/>）、初始化前命令队列合并、
/// 音量/倍速/进度边界钳制、轨道管理、线程安全事件分发以及视频 Airspace 快照冻结。
/// <para>
/// <see cref="MediaKind.Video"/> 通过 <see cref="Video"/> 组件挂载到 <see cref="NativeViewHostElement"/>；
/// <see cref="MediaKind.Audio"/> 既可通过 <see cref="Audio"/> 声明式使用，也可独立于 UI 树无头运行（见 <see cref="AudioPlayer"/>）。
/// </para>
/// </summary>
public sealed class MediaController : IMediaPlayerEvents, IDisposable
{
    public const double MinPlaybackRate = 0.25;
    public const double MaxPlaybackRate = 4.0;

    enum PendingPlaybackIntent
    {
        None,
        Play,
        Pause,
        Stop,
    }

    readonly MediaKind _kind;
    readonly MediaCreationOptions _options;

    MediaCreationOptions? _frozenOptions;
    MediaPlaybackState _state = MediaPlaybackState.Idle;
    MediaErrorCode _lastErrorCode = MediaErrorCode.None;
    string _lastErrorMessage = string.Empty;

    NativeViewHostElement? _hostElement;
    GpuViewportElement? _compositedViewport;
    GpuSurface? _videoSurface;
    GpuInteropFeature? _gpuInterop;
    UIHost? _uiHost;
    IDispatcher? _dispatcher;
    MediaBackend? _explicitBackend;
    MediaPlayerInstance? _instance;
    CancellationTokenSource? _initCts;
    int _initGeneration;
    bool _isCreatingInstance;

    MediaSource? _source;
    bool _sourceDirty;
    PendingPlaybackIntent _pendingIntent = PendingPlaybackIntent.None;
    TimeSpan? _pendingSeek;
    MediaTrack? _pendingTrack;

    double _volume = 1.0;
    bool _isMuted;
    double _playbackRate = 1.0;
    bool _isLooping;
    VideoStretch _stretch = VideoStretch.Uniform;

    TimeSpan _position = TimeSpan.Zero;
    TimeSpan _duration = TimeSpan.Zero;
    bool _isBuffering;
    double _bufferingProgress;
    MediaVideoSize _videoSize = MediaVideoSize.Empty;
    IReadOnlyList<MediaTrack> _tracks = Array.Empty<MediaTrack>();

    Bitmap? _poster;
    Bitmap? _frozenSnapshot;

    // 高频进度回调零分配合并槽：后台线程仅写原子字段并复用同一委托投递 UI 线程
    readonly Action _flushPositionAction;
    long _pendingPosTicks;
    long _pendingDurTicks;
    int _positionPostQueued;

    public MediaController(MediaKind kind = MediaKind.Video, MediaCreationOptions? creationOptions = null)
    {
        _kind = kind;
        _options = creationOptions ?? new MediaCreationOptions();
        _flushPositionAction = FlushPendingPosition;
    }

    public MediaKind Kind => _kind;
    public MediaPresentationMode PresentationMode => (_frozenOptions ?? _options).PresentationMode;
    public GpuSurface? VideoSurface => _videoSurface;
    public MediaPlaybackState State => _state;
    public MediaErrorCode LastErrorCode => _lastErrorCode;
    public string LastErrorMessage => _lastErrorMessage;
    public MediaSource? Source => _source;
    public TimeSpan Position => _position;
    public TimeSpan Duration => _duration;
    public bool IsPlaying => _state == MediaPlaybackState.Playing;
    public bool IsBuffering => _isBuffering;
    public double BufferingProgress => _bufferingProgress;
    public MediaVideoSize VideoSize => _videoSize;
    public IReadOnlyList<MediaTrack> Tracks => _tracks;
    public bool IsFrozenToSnapshot => _frozenSnapshot is not null;

    /// <summary>当前绑定的原生视频句柄；纯音频、未就绪或已释放时为空。</summary>
    public NativeViewHandle CurrentHandle =>
        _kind == MediaKind.Video && _instance is not null && _state != MediaPlaybackState.Disposed
            ? _instance.NativeHandle
            : NativeViewHandle.Empty;

    internal Bitmap? EffectiveSnapshot =>
        _frozenSnapshot
        ?? (_state is MediaPlaybackState.Idle or MediaPlaybackState.Opening or MediaPlaybackState.Stopped or MediaPlaybackState.Error
            ? _poster
            : null);

    public double Volume
    {
        get => _volume;
        set
        {
            double clamped = ClampVolume(value);
            if (_volume.Equals(clamped)) return;
            _volume = clamped;
            if (_instance is not null && _state != MediaPlaybackState.Disposed)
                _instance.SetVolume(clamped);
        }
    }

    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (_isMuted == value) return;
            _isMuted = value;
            if (_instance is not null && _state != MediaPlaybackState.Disposed)
                _instance.SetMuted(value);
        }
    }

    public double PlaybackRate
    {
        get => _playbackRate;
        set
        {
            double clamped = ClampPlaybackRate(value);
            if (_playbackRate.Equals(clamped)) return;
            _playbackRate = clamped;
            if (_instance is not null && _state != MediaPlaybackState.Disposed)
                _instance.SetPlaybackRate(clamped);
        }
    }

    public bool IsLooping
    {
        get => _isLooping;
        set
        {
            if (_isLooping == value) return;
            _isLooping = value;
            if (_instance is not null && _state != MediaPlaybackState.Disposed)
                _instance.SetLooping(value);
        }
    }

    public VideoStretch Stretch
    {
        get => _stretch;
        set
        {
            if (_stretch == value) return;
            _stretch = value;
            if (_instance is not null && _state != MediaPlaybackState.Disposed)
                _instance.SetVideoStretch(value);
        }
    }

    /// <summary>视频未播放或空闲时显示的封面位图。</summary>
    public Bitmap? Poster
    {
        get => _poster;
        set
        {
            if (ReferenceEquals(_poster, value)) return;
            _poster = value;
            SyncHostSnapshot();
        }
    }

    public event Action<MediaStateChangedEventArgs>? StateChanged;
    public event Action<MediaPositionChangedEventArgs>? PositionChanged;
    public event Action<TimeSpan>? DurationChanged;
    public event Action<MediaBufferingChangedEventArgs>? BufferingChanged;
    public event Action<MediaVideoSizeChangedEventArgs>? VideoSizeChanged;
    public event Action<MediaTracksChangedEventArgs>? TracksChanged;
    public event Action? Completed;
    public event Action<MediaErrorEventArgs>? ErrorOccurred;

    // ------------------------------------------------------------ 播放控制命令

    /// <summary>加载媒体源。若底层实例尚未创建，将安全排队并在实例就绪后自动打开。</summary>
    public void Open(MediaSource source)
    {
        if (source is null) throw new ArgumentNullException(nameof(source));
        if (_state == MediaPlaybackState.Disposed) return;

        if (_sourceDirty
            && _source is { Kind: MediaSourceKind.DataSource, OwnsDataSource: true, DataSource: { } oldDataSource }
            && !ReferenceEquals(oldDataSource, source.DataSource))
        {
            try { oldDataSource.Dispose(); } catch { }
        }

        _source = source;
        _sourceDirty = true;
        _lastErrorCode = MediaErrorCode.None;
        _lastErrorMessage = string.Empty;
        _position = TimeSpan.Zero;
        _duration = TimeSpan.Zero;
        _isBuffering = false;
        _bufferingProgress = 0.0;
        _videoSize = MediaVideoSize.Empty;
        _tracks = Array.Empty<MediaTrack>();
        _pendingIntent = PendingPlaybackIntent.None;
        _pendingSeek = null;
        _pendingTrack = null;

        if (_instance is not null)
        {
            _sourceDirty = false;
            SetState(MediaPlaybackState.Opening);
            _instance.Open(source);
            return;
        }

        if (_kind == MediaKind.Audio && !_isCreatingInstance)
        {
            EnsureAudioInstanceStarted(_uiHost?.Window, _explicitBackend);
        }
    }

    /// <summary>便捷方法：从绝对 URI 加载媒体源。</summary>
    public void Open(Uri uri, IReadOnlyDictionary<string, string>? headers = null) =>
        Open(MediaSource.FromUri(uri, headers));

    /// <summary>便捷方法：从本地文件路径加载媒体源。</summary>
    public void OpenFile(string filePath) => Open(MediaSource.FromFile(filePath));

    public void Play()
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _pendingIntent = PendingPlaybackIntent.Play;
        if (_instance is not null && _state is MediaPlaybackState.Ready or MediaPlaybackState.Paused or MediaPlaybackState.Stopped or MediaPlaybackState.Completed)
        {
            _pendingIntent = PendingPlaybackIntent.None;
            if (_pendingSeek is { } seekPos)
            {
                _pendingSeek = null;
                var clamped = ClampPosition(seekPos, _duration);
                _position = clamped;
                _instance.Seek(clamped);
                PositionChanged?.Invoke(new MediaPositionChangedEventArgs(_position, _duration));
            }
            _instance.Play();
            return;
        }
        if (_kind == MediaKind.Audio && _instance is null && !_isCreatingInstance && _source is not null)
        {
            EnsureAudioInstanceStarted(_uiHost?.Window, _explicitBackend);
        }
    }

    public void Pause()
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _pendingIntent = PendingPlaybackIntent.Pause;
        if (_instance is not null && _state is MediaPlaybackState.Playing or MediaPlaybackState.Buffering or MediaPlaybackState.Ready)
        {
            _pendingIntent = PendingPlaybackIntent.None;
            _instance.Pause();
        }
    }

    public void Stop()
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _pendingIntent = PendingPlaybackIntent.Stop;
        _pendingSeek = null;
        if (_instance is not null && _state is not MediaPlaybackState.Idle and not MediaPlaybackState.Error)
        {
            _pendingIntent = PendingPlaybackIntent.None;
            _instance.Stop();
        }
    }

    public void TogglePlayPause()
    {
        if (_state is MediaPlaybackState.Playing or MediaPlaybackState.Buffering)
            Pause();
        else
            Play();
    }

    public void Seek(TimeSpan position)
    {
        if (_state == MediaPlaybackState.Disposed) return;
        var clamped = ClampPosition(position, _duration);
        if (_instance is not null && _state is MediaPlaybackState.Ready or MediaPlaybackState.Playing or MediaPlaybackState.Paused or MediaPlaybackState.Buffering or MediaPlaybackState.Completed)
        {
            _pendingSeek = null;
            _position = clamped;
            _instance.Seek(clamped);
            PositionChanged?.Invoke(new MediaPositionChangedEventArgs(_position, _duration));
            return;
        }
        _pendingSeek = clamped;
    }

    public void SelectTrack(MediaTrack track)
    {
        if (track is null) throw new ArgumentNullException(nameof(track));
        if (_state == MediaPlaybackState.Disposed) return;
        if (_instance is not null && _state is not MediaPlaybackState.Idle and not MediaPlaybackState.Opening)
        {
            _pendingTrack = null;
            _instance.SelectTrack(track);
            return;
        }
        _pendingTrack = track;
    }

    /// <summary>截取当前视频帧为独立 <see cref="Bitmap"/>；在自绘合成模式下可直接回读当前帧或由后端抓帧。</summary>
    public async Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct = default)
    {
        if (_state == MediaPlaybackState.Disposed) return null;
        if (_instance is not null)
        {
            try
            {
                var captured = await _instance.CaptureSnapshotAsync(ct).ConfigureAwait(false);
                if (captured is not null) return captured;
            }
            catch { }
        }
        var fallback = _videoSurface?.AcquireLatestFrame()?.SoftwareFallback;
        if (fallback is { IsDisposed: false, Width: > 0, Height: > 0 })
        {
            var copy = new Bitmap(new PixelSize(fallback.Width, fallback.Height), fallback.Format);
            MediaBitmapFramePool.CopyOpaque32BitRows(fallback.Address, fallback.RowBytes, copy);
            GC.KeepAlive(fallback);
            return copy;
        }
        return null;
    }

    /// <summary>Airspace 弹窗兜底：截取当前视频帧为位图并隐藏原生覆盖视图；弹窗关闭后调用 <see cref="ResumeFromSnapshot"/>。</summary>
    public async Task<bool> SuspendToSnapshotAsync(CancellationToken ct = default)
    {
        if (_kind != MediaKind.Video || _state == MediaPlaybackState.Disposed) return false;
        Bitmap? captured = null;
        if (_instance is not null)
        {
            try
            {
                captured = await _instance.CaptureSnapshotAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch
            {
                captured = null;
            }
        }
        captured ??= _poster;
        if (captured is null) return false;

        var d = _dispatcher;
        if (d is null || d.CheckAccess())
        {
            if (_state == MediaPlaybackState.Disposed) return false;
            _frozenSnapshot = captured;
            SyncHostSnapshot();
            return true;
        }

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        d.Post(() =>
        {
            if (_state == MediaPlaybackState.Disposed)
            {
                tcs.TrySetResult(false);
                return;
            }
            _frozenSnapshot = captured;
            SyncHostSnapshot();
            tcs.TrySetResult(true);
        });
        return await tcs.Task.ConfigureAwait(false);
    }

    /// <summary>退出快照冻结并恢复原生视频覆盖层。</summary>
    public void ResumeFromSnapshot()
    {
        if (_frozenSnapshot is null) return;
        _frozenSnapshot = null;
        SyncHostSnapshot();
    }

    // ------------------------------------------------------------ 宿主与后端挂载

    /// <summary>自绘合成模式下每次提交新的 CPU 位图帧时触发（供 <c>DrawingSurface</c> 或自定义绘制消费，#339）。</summary>
    public event Action<Bitmap>? VideoFrameAvailable;

    /// <summary>绑定纯音频后端（允许无窗口、无视觉树直接运行，供 <see cref="AudioPlayer"/> 与 <see cref="Audio"/> 使用）。</summary>
    public void AttachBackend(MediaBackend? explicitBackend = null, UIHost? uiHost = null)
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _explicitBackend = explicitBackend;
        if (uiHost is not null)
        {
            _uiHost = uiHost;
            _dispatcher = uiHost.Dispatcher;
        }
        if (_kind == MediaKind.Audio && _instance is null && !_isCreatingInstance)
        {
            EnsureAudioInstanceStarted(uiHost?.Window, explicitBackend);
        }
    }

    internal void AttachCompositedSurface(
        GpuViewportElement viewport,
        GpuSurface surface,
        GpuInteropFeature? interop,
        UIHost? uiHost,
        MediaBackend? explicitBackend)
    {
        if (_state == MediaPlaybackState.Disposed) return;
        if (!ReferenceEquals(_videoSurface, surface))
        {
            if (_videoSurface is not null) _videoSurface.FramePresented -= HandleSurfaceFramePresented;
            _videoSurface = surface;
            _videoSurface.FramePresented += HandleSurfaceFramePresented;
        }
        _compositedViewport = viewport;
        _gpuInterop = interop;
        if (uiHost is not null)
        {
            _uiHost = uiHost;
            _dispatcher = uiHost.Dispatcher;
        }
        _explicitBackend = explicitBackend;

        // KeepAlive 复挂路径：直接重新挂接合成表面
        if (_instance is not null)
        {
            if (_kind == MediaKind.Video)
            {
                _instance.AttachVideoSurface(surface, interop);
                SyncHostSnapshot();
            }
            return;
        }

        if (_isCreatingInstance) return;

        var backend = MediaRegistry.Resolve(uiHost?.Window, explicitBackend);
        if (backend is null)
        {
            ReportError(MediaErrorCode.BackendNotRegistered, "No MediaBackend has been registered. Call UseMedia() or MediaRegistry.RegisterDefault(...).");
            return;
        }

        if (_kind == MediaKind.Video && !backend.Capabilities.HasFlag(MediaCapabilities.CompositedFrames))
        {
            ReportError(MediaErrorCode.NativeHostUnsupported,
                $"MediaBackend '{backend.Name}' does not support composited video frames (MediaCapabilities.CompositedFrames).");
            return;
        }

        if (_options.PresentationMode == MediaPresentationMode.NativeOverlay)
            _options.PresentationMode = MediaPresentationMode.Composited;

        StartCreateInstance(backend, uiHost?.Window);
        SyncHostSnapshot();
    }

    internal void DetachCompositedSurface(GpuViewportElement viewport)
    {
        if (!ReferenceEquals(_compositedViewport, viewport)) return;
        _compositedViewport = null;
        if (_videoSurface is not null)
        {
            _videoSurface.FramePresented -= HandleSurfaceFramePresented;
            _videoSurface = null;
        }
        _gpuInterop = null;
        _instance?.AttachVideoSurface(null, null);

        if (_state == MediaPlaybackState.Disposed) return;

        var policy = (_frozenOptions ?? _options).DetachPolicy;
        if (policy == MediaDetachPolicy.ContinueInBackground) return;
        if (policy == MediaDetachPolicy.PauseAndKeepAlive)
        {
            if (_state is MediaPlaybackState.Playing or MediaPlaybackState.Buffering)
                Pause();
            return;
        }

        CancelAndDisposeInstance();
        _sourceDirty = _source is not null;
        _frozenSnapshot = null;
        _uiHost = null;
        if (_state != MediaPlaybackState.Idle) SetState(MediaPlaybackState.Idle);
    }

    internal void DispatchFrameTick(TimeSpan timestamp)
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _instance?.OnFrameTick(timestamp);
    }

    internal void NotifyGpuResourcesInvalidated()
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _instance?.OnGpuResourcesInvalidated();
    }

    void HandleSurfaceFramePresented()
    {
        var handler = VideoFrameAvailable;
        if (handler is null) return;
        var bmp = _videoSurface?.AcquireLatestFrame()?.SoftwareFallback;
        if (bmp is not null && !bmp.IsDisposed)
            RunOnUiThread(() =>
            {
                if (_state != MediaPlaybackState.Disposed && !bmp.IsDisposed)
                    VideoFrameAvailable?.Invoke(bmp);
            });
    }

    internal void AttachHost(NativeViewHostElement hostElement, UIHost uiHost, MediaBackend? explicitBackend)
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _hostElement = hostElement;
        _uiHost = uiHost;
        _dispatcher = uiHost.Dispatcher;
        _explicitBackend = explicitBackend;

        // KeepAlive 复挂路径：保留已有原生播放器实例，仅重新挂接画面槽位
        if (_instance is not null)
        {
            if (_kind == MediaKind.Video)
            {
                hostElement.SetHandle(_instance.NativeHandle);
                SyncHostSnapshot();
            }
            return;
        }

        if (_isCreatingInstance) return;

        var backend = MediaRegistry.Resolve(uiHost.Window, explicitBackend);
        if (backend is null)
        {
            ReportError(MediaErrorCode.BackendNotRegistered, "No MediaBackend has been registered. Call UseMedia() or MediaRegistry.RegisterDefault(...).");
            return;
        }

        if (_kind == MediaKind.Video
            && backend.PresentationMode == MediaPresentationMode.NativeOverlay
            && uiHost.Window.GetFeature<NativeViewHostManager>() is null)
        {
            ReportError(MediaErrorCode.NativeHostUnsupported,
                $"Window '{uiHost.Window.GetType().Name}' does not provide a NativeViewHostManager feature for video playback.");
            return;
        }

        StartCreateInstance(backend, uiHost.Window);
    }

    internal void DetachHost(NativeViewHostElement hostElement)
    {
        if (!ReferenceEquals(_hostElement, hostElement)) return;
        _hostElement = null;
        hostElement.SetHandle(NativeViewHandle.Empty);
        hostElement.SetSnapshot(null);

        if (_state == MediaPlaybackState.Disposed) return;

        var policy = (_frozenOptions ?? _options).DetachPolicy;
        if (policy == MediaDetachPolicy.ContinueInBackground)
        {
            return;
        }
        if (policy == MediaDetachPolicy.PauseAndKeepAlive)
        {
            if (_state is MediaPlaybackState.Playing or MediaPlaybackState.Buffering)
                Pause();
            return;
        }

        // DisposeOnDetach：标记源需在复挂时重新打开，并释放底层实例
        CancelAndDisposeInstance();
        _sourceDirty = _source is not null;
        _frozenSnapshot = null;
        _uiHost = null;
        if (_state != MediaPlaybackState.Idle) SetState(MediaPlaybackState.Idle);
    }

    void EnsureAudioInstanceStarted(WindowImpl? window, MediaBackend? explicitBackend)
    {
        if (_instance is not null || _isCreatingInstance || _state == MediaPlaybackState.Disposed) return;
        var backend = MediaRegistry.Resolve(window, explicitBackend);
        if (backend is null)
        {
            ReportError(MediaErrorCode.BackendNotRegistered, "No MediaBackend has been registered. Call UseMedia() or MediaRegistry.RegisterDefault(...).");
            return;
        }
        StartCreateInstance(backend, window);
    }

    void StartCreateInstance(MediaBackend backend, WindowImpl? window)
    {
        var frozen = _options.Clone();
        _frozenOptions = frozen;

        _initCts?.Cancel();
        _initCts?.Dispose();
        _initCts = new CancellationTokenSource();
        int generation = ++_initGeneration;
        _isCreatingInstance = true;

        _ = CreateInstanceAsync(backend, window, frozen, generation, _initCts.Token);
    }

    async Task CreateInstanceAsync(
        MediaBackend backend,
        WindowImpl? window,
        MediaCreationOptions frozenOptions,
        int generation,
        CancellationToken ct)
    {
        MediaPlayerInstance? created = null;
        try
        {
            created = await backend.CreatePlayerAsync(_kind, window, frozenOptions, this, ct).ConfigureAwait(false);
            RunOnUiThread(() => CompleteInstanceCreation(created, generation));
        }
        catch (OperationCanceledException)
        {
            created?.Dispose();
            RunOnUiThread(() =>
            {
                if (generation == _initGeneration) _isCreatingInstance = false;
            });
        }
        catch (MediaInitializationException ex)
        {
            created?.Dispose();
            RunOnUiThread(() =>
            {
                if (generation != _initGeneration || _state == MediaPlaybackState.Disposed) return;
                _isCreatingInstance = false;
                ReportError(ex.Code, ex.Message, ex);
            });
        }
        catch (Exception ex)
        {
            created?.Dispose();
            RunOnUiThread(() =>
            {
                if (generation != _initGeneration || _state == MediaPlaybackState.Disposed) return;
                _isCreatingInstance = false;
                ReportError(MediaErrorCode.InternalError, ex.Message, ex);
            });
        }
    }

    void CompleteInstanceCreation(MediaPlayerInstance created, int generation)
    {
        if (generation != _initGeneration || _state == MediaPlaybackState.Disposed)
        {
            created.Dispose();
            return;
        }

        _isCreatingInstance = false;
        _instance = created;

        // 应用静态参数
        created.SetVolume(_volume);
        created.SetMuted(_isMuted);
        created.SetPlaybackRate(_playbackRate);
        created.SetLooping(_isLooping);
        if (_kind == MediaKind.Video)
        {
            created.SetVideoStretch(_stretch);
            if (_videoSurface is { } surface)
            {
                created.AttachVideoSurface(surface, _gpuInterop);
                SyncHostSnapshot();
            }
            if (_hostElement is { } host)
            {
                host.SetHandle(created.NativeHandle);
                SyncHostSnapshot();
            }
        }

        // 重放排队的媒体源
        if (_source is not null && _sourceDirty)
        {
            _sourceDirty = false;
            SetState(MediaPlaybackState.Opening);
            created.Open(_source);
        }
    }

    void FlushReadyCommands()
    {
        var inst = _instance;
        if (inst is null || _state == MediaPlaybackState.Disposed) return;

        if (_pendingTrack is { } track)
        {
            _pendingTrack = null;
            inst.SelectTrack(track);
        }

        if (_pendingSeek is { } seekPos)
        {
            _pendingSeek = null;
            var clamped = ClampPosition(seekPos, _duration);
            _position = clamped;
            inst.Seek(clamped);
        }

        var intent = _pendingIntent;
        _pendingIntent = PendingPlaybackIntent.None;
        switch (intent)
        {
            case PendingPlaybackIntent.Play:
                inst.Play();
                break;
            case PendingPlaybackIntent.Pause:
                inst.Pause();
                break;
            case PendingPlaybackIntent.Stop:
                inst.Stop();
                break;
        }
    }

    // ------------------------------------------------------------ IMediaPlayerEvents 回调

    void IMediaPlayerEvents.OnStateChanged(MediaPlaybackState state) => RunOnUiThread(() =>
    {
        if (_state == MediaPlaybackState.Disposed) return;
        // 同一打开周期内若已离开 Idle/Opening，忽略来自底层迟到或重复的 Opening/Ready 回调：
        // - 迟到 Opening 不得将状态倒退回 Opening 而阻塞后续 Play()（Issue #328）；
        // - 迟到 Ready（如 Win32 IMFMediaEngine 在 LOADEDDATA 触发 Play 后到达的 FIRSTFRAMEREADY/CANPLAY）
        //   不得将 Playing/Paused/Buffering/Stopped/Completed/Error 倒退回 Ready，避免合成视频关闭
        //   ContinuousRendering 停留在首帧或误触发挂起命令（Issue #371）。切换新源由 Open() 直接置回 Opening。
        if (state is MediaPlaybackState.Opening or MediaPlaybackState.Ready
            && _state is not MediaPlaybackState.Idle and not MediaPlaybackState.Opening)
        {
            return;
        }
        SetState(state);
        if (state == MediaPlaybackState.Ready)
        {
            FlushReadyCommands();
        }
    });

    void IMediaPlayerEvents.OnPositionChanged(TimeSpan position, TimeSpan duration)
    {
        if (_state == MediaPlaybackState.Disposed) return;
        long posTicks = position < TimeSpan.Zero ? 0L : position.Ticks;
        long durTicks = duration < TimeSpan.Zero ? -1L : duration.Ticks;

        var d = _dispatcher;
        if (d is null || d.CheckAccess())
        {
            ApplyPositionOnUiThread(posTicks, durTicks);
            return;
        }

        // 合并高频后台进度：仅保留最新时间戳，避免慢帧时在 Dispatcher 队列堆积闭包分配
        Volatile.Write(ref _pendingPosTicks, posTicks);
        Volatile.Write(ref _pendingDurTicks, durTicks);
        if (Interlocked.Exchange(ref _positionPostQueued, 1) == 0)
        {
            d.Post(_flushPositionAction);
        }
    }

    void FlushPendingPosition()
    {
        Interlocked.Exchange(ref _positionPostQueued, 0);
        if (_state == MediaPlaybackState.Disposed) return;
        long posTicks = Volatile.Read(ref _pendingPosTicks);
        long durTicks = Volatile.Read(ref _pendingDurTicks);
        ApplyPositionOnUiThread(posTicks, durTicks);
    }

    void ApplyPositionOnUiThread(long posTicks, long durTicks)
    {
        if (_state == MediaPlaybackState.Disposed) return;
        bool durChanged = false;
        if (durTicks >= 0)
        {
            var dur = TimeSpan.FromTicks(durTicks);
            if (dur != _duration)
            {
                _duration = dur;
                durChanged = true;
                DurationChanged?.Invoke(dur);
            }
        }
        var pos = TimeSpan.FromTicks(posTicks);
        if (!durChanged && pos == _position) return;
        _position = pos;
        PositionChanged?.Invoke(new MediaPositionChangedEventArgs(_position, _duration));
    }

    void IMediaPlayerEvents.OnDurationChanged(TimeSpan duration) => RunOnUiThread(() =>
    {
        if (_state == MediaPlaybackState.Disposed) return;
        var clean = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
        if (_duration == clean) return;
        _duration = clean;
        DurationChanged?.Invoke(clean);
    });

    void IMediaPlayerEvents.OnBufferingChanged(bool isBuffering, double progress) => RunOnUiThread(() =>
    {
        if (_state == MediaPlaybackState.Disposed) return;
        double clamped = Math.Max(0.0, Math.Min(1.0, double.IsNaN(progress) ? 0.0 : progress));
        _isBuffering = isBuffering;
        _bufferingProgress = clamped;
        BufferingChanged?.Invoke(new MediaBufferingChangedEventArgs(isBuffering, clamped));
    });

    void IMediaPlayerEvents.OnVideoSizeChanged(MediaVideoSize size) => RunOnUiThread(() =>
    {
        if (_state == MediaPlaybackState.Disposed || _videoSize == size) return;
        _videoSize = size;
        VideoSizeChanged?.Invoke(new MediaVideoSizeChangedEventArgs(size));
    });

    void IMediaPlayerEvents.OnTracksChanged(IReadOnlyList<MediaTrack> tracks) => RunOnUiThread(() =>
    {
        if (_state == MediaPlaybackState.Disposed) return;
        _tracks = tracks ?? Array.Empty<MediaTrack>();
        TracksChanged?.Invoke(new MediaTracksChangedEventArgs(_tracks));
    });

    void IMediaPlayerEvents.OnCompleted() => RunOnUiThread(() =>
    {
        if (_state == MediaPlaybackState.Disposed) return;
        if (_duration > TimeSpan.Zero) _position = _duration;
        SetState(MediaPlaybackState.Completed);
        Completed?.Invoke();
    });

    void IMediaPlayerEvents.OnError(MediaErrorCode code, string message, Exception? exception) => RunOnUiThread(() =>
    {
        if (_state == MediaPlaybackState.Disposed) return;
        ReportError(code, message, exception);
    });

    // ------------------------------------------------------------ 内部工具与释放

    void SetState(MediaPlaybackState next)
    {
        if (_state == next) return;
        var prev = _state;
        _state = next;
        SyncHostSnapshot();
        StateChanged?.Invoke(new MediaStateChangedEventArgs(prev, next));
    }

    void ReportError(MediaErrorCode code, string message, Exception? exception = null)
    {
        _lastErrorCode = code;
        _lastErrorMessage = message ?? string.Empty;
        SetState(MediaPlaybackState.Error);
        ErrorOccurred?.Invoke(new MediaErrorEventArgs(code, _lastErrorMessage, exception));
    }

    void SyncHostSnapshot()
    {
        if (_kind != MediaKind.Video) return;
        var snap = EffectiveSnapshot;
        _hostElement?.SetSnapshot(snap);
        if (_videoSurface is { } surface && snap is not null && !snap.IsDisposed)
            surface.PresentSoftwareFrame(snap);
    }

    void RunOnUiThread(Action action)
    {
        var d = _dispatcher;
        if (d is null || d.CheckAccess())
        {
            action();
            return;
        }
        d.Post(action);
    }

    void CancelAndDisposeInstance()
    {
        _initGeneration++;
        _isCreatingInstance = false;
        _initCts?.Cancel();
        _initCts?.Dispose();
        _initCts = null;

        var inst = _instance;
        _instance = null;
        if (inst is not null)
        {
            try { inst.Dispose(); } catch { /* 释放阶段容忍平台异常 */ }
        }
    }

    public static double ClampVolume(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : Math.Max(0.0, Math.Min(1.0, value));

    public static double ClampPlaybackRate(double value) =>
        double.IsNaN(value) || double.IsInfinity(value) ? 1.0 : Math.Max(MinPlaybackRate, Math.Min(MaxPlaybackRate, value));

    public static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
    {
        if (position < TimeSpan.Zero) return TimeSpan.Zero;
        if (duration > TimeSpan.Zero && position > duration) return duration;
        return position;
    }

    public void Dispose()
    {
        if (_state == MediaPlaybackState.Disposed) return;
        if (_hostElement is { } host)
        {
            host.SetHandle(NativeViewHandle.Empty);
            host.SetSnapshot(null);
            _hostElement = null;
        }
        if (_videoSurface is not null)
        {
            _videoSurface.FramePresented -= HandleSurfaceFramePresented;
            _videoSurface = null;
        }
        _compositedViewport = null;
        _gpuInterop = null;
        CancelAndDisposeInstance();
        if (_sourceDirty
            && _source is { Kind: MediaSourceKind.DataSource, OwnsDataSource: true, DataSource: { } pendingDataSource })
        {
            _sourceDirty = false;
            try { pendingDataSource.Dispose(); } catch { }
        }
        _frozenSnapshot = null;
        _uiHost = null;
        SetState(MediaPlaybackState.Disposed);
    }
}
