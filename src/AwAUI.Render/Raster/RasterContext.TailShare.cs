using System;
using System.Diagnostics;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // Ticks per viewport. Update the model on the owner only after Join.
    internal struct StripRates
    {
        long _owner, _helper, _queue;
        int _slow;

        // Only aligned pixels in the unpainted interval can change hands.
        public static int Reserve(int width) => width / 12 / BandRowAlign * BandRowAlign;

        public void Observe(long owner, long helper, long queue, long wait)
        {
            if (owner <= 0 || helper <= 0) return;
            _owner = Smooth(_owner, owner);
            _helper = Smooth(_helper, helper);
            _queue = (3 * _queue + Math.Min(queue, _owner)) / 4;
            if (wait > owner / 8) _slow = 4;
            else if (_slow > 0) _slow--;
        }

        static long Smooth(long previous, long sample) => previous == 0 ? sample :
            (previous * 3 + Math.Clamp(sample, previous / 2, previous * 2)) / 4;

        public readonly int Initial(int width)
        {
            int desired = width / 5;
            if (_owner != 0)
            {
                long fair = (_owner - _queue) * width / (_owner + _helper);
                desired = (int)Math.Clamp(fair - width / 16, width / 6, width * 9 / 32);
            }
            // Align the cut, not the width: the viewport need not be aligned.
            int seam = (width - desired + BandRowAlign - 1) / BandRowAlign * BandRowAlign;
            return width - seam;
        }

        // Balance the predicted finish of both lanes. The helper has
        // completed its first piece, so its actual start delay is included.
        public readonly int Offer(int width, int first, long helperCost, long elapsed, long margin, long current = 0)
        {
            if (_owner <= 0 || helperCost <= 0 || _slow != 0) return 0;
            long owner = current > 0 ? Smooth(_owner, current) : _owner;
            long ownerLeft = owner * (width - first) / width - elapsed - margin;
            if (ownerLeft <= 0) return 0;
            long extra = Math.Min(Reserve(width), ownerLeft * width / (owner + helperCost));
            int pixels = (int)extra / BandRowAlign * BandRowAlign;
            return pixels >= 32 ? pixels : 0;
        }
    }

    // One CAS owns precisely one slice. Only the caller consumes from the
    // left. The helper takes the rightmost slice just before it paints it.
    // No private pending queue: a stalled helper cannot pin the rest.
    internal struct StripQueue
    {
        int _ends;
        public void Reset(int left, int right) => _ends = left | (right << 16);
        public readonly int Remaining
        {
            get
            {
                int ends = Volatile.Read(in _ends);
                return (ends >> 16) - (ends & 65535);
            }
        }

        public bool Take(bool owner, int wanted, out int from, out int to)
        {
            int ends = Volatile.Read(ref _ends);
            while (true)
            {
                int left = ends & 65535, right = ends >> 16;
                from = left;
                to = right;
                if (left == right || wanted <= 0) return false;
                if (owner) to = Math.Min(right, left + wanted);
                else from = Math.Max(left, right - wanted);
                int next = owner ? to | (right << 16) : left | (from << 16);
                int seen = Interlocked.CompareExchange(ref _ends, next, ends);
                if (seen == ends) return true;
                ends = seen;
            }
        }
    }

    StripRates _rates;
    StripQueue _remaining;
    long _rateKey, _ownerSample, _helperSample;
    int _initial;
    bool _trackPair;
    RasterContext? _pairOwner;
    long _backgroundReady;
    internal int LastExtraClaims { get; private set; }
    internal int LastCallerRecovery { get; private set; }
    internal int LastSharedWidth { get; private set; }

    void PrepareShare(long key, bool local)
    {
        if (_rateKey != key)
        {
            _rates = default;
            _rateKey = key;
        }
        _initial = local ? 0 : _rates.Initial(_window.Width);
        _trackPair = true;
        _backgroundReady = 0;
        _remaining.Reset(Prefix(_window.Width), _window.Width - _initial);
        _ownerSample = _helperSample = 0;
    }

    void FinishShare(long queue, long wait) => _rates.Observe(_ownerSample, _helperSample, queue, wait);

    long DrainPair(RasterContext context)
    {
        bool owner = ReferenceEquals(this, context);
        int seam = _window.Right - _initial;
        if (!owner && Interlocked.CompareExchange(ref _nextBand, 1, 0) != 0) return 0;
        context._pairOwner = this;
        try
        {
            var area = owner ? PixelRect.FromLTRB(0, 0, seam, _window.Bottom)
                             : PixelRect.FromLTRB(seam, 0, _window.Right, _window.Bottom);
            context.RenderArea(_bandList, _bandTarget, _bandScale, area, _bandClear);
            if (owner && _initial != 0 && Interlocked.CompareExchange(ref _nextBand, 1, 0) == 0)
            {
                // Helper declined or had not started yet. The caller owns
                // this complete interval, including its background.
                context.RenderArea(_bandList, _bandTarget, _bandScale,
                    PixelRect.FromLTRB(seam, 0, _window.Right, _window.Bottom), _bandClear);
            }
            return Stopwatch.GetTimestamp();
        }
        finally { context._pairOwner = null; }
    }

    // The validated suffix is either flat ordered stack commands or AA
    // solid SrcOver rectangle batches.
    // Copy the ref-struct cursor on the stack. The second pass starts at
    // the first bar, never at the clear or the grid.
    static int Prefix(int width) => AlignRow(width * 9 / 16);

    void DrawSharedBars(RasterContext context, scoped DisplayListReader bars)
    {
        var area = context._areaClip.Bounds;
        int width = _window.Width;
        // A full area with no worker is drawn once, without four grid walks.
        if (_initial == 0)
        {
            context.DrawBarRange(bars, 0, width, true);
            return;
        }
        if (area.X == 0)
        {
            int prefix = Prefix(width);
            long begin = Stopwatch.GetTimestamp();
            Volatile.Write(ref _backgroundReady, begin);
            context.DrawBarRange(bars, 0, prefix, true);
            int done = prefix;
            while (!context._budgetReported)
            {
                Volatile.Write(ref _ownerSample, (Stopwatch.GetTimestamp() - begin) * width / done);
                int left = _remaining.Remaining;
                if (left == 0) break;
                // If the helper is still on its initial strip, do useful work
                // and leave one opportunity to share before taking the tail.
                int count = left > StripRates.Reserve(width) ? left - StripRates.Reserve(width) : left;
                if (!_remaining.Take(true, count, out int from, out int to)) break;
                if (Volatile.Read(ref _helperSample) != 0) LastCallerRecovery += to - from;
                context.DrawBarRange(bars, from, to, false);
                done += to - from;
            }
            return;
        }
        long start = Stopwatch.GetTimestamp();
        context.DrawBarRange(bars, area.X, area.Right, true);
        if (ReferenceEquals(context, this) || context._budgetReported) return;
        int painted = area.Width;
        while (!context._budgetReported)
        {
            long finished = Stopwatch.GetTimestamp();
            long cost = (finished - start) * width / painted;
            Volatile.Write(ref _helperSample, cost);
            long ready = Volatile.Read(ref _backgroundReady);
            if (ready == 0 || finished < ready || _remaining.Remaining == 0) break;
            int offer = _rates.Offer(width, painted, cost, finished - ready, Stopwatch.Frequency / 50000,
                Volatile.Read(ref _ownerSample));
            // Never irrevocably assign the whole forecast to a worker.
            // Recheck its measured speed and backlog after every small slice.
            offer = Math.Min(offer, (width / 6 - LastSharedWidth) / BandRowAlign * BandRowAlign);
            if (!_remaining.Take(false, offer, out int from, out int to)) break;
            context.DrawBarRange(bars, from, to, false);
            painted += to - from;
            LastSharedWidth += to - from;
            LastExtraClaims++;
        }
    }

    void DrawBarRange(scoped DisplayListReader bars, int from, int to, bool firstPaid)
    {
        var clip = PixelRect.FromLTRB(from, 0, to, _window.Bottom);
        _areaClip.Reset(clip);
        do
        {
            if (!firstPaid)
            {
                _frameCommands++;
                if (!ConsumeDrawBudget()) return;
            }
            if (_scheduledBatch is { StackStart: >= 0 } stack)
            {
                stack.ReplayStack(this, _pairOwner!._bandList, clipped: true);
                return;
            }
            firstPaid = false;
            var rects = bars.GetRects();
            int start = 0, length = rects.Length;
            if (_commandBudget >= rects.Length)
            {
                BatchPlan.TrimColumn(rects, clip, ref start, ref length);
                _commandBudget -= rects.Length - Math.Max(1, length);
            }
            if (length != 0 && !FillRectBatch(rects.Slice(start, length), bars.Read<FillBatchCmd>().Paint, default)) return;
        } while (bars.MoveNext());
    }
}
