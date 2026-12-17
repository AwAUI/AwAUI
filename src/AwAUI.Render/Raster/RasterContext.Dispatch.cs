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
    HelperAdmission _admission;
    internal int LastAdmittedHelpers { get; private set; }

    // Owned by the submitting target. One isolated delay does not suppress
    // parallelism. Probe again after a bounded number of shared-lane frames.
    internal struct HelperAdmission
    {
        long _key;
        int _pressure, _hold;

        public int Select(long key, int requested, int ready)
        {
            if (_key != key) { this = default; _key = key; }
            if (ready < requested) Penalize();
            else if (_pressure > 0) _pressure--;
            int available = Math.Min(requested, ready);
            if (_hold == 0) return available;
            _hold--;
            return Math.Min(available, 1);
        }

        public void Observe(int admitted, int useful, long elapsed, long waited, long queue)
        {
            if (admitted == 0) return;
            if (useful == 0 || elapsed > Stopwatch.Frequency / 2000 && waited > elapsed / 3 &&
                (queue > elapsed / 4 || waited > Stopwatch.Frequency / 2000)) Penalize();
        }

        void Penalize()
        {
            if ((_pressure += 2) < 6) return;
            _pressure = 0;
            _hold = 8;
        }
    }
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
        long _typicalWork, _firstStrip;
        int _misses;

        // Only retry a declined lane when the submitting thread itself is
        // falling behind. A normal first strip leaves too little work to
        // amortize a wakeup on a slower core. Bound individual outliers.
        public bool ShouldRetry(long elapsed)
        {
            long typical = _firstStrip;
            _firstStrip = typical == 0 ? elapsed :
                (7 * typical + Math.Min(elapsed, typical * 2)) / 8;
            // At most one periodic probe per four missed submissions.
            // A slow strip gets an immediate probe regardless of cadence.
            if (++_misses < 4 && (typical == 0 || elapsed <= typical + typical / 2)) return false;
            _misses = 0;
            return true;
        }

        // Every extra column replays the grid and consumes another dispatch.
        // Admit only complete waves. Keep a stealable second wave for
        // uneven columns, but never three waves on a sub-millisecond job.
        public readonly int LimitWaves(int requested)
        {
            if (requested <= 1 || _typicalWork == 0 || _threads <= 0) return 1;
            if (_typicalWork < Stopwatch.Frequency / 1000) requested = Math.Min(requested, 2);
            long wave = Math.Max(1, Stopwatch.Frequency / 25000) * _threads;
            return (int)Math.Clamp(_typicalWork / wave, 1, requested);
        }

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
            if (work > 0)
            {
                // A single descheduled lane must not double next frame's jobs.
                _typicalWork = _typicalWork == 0 ? work :
                    (_typicalWork * 3 + Math.Min(work, _typicalWork * 2)) / 4;
            }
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
        int _skip;

        // Once a full timing window is short, sample one frame in four.
        // Lane availability is still checked on every frame.
        public void ResumeSampling() => _skip = 0;

        public bool SkipSample()
        {
            if (_skip == 0) return false;
            _skip--;
            return true;
        }

        public int Select(long key, int maximum)
        {
            if (_key != key || _maximum != maximum)
            {
                _key = key;
                _maximum = _preferred = maximum;
                _trial = _used = _hold = _skip = 0;
                _typical = 0;
                _tryMore = false;
            }
            return _trial > 0 ? _trial : _preferred;
        }

        public void Observe(long ticks)
        {
            _skip = ticks < Stopwatch.Frequency / 2000 && _typical is > 0 &&
                _typical < Stopwatch.Frequency / 2000 && _trial == 0 ? 3 : 0;
            _samples[_used++] = Math.Max(1, ticks);
            if (_used < 9) return;
            _used = 0;
            Span<long> window = _samples;
            // The first valid window can arrive long after warmup if all lanes
            // were busy. Avoid a lazy generic comparer for just nine samples.
            for (int i = 1; i < window.Length; i++)
            {
                long value = window[i];
                int j = i;
                while (j > 0 && window[j - 1] > value)
                {
                    window[j] = window[j - 1];
                    j--;
                }
                window[j] = value;
            }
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
