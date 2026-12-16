using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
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
    BandJob?[] _bandJobs = Array.Empty<BandJob?>();
    int _bandCount;
    int _nextBand;
    DisplayList _bandList = null!;
    Bitmap _bandTarget = null!;
    double _bandScale;
    Color _bandClear;

    /// <summary>最近一帧实际使用的条带数（1 为串行；多个损伤区域时取最大值）。测试与诊断用。</summary>
    internal int LastFrameBands { get; private set; }

    /// <summary>一个条带工作上下文：自己的光栅器、缓冲与字形缓存，阴影蒙版缓存与主上下文共享。降级信息先缓存，由调用线程转发。</summary>
    sealed class BandWorker
    {
        static readonly Action<object?> s_run = o => ((BandJob)o!).Worker.Run((BandJob)o!);

        public readonly List<string> Messages = new();
        public readonly RasterContext Context;
        readonly RasterContext _owner;

        public BandWorker(RasterContext owner)
        {
            _owner = owner;
            // 辅助条带工作上下文限制字形缓存为 2 MB（2048 项），并共享阴影与圆角蒙版缓存，避免多线程重复光栅与 4× 内存驻留。
            Context = new RasterContext(owner._degradedSink is null ? null : Messages.Add,
                new GlyphCache(maxEntries: 2048, maxBytes: 2L << 20), owner._shadows.Cache, owner._roundClips)
            { UseNativeGlyphRasterization = owner.UseNativeGlyphRasterization };
        }

        public BandJob Start(long workBudget)
        {
            var c = Context;
            c.GradientRowCacheEnabled = _owner.GradientRowCacheEnabled;
            c.GradientFastPathEnabled = _owner.GradientFastPathEnabled;
            Messages.Clear();
            c.BeginFrame(_owner._bandTarget, _owner._bandScale, workBudget, _owner._lcdGeometry);
            var job = new BandJob(this);
            job.Task = Task.Factory.StartNew(s_run, job, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
            return job;
        }

        void Run(BandJob job)
        {
            // 调用线程已经画完所有条带并取消了这个任务（线程池繁忙、任务迟迟没有开始）：不再碰工作上下文
            if (Interlocked.CompareExchange(ref job.State, BandJob.Running, BandJob.Queued) != BandJob.Queued) return;
            _owner.DrainBands(Context);
        }

        /// <summary>条带结束：清掉对目标与帧内裁剪池的引用。</summary>
        public void End() => Context.EndFrame();
    }

    /// <summary>
    /// 一次条带任务。调用线程画完自己领取的条带后，把还没开始的任务取消（不等待）、只等待已经在运行的任务：
    /// 线程池繁忙时任务可能很久才开始，此时调用线程已经独自画完了所有条带，不能为了一个空任务阻塞这一帧。
    /// 每次启动用一个新对象，所以被取消、稍后才运行的旧任务不会误认为下一帧的任务。
    /// </summary>
    sealed class BandJob
    {
        public const int Queued = 0, Running = 1, Cancelled = 2;
        public readonly BandWorker Worker;
        public int State;
        public Task Task = null!;

        public BandJob(BandWorker worker) => Worker = worker;
    }

    /// <summary>重画一个区域：足够大且可以分条带时并行光栅，否则串行。</summary>
    void RenderAreaBanded(DisplayList list, Bitmap target, double scale, PixelRect area, Color clearColor)
    {
        int count = BandCount(list, area);
        if (count > 1) count = SplitBands(area, count);
        if (count <= 1)
        {
            LastFrameBands = Math.Max(LastFrameBands, 1);
            RenderArea(list, target, scale, area, clearColor);
            return;
        }
        LastFrameBands = Math.Max(LastFrameBands, count);
        int need = Math.Min(MaxThreads, count) - 1;
        if (_workers.Length < need)
        {
            int old = _workers.Length;
            Array.Resize(ref _workers, need);
            for (int i = old; i < _workers.Length; i++) _workers[i] = new BandWorker(this);
            _bandJobs = new BandJob?[_workers.Length];
        }

        _bandList = list;
        _bandTarget = target;
        _bandScale = scale;
        _bandClear = clearColor;
        _bandCount = count;
        _nextBand = 0;
        int helpers = Math.Min(MaxThreads, count) - 1;
        // 剩余工作量预算平分给 helpers + 1 个参与者（见文件头）
        long share = Math.Max(0, _workBudget - FrameWork) / (helpers + 1);
        long savedBudget = _workBudget;
        _workBudget = FrameWork + share;
        long workersWork = 0;
        int started = 0;
        Exception? error = null;
        try
        {
            for (; started < helpers; started++)
                _bandJobs[started] = _workers[started].Start(share);
            // 调用线程用主上下文一起领取条带（主上下文的降级信息直接从调用线程上报）
            DrainBands(this);
        }
        catch (Exception e)
        {
            error = e;
        }
        // 无论成败都要等所有已经开始的条带任务结束（它们还在写目标位图）；还没开始的直接取消
        for (int i = 0; i < started; i++)
        {
            var job = _bandJobs[i]!;
            _bandJobs[i] = null;
            if (Interlocked.CompareExchange(ref job.State, BandJob.Cancelled, BandJob.Queued) != BandJob.Queued)
            {
                try
                {
                    job.Task.Wait();
                }
                catch (AggregateException e)
                {
                    error ??= e.InnerExceptions.Count > 0 ? e.InnerExceptions[0] : e;
                }
            }
            var w = _workers[i];
            var c = w.Context;
            _bandCommands += c._frameCommands;
            _bandRasterPixels += c._fillSink.RasterPixels;
            _bandWork += c.FrameWork;
            workersWork += c.FrameWork;
            w.End();
            if (_degraded is { } report)
                foreach (var m in w.Messages) report(m);
        }
        _bandList = null!;
        _bandTarget = null!;
        // 恢复整帧预算，扣除工作线程本帧用掉的部分（之后的区域与本上下文的检查因此看到整帧的累计工作量）
        _workBudget = savedBudget - workersWork;
        if (error is not null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>用 <paramref name="context"/> 依次领取并画完剩余的条带。条带之间行不相交，领取顺序不影响结果。</summary>
    void DrainBands(RasterContext context)
    {
        context._visualSlots = _visualSlots;
        context._fillRun = _fillRun;
        int i;
        while ((i = Interlocked.Increment(ref _nextBand) - 1) < _bandCount)
            context.RenderArea(_bandList, _bandTarget, _bandScale, _bands[i], _bandClear);
    }

    /// <summary>区域应切成的条带数（未对齐前）；1 表示串行。</summary>
    int BandCount(DisplayList list, PixelRect area)
    {
        if (MaxThreads <= 1) return 1;
        long n = Math.Min((long)MaxThreads * BandsPerThread, Math.Min(area.Height / MinBandRows, (long)area.Width * area.Height / MinBandPixels));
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
        foreach (var w in _workers) w.Context.ReleasePooledResources();
    }
}
