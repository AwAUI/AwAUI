using System;
using System.Runtime.InteropServices;
using System.Text;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

public sealed unsafe partial class WaylandWindow
{
    const DesktopAnchor TopLeft = DesktopAnchor.Top | DesktopAnchor.Left;
    const DesktopAnchor HorizontalEdges = DesktopAnchor.Left | DesktopAnchor.Right;
    const DesktopAnchor VerticalEdges = DesktopAnchor.Top | DesktopAnchor.Bottom;
    IntPtr _layerSurface;
    IntPtr* _layerListener;
    WaylandOutputState? _layerOutput;
    WaylandOutputState? _pendingOutput;
    WaylandOutputState? _lastLayerOutput;
    IntPtr _closeSync;
    IntPtr* _closeListener;
    DesktopLayer _boundLayer;
    DesktopLayer _raisedLayer;
    DesktopLayer _loweredLayer;
    byte[]? _layerNamespace;
    bool _outputChangeQueued;
    Point _positionBeforeOutputChange;
    uint _layerGeneration;
    LayerState _layer;
    LayerState? _appliedLayer;

    internal readonly record struct LayerStateUpdate(
        bool SendInitialProperties,
        bool SendLayer,
        bool SendSize,
        bool SendMargin)
    {
        public bool Any => SendInitialProperties || SendLayer || SendSize || SendMargin;
    }

    // 缓存实际发给合成器的整数值。拖动或布局期间同一批更新只提交最后一个位置与尺寸。
    // 对边锚定且启用自动填满的轴向 set_size 传 0，并与 configure 回报的 _clientSize 分离，
    // 避免 configure 更新客户区尺寸后再次提交时把自动填满轴冻结为固定像素。
    internal readonly record struct LayerState(
        DesktopLayer Layer, DesktopAnchor Anchor, int ExclusiveZone, uint KeyboardMode,
        int Top, int Right, int Bottom, int Left, PixelSize Size,
        bool FillHorizontal = false, bool FillVertical = false)
    {
        public static LayerState Create(DesktopLayerOptions options, bool canActivate, uint version, Size size)
        {
            var margin = options.Margin;
            bool fillHorizontal = options.FillAnchoredAxes && (options.Anchor & HorizontalEdges) == HorizontalEdges;
            bool fillVertical = options.FillAnchoredAxes && (options.Anchor & VerticalEdges) == VerticalEdges;
            return new LayerState(options.Layer, options.Anchor, options.ExclusiveZone,
                version >= 4 && canActivate && options.KeyboardOnDemand ? 2u : 0u,
                Round(margin.Top), Round(margin.Right), Round(margin.Bottom), Round(margin.Left),
                ResolveProtocolSize(size, fillHorizontal, fillVertical),
                fillHorizontal, fillVertical);
        }

        public LayerState Move(Point position, Point origin) =>
            this with { Left = Round(position.X - origin.X), Top = Round(position.Y - origin.Y) };

        public LayerState WithClientSize(Size size) =>
            this with { Size = ResolveProtocolSize(size, FillHorizontal, FillVertical) };

        public Size ResolveClientSizeUpdate(Size requested, Size current) =>
            new(FillHorizontal ? current.Width : Math.Max(1, requested.Width),
                FillVertical ? current.Height : Math.Max(1, requested.Height));

        public static Size ResolveConfigureSize(uint width, uint height, Size current) =>
            new(width > 0 ? Math.Min(width, (uint)int.MaxValue) : current.Width,
                height > 0 ? Math.Min(height, (uint)int.MaxValue) : current.Height);

        public static PixelSize ResolveProtocolSize(Size size, bool fillHorizontal, bool fillVertical)
        {
            var logical = WaylandGeometry.LogicalToPixelSize(size, 1);
            return new PixelSize(fillHorizontal ? 0 : logical.Width, fillVertical ? 0 : logical.Height);
        }

        public LayerStateUpdate ComputeUpdate(LayerState? applied, DesktopLayer boundLayer, uint surfaceVersion)
        {
            if (applied == this) return default;
            var old = applied.GetValueOrDefault();
            return new LayerStateUpdate(
                SendInitialProperties: applied is null,
                SendLayer: (applied?.Layer ?? boundLayer) != Layer && surfaceVersion >= 2,
                SendSize: applied?.Size != Size,
                SendMargin: old.Top != Top || old.Right != Right || old.Bottom != Bottom || old.Left != Left);
        }

        static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    void CreateLayerRole(WindowOptions options, DesktopLayerOptions layer, IntPtr userData)
    {
        uint version = wl_proxy_get_version(_platform.LayerShell);
        _layer = LayerState.Create(layer, options.CanActivate, version, _clientSize);
        _raisedLayer = layer.Layer == DesktopLayer.Top ? DesktopLayer.Top : DesktopLayer.Overlay;
        _loweredLayer = layer.Layer == DesktopLayer.Background ? DesktopLayer.Background : DesktopLayer.Bottom;
        _layerOutput = _platform.FindOutput(layer.Output);
        if (_layer.Anchor == TopLeft && options.Position is { } position)
        {
            _layerOutput ??= _platform.FindOutput(_platform.Screens.FromPoint(position)?.Name);
            _layer = _layer.Move(position, _layerOutput?.Origin ?? default);
        }
        _isActive = false;
        _layerNamespace = Encoding.UTF8.GetBytes((string.IsNullOrEmpty(options.AppId) ? "awaui" : options.AppId) + "\0");
        BindLayerSurface(userData);
    }

    void BindLayerSurface(IntPtr userData)
    {
        uint version = wl_proxy_get_version(_platform.LayerShell);
        _layerGeneration++;
        _boundLayer = _layer.Layer;
        _pending |= SurfaceChanges.Layer;
        fixed (byte* ns = _layerNamespace)
        {
            _layerSurface = MarshalConstructor(_platform.LayerShell, ZWLR_LAYER_SHELL_V1_GET_LAYER_SURFACE,
                WlProtocols.ZwlrLayerSurfaceV1, version, default, WlArgument.FromPointer(_wlSurface),
                WlArgument.FromPointer(_layerOutput?.Handle ?? IntPtr.Zero),
                WlArgument.FromUint((uint)_layer.Layer), WlArgument.FromPointer((IntPtr)ns));
        }
        if (_layerSurface == IntPtr.Zero)
            throw new InvalidOperationException("zwlr_layer_shell_v1.get_layer_surface failed.");

        _layerListener = AllocTable(2,
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, uint, uint, void>)&LayerConfigure,
            (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, void>)&LayerClosed);
        wl_proxy_add_listener(_layerSurface, _layerListener, userData);
    }

    void DestroyLayerRole()
    {
        if (_closeSync != IntPtr.Zero)
        {
            wl_proxy_destroy(_closeSync);
            _closeSync = IntPtr.Zero;
        }
        FreeTable(ref _closeListener);
        if (_layerSurface == IntPtr.Zero) return;
        MarshalDestroy(_layerSurface, ZWLR_LAYER_SURFACE_V1_DESTROY);
        _layerSurface = IntPtr.Zero;
        FreeTable(ref _layerListener);
    }

    void ApplyLayerState()
    {
        if (_layerSurface == IntPtr.Zero) return;
        var update = _layer.ComputeUpdate(_appliedLayer, _boundLayer, wl_proxy_get_version(_layerSurface));
        if (!update.Any) return;
        if (update.SendInitialProperties)
        {
            MarshalVoid(_layerSurface, ZWLR_LAYER_SURFACE_V1_SET_ANCHOR, WlArgument.FromUint((uint)_layer.Anchor));
            MarshalVoid(_layerSurface, ZWLR_LAYER_SURFACE_V1_SET_EXCLUSIVE_ZONE, WlArgument.FromInt(_layer.ExclusiveZone));
            MarshalVoid(_layerSurface, ZWLR_LAYER_SURFACE_V1_SET_KEYBOARD_INTERACTIVITY, WlArgument.FromUint(_layer.KeyboardMode));
        }
        if (update.SendLayer)
            MarshalVoid(_layerSurface, ZWLR_LAYER_SURFACE_V1_SET_LAYER, WlArgument.FromUint((uint)_layer.Layer));
        if (update.SendSize)
            MarshalVoid(_layerSurface, ZWLR_LAYER_SURFACE_V1_SET_SIZE,
                WlArgument.FromUint((uint)_layer.Size.Width), WlArgument.FromUint((uint)_layer.Size.Height));
        if (update.SendMargin)
            MarshalVoid(_layerSurface, ZWLR_LAYER_SURFACE_V1_SET_MARGIN,
                WlArgument.FromInt(_layer.Top), WlArgument.FromInt(_layer.Right),
                WlArgument.FromInt(_layer.Bottom), WlArgument.FromInt(_layer.Left));
        _appliedLayer = _layer;
        RequestSurfaceCommit();
    }

    WindowCapabilities LayerCapabilities =>
        WindowCapabilities.DesktopLayer | WindowCapabilities.InputRegion | WindowCapabilities.NoActivate
        | WindowCapabilities.MultipleWindows | WindowCapabilities.ClientResizing
        | WindowCapabilities.TransparentBackground | WindowCapabilities.HideWithoutDestroy
        | (_layer.Anchor == TopLeft ? WindowCapabilities.ClientPositioning : WindowCapabilities.None)
        | (wl_proxy_get_version(_layerSurface) >= 2 ? WindowCapabilities.Topmost : WindowCapabilities.None)
        | (_platform.SupportsBackgroundBlur ? WindowCapabilities.SystemBackdrop : WindowCapabilities.None);

    public override bool Topmost
    {
        get => _layerSurface != IntPtr.Zero && _layer.Layer is DesktopLayer.Top or DesktopLayer.Overlay;
        set
        {
            if (_closed) return;
            if (!_platform.Dispatcher.CheckAccess())
            {
                PostTopmost(value);
                return;
            }
            if (_layerSurface == IntPtr.Zero || Topmost == value || wl_proxy_get_version(_layerSurface) < 2) return;
            _layer = _layer with { Layer = value ? _raisedLayer : _loweredLayer };
            _pending |= SurfaceChanges.Layer;
        }
    }

    void PostTopmost(bool value) => _platform.Dispatcher.Post(() => Topmost = value);

    void PostPosition(Point position) => _platform.Dispatcher.Post(() => SetPosition(position));

    // 重建角色要等下一轮分派，但 SetPosition 已经把边距换算到目标输出。
    // 位置读写必须使用同一坐标系，FromWindow 仍返回实际承载窗口的输出。
    WaylandOutputState? PositionOutput => _outputChangeQueued ? _pendingOutput : CurrentOutput;

    public override Point Position => _layerSurface != IntPtr.Zero && _layer.Anchor == TopLeft
        ? (PositionOutput?.Origin ?? default) + new Point(_layer.Left, _layer.Top)
        : default;

    public override void SetPosition(Point position)
    {
        if (_layerSurface == IntPtr.Zero || _layer.Anchor != TopLeft) return;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostPosition(position);
            return;
        }
        var output = _platform.FindOutput(_platform.Screens.FromPoint(position)?.Name);
        var target = PositionOutput;
        if (output is not null && output != target && _platform.SupportsLayerShell)
        {
            QueueLayerOutput(output);
            target = output;
        }
        var next = _layer.Move(position, target?.Origin ?? default);
        if (_layer == next) return;
        _layer = next;
        _pending |= SurfaceChanges.Layer;
        if (!_outputChangeQueued) (Events as IWindowStateEvents)?.OnPositionChanged(Position);
    }

    /// <summary>
    /// 在 UI 线程上按屏幕名称切换分层窗口的输出，保留相对边距。null 交由合成器重新选择。
    /// 不支持分层角色或无法找到指定显示器时返回 false。
    /// </summary>
    public bool TrySetLayerOutput(string? name)
    {
        if (_closed || _layerSurface == IntPtr.Zero || !_platform.SupportsLayerShell || !_platform.Dispatcher.CheckAccess())
            return false;
        var output = _platform.FindOutput(name);
        if (name is not null && output is null) return false;
        if (output != (_outputChangeQueued ? _pendingOutput : _layerOutput)) QueueLayerOutput(output);
        return true;
    }

    // layer-shell 在 get_layer_surface 时确定输出。跨屏时创建新角色，不能复用已经分配角色的 wl_surface。
    void QueueLayerOutput(WaylandOutputState? output)
    {
        _pendingOutput = output;
        if (_outputChangeQueued) return;
        _positionBeforeOutputChange = Position;
        _outputChangeQueued = true;
        _platform.Dispatcher.Post(RebindLayerOutput);
    }

    void RebindLayerOutput()
    {
        _outputChangeQueued = false;
        if (_closed || _layerSurface == IntPtr.Zero) return;
        if (!_platform.SupportsLayerShell)
        {
            Close();
            return;
        }
        // 同一事件轮次先移出再移回时，保留原角色、交换链和已经收到的 configure。
        // 被移除或已关闭的输出即使命名目标仍是 null 也必须重新绑定。
        if (_layerOutput == _pendingOutput && (_layerOutput ?? _lastLayerOutput)?.Handle != IntPtr.Zero &&
            _closeSync == IntPtr.Zero)
        {
            _pendingOutput = null;
            if (_frameRequested) RequestFrame();
            else ScheduleInitialFrame();
            if (Position != _positionBeforeOutputChange)
                (Events as IWindowStateEvents)?.OnPositionChanged(Position);
            return;
        }
        _initial.Reset();
        _platform.DetachSurface(this);
        if (_isActive) DispatchFocusChanged(false);
        if (_closed) return;
        _surface.Rebind(IntPtr.Zero);
        ReleaseSurface();
        _enteredOutputs.Clear();
        _layerOutput = _pendingOutput;
        _pendingOutput = _lastLayerOutput = null;
        _preferredScale = 0;
        _fractionalScaleFactor = 0;
        _appliedLayer = null;
        _appliedInputRegion = null;
        _appliedGeometry = null;
        _opaqueRegionSet = false;
        _pending = SurfaceChanges.Geometry | SurfaceChanges.Input | SurfaceChanges.Commit;
        if (_layerOutput?.Handle == IntPtr.Zero) _layerOutput = null;
        try
        {
            CreateSurface();
            BindLayerSurface(GCHandle.ToIntPtr(_selfHandle));
            _platform.AttachSurface(this);
            _nativeViewHost?.Reparent(_wlSurface);
            // 屏幕缩放可用时避免先按 1x 重绘，最终仍以新表面的 preferred_scale 为准。
            double scale = _fractionalScale != IntPtr.Zero ? _layerOutput?.Scaling ?? 1 : 1;
            UpdateScaleAndResize(_clientSize, scale);
            FlushPendingState();
            if (_layer.Anchor == TopLeft) (Events as IWindowStateEvents)?.OnPositionChanged(Position);
        }
        catch
        {
            Close();
            throw;
        }
    }

    [UnmanagedCallersOnly]
    static void LayerConfigure(IntPtr data, IntPtr layer, uint serial, uint width, uint height)
    {
        if (FromUserData(data) is not { } window || window._layerSurface != layer) return;
        window.OnLayerConfigure(layer, serial, width, height);
    }

    void OnLayerConfigure(IntPtr layer, uint serial, uint width, uint height)
    {
        MarshalVoid(layer, ZWLR_LAYER_SURFACE_V1_ACK_CONFIGURE, WlArgument.FromUint(serial));
        if (_remapping || _closeSync != IntPtr.Zero) return;
        var configured = LayerState.ResolveConfigureSize(width, height, _clientSize);
        UpdateScaleAndResize(configured, _renderScale);
        if (_closed || _remapping || _closeSync != IntPtr.Zero || _layerSurface != layer) return;
        _initial.Configure();
        ScheduleInitialFrame();
    }

    [UnmanagedCallersOnly]
    static void LayerClosed(IntPtr data, IntPtr layer)
    {
        if (FromUserData(data) is not { } window || window._layerSurface != layer) return;
        window._initial.Reset();
        // 输出拔除时 closed 可能早于 registry.global_remove，甚至分属两轮事件。
        // 异步 sync 等待已发生的全局变更，期间仍处理输入，不能在协议回调中阻塞 roundtrip。
        if (window._closeSync != IntPtr.Zero) return;
        window._closeSync = MarshalConstructor(window._platform.Display, WL_DISPLAY_SYNC, WlProtocols.WlCallback, 1);
        if (window._closeSync == IntPtr.Zero)
        {
            window._platform.Dispatcher.Post(window.Close);
            return;
        }
        window._closeListener = AllocTable(1, (IntPtr)(delegate* unmanaged<IntPtr, IntPtr, uint, void>)&LayerCloseDone);
        wl_proxy_add_listener(window._closeSync, window._closeListener, data);
    }

    [UnmanagedCallersOnly]
    static void LayerCloseDone(IntPtr data, IntPtr callback, uint serial)
    {
        if (FromUserData(data) is not { } window || window._closeSync != callback) return;
        uint generation = window._layerGeneration;
        window._platform.Dispatcher.Post(() =>
        {
            if (!window._closed && !window._outputChangeQueued && window._layerGeneration == generation)
                window.Close();
        });
    }
}
