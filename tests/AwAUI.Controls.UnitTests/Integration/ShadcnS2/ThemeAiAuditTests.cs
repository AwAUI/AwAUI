using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.UI;
using Direction = AwAUI.Layout.Direction;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration.S2;

/// <summary>
/// Theme and AI elements audit: shadcn/ui v4 (new-york-v4) tokens for every base palette and accent theme, parity between
/// the bundled stylesheet and <see cref="ShadcnTheme.GenerateCss"/>, logical (RTL-aware) bubble reactions, message scroller
/// follow behaviour for content that grows on its own, and the added message action / shimmer / artifact parts.
/// </summary>
public partial class ThemeAiAuditTests
{
    static ThemeAiAuditTests() => ShadcnTheme.Register();

    static UIHarness Harness(Func<Node> render, float width = 640, float height = 480) =>
        new(render, appStyleSheets: true, width: width, height: height);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static Element Slot(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).FirstOrDefault()
        ?? throw new Xunit.Sdk.XunitException($"no element with data-slot=\"{slot}\"");

    // ---------------------------------------------------------------- theme tokens

    static readonly ShadcnBaseColor[] Bases = Enum.GetValues<ShadcnBaseColor>();
    static readonly ShadcnAccentColor[] Accents = Enum.GetValues<ShadcnAccentColor>();

    static string ShadcnCss()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "src", "AwAUI.Shadcn", "Styles", "shadcn.css");
            if (File.Exists(path)) return Regex.Replace(File.ReadAllText(path), @"/\*.*?\*/", "", RegexOptions.Singleline);
        }
        throw new FileNotFoundException("src/AwAUI.Shadcn/Styles/shadcn.css not found above the test output directory.");
    }

    static Dictionary<string, string> Block(string css, string selector)
    {
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{}]+)\{(?<body>[^{}]*)\}"))
        {
            if (m.Groups["sel"].Value.Trim() != selector || !m.Groups["body"].Value.Contains("--")) continue;
            return Regex.Matches(m.Groups["body"].Value, @"--(?<k>[\w-]+):\s*(?<v>[^;]+);")
                .ToDictionary(t => t.Groups["k"].Value, t => t.Groups["v"].Value.Trim());
        }
        return new Dictionary<string, string>();
    }

    static string Name(ShadcnBaseColor b) => b.ToString().ToLowerInvariant();
    static string Name(ShadcnAccentColor a) => a.ToString().ToLowerInvariant();

    /// <summary>Applies the stylesheet's cascade for one preset in the same order the rules are declared.</summary>
    static Dictionary<string, string> Effective(string css, ShadcnBaseColor baseColor, ShadcnAccentColor accent, bool dark)
    {
        var tokens = new Dictionary<string, string>(Block(css, ":root"));
        void Merge(Dictionary<string, string> block) { foreach (var (k, v) in block) tokens[k] = v; }
        if (dark) Merge(Block(css, ".dark, :root[data-aw-theme=dark]"));
        if (baseColor != ShadcnBaseColor.Neutral)
        {
            string b = Name(baseColor);
            Merge(Block(css, $":root[data-aw-base={b}]"));
            if (dark) Merge(Block(css, $".dark[data-aw-base={b}], :root[data-aw-theme=dark][data-aw-base={b}]"));
        }
        if (accent != ShadcnAccentColor.Default)
        {
            string a = Name(accent);
            Merge(Block(css, $":root[data-aw-accent={a}]"));
            if (dark) Merge(Block(css, $".dark[data-aw-accent={a}], :root[data-aw-theme=dark][data-aw-accent={a}]"));
        }
        return tokens;
    }

    [Fact]
    public void Stylesheet_and_generated_css_agree_for_every_preset()
    {
        string css = ShadcnCss();
        var mismatches = new List<string>();
        foreach (var b in Bases)
        foreach (var a in Accents)
        foreach (bool dark in new[] { false, true })
        {
            var sheet = Effective(css, b, a, dark);
            foreach (var (key, value) in ShadcnTheme.GetTokens(b, a, dark))
            {
                if (key == "radius") continue;
                if (!sheet.TryGetValue(key, out var actual) || actual != value)
                    mismatches.Add($"{b}/{a}/{(dark ? "dark" : "light")} --{key}: sheet={actual ?? "<missing>"} generated={value}");
            }
        }
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));
    }

    [Fact]
    public void Every_preset_defines_the_full_new_york_v4_token_set()
    {
        string[] required =
        [
            "background", "foreground", "card", "card-foreground", "popover", "popover-foreground", "primary",
            "primary-foreground", "secondary", "secondary-foreground", "muted", "muted-foreground", "accent",
            "accent-foreground", "destructive", "border", "input", "ring", "chart-1", "chart-2", "chart-3", "chart-4",
            "chart-5", "sidebar", "sidebar-foreground", "sidebar-primary", "sidebar-primary-foreground", "sidebar-accent",
            "sidebar-accent-foreground", "sidebar-border", "sidebar-ring",
        ];
        string css = ShadcnCss();
        foreach (var b in Bases)
        foreach (var a in Accents)
        foreach (bool dark in new[] { false, true })
        {
            var tokens = Effective(css, b, a, dark);
            var missing = required.Where(k => !tokens.ContainsKey(k)).ToList();
            Assert.True(missing.Count == 0, $"{b}/{a}/{dark}: missing {string.Join(", ", missing)}");
        }
        Assert.Equal("0.625rem", Block(css, ":root")["radius"]);
    }

    [Theory]
    // Upstream apps/v4/registry/_legacy-base-colors.ts (baseColorsV4 / baseColorsOKLCH).
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Default, true, "sidebar-ring", "oklch(0.556 0 0)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Default, true, "popover", "oklch(0.205 0 0)")]
    [InlineData(ShadcnBaseColor.Zinc, ShadcnAccentColor.Default, true, "secondary", "oklch(0.274 0.006 286.033)")]
    [InlineData(ShadcnBaseColor.Slate, ShadcnAccentColor.Default, false, "muted-foreground", "oklch(0.554 0.046 257.417)")]
    [InlineData(ShadcnBaseColor.Stone, ShadcnAccentColor.Default, true, "ring", "oklch(0.553 0.013 58.071)")]
    [InlineData(ShadcnBaseColor.Gray, ShadcnAccentColor.Default, false, "border", "oklch(0.928 0.006 264.531)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Blue, false, "primary", "oklch(0.488 0.243 264.376)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Blue, false, "chart-1", "oklch(0.809 0.105 251.813)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Rose, false, "primary", "oklch(0.586 0.253 17.585)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Orange, true, "primary", "oklch(0.705 0.213 47.604)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Green, true, "sidebar-primary", "oklch(0.768 0.233 130.85)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Yellow, false, "primary", "oklch(0.852 0.199 91.936)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Violet, true, "ring", "oklch(0.38 0.189 293.745)")]
    [InlineData(ShadcnBaseColor.Neutral, ShadcnAccentColor.Red, true, "chart-5", "oklch(0.444 0.177 26.899)")]
    public void Tokens_match_upstream_values(ShadcnBaseColor b, ShadcnAccentColor a, bool dark, string key, string expected)
    {
        Assert.Equal(expected, ShadcnTheme.GetTokens(b, a, dark)[key]);
        Assert.Equal(expected, Effective(ShadcnCss(), b, a, dark)[key]);
    }

    [Fact]
    public void Accent_theme_recolors_the_chart_ramp_and_sidebar_ring_at_runtime()
    {
        var h = Harness(() => new Div
        {
            Children =
            [
                new Div { Id = "chart", Class = "size-4", Style = "background-color: var(--chart-1)" },
                new Div { Id = "blue-chart", Class = "size-4", Style = "background-color: oklch(0.809 0.105 251.813)" },
                new Div { Id = "sidebar-ring", Class = "size-4", Style = "background-color: var(--sidebar-ring)" },
                new Div { Id = "neutral-ring", Class = "size-4", Style = "background-color: oklch(0.556 0 0)" },
            ],
        });
        object Bg(string id) => h.ById(id).ComputedStyle!.BackgroundColor.Value;

        var defaultChart = Bg("chart");
        ShadcnTheme.SetAccentColor(h.Root, ShadcnAccentColor.Blue);
        h.Frame();
        Assert.NotEqual(defaultChart, Bg("chart"));
        Assert.Equal(Bg("blue-chart"), Bg("chart"));

        ShadcnTheme.Apply(h.Root, dark: true);
        h.Frame();
        Assert.Equal(Bg("neutral-ring"), Bg("sidebar-ring"));
    }

    // ---------------------------------------------------------------- bubble reactions (logical inset)

    static Node ReactionBubble(Direction? dir) => new DirectionProvider
    {
        Dir = dir,
        Children =
        [
            new Div
            {
                Class = "flex flex-col p-8",
                Children =
                [
                    new Bubble
                    {
                        Children =
                        [
                            new BubbleContent { Children = [new UIText("A reasonably long message body")] },
                            new BubbleReactions { Side = BubbleSide.Top, Align = BubbleAlign.Start, Children = [new UIText("+1")] },
                        ],
                    },
                ],
            },
        ],
    };

    [Fact]
    public void Bubble_reactions_use_logical_inset_that_flips_in_rtl()
    {
        var ltr = Harness(() => ReactionBubble(Direction.Ltr));
        var reactions = Slot(ltr, "bubble-reactions");
        Assert.Contains("start-3", A(reactions, "class")!);
        var bubbleBox = Slot(ltr, "bubble").GetBoundingClientRect();
        var box = reactions.GetBoundingClientRect();
        Assert.InRange(box.X - bubbleBox.X, 11, 13);

        var rtl = Harness(() => ReactionBubble(Direction.Rtl));
        bubbleBox = Slot(rtl, "bubble").GetBoundingClientRect();
        box = Slot(rtl, "bubble-reactions").GetBoundingClientRect();
        Assert.InRange(bubbleBox.Right - box.Right, 11, 13);
    }

    // ---------------------------------------------------------------- message scroller follows self-growing content

    sealed partial class StreamingMessage : Component
    {
        public State<int> Lines { get; set; } = null!;

        protected override Node Build()
        {
            var children = new NodeList();
            for (int i = 0; i < Lines.Value; i++)
                children.Add(new Div { Style = "height: 40px", Children = [new UIText($"token {i}")] });
            return new Div { Children = children };
        }
    }

    static Node StreamingView(State<int> lines) => new Div
    {
        Style = "height: 140px; width: 320px",
        Children =
        [
            new MessageScroller
            {
                Children =
                [
                    new MessageScrollerViewport
                    {
                        Children =
                        [
                            new MessageScrollerContent
                            {
                                Children = [new MessageScrollerItem { Children = [new StreamingMessage { Lines = lines }] }],
                            },
                        ],
                    },
                    new MessageScrollerButton(),
                ],
            },
        ],
    };

    [Fact]
    public void MessageScroller_follows_content_that_grows_without_rebuilding_the_viewport()
    {
        var lines = new State<int>(6);
        var h = Harness(() => StreamingView(lines));
        var controller = Slot(h, "message-scroller-viewport").ScrollController!;
        Assert.True(controller.MaxOffset.Y > 0);
        Assert.True(Math.Abs(controller.Offset.Y - controller.MaxOffset.Y) <= 0.5, "starts pinned to the end");

        double before = controller.MaxOffset.Y;
        lines.Value = 10;
        h.Frame();
        Assert.True(controller.MaxOffset.Y > before);
        Assert.True(Math.Abs(controller.Offset.Y - controller.MaxOffset.Y) <= 0.5, "streamed growth keeps the end pinned");
        Assert.Equal("false", A(Slot(h, "message-scroller-button"), "data-active"));
    }

    [Fact]
    public void MessageScroller_does_not_follow_growth_after_the_user_scrolls_away()
    {
        var lines = new State<int>(6);
        var h = Harness(() => StreamingView(lines));
        var controller = Slot(h, "message-scroller-viewport").ScrollController!;

        controller.JumpTo(0, 0);
        h.Frame();
        lines.Value = 10;
        h.Frame();

        Assert.True(controller.Offset.Y <= 0.5, "reading history stays put while content streams in");
        Assert.Equal("true", A(Slot(h, "message-scroller-button"), "data-active"));
    }

    // ---------------------------------------------------------------- added AI elements

    [Fact]
    public void Message_actions_expose_accessible_names_and_tooltips()
    {
        var h = Harness(() => new Message
        {
            Align = MessageAlign.End,
            Children =
            [
                new MessageContent
                {
                    Children =
                    [
                        new MessageActions
                        {
                            Children =
                            [
                                new MessageAction { Label = "Copy", Children = [new UIText("C")] },
                                new MessageAction { Label = "Retry", ShowTooltip = false, Children = [new UIText("R")] },
                            ],
                        },
                    ],
                },
            ],
        });

        var row = Slot(h, "message-actions");
        Assert.Contains("group-data-[align=end]/message:justify-end", A(row, "class")!);
        var actions = h.FindAll(e => A(e, "data-slot") == "message-action");
        Assert.Equal(2, actions.Count);
        Assert.Equal("Copy", A(actions[0], "aria-label"));
        Assert.Equal("Retry", A(actions[1], "aria-label"));
    }

    [Fact]
    public void Shimmer_toggles_the_animation_utility()
    {
        var active = new State<bool>(true);
        var h = Harness(() => new Shimmer { Text = "Thinking...", Active = active.Value });
        var shimmer = Slot(h, "shimmer");
        Assert.True(shimmer.HasClass("shimmer"));
        Assert.Equal("true", A(shimmer, "data-active"));

        active.Value = false;
        h.Frame();
        shimmer = Slot(h, "shimmer");
        Assert.True(shimmer.HasClass("shimmer-none"));
        Assert.Equal("false", A(shimmer, "data-active"));
    }

    [Fact]
    public void Artifact_parts_render_their_slots_and_content_scrolls()
    {
        var h = Harness(() => new Artifact
        {
            Class = "h-48 w-80",
            Children =
            [
                new ArtifactHeader
                {
                    Children =
                    [
                        new Div { Children = [new ArtifactTitle { Children = [new UIText("report.md")] }, new ArtifactDescription { Children = [new UIText("Generated")] }] },
                        new ArtifactActions { Children = [new MessageAction { Label = "Download", Children = [new UIText("D")] }] },
                    ],
                },
                new ArtifactContent { Children = [new Div { Style = "height: 600px" }] },
            ],
        });

        foreach (var slot in new[] { "artifact", "artifact-header", "artifact-title", "artifact-description", "artifact-actions", "artifact-content" })
            Slot(h, slot);
        var artifact = Slot(h, "artifact").GetBoundingClientRect();
        var content = Slot(h, "artifact-content").GetBoundingClientRect();
        Assert.True(content.Bottom <= artifact.Bottom + 0.5, "content is clipped to the artifact and scrolls instead of overflowing");
    }
}
