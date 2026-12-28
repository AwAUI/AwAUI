using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

/// <summary>拖选到滚动容器边缘时，内容跟随滚动且选区继续扩展。</summary>
public class SelectionDragAutoScrollTests
{
    static void Down(PipelineHarness h, Point p)
        => h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, p,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));

    static void Drag(PipelineHarness h, Point p)
        => h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, p,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));

    static void Up(PipelineHarness h, Point p)
        => h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, p,
            PointerButtons.None, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));

    static PipelineHarness TallTextScroller(ManualUIClock clock)
    {
        var lines = new NodeList();
        for (int i = 0; i < 40; i++)
            lines.Add(new Text("line " + i.ToString("00") + " selectable text content") { Id = "l" + i });

        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "width:360px;height:180px;overflow-y:auto;",
            Children = lines,
        }, width: 400, height: 280);
        h.Root.Clock = clock;
        h.Frame();
        return h;
    }

    static void HoldAtEdge(PipelineHarness h, ManualUIClock clock, Point edge, int ticks)
    {
        for (int i = 0; i < ticks; i++)
        {
            h.Frame();
            clock.Advance(TimeSpan.FromMilliseconds(16));
        }
        h.Frame();
        Drag(h, edge);
        h.Frame();
    }

    [Fact]
    public void Dragging_readonly_text_to_the_scroller_edge_scrolls_and_extends_selection()
    {
        var clock = new ManualUIClock();
        var h = TallTextScroller(clock);
        var scroller = h.El("scroller");
        var first = h.El("l0");
        var start = new Point(first.BoundingRect.X + 8, first.BoundingRect.Y + first.BoundingRect.Height / 2);
        var edge = new Point(start.X, scroller.BoundingRect.Bottom - 4);

        Down(h, start);
        Drag(h, edge);
        int held = h.Root.Selection.SelectedText.Length;
        double offsetBefore = scroller.ScrollController.OffsetY;

        HoldAtEdge(h, clock, edge, 12);

        Assert.True(scroller.ScrollController.OffsetY > offsetBefore + 8,
            $"offset {scroller.ScrollController.OffsetY} did not advance from {offsetBefore}");
        Assert.True(h.Root.Selection.SelectedText.Length > held,
            $"selection stayed at {held} after edge scrolling");

        Up(h, edge);
        double stopped = scroller.ScrollController.OffsetY;
        clock.Advance(TimeSpan.FromMilliseconds(80));
        h.Frame();
        Assert.Equal(stopped, scroller.ScrollController.OffsetY, 1);
    }

    [Fact]
    public void Holding_at_the_edge_keeps_scrolling_without_further_pointer_moves()
    {
        var clock = new ManualUIClock();
        var h = TallTextScroller(clock);
        var scroller = h.El("scroller");
        var first = h.El("l0");
        var start = new Point(first.BoundingRect.X + 8, first.BoundingRect.Y + first.BoundingRect.Height / 2);
        var edge = new Point(start.X, scroller.BoundingRect.Bottom - 4);

        Down(h, start);
        Drag(h, edge);
        h.Frame();
        clock.Advance(TimeSpan.FromMilliseconds(16));
        h.Frame();
        double mid = scroller.ScrollController.OffsetY;
        int midSel = h.Root.Selection.SelectedText.Length;

        for (int i = 0; i < 10; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(16));
            h.Frame();
        }

        Assert.True(scroller.ScrollController.OffsetY > mid + 8);
        Assert.True(h.Root.Selection.SelectedText.Length > midSel);
        Up(h, edge);
    }

    [Fact]
    public void Dragging_textarea_selection_scrolls_the_wrapping_composer_scroller()
    {
        var clock = new ManualUIClock();
        var value = string.Join("\n", Enumerable.Range(0, 30).Select(i => "composer line " + i.ToString("00") + " selectable"));
        var h = new PipelineHarness(new Div
        {
            Id = "grow",
            Style = "width:360px;height:120px;overflow-y:auto;overflow-x:hidden;",
            Children =
            [
                new TextArea
                {
                    Id = "ta",
                    Value = value,
                    Style = "field-sizing:content;width:100%;",
                },
            ],
        }, width: 400, height: 280);
        h.Root.Clock = clock;
        h.Frame();

        var grow = h.El("grow");
        var ta = (InputElement)h.El("ta");
        var start = new Point(ta.BoundingRect.X + 10, ta.BoundingRect.Y + 8);
        var edge = new Point(start.X, grow.BoundingRect.Bottom - 4);

        Down(h, start);
        h.Frame();
        Drag(h, edge);
        int held = ta.SelectedText.Length;
        double offsetBefore = grow.ScrollController.OffsetY;

        HoldAtEdge(h, clock, edge, 12);

        Assert.True(grow.ScrollController.MaxOffset.Y > 0, "composer wrapper should overflow");
        Assert.True(grow.ScrollController.OffsetY > offsetBefore + 8,
            $"composer offset {grow.ScrollController.OffsetY} did not advance from {offsetBefore}");
        Assert.True(ta.SelectedText.Length > held,
            $"textarea selection stayed at {held} after edge scrolling");
        Up(h, edge);
    }

    [Fact]
    public void Overflow_hidden_container_is_not_auto_scrolled()
    {
        var clock = new ManualUIClock();
        var lines = new NodeList();
        for (int i = 0; i < 40; i++)
            lines.Add(new Text("hidden line " + i.ToString("00") + " selectable") { Id = "h" + i });

        var h = new PipelineHarness(new Div
        {
            Id = "hidden",
            Style = "width:360px;height:160px;overflow:hidden;",
            Children = lines,
        }, width: 400, height: 280);
        h.Root.Clock = clock;
        h.Frame();

        var hidden = h.El("hidden");
        var first = h.El("h0");
        var start = new Point(first.BoundingRect.X + 8, first.BoundingRect.Y + first.BoundingRect.Height / 2);
        var edge = new Point(start.X, hidden.BoundingRect.Bottom - 2);

        Down(h, start);
        Drag(h, edge);
        HoldAtEdge(h, clock, edge, 10);

        Assert.Equal(0, hidden._scroll?.OffsetY ?? 0, 2);
        Assert.Equal(0, hidden._scroll?.OffsetX ?? 0, 2);
        Up(h, edge);
    }

    [Fact]
    public void Dragging_single_line_input_to_right_edge_scrolls_internally_across_frames()
    {
        var clock = new ManualUIClock();
        var longText = string.Join(" ", Enumerable.Range(0, 30).Select(i => $"word{i:00}"));
        var h = new PipelineHarness(new Input
        {
            Id = "inp",
            Value = longText,
            Style = "width:160px;height:32px;",
        }, width: 400, height: 120);
        h.Root.Clock = clock;
        h.Frame();

        var input = (InputElement)h.El("inp");
        // 初始把插入点放到开头，确保 ScrollX 从 0 开始向右拖选滚动
        input.SetSelectionCore(0, 0);
        input.ScrollX = 0;
        input.MarkDirty(ElementDirtyFlags.Paint);
        h.Frame();
        var rect = input.GetBoundingClientRect();
        var start = new Point(rect.Left + 8, rect.Top + rect.Height / 2);
        var rightEdge = new Point(rect.Right + 10, rect.Top + rect.Height / 2);

        Down(h, start);
        h.Frame();
        Drag(h, rightEdge);
        h.Frame();
        int initialSel = input.SelectedText.Length;
        float initialScrollX = input.ScrollX;

        for (int i = 0; i < 12; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(16));
            h.Frame();
        }

        Assert.True(input.ScrollX > initialScrollX + 20,
            $"single-line input ScrollX stayed at {input.ScrollX} (initial {initialScrollX})");
        Assert.True(input.SelectedText.Length > initialSel + 5,
            $"single-line input selection stayed at {input.SelectedText.Length} (initial {initialSel})");
        Up(h, rightEdge);
    }

    [Fact]
    public void Dragging_fixed_height_textarea_scrolls_internally_then_hands_off_to_ancestor_scroller()
    {
        var clock = new ManualUIClock();
        var value = string.Join("\n", Enumerable.Range(0, 12).Select(i => $"textarea line {i:00} content"));
        var h = new PipelineHarness(new Div
        {
            Id = "outer",
            Style = "width:360px;height:140px;overflow-y:auto;",
            Children =
            [
                new TextArea
                {
                    Id = "ta",
                    Value = value,
                    Style = "width:300px;height:80px;",
                },
                new Div { Style = "height:300px;" },
            ],
        }, width: 400, height: 280);
        h.Root.Clock = clock;
        h.Frame();

        var outer = h.El("outer");
        var ta = (InputElement)h.El("ta");
        var taRect = ta.GetBoundingClientRect();
        var outerRect = outer.GetBoundingClientRect();
        var start = new Point(taRect.Left + 10, taRect.Top + 8);
        var belowOuter = new Point(start.X, outerRect.Bottom + 8);

        Down(h, start);
        h.Frame();
        Drag(h, belowOuter);
        h.Frame();

        // 先驱动内部 ScrollY 滚动到底，再自然把剩余滚动交给外层容器
        for (int i = 0; i < 25; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(16));
            h.Frame();
        }

        Assert.True(ta.ScrollY > 10, $"textarea internal ScrollY did not advance ({ta.ScrollY})");
        Assert.True(ta.SelectedText.Length > 40, $"textarea selection too short ({ta.SelectedText.Length})");
        Assert.True(outer.ScrollController.OffsetY > 8,
            $"outer scroller did not receive handoff after textarea reached bottom (offset={outer.ScrollController.OffsetY})");
        Up(h, belowOuter);
    }

    [Fact]
    public void Transformed_scroller_uses_transformed_viewport_bounds()
    {
        var clock = new ManualUIClock();
        var lines = new NodeList();
        for (int i = 0; i < 40; i++)
            lines.Add(new Text("transformed line " + i.ToString("00")) { Id = "t" + i });

        var h = new PipelineHarness(new Div
        {
            Id = "scroller",
            Style = "width:300px;height:120px;overflow-y:auto;transform:translateY(100px);",
            Children = lines,
        }, width: 400, height: 320);
        h.Root.Clock = clock;
        h.Frame();

        var scroller = h.El("scroller");
        var rect = scroller.GetBoundingClientRect();
        var start = new Point(rect.Left + 12, rect.Top + 10);
        var edge = new Point(start.X, rect.Bottom - 4);

        Down(h, start);
        Drag(h, edge);
        double offsetBefore = scroller.ScrollController.OffsetY;
        HoldAtEdge(h, clock, edge, 10);

        Assert.True(scroller.ScrollController.OffsetY > offsetBefore + 8,
            $"transformed scroller offset stayed at {scroller.ScrollController.OffsetY}");
        Up(h, edge);
    }

    [Fact]
    public void EdgeDelta_still_scrolls_narrow_and_short_containers()
    {
        Assert.True(SelectionDragAutoScroll.EdgeDelta(2f, 0f, 32f) < 0);
        Assert.True(SelectionDragAutoScroll.EdgeDelta(30f, 0f, 32f) > 0);
        Assert.True(SelectionDragAutoScroll.EdgeDelta(40f, 0f, 32f) > SelectionDragAutoScroll.EdgeDelta(30f, 0f, 32f));
        Assert.Equal(0f, SelectionDragAutoScroll.EdgeDelta(16f, 0f, 32f));
    }

    [Fact]
    public void StopSelectionAutoScroll_cancels_active_auto_scroll()
    {
        var clock = new ManualUIClock();
        var h = TallTextScroller(clock);
        var scroller = h.El("scroller");
        var first = h.El("l0");
        var start = new Point(first.BoundingRect.X + 8, first.BoundingRect.Y + first.BoundingRect.Height / 2);
        var edge = new Point(start.X, scroller.BoundingRect.Bottom - 4);

        Down(h, start);
        Drag(h, edge);
        h.Frame();
        clock.Advance(TimeSpan.FromMilliseconds(16));
        h.Frame();

        h.Root.Input.StopSelectionAutoScroll();
        double stopped = scroller.ScrollController.OffsetY;
        for (int i = 0; i < 6; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(16));
            h.Frame();
        }
        Assert.Equal(stopped, scroller.ScrollController.OffsetY, 1);
    }
}
