using System;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

public sealed unsafe partial class WaylandWindow
{
    [Flags]
    enum SurfaceChanges : byte
    {
        None = 0,
        Input = 1,
        Geometry = 2,
        Layer = 4,
        Constraints = 8,
        Viewport = 16,
        Commit = 32,
    }

    SurfaceChanges _pending;
    WindowInputRegion? _inputRegion, _appliedInputRegion;
    SizeConstraints _constraints, _appliedConstraints;

    public override bool SetInputRegion(WindowInputRegion? region)
    {
        if (_closed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostInputRegion(region);
            return true;
        }
        if (Equals(_inputRegion, region)) return true;
        _inputRegion = region;
        _pending |= SurfaceChanges.Input;
        return true;
    }

    void PostInputRegion(WindowInputRegion? region) => _platform.Dispatcher.Post(() => SetInputRegion(region));

    void ApplyInputRegion()
    {
        // wl_surface 使用逻辑坐标。比较取整后的并集，保留默认命中 (null) 与整窗穿透的区别。
        if (WaylandInputRegion.Equivalent(_inputRegion, _appliedInputRegion))
        {
            _appliedInputRegion = _inputRegion;
            return;
        }
        IntPtr region = IntPtr.Zero;
        if (_inputRegion is { } input)
        {
            region = MarshalConstructor(_platform.Compositor, WL_COMPOSITOR_CREATE_REGION,
                WlProtocols.WlRegion, wl_proxy_get_version(_platform.Compositor));
            if (region == IntPtr.Zero)
            {
                _pending |= SurfaceChanges.Input;
                return;
            }
            foreach (var rect in input.Rectangles)
            {
                var bounds = PixelRect.RoundOut(rect);
                if (!bounds.IsEmpty) AddRect(region, bounds);
            }
        }
        MarshalVoid(_wlSurface, WL_SURFACE_SET_INPUT_REGION, WlArgument.FromPointer(region));
        if (region != IntPtr.Zero) MarshalDestroy(region, WL_REGION_DESTROY);
        _appliedInputRegion = _inputRegion;
        RequestSurfaceCommit();
    }

    internal readonly record struct SizeConstraints(PixelSize Min, PixelSize Max)
    {
        public static SizeConstraints Create(double? minWidth, double? minHeight, double? maxWidth, double? maxHeight)
        {
            static int Limit(double? value) => value is > 0 && double.IsFinite(value.Value)
                ? (int)Math.Min(value.Value, int.MaxValue) : 0;
            static int Maximum(int min, int max) => max == 0 ? 0 : Math.Max(min, max);

            var min = new PixelSize(Limit(minWidth), Limit(minHeight));
            var max = new PixelSize(Maximum(min.Width, Limit(maxWidth)), Maximum(min.Height, Limit(maxHeight)));
            return new SizeConstraints(min, max);
        }

        public static bool Exceeds(PixelSize min, PixelSize max) =>
            (max.Width > 0 && min.Width > max.Width) || (max.Height > 0 && min.Height > max.Height);
    }

    public override void SetSizeConstraints(double? minWidth, double? minHeight, double? maxWidth, double? maxHeight)
    {
        if (_closed || _xdgToplevel == IntPtr.Zero) return;
        var constraints = SizeConstraints.Create(minWidth, minHeight, maxWidth, maxHeight);
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostConstraints(constraints);
            return;
        }
        SetConstraints(constraints);
    }

    void PostConstraints(SizeConstraints constraints) => _platform.Dispatcher.Post(() => SetConstraints(constraints));

    void SetConstraints(SizeConstraints constraints)
    {
        if (_closed || _constraints == constraints) return;
        _constraints = constraints;
        _pending |= SurfaceChanges.Constraints;
    }

    void ApplySizeConstraints()
    {
        if (_appliedConstraints == _constraints) return;
        var (min, max) = _constraints;
        var (previousMin, previousMax) = _appliedConstraints;
        // 两轴可能分别扩大和缩小。先放宽冲突的上限，避免中间状态出现 min > max。
        if (SizeConstraints.Exceeds(min, previousMax))
        {
            previousMax = SizeConstraints.Exceeds(previousMin, max) ? default : max;
            SetLimit(XDG_TOPLEVEL_SET_MAX_SIZE, previousMax);
        }
        if (previousMin != min) SetLimit(XDG_TOPLEVEL_SET_MIN_SIZE, min);
        if (previousMax != max) SetLimit(XDG_TOPLEVEL_SET_MAX_SIZE, max);
        _appliedConstraints = _constraints;
        RequestSurfaceCommit();
    }

    void SetLimit(uint request, PixelSize size) =>
        MarshalVoid(_xdgToplevel, request, WlArgument.FromInt(size.Width), WlArgument.FromInt(size.Height));

    internal void RequestSurfaceCommit() => _pending |= SurfaceChanges.Commit;

    // 属性写入只标记待比较的状态。真正发出协议请求后才需要 commit，取图失败时保留该标记。
    void ApplyPendingState()
    {
        var changes = _pending & ~SurfaceChanges.Commit;
        if (changes == SurfaceChanges.None) return;
        _pending &= SurfaceChanges.Commit;
        if ((changes & SurfaceChanges.Layer) != 0) ApplyLayerState();
        if ((changes & SurfaceChanges.Constraints) != 0) ApplySizeConstraints();
        if ((changes & SurfaceChanges.Input) != 0) ApplyInputRegion();
        if ((changes & SurfaceChanges.Geometry) != 0) ApplyGeometry();
        if ((changes & SurfaceChanges.Viewport) != 0) ApplyViewportDestination();
    }

    // 无绘制时也要提交首轮握手、子表面位置或帧回调。隐藏期间只保存最新值。
    internal void FlushPendingState()
    {
        if (_pending == SurfaceChanges.None || !IsVisible || _outputChangeQueued || _closeSync != IntPtr.Zero) return;
        ApplyPendingState();
        if ((_pending & SurfaceChanges.Commit) == 0) return;
        _surface.PrepareBufferScale(attach: false);
        _pending &= ~SurfaceChanges.Commit;
        MarshalVoid(_wlSurface, WL_SURFACE_COMMIT);
        _nativeViewHost?.OnParentCommitted();
    }
}
