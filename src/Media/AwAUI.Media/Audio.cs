using System;
using AwAUI.UI;

namespace AwAUI.Media;

/// <summary>
/// 声明式跨平台音频播放组件（design/32，D58）：
/// 无需平台原生视图宿主；<see cref="ShowControls"/> 为 true 时渲染纯 AwAUI 自绘音频播放器控制条，
/// 为 false 时作为不可见逻辑节点运行（适合背景音乐、音效或自定义控制界面）。
/// </summary>
public sealed class Audio : Component
{
    readonly State<int> _uiRevision = new(0);
    MediaController? _ownedController;
    MediaController? _boundController;

    MediaSource? _lastOpenedSource;
    bool _autoPlayIssuedForSource;
    double? _lastVolume;
    bool? _lastMuted;
    double? _lastPlaybackRate;
    bool? _lastLoop;
    long _lastRenderedSecond = -1;
    int _lastRenderedPermille = -1;

    // ------------------------------------------------------------ 布局与外观 Props

    public string? Id { get; set; }
    public ClassValue Class { get; set; }
    public StyleValue Style { get; set; }
    public Role Role { get; set; }
    public string? AriaLabel { get; set; }

    // ------------------------------------------------------------ 媒体 Props

    /// <summary>外部命令式控制器；省略时组件自动创建并管理一个内部音频控制器。</summary>
    public MediaController? Controller { get; set; }

    /// <summary>未传入外部 <see cref="Controller"/> 时使用的创建期配置。</summary>
    public MediaCreationOptions? CreationOptions { get; set; }

    /// <summary>显式指定后端（常用于单元测试或自定义音频引擎）。</summary>
    public MediaBackend? Backend { get; set; }

    /// <summary>声明式音频源。</summary>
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

    /// <summary>是否显示自带纯 AwAUI 自绘音频播放器控制条（默认 true）。</summary>
    public bool ShowControls { get; set; } = true;

    /// <summary>控制条展示的曲目标题（可选）。</summary>
    public string? Title { get; set; }

    /// <summary>控制条展示的艺术家/副标题（可选）。</summary>
    public string? Artist { get; set; }

    // ------------------------------------------------------------ 事件 Props

    public Action<MediaStateChangedEventArgs>? OnStateChanged { get; set; }
    public Action<MediaPositionChangedEventArgs>? OnPositionChanged { get; set; }
    public Action<TimeSpan>? OnDurationChanged { get; set; }
    public Action<MediaBufferingChangedEventArgs>? OnBufferingChanged { get; set; }
    public Action<MediaTracksChangedEventArgs>? OnTracksChanged { get; set; }
    public Action? OnCompleted { get; set; }
    public Action<MediaErrorEventArgs>? OnError { get; set; }

    /// <summary>当前生效的音频控制器。</summary>
    public MediaController EffectiveController => EnsureBoundController();

    protected override void OnMount()
    {
        var controller = EnsureBoundController();
        controller.AttachBackend(Backend, Root?.Host);
        SyncDeclarativeProps(controller);
    }

    protected override Node Build()
    {
        _ = _uiRevision.Value;
        var controller = EnsureBoundController();
        if (IsMounted)
        {
            controller.AttachBackend(Backend, Root?.Host);
            SyncDeclarativeProps(controller);
        }

        if (!ShowControls)
        {
            return new Div
            {
                Id = Id,
                Class = ClassValue.Cx("aw-audio aw-audio-hidden", (Class.Text, !Class.IsEmpty)),
                Style = "display:none;",
            };
        }

        var wrapper = new Div
        {
            Id = Id,
            Class = ClassValue.Cx("aw-audio-player", (Class.Text, !Class.IsEmpty)),
            Role = Role == Role.None ? Role.Region : Role,
            AriaLabel = AriaLabel ?? (string.IsNullOrEmpty(Title) ? "Audio player" : $"Audio player: {Title}"),
            Style = Style,
        };
        wrapper.Children.Add(MediaControlsBar.Build(controller, Title, Artist, compact: false));
        return wrapper;
    }

    protected override void OnUnmount()
    {
        var bound = _boundController;
        UnbindController();
        if (bound is not null && ReferenceEquals(bound, _ownedController))
        {
            var policy = CreationOptions?.DetachPolicy ?? MediaDetachPolicy.DisposeOnDetach;
            if (policy == MediaDetachPolicy.PauseAndKeepAlive)
            {
                bound.Pause();
            }
            else if (policy == MediaDetachPolicy.DisposeOnDetach)
            {
                _ownedController.Dispose();
                _ownedController = null;
            }
        }
    }

    protected override bool PropsEqual(Component other)
    {
        if (other is not Audio o) return false;
        return string.Equals(Id, o.Id, StringComparison.Ordinal)
            && Class.Equals(o.Class)
            && Style.Equals(o.Style)
            && Role == o.Role
            && string.Equals(AriaLabel, o.AriaLabel, StringComparison.Ordinal)
            && ReferenceEquals(Controller, o.Controller)
            && ReferenceEquals(CreationOptions, o.CreationOptions)
            && ReferenceEquals(Backend, o.Backend)
            && Equals(Source, o.Source)
            && AutoPlay == o.AutoPlay
            && Loop == o.Loop
            && Muted == o.Muted
            && Volume == o.Volume
            && PlaybackRate == o.PlaybackRate
            && ShowControls == o.ShowControls
            && string.Equals(Title, o.Title, StringComparison.Ordinal)
            && string.Equals(Artist, o.Artist, StringComparison.Ordinal)
            && Equals(OnStateChanged, o.OnStateChanged)
            && Equals(OnPositionChanged, o.OnPositionChanged)
            && Equals(OnDurationChanged, o.OnDurationChanged)
            && Equals(OnBufferingChanged, o.OnBufferingChanged)
            && Equals(OnTracksChanged, o.OnTracksChanged)
            && Equals(OnCompleted, o.OnCompleted)
            && Equals(OnError, o.OnError);
    }

    protected override void AdoptProps(Component other)
    {
        var o = (Audio)other;
        Id = o.Id;
        Class = o.Class;
        Style = o.Style;
        Role = o.Role;
        AriaLabel = o.AriaLabel;
        Controller = o.Controller;
        CreationOptions = o.CreationOptions;
        Backend = o.Backend;
        Source = o.Source;
        AutoPlay = o.AutoPlay;
        Loop = o.Loop;
        Muted = o.Muted;
        Volume = o.Volume;
        PlaybackRate = o.PlaybackRate;
        ShowControls = o.ShowControls;
        Title = o.Title;
        Artist = o.Artist;
        OnStateChanged = o.OnStateChanged;
        OnPositionChanged = o.OnPositionChanged;
        OnDurationChanged = o.OnDurationChanged;
        OnBufferingChanged = o.OnBufferingChanged;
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
            _ownedController ??= new MediaController(MediaKind.Audio, CreationOptions);
            desired = _ownedController;
        }

        if (ReferenceEquals(_boundController, desired)) return desired;

        if (_boundController is { } prev)
        {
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
        BindControllerEvents(desired);
        return desired;
    }

    void SyncDeclarativeProps(MediaController controller)
    {
        if (Volume is double v && _lastVolume != v) { _lastVolume = v; controller.Volume = v; }
        if (Muted is bool m && _lastMuted != m) { _lastMuted = m; controller.IsMuted = m; }
        if (PlaybackRate is double r && _lastPlaybackRate != r) { _lastPlaybackRate = r; controller.PlaybackRate = r; }
        if (Loop is bool l && _lastLoop != l) { _lastLoop = l; controller.IsLooping = l; }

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

    void BindControllerEvents(MediaController c)
    {
        c.StateChanged += HandleStateChanged;
        c.PositionChanged += HandlePositionChanged;
        c.DurationChanged += HandleDurationChanged;
        c.BufferingChanged += HandleBufferingChanged;
        c.TracksChanged += HandleTracksChanged;
        c.Completed += HandleCompleted;
        c.ErrorOccurred += HandleError;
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
        c.TracksChanged -= HandleTracksChanged;
        c.Completed -= HandleCompleted;
        c.ErrorOccurred -= HandleError;
    }

    void BumpControlsIfShown()
    {
        if (ShowControls && IsMounted) _uiRevision.Value++;
    }

    void HandleStateChanged(MediaStateChangedEventArgs e) { BumpControlsIfShown(); OnStateChanged?.Invoke(e); }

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
    void HandleTracksChanged(MediaTracksChangedEventArgs e) => OnTracksChanged?.Invoke(e);
    void HandleCompleted() { BumpControlsIfShown(); OnCompleted?.Invoke(); }
    void HandleError(MediaErrorEventArgs e) { BumpControlsIfShown(); OnError?.Invoke(e); }
}
