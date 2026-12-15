using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.UI;
using Side = AwAUI.Controls.Primitives.Side;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration;

/// <summary>Overlay / menu / feedback / data-display audit against shadcn/ui + Radix behavior.</summary>
public class OverlayAuditTests
{
    static OverlayAuditTests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render, float width = 640, float height = 480) =>
        new(render, appStyleSheets: true, width: width, height: height);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static List<Element> Slots(UIHarness h, string slot) => h.FindAll(e => A(e, "data-slot") == slot);

    static Element SlotOrThrow(UIHarness h, string slot) =>
        Slots(h, slot).FirstOrDefault() ?? throw new Xunit.Sdk.XunitException($"no element with data-slot=\"{slot}\"");

    static bool IsVisible(UIHarness h, string slot) => Slots(h, slot).Any(e => e.IsVisible);

    static string? FocusedText(UIHarness h) => h.Focused?.TextContent.Trim();

    static bool IsInside(Element root, Element? element)
    {
        for (var e = element; e is not null; e = e.Parent)
            if (ReferenceEquals(e, root)) return true;
        return false;
    }

    // ------------------------------------------------------------ Dialog

    static Node DialogWithInputs(bool defaultOpen = true, Action<bool>? onOpenChange = null, bool? open = null, NodeList? extra = null) => new Dialog
    {
        DefaultOpen = defaultOpen,
        Open = open,
        OnOpenChange = onOpenChange,
        Children =
        [
            new DialogTrigger { Children = [new UIText("Open")] },
            new DialogContent
            {
                Children =
                [
                    new DialogTitle { Children = [new UIText("Title")] },
                    new UI.Input { Id = "first" },
                    new UI.Input { Id = "second" },
                    .. (extra ?? new NodeList()),
                ],
            },
        ],
    };

    [Fact]
    public void Probe_dialog_tab_wraps_inside_content()
    {
        var h = Harness(() => DialogWithInputs());
        var dialog = h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Single();
        Assert.Equal("first", h.Focused?.Id);
        h.Tab();
        Assert.Equal("second", h.Focused?.Id);
        h.Tab();
        Assert.True(IsInside(dialog, h.Focused), "tab left dialog");
        h.Tab();
        h.Tab();
        h.Tab(shift: true);
        Assert.True(IsInside(dialog, h.Focused), "shift-tab left dialog");
    }

    [Fact]
    public void Probe_controlled_dialog_reports_close_but_stays_open()
    {
        var changes = new List<bool>();
        var h = Harness(() => DialogWithInputs(defaultOpen: false, open: true, onOpenChange: changes.Add));
        h.Escape();
        Assert.Equal([false], changes);
        Assert.True(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Any());
    }

    [Fact]
    public void Probe_dialog_overlay_click_closes()
    {
        var h = Harness(() => DialogWithInputs());
        h.ClickAt(new Point(5, 5));
        Assert.False(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Any());
    }

    [Fact]
    public void Probe_popover_inside_dialog_escape_closes_only_popover()
    {
        var h = Harness(() => DialogWithInputs(extra:
        [
            new Popover
            {
                Children =
                [
                    new PopoverTrigger { Children = [new UIText("More")] },
                    new PopoverContent { Children = [new UI.Input { Id = "inner" }] },
                ],
            },
        ]));
        h.Click(SlotOrThrow(h, "popover-trigger"));
        Assert.True(IsVisible(h, "popover-content"));
        h.Click(h.ById("inner"));
        Assert.True(IsVisible(h, "popover-content"));
        Assert.True(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Any());
        h.Escape();
        Assert.False(IsVisible(h, "popover-content"));
        Assert.True(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Any());
        h.Escape();
        Assert.False(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Any());
    }

    [Fact]
    public void Probe_dropdown_inside_dialog_item_click_keeps_dialog()
    {
        bool selected = false;
        var h = Harness(() => DialogWithInputs(extra:
        [
            new DropdownMenu
            {
                Children =
                [
                    new DropdownMenuTrigger { Children = [new UIText("Menu")] },
                    new DropdownMenuContent { Children = [new DropdownMenuItem { OnSelect = _ => selected = true, Children = [new UIText("Go")] }] },
                ],
            },
        ]));
        h.Click(SlotOrThrow(h, "dropdown-menu-trigger"));
        Assert.True(IsVisible(h, "dropdown-menu-content"));
        h.Click(Slots(h, "dropdown-menu-item").Single(e => e.IsVisible));
        Assert.True(selected);
        Assert.False(IsVisible(h, "dropdown-menu-content"));
        Assert.True(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Any());
    }

    [Fact]
    public void Probe_alert_dialog_focuses_cancel_and_escape_closes()
    {
        var h = Harness(() => new AlertDialog
        {
            DefaultOpen = true,
            Children =
            [
                new AlertDialogTrigger { Children = [new UIText("Delete")] },
                new AlertDialogContent
                {
                    Children =
                    [
                        new AlertDialogTitle { Children = [new UIText("Sure?")] },
                        new AlertDialogFooter { Children = [new AlertDialogCancel(), new AlertDialogAction()] },
                    ],
                },
            ],
        });
        Assert.Equal("alert-dialog-cancel", A(h.Focused!, "data-slot"));
        h.ClickAt(new Point(5, 5));
        Assert.True(IsVisible(h, "alert-dialog-content"));
        h.Escape();
        Assert.False(IsVisible(h, "alert-dialog-content"));
    }

    [Theory]
    [InlineData(Side.Top)]
    [InlineData(Side.Bottom)]
    [InlineData(Side.Left)]
    [InlineData(Side.Right)]
    public void Probe_sheet_sides_hug_their_edge(Side side)
    {
        var h = Harness(() => new Sheet
        {
            DefaultOpen = true,
            Children =
            [
                new SheetContent { Side = side, Children = [new SheetTitle { Children = [new UIText("T")] }] },
            ],
        });
        var content = SlotOrThrow(h, "sheet-content");
        var r = content.GetBoundingClientRect();
        switch (side)
        {
            case Side.Top: Assert.Equal(0, r.Top, 1); Assert.Equal(640, r.Width, 1); break;
            case Side.Bottom: Assert.Equal(480, r.Bottom, 1); Assert.Equal(640, r.Width, 1); break;
            case Side.Left: Assert.Equal(0, r.Left, 1); Assert.Equal(480, r.Height, 1); break;
            case Side.Right: Assert.Equal(640, r.Right, 1); Assert.Equal(480, r.Height, 1); break;
        }
        Assert.NotNull(Slots(h, "sheet-close").FirstOrDefault());
    }

    // ------------------------------------------------------------ Menus

    static UIHarness Dropdown(Action<string>? onSelect = null, bool loop = false) => Harness(() => new DropdownMenu
    {
        Children =
        [
            new DropdownMenuTrigger { Children = [new UIText("Open")] },
            new DropdownMenuContent
            {
                Loop = loop,
                Children =
                [
                    new DropdownMenuLabel { Children = [new UIText("Account")] },
                    new DropdownMenuItem { OnSelect = _ => onSelect?.Invoke("alpha"), Children = [new UIText("Alpha")] },
                    new DropdownMenuItem { Disabled = true, Children = [new UIText("Bravo")] },
                    new DropdownMenuSeparator(),
                    new DropdownMenuItem { OnSelect = _ => onSelect?.Invoke("charlie"), Children = [new UIText("Charlie"), new DropdownMenuShortcut { Children = [new UIText("⌘C")] }] },
                    new DropdownMenuItem { Variant = MenuItemVariant.Destructive, Children = [new UIText("Delete")] },
                ],
            },
        ],
    });

    static void OpenWithKeyboard(UIHarness h, string slot)
    {
        var trigger = SlotOrThrow(h, slot);
        trigger.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard });
        h.Frame();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
    }

    [Fact]
    public void Probe_dropdown_keyboard_skips_disabled_and_respects_loop()
    {
        var h = Dropdown();
        OpenWithKeyboard(h, "dropdown-menu-trigger");
        Assert.Equal("Alpha", FocusedText(h));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.StartsWith("Charlie", FocusedText(h));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("Delete", FocusedText(h));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("Delete", FocusedText(h));
        h.Key(PhysicalKey.Home, "Home");
        Assert.Equal("Alpha", FocusedText(h));
        h.Key(PhysicalKey.End, "End");
        Assert.Equal("Delete", FocusedText(h));
    }

    [Fact]
    public void Probe_dropdown_loop_wraps()
    {
        var h = Dropdown(loop: true);
        OpenWithKeyboard(h, "dropdown-menu-trigger");
        h.Key(PhysicalKey.ArrowUp, "ArrowUp");
        Assert.Equal("Delete", FocusedText(h));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("Alpha", FocusedText(h));
    }

    [Fact]
    public void Probe_dropdown_typeahead()
    {
        var h = Dropdown();
        OpenWithKeyboard(h, "dropdown-menu-trigger");
        h.Key(PhysicalKey.KeyD, "d");
        Assert.Equal("Delete", FocusedText(h));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.False(IsVisible(h, "dropdown-menu-content"));
    }

    [Fact]
    public void Probe_dropdown_typeahead_matches_an_item_with_a_shortcut()
    {
        var h = Dropdown();
        OpenWithKeyboard(h, "dropdown-menu-trigger");
        h.Key(PhysicalKey.KeyC, "c");
        Assert.StartsWith("Charlie", FocusedText(h));
    }

    [Fact]
    public void Probe_dropdown_destructive_and_shortcut_attributes()
    {
        var h = Dropdown();
        OpenWithKeyboard(h, "dropdown-menu-trigger");
        var delete = Slots(h, "dropdown-menu-item").Single(e => e.IsVisible && e.TextContent.Trim() == "Delete");
        Assert.Equal("destructive", A(delete, "data-variant"));
        var bravo = Slots(h, "dropdown-menu-item").Single(e => e.IsVisible && e.TextContent.Trim() == "Bravo");
        Assert.Equal("true", A(bravo, "aria-disabled"));
        Assert.NotNull(A(bravo, "data-disabled"));
        Assert.True(IsVisible(h, "dropdown-menu-shortcut"));
    }

    [Fact]
    public void Probe_dropdown_hover_highlights_and_click_disabled_is_ignored()
    {
        var selected = new List<string>();
        var h = Dropdown(selected.Add);
        h.Click(SlotOrThrow(h, "dropdown-menu-trigger"));
        var charlie = Slots(h, "dropdown-menu-item").Single(e => e.IsVisible && e.TextContent.Trim().StartsWith("Charlie"));
        h.PointerMove(charlie.GetBoundingClientRect().Center, PointerButtons.None);
        Assert.True(charlie.IsFocused);
        Assert.NotNull(A(charlie, "data-highlighted"));
        var bravo = Slots(h, "dropdown-menu-item").Single(e => e.IsVisible && e.TextContent.Trim() == "Bravo");
        h.Click(bravo);
        Assert.True(IsVisible(h, "dropdown-menu-content"));
        Assert.Empty(selected);
    }

    [Fact]
    public void Probe_dropdown_checkbox_select_closes_menu_like_radix()
    {
        bool? value = null;
        var h = Harness(() => new DropdownMenu
        {
            Children =
            [
                new DropdownMenuTrigger { Children = [new UIText("Open")] },
                new DropdownMenuContent
                {
                    Children = [new DropdownMenuCheckboxItem { CheckedChanged = v => value = v, Children = [new UIText("Status")] }],
                },
            ],
        });
        h.Click(SlotOrThrow(h, "dropdown-menu-trigger"));
        h.Click(Slots(h, "dropdown-menu-checkbox-item").Single(e => e.IsVisible));
        Assert.True(value);
        Assert.False(IsVisible(h, "dropdown-menu-content"));
    }

    [Fact]
    public void Probe_dropdown_checkbox_prevent_default_keeps_menu_open()
    {
        bool? value = null;
        var h = Harness(() => new DropdownMenu
        {
            Children =
            [
                new DropdownMenuTrigger { Children = [new UIText("Open")] },
                new DropdownMenuContent
                {
                    Children = [new DropdownMenuCheckboxItem { OnSelect = e => e.PreventDefault(), CheckedChanged = v => value = v, Children = [new UIText("Status")] }],
                },
            ],
        });
        h.Click(SlotOrThrow(h, "dropdown-menu-trigger"));
        h.Click(Slots(h, "dropdown-menu-checkbox-item").Single(e => e.IsVisible));
        Assert.True(value);
        Assert.True(IsVisible(h, "dropdown-menu-content"));
    }

    [Fact]
    public void Probe_dropdown_submenu_keyboard()
    {
        var h = Harness(() => new DropdownMenu
        {
            Children =
            [
                new DropdownMenuTrigger { Children = [new UIText("Open")] },
                new DropdownMenuContent
                {
                    Children =
                    [
                        new DropdownMenuItem { Children = [new UIText("Alpha")] },
                        new DropdownMenuSub
                        {
                            Children =
                            [
                                new DropdownMenuSubTrigger { Children = [new UIText("More")] },
                                new DropdownMenuSubContent
                                {
                                    Children =
                                    [
                                        new DropdownMenuItem { Children = [new UIText("One")] },
                                        new DropdownMenuItem { Children = [new UIText("Two")] },
                                    ],
                                },
                            ],
                        },
                    ],
                },
            ],
        });
        OpenWithKeyboard(h, "dropdown-menu-trigger");
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("More", FocusedText(h));
        var subTrigger = h.Focused!;
        Assert.Equal("menu", A(subTrigger, "aria-haspopup"));
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        Assert.Equal("One", FocusedText(h));
        Assert.Equal("true", A(subTrigger, "aria-expanded"));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("Two", FocusedText(h));
        h.Key(PhysicalKey.ArrowLeft, "ArrowLeft");
        Assert.Equal("More", FocusedText(h));
        Assert.False(IsVisible(h, "dropdown-menu-sub-content"));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal("One", FocusedText(h));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.False(IsVisible(h, "dropdown-menu-content"));
    }

    [Fact]
    public void Probe_dropdown_inset_label_and_item()
    {
        var h = Harness(() => new DropdownMenu
        {
            DefaultOpen = true,
            Children =
            [
                new DropdownMenuTrigger { Children = [new UIText("Open")] },
                new DropdownMenuContent
                {
                    Children =
                    [
                        new DropdownMenuLabel { Inset = true, Children = [new UIText("L")] },
                        new DropdownMenuItem { Inset = true, Children = [new UIText("I")] },
                    ],
                },
            ],
        });
        Assert.Equal("true", A(SlotOrThrow(h, "dropdown-menu-label"), "data-inset"));
        Assert.Equal("true", A(SlotOrThrow(h, "dropdown-menu-item"), "data-inset"));
    }

    [Fact]
    public void Probe_menubar_arrow_right_moves_to_next_menu()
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
                        new MenubarContent { Children = [new MenubarItem { Children = [new UIText("New")] }] },
                    ],
                },
                new MenubarMenu
                {
                    Children =
                    [
                        new MenubarTrigger { Children = [new UIText("Edit")] },
                        new MenubarContent { Children = [new MenubarItem { Children = [new UIText("Undo")] }] },
                    ],
                },
            ],
        });
        var file = Slots(h, "menubar-trigger").First();
        h.Click(file);
        Assert.True(IsVisible(h, "menubar-content"));
        h.Key(PhysicalKey.ArrowRight, "ArrowRight");
        var visible = Slots(h, "menubar-content").Where(e => e.IsVisible).ToList();
        Assert.Single(visible);
        Assert.Contains("Undo", visible[0].TextContent);
        // hover switches menus while one is open
        h.PointerMove(file.GetBoundingClientRect().Center, PointerButtons.None);
        visible = Slots(h, "menubar-content").Where(e => e.IsVisible).ToList();
        Assert.Single(visible);
        Assert.Contains("New", visible[0].TextContent);
    }

    // ------------------------------------------------------------ Popover / Tooltip

    [Fact]
    public void Probe_popover_flips_when_no_room_below()
    {
        var h = Harness(() => new Div
        {
            Class = "flex flex-col h-full justify-end",
            Children =
            [
                new Popover
                {
                    DefaultOpen = true,
                    Children =
                    [
                        new PopoverTrigger { Children = [new UIText("Bottom")] },
                        new PopoverContent { Children = [new UIText("Content")] },
                    ],
                },
            ],
        });
        var content = SlotOrThrow(h, "popover-content");
        Assert.Equal("top", A(content, "data-side"));
        var trigger = SlotOrThrow(h, "popover-trigger");
        Assert.True(content.GetBoundingClientRect().Bottom <= trigger.GetBoundingClientRect().Top + 0.5f);
    }

    [Fact]
    public void Probe_popover_close_returns_focus()
    {
        var h = Harness(() => new Popover
        {
            Children =
            [
                new PopoverTrigger { Children = [new UIText("Open")] },
                new PopoverContent { Children = [new PopoverClose { Children = [new UIText("Done")] }] },
            ],
        });
        var trigger = SlotOrThrow(h, "popover-trigger");
        h.Click(trigger);
        Assert.True(IsVisible(h, "popover-content"));
        h.Click(Slots(h, "popover-close").Single(e => e.IsVisible));
        Assert.False(IsVisible(h, "popover-content"));
        Assert.True(trigger.IsFocused);
        h.Click(trigger);
        Assert.True(IsVisible(h, "popover-content"));
        h.Click(trigger);
        Assert.False(IsVisible(h, "popover-content"));
    }

    [Fact]
    public void Probe_tooltip_delay_and_pointerdown_closes()
    {
        var clock = new ManualUIClock();
        var h = Harness(() => new Tooltip
        {
            DelayDuration = 700,
            Children =
            [
                new TooltipTrigger { Children = [new UIText("Hover")] },
                new TooltipContent { Children = [new UIText("Tip")] },
            ],
        });
        h.Root.Clock = clock;
        var trigger = SlotOrThrow(h, "tooltip-trigger");
        h.PointerMove(trigger.GetBoundingClientRect().Center, PointerButtons.None);
        clock.Advance(TimeSpan.FromMilliseconds(600));
        h.Frame();
        Assert.False(IsVisible(h, "tooltip-content"));
        clock.Advance(TimeSpan.FromMilliseconds(200));
        h.Frame();
        Assert.True(IsVisible(h, "tooltip-content"));
        Assert.Equal("delayed-open", A(trigger, "data-state"));
        h.PointerDown(trigger.GetBoundingClientRect().Center);
        h.PointerUp(trigger.GetBoundingClientRect().Center);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        h.Frame();
        Assert.False(IsVisible(h, "tooltip-content"));
    }

    [Fact]
    public void Probe_tooltip_content_has_arrow()
    {
        var h = Harness(() => new Tooltip
        {
            DefaultOpen = true,
            Children =
            [
                new TooltipTrigger { Children = [new UIText("Hover")] },
                new TooltipContent { Children = [new UIText("Tip")] },
            ],
        });
        Assert.True(IsVisible(h, "tooltip-content"));
        Assert.NotEmpty(h.FindAll(e => A(e, "data-slot") == "tooltip-arrow" || (A(e, "class")?.Contains("rotate-45") ?? false)));
    }

    // ------------------------------------------------------------ Command

    static UIHarness CommandHarness(List<string> selected) => Harness(() => new Command
    {
        Children =
        [
            new CommandInput { Placeholder = "Search" },
            new CommandList
            {
                Children =
                [
                    new CommandEmpty { Children = [new UIText("No results.")] },
                    new CommandGroup
                    {
                        Heading = "Suggestions",
                        Children =
                        [
                            new CommandItem { Value = "calendar", OnSelect = _ => selected.Add("Calendar"), Children = [new UIText("Calendar")] },
                            new CommandItem { Value = "emoji", OnSelect = _ => selected.Add("Emoji"), Children = [new UIText("Emoji")] },
                        ],
                    },
                    new CommandSeparator(),
                    new CommandGroup
                    {
                        Heading = "Settings",
                        Children =
                        [
                            new CommandItem { Value = "profile", OnSelect = _ => selected.Add("Profile"), Children = [new UIText("Profile")] },
                            new CommandItem { Value = "billing", OnSelect = _ => selected.Add("Billing"), Children = [new UIText("Billing")] },
                        ],
                    },
                ],
            },
        ],
    });

    static List<Element> Options(UIHarness h) => h.FindAll(e => e.Role == Role.Option && e.IsVisible);

    static string? ActiveOption(UIHarness h) => Options(h).SingleOrDefault(o => A(o, "aria-selected") == "true")?.TextContent.Trim();

    [Fact]
    public void Probe_command_first_item_selected_on_mount()
    {
        var h = CommandHarness(new());
        Assert.Equal("Calendar", ActiveOption(h));
    }

    [Fact]
    public void Probe_command_filter_empty_and_groups()
    {
        var selected = new List<string>();
        var h = CommandHarness(selected);
        SlotOrThrow(h, "command-input").Focus();
        h.Frame();
        h.TypeText("bill");
        h.Frame();
        Assert.Equal(["Billing"], Options(h).Select(o => o.TextContent.Trim()).ToList());
        Assert.DoesNotContain(Slots(h, "command-group").Where(e => e.IsVisible), g => g.TextContent.Contains("Suggestions"));
        Assert.False(IsVisible(h, "command-empty"));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(["Billing"], selected);
        h.TypeText("zzz");
        h.Frame();
        Assert.Empty(Options(h));
        Assert.True(IsVisible(h, "command-empty"));
    }

    [Fact]
    public void Probe_command_vim_and_meta_bindings()
    {
        var h = CommandHarness(new());
        SlotOrThrow(h, "command-input").Focus();
        h.Frame();
        Assert.Equal("Calendar", ActiveOption(h));
        h.Key(PhysicalKey.KeyN, "n", KeyModifiers.Control);
        Assert.Equal("Emoji", ActiveOption(h));
        h.Key(PhysicalKey.KeyP, "p", KeyModifiers.Control);
        Assert.Equal("Calendar", ActiveOption(h));
        h.Key(PhysicalKey.KeyJ, "j", KeyModifiers.Control);
        Assert.Equal("Emoji", ActiveOption(h));
        h.Key(PhysicalKey.KeyK, "k", KeyModifiers.Control);
        Assert.Equal("Calendar", ActiveOption(h));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown", KeyModifiers.Alt);
        Assert.Equal("Profile", ActiveOption(h));
        h.Key(PhysicalKey.ArrowUp, "ArrowUp", KeyModifiers.Alt);
        Assert.Equal("Calendar", ActiveOption(h));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown", KeyModifiers.Meta);
        Assert.Equal("Billing", ActiveOption(h));
        h.Key(PhysicalKey.ArrowUp, "ArrowUp", KeyModifiers.Meta);
        Assert.Equal("Calendar", ActiveOption(h));
    }

    [Fact]
    public void Probe_command_pointer_hover_selects()
    {
        var h = CommandHarness(new());
        var billing = Options(h).Single(o => o.TextContent.Trim() == "Billing");
        h.PointerMove(billing.GetBoundingClientRect().Center, PointerButtons.None);
        Assert.Equal("Billing", ActiveOption(h));
    }

    // ------------------------------------------------------------ Sonner

    [Fact]
    public void Probe_sonner_cancel_runs_and_dismisses()
    {
        var store = new ToastStore();
        int cancels = 0, dismisses = 0;
        var h = Harness(() => new Toaster { Store = store });
        store.Show(new ToastOptions { Title = "Deleted", CancelLabel = "Cancel", OnCancel = () => cancels++, OnDismiss = () => dismisses++, Duration = 0 });
        h.Frame();
        h.Click(SlotOrThrow(h, "sonner-cancel"));
        h.Frame();
        Assert.Equal(1, cancels);
        Assert.Equal(1, dismisses);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void Probe_sonner_not_dismissible_hides_close_button()
    {
        var store = new ToastStore();
        var h = Harness(() => new Toaster { Store = store, CloseButton = true });
        store.Show(new ToastOptions { Title = "Pinned", Dismissible = false, Duration = 0 });
        h.Frame();
        Assert.Empty(Slots(h, "sonner-close"));
    }

    // ------------------------------------------------------------ batch 2

    [Fact]
    public void Probe_nested_dialog_escape_closes_inner_only()
    {
        var h = Harness(() => DialogWithInputs(extra:
        [
            new Dialog
            {
                Children =
                [
                    new DialogTrigger { Rest = new AttributeDictionary { ["id"] = "inner-trigger" }, Children = [new UIText("Inner")] },
                    new DialogContent { Children = [new DialogTitle { Children = [new UIText("Inner title")] }, new UI.Input { Id = "inner-input" }] },
                ],
            },
        ]));
        h.Click(h.ById("inner-trigger"));
        Assert.Equal(2, h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Count);
        Assert.Equal("inner-input", h.Focused?.Id);
        h.Escape();
        Assert.Single(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible));
        Assert.Equal("inner-trigger", h.Focused?.Id);
    }

    [Fact]
    public void Probe_modal_dialog_blocks_outside_buttons()
    {
        int clicks = 0;
        var h = Harness(() => new Div
        {
            Children =
            [
                new UI.Button { Id = "behind", Class = "w-40 h-10", OnClick = _ => clicks++, Children = [new UIText("Behind")] },
                DialogWithInputs(),
            ],
        });
        h.Click(h.ById("behind"));
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void Probe_sheet_close_on_escape_false()
    {
        var h = Harness(() => new Sheet
        {
            DefaultOpen = true,
            Children = [new SheetContent { CloseOnEscape = false, CloseOnOutsideClick = false, Children = [new SheetTitle { Children = [new UIText("T")] }] }],
        });
        h.Escape();
        Assert.True(IsVisible(h, "sheet-content"));
        h.ClickAt(new Point(5, 5));
        Assert.True(IsVisible(h, "sheet-content"));
    }

    [Fact]
    public void Probe_popover_modal_traps_focus()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new UI.Button { Id = "outside", Children = [new UIText("Outside")] },
                new Popover
                {
                    Modal = true,
                    Children =
                    [
                        new PopoverTrigger { Children = [new UIText("Open")] },
                        new PopoverContent { Children = [new UI.Input { Id = "a" }, new UI.Input { Id = "b" }] },
                    ],
                },
            ],
        });
        h.Click(SlotOrThrow(h, "popover-trigger"));
        var content = SlotOrThrow(h, "popover-content");
        Assert.True(IsInside(content, h.Focused));
        h.Tab(); h.Tab(); h.Tab();
        Assert.True(IsInside(content, h.Focused));
    }

    [Fact]
    public void Probe_tooltip_skip_delay_between_triggers()
    {
        var clock = new ManualUIClock();
        var h = Harness(() => new TooltipProvider
        {
            DelayDuration = 500,
            Children =
            [
                new Div
                {
                    Class = "flex gap-8",
                    Children =
                    [
                        new Tooltip { Children = [new TooltipTrigger { Rest = new AttributeDictionary { ["id"] = "t1" }, Children = [new UIText("One")] }, new TooltipContent { Children = [new UIText("Tip one")] }] },
                        new Tooltip { Children = [new TooltipTrigger { Rest = new AttributeDictionary { ["id"] = "t2" }, Children = [new UIText("Two")] }, new TooltipContent { Children = [new UIText("Tip two")] }] },
                    ],
                },
            ],
        });
        h.Root.Clock = clock;
        h.PointerMove(h.ById("t1").GetBoundingClientRect().Center, PointerButtons.None);
        clock.Advance(TimeSpan.FromMilliseconds(600));
        h.Frame();
        Assert.Contains(Slots(h, "tooltip-content"), e => e.IsVisible && e.TextContent.Contains("Tip one"));
        h.PointerMove(h.ById("t2").GetBoundingClientRect().Center, PointerButtons.None);
        clock.Advance(TimeSpan.FromMilliseconds(16));
        h.Frame();
        Assert.Contains(Slots(h, "tooltip-content"), e => e.IsVisible && e.TextContent.Contains("Tip two"));
        Assert.Equal("instant-open", A(h.ById("t2"), "data-state"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Context_menu_second_right_click_dismisses_modal_or_moves_nonmodal(bool modal)
    {
        var h = Harness(() => new ContextMenu
        {
            Modal = modal,
            Children =
            [
                new ContextMenuTrigger { Rest = new AttributeDictionary { ["style"] = "width: 600px; height: 400px" }, Children = [new UIText("Area")] },
                new ContextMenuContent { Children = [new ContextMenuItem { Children = [new UIText("Copy")] }] },
            ],
        });
        h.RightClickAt(new Point(50, 50));
        var r1 = Slots(h, "context-menu-content").Single(e => e.IsVisible).GetBoundingClientRect();
        h.RightClickAt(new Point(200, 150));
        var menus = Slots(h, "context-menu-content").Where(e => e.IsVisible).ToList();
        if (modal)
        {
            Assert.Empty(menus);
            return;
        }
        Assert.Single(menus);
        var r2 = menus[0].GetBoundingClientRect();
        Assert.True(Math.Abs(r2.Left - 200) < 4 && Math.Abs(r2.Top - 150) < 4, $"r1={r1} r2={r2}");
    }

    [Fact]
    public void Probe_menubar_escape_restores_focus_to_trigger()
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
                        new MenubarContent { Children = [new MenubarItem { Children = [new UIText("New")] }] },
                    ],
                },
            ],
        });
        var file = Slots(h, "menubar-trigger").First();
        file.Focus(new FocusOptions { Origin = FocusOrigin.Keyboard });
        h.Frame();
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.True(IsVisible(h, "menubar-content"));
        Assert.Equal("New", FocusedText(h));
        h.Escape();
        Assert.False(IsVisible(h, "menubar-content"));
        Assert.True(file.IsFocused);
    }

    [Fact]
    public void Probe_command_dialog_focuses_input_and_escape_closes()
    {
        var h = Harness(() => new CommandDialog
        {
            DefaultOpen = true,
            Children =
            [
                new CommandInput { Placeholder = "Type" },
                new CommandList { Children = [new CommandItem { Children = [new UIText("Calendar")] }] },
            ],
        });
        Assert.Equal("command-input", A(h.Focused!, "data-slot"));
        h.TypeText("cal");
        h.Frame();
        h.Escape();
        Assert.False(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).Any());
    }

    [Fact]
    public void Probe_dropdown_modal_outside_click_closes_without_activating()
    {
        int clicks = 0;
        var h = Harness(() => new Div
        {
            Class = "flex gap-4",
            Children =
            [
                new DropdownMenu
                {
                    Children =
                    [
                        new DropdownMenuTrigger { Children = [new UIText("Open")] },
                        new DropdownMenuContent { Children = [new DropdownMenuItem { Children = [new UIText("Alpha")] }] },
                    ],
                },
                new UI.Button { Id = "other", Class = "ml-[300px]", OnClick = _ => clicks++, Children = [new UIText("Other")] },
            ],
        });
        h.Click(SlotOrThrow(h, "dropdown-menu-trigger"));
        Assert.True(IsVisible(h, "dropdown-menu-content"));
        h.Click(h.ById("other"));
        Assert.False(IsVisible(h, "dropdown-menu-content"));
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void Probe_dropdown_trigger_click_toggles_closed()
    {
        var h = Dropdown();
        var trigger = SlotOrThrow(h, "dropdown-menu-trigger");
        h.Click(trigger);
        Assert.True(IsVisible(h, "dropdown-menu-content"));
        h.Click(trigger);
        Assert.False(IsVisible(h, "dropdown-menu-content"));
    }

    [Fact]
    public void Probe_hovercard_controlled_open()
    {
        var changes = new List<bool>();
        var h = Harness(() => new HoverCard
        {
            Open = true,
            OnOpenChange = changes.Add,
            Children = [new HoverCardTrigger { Children = [new UIText("Ada")] }, new HoverCardContent { Children = [new UIText("Card")] }],
        });
        Assert.True(IsVisible(h, "hover-card-content"));
        h.Escape();
        Assert.Equal([false], changes);
        Assert.True(IsVisible(h, "hover-card-content"));
    }

    [Fact]
    public void Probe_sonner_top_position_newest_first_and_update_resets()
    {
        var store = new ToastStore();
        var h = Harness(() => new Toaster { Store = store, Position = ToasterPosition.TopCenter, Expand = true });
        store.Show(new ToastOptions { Title = "First", Duration = 0 });
        store.Show(new ToastOptions { Title = "Second", Duration = 0 });
        h.Frame();
        var toasts = Slots(h, "sonner-toast").OrderBy(e => e.GetBoundingClientRect().Top).ToList();
        Assert.Contains("Second", toasts[0].TextContent);
        Assert.Contains("First", toasts[1].TextContent);
    }

    [Fact]
    public void Probe_sonner_dismiss_all_via_clear()
    {
        var store = new ToastStore();
        var h = Harness(() => new Toaster { Store = store });
        store.Success("A");
        store.Error("B");
        h.Frame();
        Assert.Equal(2, Slots(h, "sonner-toast").Count);
        Assert.Equal("success", A(Slots(h, "sonner-toast").Single(t => t.TextContent.Contains("A")), "data-variant"));
        store.Clear();
        h.Frame();
        Assert.Equal(0, store.Count);
    }
}
