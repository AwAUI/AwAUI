using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using StreamMark.Mermaid;
using StreamMark.Mermaid.Engine;
using Xunit;

namespace AwAUI.Markdown.Mermaid.UnitTests;

/// <summary>Checks the geometry of the layered layout: what a reader could misread is a failure, whatever the exact coordinates.</summary>
public sealed class MermaidLayoutTests
{
    private const double Tolerance = 0.75;

    private sealed record Graph(List<LayoutNode> Nodes, List<LayoutEdge> Edges, List<LayoutSubgraph> Subgraphs);

    private static LayoutResult Compute(Graph g, LayoutDirection direction) =>
        LayeredGraphLayout.Compute(g.Nodes, g.Edges, g.Subgraphs, direction, new MermaidResourceLimits());

    private static Graph RandomGraph(int seed)
    {
        var random = new Random(seed);
        int nodeCount = random.Next(1, 22);
        int subgraphCount = random.Next(0, 6);
        var subgraphs = Enumerable.Range(0, subgraphCount).Select(i => new LayoutSubgraph
        {
            Id = $"g{i}",
            Title = random.Next(4) == 0 ? "" : $"Group {i}",
            ParentId = i > 0 && random.Next(2) == 0 ? $"g{random.Next(i)}" : null,
            Direction = random.Next(3) == 0 ? (LayoutDirection)random.Next(4) : null,
        }).ToList();
        var nodes = Enumerable.Range(0, nodeCount).Select(i => new LayoutNode
        {
            Id = $"n{i}",
            Width = random.Next(20, 180),
            Height = random.Next(20, 90),
            SubgraphId = subgraphCount > 0 && random.Next(3) > 0 ? $"g{random.Next(subgraphCount)}" : null,
        }).ToList();
        var edges = Enumerable.Range(0, random.Next(0, nodeCount * 2)).Select(_ => new LayoutEdge
        {
            SourceId = End(),
            TargetId = End(),
            Label = random.Next(3) == 0 ? new string('x', random.Next(1, 20)) : null,
        }).ToList();
        return new Graph(nodes, edges, subgraphs);

        string End() => subgraphCount > 0 && random.Next(8) == 0 ? $"g{random.Next(subgraphCount)}" : $"n{random.Next(nodeCount)}";
    }

    private readonly record struct Box(double Left, double Top, double Right, double Bottom)
    {
        public static Box Of(LayoutNode n) => new(n.X, n.Y, n.X + n.Width, n.Y + n.Height);
        public static Box Of(LayoutSubgraph s) => new(s.X, s.Y, s.X + s.Width, s.Y + s.Height);
        public bool Overlaps(Box o) => Left < o.Right - Tolerance && o.Left < Right - Tolerance && Top < o.Bottom - Tolerance && o.Top < Bottom - Tolerance;
        public bool Contains(Box o) => o.Left >= Left - Tolerance && o.Top >= Top - Tolerance && o.Right <= Right + Tolerance && o.Bottom <= Bottom + Tolerance;
        public bool ContainsInside(double x, double y) => x > Left + Tolerance && x < Right - Tolerance && y > Top + Tolerance && y < Bottom - Tolerance;
        public double BorderDistance(double x, double y) => Math.Max(Math.Max(Left - x, x - Right), Math.Max(Top - y, y - Bottom)) is var d and > 0
            ? d
            : Math.Min(Math.Min(x - Left, Right - x), Math.Min(y - Top, Bottom - y));
    }

    /// <summary>Points along the path that is really drawn, not along the layout's control points.</summary>
    private static List<(double X, double Y)> Sample(string path)
    {
        var result = new List<(double X, double Y)>();
        foreach (Match m in Regex.Matches(path, "([MLC])([^MLC]*)"))
        {
            double[] v = [.. Regex.Matches(m.Groups[2].Value, @"-?[\d.]+").Select(n => double.Parse(n.Value, CultureInfo.InvariantCulture))];
            if (m.Groups[1].Value == "M")
            {
                result.Add((v[0], v[1]));
                continue;
            }
            var (x0, y0) = result[^1];
            for (int i = 1; i <= 24; i++)
            {
                double t = i / 24.0, u = 1 - t;
                result.Add(m.Groups[1].Value == "L"
                    ? (x0 + (v[0] - x0) * t, y0 + (v[1] - y0) * t)
                    : (u * u * u * x0 + 3 * u * u * t * v[0] + 3 * u * t * t * v[2] + t * t * t * v[4],
                       u * u * u * y0 + 3 * u * u * t * v[1] + 3 * u * t * t * v[3] + t * t * t * v[5]));
            }
        }
        return result;
    }

    private static void AssertReadable(Graph g, LayoutDirection direction, string name)
    {
        var layout = Compute(g, direction);
        var groups = layout.Subgraphs.ToDictionary(s => s.Id);
        var canvas = new Box(0, 0, layout.Width, layout.Height);
        var boxes = layout.Nodes.Values.Select(n => (n.Id, Box: Box.Of(n), IsGroup: false))
            .Concat(layout.Subgraphs.Select(s => (s.Id, Box: Box.Of(s), IsGroup: true))).ToList();

        // Boxes: nested exactly as declared, never touching otherwise
        for (int i = 0; i < boxes.Count; i++)
        {
            var a = boxes[i];
            if (!(canvas.Contains(a.Box))) Assert.Fail($"{name}: {a.Id} leaves the canvas");
            for (int j = i + 1; j < boxes.Count; j++)
            {
                var b = boxes[j];
                string? problem = IsInside(a.Id, b.Id) ? (b.Box.Contains(a.Box) ? null : "sticks out of")
                    : IsInside(b.Id, a.Id) ? (a.Box.Contains(b.Box) ? null : "does not enclose")
                    : a.Box.Overlaps(b.Box) ? "overlaps" : null;
                if (problem is not null) Assert.Fail($"{name}: {a.Id} {problem} {b.Id}");
            }
        }

        // Edges: end on their boxes and cross nothing they are not related to
        Assert.Equal(g.Edges.Count, layout.Edges.Count);
        var labels = layout.Edges.Where(e => e.Label is not null).Select(e =>
        {
            var (w, h) = SvgBuilder.MeasureEdgeLabel(e.Label, 12);
            return (Edge: e, Box: new Box(e.LabelX - w / 2, e.LabelY - h / 2, e.LabelX + w / 2, e.LabelY + h / 2));
        }).ToList();
        foreach (bool rounded in new[] { true, false })
        {
            foreach (var e in layout.Edges)
            {
                string edge = $"{name}: {e.SourceId} -> {e.TargetId} (#{e.Index})";
                var path = Sample(LayeredGraphLayout.BuildEdgePath(e, rounded));
                if (!(path.Count >= 2)) Assert.Fail($"{edge} has no path");
                if (!(BoxOf(e.SourceId).BorderDistance(path[0].X, path[0].Y) < Tolerance)) Assert.Fail($"{edge} starts off its source");
                if (!(BoxOf(e.TargetId).BorderDistance(path[^1].X, path[^1].Y) < Tolerance)) Assert.Fail($"{edge} ends off its target");
                // A group holding one end has to be crossed; everything else is off limits
                var bounds = new Box(path.Min(p => p.X) - 1, path.Min(p => p.Y) - 1, path.Max(p => p.X) + 1, path.Max(p => p.Y) + 1);
                var obstacles = boxes
                    .Where(b => b.Box.Overlaps(bounds))
                    .Where(b => !b.IsGroup || !(IsInside(e.SourceId, b.Id) || IsInside(e.TargetId, b.Id)))
                    .Select(b => (Name: b.Id, b.Box))
                    .Concat(labels.Where(l => l.Edge != e && l.Box.Overlaps(bounds)).Select(l => (Name: $"the label of #{l.Edge.Index}", l.Box)))
                    .ToList();
                foreach (var (x, y) in path)
                {
                    if (!canvas.ContainsInside(x, y)) Assert.Fail($"{edge} leaves the canvas");
                    foreach (var o in obstacles)
                    {
                        if (o.Box.ContainsInside(x, y)) Assert.Fail($"{edge} runs through {o.Name}");
                    }
                }
            }
        }
        for (int i = 0; i < labels.Count; i++)
        {
            string label = $"{name}: label of #{labels[i].Edge.Index}";
            if (!(canvas.Contains(labels[i].Box))) Assert.Fail($"{label} leaves the canvas");
            foreach (var b in boxes)
            {
                if (!b.IsGroup && labels[i].Box.Overlaps(b.Box)) Assert.Fail($"{label} covers {b.Id}");
            }
            for (int j = i + 1; j < labels.Count; j++) if (labels[i].Box.Overlaps(labels[j].Box)) Assert.Fail($"{label} covers another label");
        }

        Box BoxOf(string id) => layout.Nodes.TryGetValue(id, out var n) ? Box.Of(n) : Box.Of(groups[id]);

        bool IsInside(string id, string group)
        {
            string? parent = layout.Nodes.TryGetValue(id, out var n) ? n.SubgraphId : groups[id].ParentId;
            for (; parent is not null; parent = groups[parent].ParentId)
            {
                if (parent == group) return true;
            }
            return false;
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RandomGraphs_AreReadableInEveryDirection(int direction)
    {
        for (int seed = 0; seed < 400; seed++)
        {
            AssertReadable(RandomGraph(seed), (LayoutDirection)direction, $"seed {seed}, {(LayoutDirection)direction}");
        }
    }

    [Fact]
    public void Flow_FollowsTheRequestedDirection()
    {
        foreach (var direction in Enum.GetValues<LayoutDirection>())
        {
            var g = new Graph(
                [.. "abc".Select(c => new LayoutNode { Id = c.ToString(), Width = 60, Height = 40, SubgraphId = c == 'b' ? "g" : null })],
                [new LayoutEdge { SourceId = "a", TargetId = "b" }, new LayoutEdge { SourceId = "b", TargetId = "c" }, new LayoutEdge { SourceId = "c", TargetId = "a" }],
                [new LayoutSubgraph { Id = "g", Title = "G" }]);
            var n = Compute(g, direction).Nodes;
            double[] main = [.. "abc".Select(c => direction is LayoutDirection.LR or LayoutDirection.RL ? n[c.ToString()].CenterX : n[c.ToString()].CenterY)];
            if (direction is LayoutDirection.BT or LayoutDirection.RL) Array.Reverse(main);
            Assert.True(main[0] < main[1] && main[1] < main[2], $"{direction}: {string.Join(", ", main)}");
        }
    }

    [Fact]
    public void CyclicAndVeryDeepGroups_AreLaidOut()
    {
        var node = new LayoutNode { Id = "n", Width = 40, Height = 30, SubgraphId = "a" };
        var cyclic = Compute(new Graph([node], [], [new() { Id = "a", Title = "", ParentId = "b" }, new() { Id = "b", Title = "", ParentId = "a" }]), LayoutDirection.TD);
        Assert.All(cyclic.Subgraphs, s => Assert.True(s.Width > 0));

        var deep = Enumerable.Range(0, 500).Select(i => new LayoutSubgraph { Id = $"g{i}", Title = "t", ParentId = i > 0 ? $"g{i - 1}" : null }).ToList();
        var result = Compute(new Graph([new LayoutNode { Id = "n", Width = 40, Height = 30, SubgraphId = "g499" }], [], deep), LayoutDirection.TD);
        Assert.True(double.IsFinite(result.Width) && result.Width > 0);
    }

    [Fact]
    public void LargestAllowedGraphs_LayOutQuickly()
    {
        var random = new Random(1);
        var shapes = new (string Name, Func<int, (int, int)> Edge)[]
        {
            ("random", _ => (random.Next(512), random.Next(512))),
            ("chain with long edges", i => i < 511 ? (i, i + 1) : (random.Next(512), random.Next(512))),
            ("two hubs", i => (i % 2, 2 + i / 2 % 510)),
            ("bipartite", _ => (random.Next(256), 256 + random.Next(256))),
        };
        foreach (var (name, edge) in shapes)
        {
            var g = new Graph(
                [.. Enumerable.Range(0, 512).Select(i => new LayoutNode { Id = $"{i}", Width = 80, Height = 40 })],
                [.. Enumerable.Range(0, 1024).Select(i => edge(i)).Select(e => new LayoutEdge { SourceId = $"{e.Item1}", TargetId = $"{e.Item2}", Label = "x" })],
                []);
            var watch = Stopwatch.StartNew();
            Compute(g, LayoutDirection.TD);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{name}: {watch.ElapsedMilliseconds} ms");
        }
    }

    [Theory]
    [InlineData("flowchart TD\nA --> Group\nsubgraph Group\nX --> Y\nend\nGroup --> B")]
    [InlineData("flowchart TD\nsubgraph g1[Group]\nX --> Y\nend\nA --> g1\ng1 --> B")]
    [InlineData("stateDiagram-v2\nA --> Group\nstate Group {\nX --> Y\n}\nGroup --> B")]
    public void EdgesToAGroup_EndOnItsBox(string source)
    {
        string svg = MermaidRenderer.RenderSvg(source);
        string[] texts = [.. Regex.Matches(svg, "<text [^>]*>([^<]*)</text>").Select(m => m.Groups[1].Value).Order()];
        Assert.Equal(["A", "B", "Group", "X", "Y"], texts);
        Assert.Equal(3, Regex.Matches(svg, "marker-end=").Count);
    }
}
