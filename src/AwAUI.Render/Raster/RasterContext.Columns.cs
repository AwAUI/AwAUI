using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    sealed partial class BatchPlan
    {
        // Each slot either describes a contiguous range of the input, or an
        // offset into the stable ordinal table (for overlapping, unsorted bars).
        readonly record struct Column(int Start, int Length, bool Indirect);
        Column[] _columns = [];
        bool _columnsActive;
        public bool IndexedColumns => _columnsActive;

        int SplitColumns(RasterContext owner, PixelRect area, int count, int bars, Span<PixelRect> bands)
        {
            if (bars > 0 && owner.AutoSchedule)
            {
                int factor = owner._pressure.Plan(area, bars, count);
                ThreadLimit = count;
                count = Math.Min(Math.Min(MaxBands, count * factor), Math.Min(bars / 64, area.Width / 64));
            }
            int left = area.X;
            for (int i = 1; i <= count; i++)
            {
                int right = i == count ? area.Right : AlignRow(area.X + (int)((long)area.Width * i / count));
                bands[i - 1] = PixelRect.FromLTRB(left, area.Y, right, area.Bottom);
                left = right;
            }
            return count;
        }

        // Alternating paints (e.g. stacked columns) prevent FillRects batching.
        // Only accept a flat, ordered suffix of fixed-size solid commands. Keep
        // byte offsets, never a reference into a previous frame's reusable list.
        [StructLayout(LayoutKind.Sequential)]
        readonly struct StackEntry
        {
            public readonly CommandHeader Header;
            public readonly FillRectCmd Fill;
        }

        [InlineArray(MaxBands)]
        struct StackRanges { Column _first; }
        StackRanges _ranges;
        int _stackOffset;
        public int StackStart { get; private set; } = -1;

        int PrepareStack(RasterContext owner, DisplayList list, PixelRect area, int limit, Span<PixelRect> bands)
        {
            var reader = list.GetReader();
            int offset = 0;
            prefix: while (reader.MoveNext())
            {
                switch (reader.Op)
                {
                    case DrawOp.FillRect: break prefix;
                    case DrawOp.DrawLines:
                        if (!reader.Read<DrawPolylineCmd>().Paint.IsSolid) return 0;
                        HasGrid = true;
                        offset += 4 + reader.Payload.Length;
                        break;
                    default: return 0;
                }
            }
            if (reader.Op != DrawOp.FillRect || reader.Index > 16) return 0;
            var bytes = list.CommandBytes[offset..];
            int size = Unsafe.SizeOf<StackEntry>();
            var entries = MemoryMarshal.Cast<byte, StackEntry>(bytes);
            if (entries.Length != list.CommandCount - reader.Index || bytes.Length % size != 0) return 0;
            float left = float.NegativeInfinity, right = left;
            foreach (ref readonly var entry in entries)
            {
                ref readonly var rect = ref entry.Fill.Rect;
                if (entry.Header.Op != DrawOp.FillRect || entry.Header.Size4 * 4 != size || !entry.Fill.Paint.IsSolid ||
                    !rect.IsFinite || rect.Width < 0 || !float.IsFinite(rect.Right) || rect.X < left || rect.Right < right)
                    return 0;
                left = rect.X;
                right = rect.Right;
            }
            int count = Math.Min(Math.Min(limit, MaxBands), area.Width / 64);
            if (count <= 1) return 0;
            count = SplitColumns(owner, area, count, entries.Length, bands);
            int lo = 0, hi = 0;
            for (int j = 0; j < count; j++)
            {
                while (lo < entries.Length && entries[lo].Fill.Rect.Right <= bands[j].X) lo++;
                hi = Math.Max(lo, hi);
                while (hi < entries.Length && entries[hi].Fill.Rect.X < bands[j].Right) hi++;
                _ranges[j] = new Column(lo, hi - lo, false);
            }
            _stackOffset = offset;
            StackStart = reader.Index;
            _columnsActive = true;
            return count;
        }

        public void ReplayStack(RasterContext context, DisplayList list)
        {
            var range = _ranges[context._jobIndex];
            var entries = MemoryMarshal.Cast<byte, StackEntry>(list.CommandBytes[_stackOffset..]);
            // The outer replay loop already charged one command. Account for
            // culled entries too; visible entries retain the per-draw work guard.
            int skipped = entries.Length - Math.Max(1, range.Length);
            context._frameCommands += skipped;
            context._commandBudget -= skipped;
            for (int i = 0; i < range.Length; i++)
            {
                if (i > 0)
                {
                    context._frameCommands++;
                    if (!context.ConsumeDrawBudget()) return;
                }
                ref readonly var e = ref entries[range.Start + i];
                context.FillRect(e.Fill.Rect, e.Fill.Paint, null, (e.Header.Flags & DrawFlags.AntiAlias) != 0);
            }
        }

        public ReadOnlySpan<ushort> SelectColumn(int command, int band, out int start, out int length)
        {
            var range = _columns[command * _stride + band];
            length = range.Length;
            start = range.Indirect ? 0 : range.Start;
            return range.Indirect ? _indices.AsSpan(range.Start, length) : default;
        }

        bool IndexColumns(DisplayList list, ReadOnlySpan<PixelRect> bands, int total)
        {
            _stride = bands.Length;
            // Reserve all legal cuts on the first frame. A change in worker
            // pressure must not allocate another table in a warmed scene.
            int slots = list.CommandCount * MaxBands;
            if (_columns.Length < slots) _columns = new Column[Math.Max(slots, 64)];
            int offset = 0;
            var reader = list.GetReader();
            while (reader.MoveNext())
            {
                if (reader.Op != DrawOp.FillRects) continue;
                var rects = reader.GetRects();
                var slotsForCommand = _columns.AsSpan(reader.Index * _stride, _stride);
                bool ordered = true;
                float left = float.NegativeInfinity, right = left;
                foreach (ref readonly var rect in rects)
                {
                    if (!rect.IsFinite || rect.Width < 0 || !float.IsFinite(rect.Right)) return false;
                    ordered &= rect.X >= left && rect.Right >= right;
                    left = rect.X;
                    right = rect.Right;
                }
                if (ordered)
                {
                    // Both edges are monotonic. A bar straddling a cut belongs
                    // to both ranges, including subpixel overhangs.
                    int lo = 0, hi = 0;
                    for (int j = 0; j < bands.Length; j++)
                    {
                        while (lo < rects.Length && rects[lo].Right <= bands[j].X) lo++;
                        hi = Math.Max(lo, hi);
                        while (hi < rects.Length && rects[hi].X < bands[j].Right) hi++;
                        slotsForCommand[j] = new Column(lo, hi - lo, false);
                    }
                }
                else if (!ScatterColumns(rects, bands, slotsForCommand, total, ref offset)) return false;
            }
            return true;
        }

        bool ScatterColumns(ReadOnlySpan<Rect> rects, ReadOnlySpan<PixelRect> bands, Span<Column> columns,
            int total, ref int offset)
        {
            // Bound the table even for pathological input. Wider overlaps fall
            // back to the ordinary clipped replay for the entire frame.
            if (_indices.Length < total * 2) _indices = new ushort[total * 2];
            Span<int> cursors = stackalloc int[MaxBands];
            cursors.Clear();
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < rects.Length; i++)
                {
                    ref readonly var rect = ref rects[i];
                    for (int j = 0; j < bands.Length && bands[j].X < rect.Right; j++)
                    {
                        if (rect.X >= bands[j].Right) continue;
                        if (pass == 0) cursors[j]++;
                        else _indices[cursors[j]++] = (ushort)i;
                    }
                }
                if (pass != 0) break;
                for (int j = 0; j < bands.Length; j++)
                {
                    int length = cursors[j];
                    columns[j] = new Column(offset, length, true);
                    cursors[j] = offset;
                    offset += length;
                }
                if (offset > 2 * total) return false;
            }
            return true;
        }
    }
}
