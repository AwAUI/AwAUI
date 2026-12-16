using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI.Accessibility;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// <see cref="UIHost.ContentScale"/>：应用级界面缩放（浏览器 / Electron 页面缩放语义）。布局视口按倍数缩小、光栅化缩放按倍数放大，
/// 窗口坐标的输入换算到内容坐标，内容坐标的几何（输入法插入点、无障碍边界）换算回窗口坐标。
/// </summary>
public class ContentScaleTests
{
    const string Css = """
        html, body { margin: 0; }
        #fill { width: 100%; height: 20px; font-size: 13px; }
        #hit { position: absolute; left: 150px; top: 0; width: 40px; height: 20px; background: #ff0000; }
        """;

    sealed class Fixture : IDisposable
    {
        public readonly HeadlessPlatform Platform = new();
        public readonly HeadlessWindow Window;
        public readonly SoftwareRenderBackend Backend = new();
        public readonly UIHost Host;
        public readonly List<string> Log = new();

        public Fixture(Node? root = null, double windowScale = 1.0, string css = Css)
        {
            Window = (HeadlessWindow)Platform.CreateWindow(new WindowOptions { Size = new Size(400, 200) });
            if (windowScale != 1.0) Window.Resize(new Size(400, 200), windowScale);
            Host = new UIHost(Window, Backend, new TestTextEngine(), Platform.Dispatcher);
            Host.AddStyleSheet(StyleSheet.Parse(css));
            Host.Mount(root ?? new Div
            {
                Children =
                {
                    new Div { Id = "fill" },
                    new Div { Id = "hit", OnClick = e => Log.Add(FormattableString.Invariant($"click:{e.Position.X:0.#},{e.Position.Y:0.#}")) },
                },
            });
            Platform.RunFrame();
        }

        public Element ById(string id) => Host.Root.RootElement.ById(id);

        public void Click(float windowX, float windowY)
        {
            var p = new Point(windowX, windowY);
            Window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, p, PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));
            Window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, p, PointerButtons.Left, PointerButtons.None, KeyModifiers.None, TimeSpan.Zero));
        }

        public void Dispose()
        {
            Host.Dispose();
            Window.Dispose();
            Backend.Dispose();
        }
    }

    [Fact]
    public void Default_content_scale_is_identity()
    {
        using var f = new Fixture(windowScale: 2.0);
        Assert.Equal(1.0, f.Host.ContentScale);
        Assert.Equal(2.0, f.Host.EffectiveRenderScale);
        Assert.Equal(new Size(400, 200), f.Host.Pipeline.Viewport);
        Assert.Equal(2f, f.Host.Pipeline.Scale);
        Assert.Equal(400f, f.ById("fill").BoundingRect.Width, 2);
    }

    [Fact]
    public void Content_scale_shrinks_the_layout_viewport_and_raises_the_raster_scale()
    {
        using var f = new Fixture(windowScale: 2.0);
        int changed = 0;
        f.Host.ContentScaleChanged += _ => changed++;

        Assert.True(f.Host.SetContentScale(1.25));
        Assert.False(f.Host.SetContentScale(1.25));
        f.Platform.RunFrame();

        Assert.Equal(1, changed);
        Assert.Equal(1.25, f.Host.ContentScale);
        Assert.Equal(2.5, f.Host.EffectiveRenderScale, 6);
        Assert.Equal(320f, f.Host.Pipeline.Viewport.Width, 3);
        Assert.Equal(160f, f.Host.Pipeline.Viewport.Height, 3);
        Assert.Equal(2.5f, f.Host.Pipeline.Scale, 5);
        // px 值不变（13px 仍是 13 个内容像素），由更大的光栅化缩放放大
        Assert.Equal(13f, f.ById("fill").ComputedStyle!.FontSize);
        Assert.Equal(320f, f.ById("fill").BoundingRect.Width, 2);

        // 窗口改变尺寸时视口仍按倍数换算
        f.Window.Resize(new Size(500, 250), 2.0);
        f.Platform.RunFrame();
        Assert.Equal(400f, f.Host.Pipeline.Viewport.Width, 3);
        Assert.Equal(200f, f.Host.Pipeline.Viewport.Height, 3);

        f.Host.ContentScale = 1.0;
        f.Platform.RunFrame();
        Assert.Equal(new Size(500, 250), f.Host.Pipeline.Viewport);
        Assert.Equal(2f, f.Host.Pipeline.Scale);
    }

    [Theory]
    [InlineData(double.NaN, 1.0)]
    [InlineData(-2.0, 1.0)]
    [InlineData(0.01, UIHost.MinContentScale)]
    [InlineData(100.0, UIHost.MaxContentScale)]
    public void Content_scale_is_sanitized(double requested, double expected)
    {
        using var f = new Fixture();
        f.Host.ContentScale = requested;
        Assert.Equal(expected, f.Host.ContentScale);
    }

    [Fact]
    public void Window_pointer_coordinates_are_mapped_into_content_coordinates()
    {
        using var f = new Fixture();
        f.Host.ContentScale = 2.0;
        f.Platform.RunFrame();

        // #hit 位于内容坐标 x ∈ [150, 190)；在窗口坐标里是 [300, 380)
        f.Click(160, 10);
        Assert.Empty(f.Log);
        f.Click(340, 20);
        Assert.Equal(["click:170,10"], f.Log);
        Assert.Equal(new Rect(150, 0, 40, 20), f.ById("hit").BoundingRect);
    }

    [Fact]
    public void Rasterized_frame_is_drawn_at_the_scaled_size_not_stretched()
    {
        using var f = new Fixture();
        f.Host.ContentScale = 2.0;
        f.Platform.RunFrame();

        var fb = f.Window.Framebuffer!;
        Assert.Equal(new PixelSize(400, 200), fb.Size);
        var rgba = fb.ToRgbaUnpremultiplied();
        int Red(int x, int y) => rgba[(y * fb.Size.Width + x) * 4];
        int Green(int x, int y) => rgba[(y * fb.Size.Width + x) * 4 + 1];
        // #hit（内容 150..190 × 0..20）覆盖窗口像素 300..380 × 0..40
        Assert.True(Red(301, 1) > 200 && Green(301, 1) < 50);
        Assert.True(Red(378, 38) > 200 && Green(378, 38) < 50);
        Assert.False(Red(296, 10) > 200 && Green(296, 10) < 50);
        Assert.False(Red(340, 42) > 200 && Green(340, 42) < 50);
    }

    [Fact]
    public void Non_client_hit_testing_uses_content_coordinates()
    {
        var root = new Div
        {
            Children =
            {
                new Div { Id = "fill" },
                new Div { Id = "hit", Attributes = { ["data-window-region"] = "caption" } },
            },
        };
        using var f = new Fixture(root);
        f.Host.ContentScale = 2.0;
        f.Platform.RunFrame();

        Assert.Equal(WindowHitTestKind.Caption, f.Host.HitTestWindowRegion(new Point(340, 20)));
        Assert.NotEqual(WindowHitTestKind.Caption, f.Host.HitTestWindowRegion(new Point(170, 10)));
    }

    [Fact]
    public void Ime_caret_rect_is_reported_in_window_coordinates()
    {
        var f = TextInputFixture.Simple();
        f.Focus();
        var input = f.Input();
        var contentCaret = input.TextInputClient.GetCaretRect();
        Assert.Same(input.TextInputClient, f.Ime.Client);
        Assert.Equal(contentCaret, f.Ime.Client!.GetCaretRect());

        f.Host.ContentScale = 2.0;
        f.Frame();

        contentCaret = input.TextInputClient.GetCaretRect();
        var windowCaret = f.Ime.Client!.GetCaretRect();
        Assert.Equal(contentCaret.X * 2, windowCaret.X, 3);
        Assert.Equal(contentCaret.Y * 2, windowCaret.Y, 3);
        Assert.Equal(contentCaret.Height * 2, windowCaret.Height, 3);
        Assert.Equal(windowCaret, f.Ime.LastCaretRect);

        // 输入经代理仍然到达输入框
        f.Type("ab");
        f.Frame();
        Assert.Equal("ab", input.Value);

        f.Host.ContentScale = 1.0;
        f.Frame();
        Assert.Same(input.TextInputClient, f.Ime.Client);
    }

    [Fact]
    public void Accessibility_bridge_bounds_are_reported_in_window_coordinates()
    {
        using var f = new Fixture();
        var bridge = new HeadlessAccessibilityBridge();
        using var connection = f.Host.Root.Accessibility.ConnectBridge(bridge);
        f.Host.ContentScale = 2.0;
        f.Platform.RunFrame();

        var snapshot = bridge.SnapshotFactory!();
        var hit = snapshot.Nodes.Single(n => n.Id == "hit");
        Assert.Equal(new Rect(300, 0, 80, 40), hit.Bounds);
        // The platform-neutral snapshot used by DevTools / tests stays in content coordinates.
        Assert.Equal(new Rect(150, 0, 40, 20), f.Host.Root.Accessibility.CreateSnapshot().Nodes.Single(n => n.Id == "hit").Bounds);
    }

    [Fact]
    public void Raw_events_scale_position_and_wheel_deltas()
    {
        var wheel = RawPointerEvent.CreateWheel(new Point(100, 50), 10, -20, WheelDeltaMode.Pixel, precise: true,
            ScrollPhase.Changed, ScrollPhase.None, PointerButtons.None, KeyModifiers.Shift, TimeSpan.FromSeconds(1));
        var scaled = wheel.Scaled(0.5);
        Assert.Equal(new Point(50, 25), scaled.Position);
        Assert.Equal(5f, scaled.WheelDeltaX);
        Assert.Equal(-10f, scaled.WheelDeltaY);
        Assert.Equal(wheel.WheelDeltaMode, scaled.WheelDeltaMode);
        Assert.Equal(wheel.ScrollPhase, scaled.ScrollPhase);
        Assert.Equal(wheel.Modifiers, scaled.Modifiers);
        Assert.Equal(wheel.PreciseWheel, scaled.PreciseWheel);

        var pinch = RawGestureEvent.CreatePinch(RawGesturePhase.Changed, new Point(40, 20), 1.5f, 0.1f, KeyModifiers.None, TimeSpan.Zero);
        var scaledPinch = pinch.Scaled(0.5);
        Assert.Equal(new Point(20, 10), scaledPinch.Position);
        Assert.Equal(1.5f, scaledPinch.Scale);
        Assert.Equal(0.1f, scaledPinch.DeltaScale);
    }
}
