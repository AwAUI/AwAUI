using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using AwAUI.Render;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

// Run in a separate process per engine and thread count. Do not interleave
// versions here: GC.GetTotalAllocatedBytes includes unrelated worker threads.
internal static class ChartFrameProbe
{
    const int Warmup = 64, Samples = 25, FramesPerSample = 2;

    public static void Run(int threads, int frames = 0, string? scenario = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(threads);
        if (frames is < 0 or > 100_000) throw new ArgumentOutOfRangeException(nameof(frames));
        Console.WriteLine("scenario,threads,frames,median_ns,caller_bytes,process_bytes,rgba_sha256" +
            (frames > 0 ? ",p95_ns,p99_ns" : ""));
        int load = int.Parse(Environment.GetEnvironmentVariable("AWAUI_CHART_LOAD") ?? "0", CultureInfo.InvariantCulture);
        if (load is < 0 or > 8) throw new ArgumentOutOfRangeException(nameof(load));
        using var pressure = new RenderLoad(load);
        bool matched = false;
        foreach (var method in typeof(ChartFrameBenchmarks).GetMethods().OrderBy(m => m.Name, StringComparer.Ordinal))
        {
            if (scenario is not null && method.Name != scenario) continue;
            if (!method.IsDefined(typeof(BenchmarkAttribute), false) && scenario != nameof(ChartFrameBenchmarks.FullBars)) continue;
            matched = true;
            // Reclaim the previous scenario's targets and RGBA readback before
            // warming this one. Never force a collection during measurement.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            var chart = new ChartFrameBenchmarks { RasterThreads = threads };
            var draw = method.CreateDelegate<Action>(chart);
            chart.Setup();
            try { Measure(chart, method.Name, threads, draw, frames, pressure); }
            finally { chart.Cleanup(); }
        }
        if (!matched) throw new ArgumentException("Unknown chart scenario.", nameof(scenario));
    }

    // Separate charts continuously submit complete, real frames. Only start
    // the foreground run after all background targets have warmed their caches.
    sealed class RenderLoad : IDisposable
    {
        readonly Thread[] _threads;
        readonly CountdownEvent _ready;
        volatile bool _stop;
        int _next;
        readonly long[] _counts;
        public long Completed(int i) => Volatile.Read(ref _counts[i * 16]);
        public int Count => _threads.Length;
        Exception? _failure;

        public RenderLoad(int count)
        {
            _counts = new long[count * 16];
            _threads = new Thread[count];
            _ready = new CountdownEvent(count);
            for (int i = 0; i < count; i++)
            {
                _threads[i] = new Thread(Render) { IsBackground = true };
                _threads[i].Start();
            }
            _ready.Wait();
            if (_failure is not null) Dispose();
        }

        void Render()
        {
            bool ready = false;
            bool initialized = false;
            ChartFrameBenchmarks? chart = null;
            try
            {
                chart = new ChartFrameBenchmarks { RasterThreads = 0 };
                chart.Setup();
                initialized = true;
                for (int i = 0; i < Warmup; i++) chart.AnimatedBars();
                ready = true;
                _ready.Signal();
                int slot = (Interlocked.Increment(ref _next) - 1) * 16;
                long count = 0;
                while (!_stop)
                {
                    chart.AnimatedBars();
                    Volatile.Write(ref _counts[slot], ++count);
                }
            }
            catch (Exception e) { Interlocked.CompareExchange(ref _failure, e, null); }
            finally
            {
                if (!ready) _ready.Signal();
                if (initialized) chart!.Cleanup();
            }
        }

        public void Dispose()
        {
            _stop = true;
            foreach (var thread in _threads) thread.Join();
            _ready.Dispose();
            if (_failure is not null) throw new InvalidOperationException("Background rendering failed", _failure);
        }
    }

    // Opt-in diagnostic pass. Bind once before warmup; no reflection or
    // boxing inside the measured loop. Older A/B renderers need no new API.
    sealed class DispatchTrace
    {
        readonly Func<long> _wait, _queue;
        readonly Func<long>? _tail;
        readonly Func<int>? _helpers, _admitted, _shared;
        readonly Func<int>? _claims, _recovered, _limit;
        readonly Func<long>? _ownerCpu, _helperCpu, _ownerOff, _helperOff;
        long _ownerTime, _helperTime, _ownerLost, _helperLost;
        int _samples, _wideLimits;
        readonly int _oldLimit;
        int _sharedFrames, _extraClaims, _recoveryFrames;
        long _sharedPixels;
        readonly long[] _tails;
        readonly int[] _lanes, _accepted;
        readonly Func<int> _bands, _reused;
        readonly long[] _joins, _delays;
        readonly int[] _jobs;
        int _hits;

        public DispatchTrace(ChartFrameBenchmarks chart, int frames)
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var target = typeof(ChartFrameBenchmarks).GetField("_target", flags)!.GetValue(chart)!;
            var context = target.GetType().GetField("_context", flags)!.GetValue(target)!;
            Func<T> Bind<T>(string name) => context.GetType().GetProperty(name, flags)?.GetMethod?.CreateDelegate<Func<T>>(context)
                ?? throw new NotSupportedException($"This renderer does not provide {name}.");
            _oldLimit = target is BitmapRenderTarget bitmap ? bitmap.Bitmap.Width / 6 : int.MaxValue;
            _wait = Bind<long>("LastJoinTicks");
            _queue = Bind<long>("LastQueueTicks");
            _bands = Bind<int>("LastFrameBands");
            _reused = Bind<int>("ReusedCircleCommands");
            _tail = context.GetType().GetProperty("LastTailTicks", flags)?.GetMethod?.CreateDelegate<Func<long>>(context);
            _helpers = context.GetType().GetProperty("LastHelpers", flags)?.GetMethod?.CreateDelegate<Func<int>>(context);
            _tails = new long[frames];
            _lanes = new int[frames];
            _admitted = context.GetType().GetProperty("LastAdmittedHelpers", flags)?.GetMethod?.CreateDelegate<Func<int>>(context);
            _accepted = new int[frames];
            _shared = context.GetType().GetProperty("LastSharedWidth", flags)?.GetMethod?.CreateDelegate<Func<int>>(context);
            _claims = context.GetType().GetProperty("LastExtraClaims", flags)?.GetMethod?.CreateDelegate<Func<int>>(context);
            _recovered = context.GetType().GetProperty("LastCallerRecovery", flags)?.GetMethod?.CreateDelegate<Func<int>>(context);
            Func<long>? Optional(string property) => context.GetType().GetProperty(property, flags)?.GetMethod?.CreateDelegate<Func<long>>(context);
            _ownerCpu = Optional("LastOwnerCpuTicks");
            _helperCpu = Optional("LastHelperCpuTicks");
            _ownerOff = Optional("LastOwnerOffCpuTicks");
            _helperOff = Optional("LastHelperOffCpuTicks");
            _limit = context.GetType().GetProperty("LastExtraLimit", flags)?.GetMethod?.CreateDelegate<Func<int>>(context);
            _joins = new long[frames];
            _delays = new long[frames];
            _jobs = new int[frames];
        }

        public void Record(int i)
        {
            _joins[i] = _wait();
            _delays[i] = _queue();
            _jobs[i] = _bands();
            _hits += _reused();
            if (_limit?.Invoke() > _oldLimit) _wideLimits++;
            if (_ownerCpu?.Invoke() is > 0 and long owner && _helperCpu?.Invoke() is > 0 and long helper)
            {
                _samples++;
                _ownerTime += owner;
                _helperTime += helper;
                _ownerLost += _ownerOff!.Invoke();
                _helperLost += _helperOff!.Invoke();
            }
            _extraClaims += _claims?.Invoke() ?? 0;
            if (_recovered?.Invoke() is > 0) _recoveryFrames++;
            _tails[i] = _tail?.Invoke() ?? 0;
            _lanes[i] = _helpers?.Invoke() ?? 0;
            _accepted[i] = _admitted?.Invoke() ?? 0;
            if (_shared?.Invoke() is > 0 and int width)
            {
                _sharedFrames++;
                _sharedPixels += width;
            }
        }

        public void Report(string name)
        {
            Array.Sort(_joins);
            Array.Sort(_delays);
            Array.Sort(_tails);
            double us = 1e6 / Stopwatch.Frequency;
            int p99 = (_jobs.Length * 99 - 1) / 100;
            if (_samples > 0)
                Console.Error.WriteLine(FormattableString.Invariant($"cpu_samples={_samples} owner_cpu_us={_ownerTime * us / _samples:F2} helper_cpu_us={_helperTime * us / _samples:F2} owner_off_us={_ownerLost * us / _samples:F2} helper_off_us={_helperLost * us / _samples:F2} wider_limits={_wideLimits}"));
            string jobs = string.Join(",", _jobs.GroupBy(x => x).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"));
            string lanes = _helpers is null ? "n/a" : string.Join(",", _lanes.GroupBy(x => x).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"));
            string accepted = _admitted is null ? "n/a" : string.Join(",", _accepted.GroupBy(x => x).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"));
            Console.Error.WriteLine(FormattableString.Invariant($"{name}: bands={jobs} shared_frames={_sharedFrames} shared_pixels={_sharedPixels} extra_claims={_extraClaims} recovery_frames={_recoveryFrames} planned_helpers={lanes} admitted_helpers={accepted} tail_p99_us={_tails[p99] * us:F2} join_p99_us={_joins[p99] * us:F2} queue_p99_us={_delays[p99] * us:F2} reused_commands={_hits}"));
        }
    }

    static void Measure(ChartFrameBenchmarks chart, string name, int threads, Action draw, int frames, RenderLoad pressure)
    {
        int batch = frames == 0 ? FramesPerSample : 1;
        Span<long> ticks = frames == 0 ? stackalloc long[Samples] : new long[frames];
        var trace = frames > 0 && Environment.GetEnvironmentVariable("AWAUI_CHART_TRACE") == "1"
            ? new DispatchTrace(chart, frames) : null;
        for (int i = 0; i < Warmup; i++) draw();
        _ = Stopwatch.GetTimestamp();
        Span<long> counters = stackalloc long[pressure.Count];
        for (int i = 0; i < counters.Length; i++) counters[i] = pressure.Completed(i);
        long total = GC.GetTotalAllocatedBytes(precise: true);
        long caller = GC.GetAllocatedBytesForCurrentThread();
        long wall = Stopwatch.GetTimestamp();
        for (int sample = 0; sample < ticks.Length; sample++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; i < batch; i++) draw();
            ticks[sample] = Stopwatch.GetTimestamp() - start;
            trace?.Record(sample);
        }
        wall = Stopwatch.GetTimestamp() - wall;
        caller = GC.GetAllocatedBytesForCurrentThread() - caller;
        total = GC.GetTotalAllocatedBytes(precise: true) - total;
        for (int i = 0; i < counters.Length; i++) counters[i] = pressure.Completed(i) - counters[i];
        if (Environment.GetEnvironmentVariable("AWAUI_CHART_TOTALS") == "1")
        {
            long sum = 0;
            foreach (long sample in ticks) sum += sample;
            Console.Error.WriteLine(FormattableString.Invariant($"totals,{sum},{wall},{Stopwatch.Frequency},{string.Join(":", counters.ToArray())}"));
        }
        trace?.Report(name);
        ticks.Sort();
        double unit = 1e9 / Stopwatch.Frequency / batch;
        double ns = ticks[(ticks.Length - 1) / 2] * unit;
        string tails = frames > 0 ? string.Create(CultureInfo.InvariantCulture,
            $",{ticks[(frames * 95 - 1) / 100] * unit:F1},{ticks[(frames * 99 - 1) / 100] * unit:F1}") : "";
        string hash = Convert.ToHexString(SHA256.HashData(chart.ReadPixels()));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{name},{threads},{ticks.Length * batch},{ns:F1},{caller},{total},{hash}{tails}"));
    }
}
