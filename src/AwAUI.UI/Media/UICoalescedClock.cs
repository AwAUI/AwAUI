using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace AwAUI.UI;

/// <summary>
/// Coalesces continuous animation and streaming ticks across components mounted on the same <see cref="UIRoot"/>
/// onto a single synchronized <see cref="UIClock"/> schedule. Prevents N concurrent spinners, markdown streams,
/// and reveal animations from waking the UI thread at staggered timestamps and saturating full-window repaints.
/// Automatically adapts cadence under high concurrent stream counts (30 Hz / 25 Hz / 20 Hz).
/// </summary>
public static class UICoalescedClock
{
    static readonly TimeSpan s_normalInterval = TimeSpan.FromMilliseconds(33);
    static readonly TimeSpan s_mediumLoadInterval = TimeSpan.FromMilliseconds(40);
    static readonly TimeSpan s_heavyLoadInterval = TimeSpan.FromMilliseconds(50);

    static readonly ConditionalWeakTable<UIRoot, RootHub> s_hubs = new();

    /// <summary>Returns the number of currently active stream-load subscribers/pending ticks on <paramref name="root"/>.</summary>
    public static int GetActiveStreamCount(UIRoot? root)
    {
        if (root is null)
        {
            return 0;
        }
        return s_hubs.TryGetValue(root, out var hub) ? hub.ActiveStreamCount : 0;
    }

    /// <summary>
    /// Subscribes a recurring tick callback to <paramref name="root"/>'s coalesced frame hub.
    /// Dispose the returned handle to unsubscribe.
    /// </summary>
    public static IDisposable? Subscribe(UIRoot? root, Action callback, bool isStreamLoad = false)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        if (root?.Clock is null)
        {
            return null;
        }
        var hub = s_hubs.GetValue(root, static r => new RootHub(r));
        return hub.AddRecurring(callback, isStreamLoad);
    }

    /// <summary>
    /// Schedules a one-shot callback to execute on <paramref name="root"/>'s next coalesced frame tick.
    /// Dispose the returned handle before the tick fires to cancel.
    /// </summary>
    public static IDisposable? ScheduleOnce(UIRoot? root, Action callback, bool isStreamLoad = false)
    {
        if (callback is null) throw new ArgumentNullException(nameof(callback));
        if (root?.Clock is null)
        {
            return null;
        }
        var hub = s_hubs.GetValue(root, static r => new RootHub(r));
        return hub.AddOneShot(callback, isStreamLoad);
    }

    sealed class RootHub
    {
        readonly UIRoot _root;
        readonly List<Registration> _recurring = [];
        readonly List<Registration> _oneShots = [];
        readonly List<Registration> _dispatchScratch = [];
        readonly Action _tickDelegate;
        IDisposable? _timer;
        int _recurringStreamCount;
        int _oneShotStreamCount;
        int _lastActiveStreamCount;

        public RootHub(UIRoot root)
        {
            _root = root;
            _tickDelegate = OnTick;
        }

        public int ActiveStreamCount => Math.Max(_recurringStreamCount + _oneShotStreamCount, _lastActiveStreamCount);

        public IDisposable AddRecurring(Action callback, bool isStreamLoad)
        {
            var reg = new Registration(this, callback, isOneShot: false, isStreamLoad);
            _recurring.Add(reg);
            if (isStreamLoad)
            {
                _recurringStreamCount++;
            }
            EnsureScheduled();
            return reg;
        }

        public IDisposable AddOneShot(Action callback, bool isStreamLoad)
        {
            var reg = new Registration(this, callback, isOneShot: true, isStreamLoad);
            _oneShots.Add(reg);
            if (isStreamLoad)
            {
                _oneShotStreamCount++;
            }
            EnsureScheduled();
            return reg;
        }

        void Remove(Registration reg)
        {
            if (reg.IsOneShot)
            {
                if (_oneShots.Remove(reg) && reg.IsStreamLoad && _oneShotStreamCount > 0)
                {
                    _oneShotStreamCount--;
                }
            }
            else
            {
                if (_recurring.Remove(reg) && reg.IsStreamLoad && _recurringStreamCount > 0)
                {
                    _recurringStreamCount--;
                }
            }

            if (_recurring.Count == 0 && _oneShots.Count == 0)
            {
                _timer?.Dispose();
                _timer = null;
                _lastActiveStreamCount = 0;
            }
        }

        TimeSpan ResolveInterval()
        {
            var streams = ActiveStreamCount;
            if (streams >= 6)
            {
                return s_heavyLoadInterval;
            }
            if (streams >= 3)
            {
                return s_mediumLoadInterval;
            }
            return s_normalInterval;
        }

        void EnsureScheduled()
        {
            if (_timer is not null)
            {
                return;
            }
            if (_root.Clock is not { } clock)
            {
                return;
            }
            _timer = clock.Schedule(ResolveInterval(), _tickDelegate);
        }

        void OnTick()
        {
            _timer = null;
            _lastActiveStreamCount = _recurringStreamCount + _oneShotStreamCount;

            _dispatchScratch.Clear();
            for (var i = 0; i < _oneShots.Count; i++)
            {
                var reg = _oneShots[i];
                if (!reg.Cancelled)
                {
                    reg.Consumed = true;
                    _dispatchScratch.Add(reg);
                }
            }
            _oneShots.Clear();
            _oneShotStreamCount = 0;

            for (var i = 0; i < _recurring.Count; i++)
            {
                var reg = _recurring[i];
                if (!reg.Cancelled)
                {
                    _dispatchScratch.Add(reg);
                }
            }

            for (var i = 0; i < _dispatchScratch.Count; i++)
            {
                var reg = _dispatchScratch[i];
                if (!reg.Cancelled)
                {
                    reg.Callback();
                }
            }
            _dispatchScratch.Clear();

            // Decay cached stream count once no stream callbacks re-armed during this frame
            if (_recurringStreamCount + _oneShotStreamCount == 0)
            {
                _lastActiveStreamCount = 0;
            }

            if (_recurring.Count > 0 || _oneShots.Count > 0)
            {
                EnsureScheduled();
            }
        }

        sealed class Registration(RootHub hub, Action callback, bool isOneShot, bool isStreamLoad) : IDisposable
        {
            public Action Callback { get; } = callback;
            public bool IsOneShot { get; } = isOneShot;
            public bool IsStreamLoad { get; } = isStreamLoad;
            public bool Cancelled;
            public bool Consumed;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }
                Cancelled = true;
                if (!Consumed)
                {
                    hub.Remove(this);
                }
            }

            int _disposed;
        }
    }
}
