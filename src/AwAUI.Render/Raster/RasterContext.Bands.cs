using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Threading;
using AwAUI.Graphics;

namespace AwAUI.Render.Raster;

// 并行条带光栅。
//
// 光栅结果与裁剪无关（只光栅化一个矩形与整帧光栅化在矩形内逐字节相同，见 _window 与 Rasterizer），所以一块大的重画区域
// 可以切成水平条带，各条带用独立的上下文同时重放整个 DisplayList、各自只写自己的行，拼起来与串行结果逐字节相同。
// 条带之间只共享只读的输入（DisplayList 及其资源、字体）、目标位图（行互不相交）与加锁的阴影蒙版缓存。
//
// 不能分条带的情况（退回串行）：
//   - 列表中有背景滤镜（DrawBackdrop）：它读取裁剪区之外的目标像素，而相邻条带正在写这些像素；
//   - 测试用的线程静态覆盖（工作量上限、mip 预算、阴影工作量）生效：工作线程看不到这些覆盖；
//   - 区域太小：每个条带都要遍历一遍命令流，小区域的固定开销抵不过并行的收益。
//
// 与串行的差别只在上限上（只在恶意输入下触发）：命令数上限按上下文各自计算（每个条带都遍历整个命令流）；
// 工作量上限把剩余预算平分给参与的上下文（调用线程 + 工作线程），一帧的总工作量因此与串行一样受 MaxWorkPerFrame 约束——
// 各自拿完整预算时，n 个条带合计可做 n 倍的工作，机器繁忙时一帧会拖得很长。正常帧只用到上限的千分之一到百分之一，平分后不受影响。
// 统计值为各条带之和（条带各自遍历命令流，命令数与光栅器的边扫描工作量因此大于串行；实际着色的像素数相同）。
internal sealed partial class RasterContext
{
    /// <summary>条带边界对齐的行数：光栅器按 16 行一组累积覆盖率，边界对齐后相邻条带不会各算半组。</summary>
    const int BandRowAlign = 16;

    /// <summary>条带的最少行数。</summary>
    internal const int MinBandRows = 64;

    /// <summary>条带的最少像素数（更小的区域串行更快：每个条带都要遍历一遍命令流）。</summary>
    internal const long MinBandPixels = 1L << 16;

    /// <summary>
    /// 每个线程平均分到的条带数。内容在窗口里往往分布不均（顶栏、居中的卡片），按线程数等分时最忙的条带决定整帧时间；
    /// 切得更细、由各线程动态领取下一个条带，负载更均衡。代价是每个条带都要遍历一遍命令流。
    /// </summary>
    internal const int BandsPerThread = 3;

    /// <summary>并行光栅的最大线程数（含调用线程）；1 为串行。由渲染目标在每帧之前设置。</summary>
    internal int MaxThreads { get; set; } = 1;

    long _bandCommands;
    long _bandRasterPixels;
    long _bandWork;
    BandWorker[] _workers = Array.Empty<BandWorker>();
    PixelRect[] _bands = Array.Empty<PixelRect>();
    int _bandCount;
    int _nextBand;
    bool _guardColumnTail;
    DisplayList _bandList = null!;
    Bitmap _bandTarget = null!;
    double _bandScale;
    Color _bandClear;

    /// <summary>最近一帧实际使用的条带数（1 为串行；多个损伤区域时取最大值）。测试与诊断用。</summary>
    internal int LastFrameBands { get; private set; }

    /// <summary>一个条带工作上下文：自己的光栅器、缓冲与字形缓存，阴影蒙版缓存与主上下文共享。降级信息先缓存，由调用线程转发。</summary>
    sealed class BandWorker : IThreadPoolWorkItem
    {
        // The owner publishes one job per context. A late callback either
        // claims a published job, or retires without touching frame state.
        const int Idle = 0, Queued = 1, Running = 2, Waiting = 3, Cancelled = 4;
        readonly AutoResetEvent _finished = new(false);
        int _state;
        Exception? _error;
        public long QueueTicks, Finished;
        long _queuedAt;

        public readonly List<string> Messages = [];
        public readonly RasterContext Context;
        readonly RasterContext _owner;

        public BandWorker(RasterContext owner)
        {
            _owner = owner;
            // A non-blocking wait on a fresh, unpublished event initializes
            // the submitting thread's wait state before the first long join.
            _finished.WaitOne(0);
            // 辅助条带工作上下文限制字形缓存为 2 MB（2048 项），并共享阴影与圆角蒙版缓存，避免多线程重复光栅与 4× 内存驻留。
            Context = new RasterContext(owner._degradedSink is null ? null : Messages.Add,
                new GlyphCache(maxEntries: 2048, maxBytes: 2L << 20), owner._shadows.Cache, owner._roundClips)
            { UseNativeGlyphRasterization = owner.UseNativeGlyphRasterization };
        }

        int _gridWidth;

        public void ReserveGrid(int width)
        {
            if (_gridWidth >= width) return;
            Context._rasterizer.ReserveGridWidth(width);
            Context._polylines.Clear();
            Context._polylines.Rent().Points.EnsureCapacity(2);
            Context._polylines.Clear();
            _gridWidth = width;
        }

        public void Start(long workBudget, int index)
        {
            var c = Context;
            c.GradientRowCacheEnabled = _owner.GradientRowCacheEnabled;
            c.GradientFastPathEnabled = _owner.GradientFastPathEnabled;
            Messages.Clear();
            c.BeginFrame(_owner._bandTarget, _owner._bandScale, workBudget, _owner._lcdGeometry);
            _error = null;
            QueueTicks = Finished = 0;
            _queuedAt = !_owner._measureDispatch ? 0 : Stopwatch.GetTimestamp();
            // If Join cancelled an unclaimed job the scheduler still owes us a
            // callback. Exchange races safely with that callback retiring.
            if (Interlocked.Exchange(ref _state, Queued) == Cancelled) return;
            try
            {
                if (!BandLane.TryQueue(this, index))
                    Volatile.Write(ref _state, Idle);
            }
            catch
            {
                Volatile.Write(ref _state, Idle);
                c.EndFrame();
                throw;
            }
        }

        public void Execute()
        {
            while (Interlocked.CompareExchange(ref _state, Running, Queued) != Queued)
            {
                if (Interlocked.CompareExchange(ref _state, Idle, Cancelled) == Cancelled) return;
            }
            try
            {
                // Read frame data only after claiming the work item. A late,
                // cancelled callback must not touch the next frame's timing.
                if (_queuedAt != 0) QueueTicks = Stopwatch.GetTimestamp() - _queuedAt;
                Finished = _owner.DrainBands(Context);
            }
            catch (Exception ex) { _error = ex; }
            finally
            {
                // Publish all writes before Join consumes stats. Only a waiter
                // that claimed Running -> Waiting will consume this signal.
                if (Interlocked.Exchange(ref _state, Idle) == Waiting) _finished.Set();
            }
        }

        public Exception? Join(bool timed, ref long waited)
        {
            // Never wait on a queued callback: the calling thread has drained
            // all remaining bands, even if the thread pool is saturated.
            if (Interlocked.CompareExchange(ref _state, Cancelled, Queued) == Running)
            {
                long begin = timed ? Stopwatch.GetTimestamp() : 0;
                for (int i = 0; i < 5 && Volatile.Read(ref _state) == Running; i++)
                    Thread.SpinWait(8 << i);
                if (Interlocked.CompareExchange(ref _state, Waiting, Running) == Running)
                    _finished.WaitOne();
                if (timed) waited += Stopwatch.GetTimestamp() - begin;
            }
            return _error;
        }

        public void End() => Context.EndFrame();

        public void Release()
        {
            _finished.Dispose();
            Context.ReleasePooledResources();
        }
    }

    // Automatic targets share a fixed number of lanes. Never hold a lock or
    // retain a reference to another target. A declined target gets a bounded
    // opportunity to retry while it is drawing its first column.
    readonly struct LaneParticipation(bool active) : IDisposable
    {
        public readonly int Contenders = active ? Interlocked.Increment(ref BandLane.ActiveTargets) : 0;
        public void Dispose()
        {
            if (Contenders != 0) Interlocked.Decrement(ref BandLane.ActiveTargets);
        }
    }

    internal static int FairLimit(int lanes, int contenders, int ready, int waiting, bool missed)
    {
        if (contenders <= 1) return ready;
        int quota = Math.Max(1, lanes / contenders);
        int reserved = missed ? 0 : Math.Min(waiting, ready);
        return Math.Min(quota, ready - reserved);
    }

    bool _missedLane;
    long _ticket;

    // One expiring opportunity, not a queued job or a target reference. The
    // deadline is also the ticket: overlapping grants must have distinct ends.
    internal static bool TryReserve(ref long pending, long now, long duration, out long ticket)
    {
        ticket = 0;
        long seen = Volatile.Read(ref pending);
        if (seen > now) return false;
        long until = now + duration;
        if (Interlocked.CompareExchange(ref pending, until, seen) != seen) return false;
        ticket = until;
        return true;
    }

    internal static bool ReservedForOther(ref long pending, long now, long ticket)
    {
        long until = Volatile.Read(ref pending);
        if (until <= now) return false;
        if (ticket != until) return true;
        return Interlocked.CompareExchange(ref pending, 0, until) != until;
    }

    // 仅支持单线程的发布目标可以裁剪后台工作线程及调度器。默认保留原有自动调度和显式线程数。
    const string ParallelRasterSwitch = "AwAUI.Render.ParallelRasterization";

    [FeatureSwitchDefinition(ParallelRasterSwitch)]
    internal static bool ParallelRasterizationEnabled { get; } =
        !AppContext.TryGetSwitch(ParallelRasterSwitch, out bool enabled) || enabled;

    void RenderAreaBanded(DisplayList list, Bitmap target, double scale, PixelRect area, Color clearColor)
    {
        LastJoinTicks = LastQueueTicks = LastTailTicks = 0;
        LastHelpers = LastAdmittedHelpers = 0;
        ReusedCircleCommands = 0;
        _scheduledBatch = null;
        if (ParallelRasterizationEnabled)
        {
            int count = BandCount(list, area);
            if (count > 1) count = PlanBands(list, area, scale, count);
            if (count > 1)
            {
                RenderBands(list, target, scale, area, clearColor, count);
                return;
            }
        }
        LastFrameBands = Math.Max(LastFrameBands, 1);
        RenderArea(list, target, scale, area, clearColor);
    }

    void RenderBands(DisplayList list, Bitmap target, double scale, PixelRect area, Color clearColor, int count)
    {
        int need = Math.Min(_scheduledBatch?.ThreadLimit ?? MaxThreads, count) - 1;
        if (_workers.Length < need)
        {
            int old = _workers.Length;
            // Resolve the native thread clock before publishing workers. A
            // contended pair may first appear long after frame warmup, and
            // concurrent first P/Invokes can allocate on both render threads.
            if (old == 0 && AutoSchedule && OperatingSystem.IsMacOS()) _ = StripTime.Read();
            Array.Resize(ref _workers, need);
            for (int i = old; i < _workers.Length; i++) _workers[i] = new BandWorker(this);
        }

        // Reserve once before publication, even for a busy lane that declines
        // this frame. Avoid eagerly allocating large buffers for wide surfaces.
        if (_window.Width <= 4096 && (AutoSchedule || _activeCurve is not null && need < SoftwareRenderBackend.MaxAutoRasterThreads))
        {
            bool reserveGrid = _activeCurve is not null || _scheduledBatch is { HasGrid: true } or { HasOutlines: true };
            bool reserveMasks = _scheduledBatch is { UsesSmallMasks: true };
            for (int i = 0; i < need; i++)
            {
                if (reserveGrid) _workers[i].ReserveGrid(_window.Width);
                if (reserveMasks) _workers[i].Context.ReserveSmallMasks();
            }
            if (_activeCurve is { } curve)
            {
                // No lane can steal a strip: clear and scan this damage rect
                // once. Preserve a pre-existing tile carry and its origin.
                if (AutoSchedule && curve.AreaIndex is not null && curve.OutlineIndex is not null &&
                    need < SoftwareRenderBackend.MaxAutoRasterThreads && BandLane.AvailableMask(need) == 0)
                {
                    LastFrameBands = Math.Max(LastFrameBands, 1);
                    RenderArea(list, target, scale, area, clearColor);
                    return;
                }
                curve.PrepareParallelIndexes(_window);
            }
        }

        LastFrameBands = Math.Max(LastFrameBands, count);
        _bandList = list;
        _bandTarget = target;
        _bandScale = scale;
        _bandClear = clearColor;
        _bandCount = count;
        _nextBand = 0;
        // A cold helper can take longer than a small strip. During backoff
        // drain the same indexed strips locally; widening the clip would
        // invalidate warmed scratch buffers and disable narrow-bar grouping.
        bool local = AutoSchedule && _scheduledBatch is { IndexedColumns: true } && _pressure.Cooldown();
        bool timed = AutoSchedule && _scheduledBatch is not null && !local;
        long start = 0;
        int helpers = local ? 0 : need;
        long key = 0;
        if (timed)
        {
            key = HashCode.Combine(area.Width, area.Height, list.CommandCount,
                list.CommandBytes.Length >> 10, _scheduledBatch!.IndexedColumns, _scheduledBatch.HasOutlines);
            helpers = _dispatch.Select(key, need + 1) - 1;
            if (!_dispatch.SkipSample()) start = Stopwatch.GetTimestamp();
            else timed = false;
        }
        int requested = helpers;
        bool indexed = AutoSchedule && !local && _scheduledBatch is { IndexedColumns: true };
        bool probeLanes = AutoSchedule && helpers is > 0 and < SoftwareRenderBackend.MaxAutoRasterThreads;
        using var participation = new LaneParticipation(probeLanes);
        uint lanes = probeLanes ? BandLane.AvailableMask(SoftwareRenderBackend.MaxAutoRasterThreads - 1) : 0;
        if (probeLanes)
        {
            int waiting = Volatile.Read(ref BandLane.PendingRetries);
            bool priority = _missedLane;
            if (participation.Contenders > 1 && Volatile.Read(ref BandLane.PriorityUntil) != 0 &&
                ReservedForOther(ref BandLane.PriorityUntil, Stopwatch.GetTimestamp(), _ticket))
            {
                waiting++;
                priority = false;
            }
            _ticket = 0;
            int ready = FairLimit(SoftwareRenderBackend.MaxAutoRasterThreads - 1, participation.Contenders,
                System.Numerics.BitOperations.PopCount(lanes), waiting, priority);
            ready = Math.Min(helpers, ready);
            helpers = indexed ? _admission.Select(key, helpers, ready) : ready;
        }
        if (AutoSchedule && _scheduledBatch is not null && !local)
        {
            LastHelpers = requested;
            LastAdmittedHelpers = helpers;
            if (!timed && helpers < requested)
            {
                _dispatch.ResumeSampling();
                timed = true;
                start = Stopwatch.GetTimestamp();
            }
        }
        _measureDispatch = timed;
        _trackPair = false;
        _guardColumnTail = indexed && helpers < requested;
        // A paired replay must have enough budget even if every slice
        // re-enters the suffix. Other layouts retain their normal strip plan.
        bool pair = _guardColumnTail && count >= 4 && helpers <= 1 && timed &&
            _commandBudget >= 16L * (list.CommandCount + BatchPlan.MaxItems) &&
            _scheduledBatch is ({ OrderedColumns: true, HasBarSuffix: true } or { StackStart: >= 0 }) &&
            _window.Width is >= 768 and <= 4096 && Kernels.Active != SimdTier.Scalar &&
            System.Numerics.Vector.IsHardwareAccelerated;
        bool retry = probeLanes && _guardColumnTail && helpers == 0 && count >= 4 && !pair;
        long waited = 0, queue = 0, firstDone = long.MaxValue, callerDone = 0;
        // 剩余工作量预算平分给 helpers + 1 个参与者（见文件头）
        long share = Math.Max(0, _workBudget - FrameWork) / (helpers + 1);
        long savedBudget = _workBudget;
        _workBudget = FrameWork + share;
        long workersWork = 0;
        int started = 0, useful = 0;
        Exception? error = null;
        try
        {
            if (retry)
            {
                bool priority = _missedLane && participation.Contenders > 1;
                if (priority) Interlocked.Increment(ref BandLane.PendingRetries);
                try { DrainBands(this, firstOnly: true); }
                finally { if (priority) Interlocked.Decrement(ref BandLane.PendingRetries); }
                lanes = priority || _pressure.ShouldRetry(Stopwatch.GetTimestamp() - start)
                    ? BandLane.AvailableMask(SoftwareRenderBackend.MaxAutoRasterThreads - 1) : 0;
                if (lanes != 0 && !_budgetReported && FrameWork < savedBudget)
                {
                    helpers = LastAdmittedHelpers = 1;
                    share = (savedBudget - FrameWork) / 2;
                    _workBudget = FrameWork + share;
                }
            }
            if (pair) PrepareShare(key, helpers == 0);
            for (; started < helpers; started++)
            {
                int lane = probeLanes ? System.Numerics.BitOperations.TrailingZeroCount(lanes) : started;
                if (probeLanes) lanes &= lanes - 1;
                _workers[started].Start(share, lane);
            }
            // 调用线程用主上下文一起领取条带（主上下文的降级信息直接从调用线程上报）
            callerDone = DrainBands(this);
            if (callerDone != 0) firstDone = callerDone;
        }
        catch (Exception e)
        {
            error = e;
        }
        // 无论成败都要等所有已经开始的条带任务结束（它们还在写目标位图）；还没开始的直接取消
        for (int i = 0; i < started; i++)
        {
            var w = _workers[i];
            var failure = w.Join(timed, ref waited);
            queue = Math.Max(queue, w.QueueTicks);
            if (w.Finished != 0)
            {
                if (_trackPair && callerDone != 0) LastTailTicks = Math.Abs(callerDone - w.Finished);
                firstDone = Math.Min(firstDone, w.Finished);
                useful++;
            }
            error ??= failure;
            var c = w.Context;
            _bandIncomplete |= c._budgetReported;
            _bandCommands += c._frameCommands;
            _bandRasterPixels += c._fillSink.RasterPixels;
            _bandWork += c.FrameWork;
            workersWork += c.FrameWork;
            w.End();
        }
        if (probeLanes && indexed)
        {
            if (_missedLane && useful == 0 && participation.Contenders > 1 && error is null)
                TryReserve(ref BandLane.PriorityUntil, Stopwatch.GetTimestamp(), Stopwatch.Frequency / 8000, out _ticket);
            _missedLane = useful == 0;
        }
        _bandList = null!;
        _bandTarget = null!;
        // 恢复整帧预算，扣除工作线程本帧用掉的部分（之后的区域与本上下文的检查因此看到整帧的累计工作量）
        _workBudget = savedBudget - workersWork;
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
        if (timed && !_bandIncomplete && !_budgetReported)
        {
            long elapsed = Stopwatch.GetTimestamp() - start;
            if (_trackPair) FinishShare(queue, waited);
            LastJoinTicks = waited;
            LastQueueTicks = queue;
            if (indexed) _admission.Observe(helpers, useful, elapsed, waited, queue);
            // Contention is not a measurement of the requested parallelism.
            if (requested == helpers && (!indexed || useful == helpers))
            {
                _dispatch.Observe(elapsed);
                if (indexed && useful > 0) ObserveColumns(elapsed, waited, firstDone);
            }
        }
        // User code can throw. Join all helpers and release the bitmap first.
        if (_degraded is { } report)
            for (int i = 0; i < started; i++)
                foreach (var message in _workers[i].Messages) report(message);
    }

    // In a contested dispatch a slower helper can outlive the
    // caller even when it starts only one strip later. Claim and check in
    // one atomic operation so the caller keeps the final strip.
    internal static int ClaimBeforeTail(ref int cursor, int count)
    {
        int slot = Volatile.Read(ref cursor);
        while (slot < count - 1)
        {
            int seen = Interlocked.CompareExchange(ref cursor, slot + 1, slot);
            if (seen == slot) return slot;
            slot = seen;
        }
        return count;
    }

    /// <summary>领取并绘制独立条带。通道繁忙时，调用者可在第一块之后再尝试一次。</summary>
    long DrainBands(RasterContext context, bool firstOnly = false)
    {
        context._visualSlots = _visualSlots;
        context._fillRun = _fillRun;
        context._activeCurve = _activeCurve;
        context._scheduledBatch = _scheduledBatch;
        bool prevBanded = context._inBandedReplay;
        context._inBandedReplay = true;
        try
        {
            if (_trackPair) return DrainPair(context);
            bool indexed = AutoSchedule && _scheduledBatch is { IndexedColumns: true };
            bool measure = _measureDispatch && indexed;
            long begin = measure ? Stopwatch.GetTimestamp() : 0, finished = 0;
            bool guard = _guardColumnTail && !ReferenceEquals(context, this);
            int i;
            while ((i = guard ? ClaimBeforeTail(ref _nextBand, _bandCount) : Interlocked.Increment(ref _nextBand) - 1) < _bandCount)
            {
                int job = indexed ? _pressure.Job(i, _bandCount) : i;
                context._jobIndex = job;
                context.RenderArea(_bandList, _bandTarget, _bandScale, _bands[job], _bandClear);
                if (measure)
                {
                    finished = Stopwatch.GetTimestamp();
                    _times[job] = new BandTime(finished - begin, finished);
                    begin = finished;
                }
                if (firstOnly) break;
            }
            return finished;
        }
        finally
        {
            context._inBandedReplay = prevBanded;
        }
    }

    /// <summary>区域应切成的条带数（未对齐前）；1 表示串行。</summary>
    int BandCount(DisplayList list, PixelRect area)
    {
        if (MaxThreads <= 1) return 1;
        long n = Math.Min((long)MaxThreads * BandsPerThread, Math.Min(area.Height / MinBandRows, (long)area.Width * area.Height / MinBandPixels));
        if (_activePrimitives is { FullReplayOnly: false } scene)
        {
            // A worker replays all commands, including geometry outside its band.
            // Require enough independent pixels to amortize another complete walk.
            long cost = Math.Max(MinBandPixels, 48L * scene.ReplayUnits);
            n = Math.Min(n, Math.Min(MaxThreads, (long)area.Width * area.Height / cost));
        }
        else if (_activeCurve is { } curve)
        {
            // Even with a shared index each band replays the grid and scans the prefix.
            long repeated = 8L * (curve.Area.PointCount + curve.Outline.PointCount);
            long pixels = (long)area.Width * area.Height;
            // Narrow clips still scan the polygon prefix. Two independent bands
            // are useful there even if the number of written pixels is small.
            long scan = (long)area.Right * area.Height;
            long jobs = Math.Min(area.Height / 48, Math.Min(scan / Math.Max(repeated, 49152), pixels / 24576));
            n = Math.Min(MaxThreads, jobs);
        }
        if (n <= 1) return 1;
        if (WorkBudgetOverride is not null || LevelBytesPerFrameOverride is not null || ShadowRasterizer.WorkPixelsOverride is not null) return 1;
        if (_commandBudget <= 0 || FrameWork > _workBudget) return 1;
        if (list.HasBackdrop) return 1;
        return (int)n;
    }

    /// <summary>把区域按行切成至多 <paramref name="n"/> 个条带（内部边界对齐到 <see cref="BandRowAlign"/>），写进 <see cref="_bands"/>，返回条带数。</summary>
    int SplitBands(PixelRect area, int n)
    {
        if (_bands.Length < n) _bands = new PixelRect[n];
        int count = 0;
        int top = area.Y;
        for (int i = 1; i <= n && top < area.Bottom; i++)
        {
            int bottom = i == n ? area.Bottom : AlignRow(area.Y + (int)((long)area.Height * i / n));
            if (bottom > area.Bottom) bottom = area.Bottom;
            if (bottom <= top) continue;
            _bands[count++] = PixelRect.FromLTRB(area.X, top, area.Right, bottom);
            top = bottom;
        }
        return count;
    }

    static int AlignRow(int y) => (y + BandRowAlign / 2) / BandRowAlign * BandRowAlign;

    /// <summary>释放条带工作上下文的池化资源。</summary>
    void ReleaseBandWorkers()
    {
        foreach (var w in _workers) w.Release();
        _workers = [];
    }
}
