using System.Runtime.InteropServices;
using System.Text;

namespace StreamMark.Mermaid.Engine;

internal enum LayoutDirection
{
    TD,
    BT,
    LR,
    RL,
}

internal sealed class LayoutNode
{
    public required string Id { get; init; }
    public double Width { get; set; }
    public double Height { get; set; }
    public string? SubgraphId { get; set; }

    /// <summary>Outline used to end edges on the border instead of the bounding box.</summary>
    public FlowchartNodeShape Shape { get; init; } = FlowchartNodeShape.Rectangle;
    public double X { get; set; }
    public double Y { get; set; }
    public double CenterX => X + Width * 0.5;
    public double CenterY => Y + Height * 0.5;
}

internal sealed class LayoutEdge
{
    /// <summary>A node id, or a subgraph id when no node has that id.</summary>
    public required string SourceId { get; init; }
    public required string TargetId { get; init; }
    public string? Label { get; init; }

    /// <summary>Layers the edge has to span at least, as asked for by <c>----></c>.</summary>
    public int MinLength { get; init; } = 1;

    /// <summary>Position in the caller's edge list; <see cref="LayoutResult.Edges"/> may omit edges, so never pair them by position.</summary>
    public int Index { get; set; }

    /// <summary>Route from source to target. Runs along the flow and changes sides only between two consecutive points.</summary>
    public List<(double X, double Y)> Points { get; set; } = NoPoints;
    private static readonly List<(double X, double Y)> NoPoints = [];
    public bool Horizontal { get; set; }
    public bool IsLoop { get; set; }
    public double LabelX { get; set; }
    public double LabelY { get; set; }
}

internal sealed class LayoutSubgraph
{
    public required string Id { get; init; }
    public required string Title { get; set; }
    public string? ParentId { get; init; }

    /// <summary>Own flow direction. As in mermaid.js it only applies while no edge crosses the subgraph border.</summary>
    public LayoutDirection? Direction { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public int Depth { get; set; }
}

internal sealed record LayoutResult(
    double Width,
    double Height,
    Dictionary<string, LayoutNode> Nodes,
    List<LayoutEdge> Edges,
    List<LayoutSubgraph> Subgraphs);

/// <summary>
/// Zero-dependency layered graph layout supporting TD/TB/BT/LR/RL and nested subgraphs. Each container is laid out on its own
/// (<see cref="LayoutLevel"/>) and then takes part in its parent as a single box, so a subgraph holds exactly its members and
/// never overlaps a sibling. Edges crossing a border are routed through a port on it, one leg per container.
/// </summary>
internal static class LayeredGraphLayout
{
    /// <summary>Deeper subgraphs are laid out as children of the last allowed level, which bounds the recursion.</summary>
    private const int MaxNesting = 32;
    private const double ClusterPadding = 18;
    private const double TitledClusterPadding = 34;
    private const double LoopReach = 28;
    private const double LoopStep = 10;

    private sealed class Container
    {
        public LayoutSubgraph? Subgraph;
        public int Parent = -1;
        public int Depth;
        public readonly List<int> Items = [];
        /// <summary>Edges whose ends meet in this container.</summary>
        public readonly List<int> Edges = [];
        public readonly List<Leg> Legs = [];
        public double Width, Height, X, Y;
    }

    /// <summary>The attachment of a border-crossing edge on a container border.</summary>
    private sealed class Port(int edge, int endpoint, bool atStart, bool atSource)
    {
        public readonly int Edge = edge;
        public readonly int Endpoint = endpoint;
        public readonly bool AtStart = atStart;
        /// <summary>Whether the container holds the edge's source (the edge leaves through this port).</summary>
        public readonly bool AtSource = atSource;
        /// <summary>Cross-axis offset from the container center.</summary>
        public double Offset;
    }

    private enum LegKind : byte
    {
        Middle,
        Source,
        Target,
    }

    /// <summary>The part of an edge inside one container, in container coordinates and drawing order.</summary>
    private readonly record struct Leg(int Edge, LegKind Kind, List<(double X, double Y)> Points);

    private sealed class Context
    {
        public required LayoutNode[] Nodes;
        public required Container[] Containers;
        public required List<LayoutEdge> Edges;
        public required (int Source, int Target)[] Ends;
        public required double NodeSpacing;
        public required double LayerSpacing;
        public required double LabelFontSize;
        public required double Padding;
        public required double TopOffset;

        // Items are nodes followed by subgraphs; container 0 is the canvas, subgraph j is container j + 1
        public int ItemOf(int container) => Nodes.Length + container - 1;
        public bool IsNode(int item) => item < Nodes.Length;
        public int ContainerOfSubgraphItem(int item) => item - Nodes.Length + 1;
        public required int[] ParentOf;
        public required int[] LocalOf;
    }

    public static LayoutResult Compute(
        IReadOnlyList<LayoutNode> nodes,
        IReadOnlyList<LayoutEdge> edges,
        IReadOnlyList<LayoutSubgraph>? subgraphs,
        LayoutDirection direction,
        MermaidResourceLimits limits,
        double nodeSpacing = 36,
        double layerSpacing = 56,
        double padding = 24,
        double topOffset = 0,
        double labelFontSize = 12)
    {
        var nodeArray = nodes.Take(limits.MaxNodes).ToArray();
        var nodeMap = new Dictionary<string, LayoutNode>(nodeArray.Length, StringComparer.Ordinal);
        var itemOf = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < nodeArray.Length; i++)
        {
            nodeMap[nodeArray[i].Id] = nodeArray[i];
            itemOf[nodeArray[i].Id] = i;
        }

        // A subgraph / namespace may be reopened under the same id: the first declaration owns the box.
        var subgraphList = new List<LayoutSubgraph>();
        var containerOf = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var sg in subgraphs ?? [])
        {
            if (subgraphList.Count >= limits.MaxNodes) break;
            if (!containerOf.TryAdd(sg.Id, subgraphList.Count + 1)) continue;
            itemOf.TryAdd(sg.Id, nodeArray.Length + subgraphList.Count);
            subgraphList.Add(sg);
        }

        var validEdges = new List<LayoutEdge>(Math.Min(edges.Count, limits.MaxEdges));
        var ends = new List<(int, int)>();
        for (int i = 0; i < edges.Count && validEdges.Count < limits.MaxEdges; i++)
        {
            var e = edges[i];
            e.Index = i;
            if (!itemOf.TryGetValue(e.SourceId, out int s) || !itemOf.TryGetValue(e.TargetId, out int t)) continue;
            validEdges.Add(e);
            ends.Add((s, t));
        }

        if (nodeArray.Length == 0 && subgraphList.Count == 0)
        {
            return new LayoutResult(padding * 2 + 120, padding * 2 + 60 + topOffset, nodeMap, validEdges, subgraphList);
        }

        var containers = BuildContainers(subgraphList, containerOf);
        var context = new Context
        {
            Nodes = nodeArray,
            Containers = containers,
            Edges = validEdges,
            Ends = ends.ToArray(),
            NodeSpacing = nodeSpacing,
            LayerSpacing = layerSpacing,
            LabelFontSize = labelFontSize,
            Padding = padding,
            TopOffset = topOffset,
            ParentOf = new int[nodeArray.Length + subgraphList.Count],
            LocalOf = new int[nodeArray.Length + subgraphList.Count],
        };
        for (int i = 0; i < nodeArray.Length; i++)
        {
            int c = nodeArray[i].SubgraphId is { } id && containerOf.TryGetValue(id, out int found) ? found : 0;
            context.ParentOf[i] = c;
            containers[c].Items.Add(i);
        }
        for (int c = 1; c < containers.Length; c++)
        {
            context.ParentOf[context.ItemOf(c)] = containers[c].Parent;
            containers[containers[c].Parent].Items.Add(context.ItemOf(c));
        }
        for (int i = 0; i < validEdges.Count; i++)
        {
            containers[MeetingContainer(context, ends[i].Item1, ends[i].Item2)].Edges.Add(i);
        }

        LayoutContainer(context, 0, direction, []);
        PlaceOnCanvas(context);
        return new LayoutResult(containers[0].Width, containers[0].Height, nodeMap, validEdges, [.. subgraphList.OrderBy(s => s.Depth)]);
    }

    // ---------------------------------------------------------------- containment

    private static Container[] BuildContainers(List<LayoutSubgraph> subgraphs, Dictionary<string, int> containerOf)
    {
        var containers = new Container[subgraphs.Count + 1];
        for (int c = 0; c < containers.Length; c++) containers[c] = new Container { Subgraph = c == 0 ? null : subgraphs[c - 1] };
        for (int c = 1; c < containers.Length; c++)
        {
            containers[c].Parent = subgraphs[c - 1].ParentId is { } id && containerOf.TryGetValue(id, out int p) ? p : 0;
        }
        for (int c = 1; c < containers.Length; c++)
        {
            // Declarations such as "group a in b" / "group b in a" can form a loop: cut it at the first member
            int steps = 0;
            for (int p = containers[c].Parent; p > 0; p = containers[p].Parent)
            {
                if (p != c && ++steps <= containers.Length) continue;
                containers[c].Parent = 0;
                break;
            }
        }
        for (int c = 1; c < containers.Length; c++) SetDepth(c);
        for (int c = 1; c < containers.Length; c++)
        {
            while (containers[containers[c].Parent].Depth >= MaxNesting) containers[c].Parent = containers[containers[c].Parent].Parent;
        }
        for (int c = 1; c < containers.Length; c++) SetDepth(c);
        return containers;

        void SetDepth(int c)
        {
            int depth = 1;
            for (int p = containers[c].Parent; p > 0; p = containers[p].Parent) depth++;
            containers[c].Depth = depth;
            containers[c].Subgraph!.Depth = depth - 1;
        }
    }

    /// <summary>The innermost container both ends live in. An edge between a subgraph and its own content meets inside that subgraph.</summary>
    private static int MeetingContainer(Context context, int source, int target)
    {
        if (source == target) return context.ParentOf[source];
        int a = Innermost(source), b = Innermost(target);
        while (a != b)
        {
            if (context.Containers[a].Depth >= context.Containers[b].Depth) a = context.Containers[a].Parent;
            else b = context.Containers[b].Parent;
        }
        return a;

        int Innermost(int item) => context.IsNode(item) ? context.ParentOf[item] : context.ContainerOfSubgraphItem(item);
    }

    /// <summary>The direct child of <paramref name="container"/> holding <paramref name="item"/>, or -1 for the container itself.</summary>
    private static int ChildHolding(Context context, int container, int item)
    {
        if (!context.IsNode(item) && context.ContainerOfSubgraphItem(item) == container) return -1;
        while (context.ParentOf[item] != container) item = context.ItemOf(context.ParentOf[item]);
        return item;
    }

    // ---------------------------------------------------------------- one container

    private static void LayoutContainer(Context context, int index, LayoutDirection inherited, List<Port> ports)
    {
        var container = context.Containers[index];
        var direction = ports.Count == 0 && container.Subgraph?.Direction is { } own ? own : inherited;
        bool horizontal = direction is LayoutDirection.LR or LayoutDirection.RL;
        bool reversed = direction is LayoutDirection.BT or LayoutDirection.RL;

        var level = new LayoutLevel(context.NodeSpacing, context.LayerSpacing);
        foreach (int item in container.Items)
        {
            context.LocalOf[item] = level.Vertices.Count;
            level.Vertices.Add(new LayoutLevel.Vertex());
        }

        // Legs of edges coming through the border, then the edges that meet here
        var portVertex = new List<int>();
        List<(LayoutLevel.Edge Route, int Edge, LegKind Kind)> legs = [with(capacity: ports.Count + container.Edges.Count)];
        foreach (var port in ports)
        {
            int child = ChildHolding(context, index, port.Endpoint);
            AddLeg(port.Edge, port.AtSource ? LegKind.Source : LegKind.Target, child, AddPort(port.AtStart), leaving: port.AtSource);
        }
        var loops = new List<int>();
        foreach (int e in container.Edges)
        {
            var (source, target) = context.Ends[e];
            if (source == target)
            {
                loops.Add(e);
                continue;
            }
            int from = ChildHolding(context, index, source);
            int to = ChildHolding(context, index, target);
            if (from < 0) AddLeg(e, LegKind.Middle, to, AddPort(true), leaving: false);
            else if (to < 0) AddLeg(e, LegKind.Middle, from, AddPort(false), leaving: true);
            else AddEdge(e, LegKind.Middle, context.LocalOf[from], context.LocalOf[to], true);
        }
        container.Legs.EnsureCapacity(legs.Count + loops.Count);
        level.Rank();

        // Now that the flow is known, nested containers learn on which side their crossing edges arrive
        var childPorts = new Dictionary<int, List<Port>>();
        var fromPorts = new Port?[legs.Count];
        var toPorts = new Port?[legs.Count];
        for (int i = 0; i < legs.Count; i++)
        {
            var (route, e, kind) = legs[i];
            var (source, target) = context.Ends[e];
            fromPorts[i] = Attach(route.From, route.Forward ? source : target, atStart: false, atSource: route.Forward);
            toPorts[i] = Attach(route.To, route.Forward ? target : source, atStart: true, atSource: !route.Forward);

            Port? Attach(int vertex, int endpoint, bool atStart, bool atSource)
            {
                if (vertex >= container.Items.Count) return null;
                int item = container.Items[vertex];
                if (item == endpoint) return null;
                var port = new Port(e, endpoint, atStart, atSource);
                if (!childPorts.TryGetValue(item, out var list)) childPorts[item] = list = [];
                list.Add(port);
                return port;
            }
        }

        for (int v = 0; v < container.Items.Count; v++)
        {
            int item = container.Items[v];
            double width, height;
            if (context.IsNode(item))
            {
                (width, height) = (context.Nodes[item].Width, context.Nodes[item].Height);
            }
            else
            {
                int child = context.ContainerOfSubgraphItem(item);
                LayoutContainer(context, child, direction, childPorts.GetValueOrDefault(item) ?? []);
                (width, height) = (context.Containers[child].Width, context.Containers[child].Height);
            }
            ref var vertex = ref level.Vertices[v];
            vertex.Before = vertex.After = (horizontal ? height : width) * 0.5;
            vertex.MainSize = horizontal ? width : height;
        }
        for (int i = 0; i < legs.Count; i++)
        {
            var route = legs[i].Route;
            if (fromPorts[i] is { } from) (route.FromOffset, route.FromFixed) = (from.Offset, true);
            if (toPorts[i] is { } to) (route.ToOffset, route.ToFixed) = (to.Offset, true);
            if (legs[i].Kind == LegKind.Middle && !string.IsNullOrWhiteSpace(context.Edges[legs[i].Edge].Label))
            {
                var (w, h) = SvgBuilder.MeasureEdgeLabel(context.Edges[legs[i].Edge].Label, context.LabelFontSize);
                (route.LabelCross, route.LabelMain) = horizontal ? (h, w) : (w, h);
            }
        }
        ReserveLoops();
        level.Arrange();

        // Container box: content plus padding, widened for the title
        bool titled = container.Subgraph is { } sg && !string.IsNullOrWhiteSpace(sg.Title);
        double side = index == 0 ? context.Padding : ClusterPadding;
        double top = index == 0 ? context.Padding + context.TopOffset : titled ? TitledClusterPadding : ClusterPadding;
        double contentCross = level.CrossMax - level.CrossMin;
        double contentWidth = horizontal ? level.MainLength : contentCross;
        double contentHeight = horizontal ? contentCross : level.MainLength;
        double minWidth = index == 0 ? 0 : Math.Max(76, titled ? SvgBuilder.MeasureText(container.Subgraph!.Title, 13) + 32 : 0);
        container.Width = Math.Max(minWidth, contentWidth + side * 2);
        container.Height = contentHeight + top + side;
        double left = (container.Width - contentWidth) * 0.5;
        double mainTotal = horizontal ? container.Width : container.Height;

        double CrossOnScreen(double cross) => cross - level.CrossMin + (horizontal ? top : left);
        (double X, double Y) Map(double cross, double main)
        {
            double start = horizontal ? left : top;
            double m = reversed ? start + level.MainLength - main : start + main;
            return horizontal ? (m, CrossOnScreen(cross)) : (CrossOnScreen(cross), m);
        }
        (double X, double Y) MapBorder(double cross, bool atStart)
        {
            double m = atStart != reversed ? 0 : mainTotal;
            return horizontal ? (m, CrossOnScreen(cross)) : (CrossOnScreen(cross), m);
        }

        for (int v = 0; v < container.Items.Count; v++)
        {
            ref var vertex = ref level.Vertices[v];
            double middle = (level.LayerStart[vertex.Layer] + level.LayerEnd[vertex.Layer]) * 0.5;
            var (x, y) = Map(vertex.Cross, middle);
            int item = container.Items[v];
            if (context.IsNode(item))
            {
                var node = context.Nodes[item];
                (node.X, node.Y) = (x - node.Width * 0.5, y - node.Height * 0.5);
            }
            else
            {
                var child = context.Containers[context.ContainerOfSubgraphItem(item)];
                (child.X, child.Y) = (x - child.Width * 0.5, y - child.Height * 0.5);
            }
        }
        double half = (horizontal ? container.Height : container.Width) * 0.5;
        for (int i = 0; i < ports.Count; i++) ports[i].Offset = CrossOnScreen(level.Vertices[portVertex[i]].Cross) - half;

        var bendMainBySeg = ComputeGapBendTracks();
        for (int i = 0; i < legs.Count; i++)
        {
            var (route, e, kind) = legs[i];
            var points = TraceRoute(i, route, bendMainBySeg);
            if (!route.Forward) points.Reverse();
            container.Legs.Add(new Leg(e, kind, points));
            var edge = context.Edges[e];
            if (kind != LegKind.Middle) continue;
            edge.Horizontal = horizontal;
            if (route.LabelVertex >= 0)
            {
                var label = level.Vertices[route.LabelVertex];
                (edge.LabelX, edge.LabelY) = Map(label.Cross, (level.LayerStart[label.Layer] + level.LayerEnd[label.Layer]) * 0.5);
            }
            else
            {
                (edge.LabelX, edge.LabelY) = ((points[0].X + points[^1].X) * 0.5, (points[0].Y + points[^1].Y) * 0.5);
            }
        }
        TraceLoops();
        return;

        Dictionary<(int LegIndex, int SegIndex), double> ComputeGapBendTracks()
        {
            var byGap = new Dictionary<int, List<(int Leg, int Seg, double FromCross, double ToCross)>>();
            for (int legIndex = 0; legIndex < legs.Count; legIndex++)
            {
                var route = legs[legIndex].Route;
                int segCount = route.Via.Length + 1;
                int prev = route.From;
                double prevCross = level.Vertices[prev].Kind == LayoutLevel.VertexKind.StartPort
                    ? level.Vertices[prev].Cross
                    : level.Vertices[prev].Cross + route.FromOffset;
                for (int seg = 0; seg < segCount; seg++)
                {
                    int next = seg == route.Via.Length ? route.To : route.Via[seg];
                    double nextCross = seg == route.Via.Length && level.Vertices[next].Kind != LayoutLevel.VertexKind.EndPort
                        ? level.Vertices[next].Cross + route.ToOffset
                        : level.Vertices[next].Cross;
                    int prevLayer = level.Vertices[prev].Layer;
                    int nextLayer = level.Vertices[next].Layer;
                    if (nextLayer == prevLayer + 1 && Math.Abs(prevCross - nextCross) >= 0.5)
                    {
                        double gapLen = level.LayerStart[nextLayer] - level.LayerEnd[prevLayer];
                        if (gapLen >= 12.0)
                        {
                            if (!byGap.TryGetValue(prevLayer, out var list)) byGap[prevLayer] = list = [];
                            list.Add((legIndex, seg, prevCross, nextCross));
                        }
                    }
                    prev = next;
                    prevCross = nextCross;
                }
            }

            var result = new Dictionary<(int, int), double>();
            foreach (var (gapLayer, segs) in byGap)
            {
                double gapStart = level.LayerEnd[gapLayer];
                double gapEnd = level.LayerStart[gapLayer + 1];
                double gapLen = gapEnd - gapStart;
                double middle = (gapStart + gapEnd) * 0.5;
                if (segs.Count == 1)
                {
                    result[(segs[0].Leg, segs[0].Seg)] = middle;
                    continue;
                }

                // Order nested turns so concentric elbows into a shared target never cross each other
                segs.Sort(static (a, b) =>
                {
                    bool aRight = a.ToCross > a.FromCross;
                    bool bRight = b.ToCross > b.FromCross;
                    if (aRight != bRight) return aRight ? -1 : 1;
                    int c = aRight ? b.FromCross.CompareTo(a.FromCross) : a.FromCross.CompareTo(b.FromCross);
                    return c != 0 ? c : (aRight ? b.ToCross.CompareTo(a.ToCross) : a.ToCross.CompareTo(b.ToCross));
                });

                List<List<(double Min, double Max)>> tracks = [];
                var assigned = new int[segs.Count];
                for (int s = 0; s < segs.Count; s++)
                {
                    double lo = Math.Min(segs[s].FromCross, segs[s].ToCross) - 6.0;
                    double hi = Math.Max(segs[s].FromCross, segs[s].ToCross) + 6.0;
                    int track = 0;
                    for (; track < tracks.Count; track++)
                    {
                        bool overlaps = false;
                        foreach (var (tLo, tHi) in tracks[track])
                        {
                            if (lo < tHi && tLo < hi)
                            {
                                overlaps = true;
                                break;
                            }
                        }
                        if (!overlaps) break;
                    }
                    if (track == tracks.Count) tracks.Add([]);
                    tracks[track].Add((lo, hi));
                    assigned[s] = track;
                }

                int trackCount = tracks.Count;
                double margin = Math.Min(8.0, gapLen * 0.28);
                double usable = Math.Max(0, gapLen - margin * 2);
                double step = trackCount > 1 ? Math.Min(8.0, usable / (trackCount - 1)) : 0;
                double firstTrack = middle - (trackCount - 1) * step * 0.5;
                for (int s = 0; s < segs.Count; s++)
                {
                    result[(segs[s].Leg, segs[s].Seg)] = firstTrack + assigned[s] * step;
                }
            }
            return result;
        }

        int AddPort(bool atStart)
        {
            int vertex = level.Vertices.Add(new LayoutLevel.Vertex { Kind = atStart ? LayoutLevel.VertexKind.StartPort : LayoutLevel.VertexKind.EndPort });
            portVertex.Add(vertex);
            return vertex;
        }

        void AddLeg(int e, LegKind kind, int child, int port, bool leaving)
        {
            bool atStart = level.Vertices[port].Kind == LayoutLevel.VertexKind.StartPort;
            int inner = context.LocalOf[child];
            // The flow always runs from a start port and into an end port; the arrow may point the other way
            if (atStart) AddEdge(e, kind, port, inner, !leaving);
            else AddEdge(e, kind, inner, port, leaving);
        }

        void AddEdge(int e, LegKind kind, int from, int to, bool forward)
        {
            var route = new LayoutLevel.Edge { From = from, To = to, Forward = forward, MinLength = kind == LegKind.Middle ? Math.Clamp(context.Edges[e].MinLength, 1, 10) : 1 };
            level.Edges.Add(route);
            legs.Add((route, e, kind));
        }

        List<(double X, double Y)> TraceRoute(int legIndex, LayoutLevel.Edge route, Dictionary<(int, int), double> bendTracks)
        {
            // Most bends of a long edge lie on one straight line, which needs two points only
            List<(double X, double Y)> points = [with(capacity: Math.Min(4 + route.Via.Length * 2, 12))];
            ref readonly var from = ref level.Vertices[route.From];
            ref readonly var to = ref level.Vertices[route.To];
            double prevCross;
            if (from.Kind == LayoutLevel.VertexKind.StartPort)
            {
                prevCross = from.Cross;
                AddPoint(points, MapBorder(prevCross, true));
            }
            else
            {
                prevCross = from.Cross + route.FromOffset;
                double middle = (level.LayerStart[from.Layer] + level.LayerEnd[from.Layer]) * 0.5;
                AddPoint(points, Map(prevCross, middle + from.MainSize * 0.5 - Inset(route.From, false, route.FromOffset)));
                AddPoint(points, Map(prevCross, level.LayerEnd[from.Layer]));
            }
            for (int seg = 0; seg < route.Via.Length; seg++)
            {
                ref readonly var v = ref level.Vertices[route.Via[seg]];
                if (bendTracks.TryGetValue((legIndex, seg), out double bendMain))
                {
                    AddPoint(points, Map(prevCross, bendMain));
                    AddPoint(points, Map(v.Cross, bendMain));
                }
                AddPoint(points, Map(v.Cross, level.LayerStart[v.Layer]));
                AddPoint(points, Map(v.Cross, level.LayerEnd[v.Layer]));
                prevCross = v.Cross;
            }
            if (to.Kind == LayoutLevel.VertexKind.EndPort)
            {
                if (bendTracks.TryGetValue((legIndex, route.Via.Length), out double bendMain))
                {
                    AddPoint(points, Map(prevCross, bendMain));
                    AddPoint(points, Map(to.Cross, bendMain));
                }
                AddPoint(points, MapBorder(to.Cross, false));
            }
            else
            {
                double cross = to.Cross + route.ToOffset;
                if (bendTracks.TryGetValue((legIndex, route.Via.Length), out double bendMain))
                {
                    AddPoint(points, Map(prevCross, bendMain));
                    AddPoint(points, Map(cross, bendMain));
                }
                double middle = (level.LayerStart[to.Layer] + level.LayerEnd[to.Layer]) * 0.5;
                AddPoint(points, Map(cross, level.LayerStart[to.Layer]));
                AddPoint(points, Map(cross, middle - to.MainSize * 0.5 + Inset(route.To, true, route.ToOffset)));
            }
            return points;
        }

        void AddPoint(List<(double X, double Y)> points, (double X, double Y) p)
        {
            if (points.Count > 0 && points[^1] is var last)
            {
                if (Math.Abs(last.X - p.X) < 0.05 && Math.Abs(last.Y - p.Y) < 0.05) return;
                if (points.Count > 1 && points[^2] is var before && IsCollinearAxis(before, last, p))
                {
                    points[^1] = p;
                    return;
                }
            }
            points.Add(p);
        }

        static bool IsCollinearAxis((double X, double Y) a, (double X, double Y) b, (double X, double Y) c) =>
            (Math.Abs(a.X - b.X) < 0.05 && Math.Abs(b.X - c.X) < 0.05)
            || (Math.Abs(a.Y - b.Y) < 0.05 && Math.Abs(b.Y - c.Y) < 0.05);

        double Inset(int vertex, bool atStart, double offset)
        {
            int item = container.Items[vertex];
            if (!context.IsNode(item)) return 0;
            var node = context.Nodes[item];
            var nodeSide = horizontal
                ? atStart != reversed ? NodeSide.Left : NodeSide.Right
                : atStart != reversed ? NodeSide.Top : NodeSide.Bottom;
            return SvgBuilder.BorderInset(node.Shape, node.Width, node.Height, nodeSide, offset);
        }

        // Self loops hang off the far cross side (right, or bottom in horizontal flows). Several loops of one node are nested,
        // with their labels side by side beyond the outermost, so no loop runs through the label of another.
        void ReserveLoops()
        {
            foreach (var group in loops.GroupBy(e => context.Ends[e].Source))
            {
                ref var vertex = ref level.Vertices[context.LocalOf[group.Key]];
                double reach = LoopReach + (group.Count() - 1) * LoopStep;
                foreach (int e in group)
                {
                    var (w, h) = LoopLabel(e);
                    reach += (horizontal ? h : w) + 4;
                    vertex.MainReserve = Math.Max(vertex.MainReserve, horizontal ? w : h);
                }
                vertex.MainReserve = Math.Max(vertex.MainReserve, 44);
                vertex.After = vertex.Before + reach;
            }
        }

        (double Width, double Height) LoopLabel(int e) => string.IsNullOrWhiteSpace(context.Edges[e].Label)
            ? (0, 0)
            : SvgBuilder.MeasureEdgeLabel(context.Edges[e].Label, context.LabelFontSize);

        void TraceLoops()
        {
            foreach (var group in loops.GroupBy(e => context.Ends[e].Source))
            {
                ref var vertex = ref level.Vertices[context.LocalOf[group.Key]];
                double main = (level.LayerStart[vertex.Layer] + level.LayerEnd[vertex.Layer]) * 0.5;
                double border = vertex.Cross + vertex.Before;
                double labelStart = border + LoopReach + (group.Count() - 1) * LoopStep;
                double room = vertex.MainSize * 0.4;
                int index = 0;
                foreach (int e in group)
                {
                    double spread = Math.Min(10, room * 0.6) + (group.Count() > 1 ? index * Math.Max(0, Math.Min(4, (room - 10) / group.Count())) : 0);
                    double far = border + LoopReach + index++ * LoopStep;
                    container.Legs.Add(new Leg(e, LegKind.Middle,
                    [
                        Map(border, main - spread),
                        Map(far, main - spread - 8),
                        Map(far, main + spread + 8),
                        Map(border, main + spread),
                    ]));
                    var edge = context.Edges[e];
                    var (w, h) = LoopLabel(e);
                    double size = horizontal ? h : w;
                    edge.IsLoop = true;
                    edge.Horizontal = horizontal;
                    (edge.LabelX, edge.LabelY) = Map(labelStart + size * 0.5, main);
                    labelStart += size + 4;
                }
            }
        }
    }

    // ---------------------------------------------------------------- canvas

    private static void PlaceOnCanvas(Context context)
    {
        var order = Enumerable.Range(0, context.Containers.Length).OrderBy(c => context.Containers[c].Depth).ToArray();
        foreach (int c in order)
        {
            var container = context.Containers[c];
            if (c > 0)
            {
                var parent = context.Containers[container.Parent];
                (container.X, container.Y) = (container.X + parent.X, container.Y + parent.Y);
                var sg = container.Subgraph!;
                (sg.X, sg.Y, sg.Width, sg.Height) = (container.X, container.Y, container.Width, container.Height);
            }
            foreach (int item in container.Items)
            {
                if (!context.IsNode(item)) continue;
                context.Nodes[item].X += container.X;
                context.Nodes[item].Y += container.Y;
            }
            foreach (var leg in container.Legs)
            {
                for (int i = 0; i < leg.Points.Count; i++) leg.Points[i] = (leg.Points[i].X + container.X, leg.Points[i].Y + container.Y);
                if (leg.Kind == LegKind.Middle)
                {
                    context.Edges[leg.Edge].LabelX += container.X;
                    context.Edges[leg.Edge].LabelY += container.Y;
                }
            }
        }

        // Join the legs in drawing order: out of the source's containers, across the middle, into the target's containers
        for (int i = order.Length - 1; i >= 0; i--) Append(order[i], LegKind.Source);
        for (int i = 0; i < order.Length; i++) Append(order[i], LegKind.Middle);
        for (int i = 0; i < order.Length; i++) Append(order[i], LegKind.Target);

        void Append(int c, LegKind kind)
        {
            foreach (var leg in context.Containers[c].Legs)
            {
                if (leg.Kind != kind) continue;
                var edge = context.Edges[leg.Edge];
                if (edge.Points.Count == 0)
                {
                    edge.Points = leg.Points;
                    continue;
                }
                var points = edge.Points;
                foreach (var p in leg.Points)
                {
                    if (points.Count > 0 && Math.Abs(points[^1].X - p.X) < 0.05 && Math.Abs(points[^1].Y - p.Y) < 0.05) continue;
                    points.Add(p);
                }
            }
        }
    }

    public static string BuildEdgePath(LayoutEdge edge, bool rounded)
    {
        var sb = new StringBuilder(64);
        AppendEdgePath(sb, edge, rounded);
        return sb.ToString();
    }

    private const double MaxCornerRadius = 6.0;
    private const double ArcKappa = 0.55228475;

    public static void AppendEdgePath(StringBuilder sb, LayoutEdge edge, bool rounded)
    {
        var points = CollectionsMarshal.AsSpan(edge.Points);
        if (points.Length < 2) return;
        sb.Append($"M {SvgBuilder.F(points[0].X)} {SvgBuilder.F(points[0].Y)}");

        if (edge.IsLoop && points.Length == 4)
        {
            if (rounded)
            {
                Curve(points[1], points[2], points[3]);
                return;
            }
            foreach (var p in points[1..]) Line(p);
            return;
        }

        // Expand any remaining diagonal gap transitions into orthogonal segments and merge collinear runs
        List<(double X, double Y)> poly = [with(capacity: points.Length + 4)];
        AppendPolyPoint(poly, points[0]);
        for (int i = 1; i < points.Length; i++)
        {
            var a = poly[^1];
            var b = points[i];
            if (Math.Abs(a.X - b.X) < 0.5 || Math.Abs(a.Y - b.Y) < 0.5)
            {
                AppendPolyPoint(poly, b);
                continue;
            }
            double middle = edge.Horizontal ? (a.X + b.X) * 0.5 : (a.Y + b.Y) * 0.5;
            AppendPolyPoint(poly, edge.Horizontal ? (middle, a.Y) : (a.X, middle));
            AppendPolyPoint(poly, edge.Horizontal ? (middle, b.Y) : (b.X, middle));
            AppendPolyPoint(poly, b);
        }

        if (poly.Count < 2) return;
        if (!rounded || poly.Count == 2)
        {
            for (int i = 1; i < poly.Count; i++) Line(poly[i]);
            return;
        }

        // Round real corners with small-radius circular-arc cubic fillets (clamped to half the shorter adjacent segment)
        var current = poly[0];
        for (int i = 1; i + 1 < poly.Count; i++)
        {
            var prev = poly[i - 1];
            var corner = poly[i];
            var next = poly[i + 1];
            double dx1 = corner.X - prev.X, dy1 = corner.Y - prev.Y;
            double dx2 = next.X - corner.X, dy2 = next.Y - corner.Y;
            double len1 = Math.Sqrt(dx1 * dx1 + dy1 * dy1);
            double len2 = Math.Sqrt(dx2 * dx2 + dy2 * dy2);
            if (len1 < 0.5 || len2 < 0.5)
            {
                Line(corner);
                current = corner;
                continue;
            }

            double ux1 = dx1 / len1, uy1 = dy1 / len1;
            double ux2 = dx2 / len2, uy2 = dy2 / len2;
            double dot = ux1 * ux2 + uy1 * uy2;
            double r = Math.Min(MaxCornerRadius, Math.Min(len1, len2) * 0.5);
            if (dot > 0.98 || dot < -0.98 || r < 0.5)
            {
                Line(corner);
                current = corner;
                continue;
            }

            var pIn = (X: corner.X - ux1 * r, Y: corner.Y - uy1 * r);
            var pOut = (X: corner.X + ux2 * r, Y: corner.Y + uy2 * r);
            if (Dist(pIn, current) > 0.05) Line(pIn);
            var c1 = (pIn.X + (corner.X - pIn.X) * ArcKappa, pIn.Y + (corner.Y - pIn.Y) * ArcKappa);
            var c2 = (pOut.X + (corner.X - pOut.X) * ArcKappa, pOut.Y + (corner.Y - pOut.Y) * ArcKappa);
            Curve(c1, c2, pOut);
            current = pOut;
        }

        var last = poly[^1];
        if (Dist(last, current) > 0.05) Line(last);

        static double Dist((double X, double Y) a, (double X, double Y) b) =>
            Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        void Line((double X, double Y) p) => sb.Append($" L {SvgBuilder.F(p.X)} {SvgBuilder.F(p.Y)}");
        void Curve((double X, double Y) c1, (double X, double Y) c2, (double X, double Y) p) =>
            sb.Append($" C {SvgBuilder.F(c1.X)} {SvgBuilder.F(c1.Y)}, {SvgBuilder.F(c2.X)} {SvgBuilder.F(c2.Y)}, {SvgBuilder.F(p.X)} {SvgBuilder.F(p.Y)}");

        static void AppendPolyPoint(List<(double X, double Y)> list, (double X, double Y) p)
        {
            if (list.Count > 0)
            {
                var prev = list[^1];
                if (Math.Abs(prev.X - p.X) < 0.05 && Math.Abs(prev.Y - p.Y) < 0.05) return;
                if (list.Count > 1)
                {
                    var before = list[^2];
                    bool sameX = Math.Abs(before.X - prev.X) < 0.1 && Math.Abs(prev.X - p.X) < 0.1;
                    bool sameY = Math.Abs(before.Y - prev.Y) < 0.1 && Math.Abs(prev.Y - p.Y) < 0.1;
                    if (sameX || sameY)
                    {
                        list[^1] = p;
                        return;
                    }
                }
            }
            list.Add(p);
        }
    }
}
