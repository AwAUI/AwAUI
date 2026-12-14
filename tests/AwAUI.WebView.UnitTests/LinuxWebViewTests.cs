using AwAUI;
using AwAUI.Graphics;
using AwAUI.Linux.Gtk;
using AwAUI.Linux.Gtk.Interop;
using AwAUI.Platform;
using AwAUI.WebView.Linux;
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
    public void Cairo_snapshot_converter_maps_argb32_and_rgb24_pixels()
    {
        // Little-endian ARGB32 内存字节序 B,G,R,A（预乘）；转换到 AwAUI 预乘 RGBA8888。
        byte[] argbLe = [10, 20, 30, 255];
        using (var bmp = CairoSnapshotConverter.Convert(1, 1, 4, CairoSnapshotConverter.CairoFormatArgb32, argbLe, littleEndian: true))
        {
            Assert.NotNull(bmp);
            var row = bmp!.GetRow(0);
            Assert.Equal(30, row[0]);
            Assert.Equal(20, row[1]);
            Assert.Equal(10, row[2]);
            Assert.Equal(255, row[3]);
        }

        // Big-endian ARGB32 字节序 A,R,G,B。
        byte[] argbBe = [200, 30, 20, 10];
        using (var bmp = CairoSnapshotConverter.Convert(1, 1, 4, CairoSnapshotConverter.CairoFormatArgb32, argbBe, littleEndian: false))
        {
            Assert.NotNull(bmp);
            var row = bmp!.GetRow(0);
            Assert.Equal(30, row[0]);
            Assert.Equal(20, row[1]);
            Assert.Equal(10, row[2]);
            Assert.Equal(200, row[3]);
        }

        // RGB24 强制不透明，并忽略行尾 padding / 4th 字节。
        byte[] rgb24 = [1, 2, 3, 99];
        using (var bmp = CairoSnapshotConverter.Convert(1, 1, 4, CairoSnapshotConverter.CairoFormatRgb24, rgb24, littleEndian: true))
        {
            Assert.NotNull(bmp);
            var row = bmp!.GetRow(0);
            Assert.Equal(3, row[0]);
            Assert.Equal(2, row[1]);
            Assert.Equal(1, row[2]);
            Assert.Equal(255, row[3]);
        }

        Assert.Null(CairoSnapshotConverter.Convert(0, 1, 4, 0, argbLe, true));
        Assert.Null(CairoSnapshotConverter.Convert(1, 1, 4, 99, argbLe, true));
        Assert.Null(CairoSnapshotConverter.Convert(2, 1, 4, 0, argbLe, true));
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

    [Fact]
    public void Linux_backend_advertises_snapshot_capture_capability()
    {
        Assert.True(new AwAUI.WebView.Linux.LinuxWebViewBackend().Capabilities.HasFlag(AwAUI.WebView.WebViewCapabilities.SnapshotCapture));
    }
}
