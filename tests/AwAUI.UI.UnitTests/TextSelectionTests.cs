using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Platform;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 只读文本选择（design/05「文本选择」）：鼠标拖选普通文本、复制、user-select 与代码块行号。
/// </summary>
public class TextSelectionTests
{
    sealed class RecordingClipboard : Clipboard
    {
        public string? Written;
        public override Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
        public override Task<bool> SetTextAsync(string text)
        {
            Written = text;
            return Task.FromResult(true);
        }
    }

    static void Down(PipelineHarness h, Point p, KeyModifiers modifiers = KeyModifiers.None)
        => h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, p,
            PointerButtons.Left, PointerButtons.Left, modifiers, TimeSpan.Zero));

    static void Drag(PipelineHarness h, Point p)
        => h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, p,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.Zero));

    static void Up(PipelineHarness h, Point p, KeyModifiers modifiers = KeyModifiers.None)
        => h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, p,
            PointerButtons.None, PointerButtons.Left, modifiers, TimeSpan.Zero));

    static Point At(Element element, float characters) => new(element.BoundingRect.X + characters * 14 + 0.25f,
        element.BoundingRect.Y + element.BoundingRect.Height / 2);

    static PipelineHarness TwoLines(string? css = null) => new(
        new Div
        {
            Children =
            [
                new Text("hello") { Id = "a" },
                new Text("world") { Id = "b" },
            ],
        }, css);

    [Fact]
    public void Extending_a_selection_repaints_without_rebuilding_paragraphs()
    {
        var h = TwoLines();
        h.Frame();
        var a = h.El("a");
        var b = h.El("b");
        Down(h, At(a, 1));
        Drag(h, At(a, 3));
        h.Frame();
        // 选区是画在字形之下的矩形：拖动扩展选区只重录绘制，不重新构建（整形）段落，也不跑布局
        Drag(h, At(b, 2));
        h.Frame();
        Assert.True(h.Root.Selection.HasSelection);
        Assert.Equal(0, h.Pipeline.LastTimings.ParagraphsBuilt);
        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        Assert.True(h.Pipeline.LastTimings.RecordedElements > 0);
        Up(h, At(b, 2));
    }

    [Fact]
    public void Dragging_selects_text_across_paragraphs()
    {
        var h = TwoLines();
        h.Frame();
        var a = h.El("a");
        var b = h.El("b");

        Down(h, At(a, 2));
        Drag(h, At(b, 3));
        Up(h, At(b, 3));

        Assert.True(h.Root.Selection.HasSelection);
        Assert.Equal("llo\nwor", h.Root.Selection.SelectedText);
    }

    static bool HasSelectionHighlight(PipelineHarness h)
    {
        bool found = false;
        FrameWalker.Walk(h.Pipeline.Frame, (DrawOp op, Point _, ref Graphics.DisplayListReader reader) =>
        {
            if (op != DrawOp.FillRect) return;
            var c = reader.Read<FillRectCmd>();
            if (c.Paint.IsSolid && Math.Abs(c.Paint.Color.A - 0.32f) < 0.01f && c.Rect.Width > 0.5f) found = true;
        });
        return found;
    }

    [Fact]
    public void Selection_changes_request_a_frame_and_repaint_the_paragraphs()
    {
        var h = TwoLines();
        h.Frame();
        var a = h.El("a");

        Down(h, At(a, 1));
        Drag(h, At(a, 4));

        Assert.True(h.Root.NeedsFrame);
        h.Frame();
        Assert.False(h.Root.NeedsFrame);
        Assert.True(HasSelectionHighlight(h));

        h.Root.Selection.Clear();
        h.Frame();
        Assert.False(HasSelectionHighlight(h));
    }

    [Fact]
    public void A_plain_click_collapses_the_selection_but_shift_click_extends_it()
    {
        var h = TwoLines();
        h.Frame();
        var a = h.El("a");
        var b = h.El("b");

        Down(h, At(b, 2));
        Up(h, At(b, 2));
        Assert.False(h.Root.Selection.HasSelection);

        Down(h, At(a, 1));
        Up(h, At(a, 1));
        Down(h, At(b, 4), KeyModifiers.Shift);
        Up(h, At(b, 4), KeyModifiers.Shift);
        Assert.Equal("ello\nworl", h.Root.Selection.SelectedText);
    }

    [Fact]
    public void Text_inside_a_focusable_scroll_container_is_still_selectable()
    {
        var container = new Div { TabIndex = 0, Children = [new Text("scrolled") { Id = "t" }] };
        var h = new PipelineHarness(container);
        h.Frame();

        Down(h, At(h.El("t"), 0));
        Drag(h, At(h.El("t"), 8));
        Up(h, At(h.El("t"), 8));

        Assert.Same(h.El("t").Parent, h.Root.FocusManager.FocusedElement);
        Assert.Equal("scrolled", h.Root.Selection.SelectedText);
    }

    [Fact]
    public void User_select_none_is_not_selected_or_copied()
    {
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Span("ignore") { Id = "none" },
                new Text("keep") { Id = "keep" },
            ],
        }, "#none { user-select: none; }");
        h.Frame();
        var clipboard = new RecordingClipboard();
        h.Root.Input.Clipboard = clipboard;

        Down(h, At(h.El("keep"), 0));
        Drag(h, At(h.El("keep"), 4));
        Up(h, At(h.El("keep"), 4));
        Assert.Equal("keep", h.Root.Selection.SelectedText);

        h.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyA, Shortcuts.PrimaryModifier,
            false, 0, TimeSpan.Zero, "a"));
        Assert.Equal("keep", h.Root.Selection.SelectedText);
    }

    [Fact]
    public void Primary_c_copies_the_selection()
    {
        var h = TwoLines();
        h.Frame();
        var clipboard = new RecordingClipboard();
        h.Root.Input.Clipboard = clipboard;

        Down(h, At(h.El("a"), 1));
        Drag(h, At(h.El("b"), 5));
        Up(h, At(h.El("b"), 5));

        h.Root.Input.DispatchKey(new RawKeyEvent(RawKeyEventType.Down, PhysicalKey.KeyC, Shortcuts.PrimaryModifier,
            false, 0, TimeSpan.Zero, "c"));
        Assert.Equal("ello\nworld", clipboard.Written);
    }

    [Fact]
    public void Double_click_selects_a_word_and_triple_click_the_paragraph()
    {
        var h = new PipelineHarness(new Text("one two three") { Id = "t" });
        h.Frame();
        var t = h.El("t");
        var p = At(t, 5);
        var time = TimeSpan.FromMilliseconds(100);
        for (int i = 0; i < 2; i++)
        {
            h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, p,
                PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, time));
            h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, p,
                PointerButtons.None, PointerButtons.Left, KeyModifiers.None, time));
            time += TimeSpan.FromMilliseconds(50);
        }
        Assert.Equal("two", h.Root.Selection.SelectedText);

        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, p,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, time));
        Assert.Equal("one two three", h.Root.Selection.SelectedText);
    }

    [Fact]
    public void User_select_all_selects_the_whole_paragraph_on_press()
    {
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Text("select me") { Id = "all" },
                new Text("other") { Id = "other" },
            ],
        }, "#all { user-select: all; }");
        h.Frame();

        Down(h, At(h.El("all"), 1));
        Up(h, At(h.El("all"), 1));
        Assert.Equal("select me", h.Root.Selection.SelectedText);
    }

    [Fact]
    public void Line_numbers_in_a_code_block_are_skipped()
    {
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Div
                {
                    Children =
                    [
                        new Span("1") { Id = "n", Class = "gutter" },
                        new Span("code") { Id = "code" },
                    ],
                },
            ],
        }, ".gutter { user-select: none; }");
        h.Frame();
        var code = h.El("code");

        Down(h, At(code, 0));
        Drag(h, At(code, 4));
        Up(h, At(code, 4));
        Assert.Equal("code", h.Root.Selection.SelectedText);
        Assert.DoesNotContain("1", h.Root.Selection.SelectedText);
    }

    static bool HasSolidColorFill(PipelineHarness h, Color expected, float tolerance = 0.03f)
    {
        bool found = false;
        FrameWalker.Walk(h.Pipeline.Frame, (DrawOp op, Point _, ref Graphics.DisplayListReader reader) =>
        {
            if (op is DrawOp.FillRect)
            {
                var c = reader.Read<FillRectCmd>();
                if (c.Paint.IsSolid && MatchesColor(c.Paint.Color, expected, tolerance) && c.Rect.Width > 0.5f)
                    found = true;
            }
            else if (op is DrawOp.FillRoundRect)
            {
                var c = reader.Read<FillRoundRectCmd>();
                if (c.Paint.IsSolid && MatchesColor(c.Paint.Color, expected, tolerance) && c.Shape.Rect.Width > 0.5f)
                    found = true;
            }
        });
        return found;
    }

    static bool MatchesColor(Color actual, Color expected, float tol)
        => Math.Abs(actual.R - expected.R) <= tol
        && Math.Abs(actual.G - expected.G) <= tol
        && Math.Abs(actual.B - expected.B) <= tol
        && Math.Abs(actual.A - expected.A) <= tol;

    [Fact]
    public void Programmatic_Select_fires_SelectionChanged_and_reports_geometry_and_endpoints()
    {
        var h = TwoLines();
        h.Frame();
        var a = h.El("a");
        var b = h.El("b");

        int changes = 0;
        h.Root.Selection.SelectionChanged += () => changes++;

        Assert.True(h.Root.Selection.Select(a, 1, 4));
        Assert.Equal(1, changes);
        Assert.True(h.Root.Selection.HasSelection);
        Assert.Same(a, h.Root.Selection.AnchorElement);
        Assert.Equal(1, h.Root.Selection.AnchorOffset);
        Assert.Same(a, h.Root.Selection.FocusElement);
        Assert.Equal(4, h.Root.Selection.FocusOffset);
        Assert.Equal("ell", h.Root.Selection.SelectedText);
        Assert.True(h.Root.Selection.TryGetSelectionRange(a, out int s, out int e));
        Assert.Equal((1, 4), (s, e));

        var rects = new List<Rect>();
        Assert.True(h.Root.Selection.TryGetSelectionRects(a, rects));
        Assert.NotEmpty(rects);
        var bounds = h.Root.Selection.GetSelectionBounds();
        Assert.NotNull(bounds);
        Assert.True(bounds!.Value.Width > 0 && bounds.Value.Height > 0);
        Assert.True(h.Root.Selection.TryGetSelectionEndpoints(out var startCaret, out var endCaret));
        Assert.Equal(0f, startCaret.Width);
        Assert.Equal(0f, endCaret.Width);
        Assert.True(endCaret.X > startCaret.X);

        // 跨段落编程式选区
        Assert.True(h.Root.Selection.Select(a, 2, b, 3));
        Assert.Equal(2, changes);
        Assert.Equal("llo\nwor", h.Root.Selection.SelectedText);
        var multiBounds = h.Root.Selection.GetSelectionBounds();
        Assert.NotNull(multiBounds);
        Assert.True(multiBounds!.Value.Height > bounds.Value.Height);

        // 折叠选区即清除
        Assert.True(h.Root.Selection.Select(a, 2, 2));
        Assert.False(h.Root.Selection.HasSelection);
        Assert.Null(h.Root.Selection.GetSelectionBounds());
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Read_only_persistent_highlights_paint_independently_of_active_selection_without_relayout()
    {
        var yellow = new Color(1f, 0.92f, 0.23f, 0.55f);
        var h = TwoLines();
        h.Frame();
        var a = h.El("a");

        h.Root.Selection.SetHighlights(a, [new TextHighlightSpan(0, 3, Background: yellow)]);
        Assert.True(h.Root.NeedsFrame);
        h.Frame();

        // 只重录覆盖层绘制，不重建段落也不重跑布局
        Assert.Equal(0, h.Pipeline.LastTimings.ParagraphsBuilt);
        Assert.False(h.Pipeline.LastTimings.LayoutRan);
        Assert.True(HasSolidColorFill(h, yellow));
        Assert.False(h.Root.Selection.HasSelection);

        // 选中并清除选区后，持久高亮依然保留
        Assert.True(h.Root.Selection.Select(a, 2, 5));
        h.Frame();
        Assert.True(HasSelectionHighlight(h));
        Assert.True(HasSolidColorFill(h, yellow));

        h.Root.Selection.Clear();
        h.Frame();
        Assert.False(HasSelectionHighlight(h));
        Assert.True(HasSolidColorFill(h, yellow));

        h.Root.Selection.ClearHighlights(a);
        h.Frame();
        Assert.False(HasSolidColorFill(h, yellow));
    }

    [Fact]
    public void Declarative_Text_HighlightSpans_paints_background_and_foreground_on_read_only_text()
    {
        var bg = new Color(0.2f, 0.85f, 0.4f, 0.6f);
        var fg = new Color(0.85f, 0.1f, 0.15f, 1f);
        var h = new PipelineHarness(new Text("chapter one")
        {
            Id = "verse",
            HighlightSpans = [new TextHighlightSpan(0, 7, Background: bg, Foreground: fg)],
        });
        h.Frame();

        Assert.True(HasSolidColorFill(h, bg));
        var el = Assert.IsType<TextElement>(h.El("verse"));
        Assert.Single(el.HighlightSpans!);
    }

    [Fact]
    public void Horizontal_swipe_and_pan_gestures_cancel_competing_text_selection()
    {
        int swipes = 0;
        var h = new PipelineHarness(new Div
        {
            Id = "page",
            OnSwipe = _ => swipes++,
            Children = [new Text("one two three four five") { Id = "t" }],
        });
        h.Frame();
        var page = h.El("page");
        var t = h.El("t");

        var swipe = new SwipeGestureRecognizer();
        page.AddGestureRecognizer(swipe);

        // 快速水平鼠标滑动：触发 Swipe，不应同时留下文本选区
        var start = At(t, 1);
        var mid = At(t, 6);
        var end = At(t, 12);
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, start,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(10)));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, mid,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(30)));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1, end,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(50)));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, end,
            PointerButtons.None, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(60)));

        Assert.Equal(1, swipes);
        Assert.False(h.Root.Selection.HasSelection);

        // 慢速拖选（低于 Swipe 速度阈值）：正常选中文本、不触发 Swipe
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 2, start,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(1000)));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 2, mid,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(2000)));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 2, mid,
            PointerButtons.None, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(3000)));

        Assert.Equal(1, swipes);
        Assert.True(h.Root.Selection.HasSelection);
        h.Root.Selection.Clear();

        // PanGestureRecognizer 触发时同样取消文本拖选
        page.RemoveGestureRecognizer(swipe);
        var pan = new PanGestureRecognizer { Axis = PanAxis.X };
        page.AddGestureRecognizer(pan);
        int pans = 0;
        pan.Started += _ => pans++;

        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 3, start,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(4000)));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 3, end,
            PointerButtons.Left, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(4050)));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 3, end,
            PointerButtons.None, PointerButtons.Left, KeyModifiers.None, TimeSpan.FromMilliseconds(4100)));

        Assert.Equal(1, pans);
        Assert.False(h.Root.Selection.HasSelection);
    }

    [Fact]
    public void Touch_long_press_selects_word_shows_handles_and_handle_drag_extends_selection()
    {
        var clock = new ManualUIClock();
        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Text("alpha beta gamma") { Id = "t" },
            ],
        });
        h.Root.Clock = clock;
        h.Frame();
        var t = h.El("t");

        int changes = 0;
        h.Root.Selection.SelectionChanged += () => changes++;

        // 1. 触摸长按 "beta"（500ms）自动选词并进入触摸选区模式
        var pBeta = At(t, 7);
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, 10, pBeta,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));
        Assert.False(h.Root.Selection.HasSelection);

        clock.Advance(TimeSpan.FromMilliseconds(550));
        Assert.True(h.Root.Selection.HasSelection);
        Assert.True(h.Root.Selection.IsTouchSelection);
        Assert.Equal("beta", h.Root.Selection.SelectedText);
        Assert.Equal(1, changes);

        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, 10, pBeta,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));

        // 渲染后应画出触摸选择手柄
        h.Frame();
        Assert.True(HasSolidColorFill(h, h.Root.Selection.HandleColor));

        // 2. 拖动结束手柄到 "gamma" 末尾，扩展选区
        Assert.True(h.Root.Selection.TryGetSelectionEndpoints(out _, out var endCaret));
        var endHandlePos = TextSelection.HandleCenter(endCaret, isStart: false);
        var pGammaEnd = At(t, 16);
        var dragTarget = new Point(pGammaEnd.X + (endHandlePos.X - endCaret.X),
            endHandlePos.Y);

        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, 11, endHandlePos,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Touch, 11, dragTarget,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, 11, dragTarget,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));

        Assert.Equal("beta gamma", h.Root.Selection.SelectedText);
        Assert.True(changes >= 2);

        // 3. 普通触摸轻点清除选区并隐藏手柄
        var pAlpha = At(t, 1);
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, 12, pAlpha,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));
        clock.Advance(TimeSpan.FromMilliseconds(80));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, 12, pAlpha,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));

        Assert.False(h.Root.Selection.HasSelection);
        Assert.False(h.Root.Selection.IsTouchSelection);
        h.Frame();
        Assert.False(HasSolidColorFill(h, h.Root.Selection.HandleColor));
    }

    [Fact]
    public void Touch_drag_before_long_press_cancels_selection_so_scrolling_is_unobstructed()
    {
        var clock = new ManualUIClock();
        var h = TwoLines();
        h.Root.Clock = clock;
        h.Frame();
        var a = h.El("a");

        var start = At(a, 1);
        var moved = new Point(start.X, start.Y + 24f);
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Touch, 20, start,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));
        clock.Advance(TimeSpan.FromMilliseconds(100));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Touch, 20, moved,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));
        clock.Advance(TimeSpan.FromMilliseconds(600));
        h.Root.Input.DispatchPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Touch, 20, moved,
            PointerButtons.None, PointerButtons.None, KeyModifiers.None, clock.Now));

        Assert.False(h.Root.Selection.HasSelection);
    }

    [Fact]
    public void Drag_selection_inside_transformed_container_maps_pointer_through_transform()
    {
        var h = new PipelineHarness(new Div
        {
            Style = "position: fixed; left: 50%; top: 50%; width: 240px; transform: translate(-50%, -50%);",
            Children = [new Text("abcdef") { Id = "t", Style = "font-size: 14px;" }],
        });
        h.Frame();
        var t = h.El("t");
        var visual = h.Pipeline.GetTransformedBounds(t);
        Assert.True(visual.X < t.BoundingRect.X - 100f);

        // 选中 "cde"（字符下标 2..5，每字符宽 14px）
        var start = new Point(visual.X + 2f * 14f + 1f, visual.Center.Y);
        var end = new Point(visual.X + 5f * 14f + 1f, visual.Center.Y);
        Down(h, start);
        Drag(h, end);
        Up(h, end);
        Assert.Equal("cde", h.Root.Selection.SelectedText);
    }
}
