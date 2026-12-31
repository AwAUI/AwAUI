namespace StreamMark.Mermaid.Engine;

/// <summary>
/// Layered (Sugiyama) layout of one container's direct children: cycle breaking, ranking, virtual vertices for long edges
/// and labels, crossing reduction and coordinate assignment. Works in abstract axes: <c>main</c> runs along the flow,
/// <c>cross</c> across it. The caller maps the result to the screen, so every direction shares this code.
/// </summary>
/// <remarks>
/// Every edge owns a vertex in each layer it passes, and vertices of one layer never overlap. Edges run parallel to the main
/// axis inside a layer and only bend in the empty gaps between layers, so an edge cannot cross a box or another edge's label.
/// </remarks>
internal sealed class LayoutLevel(double nodeSpacing, double layerSpacing)
{
    /// <summary>Bounds the virtual vertices of dense graphs with very long edges; edges past the budget are drawn directly.</summary>
    private const int MaxVirtualVertices = 16_384;
    private const int OrderingSweeps = 12;
    private const int MaxVerticesForTranspose = 3_000;
    private const int CoordinateSweeps = 12;

    internal enum VertexKind : byte
    {
        Item,
        StartPort,
        EndPort,
        Bend,
        Label,
    }

    internal struct Vertex
    {
        public VertexKind Kind;
        /// <summary>Cross extent before / after the center. They differ when self loops reserve room on one side.</summary>
        public double Before;
        public double After;
        public double MainSize;
        /// <summary>Room to keep free along the flow when more than <see cref="MainSize"/> is drawn (labels of self loops).</summary>
        public double MainReserve;
        public int Layer;
        public double Cross;
    }

    /// <summary>Growable array handing out references, so thousands of vertices need neither an object each nor copies.</summary>
    internal sealed class VertexList
    {
        private Vertex[] _items = new Vertex[8];

        public int Count { get; private set; }
        public ref Vertex this[int index] => ref _items[index];
        public Span<Vertex> Span => _items.AsSpan(0, Count);

        public int Add(in Vertex vertex)
        {
            if (Count == _items.Length) Array.Resize(ref _items, Count * 2);
            _items[Count] = vertex;
            return Count++;
        }

        public void EnsureCapacity(int capacity)
        {
            if (_items.Length < capacity) Array.Resize(ref _items, capacity);
        }
    }

    internal sealed class Edge
    {
        /// <summary>Upper and lower vertex once oriented along the flow.</summary>
        public int From;
        public int To;
        /// <summary>False when the drawn direction runs against <see cref="From"/> → <see cref="To"/>.</summary>
        public bool Forward = true;
        public int MinLength = 1;
        public double LabelCross;
        public double LabelMain;
        /// <summary>Attachment points relative to the vertex centers, fixed when the vertex exposes a port.</summary>
        public double FromOffset;
        public double ToOffset;
        public bool FromFixed;
        public bool ToFixed;
        /// <summary>Virtual vertices between the ends, one per crossed layer.</summary>
        public int[] Via = [];
        public int LabelVertex = -1;

        public bool HasLabel => LabelCross > 0;
    }

    /// <param name="Port">Where on the neighbor the segment attaches, as a fraction of a layer position.</param>
    /// <param name="Delta">Distance to keep from the neighbor's center for a straight segment.</param>
    private readonly record struct Link(int Neighbor, float Port, float Delta, float Weight);

    /// <summary>
    /// One side of the segments between consecutive layers in compressed form: the links of vertex <c>v</c> are
    /// <c>Links[Start[v]..Start[v + 1]]</c>. Flat arrays keep the sweeps, which visit every segment dozens of times, in the cache.
    /// </summary>
    private readonly struct Adjacency(int[] start, int count)
    {
        public readonly int[] Start = start;
        public readonly Link[] Links = new Link[count];

        public ReadOnlySpan<Link> Of(int vertex) => Links.AsSpan(Start[vertex]..Start[vertex + 1]);
    }

    private struct OrderKey(double weight, int position, int vertex) : IComparable<OrderKey>
    {
        public double Weight = weight;
        public int Position = position;
        public int Vertex = vertex;

        public readonly int CompareTo(OrderKey other) =>
            Weight < other.Weight ? -1 : Weight > other.Weight ? 1 : Position.CompareTo(other.Position);
    }

    public VertexList Vertices { get; } = new();
    public List<Edge> Edges { get; } = [];
    public double[] LayerStart { get; private set; } = [];
    public double[] LayerEnd { get; private set; } = [];
    public double CrossMin { get; private set; }
    public double CrossMax { get; private set; }
    public double MainLength { get; private set; }

    // The vertices of layer l, in order, are _order[_layerStart[l].._layerStart[l + 1]]
    private int[] _order = [];
    private int[] _layerStart = [];
    private int _layerCount;
    private int[] _position = [];
    private bool[] _isLabelLayer = [];
    private Adjacency _down, _up;
    private double[] _cross = [];

    private ReadOnlySpan<int> Layer(int l) => _order.AsSpan(_layerStart[l].._layerStart[l + 1]);

    /// <summary>Orients edges along the flow and ranks the vertices. Needs no sizes, so it can run before nested containers are laid out.</summary>
    public void Rank()
    {
        int count = Vertices.Count;
        ReverseBackEdges(count);

        var (outStart, outEdges) = Group(count, e => e.From);
        var (inStart, inEdges) = Group(count, e => e.To);
        var rank = new int[count];
        var pending = new int[count];
        var topological = new int[count];
        int head = 0, tail = 0;
        for (int v = 0; v < count; v++)
        {
            pending[v] = inStart[v + 1] - inStart[v];
            if (pending[v] == 0) topological[tail++] = v;
        }
        while (head < tail)
        {
            int u = topological[head++];
            for (int k = outStart[u]; k < outStart[u + 1]; k++)
            {
                int v = Edges[outEdges[k]].To;
                rank[v] = Math.Max(rank[v], rank[u] + Edges[outEdges[k]].MinLength);
                if (--pending[v] == 0) topological[tail++] = v;
            }
        }

        // Pull vertices with more outgoing than incoming edges towards their successors to shorten long edges
        for (int i = count - 1; i >= 0; i--)
        {
            int v = topological[i];
            int outDegree = outStart[v + 1] - outStart[v];
            if (outDegree <= inStart[v + 1] - inStart[v]) continue;
            int lowest = int.MaxValue;
            for (int k = outStart[v]; k < outStart[v + 1]; k++) lowest = Math.Min(lowest, rank[Edges[outEdges[k]].To] - Edges[outEdges[k]].MinLength);
            rank[v] = Math.Max(rank[v], lowest);
        }

        // Ports sit on the container border: alone before the first and after the last layer
        int first = int.MaxValue, last = -1;
        bool hasStartPort = false;
        for (int v = 0; v < count; v++)
        {
            if (Vertices[v].Kind == VertexKind.StartPort) hasStartPort = true;
            if (Vertices[v].Kind != VertexKind.Item) continue;
            first = Math.Min(first, rank[v]);
            last = Math.Max(last, rank[v]);
        }
        int shift = (hasStartPort ? 1 : 0) - (last < 0 ? 0 : first);
        for (int v = 0; v < count; v++)
        {
            Vertices[v].Layer = Vertices[v].Kind switch
            {
                VertexKind.StartPort => 0,
                VertexKind.EndPort => last + shift + 1,
                _ => rank[v] + shift,
            };
        }
    }

    /// <summary>Orders the layers and assigns coordinates. Vertex sizes and fixed port offsets must be known by now.</summary>
    public void Arrange()
    {
        BuildLayers();
        ReduceCrossings();
        SpreadAttachments();
        AssignCross();
        AssignMain();
    }

    // ---------------------------------------------------------------- ranking

    private void ReverseBackEdges(int count)
    {
        var (start, edges) = Group(count, e => e.From);
        var hasIncoming = new bool[count];
        foreach (var e in Edges) hasIncoming[e.To] = true;
        var state = new byte[count]; // 0 = unvisited, 1 = on stack, 2 = done
        var cursor = new int[count];
        var stack = new int[count];
        var back = new List<Edge>();

        // Entry points first, so a cycle is cut where it returns rather than where the source happens to mention it
        for (int pass = 0; pass < 2; pass++)
        {
            for (int root = 0; root < count; root++)
            {
                if (state[root] != 0 || (pass == 0 && hasIncoming[root])) continue;
                int depth = 0;
                Push(root);
                while (depth > 0)
                {
                    int u = stack[depth - 1];
                    if (cursor[u] == start[u + 1])
                    {
                        state[u] = 2;
                        depth--;
                        continue;
                    }
                    var e = Edges[edges[cursor[u]++]];
                    if (state[e.To] == 1) back.Add(e);
                    else if (state[e.To] == 0) Push(e.To);
                }

                void Push(int v)
                {
                    state[v] = 1;
                    cursor[v] = start[v];
                    stack[depth++] = v;
                }
            }
        }
        foreach (var e in back)
        {
            (e.From, e.To) = (e.To, e.From);
            (e.FromOffset, e.ToOffset) = (e.ToOffset, e.FromOffset);
            e.Forward = !e.Forward;
        }
    }

    private (int[] Start, int[] Edges) Group(int count, Func<Edge, int> key)
    {
        var start = new int[count + 1];
        foreach (var e in Edges) start[key(e) + 1]++;
        for (int i = 0; i < count; i++) start[i + 1] += start[i];
        var next = start.AsSpan(0, count).ToArray();
        var grouped = new int[Edges.Count];
        for (int i = 0; i < Edges.Count; i++) grouped[next[key(Edges[i])]++] = i;
        return (start, grouped);
    }

    // ---------------------------------------------------------------- virtual vertices

    private void BuildLayers()
    {
        int ranks = 0;
        foreach (ref readonly var v in Vertices.Span) ranks = Math.Max(ranks, v.Layer + 1);

        // A gap that carries labels gets a layer of its own, so labels claim room like nodes do
        var labelled = new bool[ranks + 1];
        foreach (var e in Edges)
        {
            if (e.HasLabel) labelled[LabelGap(e)] = true;
        }
        var layerOf = new int[ranks];
        int layerCount = 0;
        for (int r = 0; r < ranks; r++)
        {
            layerOf[r] = layerCount++;
            if (labelled[r]) layerCount++;
        }
        _isLabelLayer = new bool[layerCount];
        for (int r = 0; r < ranks; r++)
        {
            if (labelled[r]) _isLabelLayer[layerOf[r] + 1] = true;
        }
        foreach (var e in Edges)
        {
            // Resolved before the ranks are replaced by layers below
            if (e.HasLabel) e.LabelVertex = layerOf[LabelGap(e)] + 1;
        }
        foreach (ref var v in Vertices.Span) v.Layer = layerOf[v.Layer];

        int budget = MaxVirtualVertices, needed = Vertices.Count;
        foreach (var e in Edges) needed += Vertices[e.To].Layer - Vertices[e.From].Layer - 1;
        Vertices.EnsureCapacity(Math.Min(needed, Vertices.Count + budget));
        foreach (var e in Edges)
        {
            int labelLayer = e.LabelVertex;
            e.LabelVertex = -1;
            int from = Vertices[e.From].Layer;
            int span = Vertices[e.To].Layer - from - 1;
            if (span > budget) continue;
            budget -= span;

            e.Via = span == 0 ? [] : new int[span];
            for (int i = 0; i < span; i++)
            {
                bool isLabel = from + 1 + i == labelLayer;
                e.Via[i] = Vertices.Add(new Vertex
                {
                    Kind = isLabel ? VertexKind.Label : VertexKind.Bend,
                    Before = isLabel ? e.LabelCross * 0.5 : 0,
                    After = isLabel ? e.LabelCross * 0.5 : 0,
                    MainSize = isLabel ? e.LabelMain : 0,
                    Layer = from + 1 + i,
                });
                if (isLabel) e.LabelVertex = e.Via[i];
            }
        }

        BuildAdjacency();
        _layerCount = layerCount;
        _layerStart = new int[layerCount + 1];
        foreach (ref readonly var v in Vertices.Span) _layerStart[v.Layer + 1]++;
        for (int l = 0; l < layerCount; l++) _layerStart[l + 1] += _layerStart[l];
        _order = new int[Vertices.Count];

        int LabelGap(Edge e)
        {
            int from = Vertices[e.From].Layer, to = Vertices[e.To].Layer;
            if (to - from <= 1 || Vertices[e.From].Kind == VertexKind.StartPort || Vertices[e.To].Kind == VertexKind.EndPort)
                return (from + to - 1) / 2;
            // Place long-span branch labels next to the branching node so parallel channels stay compact and legible
            return e.Forward ? from : to - 1;
        }
    }

    /// <summary>Edges past the virtual vertex budget have no segments and do not take part in ordering.</summary>
    private bool IsRouted(Edge e) => e.Via.Length > 0 || Vertices[e.To].Layer - Vertices[e.From].Layer == 1;

    private void BuildAdjacency()
    {
        int count = Vertices.Count, segments = 0;
        int[] downStart = new int[count + 1], upStart = new int[count + 1];
        foreach (var e in Edges)
        {
            if (!IsRouted(e)) continue;
            segments += e.Via.Length + 1;
            downStart[e.From + 1]++;
            upStart[e.To + 1]++;
            foreach (int via in e.Via)
            {
                downStart[via + 1]++;
                upStart[via + 1]++;
            }
        }
        for (int v = 0; v < count; v++)
        {
            downStart[v + 1] += downStart[v];
            upStart[v + 1] += upStart[v];
        }
        _down = new Adjacency(downStart, segments);
        _up = new Adjacency(upStart, segments);
        FillAdjacency();
    }

    private void FillAdjacency()
    {
        int count = Vertices.Count;
        int[] nextDown = _down.Start.AsSpan(0, count).ToArray(), nextUp = _up.Start.AsSpan(0, count).ToArray();
        foreach (var e in Edges)
        {
            if (!IsRouted(e)) continue;
            int from = e.From;
            for (int i = 0; i <= e.Via.Length; i++)
            {
                bool first = i == 0, last = i == e.Via.Length;
                int to = last ? e.To : e.Via[i];
                double fromOffset = first ? e.FromOffset : 0, toOffset = last ? e.ToOffset : 0;
                // Straightening long edges matters more than centering nodes
                float weight = first && last ? 1 : first || last ? 2 : 8;
                _down.Links[nextDown[from]++] = new Link(to, PortFraction(to, toOffset), (float)(toOffset - fromOffset), weight);
                _up.Links[nextUp[to]++] = new Link(from, PortFraction(from, fromOffset), (float)(fromOffset - toOffset), weight);
                from = to;
            }
        }

        float PortFraction(int vertex, double offset) =>
            offset == 0 ? 0 : (float)Math.Clamp(offset / Math.Max(1, Vertices[vertex].Before + Vertices[vertex].After), -0.49, 0.49);
    }

    // ---------------------------------------------------------------- crossing reduction

    private void ReduceCrossings()
    {
        _position = new int[Vertices.Count];
        InitialOrder();

        // Crossings are counted per gap and only again where a neighboring layer changed
        int widest = 0;
        for (int l = 0; l < _layerCount; l++) widest = Math.Max(widest, _layerStart[l + 1] - _layerStart[l]);
        var tree = new int[widest + 1];
        var gaps = new long[_layerCount];
        var changed = new bool[_layerCount];
        var unsettled = new bool[_layerCount];
        Array.Fill(changed, true);
        Array.Fill(unsettled, true);
        long best = CountCrossings(changed, gaps, tree);
        if (best == 0) return;

        var bestOrder = (int[])_order.Clone();
        var keys = new OrderKey[widest];
        int stale = 0;
        for (int sweep = 0; sweep < OrderingSweeps && best > 0 && stale < 4; sweep++)
        {
            bool down = sweep % 2 == 0;
            for (int i = 1; i < _layerCount; i++)
            {
                int l = down ? i : _layerCount - 1 - i;
                if (OrderByNeighbors(l, down, keys)) MarkChanged(l);
            }
            if (Vertices.Count <= MaxVerticesForTranspose) Transpose(unsettled, MarkChanged);

            long crossings = CountCrossings(changed, gaps, tree);
            if (crossings < best)
            {
                best = crossings;
                _order.CopyTo(bestOrder, 0);
                stale = 0;
            }
            else
            {
                stale++;
            }
        }
        _order = bestOrder;
        for (int l = 0; l < _layerCount; l++) Reindex(l);

        void MarkChanged(int l)
        {
            changed[l] = true;
            unsettled[l] = true;
            if (l > 0) unsettled[l - 1] = true;
            if (l + 1 < _layerCount) unsettled[l + 1] = true;
        }
    }

    /// <summary>Depth-first placement in source order: connected vertices start out next to each other.</summary>
    private void InitialOrder()
    {
        int count = Vertices.Count;
        var filled = new int[_layerCount];
        var visited = new bool[count];
        var stack = new Stack<int>();
        // Roots by layer, in source order within each: a counting sort with the layer sizes already at hand
        var roots = new int[count];
        var next = _layerStart.AsSpan(0, _layerCount).ToArray();
        for (int v = 0; v < count; v++) roots[next[Vertices[v].Layer]++] = v;
        foreach (int root in roots)
        {
            if (!visited[root]) stack.Push(root);
            while (stack.Count > 0)
            {
                int v = stack.Pop();
                if (visited[v]) continue;
                visited[v] = true;
                int layer = Vertices[v].Layer;
                _position[v] = filled[layer];
                _order[_layerStart[layer] + filled[layer]++] = v;
                var links = _down.Of(v);
                for (int k = links.Length - 1; k >= 0; k--)
                {
                    if (!visited[links[k].Neighbor]) stack.Push(links[k].Neighbor);
                }
            }
        }
    }

    /// <summary>Sorts one layer by the mean position of its neighbors; returns whether anything moved.</summary>
    private bool OrderByNeighbors(int l, bool down, OrderKey[] keys)
    {
        var layer = _order.AsSpan(_layerStart[l].._layerStart[l + 1]);
        if (layer.Length <= 1) return false;
        ref readonly var side = ref down ? ref _up : ref _down;

        // Vertices without neighbors on this side keep their slot; the others are sorted into the remaining slots
        int count = 0;
        bool sorted = true;
        foreach (int v in layer)
        {
            var links = side.Of(v);
            if (links.IsEmpty) continue;
            double sum = 0;
            foreach (ref readonly var link in links) sum += _position[link.Neighbor] + link.Port;
            keys[count] = new OrderKey(sum / links.Length, _position[v], v);
            sorted &= count == 0 || keys[count - 1].Weight <= keys[count].Weight;
            count++;
        }
        if (sorted) return false;
        keys.AsSpan(0, count).Sort();
        int next = 0;
        for (int i = 0; i < layer.Length; i++)
        {
            if (side.Start[layer[i] + 1] > side.Start[layer[i]]) layer[i] = keys[next++].Vertex;
        }
        Reindex(l);
        return true;
    }

    private void Reindex(int l)
    {
        var layer = Layer(l);
        for (int i = 0; i < layer.Length; i++) _position[layer[i]] = i;
    }

    /// <summary>Swaps neighbors while that removes crossings. A layer is looked at again only after it or one next to it changed.</summary>
    private void Transpose(bool[] unsettled, Action<int> markChanged)
    {
        for (int pass = 0; pass < 4; pass++)
        {
            bool improved = false;
            for (int l = 0; l < _layerCount; l++)
            {
                if (!unsettled[l]) continue;
                unsettled[l] = false;
                var layer = _order.AsSpan(_layerStart[l].._layerStart[l + 1]);
                bool swapped = false;
                for (int i = 0; i + 1 < layer.Length; i++)
                {
                    int a = layer[i], b = layer[i + 1];
                    if (SwapGain(_up, a, b) + SwapGain(_down, a, b) <= 0) continue;
                    (layer[i], layer[i + 1]) = (b, a);
                    (_position[a], _position[b]) = (i + 1, i);
                    swapped = true;
                }
                if (!swapped) continue;
                markChanged(l);
                improved = true;
            }
            if (!improved) return;
        }
    }

    /// <summary>Crossings between the segments of two neighbors on one side, minus those after swapping them.</summary>
    private int SwapGain(in Adjacency side, int left, int right)
    {
        int gain = 0;
        var others = side.Of(right);
        foreach (ref readonly var link in side.Of(left))
        {
            int p = _position[link.Neighbor];
            foreach (ref readonly var other in others) gain += Math.Sign(p - _position[other.Neighbor]);
        }
        return gain;
    }

    private long CountCrossings(bool[] changed, long[] gaps, int[] tree)
    {
        long total = 0;
        for (int l = 0; l + 1 < _layerCount; l++)
        {
            if (changed[l] || changed[l + 1]) gaps[l] = CountGap(l, tree);
            total += gaps[l];
        }
        Array.Clear(changed);
        return total;
    }

    private long CountGap(int l, int[] tree)
    {
        long total = 0;
        int width = _layerStart[l + 2] - _layerStart[l + 1];
        Array.Clear(tree, 0, width + 1);
        int seen = 0, furthest = -1;
        foreach (int v in Layer(l))
        {
            var links = _down.Of(v);
            int reach = furthest;
            foreach (ref readonly var link in links)
            {
                int target = _position[link.Neighbor];
                reach = Math.Max(reach, target);
                if (target >= furthest) continue;
                int notAfter = 0;
                for (int i = target + 1; i > 0; i -= i & -i) notAfter += tree[i];
                total += seen - notAfter;
            }
            foreach (ref readonly var link in links)
            {
                for (int i = _position[link.Neighbor] + 1; i <= width; i += i & -i) tree[i]++;
            }
            furthest = reach;
            seen += links.Length;
        }
        return total;
    }

    // ---------------------------------------------------------------- attachment points

    /// <summary>
    /// Edges share the middle of a side unless that would be misread: parallel edges, or arrows entering and leaving the same
    /// side (a returning edge), are fanned out in the order of their targets.
    /// </summary>
    private void SpreadAttachments()
    {
        List<(int Vertex, bool Outgoing, int Neighbor, int Edge)> ends = [with(capacity: Edges.Count * 2)];
        var ports = new Dictionary<(int Vertex, bool Outgoing), List<(double Offset, int Neighbor)>>();
        for (int i = 0; i < Edges.Count; i++)
        {
            var e = Edges[i];
            if (e.FromFixed) AddPort((e.From, true), e.FromOffset, _position[e.Via.Length > 0 ? e.Via[0] : e.To]);
            if (e.ToFixed) AddPort((e.To, false), e.ToOffset, _position[e.Via.Length > 0 ? e.Via[^1] : e.From]);
            if (!e.FromFixed && Vertices[e.From].Kind == VertexKind.Item)
                ends.Add((e.From, true, _position[e.Via.Length > 0 ? e.Via[0] : e.To], i));
            if (!e.ToFixed && Vertices[e.To].Kind == VertexKind.Item)
                ends.Add((e.To, false, _position[e.Via.Length > 0 ? e.Via[^1] : e.From], i));
        }
        ends.Sort();
        for (int i = 0; i < ends.Count;)
        {
            int j = i + 1;
            bool spread = false;
            while (j < ends.Count && ends[j].Vertex == ends[i].Vertex && ends[j].Outgoing == ends[i].Outgoing)
            {
                spread |= ends[j].Neighbor == ends[j - 1].Neighbor || Edges[ends[j].Edge].Forward != Edges[ends[i].Edge].Forward;
                j++;
            }
            int count = j - i;
            if (!spread && count >= 3 && !ports.ContainsKey((ends[i].Vertex, ends[i].Outgoing)))
            {
                spread = true;
            }
            if (!spread)
            {
                for (int k = i; k < j; k++) AvoidPorts(ends[k]);
            }
            else
            {
                var v = Vertices[ends[i].Vertex];
                double step = Math.Min(16, v.Before * 2 * 0.55 / (count - 1));
                for (int k = 0; k < count; k++)
                {
                    double offset = (k - (count - 1) * 0.5) * step;
                    var e = Edges[ends[i + k].Edge];
                    if (ends[i].Outgoing) e.FromOffset = offset;
                    else e.ToOffset = offset;
                }
            }
            i = j;
        }

        void AddPort((int, bool) side, double offset, int neighbor)
        {
            if (!ports.TryGetValue(side, out var list)) ports[side] = list = [];
            list.Add((offset, neighbor));
        }

        // An edge of a subgraph box must not start where an edge from inside the box leaves it
        void AvoidPorts((int Vertex, bool Outgoing, int Neighbor, int Edge) end)
        {
            if (!ports.TryGetValue((end.Vertex, end.Outgoing), out var taken)) return;
            const double clearance = 24;
            double limit = Vertices[end.Vertex].Before - 12;
            taken.Sort();
            double best = double.NaN;
            int bestCost = int.MaxValue;
            // Candidates sit in the middle, or clear of either side of a port; prefer the one that adds the fewest crossings
            candidate: for (int c = -1; c < taken.Count * 2; c++)
            {
                double offset = c < 0 ? 0 : taken[c / 2].Offset + (c % 2 == 0 ? -clearance : clearance);
                if (Math.Abs(offset) > limit) continue;
                int cost = 0;
                foreach (var (at, neighbor) in taken)
                {
                    if (Math.Abs(at - offset) < clearance - 0.01) continue candidate;
                    if ((at - offset) * (neighbor - end.Neighbor) < 0) cost++;
                }
                if (cost > bestCost || (cost == bestCost && Math.Abs(offset) >= Math.Abs(best))) continue;
                (best, bestCost) = (offset, cost);
            }
            if (double.IsNaN(best)) return;
            if (end.Outgoing) Edges[end.Edge].FromOffset = best;
            else Edges[end.Edge].ToOffset = best;
            taken.Add((best, end.Neighbor));
        }

        FillAdjacency();
    }

    // ---------------------------------------------------------------- coordinates

    private void AssignCross()
    {
        _cross = new double[Vertices.Count];
        // Minimum distance of the vertex in each slot of _order from the start of its layer; the order is final by now
        var minimum = new double[_order.Length];
        int widest = 0;
        for (int l = 0; l < _layerCount; l++)
        {
            int start = _layerStart[l], end = _layerStart[l + 1];
            widest = Math.Max(widest, end - start);
            for (int i = start + 1; i < end; i++) minimum[i] = minimum[i - 1] + Separation(_order[i - 1], _order[i]);
            for (int i = start; i < end; i++) _cross[_order[i]] = minimum[i] - minimum[end - 1] * 0.5;
        }

        var blocks = new (double Sum, double Weight, int Count)[widest];
        // First propagate positions through the graph, then balance both sides; stop either once nothing moves visibly
        Sweep(CoordinateSweeps - 4, both: false);
        Sweep(4, both: true);
        StraightenLongEdges();

        CrossMin = double.MaxValue;
        CrossMax = double.MinValue;
        for (int i = 0; i < _cross.Length; i++)
        {
            ref var v = ref Vertices[i];
            v.Cross = _cross[i];
            CrossMin = Math.Min(CrossMin, v.Cross - v.Before);
            CrossMax = Math.Max(CrossMax, v.Cross + v.After);
        }
        if (Vertices.Count == 0) CrossMin = CrossMax = 0;

        void Sweep(int sweeps, bool both)
        {
            // Going down follows the upper neighbors and going up the lower ones, so compare whole rounds, not half ones
            for (int sweep = 0; sweep < sweeps; sweep++)
            {
                double moved = 0;
                for (int l = 0; l < _layerCount; l++) Place(l, useUp: true, useDown: both, minimum, blocks);
                for (int l = _layerCount - 1; l >= 0; l--) moved = Math.Max(moved, Place(l, useUp: both, useDown: true, minimum, blocks));
                if (moved < 0.05) return;
            }
        }
    }

    /// <summary>
    /// Moves one layer as close as possible (weighted least squares) to where its neighbors want it, without reordering or
    /// overlapping. Subtracting the accumulated minimum distances turns this into isotonic regression, solved in one pass.
    /// Returns the largest move.
    /// </summary>
    private double Place(int l, bool useUp, bool useDown, double[] minimum, (double Sum, double Weight, int Count)[] blocks)
    {
        int first = _layerStart[l], last = _layerStart[l + 1];
        int count = 0;
        for (int i = first; i < last; i++)
        {
            int v = _order[i];
            double sum = 0, weight = 0;
            if (useUp) Pull(_up, v, ref sum, ref weight);
            if (useDown) Pull(_down, v, ref sum, ref weight);
            if (weight == 0)
            {
                weight = 0.01;
                sum = _cross[v] * weight;
            }

            var block = (Sum: sum - minimum[i] * weight, Weight: weight, Count: 1);
            while (count > 0 && blocks[count - 1].Sum * block.Weight >= block.Sum * blocks[count - 1].Weight)
            {
                ref var previous = ref blocks[--count];
                block = (previous.Sum + block.Sum, previous.Weight + block.Weight, previous.Count + block.Count);
            }
            blocks[count++] = block;
        }

        double moved = 0;
        int slot = first;
        for (int b = 0; b < count; b++)
        {
            double value = blocks[b].Sum / blocks[b].Weight;
            for (int end = slot + blocks[b].Count; slot < end; slot++)
            {
                double position = value + minimum[slot];
                ref double cross = ref _cross[_order[slot]];
                moved = Math.Max(moved, Math.Abs(position - cross));
                cross = position;
            }
        }
        return moved;
    }

    private void Pull(in Adjacency side, int v, ref double sum, ref double weight)
    {
        foreach (ref readonly var link in side.Of(v))
        {
            sum += link.Weight * (_cross[link.Neighbor] + link.Delta);
            weight += link.Weight;
        }
    }

    /// <summary>
    /// Aligns multi-layer virtual vertex chains into clean straight vertical/horizontal channels wherever
    /// neighbor spacing permits, eliminating layer-by-layer lateral oscillation on parallel long-span edges.
    /// </summary>
    private void StraightenLongEdges()
    {
        List<int> longEdges = [];
        for (int i = 0; i < Edges.Count; i++)
        {
            if (Edges[i].Via.Length >= 2) longEdges.Add(i);
        }
        if (longEdges.Count == 0) return;

        int maxVia = 0;
        foreach (int idx in longEdges) maxVia = Math.Max(maxVia, Edges[idx].Via.Length);
        var minSafe = new double[maxVia];
        var maxSafe = new double[maxVia];
        var orderKeys = new (double Cross, int EdgeIndex)[longEdges.Count];

        for (int pass = 0; pass < 6; pass++)
        {
            for (int k = 0; k < longEdges.Count; k++)
            {
                var via = Edges[longEdges[k]].Via;
                double sum = 0;
                foreach (int v in via) sum += _cross[v];
                orderKeys[k] = (sum / via.Length, longEdges[k]);
            }
            Array.Sort(orderKeys, static (a, b) => a.Cross.CompareTo(b.Cross));
            if (pass % 2 == 1) Array.Reverse(orderKeys);

            double moved = 0;
            foreach (var (_, edgeIndex) in orderKeys)
            {
                moved = Math.Max(moved, StraightenEdge(Edges[edgeIndex], minSafe, maxSafe));
            }
            if (moved < 0.05) break;
        }
    }

    private double StraightenEdge(Edge e, double[] minSafe, double[] maxSafe)
    {
        var via = e.Via;
        int m = via.Length;
        double allLo = double.NegativeInfinity, allHi = double.PositiveInfinity;
        for (int i = 0; i < m; i++)
        {
            int v = via[i];
            int l = Vertices[v].Layer;
            int pos = _position[v];
            int start = _layerStart[l], end = _layerStart[l + 1];
            double lo = pos > 0
                ? _cross[_order[start + pos - 1]] + Separation(_order[start + pos - 1], v)
                : double.NegativeInfinity;
            double hi = start + pos + 1 < end
                ? _cross[_order[start + pos + 1]] - Separation(v, _order[start + pos + 1])
                : double.PositiveInfinity;
            if (lo > hi) lo = hi = _cross[v];
            minSafe[i] = lo;
            maxSafe[i] = hi;
            allLo = Math.Max(allLo, lo);
            allHi = Math.Min(allHi, hi);
        }

        double fromX = _cross[e.From] + e.FromOffset;
        double toX = _cross[e.To] + e.ToOffset;
        double moved = 0;

        // If neighboring virtual vertices block a single straight channel, check whether shifting only
        // outward virtual neighbors (never real nodes/ports and never fighting inward neighbors) opens a straight channel.
        if (allLo > allHi && TryStraightenThroughVirtuals(via, fromX, toX, allLo, allHi, out double pushedMove))
        {
            return pushedMove;
        }

        int s = 0;
        while (s < m)
        {
            double lo = minSafe[s], hi = maxSafe[s];
            int t = s;
            while (t + 1 < m)
            {
                double nextLo = Math.Max(lo, minSafe[t + 1]);
                double nextHi = Math.Min(hi, maxSafe[t + 1]);
                if (nextLo > nextHi) break;
                lo = nextLo;
                hi = nextHi;
                t++;
            }

            double target;
            if (s == 0 && t == m - 1)
            {
                bool fromFits = fromX >= lo && fromX <= hi;
                bool toFits = toX >= lo && toX <= hi;
                if (fromFits && toFits) target = Math.Abs(fromX - toX) < 0.5 ? (fromX + toX) * 0.5 : toX;
                else if (toFits) target = toX;
                else if (fromFits) target = fromX;
                else target = ClampToInterval((fromX + toX) * 0.5, lo, hi);
            }
            else if (s == 0)
            {
                double anchor = fromX >= lo && fromX <= hi ? fromX : ClampToInterval(fromX, minSafe[t + 1], maxSafe[t + 1]);
                target = ClampToInterval(anchor, lo, hi);
            }
            else if (t == m - 1)
            {
                double prevX = _cross[via[s - 1]];
                target = ClampToInterval(toX >= lo && toX <= hi ? toX : prevX, lo, hi);
            }
            else
            {
                target = ClampToInterval(_cross[via[s - 1]], lo, hi);
            }

            if (!double.IsFinite(target)) target = _cross[via[s]];
            for (int k = s; k <= t; k++)
            {
                double old = _cross[via[k]];
                moved = Math.Max(moved, Math.Abs(target - old));
                _cross[via[k]] = target;
            }
            s = t + 1;
        }
        return moved;
    }

    private bool TryStraightenThroughVirtuals(int[] via, double fromX, double toX, double allLo, double allHi, out double moved)
    {
        moved = 0;
        double hardLo = double.NegativeInfinity, hardHi = double.PositiveInfinity;
        for (int i = 0; i < via.Length; i++)
        {
            int v = via[i];
            int l = Vertices[v].Layer;
            int pos = _position[v];
            int start = _layerStart[l], end = _layerStart[l + 1];

            // Nearest immovable (non-virtual) obstacle to the left + required separation across virtuals
            double sepLeft = 0;
            int cur = v;
            for (int k = pos - 1; k >= 0; k--)
            {
                int left = _order[start + k];
                sepLeft += Separation(left, cur);
                if (Vertices[left].Kind is not (VertexKind.Bend or VertexKind.Label))
                {
                    hardLo = Math.Max(hardLo, _cross[left] + sepLeft);
                    break;
                }
                cur = left;
            }

            // Nearest immovable (non-virtual) obstacle to the right + required separation across virtuals
            double sepRight = 0;
            cur = v;
            for (int k = pos + 1; start + k < end; k++)
            {
                int right = _order[start + k];
                sepRight += Separation(cur, right);
                if (Vertices[right].Kind is not (VertexKind.Bend or VertexKind.Label))
                {
                    hardHi = Math.Min(hardHi, _cross[right] - sepRight);
                    break;
                }
                cur = right;
            }

            if (hardLo > hardHi) return false;
        }

        // Prefer pushing strictly outward (away from the core nodes) so adjacent parallel channels converge monotonically
        double lo = hardLo, hi = hardHi;
        bool canPushLeftOnly = hardLo <= allHi;
        bool canPushRightOnly = allLo <= hardHi;
        if (canPushLeftOnly && canPushRightOnly)
        {
            if (double.IsNegativeInfinity(hardLo) && double.IsFinite(hardHi)) hi = allHi;
            else if (double.IsPositiveInfinity(hardHi) && double.IsFinite(hardLo)) lo = allLo;
            else
            {
                double mid = (fromX + toX) * 0.5;
                if (Math.Abs(allHi - mid) <= Math.Abs(allLo - mid)) hi = allHi;
                else lo = allLo;
            }
        }
        else if (canPushLeftOnly)
        {
            hi = allHi;
        }
        else if (canPushRightOnly)
        {
            lo = allLo;
        }

        double target;
        bool fromFits = fromX >= lo && fromX <= hi;
        bool toFits = toX >= lo && toX <= hi;
        if (fromFits && toFits) target = Math.Abs(fromX - toX) < 0.5 ? (fromX + toX) * 0.5 : toX;
        else if (toFits) target = toX;
        else if (fromFits) target = fromX;
        else target = ClampToInterval((fromX + toX) * 0.5, lo, hi);
        if (!double.IsFinite(target)) return false;

        for (int i = 0; i < via.Length; i++)
        {
            int v = via[i];
            int l = Vertices[v].Layer;
            int pos = _position[v];
            int start = _layerStart[l], end = _layerStart[l + 1];

            // Push blocking virtual vertices to the left if needed
            double limit = target;
            int cur = v;
            for (int k = pos - 1; k >= 0; k--)
            {
                int left = _order[start + k];
                double req = limit - Separation(left, cur);
                if (_cross[left] <= req) break;
                moved = Math.Max(moved, _cross[left] - req);
                _cross[left] = req;
                limit = req;
                cur = left;
            }

            // Push blocking virtual vertices to the right if needed
            limit = target;
            cur = v;
            for (int k = pos + 1; start + k < end; k++)
            {
                int right = _order[start + k];
                double req = limit + Separation(cur, right);
                if (_cross[right] >= req) break;
                moved = Math.Max(moved, req - _cross[right]);
                _cross[right] = req;
                limit = req;
                cur = right;
            }

            moved = Math.Max(moved, Math.Abs(target - _cross[v]));
            _cross[v] = target;
        }
        return true;
    }

    private static double ClampToInterval(double value, double lo, double hi) =>
        value < lo ? lo : value > hi ? hi : value;

    private double Separation(int left, int right)
    {
        ref readonly var a = ref Vertices[left];
        ref readonly var b = ref Vertices[right];
        double gap = a.Kind == VertexKind.Item && b.Kind == VertexKind.Item ? nodeSpacing
            : a.Kind == VertexKind.Item || b.Kind == VertexKind.Item ? Math.Min(nodeSpacing, 20)
            : a.Kind == VertexKind.Label || b.Kind == VertexKind.Label ? 10
            : 14;
        return a.After + gap + b.Before;
    }

    private void AssignMain()
    {
        LayerStart = new double[_layerCount];
        LayerEnd = new double[_layerCount];
        double cursor = 0;
        bool any = false;
        for (int l = 0; l < _layerCount; l++)
        {
            bool isPortLayer = Layer(l).Length > 0 && Vertices[Layer(l)[0]].Kind is VertexKind.StartPort or VertexKind.EndPort;
            if (any && !isPortLayer) cursor += _isLabelLayer[l] || _isLabelLayer[l - 1] ? layerSpacing * 0.5 : layerSpacing;
            double size = 0;
            foreach (int v in Layer(l)) size = Math.Max(size, Math.Max(Vertices[v].MainSize, Vertices[v].MainReserve));
            LayerStart[l] = cursor;
            cursor += size;
            LayerEnd[l] = cursor;
            any |= !isPortLayer;
        }
        MainLength = cursor;
    }
}
