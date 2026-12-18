using AwAUI.Platform;
using static AwAUI.Wayland.WaylandNative;

namespace AwAUI.Wayland.UnitTests;

public class WaylandLayerTests
{
    [Theory]
    [InlineData(1u, true, true, 0u)]
    [InlineData(3u, true, true, 0u)]
    [InlineData(4u, false, true, 0u)]
    [InlineData(4u, true, false, 0u)]
    [InlineData(4u, true, true, 2u)]
    public void Keyboard_focus_is_opt_in_and_requires_layer_shell_v4(uint version, bool canActivate, bool onDemand, uint mode)
    {
        var options = new DesktopLayerOptions { KeyboardOnDemand = onDemand };
        var state = WaylandWindow.LayerState.Create(options, canActivate, version, new Size(640, 136));
        Assert.Equal(mode, state.KeyboardMode);
        Assert.Equal(DesktopAnchor.Top | DesktopAnchor.Left, state.Anchor);
        Assert.Equal(DesktopLayer.Overlay, state.Layer);
        Assert.Equal(-1, state.ExclusiveZone);
    }

    [Fact]
    public void Layer_size_and_margins_use_output_relative_logical_coordinates()
    {
        var options = new DesktopLayerOptions { Margin = new Thickness(0.5, -0.5, 4.75, 2.25), ExclusiveZone = 30 };
        var state = WaylandWindow.LayerState.Create(options, false, 4, new Size(201.5f, 63.25f));
        Assert.Equal(new PixelSize(202, 63), state.Size);
        Assert.Equal((1, -1, 5, 2), (state.Left, state.Top, state.Right, state.Bottom));
        var moved = state.Move(new Point(-1200.5f, 30.5f), new Point(-1280, -100));
        Assert.Equal(state with { Left = 80, Top = 131 }, moved);
        Assert.Equal(moved, moved.Move(new Point(-1200.4f, 30.7f), new Point(-1280, -100)));
    }

    [Fact]
    public unsafe void Layer_and_output_messages_match_the_negotiated_wire_versions()
    {
        var shell = WlProtocols.ZwlrLayerShellV1;
        var surface = WlProtocols.ZwlrLayerSurfaceV1;
        Assert.Equal(4, shell->version);
        Assert.Equal(4, surface->version);
        var create = shell->methods[ZWLR_LAYER_SHELL_V1_GET_LAYER_SURFACE];
        Assert.Equal("no?ous", PtrToStringUtf8(create.signature));
        Assert.True(create.types[0] == surface);
        Assert.True(create.types[1] == WlProtocols.WlSurface);
        Assert.True(create.types[2] == WlProtocols.WlOutput);
        Assert.Equal("3", PtrToStringUtf8(shell->methods[ZWLR_LAYER_SHELL_V1_DESTROY].signature));
        Assert.Equal("iiii", PtrToStringUtf8(surface->methods[ZWLR_LAYER_SURFACE_V1_SET_MARGIN].signature));
        Assert.Equal("ack_configure", PtrToStringUtf8(surface->methods[ZWLR_LAYER_SURFACE_V1_ACK_CONFIGURE].name));
        Assert.Equal("2u", PtrToStringUtf8(surface->methods[ZWLR_LAYER_SURFACE_V1_SET_LAYER].signature));
        Assert.Equal("uuu", PtrToStringUtf8(surface->events[0].signature));
        Assert.Equal("closed", PtrToStringUtf8(surface->events[1].name));
        Assert.Equal("?o", PtrToStringUtf8(WlProtocols.WlSurface->methods[WL_SURFACE_SET_INPUT_REGION].signature));
        Assert.Equal(3, WlProtocols.ZxdgOutputV1->version);
        Assert.Equal("logical_size", PtrToStringUtf8(WlProtocols.ZxdgOutputV1->events[1].name));
        Assert.Equal("2s", PtrToStringUtf8(WlProtocols.ZxdgOutputV1->events[3].signature));
    }

    [Theory]
    [InlineData(0, 15, 6)]
    [InlineData(1, 1, 1)]
    [InlineData(8, 8, 4)]
    [InlineData(57, 19, 1000)]
    [InlineData(27, 29, 0)]
    [InlineData(640, 136, 24)]
    public void Rounded_blur_rectangles_cover_each_interior_pixel_once(int width, int height, int radius)
    {
        var bounds = new PixelRect(-11, 12, width, height);
        var coverage = new int[width, height];
        int count = 0;
        foreach (var rect in WaylandWindowChromeLogic.RoundedRegion(bounds, radius))
        {
            Assert.False(rect.IsEmpty);
            Assert.Equal(rect, rect.Intersect(bounds));
            count++;
            for (int y = rect.Y; y < rect.Bottom; y++)
                for (int x = rect.X; x < rect.Right; x++)
                    coverage[x - bounds.X, y - bounds.Y]++;
        }
        int r = Math.Min(radius, Math.Min(width, height) / 2);
        Assert.InRange(count, 0, 2 * r + 1);
        if (radius == 24) Assert.True(count < radius * 2);
        for (int y = 0; y < height; y++)
        {
            double dy = Math.Max(0, r - 0.5 - Math.Min(y, height - y - 1));
            for (int x = 0; x < width; x++)
            {
                double dx = Math.Max(0, r - 0.5 - Math.Min(x, width - x - 1));
                Assert.Equal(dx * dx + dy * dy <= r * r ? 1 : 0, coverage[x, y]);
            }
        }
    }
}
