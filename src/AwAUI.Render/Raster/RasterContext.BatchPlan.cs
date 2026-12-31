using System;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // Only flat, untransformed batches with a solid grid/background. A nested
    // list, clip, layer or brush must keep the ordinary replay and budget path.
    sealed partial class BatchPlan
    {
        internal const int MaxItems = 65536;
        const int MaxBands = MaxColumnBands;
        // Each input circle appears in at most two bins; wider ones use ordinary replay.
        ushort[] _indices = [];
        int[] _starts = [];
        int _stride;
        public bool HasOutlines { get; private set; }
        public int ThreadLimit { get; private set; }
        public bool HasGrid { get; private set; }
        public bool UsesSmallMasks { get; private set; }
        public bool HasBarSuffix { get; private set; }

        public int Prepare(RasterContext owner, DisplayList list, PixelRect area, int limit, Span<PixelRect> bands)
        {
            HasBarSuffix = true;
            StackStart = -1;
            ThreadLimit = limit;
            HasGrid = UsesSmallMasks = false;
            HasOutlines = false;
            _outlineCount = 0;
            _markerCommand = -1;
            _columnsActive = false;
            ReusedCircleCommands = 0;
            if (list.CommandCount > 1024) return PrepareStack(owner, list, area, limit, bands);
            int bars = 0, circles = 0, markers = 0;
            bool rounded = false;
            int lines = 0, vertices = 0;
            var reader = list.GetReader();
            while (reader.MoveNext())
            {
                switch (reader.Op)
                {
                    case DrawOp.DrawLines:
                        if (bars != 0) HasBarSuffix = false;
                        HasGrid = true;
                        if (!reader.Read<DrawPolylineCmd>().Paint.IsSolid) return 0;
                        break;
                    case DrawOp.FillRect:
                        if (bars != 0) HasBarSuffix = false;
                        if (!reader.Read<FillRectCmd>().Paint.IsSolid) return 0;
                        break;
                    case DrawOp.DrawPolyline:
                        var line = reader.Read<DrawPolylineCmd>();
                        if (!line.Paint.IsSolid || ++lines > MaxOutlines || reader.GetResource<Stroke>(line.StrokeRef).Dashes is not null) return 0;
                        vertices += reader.GetPoints().Length;
                        if (vertices > 16384) return 0;
                        break;
                    case DrawOp.FillCircleUnion:
                        HasBarSuffix = false;
                        if (!reader.Read<FillBatchCmd>().Paint.IsSolid) return 0;
                        markers += reader.GetPoints().Length;
                        break;
                    case DrawOp.FillRects:
                    case DrawOp.FillRoundRects:
                        if (!reader.Read<FillBatchCmd>().Paint.IsSolid || circles != 0) return 0;
                        if ((reader.Flags & DrawFlags.AntiAlias) == 0 || reader.Read<FillBatchCmd>().Paint.BlendMode != BlendMode.SrcOver ||
                            reader.GetRects().IsEmpty) HasBarSuffix = false;
                        bars += reader.GetRects().Length;
                        rounded |= reader.Op == DrawOp.FillRoundRects;
                        break;
                    case DrawOp.FillCircles:
                        if (!reader.Read<FillBatchCmd>().Paint.IsSolid || bars != 0) return 0;
                        circles += reader.GetPoints().Length;
                        break;
                    case DrawOp.FillCircleInstances:
                        if (bars != 0) return 0;
                        circles += reader.GetCircleInstances().Length;
                        break;
                    default:
                        return 0;
                }
            }
            // The marker union is one nonzero fill. Each band must replay
            // the entire contour; extra jobs duplicate flattening and binning.
            if ((markers >= 256 || vertices >= 256) && bars == 0 && circles == 0)
            {
                if (limit > 1) PrepareOutlines(owner, list);
                HasOutlines = true;
                return limit;
            }
            // Mixed polylines/unions require the original full replay plan.
            if (lines != 0 || markers != 0 || bars + circles is 0 or > MaxItems) return 0;
            UsesSmallMasks = circles != 0 || rounded;
            bool columns = bars != 0;
            // A tall bar should construct its corner mask once, not once per
            // intersected horizontal strip. Align columns to cache lines.
            int jobs = columns ? Math.Min(bars / (rounded ? 32 : 96), area.Width / 64)
                               : Math.Min(circles / 256, area.Height / 32);
            int count = Math.Min(Math.Min(limit, MaxBands), Math.Max(1, jobs));
            if (count <= 1) return 1;
            if (columns)
            {
                count = SplitColumns(owner, area, count, rounded ? 0 : bars, bands);
                _circleLayout = default; // Column ordinals share the index buffer.
                if (!rounded) _columnsActive = IndexColumns(list, bands[..count], bars);
                return count;
            }
            // A horizontal or vertical cluster can otherwise leave one worker
            // with almost every circle. Sample both axes before building bins.
            bool splitX = PreferColumns(list, area, count, circles);
            int extent = splitX ? area.Width : area.Height;
            int step = (extent + count - 1) / count;
            if ((count - 1) * step >= extent) return 0;
            for (int i = 0; i < count; i++)
            {
                int from = i * step, to = Math.Min(extent, from + step);
                bands[i] = splitX ? PixelRect.FromLTRB(area.X + from, area.Y, area.X + to, area.Bottom)
                                  : PixelRect.FromLTRB(area.X, area.Y + from, area.Right, area.Y + to);
            }
            int origin = splitX ? area.X : area.Y;
            return IndexCircles(list, origin, extent, count, step, circles, splitX) ? count : 0;
        }

        static bool PreferColumns(DisplayList list, PixelRect area, int count, int total)
        {
            Span<int> xBins = stackalloc int[MaxBands], yBins = stackalloc int[MaxBands];
            xBins.Clear();
            yBins.Clear();
            int samples = 0, peakX = 0, peakY = 0;
            // Sample the whole stream, including small mixed-paint commands.
            // An odd step avoids walking the same column of a power-of-two grid.
            int stride = (total / 256) | 1;
            int next = 0;
            float sx = (float)count / area.Width, sy = (float)count / area.Height;
            var reader = list.GetReader();
            sample: while (reader.MoveNext())
            {
                bool mixed = reader.Op == DrawOp.FillCircleInstances;
                if (!mixed && reader.Op != DrawOp.FillCircles) continue;
                var items = mixed ? reader.GetCircleInstances() : default;
                var points = mixed ? default : reader.GetPoints();
                int length = points.Length + items.Length;
                int i = next;
                for (; i < length; i += stride)
                {
                    var p = mixed ? items[i].Center : points[i];
                    int x = Math.Clamp((int)((p.X - area.X) * sx), 0, count - 1);
                    int y = Math.Clamp((int)((p.Y - area.Y) * sy), 0, count - 1);
                    peakX = Math.Max(peakX, ++xBins[x]);
                    peakY = Math.Max(peakY, ++yBins[y]);
                    if (++samples == 256) break sample;
                }
                next = i - length;
            }
            // Prefer the horizontal axis when the sample is nearly balanced.
            // Vertical animation then leaves column membership unchanged.
            return area.Width >= count * 32 && (peakX < peakY || area.Width > area.Height && peakX <= peakY + samples / 16);
        }

        readonly record struct CircleLayout(int Origin, int Extent, int Bands, int Items, int Commands, bool SplitX)
        {
            public override string ToString() => nameof(CircleLayout);
        }
        // Axis and radius alone determine bin membership; paint is read live.
        readonly record struct Projection(float Axis, float Radius)
        {
            public override string ToString() => nameof(Projection);
        }
        CircleLayout _circleLayout;
        Projection[] _projections = [];
        int[] _circleLengths = [];
        public int ReusedCircleCommands { get; private set; }

        bool IndexCircles(DisplayList list, int origin, int extent, int count, int step, int total, bool splitX)
        {
            var layout = new CircleLayout(origin, extent, count, total, list.CommandCount, splitX);
            bool reuse = _circleLayout == layout;
            // A wide/invalid circle can abort the build midway. Never publish
            // partial tables, even if the next frame restores the old geometry.
            _circleLayout = default;
            if (_projections.Length < total) _projections = new Projection[Math.Min(MaxItems, total + total / 4)];
            if (_circleLengths.Length < list.CommandCount) _circleLengths = new int[Math.Max(32, list.CommandCount)];
            if (!reuse) _circleLengths.AsSpan(0, list.CommandCount).Clear();
            _stride = count + 1;
            int size = list.CommandCount * _stride;
            if (_starts.Length < size) _starts = new int[Math.Max(size + (size >> 2), 256)];
            // Store range pairs in the tail, then scatter item ordinals in
            // command order. No per-frame lists, sorting or instance copies.
            if (_indices.Length < total * 3)
                _indices = new ushort[3 * Math.Min(MaxItems, total + (total >> 2))];
            int itemOffset = 0;
            Span<int> cursors = stackalloc int[MaxBands];
            int offset = 0;
            var reader = list.GetReader();
            while (reader.MoveNext())
            {
                bool mixed = reader.Op == DrawOp.FillCircleInstances;
                if (!mixed && reader.Op != DrawOp.FillCircles)
                {
                    if (_circleLengths[reader.Index] != 0) reuse = false;
                    _circleLengths[reader.Index] = 0;
                    continue;
                }
                var items = mixed ? reader.GetCircleInstances() : default;
                var points = mixed ? default : reader.GetPoints();
                float radius = mixed ? 0 : reader.Read<FillBatchCmd>().Radius;
                int length = items.Length + points.Length;
                var starts = _starts.AsSpan(reader.Index * _stride, _stride);
                var ranges = _indices.AsSpan(total * 2 + itemOffset, length);
                var keys = _projections.AsSpan(itemOffset, length);
                itemOffset += length;
                if (_circleLengths[reader.Index] != length + 1) reuse = false;
                _circleLengths[reader.Index] = length + 1;
                bool unchanged = reuse && starts[0] == offset;
                for (int i = 0; i < length; i++)
                {
                    var center = mixed ? items[i].Center : points[i];
                    float axis = splitX ? center.X : center.Y;
                    float r = mixed ? items[i].Radius : radius;
                    ref var key = ref keys[i];
                    if (reuse && key.Axis == axis && key.Radius == r) continue;
                    float top = axis - r, bottom = top + 2 * r;
                    if (!float.IsFinite(top) || !float.IsFinite(bottom) || r <= 0) return false;
                    int first = (int)Math.Clamp(MathF.Floor(top) - origin, 0, extent - 1) / step;
                    int last = (int)Math.Clamp(MathF.Ceiling(bottom) - 1 - origin, 0, extent - 1) / step;
                    if (last - first is < 0 or > 1) return false;
                    ushort range = (ushort)(first | (last << 8));
                    unchanged &= ranges[i] == range;
                    ranges[i] = range;
                    key = new Projection(axis, r);
                }
                if (unchanged)
                {
                    offset = starts[count];
                    ReusedCircleCommands++;
                    continue;
                }
                // Once an earlier command changes its span, its writes may
                // overlap subsequent cached tables. Rebuild the suffix.
                int previousEnd = starts[count];
                starts.Clear();
                for (int i = 0; i < length; i++)
                {
                    int first = ranges[i] & 255, last = ranges[i] >> 8;
                    starts[first + 1]++;
                    if (last != first) starts[last + 1]++;
                }
                starts[0] = offset;
                for (int j = 0; j < count; j++)
                {
                    cursors[j] = starts[j];
                    starts[j + 1] += starts[j];
                }
                offset = starts[count];
                if (previousEnd != offset) reuse = false;
                for (int i = 0; i < length; i++)
                {
                    int first = ranges[i] & 255, last = ranges[i] >> 8;
                    _indices[cursors[first]++] = (ushort)i;
                    if (last != first) _indices[cursors[last]++] = (ushort)i;
                }
            }
            _circleLayout = layout;
            return true;
        }

        public ReadOnlySpan<ushort> Items(int command, int band)
        {
            int slot = command * _stride + band;
            return _indices.AsSpan(_starts[slot], _starts[slot + 1] - _starts[slot]);
        }
    }

    BatchPlan? _batchPlan, _scheduledBatch;
    int _jobIndex;

    int PlanBands(DisplayList list, PixelRect area, double scale, int fallback)
    {
        if (scale != 1 || area != _window || _activeCurve is not null ||
            list.CommandCount > 65536 || list.CommandBytes.Length is < 1024 or > 2097152 || _visualSlots is not null)
            return SplitBands(area, fallback);
        int limit = Math.Min(fallback, MaxThreads);
        int capacity = AutoSchedule ? Math.Max(MaxColumnBands, limit) : limit;
        if (_bands.Length < capacity) _bands = new PixelRect[capacity];
        var plan = _batchPlan ??= new BatchPlan();
        int n = plan.Prepare(this, list, area, limit, _bands);
        if (n == 0) return SplitBands(area, fallback);
        if (plan.HasOutlines) n = SplitBands(area, n);
        if (n > 1)
        {
            _scheduledBatch = plan;
            ReusedCircleCommands = plan.ReusedCircleCommands;
        }
        return n;
    }
}
