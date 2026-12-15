using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Controls.Primitives;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Css.Values;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration.S2;

/// <summary>
/// Layout / scroll / navigation audit regressions: absolutely positioned helpers (sr-only labels) stay inside their
/// component, ScrollArea's custom scrollbars follow Radix's <c>type</c> semantics, forward the wheel and reserve the
/// corner only when both bars exist, and Tabs / Accordion / Carousel keyboard and API behavior matches Radix / Embla.
/// </summary>
public class LayoutAuditTests
{
    static LayoutAuditTests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render, float width = 480, float height = 360, Action<UIRoot>? beforeMount = null) =>
        new(render, appStyleSheets: true, width: width, height: height, beforeMount: beforeMount);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static List<Element> Slots(UIHarness h, string slot) => h.FindAll(e => A(e, "data-slot") == slot);

    static Element Slot(UIHarness h, string slot) => Slots(h, slot).Single();

    static Div Rows(int count, string? style = null)
    {
        var list = new Div { Style = style };
        for (int i = 0; i < count; i++) list.Children.Add(new Div { Children = [new UIText("Row " + i)] });
        return list;
    }

    // ------------------------------------------------------------------ sr-only containment

    /// <summary>
    /// A positioned outer scroller wraps a non-positioned inner scroller whose content ends with <paramref name="tail"/>.
    /// An absolutely positioned descendant of the tail that escapes the inner scroller lands in the outer one's
    /// scrollable overflow (the gallery's "whole shell scrolls away" bug).
    /// </summary>
    static (UIHarness h, ScrollController outer) NestedScrollers(Node tail)
    {
        var outer = new ScrollController();
        var inner = new ScrollController();
        var h = Harness(() => new Div
        {
            ScrollController = outer,
            Style = "position: relative; height: 200px; overflow: auto",
            Children =
            [
                new Div
                {
                    ScrollController = inner,
                    Style = "height: 150px; overflow: auto",
                    Children = [new Div { Style = "height: 900px" }, tail],
                },
            ],
        });
        return (h, outer);
    }

    [Fact]
    public void Escaping_sr_only_control_enlarges_the_outer_scroller()
    {
        // Negative control: proves the containment assertions below are meaningful.
        var (_, outer) = NestedScrollers(new Div { Children = [new Span("hidden") { Class = "sr-only" }] });
        Assert.True(outer.MaxOffset.Y > 100, $"expected the escaped sr-only label to enlarge the outer scroller, max={outer.MaxOffset.Y}");
    }

    [Fact]
    public void Pagination_ellipsis_keeps_its_sr_only_label_inside_the_inner_scroller()
    {
        var (h, outer) = NestedScrollers(new Pagination
        {
            Children = [new PaginationContent { Children = [new PaginationItem { Children = [new PaginationEllipsis()] }] }],
        });
        Assert.Contains("relative", A(Slot(h, "pagination-ellipsis"), "class") ?? "");
        Assert.True(outer.MaxOffset.Y < 0.5, $"outer scroller grew to {outer.MaxOffset.Y}");
    }

    [Fact]
    public void Breadcrumb_ellipsis_keeps_its_sr_only_label_inside_the_inner_scroller()
    {
        var (h, outer) = NestedScrollers(new Breadcrumb
        {
            Children = [new BreadcrumbList { Children = [new BreadcrumbItem { Children = [new BreadcrumbEllipsis()] }] }],
        });
        Assert.Contains("relative", A(Slot(h, "breadcrumb-ellipsis"), "class") ?? "");
        Assert.True(outer.MaxOffset.Y < 0.5, $"outer scroller grew to {outer.MaxOffset.Y}");
    }

    [Fact]
    public void ScrollArea_viewport_contains_absolutely_positioned_content()
    {
        var controller = new ScrollController();
        var h = Harness(() => new ScrollArea
        {
            ScrollController = controller,
            Rest = new AttributeDictionary { ["style"] = "height: 100px; width: 200px" },
            Children = [Rows(30), new Div { Children = [new Span("label") { Id = "label", Class = "sr-only" }] }],
        });

        var viewport = Slot(h, "scroll-area-viewport");
        Assert.Equal(CssPosition.Relative, viewport.ComputedStyle?.Position);
        Assert.True(controller.MaxOffset.Y > 100);

        // The label scrolls with the content because the viewport is its containing block.
        float before = h.ById("label").GetBoundingClientRect().Y;
        controller.JumpTo(0, 60);
        h.Frame();
        float after = h.ById("label").GetBoundingClientRect().Y;
        Assert.Equal(before - 60, after, 1);
    }

    // ------------------------------------------------------------------ ScrollArea scrollbars

    static ScrollArea Area(ScrollController controller, ScrollAreaType type, Node content,
        ScrollAreaOrientation orientation = ScrollAreaOrientation.Vertical) => new()
    {
        ScrollController = controller,
        Type = type,
        Orientation = orientation,
        Rest = new AttributeDictionary { ["style"] = "height: 120px; width: 200px" },
        Children = [content],
    };

    static Element Bar(UIHarness h, string orientation) =>
        Slots(h, "scroll-area-scrollbar").Single(e => A(e, "data-orientation") == orientation);

    [Fact]
    public void ScrollArea_hides_the_native_scrollbar_of_a_caller_supplied_controller()
    {
        var h = Harness(() => Area(new ScrollController(), ScrollAreaType.Auto, Rows(30)));
        Assert.Equal(CssScrollbarWidth.None, Slot(h, "scroll-area-viewport").ComputedStyle?.ScrollbarWidth);
    }

    [Fact]
    public void ScrollArea_type_always_shows_the_track_without_overflow_but_auto_does_not()
    {
        var always = Harness(() => Area(new ScrollController(), ScrollAreaType.Always, Rows(1)));
        Assert.Equal("visible", A(Bar(always, "vertical"), "data-state"));

        var auto = Harness(() => Area(new ScrollController(), ScrollAreaType.Auto, Rows(1)));
        Assert.Equal("hidden", A(Bar(auto, "vertical"), "data-state"));

        var autoOverflow = Harness(() => Area(new ScrollController(), ScrollAreaType.Auto, Rows(30)));
        Assert.Equal("visible", A(Bar(autoOverflow, "vertical"), "data-state"));
    }

    [Fact]
    public void ScrollArea_hover_keeps_the_bar_visible_for_the_hide_delay_after_leaving()
    {
        var clock = new ManualUIClock();
        var h = Harness(() => new Div
        {
            Style = "padding: 20px",
            Children = [Area(new ScrollController(), ScrollAreaType.Hover, Rows(30))],
        }, beforeMount: root => root.Clock = clock);
        var area = Slot(h, "scroll-area");
        var bar = Bar(h, "vertical");
        Assert.Equal("hidden", A(bar, "data-state"));

        h.MoveTo(area.GetBoundingClientRect().Center);
        h.Frame();
        Assert.Equal("visible", A(bar, "data-state"));

        h.MoveTo(new Point(400, 300));
        h.Frame();
        Assert.Equal("visible", A(bar, "data-state"));

        clock.Advance(TimeSpan.FromMilliseconds(700));
        h.Frame();
        Assert.Equal("hidden", A(bar, "data-state"));
    }

    [Fact]
    public void ScrollArea_vertical_only_area_with_wide_content_does_not_reserve_a_corner()
    {
        var controller = new ScrollController();
        var h = Harness(() => Area(controller, ScrollAreaType.Always, Rows(30, "width: 600px")));
        Assert.True(controller.MaxOffset.X > 0.5, "the test needs wide content");
        Assert.Empty(Slots(h, "scroll-area-corner"));
        var root = Slot(h, "scroll-area").GetBoundingClientRect();
        Assert.Equal(root.Bottom, Bar(h, "vertical").GetBoundingClientRect().Bottom, 1);
    }

    [Fact]
    public void ScrollArea_both_axes_reserve_the_corner_square()
    {
        var controller = new ScrollController();
        var h = Harness(() => Area(controller, ScrollAreaType.Always, Rows(30, "width: 600px"), ScrollAreaOrientation.Both));
        var root = Slot(h, "scroll-area").GetBoundingClientRect();
        Assert.Equal(root.Bottom - 10, Bar(h, "vertical").GetBoundingClientRect().Bottom, 1);
        Assert.Equal(root.Right - 10, Bar(h, "horizontal").GetBoundingClientRect().Right, 1);
        Assert.Equal("visible", A(Slot(h, "scroll-area-corner"), "data-state"));
    }

    [Fact]
    public void ScrollArea_wheel_over_the_scrollbar_scrolls_the_viewport_not_the_page()
    {
        var page = new ScrollController();
        var inner = new ScrollController();
        var h = Harness(() => new Div
        {
            ScrollController = page,
            Style = "height: 300px; overflow: auto",
            Children = [Area(inner, ScrollAreaType.Always, Rows(30)), new Div { Style = "height: 800px" }],
        });
        var bar = Bar(h, "vertical").GetBoundingClientRect();

        h.Wheel(bar.Center, -40);

        Assert.True(inner.OffsetY > 1, $"viewport did not scroll: {inner.OffsetY}");
        Assert.Equal(0, page.OffsetY, 1);
    }

    [Theory]
    [InlineData(ScrollAreaOrientation.Vertical)]
    [InlineData(ScrollAreaOrientation.Horizontal)]
    public void ScrollArea_short_track_still_allows_dragging_to_the_end(ScrollAreaOrientation orientation)
    {
        var controller = new ScrollController();
        bool horizontal = orientation == ScrollAreaOrientation.Horizontal;
        var h = Harness(() => new ScrollArea
        {
            Orientation = orientation,
            Type = ScrollAreaType.Always,
            ScrollController = controller,
            Rest = new AttributeDictionary { ["style"] = "height: 20px; width: 20px" },
            Children = [new Div { Style = "height: 200px; width: 200px" }],
        });
        var track = Slot(h, "scroll-area-scrollbar").GetBoundingClientRect();
        var thumb = Slot(h, "scroll-area-thumb").GetBoundingClientRect();
        Assert.True((horizontal ? controller.MaxOffset.X : controller.MaxOffset.Y) > 0);
        Assert.True(horizontal ? thumb.Right < track.Right - 1 : thumb.Bottom < track.Bottom - 1);

        var end = new Point(track.Right - 1, track.Bottom - 1);
        h.PointerDown(thumb.Center);
        h.PointerMove(end);
        h.PointerUp(end);
        if (horizontal) Assert.Equal(controller.MaxOffset.X, controller.OffsetX, 1);
        else Assert.Equal(controller.MaxOffset.Y, controller.OffsetY, 1);
    }

    [Fact]
    public void ScrollArea_thumb_drag_and_track_click_move_the_viewport_proportionally()
    {
        var controller = new ScrollController();
        var h = Harness(() => Area(controller, ScrollAreaType.Always, Rows(30)));
        var track = Bar(h, "vertical").GetBoundingClientRect();
        var thumb = Slot(h, "scroll-area-thumb").GetBoundingClientRect();
        double max = controller.MaxOffset.Y;
        Assert.True(thumb.Height >= 24 && thumb.Height < track.Height, $"thumb {thumb.Height} track {track.Height}");

        // Dragging the thumb by 20px moves the content by 20 / travel of the max offset.
        double travel = (track.Height - 2) - thumb.Height;
        var start = thumb.Center;
        h.PointerDown(start);
        h.PointerMove(new Point(start.X, start.Y + 20));
        h.PointerUp(new Point(start.X, start.Y + 20));
        Assert.Equal(20 / travel * max, controller.OffsetY, 1);

        // Clicking the bottom of the track jumps to the end.
        h.ClickAt(new Point(track.Center.X, track.Bottom - 2));
        Assert.Equal(max, controller.OffsetY, 1);
        var moved = Slot(h, "scroll-area-thumb").GetBoundingClientRect();
        Assert.Equal(track.Bottom - 1, moved.Bottom, 1);
    }

    // ------------------------------------------------------------------ Tabs

    static Tabs TabsOf(TabsActivationMode mode, Orientation orientation = Orientation.Horizontal) => new()
    {
        DefaultValue = "a",
        ActivationMode = mode,
        Orientation = orientation,
        Children =
        [
            new TabsList
            {
                Children =
                [
                    new TabsTrigger { Value = "a", Children = [new UIText("A")] },
                    new TabsTrigger { Value = "b", Disabled = true, Children = [new UIText("B")] },
                    new TabsTrigger { Value = "c", Children = [new UIText("C")] },
                ],
            },
            new TabsContent { Value = "a", Children = [new UIText("Panel A")] },
            new TabsContent { Value = "b", Children = [new UIText("Panel B")] },
            new TabsContent { Value = "c", Children = [new UIText("Panel C")] },
        ],
    };

    static string Active(UIHarness h) =>
        A(Slots(h, "tabs-trigger").Single(e => A(e, "data-state") == "active"), "id")![^1..];

    [Fact]
    public void Tabs_manual_activation_moves_focus_without_selecting_until_enter()
    {
        var h = Harness(() => TabsOf(TabsActivationMode.Manual));
        var triggers = Slots(h, "tabs-trigger");
        triggers[0].Focus(new FocusOptions { Origin = FocusOrigin.Keyboard });
        h.Frame();

        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Same(triggers[2], h.Focused); // skips the disabled trigger
        Assert.Equal("a", Active(h));

        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal("c", Active(h));
    }

    [Fact]
    public void Tabs_automatic_activation_selects_on_arrow_and_vertical_uses_up_down()
    {
        var h = Harness(() => TabsOf(TabsActivationMode.Automatic, Orientation.Vertical));
        var triggers = Slots(h, "tabs-trigger");
        Assert.Equal("vertical", A(Slot(h, "tabs-list"), "aria-orientation"));
        triggers[0].Focus(new FocusOptions { Origin = FocusOrigin.Keyboard });
        h.Frame();

        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Same(triggers[0], h.Focused);

        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Same(triggers[2], h.Focused);
        Assert.Equal("c", Active(h));

        h.Key(PhysicalKey.ArrowDown, "ArrowDown"); // loops
        Assert.Same(triggers[0], h.Focused);
        Assert.Equal("a", Active(h));
    }

    // ------------------------------------------------------------------ Accordion

    static Accordion AccordionOf(bool multiple, bool collapsible) => new()
    {
        Multiple = multiple,
        Collapsible = collapsible,
        DefaultValue = multiple ? "" : "one",
        Children =
        [
            Item("one"),
            new AccordionItem { Value = "two", Disabled = true, Children = [new AccordionTrigger { Children = [new UIText("two")] }] },
            Item("three"),
        ],
    };

    static AccordionItem Item(string value) => new()
    {
        Value = value,
        Children =
        [
            new AccordionTrigger { Children = [new UIText(value)] },
            new AccordionContent { Children = [new UIText(value + " body")] },
        ],
    };

    static string[] OpenItems(UIHarness h) =>
        Slots(h, "accordion-trigger").Where(e => A(e, "aria-expanded") == "true")
            .Select(e => e.TextContent.Trim()).ToArray();

    [Fact]
    public void Accordion_single_non_collapsible_keeps_one_item_open_and_collapsible_closes_it()
    {
        var locked = Harness(() => AccordionOf(multiple: false, collapsible: false));
        var triggers = Slots(locked, "accordion-trigger");
        locked.Click(triggers[0]);
        Assert.Equal(["one"], OpenItems(locked));
        locked.Click(triggers[2]);
        Assert.Equal(["three"], OpenItems(locked));

        var collapsible = Harness(() => AccordionOf(multiple: false, collapsible: true));
        collapsible.Click(Slots(collapsible, "accordion-trigger")[0]);
        Assert.Empty(OpenItems(collapsible));
    }

    [Fact]
    public void Accordion_multiple_toggles_items_independently_and_keyboard_skips_disabled()
    {
        var h = Harness(() => AccordionOf(multiple: true, collapsible: false));
        var triggers = Slots(h, "accordion-trigger");
        h.Click(triggers[0]);
        h.Click(triggers[2]);
        Assert.Equal(["one", "three"], OpenItems(h));
        h.Click(triggers[1]); // disabled
        Assert.Equal(["one", "three"], OpenItems(h));
        h.Click(triggers[0]);
        Assert.Equal(["three"], OpenItems(h));

        triggers[0].Focus(new FocusOptions { Origin = FocusOrigin.Keyboard });
        h.Frame();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Same(triggers[2], h.Focused);
        h.Key(PhysicalKey.Home, "Home");
        Assert.Same(triggers[0], h.Focused);
        h.Key(PhysicalKey.End, "End");
        Assert.Same(triggers[2], h.Focused);
    }

    // ------------------------------------------------------------------ Carousel

    [Fact]
    public void Carousel_api_raises_selected_for_every_index_change()
    {
        CarouselApi? api = null;
        var seen = new List<int>();
        var h = Harness(() => new Div
        {
            Style = "padding: 0 48px",
            Children =
            [
                new Carousel
                {
                    SetApi = a =>
                    {
                        if (api is not null) return;
                        api = a;
                        a.Selected += x => seen.Add(x.SelectedScrollSnap);
                    },
                    Children =
                    [
                        new CarouselContent
                        {
                            Children =
                            [
                                new CarouselItem { Children = [new UIText("1")] },
                                new CarouselItem { Children = [new UIText("2")] },
                                new CarouselItem { Children = [new UIText("3")] },
                            ],
                        },
                        new CarouselPrevious(),
                        new CarouselNext(),
                    ],
                },
            ],
        }, width: 640);

        Assert.NotNull(api);
        Assert.Empty(seen);
        h.Click(Slot(h, "carousel-next"));
        api!.ScrollTo(2);
        h.Frame();
        api.ScrollPrev();
        h.Frame();
        Assert.Equal([1, 2, 1], seen);
    }

    [Fact]
    public void Carousel_loop_with_a_single_page_cannot_scroll()
    {
        CarouselApi? api = null;
        var h = Harness(() => new Div
        {
            Style = "padding: 0 48px",
            Children =
            [
                new Carousel
                {
                    Loop = true,
                    SetApi = a => api = a,
                    Children =
                    [
                        new CarouselContent { Children = [new CarouselItem { Children = [new UIText("only")] }] },
                        new CarouselPrevious(),
                        new CarouselNext(),
                    ],
                },
            ],
        }, width: 640);

        Assert.False(api!.CanScrollPrev);
        Assert.False(api.CanScrollNext);
        Assert.True(Slot(h, "carousel-previous").IsDisabled);
        Assert.True(Slot(h, "carousel-next").IsDisabled);
    }

    // ------------------------------------------------------------------ Sidebar

    [Fact]
    public void Static_sidebar_nested_in_a_collapsed_sidebar_publishes_no_state_of_its_own()
    {
        var h = Harness(() => new SidebarProvider
        {
            DefaultOpen = false,
            AutoDetectMobile = false,
            Children =
            [
                new Sidebar
                {
                    Collapsible = SidebarCollapsible.Icon,
                    Children = [new Sidebar { Collapsible = SidebarCollapsible.None, Children = [new SidebarContent()] }],
                },
            ],
        }, width: 1024);

        var sidebars = Slots(h, "sidebar");
        Assert.Equal(2, sidebars.Count);
        Assert.Equal("collapsed", A(sidebars[0], "data-state"));
        Assert.Null(A(sidebars[1], "data-state"));
    }
}
