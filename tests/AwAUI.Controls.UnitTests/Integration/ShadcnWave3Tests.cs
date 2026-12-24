using System.Globalization;
using AwAUI.Controls.Primitives;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration;

/// <summary>Wave 3 regressions: Calendar, DatePicker, Carousel, Slider, ScrollArea/ScrollBar, Sidebar, Tooltip, Chart, DataTable, Form, CodeBlock.</summary>
public class ShadcnWave3Tests
{
    static ShadcnWave3Tests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 800, height: 600);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static Element Slot(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).First();

    static List<Element> Slots(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot);

    [Fact]
    public void Calendar_defaults_without_year_buttons_supports_dropdown_months_and_datepicker_icon()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new Calendar
                {
                    DefaultDisplayDate = new DateTime(2026, 1, 1),
                    CaptionLayout = CalendarCaptionLayout.DropdownMonths,
                    Culture = new CultureInfo("en-US"),
                },
                new DatePicker
                {
                    Invalid = true,
                    CaptionLayout = CalendarCaptionLayout.Dropdown,
                    Placeholder = "Select date",
                },
            ],
        });

        Assert.Empty(Slots(h, "calendar-previous-year"));
        Assert.Single(Slots(h, "calendar-month-select"));
        Assert.Empty(Slots(h, "calendar-year-select"));

        var trigger = Slot(h, "date-picker-trigger");
        Assert.Equal("true", A(trigger, "aria-invalid"));
        Assert.Single(Slots(h, "date-picker-icon"));
    }

    [Fact]
    public void Carousel_supports_vertical_keys_rtl_transform_size_prop_and_pointer_drag()
    {
        int? verticalIdx = null;
        var hv = Harness(() => new Carousel
        {
            Orientation = Orientation.Vertical,
            IndexChanged = i => verticalIdx = i,
            Children =
            [
                new CarouselContent
                {
                    Children =
                    [
                        new CarouselItem { Children = [new UIText("V1")] },
                        new CarouselItem { Children = [new UIText("V2")] },
                    ],
                },
                new CarouselPrevious { Size = ButtonSize.IconLg },
                new CarouselNext { Size = ButtonSize.IconLg },
            ],
        });

        Assert.Contains("size-10", A(Slot(hv, "carousel-next"), "class") ?? "");
        hv.Tab();
        hv.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal(1, verticalIdx);

        int? dragIdx = null;
        var hr = Harness(() => new Carousel
        {
            Dir = Direction.Rtl,
            IndexChanged = i => dragIdx = i,
            Children =
            [
                new CarouselContent
                {
                    Children =
                    [
                        new CarouselItem { Children = [new UIText("R1")] },
                        new CarouselItem { Children = [new UIText("R2")] },
                    ],
                },
            ],
        });

        var content = Slot(hr, "carousel-content");
        var center = content.GetBoundingClientRect().Center;
        // In RTL, dragging rightward moves to the next slide (+1), shifting transform positively.
        hr.PointerDown(center);
        hr.PointerMove(new Point(center.X + 80, center.Y));
        hr.PointerUp(new Point(center.X + 80, center.Y));
        hr.Frame();
        Assert.Equal(1, dragIdx);
        Assert.Contains("translateX(100%)", content.Children[0].InlineStyle);
    }

    [Fact]
    public void Slider_supports_vertical_orientation_and_on_value_commit()
    {
        double? committed = null;
        var h = Harness(() => new Slider
        {
            Orientation = Orientation.Vertical,
            DefaultValue = 50,
            OnValueCommit = v => committed = v,
        });

        var slider = Slot(h, "slider");
        Assert.Equal("vertical", A(slider, "data-orientation"));
        Assert.Equal("vertical", A(slider, "aria-orientation"));

        h.Tab();
        h.Key(PhysicalKey.ArrowUp, "ArrowUp");
        Assert.Equal(51, committed);
    }

    [Fact]
    public void ScrollArea_exports_scrollbar_and_sidebar_renders_custom_skeleton_and_sub_size()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new ScrollArea
                {
                    Children =
                    [
                        new Div { Children = [new UIText("Content")] },
                        new ScrollBar { Orientation = ScrollAreaOrientation.Horizontal },
                    ],
                },
                new SidebarProvider
                {
                    AutoDetectMobile = false,
                    Children =
                    [
                        new Sidebar
                        {
                            Children =
                            [
                                new SidebarContent
                                {
                                    Children =
                                    [
                                        new SidebarMenu
                                        {
                                            Children =
                                            [
                                                new SidebarMenuItem
                                                {
                                                    Children =
                                                    [
                                                        new SidebarMenuSkeleton { Children = [new UIText("Loading")] },
                                                        new SidebarMenuSub
                                                        {
                                                            Children =
                                                            [
                                                                new SidebarMenuSubItem
                                                                {
                                                                    Children = [new SidebarMenuSubButton { Size = SidebarMenuSubButtonSize.Sm, Children = [new UIText("Sub")] }],
                                                                },
                                                            ],
                                                        },
                                                    ],
                                                },
                                            ],
                                        },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        });

        Assert.Single(Slots(h, "scroll-area-scrollbar"));
        Assert.Single(Slots(h, "scroll-area-thumb"));
        Assert.Contains("overflow-auto", A(Slot(h, "scroll-area-viewport"), "class") ?? "");

        var desktopSidebar = Slot(h, "sidebar");
        Assert.True(desktopSidebar.IsVisible);
        Assert.Null(A(desktopSidebar, "data-mobile"));
        Assert.Contains("Loading", Slot(h, "sidebar-menu-skeleton").TextContent);
        Assert.Equal("sm", A(Slot(h, "sidebar-menu-sub-button"), "data-size"));
    }

    [Fact]
    public void TooltipProvider_skip_delay_opens_second_tooltip_immediately()
    {
        var h = Harness(() => new TooltipProvider
        {
            DelayDuration = 400,
            CloseDelayDuration = 0,
            SkipDelayDuration = 300,
            Children =
            [
                new Div
                {
                    Class = "flex gap-4",
                    Children =
                    [
                        new Tooltip
                        {
                            Children =
                            [
                                new TooltipTrigger { Children = [new UIText("First")] },
                                new TooltipContent { Children = [new UIText("Tip 1")] },
                            ],
                        },
                        new Tooltip
                        {
                            Children =
                            [
                                new TooltipTrigger { Children = [new UIText("Second")] },
                                new TooltipContent { Children = [new UIText("Tip 2")] },
                            ],
                        },
                    ],
                },
            ],
        });

        var clock = new ManualUIClock();
        h.Root.Clock = clock;

        var triggers = Slots(h, "tooltip-trigger");
        h.PointerMove(triggers[0].GetBoundingClientRect().Center, PointerButtons.None);
        clock.Advance(TimeSpan.FromMilliseconds(450));
        h.Frame();
        Assert.Single(Slots(h, "tooltip-content"));

        // Move off first and immediately onto second within 300ms skip-delay window.
        h.PointerMove(new Point(1, 1), PointerButtons.None);
        h.Frame();
        clock.Advance(TimeSpan.FromMilliseconds(50));
        h.PointerMove(triggers[1].GetBoundingClientRect().Center, PointerButtons.None);
        h.Frame();
        Assert.Contains(Slots(h, "tooltip-content"), c => c.TextContent.Contains("Tip 2"));
    }

    [Fact]
    public void Chart_supports_donut_radar_stacked_curved_yaxis_and_composable_tooltip()
    {
        var labels = new[] { "Jan", "Feb", "Mar", "Apr" };
        var series = new[]
        {
            new ChartDataSeries("Desktop", new double[] { 120, 200, 150, 280 }),
            new ChartDataSeries("Mobile", new double[] { 80, 110, 95, 160 }),
        };

        var h = Harness(() => new Div
        {
            Children =
            [
                new Chart { Kind = ChartKind.Donut, Labels = labels, Series = [series[0]], Height = 160 },
                new Chart { Kind = ChartKind.Radar, Labels = labels, Series = series, Height = 160 },
                new Chart { Kind = ChartKind.Area, Labels = labels, Series = series, Stacked = true, Curved = true, ShowYAxis = true, Height = 160 },
                new ChartTooltipContent
                {
                    Label = "Jan",
                    Indicator = ChartTooltipIndicator.Dashed,
                    Items = [("Desktop", "120", "var(--chart-1)")],
                },
                new ChartLegendContent { Items = ["Desktop"] },
            ],
        });

        Assert.Equal(3, Slots(h, "chart").Count);
        Assert.Single(Slots(h, "chart-y-axis"));
        Assert.Single(Slots(h, "chart-tooltip-content"));
        Assert.True(Slots(h, "chart-legend").Count >= 4);
    }

    sealed record Row(string Id, string Name, string Status);

    [Fact]
    public void DataTable_column_visibility_form_control_switch_and_codeblock_highlighting_work()
    {
        var controller = new FormController();
        string? copiedText = null;
        var h = Harness(() => new Div
        {
            Children =
            [
                new DataTable<Row>
                {
                    Rows = [new Row("1", "Alpha", "Active")],
                    Columns =
                    [
                        new DataTableColumn<Row> { Key = "name", Header = "Name", Value = r => r.Name },
                        new DataTableColumn<Row> { Key = "status", Header = "Status", Value = r => r.Status },
                    ],
                    ShowColumnVisibility = true,
                },
                new Form
                {
                    Controller = controller,
                    Children =
                    [
                        new FormField
                        {
                            Name = "alerts",
                            DefaultValue = "false",
                            Children =
                            [
                                new FormItem
                                {
                                    Children =
                                    [
                                        new FormControl { Children = [new Switch()] },
                                    ],
                                },
                            ],
                        },
                    ],
                },
                new CodeBlock
                {
                    Language = "csharp",
                    Code = "public var x = 42; // answer",
                    HighlightLines = new HashSet<int> { 1 },
                    OnCopy = text => copiedText = text,
                },
            ],
        });

        Assert.Single(Slots(h, "data-table-view-options"));

        // FormControl binds Switch to FormController.
        var sw = Slot(h, "switch");
        h.Click(sw);
        h.Frame();
        Assert.Equal("true", controller.GetValue("alerts"));

        // CodeBlock highlights tokens while preserving exact TextContent and line highlight.
        var code = Slot(h, "code-block-code");
        Assert.Equal("public var x = 42; // answer", code.TextContent);
        Assert.True(code.ElementChildren.Count >= 3, "Expected syntax-highlighted spans");
        Assert.Equal("true", A(Slot(h, "code-block-line"), "data-highlighted"));

        h.Click(Slot(h, "code-block-copy"));
        Assert.Equal("public var x = 42; // answer", copiedText);
    }
}
