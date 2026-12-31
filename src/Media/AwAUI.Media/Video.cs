using System;
using AwAUI.Graphics;
using AwAUI.UI;

namespace AwAUI.Media;

/// <summary>
/// 声明式跨平台视频播放组件（design/32，D58/D59）：
/// 组合 <see cref="NativeViewHost"/> 承载全平台硬件视频表面，并提供可选的非重叠底部自绘控制条（<see cref="ShowControls"/>），
/// 彻底避免视频画面与控制条之间的 Airspace 遮挡问题。
/// </summary>
public sealed class Video : Component
{
    readonly State<int> _uiRevision = new(0);
    MediaController? _ownedController;
    MediaController? _boundController;
    NativeViewHostElement? _hostElement;
    GpuViewportElement? _compositedViewport;

    MediaSource? _lastOpenedSource;
    bool _autoPlayIssuedForSource;
    double? _lastVolume;
    bool? _lastMuted;
    double? _lastPlaybackRate;
    bool? _lastLoop;
    VideoStretch? _lastStretch;
    Bitmap? _lastPoster;
    long _lastRenderedSecond = -1;
    int _lastRenderedPermille = -1;

    // ------------------------------------------------------------ 布局与外观 Props

    public string? Id { get; set; }
    public ClassValue Class { get; set; }
    public StyleValue Style { get; set; }
    public float? Width { get; set; }
    public float? Height { get; set; }
    public Role Role { get; set; }
    public string? AriaLabel { get; set; }
    public int? TabIndex { get; set; }
    public bool SuppressNativeView { get; set; }

    // ------------------------------------------------------------ 媒体 Props

    /// <summary>外部命令式控制器；省略时组件自动创建并释放内部控制器。</summary>
    public MediaController? Controller { get; set; }

    /// <summary>未传入外部 <see cref="Controller"/> 时使用的创建期配置。</summary>
    public MediaCreationOptions? CreationOptions { get; set; }

    /// <summary>显式指定后端（优先级高于窗口特性与 <see cref="MediaRegistry.DefaultBackend"/>，常用于测试）。</summary>
    public MediaBackend? Backend { get; set; }

    /// <summary>声明式媒体源；变更时自动调用 <see cref="MediaController.Open(MediaSource)"/>。</summary>
    public MediaSource? Source { get; set; }

    /// <summary>是否在加载新源后自动开始播放。</summary>
    public bool AutoPlay { get; set; }

    /// <summary>是否循环播放。</summary>
    public bool? Loop { get; set; }

    /// <summary>是否静音。</summary>
    public bool? Muted { get; set; }

    /// <summary>音量（0.0 ~ 1.0）。</summary>
    public double? Volume { get; set; }

    /// <summary>倍速（0.25 ~ 4.0）。</summary>
    public double? PlaybackRate { get; set; }

    /// <summary>视频画面缩放模式（默认 <see cref="VideoStretch.Uniform"/>）。</summary>
    public VideoStretch? Stretch { get; set; }

    /// <summary>视频尚未播放时展示的封面位图。</summary>
    public Bitmap? Poster { get; set; }

    /// <summary>是否在视频下方渲染内置自绘控制条（非重叠布局，零 Airspace 冲突）。</summary>
    public bool ShowControls { get; set; }

    /// <summary>
    /// 视频画面呈现模式（默认跟随 <see cref="CreationOptions"/> / <see cref="MediaPresentationMode.NativeOverlay"/>）。
    /// 设为 <see cref="MediaPresentationMode.Composited"/>（或 <see cref="MediaPresentationMode.HeadlessOrSoftware"/>）
    /// 时进入自绘合成管线，支持视频上方叠加任意 UI 元素、圆角裁剪、透明度与纯软件渲染（#339）。
    /// </summary>
    public MediaPresentationMode? PresentationMode { get; set; }

    /// <summary>
    /// 自绘合成模式（<see cref="MediaPresentationMode.Composited"/>）下直接叠加在视频画面之上的子元素（字幕、标注、弹幕、悬浮控件等）。
    /// </summary>
    public NodeList Children { get; set; } = new();

    /// <summary>自绘合成模式下每帧新位图到达时的可选回调（供 <c>DrawingSurface</c> 等自定义消费）。</summary>
    public Action<Bitmap>? OnVideoFrame { get; set; }

    // ------------------------------------------------------------ 事件 Props

    public Action<MediaStateChangedEventArgs>? OnStateChanged { get; set; }
    public Action<MediaPositionChangedEventArgs>? OnPositionChanged { get; set; }
    public Action<TimeSpan>? OnDurationChanged { get; set; }
    public Action<MediaBufferingChangedEventArgs>? OnBufferingChanged { get; set; }
    public Action<MediaVideoSizeChangedEventArgs>? OnVideoSizeChanged { get; set; }
    public Action<MediaTracksChangedEventArgs>? OnTracksChanged { get; set; }
    public Action? OnCompleted { get; set; }
    public Action<MediaErrorEventArgs>? OnError { get; set; }

    /// <summary>当前生效的控制器（外部传入或内部托管）。</summary>
    public MediaController EffectiveController => EnsureBoundController();

    MediaPresentationMode EffectivePresentationMode =>
        PresentationMode
        ?? Controller?.PresentationMode
        ?? CreationOptions?.PresentationMode
        ?? MediaPresentationMode.NativeOverlay;

    protected override Node Build()
    {
        _ = _uiRevision.Value;
        var controller = EnsureBoundController();
        SyncDeclarativeProps(controller);

        if (EffectivePresentationMode is MediaPresentationMode.Composited or MediaPresentationMode.HeadlessOrSoftware)
            return BuildComposited(controller);

        var nativeHost = new NativeViewHost
        {
            Class = "aw-video-surface",
            Width = ShowControls ? null : Width,
            Height = ShowControls ? null : Height,
            Style = ShowControls ? "flex:1;width:100%;min-height:0;background:#000000;" : Style,
            Id = ShowControls ? null : Id,
            Role = ShowControls ? Role.None : Role,
            AriaLabel = ShowControls ? null : AriaLabel,
            TabIndex = ShowControls ? null : TabIndex,
            Handle = controller.CurrentHandle,
            Snapshot = controller.EffectiveSnapshot,
            SuppressNativeView = SuppressNativeView,
            OnHostChanged = HandleHostChanged,
        };

        if (!ShowControls)
        {
            nativeHost.Class = ClassValue.Cx("aw-video", (Class.Text, !Class.IsEmpty));
            return nativeHost;
        }

        var container = new Div
        {
            Id = Id,
            Class = ClassValue.Cx("aw-video-container", (Class.Text, !Class.IsEmpty)),
            Role = Role == Role.None ? Role.Region : Role,
            AriaLabel = AriaLabel ?? "Video player",
            TabIndex = TabIndex,
            Style = BuildContainerStyle(),
        };
        container.Children.Add(nativeHost);
        container.Children.Add(MediaControlsBar.Build(controller, compact: true));
        return container;
    }

    Node BuildComposited(MediaController controller)
    {
        string objectFit = (Stretch ?? controller.Stretch) switch
        {
            VideoStretch.UniformToFill => "cover",
            VideoStretch.Fill => "fill",
            VideoStretch.None => "none",
            _ => "contain",
        };
        bool hasOverlays = Children.Count > 0;
        bool needWrapper = ShowControls || hasOverlays;
        string viewportStyle = hasOverlays
            ? $"display:block;position:absolute;inset:0;width:100%;height:100%;object-fit:{objectFit};background:#000000;"
            : (ShowControls
                ? $"display:block;flex:1;width:100%;min-height:0;object-fit:{objectFit};background:#000000;"
                : AppendObjectFitStyle(Style.Text, objectFit));

        var viewport = new GpuViewport
        {
            Class = needWrapper ? "aw-video-surface" : ClassValue.Cx("aw-video aw-video-composited", (Class.Text, !Class.IsEmpty)),
            Id = needWrapper ? null : Id,
            Role = needWrapper ? Role.None : Role,
            AriaLabel = needWrapper ? null : AriaLabel,
            TabIndex = needWrapper ? null : TabIndex,
            Width = needWrapper ? null : Width,
            Height = needWrapper ? null : Height,
            Style = viewportStyle,
            ContinuousRendering = controller.State is MediaPlaybackState.Opening or MediaPlaybackState.Playing or MediaPlaybackState.Buffering,
            OnInteropReady = HandleCompositedReady,
            OnRenderTick = HandleCompositedTick,
            OnResourcesInvalidated = HandleCompositedResourcesInvalidated,
        };

        if (!needWrapper)
            return viewport;

        Node stage;
        if (hasOverlays)
        {
            var stageDiv = new Div
            {
                Class = "aw-video-stage",
                Style = ShowControls
                    ? "position:relative;flex:1;width:100%;min-height:0;overflow:hidden;background:#000000;"
                    : BuildStageStyle(),
                Id = ShowControls ? null : Id,
                Role = ShowControls ? Role.None : (Role == Role.None ? Role.Region : Role),
                AriaLabel = ShowControls ? null : (AriaLabel ?? "Video player"),
                TabIndex = ShowControls ? null : TabIndex,
            };
            stageDiv.Children.Add(viewport);
            var overlayLayer = new Div
            {
                Class = "aw-video-overlay",
                Style = "position:absolute;inset:0;",
            };
            for (int i = 0; i < Children.Count; i++)
                overlayLayer.Children.Add(Children[i]);
            stageDiv.Children.Add(overlayLayer);
            stage = stageDiv;
        }
        else
        {
            stage = viewport;
        }

        if (!ShowControls)
        {
            if (stage is Div d)
                d.Class = ClassValue.Cx("aw-video aw-video-composited", (Class.Text, !Class.IsEmpty));
            return stage;
        }

        var container = new Div
        {
            Id = Id,
            Class = ClassValue.Cx("aw-video-container aw-video-composited", (Class.Text, !Class.IsEmpty)),
            Role = Role == Role.None ? Role.Region : Role,
            AriaLabel = AriaLabel ?? "Video player",
            TabIndex = TabIndex,
            Style = BuildContainerStyle(),
        };
        container.Children.Add(stage);
        container.Children.Add(MediaControlsBar.Build(controller, compact: true));
        return container;
    }

    static string AppendObjectFitStyle(string? style, string objectFit)
    {
        string prefix = $"display:block;object-fit:{objectFit};background:#000000;";
        return string.IsNullOrEmpty(style) ? prefix : prefix + style;
    }

    string BuildStageStyle()
    {
        string? extra = Style.Text;
        string baseStyle = "position:relative;overflow:hidden;background:#000000;";
        if (Width is float w) baseStyle += $"width:{w.ToString(System.Globalization.CultureInfo.InvariantCulture)}px;";
        if (Height is float h) baseStyle += $"height:{h.ToString(System.Globalization.CultureInfo.InvariantCulture)}px;";
        return string.IsNullOrEmpty(extra) ? baseStyle : baseStyle + extra;
    }

    string BuildContainerStyle()
    {
        string? extra = Style.Text;
        string baseStyle = "display:flex;flex-direction:column;background:#000000;overflow:hidden;";
        if (Width is float w) baseStyle += $"width:{w.ToString(System.Globalization.CultureInfo.InvariantCulture)}px;";
        if (Height is float h) baseStyle += $"height:{h.ToString(System.Globalization.CultureInfo.InvariantCulture)}px;";
        return string.IsNullOrEmpty(extra) ? baseStyle : baseStyle + extra;
    }

    protected override void OnUnmount()
    {
        if (_boundController is { } ctrl)
        {
            if (_hostElement is { } host) ctrl.DetachHost(host);
            if (_compositedViewport is { } vp) ctrl.DetachCompositedSurface(vp);
        }
        _hostElement = null;
        _compositedViewport = null;
        UnbindController();
        if (_ownedController is not null)
        {
            _ownedController.Dispose();
            _ownedController = null;
        }
    }

    protected override bool PropsEqual(Component other)
    {
        if (other is not Video o) return false;
        return string.Equals(Id, o.Id, StringComparison.Ordinal)
            && Class.Equals(o.Class)
            && Style.Equals(o.Style)
            && Width == o.Width
            && Height == o.Height
            && Role == o.Role
            && string.Equals(AriaLabel, o.AriaLabel, StringComparison.Ordinal)
            && TabIndex == o.TabIndex
            && SuppressNativeView == o.SuppressNativeView
            && ReferenceEquals(Controller, o.Controller)
            && ReferenceEquals(CreationOptions, o.CreationOptions)
            && ReferenceEquals(Backend, o.Backend)
            && Equals(Source, o.Source)
            && AutoPlay == o.AutoPlay
            && Loop == o.Loop
            && Muted == o.Muted
            && Volume == o.Volume
            && PlaybackRate == o.PlaybackRate
            && Stretch == o.Stretch
            && ReferenceEquals(Poster, o.Poster)
            && ShowControls == o.ShowControls
            && PresentationMode == o.PresentationMode
            && Children.Count == 0 && o.Children.Count == 0
            && Equals(OnVideoFrame, o.OnVideoFrame)
            && Equals(OnStateChanged, o.OnStateChanged)
            && Equals(OnPositionChanged, o.OnPositionChanged)
            && Equals(OnDurationChanged, o.OnDurationChanged)
            && Equals(OnBufferingChanged, o.OnBufferingChanged)
            && Equals(OnVideoSizeChanged, o.OnVideoSizeChanged)
            && Equals(OnTracksChanged, o.OnTracksChanged)
            && Equals(OnCompleted, o.OnCompleted)
            && Equals(OnError, o.OnError);
    }

    protected override void AdoptProps(Component other)
    {
        var o = (Video)other;
        Id = o.Id;
        Class = o.Class;
        Style = o.Style;
        Width = o.Width;
        Height = o.Height;
        Role = o.Role;
        AriaLabel = o.AriaLabel;
        TabIndex = o.TabIndex;
        SuppressNativeView = o.SuppressNativeView;
        Controller = o.Controller;
        CreationOptions = o.CreationOptions;
        Backend = o.Backend;
        Source = o.Source;
        AutoPlay = o.AutoPlay;
        Loop = o.Loop;
        Muted = o.Muted;
        Volume = o.Volume;
        PlaybackRate = o.PlaybackRate;
        Stretch = o.Stretch;
        Poster = o.Poster;
        ShowControls = o.ShowControls;
        PresentationMode = o.PresentationMode;
        Children = o.Children;
        OnVideoFrame = o.OnVideoFrame;
        OnStateChanged = o.OnStateChanged;
        OnPositionChanged = o.OnPositionChanged;
        OnDurationChanged = o.OnDurationChanged;
        OnBufferingChanged = o.OnBufferingChanged;
        OnVideoSizeChanged = o.OnVideoSizeChanged;
        OnTracksChanged = o.OnTracksChanged;
        OnCompleted = o.OnCompleted;
        OnError = o.OnError;
    }

    MediaController EnsureBoundController()
    {
        MediaController desired;
        if (Controller is not null)
        {
            desired = Controller;
        }
        else
        {
            if (_ownedController is null)
            {
                var opts = CreationOptions?.Clone() ?? new MediaCreationOptions();
                if (PresentationMode is { } pm) opts.PresentationMode = pm;
                _ownedController = new MediaController(MediaKind.Video, opts);
            }
            desired = _ownedController;
        }

        if (ReferenceEquals(_boundController, desired)) return desired;

        if (_boundController is { } prev)
        {
            if (_hostElement is { } host) prev.DetachHost(host);
            if (_compositedViewport is { } vp) prev.DetachCompositedSurface(vp);
            UnbindController();
            if (ReferenceEquals(prev, _ownedController) && !ReferenceEquals(desired, _ownedController))
            {
                _ownedController.Dispose();
                _ownedController = null;
            }
        }

        _boundController = desired;
        _lastOpenedSource = desired.Source;
        _autoPlayIssuedForSource = desired.Source is not null;
        _lastVolume = null;
        _lastMuted = null;
        _lastPlaybackRate = null;
        _lastLoop = null;
        _lastStretch = null;
        _lastPoster = null;
        BindControllerEvents(desired);

        if (_hostElement is { Root.Host: { } uiHost } currentHost)
        {
            desired.AttachHost(currentHost, uiHost, Backend);
        }
        return desired;
    }

    void SyncDeclarativeProps(MediaController controller)
    {
        if (Volume is double v && _lastVolume != v) { _lastVolume = v; controller.Volume = v; }
        if (Muted is bool m && _lastMuted != m) { _lastMuted = m; controller.IsMuted = m; }
        if (PlaybackRate is double r && _lastPlaybackRate != r) { _lastPlaybackRate = r; controller.PlaybackRate = r; }
        if (Loop is bool l && _lastLoop != l) { _lastLoop = l; controller.IsLooping = l; }
        if (Stretch is VideoStretch s && _lastStretch != s) { _lastStretch = s; controller.Stretch = s; }
        if (!ReferenceEquals(_lastPoster, Poster)) { _lastPoster = Poster; controller.Poster = Poster; }

        if (Source is not null && !Equals(_lastOpenedSource, Source))
        {
            _lastOpenedSource = Source;
            _autoPlayIssuedForSource = false;
            controller.Open(Source);
        }

        if (AutoPlay && Source is not null && !_autoPlayIssuedForSource)
        {
            _autoPlayIssuedForSource = true;
            controller.Play();
        }
    }

    void HandleCompositedReady(GpuViewportReadyEventArgs args)
    {
        var controller = EnsureBoundController();
        _compositedViewport = args.Element;
        controller.AttachCompositedSurface(args.Element, args.Surface, args.Interop, args.Element.Root?.Host, Backend);
    }

    void HandleCompositedTick(GpuViewportFrameEventArgs args)
    {
        _boundController?.DispatchFrameTick(args.Timestamp);
    }

    void HandleCompositedResourcesInvalidated()
    {
        _boundController?.NotifyGpuResourcesInvalidated();
    }

    void HandleHostChanged(NativeViewHostElement element, UIHost? uiHost)
    {
        var controller = EnsureBoundController();
        if (uiHost is not null)
        {
            _hostElement = element;
            controller.AttachHost(element, uiHost, Backend);
        }
        else
        {
            controller.DetachHost(element);
            if (ReferenceEquals(_hostElement, element)) _hostElement = null;
        }
    }

    void BindControllerEvents(MediaController c)
    {
        c.StateChanged += HandleStateChanged;
        c.PositionChanged += HandlePositionChanged;
        c.DurationChanged += HandleDurationChanged;
        c.BufferingChanged += HandleBufferingChanged;
        c.VideoSizeChanged += HandleVideoSizeChanged;
        c.TracksChanged += HandleTracksChanged;
        c.Completed += HandleCompleted;
        c.ErrorOccurred += HandleError;
        c.VideoFrameAvailable += HandleVideoFrame;
    }

    void UnbindController()
    {
        var c = _boundController;
        if (c is null) return;
        _boundController = null;
        c.StateChanged -= HandleStateChanged;
        c.PositionChanged -= HandlePositionChanged;
        c.DurationChanged -= HandleDurationChanged;
        c.BufferingChanged -= HandleBufferingChanged;
        c.VideoSizeChanged -= HandleVideoSizeChanged;
        c.TracksChanged -= HandleTracksChanged;
        c.Completed -= HandleCompleted;
        c.ErrorOccurred -= HandleError;
        c.VideoFrameAvailable -= HandleVideoFrame;
    }

    void BumpControlsIfShown()
    {
        if (ShowControls && IsMounted) _uiRevision.Value++;
    }

    void HandleStateChanged(MediaStateChangedEventArgs e)
    {
        if ((ShowControls || EffectivePresentationMode != MediaPresentationMode.NativeOverlay) && IsMounted)
            _uiRevision.Value++;
        OnStateChanged?.Invoke(e);
    }

    void HandleVideoFrame(Bitmap frame) => OnVideoFrame?.Invoke(frame);

    void HandlePositionChanged(MediaPositionChangedEventArgs e)
    {
        if (ShowControls && IsMounted)
        {
            long sec = e.Position <= TimeSpan.Zero ? 0 : (long)Math.Floor(e.Position.TotalSeconds);
            int permille = MediaControlsBar.ComputeProgressPermille(e.Position, e.Duration);
            if (sec != _lastRenderedSecond || permille != _lastRenderedPermille)
            {
                _lastRenderedSecond = sec;
                _lastRenderedPermille = permille;
                _uiRevision.Value++;
            }
        }
        OnPositionChanged?.Invoke(e);
    }
    void HandleDurationChanged(TimeSpan d) { BumpControlsIfShown(); OnDurationChanged?.Invoke(d); }
    void HandleBufferingChanged(MediaBufferingChangedEventArgs e) => OnBufferingChanged?.Invoke(e);
    void HandleVideoSizeChanged(MediaVideoSizeChangedEventArgs e) => OnVideoSizeChanged?.Invoke(e);
    void HandleTracksChanged(MediaTracksChangedEventArgs e) => OnTracksChanged?.Invoke(e);
    void HandleCompleted() { BumpControlsIfShown(); OnCompleted?.Invoke(); }
    void HandleError(MediaErrorEventArgs e) { BumpControlsIfShown(); OnError?.Invoke(e); }
}
