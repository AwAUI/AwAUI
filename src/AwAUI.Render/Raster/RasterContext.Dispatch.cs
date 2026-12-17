using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    internal bool AutoSchedule { get; set; }
    DispatchHistory _dispatch;
    ColumnPressure _pressure;
    bool _measureDispatch;
    internal long LastJoinTicks { get; private set; }
    internal long LastQueueTicks { get; private set; }
    internal int ReusedCircleCommands { get; private set; }

    internal int LastHelpers { get; private set; }
    internal long LastTailTicks { get; private set; }

    // Each band has exactly one writer. Read only after joining every worker;
    // a rejected or cancelled job never contributes a timestamp.
    const int MaxColumnBands = 16;
    [InlineArray(MaxColumnBands)]
    struct BandTimes { BandTime _first; }
    readonly record struct BandTime(long Duration, long Finished);
    BandTimes _times;

    // Completion times include the caller. When the first productive lane
    // drains, every band has already been claimed. Sum only the outstanding
    // portion of each remaining band, not its entire execution time.
    void ObserveColumns(long elapsed, long waited, long firstDone)
    {
        long work = 0, remaining = 0, last = firstDone;
        _pressure.BeginOrder(_bandCount);
        for (int i = 0; i < _bandCount; i++)
        {
            var t = _times[i];
            work += t.Duration;
            _pressure.Rank(i, t.Duration);
            last = Math.Max(last, t.Finished);
            if (t.Finished > firstDone) remaining += Math.Min(t.Duration, t.Finished - firstDone);
        }
        LastTailTicks = last - firstDone;
        _pressure.Observe(elapsed, waited, LastTailTicks, remaining, work);
    }

    internal struct ColumnPressure
    {
        [InlineArray(MaxColumnBands)]
        struct Costs { long _first; }
        [InlineArray(MaxColumnBands)]
        struct Order { byte _first; }
        Costs _cost;
        Order _order;
        int _count;
        int _width, _height, _bars, _threads;

        // Strips never overlap; launching the expensive ones first doesn't
        // change compositing. Only transfer predictions between equal cuts.
        public readonly int Job(int slot, int count) => _count == count ? _order[slot] : slot;

        public void BeginOrder(int count)
        {
            if (_count == count) return;
            _count = count;
            _cost = default;
        }

        public void Rank(int index, long ticks)
        {
            long old = _cost[index];
            // Bound the impact of a single preemption; follow moving stacks
            // without reordering the queue on every small timing fluctuation.
            long value = old == 0 ? ticks : (3 * old + Math.Min(2 * old, ticks)) / 4;
            _cost[index] = value;
            int j = index;
            while (j > 0 && _cost[_order[j - 1]] < value)
            {
                _order[j] = _order[j - 1];
                j--;
            }
            _order[j] = (byte)index;
        }
        int _samples, _busy, _quiet, _factor, _stalls, _backoff;

        // A helper that is descheduled mid-band cannot be cancelled. After
        // repeated long joins drain the columns locally for a short cooldown,
        // then probe parallel work again. Do not sample the local-only frames.
        public bool Cooldown()
        {
            if (_backoff == 0) return false;
            _backoff--;
            return true;
        }

        public int Plan(PixelRect area, int bars, int threads)
        {
            if (_width != area.Width || _height != area.Height || _bars != bars || _threads != threads)
            {
                this = default;
                _width = area.Width;
                _height = area.Height;
                _bars = bars;
                _threads = threads;
                _factor = 1;
            }
            return _factor;
        }

        public void Observe(long elapsed, long join, long tail, long remaining, long work)
        {
            if (elapsed <= 0) return;
            // A short queue delay can hide an expensive last band. Conversely a
            // late helper that claimed nothing must not change the next plan.
            if (tail > elapsed / 3 || tail > elapsed / 6 && remaining > work / 10) _busy++;
            if (join > elapsed / 3 && join > Stopwatch.Frequency / 2000 && tail > elapsed / 3) _stalls++;
            if (++_samples < 8) return;
            if (_stalls >= 2)
            {
                _backoff = 24;
                _factor = 1;
                _quiet = 0;
            }
            else if (_busy >= 3)
            {
                _factor = Math.Min(3, _factor + 1);
                _quiet = 0;
            }
            else if (_busy <= 1 && ++_quiet >= 4)
            {
                _factor = Math.Max(1, _factor - 1);
                _quiet = 0;
            }
            else if (_busy > 1) _quiet = 0;
            _busy = _samples = _stalls = 0;
        }
    }

    // One history per target, only for repeated full-frame batch plans. The
    // caller owns all samples. Helper trials and column subdivision have
    // separate histories; neither changes explicit worker settings.
    internal struct DispatchHistory
    {
        [InlineArray(9)]
        struct Window { long _element; }

        Window _samples;
        int _maximum, _preferred, _trial, _used, _hold;
        long _key, _typical;
        bool _tryMore;

        public int Select(long key, int maximum)
        {
            if (_key != key || _maximum != maximum)
            {
                _key = key;
                _maximum = _preferred = maximum;
                _trial = _used = _hold = 0;
                _typical = 0;
                _tryMore = false;
            }
            return _trial > 0 ? _trial : _preferred;
        }

        public void Observe(long ticks)
        {
            _samples[_used++] = Math.Max(1, ticks);
            if (_used < 9) return;
            _used = 0;
            Span<long> window = _samples;
            window.Sort();
            long median = window[4];
            // Blend a bounded tail sample into the score; a single preemption
            // or first-use cache miss must not drive the decision.
            long score = median + (Math.Min(window[7], median * 2) - median) / 4;
            if (_trial > 0)
            {
                if (score < _typical - _typical / 12)
                {
                    _preferred = _trial;
                    _typical = score;
                    _hold = 1;
                }
                else
                {
                    _tryMore = _trial < _preferred;
                    _hold = 48;
                }
                _trial = 0;
                return;
            }
            bool changed = _typical != 0 && (score > _typical * 2 || score < _typical / 2);
            _typical = _typical == 0 || changed ? score : (_typical * 3 + score) / 4;
            // Dropping a lane on a short frame can force a second full wave
            // of work for nine frames. Keep the cap until the robust score
            // rises, and restore a previously removed lane without probing.
            if (score < Stopwatch.Frequency / 1000)
            {
                _preferred = _maximum;
                _tryMore = false;
                _hold = 0;
                return;
            }
            if (!changed && _hold > 0) { _hold--; return; }
            // Try one fewer helper, or restore concurrency when the workload
            // grows. Never enqueue more helpers than the plan can use.
            bool increase = _preferred < _maximum && (changed || _tryMore || _preferred == 1);
            _trial = increase ? _preferred + 1 : _preferred - 1;
            _tryMore = false;
        }
    }
}
