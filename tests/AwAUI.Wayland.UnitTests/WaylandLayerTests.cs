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

    [Theory]
    [InlineData(DesktopAnchor.Left | DesktopAnchor.Right, 0, 40, true, false)]
    [InlineData(DesktopAnchor.Top | DesktopAnchor.Left | DesktopAnchor.Right, 0, 40, true, false)]
    [InlineData(DesktopAnchor.Bottom | DesktopAnchor.Left | DesktopAnchor.Right, 0, 40, true, false)]
    [InlineData(DesktopAnchor.Top | DesktopAnchor.Bottom, 300, 0, false, true)]
    [InlineData(DesktopAnchor.Top | DesktopAnchor.Bottom | DesktopAnchor.Left, 300, 0, false, true)]
    [InlineData(DesktopAnchor.Top | DesktopAnchor.Bottom | DesktopAnchor.Right, 300, 0, false, true)]
    [InlineData(DesktopAnchor.Top | DesktopAnchor.Bottom | DesktopAnchor.Left | DesktopAnchor.Right, 0, 0, true, true)]
    public void Opposing_edge_anchors_send_zero_protocol_size_along_stretched_axes(
        DesktopAnchor anchor, int expectedWidth, int expectedHeight, bool fillH, bool fillV)
    {
        var options = new DesktopLayerOptions { Anchor = anchor };
        var state = WaylandWindow.LayerState.Create(options, false, 4, new Size(300, 40));
        Assert.Equal(new PixelSize(expectedWidth, expectedHeight), state.Size);
        Assert.Equal(fillH, state.FillHorizontal);
        Assert.Equal(fillV, state.FillVertical);

        var initialUpdate = state.ComputeUpdate(applied: null, state.Layer, surfaceVersion: 4);
        Assert.True(initialUpdate.SendInitialProperties);
        Assert.True(initialUpdate.SendSize);
    }

    [Theory]
    [InlineData(DesktopAnchor.None)]
    [InlineData(DesktopAnchor.Top)]
    [InlineData(DesktopAnchor.Bottom)]
    [InlineData(DesktopAnchor.Left)]
    [InlineData(DesktopAnchor.Right)]
    [InlineData(DesktopAnchor.Top | DesktopAnchor.Left)]
    [InlineData(DesktopAnchor.Top | DesktopAnchor.Right)]
    [InlineData(DesktopAnchor.Bottom | DesktopAnchor.Left)]
    [InlineData(DesktopAnchor.Bottom | DesktopAnchor.Right)]
    public void Non_opposing_anchors_never_send_zero_size(DesktopAnchor anchor)
    {
        var options = new DesktopLayerOptions { Anchor = anchor, FillAnchoredAxes = true };
        var normal = WaylandWindow.LayerState.Create(options, false, 4, new Size(300, 40));
        Assert.Equal(new PixelSize(300, 40), normal.Size);
        Assert.False(normal.FillHorizontal);
        Assert.False(normal.FillVertical);

        var zeroInput = WaylandWindow.LayerState.Create(options, false, 4, new Size(0, 0));
        Assert.Equal(new PixelSize(1, 1), zeroInput.Size);
        Assert.True(zeroInput.Size.Width > 0 && zeroInput.Size.Height > 0);
    }

    [Fact]
    public void All_anchor_bitmasks_obey_layer_shell_zero_size_protocol_invariant()
    {
        const DesktopAnchor horizontal = DesktopAnchor.Left | DesktopAnchor.Right;
        const DesktopAnchor vertical = DesktopAnchor.Top | DesktopAnchor.Bottom;

        for (int mask = 0; mask <= 15; mask++)
        {
            var anchor = (DesktopAnchor)mask;
            bool hasOpposingH = (anchor & horizontal) == horizontal;
            bool hasOpposingV = (anchor & vertical) == vertical;

            foreach (bool fill in new[] { true, false })
            {
                foreach (var size in new[] { new Size(800, 40), new Size(0, 0) })
                {
                    var state = WaylandWindow.LayerState.Create(
                        new DesktopLayerOptions { Anchor = anchor, FillAnchoredAxes = fill },
                        canActivate: false, version: 4, size);

                    Assert.Equal(fill && hasOpposingH, state.Size.Width == 0);
                    Assert.Equal(fill && hasOpposingV, state.Size.Height == 0);
                    if (!hasOpposingH) Assert.True(state.Size.Width >= 1);
                    if (!hasOpposingV) Assert.True(state.Size.Height >= 1);
                }
            }
        }
    }

    [Fact]
    public void FillAnchoredAxes_false_keeps_fixed_positive_size_even_with_opposing_anchors()
    {
        var options = new DesktopLayerOptions
        {
            Anchor = DesktopAnchor.Top | DesktopAnchor.Bottom | DesktopAnchor.Left | DesktopAnchor.Right,
            FillAnchoredAxes = false,
        };
        var state = WaylandWindow.LayerState.Create(options, false, 4, new Size(800, 40));
        Assert.Equal(new PixelSize(800, 40), state.Size);
        Assert.False(state.FillHorizontal);
        Assert.False(state.FillVertical);
    }

    [Theory]
    [InlineData(1920u, 40u, 800f, 40f, 1920f, 40f)]
    [InlineData(1920u, 1080u, 800f, 600f, 1920f, 1080f)]
    [InlineData(0u, 0u, 800f, 40f, 800f, 40f)]
    [InlineData(1920u, 0u, 800f, 40f, 1920f, 40f)]
    [InlineData(0u, 52u, 1920f, 40f, 1920f, 52f)]
    public void Layer_configure_adopts_non_zero_dimensions_and_preserves_client_size_on_zero(
        uint configureWidth, uint configureHeight,
        float currentWidth, float currentHeight,
        float expectedWidth, float expectedHeight)
    {
        var resolved = WaylandWindow.LayerState.ResolveConfigureSize(
            configureWidth, configureHeight, new Size(currentWidth, currentHeight));
        Assert.Equal(new Size(expectedWidth, expectedHeight), resolved);
    }

    [Fact]
    public void Layer_configure_updates_client_and_surface_size_without_freezing_stretched_protocol_size()
    {
        var options = new DesktopLayerOptions
        {
            Layer = DesktopLayer.Overlay,
            Anchor = DesktopAnchor.Top | DesktopAnchor.Left | DesktopAnchor.Right,
        };
        var clientSize = new Size(800, 40);
        var state = WaylandWindow.LayerState.Create(options, false, 4, clientSize);
        using var surface = new WaylandSurface(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
            WaylandGeometry.LogicalToPixelSize(clientSize, 1.5), 1.5);
        WaylandWindow.LayerState? applied = null;

        // Initial apply sends set_size(0, 40)
        var first = state.ComputeUpdate(applied, state.Layer, 4);
        Assert.True(first.SendInitialProperties);
        Assert.True(first.SendSize);
        Assert.Equal(new PixelSize(0, 40), state.Size);
        applied = state;

        // Compositor configures stretched width 1920x40 -> client size & surface resize
        var resized = new List<Size>();
        var configured = WaylandWindow.LayerState.ResolveConfigureSize(1920, 40, clientSize);
        if (configured != clientSize)
        {
            clientSize = configured;
            surface.UpdateSize(WaylandGeometry.LogicalToPixelSize(clientSize, 1.5), 1.5);
            resized.Add(clientSize);
        }
        Assert.Equal(new Size(1920, 40), clientSize);
        Assert.Equal(new PixelSize(2880, 60), surface.Size);
        Assert.Equal([new Size(1920, 40)], resized);

        // Unchanged layer state does not re-send set_size
        Assert.False(state.ComputeUpdate(applied, state.Layer, 4).Any);

        // Layer change (e.g. Topmost toggle) updates layer only and never freezes width to 1920
        var lowered = state with { Layer = DesktopLayer.Bottom };
        var layerOnly = lowered.ComputeUpdate(applied, state.Layer, 4);
        Assert.True(layerOnly.SendLayer);
        Assert.False(layerOnly.SendSize);
        Assert.Equal(new PixelSize(0, 40), lowered.Size);
        applied = lowered;

        // Output rebind / hide+show resets applied state -> re-sends set_size(0, 40)
        var rebind = lowered.ComputeUpdate(applied: null, lowered.Layer, 4);
        Assert.True(rebind.SendInitialProperties);
        Assert.True(rebind.SendSize);
        Assert.Equal(new PixelSize(0, 40), lowered.Size);

        // Subsequent configure with 0x0 preserves configured client size and does not resize
        var zeroConfigured = WaylandWindow.LayerState.ResolveConfigureSize(0, 0, clientSize);
        Assert.Equal(clientSize, zeroConfigured);
    }

    [Fact]
    public void SetClientSize_on_stretched_layer_updates_fixed_axis_while_preserving_stretched_axis()
    {
        var options = new DesktopLayerOptions
        {
            Anchor = DesktopAnchor.Top | DesktopAnchor.Left | DesktopAnchor.Right,
        };
        var state = WaylandWindow.LayerState.Create(options, false, 4, new Size(800, 40));
        var configuredClientSize = new Size(1920, 40);
        WaylandWindow.LayerState? applied = state;

        // Changing height updates client height and protocol height while keeping stretched width 0
        var nextClientSize = state.ResolveClientSizeUpdate(new Size(500, 56), configuredClientSize);
        Assert.Equal(new Size(1920, 56), nextClientSize);
        var nextState = state.WithClientSize(nextClientSize);
        Assert.Equal(new PixelSize(0, 56), nextState.Size);
        var update = nextState.ComputeUpdate(applied, state.Layer, 4);
        Assert.True(update.SendSize);
        Assert.False(update.SendInitialProperties);

        // Attempting to change only the stretched width is a no-op
        var widthOnly = nextState.ResolveClientSizeUpdate(new Size(640, 56), nextClientSize);
        Assert.Equal(new Size(1920, 56), widthOnly);
        Assert.Equal(nextState, nextState.WithClientSize(widthOnly));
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
