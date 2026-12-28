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
}
