using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AwAUI;
using AwAUI.Svg;
using StreamMark.AwAUI.Extensions;
using StreamMark.Mermaid;
using StreamMark.Mermaid.Engine;

namespace AwAUI.Markdown.Mermaid.UnitTests;

public sealed class MermaidEngineTests
{
    public static IEnumerable<object[]> All24Diagrams()
    {
        yield return [MermaidDiagramType.Flowchart, """
            flowchart LR
                subgraph Pipeline
                    A[Start] --> B{Valid?}
                    B -->|Yes| C([Publish])
                    B -.->|No| D[(Retry Queue)]
                end
            """];
        yield return [MermaidDiagramType.Sequence, """
            sequenceDiagram
                autonumber
                actor U as User
                participant A as API
                U->>A: POST /render
                Note right of A: Pure managed engine
                alt Cache hit
                    A-->>U: 200 OK
                else Miss
                    A->>A: Layout SVG
                    A-->>U: 200 OK
                end
            """];
        yield return [MermaidDiagramType.Class, """
            classDiagram
                class IDiagramRenderer {
                    <<interface>>
                    +CanRender(string) bool
                    +RenderAsync() Task
                }
                class MermaidDiagramRenderer {
                    -CacheCapacity int
                    +Render() DiagramResult
                }
                IDiagramRenderer <|.. MermaidDiagramRenderer : implements
            """];
        yield return [MermaidDiagramType.State, """
            stateDiagram-v2
                [*] --> Idle
                Idle --> Parsing : Input
                state Parsing {
                    [*] --> Tokenize
                    Tokenize --> BuildAst
                }
                Parsing --> Ready : Done
                Ready --> [*]
            """];
        yield return [MermaidDiagramType.Er, """
            erDiagram
                USER ||--o{ ORDER : places
                ORDER ||--|{ LINE_ITEM : contains
                USER {
                    uuid id PK
                    string email UK
                }
                ORDER {
                    uuid id PK
                    decimal total
                }
            """];
        yield return [MermaidDiagramType.Gantt, """
            gantt
                title Release Schedule
                dateFormat YYYY-MM-DD
                section Engine
                Parser :done, p1, 2026-12-01, 3d
                Layout :active, p2, after p1, 4d
                Ship :milestone, after p2, 0d
            """];
        yield return [MermaidDiagramType.Pie, """
            pie showData
                title Bundle Weight
                "Core" : 46
                "Blocks" : 45
                "Editor" : 34
                "Studio" : 31
            """];
        yield return [MermaidDiagramType.GitGraph, """
            gitGraph
                commit id: "init"
                branch feat/mermaid
                checkout feat/mermaid
                commit id: "parser"
                commit id: "layout" tag: "v1.0"
                checkout main
                merge feat/mermaid
            """];
        yield return [MermaidDiagramType.Journey, """
            journey
                title Onboarding Flow
                section Install
                  Add NuGet: 5: Dev
                  Configure plugin: 4: Dev
                section Render
                  Open preview: 5: Dev, User
            """];
        yield return [MermaidDiagramType.Mindmap, """
            mindmap
                root((AwA.Arc))
                    Markdown
                        StreamMark
                        Mermaid
                    Editor
                        CodeEditor
                        DiffEditor
                    Studio
                        Graphics3D
            """];
        yield return [MermaidDiagramType.Timeline, """
            timeline
                title AwAUI Evolution
                2025 : Core RHI : CSS Engine
                2026 : NetWasm : Native Mermaid Engine
            """];
        yield return [MermaidDiagramType.Quadrant, """
            quadrantChart
                title Architecture Tradeoffs
                x-axis Simple --> Complex
                y-axis Slow --> Fast
                quadrant-1 Ideal
                quadrant-2 Quick Wins
                quadrant-3 Avoid
                quadrant-4 Heavy
                Native Engine: [0.35, 0.90]
                Browser Headless: [0.85, 0.25]
            """];
        yield return [MermaidDiagramType.XyChart, """
            xychart-beta
                title "Compile Time (s)"
                x-axis [Core, Studio, Editor, Office]
                y-axis "Seconds" 0 --> 120
                bar [45, 38, 43, 90]
                line [45, 38, 43, 90]
            """];
        yield return [MermaidDiagramType.Sankey, """
            sankey-beta
            Source,Parser,100
            Parser,Layout,80
            Parser,Charts,20
            Layout,SVG,80
            Charts,SVG,20
            """];
        yield return [MermaidDiagramType.Block, """
            block-beta
                columns 3
                a["Parser"] b["Layout"] c["SVG"]
                d["AwAUI.Svg"]:3
                a --> b
            """];
        yield return [MermaidDiagramType.Packet, """
            packet-beta
                title Header Frame
                0-15: "Source Port"
                16-31: "Destination Port"
                +32: "Sequence Number"
            """];
        yield return [MermaidDiagramType.Kanban, """
            kanban
                Todo
                    t1[Remove Mermaider]@{ assigned: "Alice" }
                Doing
                    t2[Write Native Engine]@{ priority: "High" }
                Done
                    t3[Verify NetWasm]
            """];
        yield return [MermaidDiagramType.Architecture, """
            architecture-beta
                group api(cloud)[Cloud API]
                service db(database)[Postgres] in api
                service web(server)[Web Host] in api
                web:R --> L:db
            """];
        yield return [MermaidDiagramType.C4, """
            C4Context
                title System Context
                Person(user, "Developer", "Builds UI apps")
                System(arc, "AwA.Arc", "Component Suite")
                Rel(user, arc, "Uses", "C# / NuGet")
            """];
        yield return [MermaidDiagramType.Requirement, """
            requirementDiagram
                requirement wasm_safe {
                    id: REQ-1
                    text: Compiles cleanly under NetWasm
                    risk: low
                    verifymethod: test
                }
                element mermaid_engine {
                    type: library
                }
                mermaid_engine - satisfies -> wasm_safe
            """];
        yield return [MermaidDiagramType.Radar, """
            radar-beta
                title Engine Comparison
                axis Speed, Size, AOT, Wasm, Coverage
                curve Native{95, 92, 100, 100, 96}
                max 100
            """];
        yield return [MermaidDiagramType.Treemap, """
            treemap-beta
                "AwA.Arc"
                    "Core": 46
                    "Editor": 34
                    "Studio": 31
                    "Office": 32
            """];
        yield return [MermaidDiagramType.Venn, """
            venn-beta
                title Runtime Targets
                set a["Desktop"]:20
                set b["WebAssembly"]:20
                set c["Mobile"]:15
                union a,b["AwAUI"]:8
            """];
        yield return [MermaidDiagramType.TreeView, """
            treeView-beta
                src
                    AwA.Arc.StreamMark.Mermaid
                        MermaidRenderer.cs
                        Engine
                            SvgBuilder.cs
            """];
    }

    [Theory]
    [MemberData(nameof(All24Diagrams))]
    public void MermaidRenderer_ParsesAndRendersAll24DiagramTypesToValidAwAUISvg(MermaidDiagramType expectedType, string source)
    {
        Assert.Equal(expectedType, MermaidRenderer.DetectDiagramType(source));

        var renderer = new MermaidDiagramRenderer();
        var lightCtx = new DiagramRenderContext(
            IsDark: false,
            Foreground: Color.FromRgb(0x18, 0x18, 0x1B),
            Background: Color.White,
            Accent: Color.FromRgb(0x63, 0x66, 0xF1),
            FontFamily: "Inter",
            FontSize: 14);

        using var result = renderer.Render(source, lightCtx);
        var svgRes = Assert.IsType<SvgDiagramResult>(result);
        Assert.StartsWith("<svg ", svgRes.Svg, StringComparison.Ordinal);
        Assert.EndsWith("</svg>", svgRes.Svg, StringComparison.Ordinal);
        Assert.True(svgRes.Size.Width >= 80, $"{expectedType}: expected width >= 80, got {svgRes.Size.Width}");
        Assert.True(svgRes.Size.Height >= 40, $"{expectedType}: expected height >= 40, got {svgRes.Size.Height}");

        // Must parse cleanly through AwAUI.Svg with zero errors
        var parsed = SvgDocument.Parse(svgRes.Svg);
        Assert.True(parsed.IntrinsicSize.Width > 0 || parsed.ViewBox.Width > 0);
    }

    [Fact]
    public void MermaidRenderer_SupportsThemesFrontmatterAndEscapesUnsafeMarkup()
    {
        const string source = """
            ---
            title: Security <script>alert(1)</script>
            ---
            %% comment line
            flowchart TD
                A["<img onerror=x> & Safe"] --> B[Done]
            """;

        foreach (var theme in new[] { MermaidTheme.MermaidJs, MermaidTheme.MermaidJsNeutral, MermaidTheme.Native })
        {
            foreach (var dark in new[] { false, true })
            {
                var svg = MermaidRenderer.RenderSvg(source, new MermaidRenderOptions { Theme = theme, IsDark = dark });
                Assert.DoesNotContain("<script>", svg, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("<img ", svg, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("&lt;script&gt;", svg, StringComparison.Ordinal);
                Assert.Contains("&amp; Safe", svg, StringComparison.Ordinal);
            }
        }
    }

    private static readonly DiagramRenderContext LightContext = new(
        IsDark: false,
        Foreground: Color.FromRgb(0x18, 0x18, 0x1B),
        Background: Color.White,
        Accent: Color.FromRgb(0x63, 0x66, 0xF1),
        FontFamily: "Inter",
        FontSize: 14);

    [Theory]
    [MemberData(nameof(All24Diagrams))]
    public void EveryPaintIsAValidSvgColor(MermaidDiagramType type, string source)
    {
        foreach (var theme in Enum.GetValues<MermaidTheme>())
        {
            foreach (var dark in new[] { false, true })
            {
                var svg = MermaidRenderer.RenderSvg(source, new MermaidRenderOptions { Theme = theme, IsDark = dark });
                foreach (Match m in Regex.Matches(svg, "(?:fill|stroke)=\"([^\"]*)\""))
                {
                    Assert.True(
                        Regex.IsMatch(m.Groups[1].Value, "^(none|#[0-9a-fA-F]{6})$"),
                        $"{type}/{theme}/dark={dark}: invalid paint '{m.Value}'");
                }
            }
        }
    }

    [Fact]
    public void Palette_FormatsAndMixesFloatChannels()
    {
        Assert.Equal("#ececff", MermaidPalette.DefaultPalette.NodeFillHex);
        Assert.Equal("#9370db", MermaidPalette.DefaultPalette.NodeBorderHex);
        Assert.Equal("#808080", MermaidPalette.Hex(MermaidPalette.Mix(Color.White, Color.FromRgb(0, 0, 0), 0.5f)));

        var svg = MermaidRenderer.RenderSvg("flowchart LR\nA --> B");
        Assert.Contains("fill=\"#ececff\"", svg, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("flowchart TD\nsubgraph S[One]\nA\nend\nsubgraph S[One]\nB\nend\nA --> B")]
    [InlineData("classDiagram\nnamespace N {\nclass A\n}\nnamespace N {\nclass B\n}")]
    [InlineData("stateDiagram-v2\nstate P {\nA --> B\n}\nstate P {\nB --> C\n}")]
    [InlineData("classDiagram\nclass {\n}")]
    public void ReopenedOrUnnamedContainers_DoNotFailTheDiagram(string source)
    {
        var svg = MermaidRenderer.RenderSvg(source);
        SvgDocument.Parse(svg);
    }

    [Fact]
    public void EdgeStyle_StaysWithItsEdgeWhenOthersAreDropped()
    {
        // C exceeds MaxNodes, so the dotted edge is dropped; the thick edge must keep its own style and label
        var options = new MermaidRenderOptions { Limits = new MermaidResourceLimits { MaxNodes = 2 } };
        var svg = MermaidRenderer.RenderSvg("flowchart TD\nA --> B\nA -.->|dropped| C\nA ==>|kept| B", options);
        Assert.Contains(">kept<", svg, StringComparison.Ordinal);
        Assert.Contains("stroke-width=\"2.6\"", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("dropped", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("stroke-dasharray", svg, StringComparison.Ordinal);
    }

    public static IEnumerable<object[]> ExpandingSources()
    {
        string Repeat(string item, string separator, int count) => string.Join(separator, Enumerable.Repeat(item, count));
        yield return ["packet range", "packet-beta\n0-2147483647: \"x\"\n+2147483647: \"y\"\n2147483647: \"z\""];
        yield return ["xychart values", "xychart-beta\nbar [" + Repeat("1", ",", 100_000) + "]"];
        yield return ["block cells", "block-beta\n" + Repeat("a", " ", 100_000)];
        yield return ["timeline events", "timeline\n2026" + Repeat(" : a", "", 60_000)];
        yield return ["radar axes", "radar-beta\naxis " + Repeat("a", ",", 100_000) + "\ncurve c{1,2,3}"];
        yield return ["journey actors", "journey\nt: 5: " + string.Join(',', Enumerable.Range(0, 40_000))];
        yield return ["sankey cycle", "sankey-beta\n" + string.Join('\n', Enumerable.Range(0, 4000).Select(i => $"n{i},n{(i + 1) % 4000},1"))];
        yield return ["state chain", "stateDiagram-v2\n" + string.Join('\n', Enumerable.Range(0, 4000).Select(i => $"s{i} --> s{i + 1}"))];
        yield return ["class chain", "classDiagram\n" + string.Join('\n', Enumerable.Range(0, 4000).Select(i => $"C{i} --> C{i + 1}"))];
        yield return ["mindmap depth", "mindmap\n" + string.Join('\n', Enumerable.Range(0, 700).Select(i => new string(' ', i) + "n"))];
        yield return ["open edge labels", "flowchart TD\n" + Repeat("--", " ", 80_000)];
    }

    [Theory]
    [MemberData(nameof(ExpandingSources))]
    public void SmallSources_CannotExpandWithoutLimit(string name, string source)
    {
        string svg;
        try
        {
            svg = MermaidRenderer.RenderSvg(source);
        }
        catch (InvalidOperationException)
        {
            return; // over budget: the host falls back to showing the source
        }
        Assert.True(svg.Length <= SvgBuilder.MaxMarkupLength + 64 * 1024, $"{name}: {svg.Length} chars");
    }

    [Fact]
    public void NodeLimit_AppliesToEveryGraphDiagram()
    {
        var options = new MermaidRenderOptions { Limits = new MermaidResourceLimits { MaxNodes = 3, MaxEdges = 2 } };
        var svg = MermaidRenderer.RenderSvg("stateDiagram-v2\n" + string.Join('\n', Enumerable.Range(0, 20).Select(i => $"s{i} --> s{i + 1}")), options);
        Assert.Equal(3, Regex.Matches(svg, "<text ").Count);
        Assert.Equal(2, Regex.Matches(svg, "marker-end=").Count);
    }

    [Theory]
    [MemberData(nameof(All24Diagrams))]
    public void MalformedSources_NeverThrow(MermaidDiagramType type, string source)
    {
        // Deterministic mutations of a valid diagram: the shapes streamed or hand-edited Markdown produces
        var random = new Random(20261223 + (int)type);
        const string Junk = "{}[]()<>|:;,-=.\"'%&~#@*+ \n\t\0\uD83D\uFFFE";
        int headerEnd = source.IndexOf('\n');
        for (int round = 0; round < 150; round++)
        {
            var text = new StringBuilder(source);
            for (int edit = random.Next(1, 6); edit > 0; edit--)
            {
                int at = random.Next(headerEnd, text.Length);
                switch (random.Next(4))
                {
                    case 0: text.Insert(at, Junk[random.Next(Junk.Length)]); break;
                    case 1: text.Remove(at, Math.Min(random.Next(1, 8), text.Length - at)); break;
                    case 2: text.Length = Math.Max(headerEnd + 1, at); break;
                    default: text.Append('\n').Append(source, headerEnd + 1, random.Next(source.Length - headerEnd - 1)); break;
                }
            }
            string mutated = text.ToString();
            var error = Record.Exception(() => SvgDocument.Parse(MermaidRenderer.RenderSvg(mutated)));
            Assert.True(error is null, $"{type} round {round}: {error}\n---\n{mutated}");
        }
    }

    [Fact]
    public void Render_RecordsTheDisplayListBeforeTheFirstDraw()
    {
        var result = Assert.IsType<SvgDiagramResult>(new MermaidDiagramRenderer().Render("flowchart LR\nA --> B", LightContext));
        Assert.True(result.IsPrepared);
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(-0.001, "0")]
    [InlineData(12, "12")]
    [InlineData(12.5, "12.5")]
    [InlineData(-3.07, "-3.07")]
    [InlineData(0.999, "1")]
    [InlineData(999999999999.75, "999999999999.75")]
    public void SvgNumbers_UseAtMostTwoDecimals(double value, string expected)
    {
        Assert.Equal(expected, SvgBuilder.F(value).ToString());
        Assert.Equal(expected, new StringBuilder().Append(CultureInfo.InvariantCulture, $"{SvgBuilder.F(value)}").ToString());
    }
}
