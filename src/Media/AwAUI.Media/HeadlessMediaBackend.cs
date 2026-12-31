using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Interop;
using AwAUI.Platform;

namespace AwAUI.Media;

/// <summary>
/// 确定性无头音视频模拟后端（用于单元测试、Headless 渲染与离线调试）：
/// 支持同步/异步创建延迟、手动时间推进 <see cref="HeadlessMediaPlayerInstance.Advance"/>、
/// 轨道列表、循环回绕、错误注入与快照捕获。
/// </summary>
public sealed class HeadlessMediaBackend : MediaBackend
{
    readonly List<HeadlessMediaPlayerInstance> _instances = new();
    int _nextHandleId = 1;

    /// <summary>可选异步创建延迟，用于测试异步初始化窗口内的命令队列合并行为。</summary>
    public TaskCompletionSource<bool>? CreationGate { get; set; }

    /// <summary>可选强制失败异常，用于测试 <see cref="MediaPlaybackState.Error"/> 路径。</summary>
    public MediaInitializationException? FailCreationWith { get; set; }

    /// <summary>默认模拟媒体总时长（默认 60 秒）。</summary>
    public TimeSpan DefaultDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>默认模拟视频自然分辨率（默认 1280×720）。</summary>
    public MediaVideoSize DefaultVideoSize { get; set; } = new(1280, 720);

    /// <summary>是否在 <see cref="HeadlessMediaPlayerInstance.Open"/> 时自动进入 <see cref="MediaPlaybackState.Ready"/>（默认 true）。</summary>
    public bool AutoReadyOnOpen { get; set; } = true;

    public IReadOnlyList<HeadlessMediaPlayerInstance> CreatedInstances => _instances;

    public override string Name => "Headless Media Backend";

    public override MediaCapabilities Capabilities =>
        MediaCapabilities.Video
        | MediaCapabilities.Audio
        | MediaCapabilities.Seek
        | MediaCapabilities.PlaybackRate
        | MediaCapabilities.Loop
        | MediaCapabilities.NetworkStreaming
        | MediaCapabilities.CustomHttpHeaders
        | MediaCapabilities.TrackSelection
        | MediaCapabilities.SnapshotCapture
        | MediaCapabilities.CustomDataSource
        | MediaCapabilities.CompositedFrames;

    public override async Task<MediaPlayerInstance> CreatePlayerAsync(
        MediaKind kind,
        WindowImpl? hostWindow,
        MediaCreationOptions options,
        IMediaPlayerEvents events,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (CreationGate is { } gate)
        {
            using (ct.Register(static s => ((TaskCompletionSource<bool>)s!).TrySetCanceled(), gate))
                await gate.Task.ConfigureAwait(false);
        }
        if (FailCreationWith is { } failure) throw failure;

        int id = Interlocked.Increment(ref _nextHandleId);
        bool composited = options.PresentationMode is MediaPresentationMode.Composited or MediaPresentationMode.HeadlessOrSoftware;
        var handle = kind == MediaKind.Video && !composited
            ? new NativeViewHandle(new IntPtr(0x5000 + id), $"headless_video_{id}")
            : NativeViewHandle.Empty;

        var instance = new HeadlessMediaPlayerInstance(
            kind,
            handle,
            options,
            events,
            DefaultDuration,
            kind == MediaKind.Video ? DefaultVideoSize : MediaVideoSize.Empty,
            AutoReadyOnOpen);
        _instances.Add(instance);
        return instance;
    }
}

/// <summary><see cref="HeadlessMediaBackend"/> 创建的可观测模拟播放实例。</summary>
public sealed class HeadlessMediaPlayerInstance : MediaPlayerInstance
{
    readonly IMediaPlayerEvents _events;
    readonly List<string> _commandLog = new();
    readonly bool _autoReadyOnOpen;
    MediaPlaybackState _state = MediaPlaybackState.Idle;
    TimeSpan _position = TimeSpan.Zero;
    TimeSpan _duration;
    MediaVideoSize _videoSize;

    internal HeadlessMediaPlayerInstance(
        MediaKind kind,
        NativeViewHandle nativeHandle,
        MediaCreationOptions options,
        IMediaPlayerEvents events,
        TimeSpan defaultDuration,
        MediaVideoSize defaultVideoSize,
        bool autoReadyOnOpen)
    {
        Kind = kind;
        NativeHandle = nativeHandle;
        Options = options;
        _events = events;
        _duration = defaultDuration;
        _videoSize = defaultVideoSize;
        _autoReadyOnOpen = autoReadyOnOpen;
    }

    public MediaKind Kind { get; }
    public MediaCreationOptions Options { get; }
    public override NativeViewHandle NativeHandle { get; }

    public MediaSource? CurrentSource { get; private set; }
    public double Volume { get; private set; } = 1.0;
    public bool IsMuted { get; private set; }
    public double PlaybackRate { get; private set; } = 1.0;
    public bool IsLooping { get; private set; }
    public VideoStretch Stretch { get; private set; } = VideoStretch.Uniform;
    public MediaTrack? SelectedTrack { get; private set; }
    public bool IsDisposed { get; private set; }
    public Bitmap? SimulatedSnapshot { get; set; }
    public GpuSurface? AttachedVideoSurface { get; private set; }
    public GpuInteropFeature? AttachedGpuInterop { get; private set; }
    public int FrameTickCount { get; private set; }

    public IReadOnlyList<string> CommandLog => _commandLog;

    public override void AttachVideoSurface(GpuSurface? surface, GpuInteropFeature? interop)
    {
        AttachedVideoSurface = surface;
        AttachedGpuInterop = interop;
        _commandLog.Add(surface is null ? "DetachSurface" : "AttachSurface");
    }

    public override void OnFrameTick(TimeSpan timestamp)
    {
        if (IsDisposed) return;
        FrameTickCount++;
    }

    /// <summary>向已绑定的自绘合成表面提交一帧模拟视频位图（用于无头/软件合成像素级测试，#339）。</summary>
    public void SimulateVideoFrame(Bitmap frame, Action? onConsumed = null)
    {
        if (frame is null) throw new ArgumentNullException(nameof(frame));
        SimulatedSnapshot = frame;
        AttachedVideoSurface?.PresentSoftwareFrame(frame, onConsumed);
    }

    public override void Open(MediaSource source)
    {
        if (IsDisposed) return;
        DisposeOwnedDataSource();
        CurrentSource = source;
        _position = TimeSpan.Zero;
        _commandLog.Add($"Open:{source}");
        if (_autoReadyOnOpen)
        {
            SimulateReady(_duration, _videoSize);
        }
    }

    public void SimulateReady(TimeSpan duration, MediaVideoSize videoSize = default)
    {
        _duration = duration;
        _events.OnDurationChanged(duration);
        if (Kind == MediaKind.Video && !videoSize.IsEmpty)
        {
            _videoSize = videoSize;
            _events.OnVideoSizeChanged(videoSize);
        }
        _state = MediaPlaybackState.Ready;
        _events.OnStateChanged(MediaPlaybackState.Ready);
    }

    public void SimulateBuffering(bool isBuffering, double progress)
    {
        _events.OnBufferingChanged(isBuffering, progress);
        if (isBuffering && _state == MediaPlaybackState.Playing)
        {
            _state = MediaPlaybackState.Buffering;
            _events.OnStateChanged(MediaPlaybackState.Buffering);
        }
        else if (!isBuffering && _state == MediaPlaybackState.Buffering)
        {
            _state = MediaPlaybackState.Playing;
            _events.OnStateChanged(MediaPlaybackState.Playing);
        }
    }

    public void SimulateTracks(IReadOnlyList<MediaTrack> tracks) => _events.OnTracksChanged(tracks);

    public void SimulateError(MediaErrorCode code, string message)
    {
        _state = MediaPlaybackState.Error;
        _events.OnError(code, message);
    }

    /// <summary>推进模拟时钟，按 <see cref="PlaybackRate"/> 计算新进度并触发播放结束或循环。</summary>
    public void Advance(TimeSpan wallDelta)
    {
        if (IsDisposed || _state != MediaPlaybackState.Playing || wallDelta <= TimeSpan.Zero) return;
        var next = _position + TimeSpan.FromTicks((long)(wallDelta.Ticks * PlaybackRate));
        if (_duration > TimeSpan.Zero && next >= _duration)
        {
            if (IsLooping)
            {
                _position = TimeSpan.FromTicks(next.Ticks % _duration.Ticks);
                _events.OnPositionChanged(_position, _duration);
            }
            else
            {
                _position = _duration;
                _state = MediaPlaybackState.Completed;
                _events.OnPositionChanged(_position, _duration);
                _events.OnCompleted();
            }
            return;
        }
        _position = next;
        _events.OnPositionChanged(_position, _duration);
    }

    public override void Play()
    {
        _commandLog.Add("Play");
        if (_state == MediaPlaybackState.Completed) _position = TimeSpan.Zero;
        _state = MediaPlaybackState.Playing;
        _events.OnStateChanged(MediaPlaybackState.Playing);
    }

    public override void Pause()
    {
        _commandLog.Add("Pause");
        _state = MediaPlaybackState.Paused;
        _events.OnStateChanged(MediaPlaybackState.Paused);
    }

    public override void Stop()
    {
        _commandLog.Add("Stop");
        _position = TimeSpan.Zero;
        _state = MediaPlaybackState.Stopped;
        _events.OnPositionChanged(_position, _duration);
        _events.OnStateChanged(MediaPlaybackState.Stopped);
    }

    public override void Seek(TimeSpan position)
    {
        _commandLog.Add($"Seek:{(int)position.TotalMilliseconds}");
        _position = position;
        _events.OnPositionChanged(_position, _duration);
    }

    public override void SetVolume(double volume)
    {
        Volume = volume;
        _commandLog.Add($"Volume:{volume:0.00}");
    }

    public override void SetMuted(bool muted)
    {
        IsMuted = muted;
        _commandLog.Add($"Muted:{muted}");
    }

    public override void SetPlaybackRate(double rate)
    {
        PlaybackRate = rate;
        _commandLog.Add($"Rate:{rate:0.00}");
    }

    public override void SetLooping(bool looping)
    {
        IsLooping = looping;
        _commandLog.Add($"Loop:{looping}");
    }

    public override void SetVideoStretch(VideoStretch stretch)
    {
        Stretch = stretch;
        _commandLog.Add($"Stretch:{stretch}");
    }

    public override void SelectTrack(MediaTrack track)
    {
        SelectedTrack = track;
        _commandLog.Add($"Track:{track.Id}");
    }

    public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct) =>
        Task.FromResult(SimulatedSnapshot);

    void DisposeOwnedDataSource()
    {
        var prev = CurrentSource;
        if (prev is { Kind: MediaSourceKind.DataSource, OwnsDataSource: true, DataSource: { } ds })
        {
            try { ds.Dispose(); } catch { }
        }
    }

    public override void Dispose()
    {
        if (IsDisposed) return;
        IsDisposed = true;
        DisposeOwnedDataSource();
        _commandLog.Add("Dispose");
    }
}
