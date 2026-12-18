using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using static AwAUI.WebView.Linux.Interop.WpeNative;

namespace AwAUI.WebView.Linux;

internal static unsafe partial class WpeDisplay
{
    [StructLayout(LayoutKind.Sequential)]
    struct ObserverClass
    {
        public delegate* unmanaged[Cdecl]<IntPtr, void> Start;
        public delegate* unmanaged[Cdecl]<IntPtr, void> Stop;
        public delegate* unmanaged[Cdecl]<IntPtr, void> Sync;
    }

    static delegate* unmanaged[Cdecl]<IntPtr, void> s_pulse;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void InitObserver(IntPtr type, IntPtr data)
    {
        var table = (ObserverClass*)((byte*)type + s_parentSize);
        table->Start = &Start;
        table->Stop = &Stop;
        s_pulse = table->Sync;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Start(IntPtr observer) => FrameClock.Find(observer).SetActive(true);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    static void Stop(IntPtr observer) => FrameClock.Find(observer).SetActive(false);

    // WPEPlatform 要求从非 UI 线程通知 WebKit。仅在有观察者时调度动画，
    // 同一刷新率复用一个时钟，不持有窗口或视图。实际呈现仍由 wl_surface.frame 节流。
    sealed class FrameClock
    {
        static readonly Dictionary<int, FrameClock> s_clocks = new();
        static readonly ConcurrentDictionary<IntPtr, FrameClock> s_handles = new();

        readonly object _gate = new();
        readonly Timer _timer;
        readonly long _period;
        long _next;
        bool _active, _dispatching;

        internal readonly IntPtr Handle;

        internal static FrameClock Get(int hz)
        {
            if (!s_clocks.TryGetValue(hz, out var clock))
            {
                clock = new FrameClock(hz);
                s_clocks.Add(hz, clock);
                s_handles[clock.Handle] = clock;
            }
            return clock;
        }

        internal static FrameClock Find(IntPtr observer) => s_handles[observer];

        FrameClock(int hz)
        {
            Handle = g_object_new_with_properties(s_observerType, 0, null, null);
            _period = Stopwatch.Frequency / hz;
            _timer = new Timer(static state => ((FrameClock)state!).Tick(), this, Timeout.Infinite, Timeout.Infinite);
        }

        internal void SetActive(bool active)
        {
            lock (_gate)
            {
                if (_active == active) return;
                _active = active;
                _next = Stopwatch.GetTimestamp();
                if (!_dispatching) _timer.Change(active ? 0 : Timeout.Infinite, Timeout.Infinite);
            }
        }

        void Tick()
        {
            lock (_gate)
            {
                if (!_active || _dispatching) return;
                _dispatching = true;
            }

            // WPE 在回调内可以移除最后一个观察者。不可持锁调用原生代码。
            s_pulse(Handle);

            lock (_gate)
            {
                _dispatching = false;
                if (!_active) return;
                long now = Stopwatch.GetTimestamp();
                _next += _period;
                if (_next <= now) _next = now + _period;
                long delay = (_next - now) * 1000 / Stopwatch.Frequency;
                _timer.Change(Math.Max(delay, 1), Timeout.Infinite);
            }
        }
    }
}
