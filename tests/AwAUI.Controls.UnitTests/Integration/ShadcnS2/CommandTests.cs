using AwAUI.Controls.UnitTests.Integration;
using AwAUI.Platform;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration.S2;

/// <summary>Command 的过滤、排序、键盘导航、空状态与 ARIA。</summary>
public class CommandTests
{
    static CommandTests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render) =>
        new(render, appStyleSheets: true, width: 640, height: 480);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static Element SlotOrThrow(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).FirstOrDefault()
        ?? throw new Xunit.Sdk.XunitException($"no element with data-slot=\"{slot}\"");

    static List<Element> Options(UIHarness h) => h.FindAll(e => e.Role == Role.Option);

    [Fact]
    public void Command_filters_ranks_and_keeps_focus_in_the_input()
    {
        int selected = 0;
        var h = Harness(() => new Command
        {
            Children =
            [
                new CommandInput { Placeholder = "Search commands" },
                new CommandList
                {
                    Children =
                    [
                        new CommandGroup
                        {
                            Heading = "Suggestions",
                            Children =
                            [
                                new CommandItem
                                {
                                    Value = "project",
                                    Children = [new UIText("Project")],
                                    OnSelect = _ => selected++,
                                },
                                new CommandItem
                                {
                                    Value = "my-projects",
                                    Children = [new UIText("My projects")],
                                    OnSelect = _ => selected++,
                                },
                            ],
                        },
                        new CommandEmpty { Children = [new UIText("No results")] },
                    ],
                },
            ],
        });

        Assert.NotNull(SlotOrThrow(h, "command"));
        var input = h.FindAll(e => A(e, "data-slot") == "command-input").Single();
        Assert.Equal(Role.ComboBox, input.Role);
        Assert.Equal("list", A(input, "aria-autocomplete"));

        var list = h.FindAll(e => e.Role == Role.ListBox).Single();
        Assert.Equal(list.Id, A(input, "aria-controls"));

        var group = h.FindAll(e => e.Role == Role.Group).Single();
        var heading = h.FindAll(e => A(e, "data-slot") == "command-group-heading").Single();
        Assert.Equal(heading.Id, A(group, "aria-labelledby"));

        h.Tab();
        Assert.True(input.IsFocused);

        // "proj" is a subsequence of both items, but the prefix match ranks first.
        h.TypeText("proj");
        var options = Options(h);
        Assert.Equal(2, options.Count);
        Assert.Equal("Project", options[0].TextContent.Trim());
        Assert.Equal("true", A(options[0], "aria-selected"));
        Assert.Equal(options[0].Id, A(input, "aria-activedescendant"));
        Assert.True(input.IsFocused);

        // Arrow keys move the highlight without moving focus out of the search field.
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.True(input.IsFocused);
        Assert.Equal("true", A(options[1], "aria-selected"));
        Assert.Equal(options[1].Id, A(input, "aria-activedescendant"));

        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(1, selected);
        Assert.True(input.IsFocused);
    }

    [Fact]
    public void Command_empty_state_appears_when_nothing_matches()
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
                        new CommandItem { Value = "alpha", Children = [new UIText("Alpha")] },
                        new CommandEmpty { Children = [new UIText("Nothing found")] },
                    ],
                },
            ],
        });

        h.Tab();
        h.TypeText("zzz");

        Assert.Empty(Options(h));
        var empty = SlotOrThrow(h, "command-empty");
        Assert.True(empty.IsVisible);
        Assert.Equal(Role.Presentation, empty.Role);
    }

    [Fact]
    public void Command_home_end_wrap_and_skip_disabled_items()
    {
        int selected = -1;
        var h = Harness(() => new Command
        {
            Children =
            [
                new CommandInput(),
                new CommandList
                {
                    Children =
                    [
                        new CommandItem { Value = "one", Children = [new UIText("One")], OnSelect = _ => selected = 1 },
                        new CommandItem { Value = "two", Disabled = true, Children = [new UIText("Two")], OnSelect = _ => selected = 2 },
                        new CommandItem { Value = "three", Children = [new UIText("Three")], OnSelect = _ => selected = 3 },
                    ],
                },
            ],
        });

        var input = h.FindAll(e => A(e, "data-slot") == "command-input").Single();
        h.Tab();
        // The first enabled item is already active when the list mounts.
        var options = Options(h);
        Assert.Equal("true", A(options[0], "aria-selected"));

        // Disabled items are visible but never receive the highlight.
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("true", A(options[2], "aria-selected"));
        Assert.Equal("false", A(options[1], "aria-selected"));
        Assert.Equal("true", A(options[1], "aria-disabled"));

        h.Key(PhysicalKey.ArrowUp, "ArrowUp");
        Assert.Equal("true", A(options[0], "aria-selected"));

        h.Key(PhysicalKey.End, "End");
        Assert.Equal("true", A(options[2], "aria-selected"));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(3, selected);

        h.Key(PhysicalKey.Home, "Home");
        Assert.Equal("true", A(options[0], "aria-selected"));
        Assert.True(input.IsFocused);

        h.Click(options[1]);
        Assert.Equal(3, selected); // disabled item ignores pointer activation
    }

    [Fact]
    public void Command_separator_uses_separator_role()
    {
        var h = Harness(() => new Command
        {
            Children =
            [
                new CommandList
                {
                    Children =
                    [
                        new CommandItem { Value = "one", Children = [new UIText("One")] },
                        new CommandSeparator(),
                    ],
                },
            ],
        });

        var separator = SlotOrThrow(h, "command-separator");
        Assert.Equal(Role.Separator, separator.Role);
    }

    [Fact]
    public void CommandDialog_composes_a_dialog_with_command_parts()
    {
        var h = Harness(() => new CommandDialog
        {
            DefaultOpen = true,
            Title = "Command palette",
            Description = "Run a command",
            Children =
            [
                new CommandInput(),
                new CommandList
                {
                    Children = [new CommandItem { Value = "go", Children = [new UIText("Go home")] }],
                },
            ],
        });

        var dialog = h.FindAll(e => e.Role == Role.Dialog && e.IsVisible).FirstOrDefault();
        Assert.NotNull(dialog);
        Assert.Equal("Command palette", SlotOrThrow(h, "dialog-title").TextContent.Trim());
        Assert.NotNull(SlotOrThrow(h, "command"));
        Assert.Equal(Role.ComboBox, h.FindAll(e => A(e, "data-slot") == "command-input").Single().Role);

        h.Escape();
        Assert.Empty(h.FindAll(e => e.Role == Role.Dialog && e.IsVisible));
    }

    [Fact]
    public void Command_parent_rerender_preserves_active_item_arrow_navigation_and_fresh_enter_callback()
    {
        var round = new State<int>(0);
        var hideBeta = new State<bool>(false);
        var picked = new List<string>();

        var h = Harness(() =>
        {
            int r = round.Value;
            var items = new NodeList
            {
                new CommandItem { Key = "alpha", Value = "alpha", Children = [new UIText("Alpha")], OnSelect = _ => picked.Add($"alpha:{r}") },
            };
            if (!hideBeta.Value)
                items.Add(new CommandItem { Key = "beta", Value = "beta", Children = [new UIText("Beta")], OnSelect = _ => picked.Add($"beta:{r}") });
            items.Add(new CommandItem { Key = "gamma", Value = "gamma", Children = [new UIText("Gamma")], OnSelect = _ => picked.Add($"gamma:{r}") });

            return new Command
            {
                Children =
                [
                    new CommandInput { Placeholder = "Search" },
                    new CommandList { Children = items },
                ],
            };
        });

        var input = h.FindAll(e => A(e, "data-slot") == "command-input").Single();
        h.Tab();
        var options = Options(h);
        Assert.Equal(3, options.Count);
        Assert.Equal("true", A(options[0], "data-selected"));
        Assert.Equal(options[0].Id, A(input, "aria-activedescendant"));

        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("true", A(options[1], "data-selected"));
        Assert.Equal(options[1].Id, A(input, "aria-activedescendant"));

        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(["beta:0"], picked);

        // Parent re-renders with fresh CommandItem descriptors and new OnSelect closures.
        round.Value = 1;
        h.Frame();

        options = Options(h);
        Assert.Equal(3, options.Count);
        Assert.Equal("false", A(options[0], "data-selected"));
        Assert.Equal("true", A(options[1], "data-selected"));
        Assert.Equal("true", A(options[1], "aria-selected"));
        Assert.Equal(options[1].Id, A(input, "aria-activedescendant"));

        // Enter must invoke the updated round-1 callback on the preserved active item.
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(["beta:0", "beta:1"], picked);

        // ArrowDown and ArrowUp continue moving the visual highlight and active item.
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("true", A(options[2], "data-selected"));
        Assert.Equal(options[2].Id, A(input, "aria-activedescendant"));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(["beta:0", "beta:1", "gamma:1"], picked);

        h.Key(PhysicalKey.ArrowUp, "ArrowUp");
        Assert.Equal("true", A(options[1], "data-selected"));

        // Removing the currently active item during a parent re-render falls back to the first navigable item.
        round.Value = 2;
        hideBeta.Value = true;
        h.Frame();

        options = Options(h);
        Assert.Equal(2, options.Count);
        Assert.Equal("true", A(options[0], "data-selected"));
        Assert.Equal(options[0].Id, A(input, "aria-activedescendant"));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal(["beta:0", "beta:1", "gamma:1", "alpha:2"], picked);
    }

    [Fact]
    public void Command_parent_rerender_works_without_explicit_key_or_id_including_duplicates()
    {
        var round = new State<int>(0);
        string? lastPicked = null;

        var h = Harness(() =>
        {
            int r = round.Value;
            return new Command
            {
                Children =
                [
                    new CommandInput(),
                    new CommandList
                    {
                        Children =
                        [
                            new CommandItem { Value = "alpha", Children = [new UIText("Alpha")], OnSelect = _ => lastPicked = $"alpha:{r}" },
                            new CommandItem { Children = [new UIText("Beta")], OnSelect = _ => lastPicked = $"beta:{r}" },
                            new CommandItem { Children = [new UIText("Dup")], OnSelect = _ => lastPicked = $"dup1:{r}" },
                            new CommandItem { Children = [new UIText("Dup")], OnSelect = _ => lastPicked = $"dup2:{r}" },
                        ],
                    },
                ],
            };
        });

        var input = h.FindAll(e => A(e, "data-slot") == "command-input").Single();
        h.Tab();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("true", A(Options(h)[1], "data-selected"));

        round.Value = 1;
        h.Frame();

        var options = Options(h);
        Assert.Equal(4, options.Count);
        Assert.Equal("true", A(options[1], "data-selected"));
        Assert.Equal(options[1].Id, A(input, "aria-activedescendant"));

        // Navigate across duplicate-text items and activate the second duplicate.
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("true", A(options[2], "data-selected"));
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("true", A(options[3], "data-selected"));
        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal("dup2:1", lastPicked);
    }

    [Fact]
    public void Command_parent_rerender_works_with_explicit_id()
    {
        var round = new State<int>(0);
        string? lastPicked = null;

        var h = Harness(() =>
        {
            int r = round.Value;
            return new Command
            {
                Children =
                [
                    new CommandInput(),
                    new CommandList
                    {
                        Children =
                        [
                            new CommandItem { Id = "cmd-alpha", Value = "alpha", Children = [new UIText("Alpha")], OnSelect = _ => lastPicked = $"alpha:{r}" },
                            new CommandItem { Id = "cmd-beta", Value = "beta", Children = [new UIText("Beta")], OnSelect = _ => lastPicked = $"beta:{r}" },
                        ],
                    },
                ],
            };
        });

        var input = h.FindAll(e => A(e, "data-slot") == "command-input").Single();
        h.Tab();
        h.Key(PhysicalKey.ArrowDown, "ArrowDown");
        Assert.Equal("cmd-beta", A(input, "aria-activedescendant"));

        round.Value = 1;
        h.Frame();

        var options = Options(h);
        Assert.Equal("cmd-alpha", options[0].Id);
        Assert.Equal("cmd-beta", options[1].Id);
        Assert.Equal("true", A(options[1], "data-selected"));
        Assert.Equal("cmd-beta", A(input, "aria-activedescendant"));

        h.Key(PhysicalKey.Enter, "Enter");
        Assert.Equal("beta:1", lastPicked);
    }

    [Fact]
    public void Command_separator_still_hides_when_filtered_after_parent_rerender()
    {
        var round = new State<int>(0);
        var h = Harness(() =>
        {
            _ = round.Value;
            return new Command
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
                                Heading = "First",
                                Children = [new CommandItem { Value = "alpha", Children = [new UIText("Alpha")] }],
                            },
                            new CommandSeparator(),
                            new CommandGroup
                            {
                                Heading = "Second",
                                Children = [new CommandItem { Value = "omega", Children = [new UIText("Omega")] }],
                            },
                        ],
                    },
                ],
            };
        });

        Assert.Single(h.FindAll(e => e.Role == Role.Separator));

        round.Value = 1;
        h.Frame();

        h.Tab();
        h.TypeText("alp");
        Assert.Single(Options(h));
        Assert.Empty(h.FindAll(e => e.Role == Role.Separator));
    }

    [Fact]
    public void Command_empty_and_filter_mode_update_across_parent_rerenders_with_unchanged_query()
    {
        var showItems = new State<bool>(true);
        var shouldFilter = new State<bool>(true);
        var h = Harness(() =>
        {
            var listChildren = new NodeList { new CommandEmpty { Children = [new UIText("No results")] } };
            if (showItems.Value)
            {
                listChildren.Add(new CommandItem { Key = "a", Value = "alpha", Children = [new UIText("Alpha")] });
                listChildren.Add(new CommandItem { Key = "b", Value = "beta", Children = [new UIText("Beta")] });
            }

            return new Command
            {
                ShouldFilter = shouldFilter.Value,
                Children =
                [
                    new CommandInput(),
                    new CommandList { Children = listChildren },
                ],
            };
        });

        Assert.Equal(2, Options(h).Count);
        Assert.Empty(h.FindAll(e => A(e, "data-slot") == "command-empty"));

        // Parent removes all items while Query stays empty -> CommandEmpty must appear
        showItems.Value = false;
        h.Frame();
        Assert.Empty(Options(h));
        Assert.Single(h.FindAll(e => A(e, "data-slot") == "command-empty"));

        // Parent restores items -> CommandEmpty disappears
        showItems.Value = true;
        h.Frame();
        Assert.Equal(2, Options(h).Count);
        Assert.Empty(h.FindAll(e => A(e, "data-slot") == "command-empty"));

        // Filter query to match only "alpha", then toggle ShouldFilter = false without changing Query
        h.Tab();
        h.TypeText("alp");
        Assert.Single(Options(h));

        shouldFilter.Value = false;
        h.Frame();
        Assert.Equal(2, Options(h).Count);
    }

    [Fact]
    public void Shadcn_components_declare_generated_props_glue()
    {
        var bindingFlags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        var missing = new List<string>();
        foreach (var type in typeof(Command).Assembly.GetTypes())
        {
            if (type.IsAbstract || !typeof(Component).IsAssignableFrom(type)) continue;
            bool hasPropsEqual = false;
            bool hasAdoptProps = false;
            for (var cur = type; cur is not null && cur != typeof(Component); cur = cur.BaseType)
            {
                hasPropsEqual |= cur.GetMethod("PropsEqual", bindingFlags) is not null;
                hasAdoptProps |= cur.GetMethod("AdoptProps", bindingFlags) is not null;
            }
            if (!hasPropsEqual || !hasAdoptProps)
                missing.Add(type.FullName ?? type.Name);
        }
        Assert.Empty(missing);
    }
}
