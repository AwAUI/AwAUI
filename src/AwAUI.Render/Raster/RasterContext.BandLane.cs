using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace AwAUI.Render.Raster;

internal sealed partial class RasterContext
{
    // Shared by all targets. A lane holds at most one pending job; never put a
    // renderer behind an unbounded queue. The submitting thread also drains
    // bands, so a busy lane can decline work without blocking another target.
    sealed class BandLane
    {
        internal static int ActiveTargets, PendingRetries;
        internal static long PriorityUntil;
        const int Stopped = 0, Available = 1, Reserved = 2;
        const int IdleMilliseconds = 15000;
        static readonly BandLane[] s_lanes = CreateLanes();
        readonly AutoResetEvent _wake = new(false);
        BandWorker? _pending;
        int _status;

        static BandLane[] CreateLanes()
        {
            var lanes = new BandLane[SoftwareRenderBackend.MaxAutoRasterThreads - 1];
            for (int i = 0; i < lanes.Length; i++) lanes[i] = new BandLane();
            return lanes;
        }

        // Advisory only: TryQueue remains the atomic claim. Avoid constructing
        // a worker frame or exchanging its state for an already busy lane.
        public static uint AvailableMask(int requested)
        {
            uint mask = 0;
            for (int i = 0; i < requested; i++)
                if (Volatile.Read(ref s_lanes[i]._status) != Reserved) mask |= 1u << i;
            return mask;
        }

        public static bool TryQueue(BandWorker job, int index)
        {
            // Keep explicit thread counts above the automatic limit on the
            // runtime pool rather than creating arbitrarily many threads.
            if (index >= s_lanes.Length)
                return ThreadPool.UnsafeQueueUserWorkItem(job, preferLocal: false);
            var lane = s_lanes[index];
            int old = Interlocked.CompareExchange(ref lane._status, Reserved, Available);
            if (old == Reserved) return false;
            if (old == Stopped && Interlocked.CompareExchange(ref lane._status, Reserved, Stopped) != Stopped)
                return false;
            lane._pending = job;
            if (old == Available)
            {
                lane._wake.Set();
                return true;
            }
            try
            {
                // NetWasm resolves this method even though browser rasterization is serial.
                // Start without retaining the submitting thread's execution context on a shared lane.
                var thread = new Thread(lane.Run) { IsBackground = true, Name = "AwAUI raster" };
                using (ExecutionContext.SuppressFlow()) thread.Start();
                return true;
            }
            catch
            {
                lane._pending = null;
                Volatile.Write(ref lane._status, Stopped);
                throw;
            }
        }

        void Run()
        {
            while (true)
            {
                Dispatch();
                // If a submitter won the timeout race it will signal _wake.
                // Consume that signal before reading its job, even on timeout.
                while (!_wake.WaitOne(IdleMilliseconds))
                    if (Interlocked.CompareExchange(ref _status, Stopped, Available) == Available) return;
            }
        }

        // Keep all references to the renderer off the sleeping thread's stack.
        [MethodImpl(MethodImplOptions.NoInlining)]
        void Dispatch()
        {
            var job = _pending!;
            _pending = null;
            // Never put a short column job behind another bitmap's raster.
            // Busy lanes decline immediately, so unclaimed work stays visible
            // to the caller and all other idle helpers.
            try { job.Execute(); }
            finally { Volatile.Write(ref _status, Available); }
        }
    }
}
