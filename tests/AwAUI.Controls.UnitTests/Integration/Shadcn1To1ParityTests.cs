using AwAUI.Controls.Primitives;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration;

/// <summary>Regression tests for the 1:1 shadcn/ui v4 parity fixes (P0 &amp; P1).</summary>
public class Shadcn1To1ParityTests
{
    static Shadcn1To1ParityTests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render, int width = 640, int height = 480) =>
        new(render, appStyleSheets: true, width: width, height: height);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static string Classes(Element e) => A(e, "class") ?? string.Empty;

    static Element Slot(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).First();

    static List<Element> Slots(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot);

    static IEnumerable<Element> Walk(Element root)
    {
        yield return root;
        foreach (var child in root.Children)
        {
            foreach (var d in Walk(child))
                yield return d;
        }
    }

    [Fact]
    public void CollapsibleContent_applies_user_class_only_to_inner_body()
    {
        var h = Harness(() => new Collapsible
        {
            DefaultOpen = true,
            Children =
            [
                new CollapsibleTrigger { Children = [new UIText("Toggle")] },
                new CollapsibleContent
                {
                    Class = "border p-4 custom-collapsible-body",
                    Children = [new UIText("Body")],
                },
            ],
        });

        var outer = Slot(h, "collapsible-content");
        var body = outer.Children[0];
        Assert.DoesNotContain("custom-collapsible-body", Classes(outer));
        Assert.Contains("custom-collapsible-body", Classes(body));
    }

    [Fact]
    public void Menubar_items_preserve_user_class()
    {
        var h = Harness(() => new Menubar
        {
            Children =
            [
                new MenubarMenu
                {
                    Children =
                    [
                        new MenubarTrigger { Children = [new UIText("File")] },
                        new MenubarContent
                        {
                            Children =
                            [
                                new MenubarItem { Class = "custom-mb-item", Children = [new UIText("New")] },
                                new MenubarCheckboxItem { Class = "custom-mb-check", Checked = true, Children = [new UIText("Wrap")] },
                                new MenubarRadioGroup
                                {
                                    Value = "a",
                                    Children =
                                    [
                                        new MenubarRadioItem { Value = "a", Class = "custom-mb-radio", Children = [new UIText("Opt A")] },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        });

        h.Click(Slot(h, "menubar-trigger"));

        Assert.Contains("custom-mb-item", Classes(Slot(h, "menubar-item")));
        Assert.Contains("custom-mb-check", Classes(Slot(h, "menubar-checkbox-item")));
        Assert.Contains("custom-mb-radio", Classes(Slot(h, "menubar-radio-item")));
    }

    [Fact]
    public void NavigationMenuContent_uses_data_motion_without_popup_motion_override()
    {
        var h = Harness(() => new NavigationMenu
        {
            DefaultValue = "start",
            Children =
            [
                new NavigationMenuList
                {
                    Children =
                    [
                        new NavigationMenuItem
                        {
                            Value = "start",
                            Children =
                            [
                                new NavigationMenuTrigger { Children = [new UIText("Start")] },
                                new NavigationMenuContent { Children = [new Div { Children = [new UIText("Pane")] }] },
                            ],
                        },
                    ],
                },
            ],
        });

        var content = Slot(h, "navigation-menu-content");
        Assert.DoesNotContain("animate-aw-popup-in", Classes(content));
        Assert.DoesNotContain("animate-aw-popup-out", Classes(content));
    }

    [Fact]
    public void Slider_inherits_DirectionProvider_rtl_and_anchors_range_from_right()
    {
        var h = Harness(() => new DirectionProvider
        {
            Dir = Direction.Rtl,
            Children =
            [
                new Slider { Min = 0, Max = 100, DefaultValue = 40 },
            ],
        });

        var root = Slot(h, "slider");
        var range = Slot(h, "slider-range");
        Assert.Equal("rtl", A(root, "dir"));
        Assert.DoesNotContain("left-0", Classes(range));

        var trackRect = Slot(h, "slider-track").GetBoundingClientRect();
        var rangeRect = range.GetBoundingClientRect();
        // In RTL, a 40% single-value slider fills from the right edge towards the left.
        Assert.True(Math.Abs(rangeRect.Right - trackRect.Right) < 2f,
            $"Expected RTL range right ({rangeRect.Right}) near track right ({trackRect.Right})");
        Assert.True(rangeRect.Left > trackRect.Left + trackRect.Width * 0.45f,
            $"Expected RTL 40% range left ({rangeRect.Left}) on right half of track ({trackRect.Left}..{trackRect.Right})");
    }

    [Fact]
    public void ScrollArea_ScrollBar_renders_overlay_track_and_thumb_synced_to_controller()
    {
        var items = new NodeList();
        for (int i = 0; i < 30; i++)
            items.Add(new Div { Style = "height:32px;", Children = [new UIText($"Row {i}")] });

        var h = Harness(() => new ScrollArea
        {
            Type = ScrollAreaType.Always,
            Rest = new AttributeDictionary { ["style"] = "height:128px;width:256px;" },
            Children =
            [
                new Div { Class = "flex flex-col", Children = items },
                new ScrollBar(),
            ],
        });
        h.Frame();

        var bar = Slot(h, "scroll-area-scrollbar");
        var thumb = Slot(h, "scroll-area-thumb");
        var barRect = bar.GetBoundingClientRect();
        var thumbRect = thumb.GetBoundingClientRect();
        Assert.True(barRect.Height > 50, $"Expected scrollbar track height > 50, got {barRect.Height}");
        Assert.True(thumbRect.Height >= 18 && thumbRect.Height < barRect.Height,
            $"Expected thumb height between 18 and {barRect.Height}, got {thumbRect.Height}");
    }

    sealed record Row(string Name);

    [Fact]
    public void DataTable_renders_custom_EmptyContent_and_icon_first_last_pagers()
    {
        var h = Harness(() => new DataTable<Row>
        {
            Rows = Array.Empty<Row>(),
            Columns = [new DataTableColumn<Row> { Key = "name", Header = "Name", Value = r => r.Name }],
            RowKey = r => r.Name,
            EmptyContent = new Div { Attributes = { ["data-slot"] = "custom-empty" }, Children = [new UIText("Nothing here")] },
        });

        Assert.NotNull(Slot(h, "custom-empty"));
        var firstBtn = h.FindAll(e => A(e, "aria-label") == "Go to first page").FirstOrDefault();
        var lastBtn = h.FindAll(e => A(e, "aria-label") == "Go to last page").FirstOrDefault();
        Assert.NotNull(firstBtn);
        Assert.NotNull(lastBtn);
    }

    [Fact]
    public void Chart_donut_meet_aspect_radar_hit_and_line_active_dot_work()
    {
        var h = Harness(() => new Div
        {
            Class = "flex flex-col gap-4 w-full",
            Children =
            [
                new Chart
                {
                    Kind = ChartKind.Line,
                    Labels = ["Jan", "Feb", "Mar"],
                    Series = [new("Desktop", [100, 200, 150])],
                    Height = 140,
                },
                new Chart
                {
                    Kind = ChartKind.Donut,
                    PreserveAspectRatio = "xMidYMid meet",
                    Labels = ["A", "B"],
                    Series = [new("Share", [50, 50])],
                    Height = 140,
                },
                new Chart
                {
                    Kind = ChartKind.Radar,
                    PreserveAspectRatio = "xMidYMid meet",
                    Labels = ["N", "E", "S", "W"],
                    Series = [new("Score", [80, 60, 90, 70])],
                    Height = 140,
                },
            ],
        }, width: 640, height: 520);

        var charts = Slots(h, "chart");
        Assert.Equal(3, charts.Count);

        // Hover Line chart center -> active dot should appear
        var linePlot = Walk(charts[0]).First(e => A(e, "data-slot") == "chart-plot");
        var lineRect = linePlot.GetBoundingClientRect();
        h.PointerMove(new Point(lineRect.Left + lineRect.Width * 0.5f, lineRect.Top + lineRect.Height * 0.5f), PointerButtons.None);
        Assert.NotEmpty(Slots(h, "chart-active-dot"));

        // Hover Radar chart upper-right -> tooltip should appear via RadarHit
        var radarPlot = Walk(charts[2]).First(e => A(e, "data-slot") == "chart-plot");
        var radarRect = radarPlot.GetBoundingClientRect();
        h.PointerMove(new Point(radarRect.Center.X + 20, radarRect.Center.Y - 10), PointerButtons.None);
        Assert.Contains(Walk(charts[2]), e => A(e, "data-slot") == "chart-tooltip");
    }

    [Fact]
    public void AlertAction_Carousel_SlidesPerView_ToggleGroupItem_override_and_AiElements_work()
    {
        string? copied = null;
        var h = Harness(() => new Div
        {
            Children =
            [
                new Alert
                {
                    Children =
                    [
                        new AlertTitle { Children = [new UIText("Notice")] },
                        new AlertDescription { Children = [new UIText("Details")] },
                        new AlertAction { Children = [new Button { Size = ButtonSize.Xs, Children = [new UIText("Act")] }] },
                    ],
                },
                new Carousel
                {
                    SlidesPerView = 3,
                    DefaultIndex = 1,
                    Children =
                    [
                        new CarouselContent
                        {
                            Children =
                            [
                                new CarouselItem { Class = "basis-1/3", Children = [new UIText("1")] },
                                new CarouselItem { Class = "basis-1/3", Children = [new UIText("2")] },
                                new CarouselItem { Class = "basis-1/3", Children = [new UIText("3")] },
                                new CarouselItem { Class = "basis-1/3", Children = [new UIText("4")] },
                            ],
                        },
                    ],
                },
                new ToggleGroup
                {
                    Variant = ToggleVariant.Default,
                    Size = ToggleSize.Default,
                    Children =
                    [
                        new ToggleGroupItem { Value = "a", Variant = ToggleVariant.Outline, Size = ToggleSize.Sm, Children = [new UIText("A")] },
                    ],
                },
                new FileTreeFile { Name = "App.awaui", Selected = true },
                new Terminal { Title = "build", Output = "ok", ExitCode = 1, OnCopy = s => copied = s },
            ],
        });

        Assert.NotNull(Slot(h, "alert-action"));
        var item = Slot(h, "toggle-group-item");
        Assert.Equal("outline", A(item, "data-variant"));
        Assert.Equal("sm", A(item, "data-size"));

        var file = Slot(h, "file-tree-file");
        Assert.Equal("true", A(file, "aria-selected"));
        Assert.Equal("true", A(file, "data-selected"));

        var copyBtn = h.FindAll(e => A(e, "aria-label") == "Copy output").First();
        h.Click(copyBtn);
        Assert.Equal("ok", copied);
    }
}
