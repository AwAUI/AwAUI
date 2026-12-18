using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Linux.Shared;
using AwAUI.Platform;
using AwAUI.Wayland;
using static AwAUI.Wayland.WaylandNative;
using static AwAUI.WebView.Linux.Interop.WebKitGtkNative;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

/// <summary>一个嵌入的 WPE 视图只使用父窗口的 Wayland 连接，不创建额外的 xdg_toplevel。</summary>
internal sealed unsafe partial class WpeView : IWaylandEmbeddedView
{
    readonly WaylandWindow _window;
    readonly WaylandNativeViewHostManager _host;
    readonly Dictionary<IntPtr, Buffer> _buffers = new();
    GCHandle _self;
    IntPtr* _listeners;
    IntPtr _view;
    IntPtr _toplevel;
    IntPtr _viewport;
    IntPtr _frame;
    Buffer? _pending;
    PixelSize _logicalSize;
    PixelSize _attachedSize;
    double _scale;
    WaylandSubsurfaceGeometry _geometry;
    NativeViewLayout _layout;
    WpeViewport? _crop;
    bool _focused;
    bool _disposed;
    bool _reportedDmaBuf;
    bool _reportedShm;

    public IntPtr Surface { get; private set; }

    internal WpeView(WaylandWindow window)
    {
        _window = window;
        _host = (WaylandNativeViewHostManager)window.GetFeature<NativeViewHostManager>()!;
        var platform = window.HostPlatform;
        try
        {
            Surface = MarshalConstructor(platform.Compositor, WL_COMPOSITOR_CREATE_SURFACE,
                WlProtocols.WlSurface, wl_proxy_get_version(platform.Compositor));
            if (Surface == IntPtr.Zero) throw new InvalidOperationException("wl_compositor.create_surface failed.");
            _viewport = _host.Backend.CreateViewport(Surface);
            IntPtr region = MarshalConstructor(platform.Compositor, WL_COMPOSITOR_CREATE_REGION,
                WlProtocols.WlRegion, wl_proxy_get_version(platform.Compositor));
            if (region == IntPtr.Zero) throw new InvalidOperationException("wl_compositor.create_region failed.");
            MarshalVoid(Surface, WL_SURFACE_SET_INPUT_REGION, WlArgument.FromPointer(region));
            MarshalDestroy(region, WL_REGION_DESTROY);

            _self = GCHandle.Alloc(this);
            _listeners = (IntPtr*)NativeMemory.Alloc(4, (nuint)sizeof(IntPtr));
            _listeners[0] = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, uint, void>)&FrameDone;
            _listeners[1] = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, void>)&Buffer.Created;
            _listeners[2] = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&Buffer.Failed;
            _listeners[3] = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&Buffer.Released;
            platform.EnsureDmaBuf();
            _host.Register(this);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal IntPtr CreateWebView(bool incognito)
    {
        IntPtr web = WpeDisplay.CreateWebView(incognito);
        if (web == IntPtr.Zero) return IntPtr.Zero;
        _view = webkit_web_view_get_wpe_view(web);
        if (_view != IntPtr.Zero) _toplevel = wpe_view_get_toplevel(_view);
        if (_toplevel == IntPtr.Zero)
        {
            _view = IntPtr.Zero;
            g_object_unref(web);
            throw new WebViewInitializationException(WebViewFailureReason.NativeHostUnsupported, "WPE could not create the embedded view.");
        }
        wpe_view_set_visible(_view, 0);
        WpeDisplay.Attach(_view, this);
        _window.OutputChanged += UpdateScreen;
        UpdateScreen();
        return web;
    }

    void UpdateScreen()
    {
        if (_window.CurrentOutput is { } output)
            WpeDisplay.SetScreen(_toplevel, output);
    }

    public void SetLayout(in NativeViewLayout layout, in WaylandSubsurfaceGeometry geometry)
    {
        if (_disposed) return;
        bool wasVisible = _geometry.IsVisible;
        _geometry = geometry;
        _layout = layout;
        if (_focused && geometry.IsVisible) _inputMethod?.NotifyCaretChanged();
        if (!geometry.IsVisible)
        {
            SetFocus(false);
            if (wasVisible) wpe_view_set_visible(_view, 0);
            // 隐藏的子表面可能永远收不到 frame，不能因此阻塞网页。release 仍由合成器决定。
            if (_frame != IntPtr.Zero) FinishFrame();
            return;
        }

        var size = WaylandGeometry.LogicalToPixelSize(layout.Bounds.Size, 1);
        double scale = _viewport != IntPtr.Zero && double.IsFinite(layout.RenderScale) && layout.RenderScale > 0
            ? layout.RenderScale : 1;
        if (_scale != scale)
        {
            _scale = scale;
            wpe_toplevel_scale_changed(_toplevel, scale);
        }
        if (size != _logicalSize)
        {
            _logicalSize = size;
            wpe_toplevel_resized(_toplevel, size.Width, size.Height);
            wpe_view_resized(_view, size.Width, size.Height);
        }
        if (!wasVisible) wpe_view_set_visible(_view, 1);

        // 拖动分隔条或跨屏时，旧缓冲区与新布局短暂共存。只按实际附着的像素尺寸裁剪。
        if (UpdateViewport(_attachedSize))
            MarshalVoid(Surface, WL_SURFACE_COMMIT);
    }

    bool UpdateViewport(PixelSize pixels)
    {
        if (_viewport == IntPtr.Zero || pixels.Width <= 0 || pixels.Height <= 0) return false;
        var crop = WpeViewport.Compute(_layout, _geometry, pixels);
        if (_crop == crop) return false;
        MarshalVoid(_viewport, WP_VIEWPORT_SET_SOURCE, WlArgument.FromFixed(crop.X), WlArgument.FromFixed(crop.Y),
            WlArgument.FromFixed(crop.Width), WlArgument.FromFixed(crop.Height));
        MarshalVoid(_viewport, WP_VIEWPORT_SET_DESTINATION, WlArgument.FromInt(crop.DestinationWidth), WlArgument.FromInt(crop.DestinationHeight));
        _crop = crop;
        return true;
    }

    internal bool Render(IntPtr buffer, Rectangle* damage, uint count)
    {
        if (_disposed || !_geometry.IsVisible || _window.IsClosed) return false;
        if (_pending is not null) FinishFrame();
        if (!_buffers.TryGetValue(buffer, out var slot))
        {
            slot = new Buffer(this, buffer);
            _buffers.Add(buffer, slot);
        }
        if (slot.Busy) return false;

        _pending = slot;
        g_object_ref(buffer);
        try
        {
            slot.Prepare(damage, count);
            return true;
        }
        catch
        {
            _pending = null;
            g_object_unref(buffer);
            throw;
        }
    }

    void Present(Buffer slot, IntPtr wlBuffer, PixelSize size, PixelRect damage)
    {
        if (_pending != slot) return;
        if (!_geometry.IsVisible || wlBuffer == IntPtr.Zero)
        {
            FinishFrame();
            return;
        }
        bool resized = _attachedSize != size;
        _attachedSize = size;
        if (UpdateViewport(size) || resized || damage.IsEmpty) damage = new PixelRect(0, 0, size.Width, size.Height);

        _frame = MarshalConstructor(Surface, WL_SURFACE_FRAME, WlProtocols.WlCallback, wl_proxy_get_version(Surface));
        if (_frame == IntPtr.Zero || wl_proxy_add_listener(_frame, _listeners, GCHandle.ToIntPtr(_self)) != 0)
        {
            CancelCallback();
            FinishFrame();
            return;
        }

        slot.Busy = true;
        MarshalVoid(Surface, WL_SURFACE_ATTACH, WlArgument.FromPointer(wlBuffer), WlArgument.FromInt(0), WlArgument.FromInt(0));
        if (wl_proxy_get_version(Surface) >= 4)
            MarshalVoid(Surface, WL_SURFACE_DAMAGE_BUFFER, WlArgument.FromInt(damage.X), WlArgument.FromInt(damage.Y),
                WlArgument.FromInt(damage.Width), WlArgument.FromInt(damage.Height));
        else
            MarshalVoid(Surface, WL_SURFACE_DAMAGE, default, default, WlArgument.FromInt(int.MaxValue), WlArgument.FromInt(int.MaxValue));
        MarshalVoid(Surface, WL_SURFACE_COMMIT);
    }

    void CancelCallback()
    {
        if (_frame == IntPtr.Zero) return;
        wl_proxy_destroy(_frame);
        _frame = IntPtr.Zero;
    }

    void FinishFrame()
    {
        var slot = _pending;
        if (slot is null) return;
        _pending = null;
        bool submitted = _frame != IntPtr.Zero;
        CancelCallback();
        // 一些合成器会先 release 后 frame。独立持有待呈现帧的引用，不能用 Busy 判断是否提交过。
        if (!submitted) wpe_view_buffer_released(_view, slot.Handle);
        wpe_view_buffer_rendered(_view, slot.Handle);
        g_object_unref(slot.Handle);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void FrameDone(IntPtr data, IntPtr callback, uint time)
    {
        if (GCHandle.FromIntPtr(data).Target is WpeView view && view._frame == callback) view.FinishFrame();
    }

    internal static void LogFailure(string message) => LinuxDiagnosticsLog.Write("WPE", message);

    public void Dispose()
    {
        if (_disposed) return;
        SetFocus(false);
        _disposed = true;
        CancelFileChooser();
        _host.Unregister(this);
        CancelCallback();
        if (_view != IntPtr.Zero)
        {
            _window.OutputChanged -= UpdateScreen;
            WpeDisplay.RemoveScreen(_toplevel);
            WpeDisplay.Detach(_view);
            wpe_view_set_visible(_view, 0);
        }
        if (_pending is { } pending) g_object_unref(pending.Handle);
        _pending = null;
        foreach (var slot in _buffers.Values) slot.Detach();
        _buffers.Clear();
        if (_viewport != IntPtr.Zero) _host.Backend.DestroyViewport(_viewport);
        if (Surface != IntPtr.Zero) MarshalDestroy(Surface, WL_SURFACE_DESTROY);
        Surface = IntPtr.Zero;
        NativeMemory.Free(_listeners);
        if (_self.IsAllocated) _self.Free();
    }
}

/// <summary>以 24.8 定点坐标计算裁剪端点，确保舍入后仍在缓冲区内。</summary>
internal readonly record struct WpeViewport(int X, int Y, int Width, int Height, int DestinationWidth, int DestinationHeight)
{
    internal static WpeViewport Compute(in NativeViewLayout layout, in WaylandSubsurfaceGeometry geometry, PixelSize pixels)
    {
        if (!geometry.IsClipped)
            return new(-256, -256, -256, -256, geometry.Width, geometry.Height);

        int maxX = checked(pixels.Width * 256);
        int maxY = checked(pixels.Height * 256);
        double sx = maxX / (double)layout.Bounds.Width;
        double sy = maxY / (double)layout.Bounds.Height;
        int x = Math.Clamp((int)Math.Round(geometry.SourceX * sx), 0, maxX - 1);
        int y = Math.Clamp((int)Math.Round(geometry.SourceY * sy), 0, maxY - 1);
        int right = Math.Clamp((int)Math.Round((geometry.SourceX + geometry.SourceWidth) * sx), x + 1, maxX);
        int bottom = Math.Clamp((int)Math.Round((geometry.SourceY + geometry.SourceHeight) * sy), y + 1, maxY);
        return new(x, y, right - x, bottom - y, geometry.Width, geometry.Height);
    }
}
