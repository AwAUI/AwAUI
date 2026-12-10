using AwAUI.Controls.Primitives;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Css.Cascade;
using AwAUI.Graphics;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration;

/// <summary>Wave 1 regressions: CSS tokens, S2 popper rules, utilities, and P0/P1 component fixes.</summary>
public class ShadcnWave1Tests
{
    static ShadcnWave1Tests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 640, height: 480);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static Element Slot(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).First();

    static List<Element> Slots(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot);

    [Fact]
    public void Sidebar_css_tokens_resolve_in_light_and_dark_themes()
    {
        var h = Harness(() =>
        {
            var probe = new Div
            {
                Class = "bg-sidebar text-sidebar-foreground border border-sidebar-border",
                Children = [new UIText("Sidebar")],
            };
            probe.Attributes["data-slot"] = "sidebar-token-probe";
            return probe;
        });

        var probe = Slot(h, "sidebar-token-probe");
        var lightBg = probe.ComputedStyle!.BackgroundColor.Value;
        var lightFg = probe.ComputedStyle.Color.Value;
        Assert.True(lightBg.A > 0.99f && lightBg.R > 0.9f, $"Expected light --sidebar (~0.985), got {lightBg}");
        Assert.True(lightFg.A > 0.99f && lightFg.R < 0.2f, $"Expected dark --sidebar-foreground, got {lightFg}");

        ShadcnTheme.SetDark(h.Root, true);
        h.Frame();
        var darkBg = probe.ComputedStyle!.BackgroundColor.Value;
        var darkFg = probe.ComputedStyle.Color.Value;
        Assert.True(darkBg.A > 0.99f && darkBg.R < 0.2f, $"Expected dark --sidebar (~0.205), got {darkBg}");
        Assert.True(darkFg.A > 0.99f && darkFg.R > 0.9f, $"Expected light --sidebar-foreground, got {darkFg}");
    }

    [Fact]
    public void Shimmer_and_scroll_fade_utilities_apply_computed_styles()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new Trace
                {
                    Children =
                    [
                        new TraceLine
                        {
                            Status = TraceStatusKind.Running,
                            Children = [new TraceTitle { Children = [new UIText("Thinking...")] }],
                        },
                    ],
                },
                new AttachmentGroup
                {
                    Children = [new Attachment { Children = [new AttachmentTitle { Children = [new UIText("file.txt")] }] }],
                },
            ],
        });

        var title = Slot(h, "trace-title");
        Assert.Contains("aw-shimmer", title.ComputedStyle!.AnimationName.ToString() ?? "");

        var group = Slot(h, "attachment-group");
        Assert.False(group.ComputedStyle!.MaskImage.IsNone, "AttachmentGroup should apply scroll-fade-x mask-image");
    }

    [Fact]
    public void Avatar_root_does_not_clip_badge_and_image_has_cover_and_rounding()
    {
        var h = Harness(() => new Avatar
        {
            Children =
            [
                new AvatarImage { Alt = "Ada" },
                new AvatarFallback { Children = [new UIText("AL")] },
                new AvatarBadge(),
            ],
        });

        var avatar = Slot(h, "avatar");
        Assert.DoesNotContain("overflow-hidden", A(avatar, "class") ?? "");

        var image = Slot(h, "avatar-image");
        var imgClass = A(image, "class") ?? "";
        Assert.Contains("rounded-full", imgClass);
        Assert.Contains("object-cover", imgClass);
    }

    [Fact]
    public void ContextMenu_items_preserve_consumer_class()
    {
        var h = Harness(() => new ContextMenu
        {
            DefaultOpen = true,
            Children =
            [
                new ContextMenuTrigger { Children = [new UIText("Target")] },
                new ContextMenuContent
                {
                    Children =
                    [
                        new ContextMenuItem { Class = "custom-item-marker", Children = [new UIText("Open")] },
                        new ContextMenuCheckboxItem { Class = "custom-check-marker", Children = [new UIText("Pin")] },
                        new ContextMenuRadioGroup
                        {
                            DefaultValue = "a",
                            Children =
                            [
                                new ContextMenuRadioItem { Value = "a", Class = "custom-radio-marker", Children = [new UIText("A")] },
                            ],
                        },
                    ],
                },
            ],
        });

        Assert.Contains("custom-item-marker", A(Slot(h, "context-menu-item"), "class") ?? "");
        Assert.Contains("custom-check-marker", A(Slot(h, "context-menu-checkbox-item"), "class") ?? "");
        Assert.Contains("custom-radio-marker", A(Slot(h, "context-menu-radio-item"), "class") ?? "");
    }

    [Fact]
    public void Command_renders_ranked_items_in_visual_order_and_hides_empty_separator()
    {
        var h = Harness(() => new Command
        {
            Children =
            [
                new CommandInput(),
                new CommandList
                {
                    Children =
                    [
                        new CommandGroup
                        {
                            Heading = "Actions",
                            Children =
                            [
                                // Lower-scoring subsequence declared FIRST, prefix match declared SECOND.
                                new CommandItem { Value = "my-projects", Children = [new UIText("My projects")] },
                                new CommandItem { Value = "project", Children = [new UIText("Project")] },
                            ],
                        },
                        new CommandSeparator(),
                        new CommandGroup
                        {
                            Heading = "Other",
                            Children =
                            [
                                new CommandItem { Value = "settings", Children = [new UIText("Settings")] },
                            ],
                        },
                    ],
                },
            ],
        });

        h.Tab();
        h.TypeText("proj");

        // Higher-scoring "Project" renders first visually AND receives ArrowDown in strict top-to-bottom order.
        var options = h.FindAll(e => e.Role == Role.Option);
        Assert.Equal(2, options.Count);
        Assert.Equal("Project", options[0].TextContent.Trim());
        Assert.Equal("My projects", options[1].TextContent.Trim());
        Assert.Equal("true", A(options[0], "aria-selected"));

        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("true", A(options[1], "aria-selected"));

        // Separator between Actions and filtered-empty Other group is hidden during search.
        Assert.Empty(Slots(h, "command-separator"));
    }

    [Fact]
    public void Combobox_popup_scrolls_and_shows_trigger_and_committed_check_indicators()
    {
        var h = Harness(() => new Combobox
        {
            DefaultValue = "banana",
            DefaultOpen = true,
            Children =
            [
                new ComboboxItem { Value = "apple", Children = [new UIText("Apple")] },
                new ComboboxItem { Value = "banana", Children = [new UIText("Banana")] },
            ],
        });

        Assert.Single(Slots(h, "combobox-trigger-icon"));
        var body = Slot(h, "combobox");
        var bodyClass = A(body, "class") ?? "";
        Assert.Contains("overflow-y-auto", bodyClass);
        Assert.Contains("max-h-[300px]", bodyClass);

        var items = Slots(h, "combobox-item");
        Assert.Equal(2, items.Count);
        Assert.Null(A(items[0], "data-checked"));
        Assert.Equal("true", A(items[1], "data-checked"));

        var checks = Slots(h, "combobox-item-indicator");
        Assert.Equal(2, checks.Count);
        Assert.Contains("opacity-0", A(checks[0], "class") ?? "");
        Assert.Contains("opacity-100", A(checks[1], "class") ?? "");
    }

    [Fact]
    public void ToggleGroup_spacing_selector_and_vertical_rounding_are_correct()
    {
        var h = Harness(() => new ToggleGroup
        {
            Orientation = Orientation.Vertical,
            Variant = ToggleVariant.Outline,
            Children =
            [
                new ToggleGroupItem { Value = "a", Children = [new UIText("A")] },
                new ToggleGroupItem { Value = "b", Children = [new UIText("B")] },
            ],
        });

        var root = Slot(h, "toggle-group");
        Assert.Contains("data-[spacing=0]:data-[variant=outline]:shadow-xs", A(root, "class") ?? "");

        var itemClass = A(Slots(h, "toggle-group-item")[0], "class") ?? "";
        Assert.Contains("data-[spacing=0]:first:rounded-t-md", itemClass);
        Assert.Contains("data-[spacing=0]:last:rounded-b-md", itemClass);
        Assert.Contains("data-[spacing=0]:data-[variant=outline]:border-t-0", itemClass);
        Assert.DoesNotContain("first:rounded-l-md", itemClass);
    }

    [Fact]
    public void InputOTP_merges_container_class_fires_on_complete_and_fixes_light_invalid_ring()
    {
        string? completed = null;
        var h = Harness(() => new InputOTP
        {
            MaxLength = 2,
            Invalid = true,
            ContainerClass = "custom-otp-container",
            OnComplete = code => completed = code,
            Children =
            [
                new InputOTPGroup
                {
                    Children =
                    [
                        new InputOTPSlot { Index = 0 },
                        new InputOTPSeparator { Children = [new UIText("/")] },
                        new InputOTPSlot { Index = 1 },
                    ],
                },
            ],
        });

        var root = Slot(h, "input-otp");
        Assert.Contains("custom-otp-container", A(root, "class") ?? "");
        Assert.Equal("/", Slot(h, "input-otp-separator").TextContent.Trim());

        var slot0 = Slots(h, "input-otp-slot")[0];
        var slotClass = A(slot0, "class") ?? "";
        Assert.Contains(" data-[active=true]:aria-invalid:ring-destructive/20 ", " " + slotClass + " ");
        Assert.Contains("dark:data-[active=true]:aria-invalid:ring-destructive/40", slotClass);

        h.Tab();
        h.TypeText("42");
        Assert.Equal("42", completed);
    }

    [Fact]
    public void Badge_button_and_card_merge_rest_class_without_clobbering_defaults()
    {
        var h = Harness(() => new Card
        {
            Rest = new AttributeDictionary { ["class"] = "custom-card-rest" },
            Children =
            [
                new CardContent
                {
                    Children =
                    [
                        new Badge
                        {
                            Variant = BadgeVariant.Secondary,
                            Class = "custom-badge-class",
                            Rest = new AttributeDictionary { ["class"] = "custom-badge-rest" },
                            Children = [new UIText("Tag")],
                        },
                        new Button
                        {
                            Variant = ButtonVariant.Outline,
                            Class = "custom-btn-class",
                            Rest = new AttributeDictionary { ["class"] = "custom-btn-rest" },
                            Children = [new UIText("Go")],
                        },
                    ],
                },
            ],
        });

        var cardClass = A(Slot(h, "card"), "class") ?? "";
        Assert.Contains("rounded-xl", cardClass);
        Assert.Contains("custom-card-rest", cardClass);

        var badgeClass = A(Slot(h, "badge"), "class") ?? "";
        Assert.Contains("bg-secondary", badgeClass);
        Assert.Contains("custom-badge-class", badgeClass);
        Assert.Contains("custom-badge-rest", badgeClass);

        var btnClass = A(Slot(h, "button"), "class") ?? "";
        Assert.Contains("border", btnClass);
        Assert.Contains("custom-btn-class", btnClass);
        Assert.Contains("custom-btn-rest", btnClass);
        Assert.Contains("bg-primary", Button.VariantsClass());
    }

    [Fact]
    public void Subagent_renders_distinct_icons_for_all_states_and_native_select_reads_text_nodes()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new Subagent { Name = "A", State = SubagentState.Pending },
                new Subagent { Name = "B", State = SubagentState.Failed },
                new NativeSelect
                {
                    Children =
                    [
                        new Fragment
                        {
                            Children =
                            [
                                new NativeSelectOption { Value = "", Children = [new TextNode("Pick option")] },
                                new NativeSelectOption { Value = "x", Children = [new TextNode("X")] },
                            ],
                        },
                    ],
                },
            ],
        });

        var subagents = Slots(h, "subagent");
        Assert.Equal(2, subagents.Count);
        var svgs = h.FindAll(e => e.Tag == "svg");
        var pendingSvg = svgs.First(s => subagents[0].IsInclusiveAncestorOf(s));
        var failedSvg = svgs.First(s => subagents[1].IsInclusiveAncestorOf(s));
        Assert.Contains("text-muted-foreground", A(pendingSvg, "class") ?? "");
        Assert.Contains("text-destructive", A(failedSvg, "class") ?? "");

        var nativeTrigger = Slot(h, "native-select");
        Assert.Contains("Pick option", nativeTrigger.TextContent);
    }
}
