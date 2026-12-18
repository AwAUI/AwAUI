using System;
using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland;

public sealed unsafe partial class WaylandWindow
{
    WindowBackdrop _requestedBackdrop;
    WindowBackdrop _backdrop;
    double _backdropCornerRadius;
    Thickness _frameShadowInsets;
    PixelRect? _windowGeometry;
    bool _opaqueRegionSet;
    (PixelRect Bounds, int Radius, WaylandBlurProtocol Protocol)? _appliedGeometry;

    public override WindowBackdrop Backdrop => _backdrop;
    public override Thickness FrameShadowInsets => _frameShadowInsets;

    void PostBackdrop(WindowBackdrop backdrop) => _platform.Dispatcher.Post(() => SetBackdrop(backdrop));

    public override bool SetBackdrop(WindowBackdrop backdrop)
    {
        if (_closed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostBackdrop(backdrop);
            return true;
        }
        _requestedBackdrop = backdrop;
        UpdateBackdrop();
        return _backdrop == backdrop;
    }

    internal void OnBlurCapabilitiesChanged()
    {
        if (_closed || _requestedBackdrop == WindowBackdrop.None) return;
        var previous = _backdrop;
        UpdateBackdrop();
        if (_backdrop != previous) (Events as IWindowLifecycleEvents)?.OnBackdropChanged(_backdrop);
    }

    void UpdateBackdrop()
    {
        var next = _platform.SupportsBackgroundBlur ? _requestedBackdrop : WindowBackdrop.None;
        if (_backdrop == next && (_appliedGeometry?.Protocol ?? WaylandBlurProtocol.None) == BlurProtocol) return;
        _backdrop = next;
        _pending |= SurfaceChanges.Geometry;
    }

    WaylandBlurProtocol BlurProtocol => WaylandWindowChromeLogic.ResolveBlurProtocol(
        _backdrop, _platform.SupportsExtBackgroundBlur, _platform.KdeBlurManager != IntPtr.Zero);

    void PostBackdropCornerRadius(double radius) => _platform.Dispatcher.Post(() => SetBackdropCornerRadius(radius));

    public override bool SetBackdropCornerRadius(double radius)
    {
        if (!double.IsFinite(radius) || radius < 0) throw new ArgumentOutOfRangeException(nameof(radius));
        if (_closed) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostBackdropCornerRadius(radius);
            return true;
        }
        if (radius == _backdropCornerRadius) return true;
        _backdropCornerRadius = radius;
        if (_backdrop != WindowBackdrop.None) _pending |= SurfaceChanges.Geometry;
        return true;
    }

    void PostFrameShadowInsets(Thickness insets) => _platform.Dispatcher.Post(() => SetFrameShadowInsets(insets));

    public override bool SetFrameShadowInsets(Thickness insets)
    {
        if (_closed || _xdgSurface == IntPtr.Zero) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostFrameShadowInsets(insets);
            return true;
        }
        if (_frameShadowInsets == insets) return true;
        _frameShadowInsets = insets;
        _pending |= SurfaceChanges.Geometry;
        return true;
    }

    // xdg_surface 未设置几何时，合成器会把所有子表面也计入窗口边界。
    // 首次挂接时固定主窗口的范围，避免隐藏或移出裁剪区的子表面改变窗口原点。
    internal void RequestSubsurfaceCommit()
    {
        if (_xdgSurface != IntPtr.Zero && !_windowGeometry.HasValue) _pending |= SurfaceChanges.Geometry;
        RequestSurfaceCommit();
    }

    // 输入区域、窗口几何与背景模糊均使用逻辑坐标。只改变 buffer_scale 不需要重建区域。
    void ApplyGeometry()
    {
        var (x, y, w, h) = WaylandWindowChromeLogic.ComputeWindowGeometry(_clientSize, _frameShadowInsets);
        var bounds = new PixelRect(x, y, w, h);
        var protocol = BlurProtocol;
        int radius = protocol == WaylandBlurProtocol.None ? 0
            : (int)Math.Min(Math.Min(w, h) / 2, Math.Round(_backdropCornerRadius, MidpointRounding.AwayFromZero));
        if (_xdgSurface != IntPtr.Zero && _windowGeometry != bounds &&
            (_windowGeometry.HasValue || _frameShadowInsets != default || _nativeViewHost is { ActiveSlotCount: > 0 }))
        {
            MarshalVoid(_xdgSurface, XDG_SURFACE_SET_WINDOW_GEOMETRY, WlArgument.FromInt(x),
                WlArgument.FromInt(y), WlArgument.FromInt(w), WlArgument.FromInt(h));
            _windowGeometry = bounds;
            RequestSurfaceCommit();
        }

        if (_appliedGeometry == (bounds, radius, protocol)) return;
        if (protocol == WaylandBlurProtocol.None)
        {
            bool restore = _opaqueRegionSet || _extBackgroundEffectSurface != IntPtr.Zero || _kdeBlur != IntPtr.Zero;
            ReleaseBackgroundBlur();
            if (restore) RequestSurfaceCommit();
            if (restore && !_transparentBackground)
            {
                IntPtr opaque = CreateRegion(bounds, 0);
                MarshalVoid(_wlSurface, WL_SURFACE_SET_OPAQUE_REGION, WlArgument.FromPointer(opaque));
                if (opaque != IntPtr.Zero) MarshalDestroy(opaque, WL_REGION_DESTROY);
                _opaqueRegionSet = opaque != IntPtr.Zero;
            }
        }
        else
        {
            if (_opaqueRegionSet)
            {
                MarshalVoid(_wlSurface, WL_SURFACE_SET_OPAQUE_REGION, WlArgument.FromPointer(IntPtr.Zero));
                _opaqueRegionSet = false;
                RequestSurfaceCommit();
            }
            if (!ApplyBlur(protocol, bounds, radius))
            {
                _pending |= SurfaceChanges.Geometry;
                return;
            }
            RequestSurfaceCommit();
        }
        _appliedGeometry = (bounds, radius, protocol);
    }

    IntPtr CreateRegion(PixelRect bounds, int radius)
    {
        IntPtr region = MarshalConstructor(_platform.Compositor, WL_COMPOSITOR_CREATE_REGION,
            WlProtocols.WlRegion, wl_proxy_get_version(_platform.Compositor));
        if (region == IntPtr.Zero) return IntPtr.Zero;
        if (radius == 0) AddRect(region, bounds);
        else
            foreach (var rect in WaylandWindowChromeLogic.RoundedRegion(bounds, radius))
                AddRect(region, rect);
        return region;
    }

    static void AddRect(IntPtr region, PixelRect rect) =>
        MarshalVoid(region, WL_REGION_ADD, WlArgument.FromInt(rect.X), WlArgument.FromInt(rect.Y),
            WlArgument.FromInt(rect.Width), WlArgument.FromInt(rect.Height));

    void ReleaseBackgroundBlur()
    {
        if (_extBackgroundEffectSurface != IntPtr.Zero)
        {
            MarshalDestroy(_extBackgroundEffectSurface, EXT_BACKGROUND_EFFECT_SURFACE_V1_DESTROY);
            _extBackgroundEffectSurface = IntPtr.Zero;
        }
        if (_kdeBlur != IntPtr.Zero)
        {
            if (_platform.KdeBlurManager != IntPtr.Zero && _wlSurface != IntPtr.Zero)
                MarshalVoid(_platform.KdeBlurManager, ORG_KDE_KWIN_BLUR_MANAGER_UNSET, WlArgument.FromPointer(_wlSurface));
            MarshalDestroy(_kdeBlur, ORG_KDE_KWIN_BLUR_RELEASE);
            _kdeBlur = IntPtr.Zero;
        }
    }

    bool ApplyBlur(WaylandBlurProtocol protocol, PixelRect bounds, int radius)
    {
        IntPtr region = CreateRegion(bounds, radius);
        if (region == IntPtr.Zero) return false;
        try
        {
            if (protocol == WaylandBlurProtocol.ExtBackgroundEffectV1)
            {
                if (_kdeBlur != IntPtr.Zero) ReleaseBackgroundBlur();
                if (_extBackgroundEffectSurface == IntPtr.Zero)
                {
                    _extBackgroundEffectSurface = MarshalConstructor(
                        _platform.ExtBackgroundEffectManager,
                        EXT_BACKGROUND_EFFECT_MANAGER_V1_GET_BACKGROUND_EFFECT,
                        WlProtocols.ExtBackgroundEffectSurfaceV1,
                        wl_proxy_get_version(_platform.ExtBackgroundEffectManager),
                        default,
                        WlArgument.FromPointer(_wlSurface));
                }
                if (_extBackgroundEffectSurface == IntPtr.Zero) return false;
                MarshalVoid(_extBackgroundEffectSurface, EXT_BACKGROUND_EFFECT_SURFACE_V1_SET_BLUR_REGION,
                    WlArgument.FromPointer(region));
            }
            else if (protocol == WaylandBlurProtocol.KdeKwinBlur)
            {
                if (_extBackgroundEffectSurface != IntPtr.Zero) ReleaseBackgroundBlur();
                if (_kdeBlur == IntPtr.Zero)
                {
                    _kdeBlur = MarshalConstructor(
                        _platform.KdeBlurManager,
                        ORG_KDE_KWIN_BLUR_MANAGER_CREATE,
                        WlProtocols.OrgKdeKwinBlur,
                        wl_proxy_get_version(_platform.KdeBlurManager),
                        default,
                        WlArgument.FromPointer(_wlSurface));
                }
                if (_kdeBlur == IntPtr.Zero) return false;
                MarshalVoid(_kdeBlur, ORG_KDE_KWIN_BLUR_SET_REGION, WlArgument.FromPointer(region));
                MarshalVoid(_kdeBlur, ORG_KDE_KWIN_BLUR_COMMIT);
            }
        }
        finally
        {
            if (region != IntPtr.Zero) MarshalDestroy(region, WL_REGION_DESTROY);
        }
        return true;
    }
}
