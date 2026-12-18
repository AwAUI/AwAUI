using System;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Platform;
using static AwAUI.Linux.Gtk.Interop.GtkNative;

namespace AwAUI.Linux.Gtk;

public sealed unsafe partial class GtkWindow
{
    WindowInputRegion? _inputRegion;
    bool _inputRegionChanged;

    public override WindowCapabilities Capabilities =>
        WindowCapabilities.HideWithoutDestroy | (SupportsInputRegion ? WindowCapabilities.InputRegion : WindowCapabilities.None);

    void PostInputRegion(WindowInputRegion? region) => _platform.Dispatcher.Post(() => SetInputRegion(region));

    public override bool SetInputRegion(WindowInputRegion? region)
    {
        if (_closed || !SupportsInputRegion) return false;
        if (!_platform.Dispatcher.CheckAccess())
        {
            PostInputRegion(region);
            return true;
        }
        if (Equals(_inputRegion, region)) return true;
        _inputRegion = region;
        if (!_inputRegionChanged && IsVisible) gtk_widget_queue_draw(_drawingArea);
        _inputRegionChanged = true;
        return true;
    }

    // GTK 会在映射和重新布局时更新自身的输入形状，因此等 DrawingArea 完成分配后再转换坐标。
    void ApplyInputRegion()
    {
        bool v4 = ApiVersion == GtkApiVersion.Gtk4;
        IntPtr surface = v4 ? gtk_native_get_surface(_gtkWindow) : gtk_widget_get_window(_gtkWindow);
        if (surface == IntPtr.Zero) return;
        IntPtr region = IntPtr.Zero;
        try
        {
            if (_inputRegion is { } input)
            {
                Point offset;
                if (v4)
                {
                    Point zero = default;
                    double tx, ty;
                    if (gtk_widget_compute_point(_drawingArea, _gtkWindow, &zero, &offset) == 0) return;
                    gtk_native_get_surface_transform(_gtkWindow, &tx, &ty);
                    offset += new Point((float)tx, (float)ty);
                }
                else
                {
                    int x, y;
                    if (gtk_widget_translate_coordinates(_drawingArea, _gtkWindow, 0, 0, &x, &y) == 0) return;
                    offset = new Point(x, y);
                }

                region = cairo_region_create();
                if (region == IntPtr.Zero) return;
                foreach (var rect in input.Rectangles)
                {
                    var bounds = PixelRect.RoundOut(new Rect(rect.X + offset.X, rect.Y + offset.Y, rect.Width, rect.Height));
                    if (!bounds.IsEmpty && cairo_region_union_rectangle(region, &bounds) != 0) return;
                }
            }
            if (v4) gdk_surface_set_input_region(surface, region);
            else gdk_window_input_shape_combine_region(surface, region, 0, 0);
            _inputRegionChanged = false;
        }
        finally
        {
            if (region != IntPtr.Zero) cairo_region_destroy(region);
        }
    }
}
