using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using StreamMark.Mermaid;
using StreamMark.Mermaid.Engine;
using Xunit;

namespace AwAUI.Markdown.Mermaid.UnitTests;

/// <summary>Spellings that mermaid.js accepts and people (and language models) write. Each used to lose nodes, edges or text.</summary>
public sealed class MermaidSyntaxTests
{
    private static string Svg(string source) => MermaidRenderer.RenderSvg(source);

    private static string[] Texts(string svg) =>
        [.. Regex.Matches(svg, "<text [^>]*>([^<]*)</text>").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value))];

    private static FlowchartParser Flow(string source)
    {
        var limits = new MermaidResourceLimits();
        var parser = new FlowchartParser(limits);
        parser.Parse(MermaidPreprocessor.Process(source, limits));
        return parser;
    }

    /// <summary>One edge per entry: source, line and markers, length, label, target.</summary>
    private static string Describe(FlowchartParser chart) => string.Join("; ", chart.Edges.Select(e =>
    {
        var l = e.Link;
        string line = l.Line switch { FlowchartLine.Dotted => ".", FlowchartLine.Thick => "=", FlowchartLine.Invisible => "~", _ => "-" };
        static string End(string marker, string arrow) => marker switch { "arrow" => arrow, "cross" => "x", "circle" => "o", _ => "" };
        string label = l.Label is null ? "" : $"|{l.Label}|";
        return $"{e.Source} {End(l.StartMarker, "<")}{line}{l.Length}{End(l.EndMarker, ">")}{label} {e.Target}";
    }));

    [Theory]
    [InlineData("A-->B", "A -1> B")]
    [InlineData("A --> B;B --> C;", "A -1> B; B -1> C")]
    [InlineData("A ----> B", "A -3> B")]
    [InlineData("A --- B ---- C", "A -1 B; B -2 C")]
    [InlineData("A--yes-->B", "A -1>|yes| B")]
    [InlineData("A -- yes ---> B", "A -2>|yes| B")]
    [InlineData("A -- a - b --- B", "A -1|a - b| B")]
    [InlineData("A -- \"x --> y\" --> B", "A -1>|x --> y| B")]
    [InlineData("A-->|yes|B", "A -1>|yes| B")]
    [InlineData("A -->|\"a|b\"| B", "A -1>|a|b| B")]
    [InlineData("A -.-> B -.- C -..-> D", "A .1> B; B .1 C; C .2> D")]
    [InlineData("A-. v1.2 .->B", "A .1>|v1.2| B")]
    [InlineData("A ==> B == x ==> C === D", "A =1> B; B =1>|x| C; C =1 D")]
    [InlineData("A ~~~ B", "A ~1 B")]
    [InlineData("A x--x B o--o C <--> D", "A x-1x B; B o-1o C; C <-1> D")]
    [InlineData("A <-.-> B <==> C", "A <.1> B; B <=1> C")]
    [InlineData("box-->foo", "box -1> foo")]
    [InlineData("a-b --> c.d_e", "a-b -1> c.d_e")]
    [InlineData("A & B --> C & D", "A -1> C; A -1> D; B -1> C; B -1> D")]
    [InlineData("A e1@--> B", "A -1> B")]
    [InlineData("A[x --> y] --> B(a & b; c)", "A -1> B")]
    [InlineData("A[\"x\"]:::hot --> B:::cold", "A -1> B")]
    [InlineData("A -> B", "A -1> B")]
    [InlineData("开始 --> 结束", "开始 -1> 结束")]
    public void Flowchart_Links(string source, string expected)
    {
        Assert.Equal(expected, Describe(Flow("flowchart TD\n" + source)));
        Assert.Equal(expected, Describe(Flow("graph TD; " + source)));
    }

    [Theory]
    [InlineData("A[text]", "text", nameof(FlowchartNodeShape.Rectangle))]
    [InlineData("A(text)", "text", nameof(FlowchartNodeShape.Rounded))]
    [InlineData("A([text])", "text", nameof(FlowchartNodeShape.Stadium))]
    [InlineData("A[(text)]", "text", nameof(FlowchartNodeShape.Cylinder))]
    [InlineData("A(((text)))", "text", nameof(FlowchartNodeShape.DoubleCircle))]
    [InlineData("A>text]", "text", nameof(FlowchartNodeShape.Asymmetric))]
    [InlineData("A[/text\\]", "text", nameof(FlowchartNodeShape.Trapezoid))]
    [InlineData("A{\"is it (really) [so]?\"}", "is it (really) [so]?", nameof(FlowchartNodeShape.Diamond))]
    [InlineData("A[call(x) and y[0]]", "call(x) and y[0]", nameof(FlowchartNodeShape.Rectangle))]
    [InlineData("A[unclosed) text] --> B", "unclosed) text", nameof(FlowchartNodeShape.Rectangle))]
    [InlineData("A[\"`**bold** and *it*`\"]", "bold and it", nameof(FlowchartNodeShape.Rectangle))]
    [InlineData("A[fa:fa-car Drive]", "Drive", nameof(FlowchartNodeShape.Rectangle))]
    [InlineData("A@{ shape: cyl, label: \"a, b\" }", "a, b", nameof(FlowchartNodeShape.Cylinder))]
    [InlineData("A@{\n  shape: diam\n  label: \"x\"\n}", "x", nameof(FlowchartNodeShape.Diamond))]
    [InlineData("A[\"line one\nline two\"]", "line one\nline two", nameof(FlowchartNodeShape.Rectangle))]
    public void Flowchart_Shapes(string source, string label, string shape)
    {
        var node = Flow("flowchart TD\n" + source).Nodes[0];
        Assert.Equal(("A", label, shape), (node.Id, node.Label, node.Shape.ToString()));
    }

    [Fact]
    public void Flowchart_KeywordsAreStatementsOnlyWhereTheyCanBe()
    {
        var chart = Flow("flowchart TD\nsubgraph one; A-->B; end; end --> class\nstyle --> A\nendpoint --> A\nclass A,B hot\nclassDef hot fill:#f00");
        Assert.Equal("A -1> B; end -1> class; style -1> A; endpoint -1> A", Describe(chart));
        Assert.Equal("one", Assert.Single(chart.Subgraphs).Id);
        Assert.Null(chart.Nodes.Single(n => n.Id == "end").SubgraphId);
    }

    [Fact]
    public void Flowchart_InnermostSubgraphOwnsANode()
    {
        var chart = Flow("flowchart TD\nsubgraph outer\nA --> B\nsubgraph inner\nB --> C\nend\nC --> D\nend");
        Assert.Equal(["outer", "inner", "inner", "outer"], chart.Nodes.Select(n => n.SubgraphId!));
    }

    [Fact]
    public void Styles_ApplyRegardlessOfOrderAndAcceptColorFunctions()
    {
        string svg = Svg("""
            flowchart TD
            class A hot
            classDef hot fill:rgb(1, 2, 3),stroke:hsl(10, 50%, 50%),stroke-dasharray: 4\,2
            A --> B
            B --> C
            linkStyle 1 stroke:rgb(9, 8, 7),stroke-width:4px
            style C fill:nonsense
            """);
        Assert.Contains("fill=\"rgb(1, 2, 3)\"", svg);
        Assert.Contains("stroke=\"hsl(10, 50%, 50%)\"", svg);
        Assert.Contains("stroke-dasharray=\"4,2\"", svg);
        Assert.Contains("stroke=\"rgb(9, 8, 7)\" stroke-width=\"4\"", svg);
        Assert.DoesNotContain("nonsense", svg);
        foreach (Match m in Regex.Matches(svg, @"url\(#([^)]*)\)")) Assert.Contains($"id=\"{m.Groups[1].Value}\"", svg);
    }

    [Fact]
    public void Entities_AndFormattingTagsAreResolvedInLabels()
    {
        string svg = Svg("flowchart TD\nA[\"#quot;a#quot; #35;1 &lt;x&gt; <b>bold</b><br>next List<T>\"] -->|1 #59; 2| B");
        Assert.Equal(["\"a\" #1 <x> bold", "next List<T>", "1 ; 2", "B"], Texts(svg).OrderBy(t => t == "B" ? 3 : t == "1 ; 2" ? 2 : t.StartsWith("next") ? 1 : 0));
    }

    [Fact]
    public void Preprocessor_ReadsDirectivesDescriptionsAndHeaderStatements()
    {
        var doc = MermaidPreprocessor.Process("%%{init: {}}%% graph LR; A-->B\naccDescr {\n first\n second\n}\nB-->C", new MermaidResourceLimits());
        Assert.Equal((MermaidDiagramType.Flowchart, "graph LR", "first second"), (doc.Kind, doc.HeaderLine, doc.AccDescr));
        Assert.Equal(["graph LR", "A-->B", "B-->C"], doc.Lines);
        // An unclosed description must not hide the diagram
        Assert.Equal(["graph LR", "A-->B"], MermaidPreprocessor.Process("graph LR\naccDescr { oops\nA-->B", new MermaidResourceLimits()).Lines);
    }

    [Theory]
    [InlineData("android->>B: hi", "android", "hi")]
    [InlineData("option-->>B: hi", "option", "hi")]
    [InlineData("end->>B: hi", "end", "hi")]
    [InlineData("else ->> B: hi", "else", "hi")]
    [InlineData("proxy-x1->>B: hi", "proxy-x1", "hi")]
    [InlineData("A<<->>B: hi", "A", "hi")]
    [InlineData("A-xB: hi", "A", "hi")]
    [InlineData("A->>+B: hi", "A", "hi")]
    [InlineData("A-)B: a -> b", "A", "a -> b")]
    public void Sequence_Messages(string message, string from, string text)
    {
        string[] texts = Texts(Svg("sequenceDiagram\n" + message));
        Assert.Equal(new[] { from, from, "B", "B", text }.Order(), texts.Order());
    }

    [Fact]
    public void Sequence_BlocksMayLackLabelsAndBoxesEndSeparately()
    {
        string[] texts = Texts(Svg("""
            sequenceDiagram
            box Aqua Team one
            participant A
            end
            loop
            A->>B: one
            end
            alt x -> y
            A->>B: two<br/>lines
            else
            B->A: three
            end
            """));
        Assert.Equal(["A", "A", "B", "B", "Team one", "[x -> y]", "alt", "lines", "loop", "one", "three", "two"], texts.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Sequence_NothingLeavesTheCanvas()
    {
        string svg = Svg($"""
            sequenceDiagram
            Note left of A: {new string('l', 60)}
            A->>B: {new string('m', 90)}
            B->>B: {new string('s', 70)}
            Note right of B: {new string('r', 60)}
            loop {new string('c', 150)}
            A->>A: x
            end
            """);
        double width = double.Parse(Regex.Match(svg, "width=\"([\\d.]+)\"").Groups[1].Value, CultureInfo.InvariantCulture);
        foreach (Match m in Regex.Matches(svg, "<text x=\"(-?[\\d.]+)\"[^>]*font-size=\"([\\d.]+)\"([^>]*)>([^<]*)<"))
        {
            double x = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            double w = SvgBuilder.MeasureText(WebUtility.HtmlDecode(m.Groups[4].Value), double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
            double left = m.Groups[3].Value.Contains("start") ? x : x - w / 2;
            Assert.True(left >= 0 && left + w <= width, $"{m.Groups[4].Value} spans {left}..{left + w} of {width}");
        }
    }

    [Theory]
    [InlineData("Foo-->Bar", "arrow-open", "Foo|Bar")]
    [InlineData("Foo <|-- Bar", "triangle-open", "Foo|Bar")]
    [InlineData("Foo..|>Bar : is", "triangle-open", "Foo|Bar|is")]
    [InlineData("Foo \"1\" *-- \"0..*\" Bar : has", "diamond-filled", "Foo|Bar|1|0..*|has")]
    [InlineData("Foo o-- Bar", "diamond-open", "Foo|Bar")]
    [InlineData("Foo--Bar", null, "Foo|Bar")]
    [InlineData("Foo--other", null, "Foo|other")]
    [InlineData("class Foo~T~\nFoo --> Bar", "arrow-open", "Foo<T>|Bar")]
    [InlineData("class Foo[\"A label\"]\nFoo --> Bar", "arrow-open", "A label|Bar")]
    [InlineData("note for Foo \"text\"", null, "Foo|text")]
    [InlineData("class Foo { +run()* }", null, "Foo|+run()")]
    [InlineData("class Foo {\n}\nclass Bar:::x", null, "Foo|Bar")]
    public void Class_Statements(string source, string? marker, string texts)
    {
        string svg = Svg("classDiagram\n" + source);
        Assert.Equal(texts.Split('|').Order(StringComparer.Ordinal), Texts(svg).Order(StringComparer.Ordinal));
        if (marker is null) Assert.DoesNotContain("<marker", svg);
        else Assert.Contains($"id=\"m-{marker}-", svg);
    }

    [Theory]
    [InlineData("List~T~", "List<T>")]
    [InlineData("+List~Map~K, V~~ items", "+List<Map<K, V>> items")]
    [InlineData("+a(List~A~ x) List~B~", "+a(List<A> x) List<B>")]
    [InlineData("~packagePrivate()", "~packagePrivate()")]
    [InlineData("~items List~T~", "~items List<T>")]
    public void Class_Generics(string source, string expected) => Assert.Equal(expected, ClassDiagram.FormatGenerics(source));

    [Fact]
    public void State_ScopesNotesAndClasses()
    {
        string svg = Svg("""
            stateDiagram-v2
            classDef bad fill:#fecaca
            [*] --> A
            A:::bad --> B : go
            A --> [*]
            B --> [*]
            note right of A
              two
              lines
            end note
            note left of B : one
            Alone
            state "Long name" as C
            """);
        Assert.Equal(["A", "Alone", "B", "Long name", "go", "lines", "one", "two"], Texts(svg).Order(StringComparer.Ordinal));
        Assert.Contains("#fecaca", svg);
        // One start dot; the end is a ring and a dot
        Assert.Equal(3, Regex.Matches(svg, "<circle ").Count);
    }

    [Theory]
    [InlineData("A ||--o{ B : has", "A|B|1 has 0..*")]
    [InlineData("foo||--||bar : x", "foo|bar|1 x 1")]
    [InlineData("\"Order Item\" ||--|{ B : \"is in\"", "Order Item|B|1 is in 1..*")]
    [InlineData("p[Person]\np }o..o| B : x", "Person|B|0..* x 0..1")]
    [InlineData("LINE-ITEM ||--|| B", "LINE-ITEM|B|1  1")]
    [InlineData("A one or more to zero or one B : x", "A|B|1..* x 0..1")]
    [InlineData("A { string id PK \"the key\" }", "A|string|id|PK the key")]
    [InlineData("A {\nint n\n}\nB", "A|int|n|B")]
    public void Er_Statements(string source, string texts) =>
        Assert.Equal(texts.Split('|').Order(StringComparer.Ordinal), Texts(Svg("erDiagram\n" + source)).Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("YYYY-MM-DD", "2026-12-04", "2026-12-14")]
    [InlineData("DD-MM-YYYY", "04-12-2026", "14-12-2026")]
    [InlineData("MM/DD/YYYY", "12/04/2026", "12/14/2026")]
    public void Gantt_UsesTheDeclaredDateFormat(string format, string start, string end)
    {
        string[] texts = Texts(Svg($"gantt\ndateFormat {format}\naxisFormat %Y-%m-%d\nsection Build\nWork :crit, active, w, {start}, {end}"));
        Assert.Contains("Build", texts);
        Assert.Contains("2026-12-04", texts);
        Assert.Contains("2026-12-14", texts);
    }

    [Fact]
    public void Gantt_SkipsExcludedDaysAndResolvesLaterTasks()
    {
        // Friday plus three working days ends on Wednesday; "First" waits for the later-declared one
        string svg = Svg("gantt\naxisFormat %d\ndateFormat YYYY-MM-DD\nexcludes weekends\nFirst :after b, 1d\nSecond :b, 2026-12-04, 3d");
        double[] x = [.. Regex.Matches(svg, "<rect x=\"([\\d.]+)\"[^>]* width=\"([\\d.]+)\"").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
        double[] w = [.. Regex.Matches(svg, "<rect x=\"[\\d.]+\"[^>]* width=\"([\\d.]+)\"").Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))];
        Assert.Equal(x[1] + w[1], x[0], 0.1);
        Assert.Equal(5, w[1] / w[0], 0.05);
    }

    [Theory]
    [InlineData("the quick brown fox", "the quick\nbrown fox")]
    [InlineData("abcdefghijklmnopqrstuvwxyz", "abcdefghijk\nlmnopqrstuvw\nxyz")]
    [InlineData("中文标签自动换行测试", "中文标签自\n动换行测试")]
    public void WrapText_KeepsLinesWithinTheWidth(string text, string expected)
    {
        string wrapped = SvgBuilder.WrapText(text, 10, 62);
        Assert.Equal(expected.Replace("\n", ""), wrapped.Replace("\n", ""));
        Assert.All(wrapped.Split('\n'), line => Assert.True(SvgBuilder.MeasureText(line, 10) <= 62, line));
        Assert.Equal(expected.Count(c => c == '\n'), wrapped.Count(c => c == '\n'));
    }

    [Theory]
    [InlineData("flowchart TD\n", "A[[[x] --> B[y] & ")]
    [InlineData("flowchart TD\n", "-- a \" -. b == ")]
    [InlineData("flowchart TD\n", "a & ")]
    [InlineData("flowchart TD\n", "a\"; ")]
    [InlineData("flowchart TD\n", "a -.b ")]
    [InlineData("flowchart TD\n", "#a<b")]
    [InlineData("sequenceDiagram\n", "A->>B: x\nloop\n")]
    [InlineData("classDiagram\n", "A --> B~T~\nclass X {\n")]
    [InlineData("stateDiagram-v2\n", "A --> B\nnote right of A\n")]
    [InlineData("erDiagram\n", "A one to one B\nX {\n")]
    [InlineData("gantt\nexcludes weekends\n", "t :a, 2026-01-01, 900d\n")]
    public void HugeOrUnclosedInput_StaysFast(string header, string unit)
    {
        string source = header + string.Concat(Enumerable.Repeat(unit, 256 * 1024 / unit.Length));
        var watch = Stopwatch.StartNew();
        try
        {
            Svg(source);
        }
        catch (InvalidOperationException)
        {
            // The markup budget is allowed to stop it
        }
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), $"{watch.ElapsedMilliseconds} ms");
    }

    // ---------------------------------------------------------------- charts and the smaller diagrams

    /// <summary>Name, source, and texts that must be shown (line breaks from wrapping count as blanks).</summary>
    public static TheoryData<string, string, string[]> Diagrams() => new()
    {
        { "pie", "pie showData title Pets\n\"Cats: indoor\" : 45\n\"A label long enough that it has to be wrapped onto another line of the legend\" : 3", ["Pets", "Cats: indoor (45)", "A label long enough that it has to be wrapped onto another line of the legend (3)"] },
        { "mindmap", "mindmap\n  root((Top))\n    a))Bang((\n    b)Cloud(\n    c[\"x (y) [z]\"]:::hot\n      ::icon(fa fa-book)\n    A child with a text that is much too long to stay on one single line", ["Top", "Bang", "Cloud", "x (y) [z]", "A child with a text that is much too long to stay on one single line"] },
        { "git", "gitGraph TB:\n  commit id: \"a tag: x\" tag: \"v1\" tag: \"v2\"\n  branch \"my feature\" order: 2\n  commit \"just a message\"\n  checkout main\n  merge \"my feature\" id: \"M\"\n  cherry-pick id: \"a tag: x\"", ["main", "my feature", "a tag: x", "v1", "v2", "just a message", "M", "cherry-pick: a tag: x"] },
        { "journey", "journey\n  title Day\n  section Morning\n    Look for the thing that went missing yesterday: 2: Me, Cat, A, B, C, D, E, F, G, H, I, J, K\n  section Morning\n    Tea: 9", ["Day", "Morning", "Look for the thing that went missing yesterday", "K", "Tea"] },
        { "quadrant", "quadrantChart\n  x-axis \"Low reach\" --> High reach\n  y-axis A long name for the low end --> High\n  quadrant-1 Expand\n  P:::c: [1, 1] radius: 12, color: #ff3300\n  \"Q: q\": [0, 0]\n  classDef c color: #109060", ["Low reach", "High reach", "A long name for the low end", "High", "Expand", "P", "Q: q"] },
        { "xychart", "xychart-beta horizontal\n  title \"T\"\n  x-axis \"Months\" [\"jan, early\", feb]\n  y-axis \"Revenue in dollars\" -20 --> 110\n  bar \"Plan\" [50, -10]\n  line \"Actual\" [5, +60.5]", ["T", "Months", "jan, early", "feb", "Revenue in dollars", "Plan", "Actual", "0", "100"] },
        { "sankey", "sankey-beta\n\"Heat, \"\"waste\"\"\",Grid,10\nGrid,Homes,7\nHomes,Grid,1", ["Heat, \"waste\" 10", "Grid 11", "Homes 7"] },
        { "block", "block-beta\n  columns 3\n  block:g[\"Group\"]:2\n    a[\"A text\"] b((\"B\"))\n  end\n  space\n  go<[\"Go on\"]>(right, down)\n  a -- \"calls\" --> d[(\"Data\")]\n  style a fill:#f00", ["Group", "A text", "B", "Go on", "calls", "Data"] },
        { "packet", "packet\n  title TCP\n  0-30: \"Ports\"\n  31: \"URG\"\n  +40: \"Rest\"", ["TCP", "Ports", "URG", "Rest", "31", "71"] },
        { "radar", "radar-beta\n  curve a[\"Alice, B.\"]{ y: 2, x: 1, z: 3 }, b{4,5,6}\n  axis x[\"X axis\"], y, z[\"Z, last\"]\n  ticks 2", ["Alice, B.", "b", "X axis", "y", "Z, last", "6"] },
        { "treemap", "treemap-beta\n\"All\"\n  \"A: a\": 30:::hot\n  \"B\", 20\nclassDef hot fill:#d33", ["All", "50", "A: a", "30", "B", "20"] },
        { "venn", "venn-beta\n  set A[\"One\"]:20\n  set B\n  set C\n  set D[\"Four\"]\n  union A,B[\"AB\"]:4\n  union A,D[\"AD\"]", ["One", "B", "C", "Four", "AB", "AD"] },
        { "tree", "treeView-beta\n  \"src/\"\n    \"a.cs\"", ["src/", "a.cs"] },
        { "architecture", "architecture-beta\n  group g(cloud)[My group]\n  service a(server)[A service with quite a long label] in g\n  service b(logos:aws-s3)[B]\n  junction j\n  a{group}:R -[reads]-> L:b\n  b:R -- L:j", ["My group", "A service with quite a long label", "B", "reads"] },
        { "c4", "C4Container\n  title C\n  System_Boundary(s, \"Sys\")\n  {\n    Container(a, \"App\", \"C#, .NET\", \"A description that is considerably longer than thirty-four characters\")\n    ContainerDb(d, \"Db\", $techn=\"SQL\")\n  }\n  Person_Ext(p, \"User\", $tags=\"v1\")\n  Rel(p, a, \"Uses\", \"HTTPS\")\n  UpdateElementStyle(a, $bgColor=\"red\")\n  UpdateLayoutConfig($c4ShapeInRow=\"3\", $c4BoundaryInRow=\"1\")", ["C", "Sys [System]", "App", "[Container: C#, .NET]", "A description that is considerably longer than thirty-four characters", "Db", "[Container: SQL]", "User", "[External Person]", "Uses", "[HTTPS]"] },
        { "requirement", "requirementDiagram\n  direction LR\n  requirement \"my req\":::hot { id: 1.1 }\n  element e {\n    text: a text that is considerably longer than thirty-four characters are\n  }\n  \"my req\" <- satisfies - e\n  classDef hot fill:#f96", ["my req", "ID: 1.1", "e", "Text: a text that is considerably longer than thirty-four characters are", "<<satisfies>>"] },
    };

    [Theory]
    [MemberData(nameof(Diagrams))]
    public void Diagram_ShowsAllTextInsideTheCanvas(string name, string source, string[] expected)
    {
        string svg = Svg(source);
        string shown = " " + string.Join(' ', Texts(svg)) + " ";
        foreach (var text in expected) Assert.True(shown.Contains($" {text} ", StringComparison.Ordinal), $"{name}: \"{text}\" is missing in: {shown}");
        AssertInsideCanvas(name, svg);
    }

    private static void AssertInsideCanvas(string name, string svg)
    {
        static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);
        var box = Regex.Match(svg, "viewBox=\"([-0-9.]+) ([-0-9.]+) ([-0-9.]+) ([-0-9.]+)\"").Groups;
        double left = Number(box[1].Value), right = left + Number(box[3].Value), bottom = Number(box[4].Value);
        var texts = Regex.Matches(svg, "<text ([^>]*)>([^<]*)</text>");
        Assert.NotEmpty(texts);
        foreach (Match m in texts)
        {
            string attributes = m.Groups[1].Value;
            string Attribute(string key, string fallback) => Regex.Match(" " + attributes, $" {key}=\"([^\"]*)\"") is { Success: true } found ? found.Groups[1].Value : fallback;
            double x = Number(Attribute("x", "0")), y = Number(Attribute("y", "0")), size = Number(Attribute("font-size", "14"));
            double width = SvgBuilder.MeasureText(WebUtility.HtmlDecode(m.Groups[2].Value), size);
            double start = Attribute("text-anchor", "middle") switch { "start" => x, "end" => x - width, _ => x - width * 0.5 };
            bool inside = start >= left - 0.5 && start + width <= right + 0.5 && y - size * 0.4 >= 0 && y + size * 0.4 <= bottom;
            Assert.True(inside, $"{name}: \"{m.Groups[2].Value}\" at {start:F0}..{start + width:F0}, {y:F0} is outside of {left}..{right} x {bottom}");
        }
    }

    [Fact]
    public void Title_WiderThanTheDiagramExtendsTheCanvas()
    {
        const string title = "A title that is a great deal wider than the two tiny nodes underneath it could ever become";
        foreach (var body in new[] { "flowchart TD\nA --> B", "stateDiagram-v2\na --> b", "mindmap\n  a", "erDiagram\nA ||--o{ B : x" })
        {
            string svg = Svg($"---\ntitle: {title}\n---\n{body}");
            Assert.Contains(title, Texts(svg));
            AssertInsideCanvas(body, svg);
        }
    }

    private static Dictionary<string, (double X, double Y)> TextPositions(string svg) =>
        Regex.Matches(svg, "<text x=\"([-0-9.]+)\" y=\"([-0-9.]+)\"[^>]*>([^<]*)</text>")
            .GroupBy(m => m.Groups[3].Value)
            .ToDictionary(g => g.Key, g => (double.Parse(g.First().Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(g.First().Groups[2].Value, CultureInfo.InvariantCulture)));

    [Fact]
    public void Architecture_FollowsTheSidesOfTheEdges()
    {
        var at = TextPositions(Svg("architecture-beta\nservice a(server)[A]\nservice b(server)[B]\nservice c(server)[C]\nservice d(server)[D]\na:L -- R:b\na:B --> T:c\nb:T <-- B:d"));
        Assert.True(at["B"].X < at["A"].X && at["B"].Y == at["A"].Y, "b is left of a");
        Assert.True(at["C"].Y > at["A"].Y && at["C"].X == at["A"].X, "c is below a");
        Assert.True(at["D"].Y < at["B"].Y && at["D"].X == at["B"].X, "d is above b");
    }

    [Theory]
    [InlineData("a:R -- L:b\nb:R -- L:a")]
    [InlineData("a:R -- R:b")]
    [InlineData("a -- b\nb --> c")]
    [InlineData("a:R -- L:b\na:R -- L:c\na:R -- L:d\nd:T -- B:c")]
    public void Architecture_ContradictingSidesStillShowEverything(string edges)
    {
        string svg = Svg("architecture-beta\ngroup g(cloud)[G]\nservice a(server)[A] in g\nservice b(server)[B]\nservice c(server)[C] in g\nservice d(server)[D]\n" + edges);
        Assert.Superset(new HashSet<string> { "A", "B", "C", "D", "G" }, Texts(svg).ToHashSet());
        AssertInsideCanvas(edges, svg);
    }

    [Fact]
    public void Radar_NamedValuesFollowTheAxesNotTheirOrder()
    {
        static string Shape(string curve) => Regex.Match(Svg($"radar-beta\naxis x, y, z\n{curve}"), "<polygon points=\"([^\"]*)\"[^>]*fill-opacity").Groups[1].Value;
        Assert.NotEmpty(Shape("curve a{1, 2, 3}"));
        Assert.Equal(Shape("curve a{1, 2, 3}"), Shape("curve a{z: 3, x: 1, y: 2}"));
        Assert.Equal(Shape("curve a{1, 2, 3}"), Shape("curve a{\n1,\n2, 3\n}"));
    }

    [Fact]
    public void Block_DeclarationWinsOverTheLinkThatMentionedTheBlockFirst()
    {
        var at = TextPositions(Svg("block-beta\ncolumns 1\na --> z\nb\nz"));
        Assert.True(at["a"].Y < at["b"].Y && at["b"].Y < at["z"].Y);
    }

    [Fact]
    public void Venn_CirclesOverlapOnlyWhereAUnionIsDeclared()
    {
        var circles = Regex.Matches(Svg("venn-beta\nset A:10\nset B:10\nset C:10\nset D:10\nunion A,B\nunion C,D"), "<circle cx=\"([^\"]*)\" cy=\"([^\"]*)\" r=\"([^\"]*)\"")
            .Select(m => (X: double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Y: double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), R: double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture))).ToArray();
        Assert.Equal(4, circles.Length);
        for (int a = 0; a < 4; a++)
        {
            for (int b = a + 1; b < 4; b++)
            {
                double distance = Math.Sqrt(Math.Pow(circles[a].X - circles[b].X, 2) + Math.Pow(circles[a].Y - circles[b].Y, 2));
                Assert.Equal((a, b) is (0, 1) or (2, 3), distance < circles[a].R + circles[b].R);
            }
        }
    }

    public static TheoryData<string, string> LargeDiagrams()
    {
        static string Lines(int count, Func<int, string> line) => string.Join('\n', Enumerable.Range(0, count).Select(line));
        return new()
        {
            { "venn", "venn-beta\n" + Lines(512, i => $"set s{i}") + "\n" + Lines(100, _ => "union " + string.Join(',', Enumerable.Range(0, 512).Select(i => $"s{i}")) + "[\"x\"]") },
            { "architecture", "architecture-beta\n" + Lines(500, i => $"service s{i}(server)[S{i}]") + "\n" + Lines(1000, i => $"s{i % 37}:R -- L:s{i % 500}") },
            { "architecture groups", "architecture-beta\n" + Lines(500, i => $"group g{i}[G{i}]" + (i > 0 ? $" in g{i - 1}" : "")) + "\nservice a(x)[A] in g499\nservice b(x)[B]\na:R -- L:b" },
            { "sankey", "sankey-beta\n" + Lines(1024, i => $"n{i % 97},n{i * 31 % 101},{i + 1}") },
            { "treemap", "treemap-beta\n" + Lines(4000, i => new string(' ', i) + $"\"n{i}\"") },
            { "mindmap", "mindmap\n" + Lines(4000, i => new string(' ', i % 60) + $"n{i}") },
            { "git", "gitGraph\n" + Lines(4000, i => i % 3 == 0 ? $"branch b{i}" : "commit") },
            { "block", "block-beta\n" + Lines(4000, i => i % 2 == 0 ? $"block:g{i}" : $"a{i} --> a{i - 2}") },
            { "xychart", "xychart-beta\n" + Lines(300, _ => "bar [" + string.Join(',', Enumerable.Range(0, 400)) + "]") },
        };
    }

    [Theory]
    [MemberData(nameof(LargeDiagrams))]
    public void LargeDiagrams_StayFast(string name, string source)
    {
        var watch = Stopwatch.StartNew();
        try { Svg(source); }
        catch (InvalidOperationException) { } // too much markup is refused, not rendered
        Assert.True(watch.ElapsedMilliseconds < 5000, $"{name} took {watch.ElapsedMilliseconds} ms");
    }
}
