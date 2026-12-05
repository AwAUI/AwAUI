using AwAUI;
using AwAUI.Linux.Gtk;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Platform;
using AwAUI.WebView.Linux.Interop;
using AwAUI.X11;
using Xunit;

namespace AwAUI.WebView.UnitTests;

public sealed class LinuxWebViewTests
{
    [Fact]
    public void X11_native_view_layout_math_scales_dpi_and_computes_clip_offset()
    {
        var layout = new NativeViewLayout(
            bounds: new Rect(10, 20, 300, 200),
            clipRect: new Rect(25, 40, 150, 100),
            clipRadius: NativeViewCornerRadius.Zero,
            zOrder: 0,
            isVisible: true,
            renderScale: 2.0);

        var frames = X11NativeViewLayoutMath.Compute(in layout);
        Assert.True(frames.IsVisible);
        Assert.Equal(new X11NativeViewLayoutMath.X11Rect(50, 80, 300, 200), frames.ClipWindow);
        Assert.Equal(new X11NativeViewLayoutMath.X11Rect(-30, -40, 600, 400), frames.ChildWindow);

        var hidden = new NativeViewLayout(new Rect(0, 0, 100, 100), Rect.Empty, NativeViewCornerRadius.Zero, 0, isVisible: false, 1.0);
        Assert.False(X11NativeViewLayoutMath.Compute(in hidden).IsVisible);
    }

    [Fact]
    public void Gtk_native_view_layout_math_computes_logical_placement()
    {
        var layout = new NativeViewLayout(
            bounds: new Rect(12.4f, 24.6f, 400, 300),
            clipRect: new Rect(12.4f, 24.6f, 200.4f, 150.2f),
            clipRadius: NativeViewCornerRadius.Zero,
            zOrder: 0,
            isVisible: true,
            renderScale: 2.0);

        var placement = GtkNativeViewLayoutMath.Compute(in layout);
        Assert.True(placement.IsVisible);
        Assert.Equal(12, placement.X);
        Assert.Equal(25, placement.Y);
        Assert.Equal(201, placement.Width);
        Assert.Equal(150, placement.Height);
    }

    [Fact]
    public void WebKitGtk_library_resolver_matches_gtk_major_version_to_prevent_symbol_conflicts()
    {
        // GTK4 宿主只匹配 WebKitGTK 6.0，绝不混载基于 GTK3 的 WebKit2GTK 4.1
        var gtk4 = WebKitGtkLibraryResolver.GetCandidateLibraries(GtkApiVersion.Gtk4);
        Assert.Equal(new[] { WebKitGtkLibraryResolver.WebKitGtk6 }, gtk4);

        // GTK3 / X11 嵌入优先 4.1 并回退 4.0，绝不混载 GTK4
        var gtk3 = WebKitGtkLibraryResolver.GetCandidateLibraries(GtkApiVersion.Gtk3);
        Assert.Equal(new[] { WebKitGtkLibraryResolver.WebKit2Gtk41, WebKitGtkLibraryResolver.WebKit2Gtk40 }, gtk3);
    }
}
