using AwAUI.Platform;
using AwAUI.Headless;
using static AwAUI.UI.UnitTests.ScrollSupport;

namespace AwAUI.UI.UnitTests;

/// <summary><c>touch-action</c> 限制触摸 / 触控笔拖动滚动（issue #188）。</summary>
public partial class TouchActionScrollTests
{
    static readonly Point Start = new(100, 100);

    /// <summary>滚动容器里放一个把手；把手可包在嵌套滚动容器里，记录它收到的指针序列。</summary>
    sealed partial class HandleApp : Component
    {
        public string? ScrollerStyle { get; set; }
        public string? WrapperStyle { get; set; }
        public string? InnerStyle { get; set; }
        public string? HandleStyle { get; set; }
        public bool Horizontal { get; set; }
        public bool Capture { get; set; }
        public List<string> Events { get; } = new();

        protected override Node Build()
        {
            var handle = new Div
            {
                Id = "handle", Style = "height: 100px; " + HandleStyle,
                OnPointerDown = e =>
                {
                    Events.Add("down");
                    if (Capture) ((Element)e.CurrentTarget!).SetPointerCapture(e.PointerId);
                },
                OnPointerMove = _ => Events.Add("move"),
                OnPointerUp = _ => Events.Add("up"),
                OnPointerCancel = _ => Events.Add("cancel"),
            };
            Node content = handle;
            if (InnerStyle is not null)
                content = new Div { Id = "inner", Style = InnerStyle, Children = [handle] };
            var filler = new Div { Style = Horizontal ? "width: 800px; height: 1px;" : "height: 800px;" };
            return new Div
            {
                Id = "scroller", Class = "scroller", Style = ScrollerStyle,
                Children = [new Div { Style = WrapperStyle, Children = [content] }, filler],
            };
        }
    }

    static ScrollController Controller(UIHost host, string id = "scroller") => host.Root.RootElement.ById(id).ScrollController;

    static void Drag(HeadlessWindow window, Point step, PointerType device = PointerType.Touch, double interval = 100)
    {
        Pointer(window, RawPointerEventType.Down, Start, device, 5, PointerButtons.Left, PointerButtons.Left, 0);
        Pointer(window, RawPointerEventType.Move, Start + step, device, 5, buttons: PointerButtons.Left, ms: interval);
        Pointer(window, RawPointerEventType.Move, Start + step + step, device, 5, buttons: PointerButtons.Left, ms: 2 * interval);
        Pointer(window, RawPointerEventType.Up, Start + step + step, device, 5, PointerButtons.Left, ms: 2 * interval + 5);
    }

    static (int Cancels, Point Offset) DragList(string rowCss, Point step, string? scrollerStyle = null, bool capture = false)
    {
        int cancels = 0;
        var app = new ListApp { ScrollerStyle = scrollerStyle, OnRowCancel = _ => cancels++ };
        var (host, window, clock) = Create(app, css: ScrollSupport.Css + rowCss);
        var c = Controller(host);
        c.JumpTo(0, 300);
        host.RunFrame();
        if (capture)
            host.Root.Input.PreviewPointerDown += e => host.Pipeline.HitTest(e.Position)!.SetPointerCapture(e.PointerId);
        Drag(window, step);
        Settle(host, clock);
        return (cancels, c.Offset);
    }

    [Theory]
    [InlineData("", null, false)]
    [InlineData(".row { touch-action: pan-y; }", null, false)]
    [InlineData(".row { touch-action: manipulation; }", null, false)]
    public void Allowed_vertical_drag_scrolls_and_cancels(string css, string? scrollerStyle, bool capture)
    {
        var (cancels, offset) = DragList(css, new Point(0, -12), scrollerStyle, capture);
        Assert.Equal(1, cancels);
        Assert.True(offset.Y >= 312, offset.ToString());
    }

    [Theory]
    [InlineData(".row { touch-action: none; }", null, false)]
    [InlineData(".row { touch-action: none; }", null, true)]
    [InlineData(".row { touch-action: pan-x; }", null, false)]
    [InlineData(".row { touch-action: pinch-zoom; }", null, false)]
    [InlineData("", "touch-action: none;", false)]
    public void Forbidden_vertical_drag_neither_scrolls_nor_cancels(string css, string? scrollerStyle, bool capture)
    {
        var (cancels, offset) = DragList(css, new Point(0, -12), scrollerStyle, capture);
        Assert.Equal(0, cancels);
        Assert.Equal(300, offset.Y);
    }

    [Theory]
    [InlineData(PointerType.Touch)]
    [InlineData(PointerType.Pen)]
    public void Captured_handle_with_none_receives_the_whole_sequence(PointerType device)
    {
        var app = new HandleApp { HandleStyle = "touch-action: none;", Capture = true };
        var (host, window, clock) = Create(app);
        Drag(window, new Point(0, -12), device);
        Settle(host, clock);
        Assert.Equal(["down", "move", "move", "up"], app.Events);
        Assert.Equal(0, Controller(host).Offset.Y);
    }

    [Fact]
    public void Pen_scrolls_when_allowed()
    {
        var app = new HandleApp();
        var (host, window, _) = Create(app);
        Drag(window, new Point(0, -12), PointerType.Pen);
        Assert.Equal(["down", "cancel"], app.Events);
        Assert.True(Controller(host).Offset.Y > 0);
    }

    [Theory]
    // pan-y 下的横向拖动、pan-x 下的竖向为主拖动（带少量横向分量）：不接管
    [InlineData("pan-y", true, -20, 0)]
    [InlineData("pan-y", true, -20, -8)]
    [InlineData("pan-x", false, -8, -20)]
    [InlineData("pan-x", true, -8, -20)]
    [InlineData("none", true, -20, 0)]
    public void Drag_dominated_by_a_forbidden_axis_is_left_to_the_element(string action, bool horizontal, float dx, float dy)
    {
        var app = new HandleApp { HandleStyle = $"touch-action: {action};", Horizontal = horizontal };
        var (host, window, clock) = Create(app);
        Drag(window, new Point(dx, dy));
        Settle(host, clock);
        Assert.Equal(["down", "move", "move", "up"], app.Events);
        Assert.Equal(new Point(0, 0), Controller(host).Offset);
    }

    [Theory]
    [InlineData("pan-x")]
    [InlineData("pan-left")]
    [InlineData("pan-right")]
    public void Horizontal_container_still_scrolls_horizontally(string action)
    {
        var app = new HandleApp { HandleStyle = $"touch-action: {action};", Horizontal = true };
        var (host, window, clock) = Create(app);
        Drag(window, new Point(-20, 0));
        Settle(host, clock);
        Assert.Equal(["down", "cancel"], app.Events);
        Assert.True(Controller(host).Offset.X > 0);
    }

    [Theory]
    [InlineData("pan-x", -20, -12)]
    [InlineData("pan-y", -12, -20)]
    public void Forbidden_axis_stays_locked_during_drag_and_fling(string action, float dx, float dy)
    {
        var app = new HandleApp { HandleStyle = $"touch-action: {action};" };
        var (host, window, clock) = Create(app, css: ScrollSupport.Css + ".scroller > div { width: 800px; }");
        var c = Controller(host);
        Drag(window, new Point(dx, dy), interval: 10);
        Settle(host, clock);
        bool x = action == "pan-x";
        Assert.True((x ? c.Offset.X : c.Offset.Y) > 20, c.Offset.ToString());
        Assert.Equal(0, x ? c.Offset.Y : c.Offset.X);
    }

    [Theory]
    // 滚动容器里层元素的限制一直累积到该容器为止
    [InlineData("touch-action: none;", null)]
    // overflow: hidden 不能被用户滚动，不会截断祖先的限制
    [InlineData("touch-action: none;", "overflow: hidden;")]
    public void Ancestor_restriction_applies_to_descendants(string wrapper, string? inner)
    {
        var app = new HandleApp { WrapperStyle = wrapper, InnerStyle = inner };
        var (host, window, clock) = Create(app);
        Drag(window, new Point(0, -12));
        Settle(host, clock);
        Assert.Equal(["down", "move", "move", "up"], app.Events);
        Assert.Equal(0, Controller(host).Offset.Y);
    }

    [Theory]
    // 内层滚动容器自身 none：内层与外层都不滚
    [InlineData(null, "height: 80px; overflow: auto; touch-action: none;", false)]
    // 内层可滚动容器之外的限制不影响内层里开始的手势（Pointer Events：交集到最近的滚动容器为止）
    [InlineData("touch-action: none;", "height: 80px; overflow: auto;", true)]
    public void Nested_scrollers(string? wrapper, string inner, bool scrolls)
    {
        var app = new HandleApp { WrapperStyle = wrapper, InnerStyle = inner };
        var (host, window, clock) = Create(app);
        Drag(window, new Point(0, -12));
        Settle(host, clock);
        Assert.Equal(scrolls, app.Events.Contains("cancel"));
        Assert.Equal(scrolls, Controller(host, "inner").Offset.Y > 0);
        Assert.Equal(0, Controller(host).Offset.Y);
    }

    [Theory]
    [InlineData("touch-action: none;", false)]
    [InlineData("touch-action: pan-x;", false)]
    [InlineData("", true)]
    public void Bouncing_physics_respects_touch_action_at_the_edge(string style, bool overscrolls)
    {
        var app = new HandleApp { HandleStyle = style };
        var (host, window, _) = Create(app);
        host.Pipeline.TouchScrollPhysics = new BouncingPhysics();
        // 顶部向下拖：只有回弹物理能接管
        Pointer(window, RawPointerEventType.Down, Start, PointerType.Touch, 5, PointerButtons.Left, PointerButtons.Left, 0);
        Pointer(window, RawPointerEventType.Move, Start + new Point(0, 20), PointerType.Touch, 5, buttons: PointerButtons.Left, ms: 100);
        Pointer(window, RawPointerEventType.Move, Start + new Point(0, 40), PointerType.Touch, 5, buttons: PointerButtons.Left, ms: 200);
        Assert.Equal(overscrolls, app.Events.Contains("cancel"));
        Assert.Equal(overscrolls, Controller(host).Offset.Y < 0);
    }

    [Fact]
    public void Wheel_is_not_affected()
    {
        var (host, window, clock) = Create(new ListApp { ScrollerStyle = "touch-action: none;" });
        window.WheelNotches(Start, 1);
        Settle(host, clock);
        Assert.True(Controller(host).Offset.Y > 0);
    }
}
