using AwAUI.Controls.Primitives;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;
using PrimSide = AwAUI.Controls.Primitives.Side;

namespace AwAUI.Shadcn.Integration;

/// <summary>Wave 2 regressions: DisclosureMotion, AI chevrons, Drawer/Direction RTL, Sonner motion, NavigationMenu motion, micro-interactions.</summary>
public class ShadcnWave2Tests
{
    static ShadcnWave2Tests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 640, height: 480);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static Element Slot(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).First();

    static List<Element> Slots(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot);

    [Fact]
    public void Collapsible_and_trace_use_disclosure_motion_and_ai_triggers_rotate_chevrons()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new Collapsible
                {
                    DefaultOpen = true,
                    Children =
                    [
                        new CollapsibleTrigger { Children = [new UIText("Toggle")] },
                        new CollapsibleContent { Children = [new UIText("Body")] },
                    ],
                },
                new Trace
                {
                    Children =
                    [
                        new TraceCollapsible
                        {
                            DefaultOpen = true,
                            Children =
                            [
                                new TraceCollapsibleTrigger { Children = [new TraceLine { Children = [new TraceTitle { Children = [new UIText("Step")] }] }] },
                                new TraceCollapsibleContent { Children = [new UIText("Details")] },
                            ],
                        },
                    ],
                },
                new Reasoning
                {
                    Children =
                    [
                        new ReasoningTrigger { Title = "Think" },
                        new ReasoningContent { Children = [new UIText("...")] },
                    ],
                },
                new FileTree
                {
                    Children =
                    [
                        new FileTreeFolder { Name = "src", Children = [new FileTreeFile { Name = "App.cs" }] },
                    ],
                },
            ],
        });

        Assert.Contains("overflow-hidden", A(Slot(h, "collapsible-content"), "class") ?? "");
        Assert.Contains("overflow-hidden", A(Slot(h, "trace-collapsible-content"), "class") ?? "");

        var triggers = Slots(h, "collapsible-trigger");
        Assert.All(triggers, t => Assert.Contains("group/collapsible-trigger", A(t, "class") ?? ""));

        var svgs = h.FindAll(e => e.Tag == "svg");
        Assert.Contains(svgs, s => (A(s, "class") ?? "").Contains("group-data-[state=open]/collapsible-trigger:rotate-180"));
        Assert.Contains(svgs, s => (A(s, "class") ?? "").Contains("group-data-[state=open]/collapsible-trigger:rotate-90"));
    }

    [Fact]
    public void DirectionProvider_propagates_rtl_to_portaled_overlays_and_drawer_inline_sides()
    {
        var h = Harness(() => new DirectionProvider
        {
            Dir = Direction.Rtl,
            Children =
            [
                new Dialog
                {
                    DefaultOpen = true,
                    Children = [new DialogContent { Children = [new DialogTitle { Children = [new UIText("RTL Dialog")] }] }],
                },
                new Drawer
                {
                    DefaultOpen = true,
                    Direction = PrimSide.InlineStart,
                    Children = [new DrawerContent { ShowCloseButton = true, Children = [new DrawerTitle { Children = [new UIText("RTL Drawer")] }] }],
                },
            ],
        });

        var dialog = Slot(h, "dialog-content");
        Assert.Equal("rtl", A(dialog, "dir"));
        Assert.Contains("rtl:left-4", A(Slot(h, "dialog-close"), "class") ?? "");

        var drawer = Slot(h, "drawer-content");
        Assert.Equal("rtl", A(drawer, "dir"));
        Assert.Equal("right", A(drawer, "data-vaul-drawer-direction"));
        Assert.Contains("rtl:left-4", A(Slot(h, "drawer-close"), "class") ?? "");
    }

    [Fact]
    public void Drawer_drag_dismiss_keeps_offset_during_exit_and_resists_opposite_drag()
    {
        var h = Harness(() => new Drawer
        {
            DefaultOpen = true,
            Children =
            [
                new DrawerContent
                {
                    Rest = new AttributeDictionary { ["style"] = "width: 320px; height: 200px" },
                    Children = [new DrawerTitle { Children = [new UIText("Panel")] }],
                },
            ],
        });

        var content = Slot(h, "drawer-content");
        var initialRect = content.GetBoundingClientRect();
        var center = initialRect.Center;

        // Pulling upward on a bottom drawer produces gentle negative rubber-band offset via pure-composite VisualSlot override.
        h.PointerDown(center);
        h.PointerMove(new Point(center.X, center.Y - 100));
        h.Frame();
        Assert.True(content.HasVisualOverride);
        Assert.True(content.VisualOverride.TranslateY < 0f, $"Expected negative rubber-band TranslateY, got {content.VisualOverride.TranslateY}");
        var draggedRect = content.GetBoundingClientRect();
        Assert.True(draggedRect.Y < initialRect.Y);
        Assert.Equal(initialRect.Height, draggedRect.Height, 1);
        h.PointerUp(new Point(center.X, center.Y - 100));
        h.Frame();
        Assert.Equal("open", A(content, "data-state"));

        // Dragging down past threshold dismisses without snapping transform back to 0 first.
        var clock = new ManualUIClock();
        h.Root.Clock = clock;
        h.PointerDown(center);
        h.PointerMove(new Point(center.X, center.Y + 140));
        h.PointerUp(new Point(center.X, center.Y + 140));
        h.Frame();

        // While closing animation runs, drawer-content keeps its dragged translate3d offset.
        var closing = Slots(h, "drawer-content").FirstOrDefault();
        if (closing is not null)
        {
            Assert.Equal("closed", A(closing, "data-state"));
            Assert.Contains("translate3d(0px, 140px, 0px)", A(closing, "style") ?? "");
        }
    }

    [Fact]
    public void Sonner_pauses_all_stacked_toasts_on_region_hover_supports_exit_state_and_shorthands()
    {
        var store = new ToastStore();
        var h = Harness(() => new Toaster { Store = store, RichColors = true, CloseButton = true });
        var clock = new ManualUIClock();
        h.Root.Clock = clock;

        int cancelled = 0;
        store.Show(new ToastOptions { Title = "Older", Duration = 500 });
        store.Show(new ToastOptions { Title = "Newer", Duration = 2000, CancelLabel = "Ignore", OnCancel = () => cancelled++ });
        h.Frame();

        // Hover the front toast (#0): stacked toast #1 ("Older") must ALSO pause its 500ms timer!
        var front = Slots(h, "sonner-toast").First();
        h.PointerMove(front.GetBoundingClientRect().Center);
        clock.Advance(TimeSpan.FromMilliseconds(800));
        h.Frame();
        Assert.Equal(2, store.Count);

        // Cancel button runs OnCancel and dismisses, entering exiting closed state before exit timer finishes.
        h.Click(Slot(h, "sonner-cancel"));
        h.Frame();
        Assert.Equal(1, cancelled);
        Assert.Equal(1, store.Count);
        Assert.Contains(Slots(h, "sonner-toast"), t => A(t, "data-state") == "closed");

        // After exit animation duration (100ms), exiting toast unmounts cleanly.
        clock.Advance(TimeSpan.FromMilliseconds(120));
        h.Frame();
        Assert.DoesNotContain(Slots(h, "sonner-toast"), t => A(t, "data-state") == "closed");

        // Shorthand helpers work.
        store.Success("Done");
        store.Error("Oops");
        h.Frame();
        Assert.Equal(3, store.Count);
    }

    [Fact]
    public void NavigationMenu_exports_viewport_trigger_style_and_tracks_indicator()
    {
        Assert.Contains("inline-flex", NavigationMenuLink.TriggerStyle());

        var h = Harness(() => new NavigationMenu
        {
            DefaultValue = "docs",
            Children =
            [
                new NavigationMenuList
                {
                    Children =
                    [
                        new NavigationMenuItem
                        {
                            Value = "docs",
                            Children =
                            [
                                new NavigationMenuTrigger { Children = [new UIText("Docs")] },
                                new NavigationMenuContent { Children = [new NavigationMenuLink { Href = "#", Children = [new UIText("Intro")] }] },
                            ],
                        },
                        new NavigationMenuIndicator(),
                    ],
                },
                new NavigationMenuViewport(),
            ],
        });

        Assert.Single(Slots(h, "navigation-menu-viewport"));
        var content = Slot(h, "navigation-menu-content");
        Assert.False(string.IsNullOrEmpty(A(content, "data-motion")));

        var indicator = Slot(h, "navigation-menu-indicator");
        Assert.Equal("visible", A(indicator, "data-state"));
        Assert.True(indicator.GetBoundingClientRect().Width > 0);
    }

    [Fact]
    public void Progress_indeterminate_input_otp_caret_and_radio_dot_motion_apply()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new Progress { Value = null },
                new InputOTP
                {
                    MaxLength = 2,
                    Children = [new InputOTPGroup { Children = [new InputOTPSlot { Index = 0 }, new InputOTPSlot { Index = 1 }] }],
                },
                new RadioGroup
                {
                    DefaultValue = "a",
                    Children = [new RadioGroupItem { Value = "a" }],
                },
            ],
        });

        var indicator = Slot(h, "progress-indicator");
        Assert.Equal("indeterminate", A(indicator, "data-state"));
        Assert.Contains("aw-progress-indeterminate", indicator.ComputedStyle!.AnimationName.ToString() ?? "");

        var slot0 = Slots(h, "input-otp-slot")[0];
        h.Click(slot0);
        h.Frame();
        Assert.Equal("true", A(slot0, "data-fake-caret"));

        var radioIndicator = Slot(h, "radio-group-indicator");
        Assert.Contains("aw-radio-in", A(radioIndicator.ElementChildren[0], "class") ?? "");
    }

    [Fact]
    public void NavigationMenu_closes_reliably_on_outside_click_trigger_toggle_link_click_and_during_exit()
    {
        var clock = new ManualUIClock();
        int introClicks = 0;
        int docsClicks = 0;
        var h = Harness(() => new Div
        {
            Class = "p-6",
            Children =
            [
                new NavigationMenu
                {
                    Children =
                    [
                        new NavigationMenuList
                        {
                            Children =
                            [
                                new NavigationMenuItem
                                {
                                    Value = "getting-started",
                                    Children =
                                    [
                                        new NavigationMenuTrigger { Children = [new UIText("Getting Started")] },
                                        new NavigationMenuContent
                                        {
                                            Children =
                                            [
                                                new NavigationMenuLink { OnClick = _ => introClicks++, Children = [new UIText("Introduction")] },
                                                new NavigationMenuLink { Children = [new UIText("Installation")] },
                                            ],
                                        },
                                    ],
                                },
                                new NavigationMenuItem
                                {
                                    Value = "docs",
                                    Children =
                                    [
                                        new NavigationMenuLink { OnClick = _ => docsClicks++, Children = [new UIText("Documentation")] },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        });
        h.Root.Clock = clock;

        Element Trigger() => Slot(h, "navigation-menu-trigger");
        Element DocsLink() => h.FindAll(e => A(e, "data-slot") == "navigation-menu-link" && e.TextContent.Trim() == "Documentation").Single();
        bool PanelOpen() => Slots(h, "navigation-menu-content").Any(c => c.IsVisible && A(c, "data-state") == "open");
        bool PanelMounted() => Slots(h, "navigation-menu-content").Any(c => c.IsVisible);

        // 1. Click trigger -> click empty background -> must stay closed after 150ms exit (FocusScope must NOT reopen it).
        h.Click(Trigger());
        Assert.True(PanelOpen());
        h.PointerDown(new Point(600, 440));
        h.PointerUp(new Point(600, 440));
        clock.Advance(TimeSpan.FromMilliseconds(300));
        h.Frame();
        Assert.False(PanelMounted());
        Assert.Equal("false", A(Trigger(), "aria-expanded"));

        // 2. Click trigger -> click trigger again -> must close and stay closed.
        h.Click(Trigger());
        Assert.True(PanelOpen());
        h.Click(Trigger());
        clock.Advance(TimeSpan.FromMilliseconds(300));
        h.Frame();
        Assert.False(PanelMounted());
        Assert.Equal("false", A(Trigger(), "aria-expanded"));

        // 3. Click trigger -> click sibling Documentation link -> fires OnClick and stays closed.
        h.Click(Trigger());
        Assert.True(PanelOpen());
        h.Click(DocsLink());
        clock.Advance(TimeSpan.FromMilliseconds(300));
        h.Frame();
        Assert.Equal(1, docsClicks);
        Assert.False(PanelMounted());
        Assert.Equal("false", A(Trigger(), "aria-expanded"));

        // 4. Click trigger -> click Introduction link inside content -> fires OnClick and closes.
        h.Click(Trigger());
        Assert.True(PanelOpen());
        var intro = h.FindAll(e => A(e, "data-slot") == "navigation-menu-link" && e.TextContent.Trim() == "Introduction").Single();
        h.Click(intro);
        clock.Advance(TimeSpan.FromMilliseconds(300));
        h.Frame();
        Assert.Equal(1, introClicks);
        Assert.False(PanelMounted());
        Assert.Equal("false", A(Trigger(), "aria-expanded"));

        // 5. Open -> focus link inside -> click trigger -> closes (focusout must NOT close on down then reopen on click).
        h.Click(Trigger());
        Assert.True(PanelOpen());
        var intro2 = h.FindAll(e => A(e, "data-slot") == "navigation-menu-link" && e.TextContent.Trim() == "Introduction").Single();
        intro2.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard });
        h.Frame();
        h.Click(Trigger());
        clock.Advance(TimeSpan.FromMilliseconds(300));
        h.Frame();
        Assert.False(PanelMounted());
        Assert.Equal("false", A(Trigger(), "aria-expanded"));

        // 6. Moving pointer across exiting panel during 150ms exit animation must NOT reopen it.
        h.Click(Trigger());
        Assert.True(PanelOpen());
        var contentCenter = Slot(h, "navigation-menu-content").GetBoundingClientRect().Center;
        h.Click(Trigger());
        Assert.False(PanelOpen());
        h.PointerMove(contentCenter, PointerButtons.None);
        clock.Advance(TimeSpan.FromMilliseconds(400));
        h.Frame();
        Assert.False(PanelMounted());
        Assert.Equal("false", A(Trigger(), "aria-expanded"));
    }

    [Fact]
    public void AreaChart_pins_zero_baseline_for_positive_data_and_renders_curved_stacked_paths()
    {
        var series = new[]
        {
            new ChartDataSeries("Desktop", [186, 305, 237, 173, 209, 214]),
            new ChartDataSeries("Mobile", [80, 200, 120, 190, 130, 140]),
        };
        var labels = new[] { "Jan", "Feb", "Mar", "Apr", "May", "Jun" };
        var h = Harness(() => new Chart
        {
            Kind = ChartKind.Area,
            Series = series,
            Labels = labels,
            Stacked = true,
            Curved = true,
            ShowYAxis = true,
            Height = 200,
        });

        // Positive-only stacked area chart must start its Y-axis at 0 (never negative like -40).
        var yAxis = Slot(h, "chart-y-axis");
        var ticks = yAxis.ElementChildren.Select(e => e.TextContent.Trim()).ToList();
        Assert.Equal("0", ticks[^1]);
        Assert.DoesNotContain(ticks, t => t.StartsWith('-'));

        // Curved stacked areas render valid non-empty SVG geometry for both series.
        var svgLayers = h.FindAll(e => e is SvgElement && e.IsVisible).Cast<SvgElement>().ToList();
        Assert.True(svgLayers.Count >= 2);
        Assert.All(svgLayers, s => Assert.True(s.Document is not null && !s.Document.IsEmpty));
    }
}
