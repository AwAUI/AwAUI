using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;

namespace AwAUI.Render.Raster;

/// <summary>
/// 软件渲染的 DisplayList 解释器。持有可复用的临时缓冲，一个实例同一时间只服务一次渲染。
/// </summary>
internal sealed partial class RasterContext
{
    readonly Rasterizer _rasterizer = new();
    readonly PolyList _poly = new();
    // 描边展平 / 展开的复用缓冲（逐命令清空；避免每条描边分配折线与点列表）
    readonly PolylinePool _polylines = new();
    readonly List<Vector2> _strokePoints = [with(capacity: 2)];
    readonly List<Vector2> _strokeDirections = [];
    // 逐命令复用的路径构建器：圆角矩形 / 矩形的控制点直接写进可复用数组，避免每条命令分配路径数组
    // （VectorPath.FromRoundRect 每次都会复制 Verb/Point 数组）。视图只在下一次命令前有效。
    readonly PathBuilder _pathScratch = new();
    readonly FillSink _fillSink = new();
    readonly MaskSink _roundSink = new();
    readonly EdgeCoverageSink _edgeSink = new();
    // 单命令复用的着色器槽位（每条绘制命令同步执行完毕后不再被读取，避免逐命令分配 GradientShader / ImageShader / BitmapRowShader）
    readonly SolidShader _solidShader = new SolidShader(default);
    readonly GradientShader _gradientShader = new();
    readonly ImageShader _imageShader = new();
    readonly BitmapRowShader _bitmapRowShader = new();
    readonly Stack<State> _stack = new();
    readonly Stack<LayerFrame> _layers = new();
    // 已弹出的图层帧（复用对象，避免每次 PushLayer 分配；Reset 后字段全部清空）
    readonly Stack<LayerFrame> _freeFrames = new();
    readonly Action<string>? _degraded;
    readonly Action<string>? _degradedSink;
    readonly HashSet<string> _reportedThisFrame = new();
    readonly ShadowRasterizer _shadows;
    readonly GradientLutCache _luts = new();
    readonly GradientRowCache _gradientRows = new();
    bool _inBandedReplay;
    FilterExecutor? _filters;
    FilterExecutor Filters
    {
        get
        {
            var f = _filters ??= new FilterExecutor();
            f.MaxThreads = _inBandedReplay ? 1 : Math.Clamp(MaxThreads, 1, Environment.ProcessorCount);
            return f;
        }
    }

    // 行颜色缓存对应的目标尺寸与缩放：变化时整批作废（旧的行颜色是为另一套设备像素算的）
    int _rowCacheWidth = -1, _rowCacheHeight = -1;
    double _rowCacheScale = double.NaN;

    Surface _surface = null!;
    State _state;

    /// <summary>
    /// 本帧的光栅窗口：整个根目标（不是损伤矩形）。展平的剔除范围、光栅器的累积坐标系与阴影的工作网格都取自它而不是当前裁剪，
    /// 所以裁剪区内的输出与裁剪矩形无关：只光栅化损伤矩形与整帧光栅化在矩形内逐字节相同（见 <see cref="Rasterizer.Fill(PolyList, FillRule, bool, PixelRect, PixelRect, CoverageSink)"/>）。
    /// </summary>
    PixelRect _window;
    int _layerDepth;
    long _commandBudget;
    long _workBudget;
    long _filterWork;
    bool _budgetReported;
    bool _bandIncomplete;
    RetainedCurve? _retainedCurve;
    RetainedCurve? _activeCurve;

    RetainedPrimitives? _retainedPrimitives;
    RetainedPrimitives? _activePrimitives;

    internal void InvalidateRetainedFrame()
    {
        _retainedCurve?.Invalidate();
        _retainedPrimitives?.Invalidate();
    }
    long _frameCommands;
    long _frameRasterPixels;

    /// <summary>最近一帧重放的命令数（含嵌套 DisplayList 展开）。诊断与测量用。</summary>
    public long LastFrameCommands => _frameCommands + _bandCommands;

    /// <summary>最近一帧实际着色的像素数（已按裁剪区域截断，不含被裁剪掉的覆盖）。诊断与测量用。</summary>
    public long LastFrameRasterizedPixels => _frameRasterPixels + _bandRasterPixels;

    internal long LastFrameRasterAreaPixels { get; private set; }

    /// <summary>最近一帧执行的帧间位块搬移次数（纯滚动快路径）。</summary>
    public int LastFrameBlitCalls { get; private set; }

    /// <summary>最近一帧位块搬移复制的像素数（纯滚动快路径）。</summary>
    public long LastFrameBlitPixels { get; private set; }

    /// <summary>嵌套 DisplayList 的最大深度；更深的部分忽略并上报降级（防止恶意构造的深嵌套耗尽栈）。</summary>
    public const int MaxNestingDepth = 256;

    /// <summary>
    /// 一次最多分别重画的损伤矩形数。更多时按包围盒重放一次：逐矩形重放要把命令流遍历 N 遍，矩形太多时开销反而更大。
    /// </summary>
    const int MaxDamageAreas = 8;

    /// <summary>整理后的损伤区域（避免每次 Render 分配；只在 <see cref="Render"/> 内有效）。</summary>
    readonly PixelRect[] _damageAreas = new PixelRect[MaxDamageAreas];

    /// <summary>
    /// 一帧最多重放的命令数（含嵌套 DisplayList 展开后的命令）。DisplayList 可以多次引用同一个子列表，
    /// 每层引用两次、嵌套 30 层就是 2³⁰ 次重放；超出时停止本帧其余的绘制并上报降级。
    /// </summary>
    public const long MaxCommandsPerFrame = 1 << 22;

    /// <summary>
    /// 同时打开的离屏图层上限。每层分配一块与裁剪范围等大的位图，更深的图层直接画进父表面（不透明度与混合模式被忽略，
    /// 并上报降级），防止恶意构造的深嵌套占用无界的内存。与 GPU 后端相同。
    /// </summary>
    public const int MaxLayerDepth = 32;

    /// <summary>
    /// 一帧的工作量上限（抽象单位：着色混合的像素数 + 光栅化扫过的单元数 + 边数 × 条带数；图像与滤镜按实际采样读取次数加权，见 <see cref="FrameWork"/>）。
    /// 命令数上限挡不住「少量命令、每条都很贵」的输入：嵌套 DisplayList 的扇出可以用几百字节重放 2²² 次全屏填充（软件后端数小时）。
    /// 2³⁰ 约为 1280×880 全屏重画 1000 次，是正常界面帧（通常 10⁶–10⁷）的百倍以上；超出时停止本帧其余的绘制并上报降级。
    /// GPU 后端用同一上限（实例按覆盖的像素计）。
    /// </summary>
    public const long MaxWorkPerFrame = 1L << 30;

    /// <summary>测试用：覆盖当前线程的每帧工作量上限。</summary>
    [ThreadStatic] internal static long? WorkBudgetOverride;

    /// <summary>当前帧（或最近一帧）已消耗的工作量（诊断与测试）。</summary>
    internal long FrameWork => _rasterizer.Work + _fillSink.Pixels + _filterWork;

    /// <summary>最近一帧的工作量（诊断与测量；下一次渲染之前保持有效）。</summary>
    public long LastFrameWork => FrameWork + _bandWork;

    /// <summary>
    /// 一个滤镜图层的最大面积（设备像素）。超出时不应用滤镜（按普通图层绘制）并上报降级：滤镜图层不受裁剪限制，
    /// 恶意的巨大图层否则要分配与之成正比的内存。
    /// </summary>
    public const long MaxFilterLayerPixels = 1L << 24;

    public RasterContext(Action<string>? degraded = null, GlyphCache? glyphCache = null)
        : this(degraded, glyphCache, null, null)
    {
    }

    RasterContext(Action<string>? degraded, GlyphCache? glyphCache, ShadowRasterizer.MaskCache? shadowCache, RoundClipCache? roundClipCache)
    {
        _degradedSink = degraded;
        // 同一帧内相同的降级信息只上报一次：恶意输入可以让同一种降级在一帧里出现数百万次
        _degraded = degraded is null ? null : ReportOnce;
        _glyphCache = glyphCache ?? new GlyphCache();
        _glyphRasterizer = new GlyphRasterizer(_rasterizer);
        _shadows = new ShadowRasterizer(_rasterizer, shadowCache);
        _roundClips = roundClipCache ?? new RoundClipCache();
    }

    void ReportOnce(string message)
    {
        if (_reportedThisFrame.Count < 1024 && _reportedThisFrame.Add(message)) _degradedSink!(message);
    }

    /// <summary>本上下文的渐变查找表缓存（测试与诊断用）。</summary>
    internal GradientLutCache GradientLuts => _luts;

    /// <summary>本上下文的渐变行颜色缓存（测试与诊断用）。</summary>
    internal GradientRowCache GradientRows => _gradientRows;

    /// <summary>测试用：关闭后渐变只走逐像素着色（用于断言缓存与否的输出逐字节相同）。</summary>
    internal bool GradientRowCacheEnabled { get; set; } = true;

    /// <summary>
    /// 测试用：关闭后不透明像素对齐的矩形渐变走通用路径（覆盖率数组 + 混合），用于断言快路径的输出逐字节相同。
    /// </summary>
    internal bool GradientFastPathEnabled { get; set; } = true;

    // 帧内复用的裁剪对象池与根表面（避免每条 ClipRect / PushLayer 分配 ClipState 与 Surface）
    readonly List<ClipState> _clipPool = new();
    int _clipPoolUsed;
    // RenderArea is sequential within one context, even when this worker
    // drains several regions. Only nested clips need a frame-long pool lease.
    readonly ClipState _areaClip = new(default);
    readonly Surface _rootSurface = new() { TrackContent = false };

    ClipState RentClip(PixelRect bounds, float[]? mask = null, PixelRect maskRect = default)
    {
        ClipState c;
        if (_clipPoolUsed < _clipPool.Count) c = _clipPool[_clipPoolUsed++];
        else { c = new ClipState(default); _clipPool.Add(c); _clipPoolUsed++; }
        c.Reset(bounds, mask, maskRect);
        return c;
    }

    // 帧内复用的路径裁剪遮罩（ClipPath）：与 _clipPool 同生命周期——引用它们的 ClipState 在 EndFrame 清空引用，
    // 所以帧开始 / 结束时整体归还；稳态帧（同样的裁剪路径）不再每次分配遮罩数组
    readonly List<float[]> _frameMasks = new();
    int _frameMasksUsed;
    int _frameMasksIdleFrames;
    const int MaskIdleFrames = 60;
    const int MaxPooledMaskFloats = 1 << 22;   // 单个遮罩上限 16 MB（约 2048×2048 的整窗裁剪）
    const long MaskPoolBudgetFloats = 1 << 22; // 闲置部分超出此总量时立即丢弃

    float[] RentFrameMask(int count)
    {
        if (count > MaxPooledMaskFloats) return new float[count];
        // 在本帧尚未占用的数组里取能装下的最小者
        int best = -1;
        for (int i = _frameMasksUsed; i < _frameMasks.Count; i++)
        {
            int len = _frameMasks[i].Length;
            if (len >= count && (best < 0 || len < _frameMasks[best].Length)) best = i;
        }
        float[] mask;
        if (best >= 0)
        {
            mask = _frameMasks[best];
            Array.Clear(mask, 0, count);
        }
        else
        {
            mask = new float[count];
            _frameMasks.Add(mask);
            best = _frameMasks.Count - 1;
        }
        // 换到已占用区的末尾
        (_frameMasks[best], _frameMasks[_frameMasksUsed]) = (_frameMasks[_frameMasksUsed], _frameMasks[best]);
        _frameMasksUsed++;
        return mask;
    }

    /// <summary>
    /// 帧结束归还路径遮罩。条带在工作线程间动态分配，本帧没用到的数组下一帧可能又用到，所以连续闲置一段时间才丢弃；
    /// 池内总量超过上限（例如裁剪尺寸逐帧变化的动画不断换新数组）时立即丢弃闲置部分。
    /// </summary>
    void ReleaseFrameMasks()
    {
        int idle = _frameMasks.Count - _frameMasksUsed;
        if (idle > 0)
        {
            long floats = 0;
            foreach (var m in _frameMasks) floats += m.Length;
            if (++_frameMasksIdleFrames > MaskIdleFrames || floats > MaskPoolBudgetFloats)
            {
                _frameMasks.RemoveRange(_frameMasksUsed, idle);
                _frameMasksIdleFrames = 0;
            }
        }
        else _frameMasksIdleFrames = 0;
        _frameMasksUsed = 0;
    }

    ClipState RentClip(PixelRect bounds, RoundRectMask roundMask, ClipState? parent, int roundOffsetX = 0, int roundOffsetY = 0)
    {
        ClipState c;
        if (_clipPoolUsed < _clipPool.Count) c = _clipPool[_clipPoolUsed++];
        else { c = new ClipState(default); _clipPool.Add(c); _clipPoolUsed++; }
        c.Reset(bounds, roundMask, parent, roundOffsetX, roundOffsetY);
        return c;
    }

    ClipState ClipWithBounds(ClipState clip, PixelRect bounds)
    {
        var intersection = clip.Bounds.Intersect(bounds);
        if (intersection.Equals(clip.Bounds)) return clip;
        ClipState c;
        if (_clipPoolUsed < _clipPool.Count) c = _clipPool[_clipPoolUsed++];
        else { c = new ClipState(default); _clipPool.Add(c); _clipPoolUsed++; }
        return clip.WithBoundsPooled(bounds, c);
    }

    internal void EndFrame()
    {
        _activeCurve = null;
        _activePrimitives = null;
        _scheduledBatch = null;
        _surface = null!;
        _rootSurface.Clear();
        _gradientShader.Clear();
        _imageShader.Clear();
        _bitmapRowShader.Clear();
        _lastColorFace = null;
        _lastColorTables = null;
        _lastGlyphBucket = null;
        for (int i = 0; i < _clipPoolUsed; i++) _clipPool[i].ClearReferences();
        _clipPoolUsed = 0;
        if (_clipPool.Count > 256) _clipPool.RemoveRange(256, _clipPool.Count - 256);
        ReleaseFrameMasks();
    }

    sealed class Surface
    {
        public Surface() { }
        public Bitmap Bitmap { get; private set; } = null!;
        public int OffsetX { get; private set; }
        public int OffsetY { get; private set; }
        public int Width { get; private set; }
        public int Height { get; private set; }
        /// <summary>是否追踪写入内容包围盒。根表面从不读取 <see cref="ContentBounds"/>，关闭后可省去每扫描行的矩形并集开销。</summary>
        public bool TrackContent { get; init; } = true;

        /// <summary>位图内本帧被任何绘制路径写过的像素的包围盒（位图局部坐标）。盒外保证仍是初始的透明像素。</summary>
        public PixelRect ContentBounds { get; private set; }

        public void Reset(Bitmap bitmap, int offsetX, int offsetY, int width, int height)
        {
            Bitmap = bitmap;
            OffsetX = offsetX;
            OffsetY = offsetY;
            Width = width;
            Height = height;
            ContentBounds = default;
        }

        public void Clear() => Bitmap = null!;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void MarkContent(int x, int y, int width, int height)
        {
            if (!TrackContent || width <= 0 || height <= 0) return;
            ContentBounds = ContentBounds.Union(new PixelRect(x, y, width, height));
        }
    }

    readonly struct State
    {
        public State(Matrix3x2 ctm, ClipState clip, bool isLayer, float opacity = 1f) { Ctm = ctm; Clip = clip; IsLayer = isLayer; Opacity = opacity; }
        public Matrix3x2 Ctm { get; }
        public ClipState Clip { get; }
        public bool IsLayer { get; }
        public float Opacity { get; }
        public State With(Matrix3x2 ctm) => new(ctm, Clip, IsLayer, Opacity);
        public State With(ClipState clip) => new(Ctm, clip, IsLayer, Opacity);
        public State WithOpacity(float opacity) => new(Ctm, Clip, IsLayer, opacity);
    }

    sealed class LayerFrame
    {
        public Surface? Parent;
        public Surface? Layer;
        /// <summary>跨帧复用的表面对象，避免每次 PushLayer 分配新的 Surface。</summary>
        public readonly Surface OwnedSurface = new();
        public float Opacity;
        public BlendMode BlendMode;
        public bool Offscreen;

        /// <summary>滤镜图层：滤镜、录制时的变换、离屏范围与滤镜的范围上限（见 <see cref="FilterPlan"/>）。</summary>
        public Filter? Filter;
        public Matrix3x2 Ctm;
        public PixelRect FilterLimit;

        /// <summary>液态玻璃操作的默认形状：图层范围（局部坐标）；未指定范围时为空。</summary>
        public RoundRect? FilterShape;

        /// <summary>透视图层（<see cref="DrawOp.PushPerspectiveLayer"/>）参数。</summary>
        public bool IsPerspective;
        public Matrix4x4 PerspectiveTransform;
        public Matrix3x2 PerspectiveOuterCtm;
        public Rect PerspectiveLocalRect;
        public float PerspectiveScale;
        public bool PerspectiveBackfaceHidden;
        public bool PerspectiveAntiAlias;
        public PixelRect SavedWindow;

        /// <summary>归还到复用池之前清空所有字段（不留下位图与父表面的引用）。</summary>
        public void Reset()
        {
            Parent = null;
            Layer = null;
            OwnedSurface.Clear();
            Opacity = 0;
            BlendMode = default;
            Offscreen = false;
            Filter = null;
            Ctm = default;
            FilterLimit = default;
            FilterShape = null;
            IsPerspective = false;
            PerspectiveTransform = default;
            PerspectiveOuterCtm = default;
            PerspectiveLocalRect = default;
            PerspectiveScale = 0;
            PerspectiveBackfaceHidden = false;
            PerspectiveAntiAlias = false;
            SavedWindow = default;
        }
    }

    /// <summary>把 DisplayList 画到位图上。DisplayList 坐标乘以 scale 得到设备像素。</summary>
    public void Render(DisplayList list, Bitmap target, double scale, in RenderOptions options,
        LcdPixelGeometry lcdGeometry = LcdPixelGeometry.Unknown, bool measureRasterArea = false, bool retainFrame = false)
    {
        var full = new PixelRect(0, 0, target.Width, target.Height);
        _frameCommands = 0;
        _frameRasterPixels = 0;
        LastFrameRasterAreaPixels = 0;
        LastFrameBlitCalls = 0;
        LastFrameBlitPixels = 0;
        // 受损区域可以分解成多个互不相连的矩形（纯滚动帧：新露出的条带 + 滚动条条带；以及多个不相连的损伤区）。
        // 包围盒可能远大于各矩形之和，只按包围盒重画会失去像素复用的意义；每个矩形单独清屏 + 重放（光栅结果与裁剪无关，见 Rasterizer）。
        //
        // 但逐矩形重放要把命令流遍历 N 遍：矩形填充 / 图片的剔除很便宜（裁剪范围与区域求交后直接返回），
        // 路径填充与描边却每次都要展平。因此只在面积节省明显时分解，否则按包围盒重放一次——像素结果相同。
        _activeCurve = null;
        _activePrimitives = null;
        _bandIncomplete = false;
        bool canRetain = retainFrame && scale == 1 && !target.IsDisposed && WorkBudgetOverride is null &&
            options.Damage is null && options.DamageRects is null && options.Shift is null && options.VisualSlots is null;
        if (!canRetain) InvalidateRetainedFrame();
        bool multi = options.DamageRects is { Count: > 0 };
        var single = (options.Damage is { } dmg ? dmg : full).Intersect(full);
        int areaCount = 0;
        bool useMulti = multi && PrepareDamageAreas(options.DamageRects!, full, out areaCount);
        if (!multi && single.IsEmpty) return;
        if (multi && areaCount == 0) return;            // 分解里没有与目标相交的区域

        // 上一帧的所有分带都已退出。工作线程的 BeginFrame 不能重置共享租约。
        _glyphCache.NextEpoch();
        _roundClips.BeginFillFrame();
        BeginFrame(target, scale, WorkBudgetOverride ?? MaxWorkPerFrame, lcdGeometry);
        _visualSlots = options.VisualSlots;
        PrepareFillRun(list, (float)scale);
        _bandCommands = 0;
        _bandRasterPixels = 0;
        _bandWork = 0;
        LastFrameBands = 0;
        LastJoinTicks = LastQueueTicks = LastTailTicks = 0;
        LastHelpers = LastAdmittedHelpers = LastSharedWidth = LastExtraClaims = LastCallerRecovery = LastExtraLimit = 0;
        LastOwnerCpuTicks = LastHelperCpuTicks = LastOwnerOffCpuTicks = LastHelperOffCpuTicks = 0;
        ReusedCircleCommands = 0;
        if (canRetain)
        {
            if (RetainedCurve.TryFind(list, full, out var curve, out var offset, out var count))
            {
                _retainedPrimitives?.Invalidate();
                var retained = _retainedCurve ??= new RetainedCurve();
                if (retained.Prepare(list, curve, offset, count, options.ClearColor, target.Version, full, out var damage))
                {
                    _activeCurve = retained;
                    single = damage;
                }
            }
            else
            {
                _retainedCurve?.Invalidate();
                if (RetainedPrimitives.Candidate(list))
                {
                    var primitives = _retainedPrimitives ??= new RetainedPrimitives();
                    if (primitives.Prepare(list, options.ClearColor, target.Version, full, _damageAreas, out areaCount))
                    {
                        _activePrimitives = primitives;
                        useMulti = areaCount > 1;
                        single = areaCount == 0 ? default : _damageAreas[0];
                    }
                }
                else _retainedPrimitives?.Invalidate();
            }
        }
        // 纯滚动快路径：先把上一帧的像素搬到新位置，再只重画受损区域（新露出的条带、滚动条）。
        // 只有 Damage 非空（局部光栅化）时才搬移；整帧重画时搬移没有意义。
        if (options.Damage is not null && options.Shift is { } shift)
        {
            long moved = FramebufferBlit.Shift(target, shift, useMulti ? _damageAreas.AsSpan(0, areaCount) : default);
            if (moved > 0)
            {
                LastFrameBlitCalls = 1;
                LastFrameBlitPixels = moved;
            }
        }
        if (useMulti)
        {
            for (int i = 0; i < areaCount; i++)
            {
                var area = _damageAreas[i];
                if (measureRasterArea) LastFrameRasterAreaPixels += (long)area.Width * area.Height;
                RenderAreaBanded(list, target, scale, area, options.ClearColor);
            }
        }
        else if (!single.IsEmpty)
        {
            if (measureRasterArea) LastFrameRasterAreaPixels = (long)single.Width * single.Height;
            RenderAreaBanded(list, target, scale, single, options.ClearColor);
            if (_activeCurve is { Column: > 0 } active)
            {
                var suffix = active.FinishTiles(full.Width);
                if (!suffix.IsEmpty)
                {
                    if (measureRasterArea) LastFrameRasterAreaPixels += (long)suffix.Width * suffix.Height;
                    RenderAreaBanded(list, target, scale, suffix, options.ClearColor);
                }
            }
        }
        bool complete = !_budgetReported && !_bandIncomplete;
        var curveDone = complete ? _activeCurve : null;
        var primitivesDone = complete ? _activePrimitives : null;
        _frameRasterPixels = _fillSink.RasterPixels;
        _visualSlots = null;
        EndFrame();
        // 目标位图的内容变了：把它当作图片画的缓存（按版本做键）随之失效
        if ((curveDone is null && primitivesDone is null) || !single.IsEmpty) target.Invalidate();
        primitivesDone?.Commit(target.Version);
        curveDone?.Commit(target.Version);
    }

    /// <summary>帧开始：绑定目标、重置预算与统计。主上下文与并行条带的工作上下文都从这里开始一帧。</summary>
    void BeginFrame(Bitmap target, double scale, long workBudget, LcdPixelGeometry lcdGeometry)
    {
        _lcdGeometry = lcdGeometry;
        _frameCommands = 0;
        _frameRasterPixels = 0;
        _clipPoolUsed = 0;
        _frameMasksUsed = 0;
        if (_localFills is not null) Array.Clear(_localFills, 0, _localFills.Length);
        _rootSurface.Reset(target, 0, 0, target.Width, target.Height);
        _surface = _rootSurface;
        // 行颜色是按设备像素算的：目标尺寸或缩放变了，旧条目全部作废（缓存也随之重新计数）
        if (target.Width != _rowCacheWidth || target.Height != _rowCacheHeight || !scale.Equals(_rowCacheScale))
        {
            _rowCacheWidth = target.Width;
            _rowCacheHeight = target.Height;
            _rowCacheScale = scale;
            _gradientRows.Clear();
        }
        _window = new PixelRect(0, 0, target.Width, target.Height);
        _layerDepth = 0;
        _commandBudget = MaxCommandsPerFrame;
        _workBudget = workBudget;
        _rasterizer.Work = 0;
        _fillSink.Pixels = 0;
        _fillSink.RasterPixels = 0;
        _filterWork = 0;
        _budgetReported = false;
        _reportedThisFrame.Clear();
        BeginImageFrame();
    }

    /// <summary>
    /// 把调用方给出的受损矩形整理成互不重叠、可分别重画的区域：与目标求交，只在合并包围盒不扩大总面积时合并，
    /// 否则裁切掉重叠部分（避免 L 形相邻条带如底边滚动条带 + 右侧滚动条外扩 1px 重叠后被并成整屏包围盒）。
    /// 返回 true 时 <see cref="_damageAreas"/> 的前 <paramref name="count"/> 个区域应分别重画；false 时按包围盒重放一次。
    /// </summary>
    bool PrepareDamageAreas(IReadOnlyList<PixelRect> rects, PixelRect full, out int count)
    {
        var areas = _damageAreas;
        count = 0;
        // 局部工作队列（数量极少，最多 MaxDamageAreas）
        Span<PixelRect> pending = stackalloc PixelRect[MaxDamageAreas * 2];
        int pendingCount = 0;
        for (int i = 0; i < rects.Count; i++)
        {
            var area = rects[i].Intersect(full);
            if (area.IsEmpty) continue;
            if (pendingCount >= pending.Length) return false;
            pending[pendingCount++] = area;
        }
        Span<PixelRect> cutExisting = stackalloc PixelRect[4];
        Span<PixelRect> cutArea = stackalloc PixelRect[4];
        int head = 0;
        nextArea:
        while (head < pendingCount)
        {
            var area = pending[head++];
            if (area.IsEmpty) continue;
            for (int j = 0; j < count; j++)
            {
                var existing = areas[j];
                var inter = existing.Intersect(area);
                if (inter.IsEmpty) continue;
                // 已经完全包含：直接丢弃
                if (inter == area) continue nextArea;
                if (inter == existing)
                {
                    areas[j] = areas[--count];
                    j--;
                    continue;
                }
                var u = existing.Union(area);
                long unionArea = (long)u.Width * u.Height;
                long sumArea = (long)existing.Width * existing.Height + (long)area.Width * area.Height;
                if (unionArea <= sumArea)
                {
                    // 合并包围盒不增加像素：用并集取代并重新进入队列，确保与其余区域也不重叠
                    areas[j] = areas[--count];
                    if (pendingCount >= pending.Length) return false;
                    pending[pendingCount++] = u;
                    continue nextArea;
                }
                // L 形 / 十字重叠：优先选择只切出 1 块的一侧（常见：水平滚动条带与垂直滚动条边带）
                int ce = SubtractRect(existing, inter, cutExisting);
                if (ce == 1)
                {
                    areas[j] = cutExisting[0];
                    continue;
                }
                int ca = SubtractRect(area, inter, cutArea);
                if (pendingCount + ca > pending.Length) return false;
                for (int k = 0; k < ca; k++) pending[pendingCount++] = cutArea[k];
                continue nextArea;
            }
            if (count >= MaxDamageAreas) return false; // 矩形太多：退回包围盒
            areas[count++] = area;
        }
        if (count <= 1) return false;
        long sum = 0;
        var box = default(PixelRect);
        for (int i = 0; i < count; i++)
        {
            sum += (long)areas[i].Width * areas[i].Height;
            box = box.Union(areas[i]);
        }
        // 面积至少省四分之一才值得把命令流多遍历一遍（路径填充 / 描边每次都要展平）
        return sum * 4 <= (long)box.Width * box.Height * 3;
    }

    /// <summary>从 <paramref name="rect"/> 减去其内部矩形 <paramref name="cut"/>，得到 0..4 块互不重叠的剩余矩形。</summary>
    static int SubtractRect(PixelRect rect, PixelRect cut, Span<PixelRect> dst)
    {
        int n = 0;
        if (cut.Y > rect.Y) dst[n++] = PixelRect.FromLTRB(rect.X, rect.Y, rect.Right, cut.Y);
        if (rect.Bottom > cut.Bottom) dst[n++] = PixelRect.FromLTRB(rect.X, cut.Bottom, rect.Right, rect.Bottom);
        if (cut.X > rect.X) dst[n++] = PixelRect.FromLTRB(rect.X, cut.Y, cut.X, cut.Bottom);
        if (rect.Right > cut.Right) dst[n++] = PixelRect.FromLTRB(cut.Right, cut.Y, rect.Right, cut.Bottom);
        return n;
    }

    void RenderArea(DisplayList list, Bitmap target, double scale, PixelRect area, Color clearColor)
    {
        _stack.Clear();
        _layers.Clear();
        _visualSlotStack.Clear();
        _layerDepth = 0;
        _areaClip.Reset(area);
        _state = new State(Matrix3x2.CreateScale((float)scale), _areaClip, false);
        // 首条命令整块覆盖区域时，清屏的像素会被它完全覆盖：跳过清屏（结果逐字节相同）。
        // 预算检查与 Replay 的命令循环一致——首条命令会被跳过时不能省清屏，否则区域保持旧内容。
        var ctm = _state.Ctm;
        bool firstCovers = _commandBudget > 0 && FrameWork <= _workBudget && FirstFillCoversArea(list, area, ctm);
        if (!firstCovers) ClearArea(target, area, clearColor);
        Replay(list, 0);
        // 损坏的输入可能留下未关闭的合成槽与图层：合成回去并释放离屏位图
        while (_visualSlotStack.Count > 0) PopVisualSlot();
        while (_layers.Count > 0) PopLayer();
    }

    /// <summary>
    /// 首条绘制命令是否为不透明、无裁剪、无变换的矩形填充，并且覆盖整个 <paramref name="area"/>：此时清屏的像素会被
    /// 随后的填充整块覆盖，可以跳过清屏（结果逐字节相同）。判断条件与 <see cref="FillRect"/> 的纯色快路径一致：
    /// 无画刷、Src / SrcOver、覆盖率恰为 1（边落在整像素上）、预处理后不透明。
    /// </summary>
    static bool FirstFillCoversArea(DisplayList list, PixelRect area, in Matrix3x2 ctm)
    {
        var reader = list.GetReader();
        if (!reader.MoveNext() || reader.Op != DrawOp.FillRect) return false;
        var c = reader.Read<FillRectCmd>();
        if (c.Paint.BrushRef >= 0 || c.Paint.BlendMode is not (BlendMode.Src or BlendMode.SrcOver)) return false;
        var p = Shader.Premultiply(c.Paint.Color);
        if (c.Paint.BlendMode == BlendMode.SrcOver && !(p.W >= 1f)) return false;
        // 与 RectArea 相同：不抗锯齿时边先对齐到整像素
        bool aa = (reader.Flags & DrawFlags.AntiAlias) != 0;
        var dev = c.Rect.TransformBounds(ctm);
        if (!aa)
            dev = Rect.FromLTRB(MathF.Round(dev.Left), MathF.Round(dev.Top), MathF.Round(dev.Right), MathF.Round(dev.Bottom));
        return IsInt(dev.Left) && IsInt(dev.Top) && IsInt(dev.Right) && IsInt(dev.Bottom)
            && dev.Left <= area.X && dev.Top <= area.Y && dev.Right >= area.Right && dev.Bottom >= area.Bottom;
    }

    static void ClearArea(Bitmap target, PixelRect area, Color color)
    {
        var p = Shader.Premultiply(color);
        byte r = ToByte(p.X), g = ToByte(p.Y), b = ToByte(p.Z), a = ToByte(p.W);
        if (target.Format == PixelFormat.Bgra8888) (r, b) = (b, r);
        for (int y = area.Y; y < area.Bottom; y++)
            Kernels.FillPixels(target.GetRow(y).Slice(area.X * 4, area.Width * 4), r, g, b, a);
    }

    bool ConsumeDrawBudget()
    {
        if (--_commandBudget < 0)
        {
            if (!_budgetReported) _degraded?.Invoke($"More than {MaxCommandsPerFrame} draw commands in one frame (including nested display lists); the rest were skipped.");
            _budgetReported = true;
            return false;
        }
        if (FrameWork > _workBudget)
        {
            if (!_budgetReported) _degraded?.Invoke($"Frame exceeded the work limit of {_workBudget} pixel operations; the rest of the frame was skipped.");
            _budgetReported = true;
            _commandBudget = 0;
            return false;
        }
        return true;
    }

    void Replay(DisplayList list, int depth)
    {
        var reader = list.GetReader();
        LayerIsolation.Summary? isolation = null;
        int layerIndex = 0;
        replay: while (reader.MoveNext())
        {
            _frameCommands++;
            if (!ConsumeDrawBudget()) return;
            bool aa = (reader.Flags & DrawFlags.AntiAlias) != 0;
            switch (reader.Op)
            {
                case DrawOp.Save:
                    _stack.Push(_state);
                    // 透明度随状态继承：单图元合成槽的透明度折算在 State 里，绘制常被 Save / 裁剪包着
                    _state = new State(_state.Ctm, _state.Clip, false, _state.Opacity);
                    break;
                case DrawOp.Restore:
                    if (_stack.Count > 0) _state = _stack.Pop();
                    break;
                case DrawOp.Translate:
                {
                    var c = reader.Read<TranslateCmd>();
                    // 设备空间的整数增量精确累加（MatrixExtensions.PreTranslate）：不同平移组合下的同一局部坐标逐位相同
                    _state = _state.With(_state.Ctm.PreTranslate(c.Dx, c.Dy));
                    break;
                }
                case DrawOp.Transform:
                    _state = _state.With(reader.Read<TransformCmd>().Matrix * _state.Ctm);
                    break;
                case DrawOp.ClipRect:
                    ClipRect(reader.Read<ClipRectCmd>().Rect, aa);
                    break;
                case DrawOp.ClipRoundRect:
                {
                    var c = reader.Read<ClipRoundRectCmd>();
                    if (c.Shape.IsRect) ClipRect(c.Shape.Rect, aa);
                    else ClipRoundRect(c.Shape, aa);
                    break;
                }
                case DrawOp.ClipPath:
                    ClipPath(reader.GetResource<VectorPath>(reader.Read<ClipPathCmd>().PathRef), aa);
                    break;
                case DrawOp.FillRect:
                {
                    if (_scheduledBatch is { } stack && stack.StackStart == reader.Index &&
                        _commandBudget >= list.CommandCount - reader.Index - 1)
                    {
                        if (_pairOwner is { } owner) owner.DrawSharedBars(this, reader);
                        else stack.ReplayStack(this, list);
                        break replay;
                    }
                    var c = reader.Read<FillRectCmd>();
                    FillRect(c.Rect, c.Paint, reader.GetBrush(c.Paint), aa);
                    break;
                }
                case DrawOp.FillEllipse:
                {
                    var c = reader.Read<FillEllipseCmd>();
                    FillEllipse(c.Rect, c.Paint, reader.GetBrush(c.Paint), aa);
                    break;
                }
                case DrawOp.FillCircleInstances:
                {
                    var circles = reader.GetCircleInstances();
                    var paint = reader.Read<PaintData>();
                    var indices = _scheduledBatch is { } plan ? plan.Items(reader.Index, _jobIndex) : default;
                    int length = _scheduledBatch is null ? circles.Length : indices.Length;
                    for (int i = 0; i < length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget()) break replay;
                        ref readonly var item = ref circles[indices.IsEmpty ? i : indices[i]];
                        paint.Color = item.Color;
                        FillEllipse(item.Bounds, paint, null, aa, circles.Length >= 8);
                    }
                    break;
                }
                case DrawOp.FillCircleUnion:
                {
                    var c = reader.Read<FillBatchCmd>();
                    if (_state.Clip.IsEmpty) break;
                    var sink = PrepareSink(c.Paint, reader.GetBrush(c.Paint));
                    if (sink is null) break;
                    if (_scheduledBatch?.MarkerPolygon(reader.Index) is { } markers)
                    {
                        _rasterizer.Fill(markers, FillRule.NonZero, aa, _state.Clip.Bounds, _window, sink, index: _scheduledBatch.MarkerIndex);
                        break;
                    }
                    var builder = (_circleUnion ??= new()).GetBuilder(reader.GetPoints(), c.Radius);
                    _poly.Clear();
                    Flattener.FlattenToPolygons(builder.WrittenVerbs, builder.WrittenPoints, _state.Ctm,
                        Flattener.DefaultTolerance, _poly, CullRect.FromPixels(_window, 1));
                    _rasterizer.Fill(_poly, FillRule.NonZero, aa, _state.Clip.Bounds, _window, sink);
                    break;
                }
                case DrawOp.FillRoundRects:
                {
                    var c = reader.Read<FillBatchCmd>();
                    var rects = reader.GetRects();
                    var brush = reader.GetBrush(c.Paint);
                    for (int i = 0; i < rects.Length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget()) break replay;
                        if (_state.Clip.IsEmpty || !IntersectsClip(rects[i])) continue;
                        FillRoundRect(new RoundRect(rects[i], c.Radius), c.Paint, brush, aa, rects.Length >= 8);
                    }
                    break;
                }
                case DrawOp.FillRects:
                {
                    if (_pairOwner is { } owner)
                    {
                        owner.DrawSharedBars(this, reader);
                        break replay;
                    }
                    var c = reader.Read<FillBatchCmd>();
                    var rects = reader.GetRects();
                    var brush = reader.GetBrush(c.Paint);
                    if (aa && brush is null && c.Paint.BlendMode == BlendMode.SrcOver && !_state.Clip.HasMask
                        && _state.Ctm.IsScaleTranslate() && Kernels.Active != SimdTier.Scalar && Vector.IsHardwareAccelerated)
                    {
                        ReadOnlySpan<ushort> ordinals = default;
                        if (!rects.IsEmpty && _scheduledBatch is { IndexedColumns: true } plan && _commandBudget >= rects.Length)
                        {
                            ordinals = plan.SelectColumn(reader.Index, _jobIndex, out int start, out int length);
                            // The opcode already paid for the first rectangle. Preserve the
                            // skipped commands' cost; near exhaustion use ordinary replay.
                            _commandBudget -= rects.Length - Math.Max(1, length);
                            if (length == 0) break;
                            if (ordinals.IsEmpty) rects = rects.Slice(start, length);
                        }
                        if (!FillRectBatch(rects, c.Paint, ordinals)) break replay;
                        break;
                    }
                    for (int i = 0; i < rects.Length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget()) break replay;
                        FillRect(rects[i], c.Paint, brush, aa);
                    }
                    break;
                }
                case DrawOp.FillCircles:
                {
                    var c = reader.Read<FillBatchCmd>();
                    var brush = reader.GetBrush(c.Paint);
                    float r = c.Radius;
                    var centers = reader.GetPoints();
                    var indices = _scheduledBatch is { } plan ? plan.Items(reader.Index, _jobIndex) : default;
                    if (_scheduledBatch is not null && indices.IsEmpty) break;
                    if (centers.Length >= 8 && r is >= 1 and <= 32 && r == MathF.Truncate(r)
                        && _state.Ctm.IsIdentity && !_state.Clip.HasMask && brush is null
                        && c.Paint.BlendMode == BlendMode.SrcOver)
                    {
                        if (!FillCircleBatch(centers, (int)r, c.Paint, aa, indices)) break replay;
                        break;
                    }
                    int length = indices.IsEmpty ? centers.Length : indices.Length;
                    for (int i = 0; i < length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget()) break replay;
                        var p = centers[indices.IsEmpty ? i : indices[i]];
                        FillEllipse(new Rect(p.X - r, p.Y - r, 2 * r, 2 * r), c.Paint, brush, aa, centers.Length >= 8);
                    }
                    break;
                }
                case DrawOp.DrawCurve:
                {
                    var c = reader.Read<DrawCurveCmd>();
                    var points = reader.GetPoints();
                    bool filled = false;
                    var window = CullRect.FromPixels(_window, 1);
                    if ((c.Parts & CurveFlags.Fill) != 0)
                    {
                        var area = Rect.FromLTRB(c.Bounds.Left, MathF.Min(c.Bounds.Top, c.Baseline),
                            c.Bounds.Right, MathF.Max(c.Bounds.Bottom, c.Baseline));
                        if (IntersectsClip(area) && PrepareSink(c.Fill, reader.GetBrush(c.Fill)) is { } sink)
                        {
                            if (_activeCurve is null)
                                Flattener.FlattenArea(points, (c.Parts & CurveFlags.Smooth) != 0, c.Baseline, _state.Ctm, _poly, window);
                            _rasterizer.Fill(_activeCurve?.Area ?? _poly, FillRule.NonZero, (c.Parts & CurveFlags.FillAntiAlias) != 0,
                                _state.Clip.Bounds, _window, sink, _activeCurve?.Column ?? 0, _activeCurve?.FillCarry, _activeCurve?.AreaIndex);
                            filled = true;
                        }
                        if ((c.Parts & CurveFlags.Stroke) == 0) break;
                        if (!ConsumeDrawBudget()) break replay;
                    }
                    var stroke = reader.GetResource<Stroke>(c.StrokeRef);
                    float scale = _state.Ctm.MaxScale();
                    if (scale <= 0 || !IntersectsClip(c.Bounds.Inflate(stroke.Outset))) break;
                    if (_activeCurve is { } retained)
                    {
                        if (PrepareSink(c.Line, null) is { } lineSink)
                            _rasterizer.Fill(retained.Outline, FillRule.NonZero, (c.Parts & CurveFlags.StrokeAntiAlias) != 0,
                                _state.Clip.Bounds, _window, lineSink, retained.Column, retained.StrokeCarry, retained.OutlineIndex);
                        break;
                    }
                    var cull = LocalCull(_window, _state.Ctm, stroke);
                    float tol = Flattener.DefaultTolerance / scale;
                    _polylines.Clear();
                    var line = _polylines.Rent().Points;
                    // The two added baseline vertices are not part of the stroke. Outside
                    // this window the local and device culling rules may have diverged.
                    if (filled && _state.Ctm.IsIdentity && window.Contains(c.Bounds.TopLeft) && window.Contains(c.Bounds.BottomRight)
                        && (cull is null || cull.Value.Contains(c.Bounds.TopLeft) && cull.Value.Contains(c.Bounds.BottomRight)))
                    {
                        line.AddRange(_poly.Points[..^2]);
                    }
                    else Flattener.FlattenCurve(points, tol, stroke.Dashes is null ? cull : null, line);
                    StrokePolylines(c.Line, reader.GetBrush(c.Line), stroke,
                        (c.Parts & CurveFlags.StrokeAntiAlias) != 0, tol, cull);
                    break;
                }
                case DrawOp.DrawPolyline:
                {
                    var c = reader.Read<DrawPolylineCmd>();
                    if (_scheduledBatch is { } plan && plan.DrawOutline(this, reader.Index, c.Paint, aa)) break;
                    var stroke = reader.GetResource<Stroke>(c.StrokeRef);
                    StrokeOpenPolyline(reader.GetPoints(), c.Paint, reader.GetBrush(c.Paint), stroke, aa);
                    break;
                }
                case DrawOp.FillRoundRect:
                {
                    var c = reader.Read<FillRoundRectCmd>();
                    if (!_state.Clip.IsEmpty && IntersectsClip(c.Shape.Rect))
                        FillRoundRect(c.Shape, c.Paint, reader.GetBrush(c.Paint), aa);
                    break;
                }
                case DrawOp.StrokeRect:
                {
                    var c = reader.Read<StrokeRectCmd>();
                    var stroke = reader.GetResource<Stroke>(c.StrokeRef);
                    if (!_state.Clip.IsEmpty && IntersectsClip(c.Rect.Inflate(stroke.Outset)))
                        StrokePath(RectPath(c.Rect), c.Paint, reader.GetBrush(c.Paint), stroke, aa);
                    break;
                }
                case DrawOp.StrokeRoundRect:
                {
                    var c = reader.Read<StrokeRoundRectCmd>();
                    var stroke = reader.GetResource<Stroke>(c.StrokeRef);
                    if (!_state.Clip.IsEmpty && IntersectsClip(c.Shape.Rect.Inflate(stroke.Outset)))
                        StrokeRoundRect(c.Shape, c.Paint, reader.GetBrush(c.Paint), stroke, aa);
                    break;
                }
                case DrawOp.DrawLines:
                {
                    var c = reader.Read<DrawPolylineCmd>();
                    var lines = reader.GetLines();
                    var stroke = reader.GetResource<Stroke>(c.StrokeRef);
                    var brush = reader.GetBrush(c.Paint);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget()) break replay;
                        DrawSegment(lines[i], c.Paint, brush, stroke, aa);
                    }
                    break;
                }
                case DrawOp.DrawLine:
                {
                    var c = reader.Read<DrawLineCmd>();
                    DrawSegment(new(c.P0, c.P1), c.Paint, reader.GetBrush(c.Paint), reader.GetResource<Stroke>(c.StrokeRef), aa);
                    break;
                }
                case DrawOp.FillPath:
                {
                    var c = reader.Read<FillPathCmd>();
                    FillPath(reader.GetResource<VectorPath>(c.PathRef), c.Paint, reader.GetBrush(c.Paint), aa,
                        EdgeCoverage.Exponent(reader.Flags));
                    break;
                }
                case DrawOp.StrokePath:
                {
                    var c = reader.Read<StrokePathCmd>();
                    StrokePath(reader.GetResource<VectorPath>(c.PathRef), c.Paint, reader.GetBrush(c.Paint), reader.GetResource<Stroke>(c.StrokeRef), aa,
                        EdgeCoverage.Exponent(reader.Flags));
                    break;
                }
                case DrawOp.DrawGlyphRun:
                {
                    var c = reader.Read<DrawGlyphRunCmd>();
                    DrawGlyphRun(reader.GetGlyphRun(c), c.Origin, c.Paint, reader.GetBrush(c.Paint), aa);
                    break;
                }
                case DrawOp.DrawGlyphRunInline:
                {
                    var c = reader.Read<DrawGlyphRunInlineCmd>();
                    var face = reader.GetInlineGlyphRun(in c, out var xs, out var glyphs, out var variation);
                    DrawGlyphRunInline(face, c.Size, c.RunFlags, glyphs, xs, c.Origin, c.Paint, reader.GetBrush(c.Paint), aa, variation);
                    break;
                }
                case DrawOp.DrawLiveTextSlot:
                {
                    var c = reader.Read<DrawLiveTextSlotCmd>();
                    if (_visualSlots is { } slots && slots.TryGetTextSlot(c.SlotId, c.Generation, out var lt) && lt.Face is { } face)
                        DrawGlyphRunInline(face, lt.Size, lt.RunFlags, lt.Glyphs.AsSpan(0, lt.Count), lt.Xs.AsSpan(0, lt.Count), lt.Origin, in lt.Paint, null, aa, lt.Variation);
                    break;
                }
                case DrawOp.DrawBoxShadow:
                    BoxShadow(reader.Read<BoxShadowCmd>());
                    break;
                case DrawOp.DrawImage:
                {
                    var c = reader.Read<DrawImageCmd>();
                    DrawImage(c, reader.GetImage(c), aa);
                    break;
                }
                case DrawOp.DrawGpuSurface:
                {
                    var c = reader.Read<DrawGpuSurfaceCmd>();
                    DrawGpuSurface(c, reader.GetGpuSurface(c), aa);
                    break;
                }
                case DrawOp.DrawVertices:
                {
                    var c = reader.Read<DrawVerticesCmd>();
                    DrawVertices(c, reader.GetVertexMesh(c), reader.GetVerticesImage(c));
                    break;
                }
                case DrawOp.PushLayer:
                {
                    var c = reader.Read<PushLayerCmd>();
                    int index = layerIndex++;
                    var filter = c.HasFilter != 0 ? reader.GetResource<Filter>(c.FilterRef) : null;
                    // 不透明度为 1 的 SrcOver 组只在组内有读目标的绘制时才需要离屏（见 LayerIsolation）；滤镜图层总是离屏
                    bool isolate = filter is not null || c.Opacity < 1f || c.BlendMode != BlendMode.SrcOver
                        || (isolation ??= LayerIsolation.Analyze(list)).Needs(index);
                    PushLayer(c, isolate, filter);
                    break;
                }
                case DrawOp.PushPerspectiveLayer:
                {
                    var c = reader.Read<PushPerspectiveLayerCmd>();
                    PushPerspectiveLayer(c, aa);
                    break;
                }
                case DrawOp.PopLayer:
                    PopLayer();
                    break;
                case DrawOp.PushVisualSlot:
                {
                    if (depth == 0 && _fillRun is { Active: true } run && reader.Index == run.Start
                        && TryReplayFillRun(run, ref reader))
                    {
                        if (_budgetReported && _commandBudget == 0) return;
                        break;
                    }
                    var c = reader.Read<PushVisualSlotCmd>();
                    if (c.Flags == 0 && TryReplayTranslatedFill(in c, ref reader))
                    {
                        if (_budgetReported && _commandBudget == 0) return;
                        break;
                    }
                    if (!PushVisualSlot(in c, in reader))
                    {
                        int skip = 1;
                        while (skip > 0 && reader.MoveNext())
                        {
                            if (reader.Op == DrawOp.PushVisualSlot) skip++;
                            else if (reader.Op == DrawOp.PopVisualSlot) skip--;
                        }
                    }
                    break;
                }
                case DrawOp.PopVisualSlot:
                    PopVisualSlot();
                    break;
                case DrawOp.DrawBackdrop:
                {
                    var c = reader.Read<DrawBackdropCmd>();
                    DrawBackdrop(c, reader.GetResource<Filter>(c.FilterRef), aa);
                    break;
                }
                case DrawOp.DrawDisplayList:
                {
                    var child = reader.GetResource<DisplayList>(reader.Read<DrawDisplayListCmd>().DisplayListRef);
                    if (child.IsEmpty) break;
                    if (!child.HasBackdrop && !child.HasVisualSlot && !IntersectsChildBounds(child.Bounds)) break;
                    // 深度上限之外还要看剩余栈空间：未优化构建里 Replay 的栈帧大得多，线程栈较小时
                    // （例如测试宿主或线程池线程）256 层也可能耗尽栈；进程崩溃无法捕获，所以提前降级
                    if (depth >= MaxNestingDepth || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
                    {
                        _degraded?.Invoke($"DisplayList nesting deeper than {MaxNestingDepth} (or than the remaining stack allows) ignored.");
                        break;
                    }
                    var saved = _state;
                    int stackDepth = _stack.Count;
                    int layers = _layers.Count;
                    int visualSlots = _visualSlotStack.Count;
                    Replay(child, depth + 1);
                    // 子列表里未配对的合成槽、图层与 Save 在这里关闭（录制器保证配对，这里只防御损坏的输入）
                    while (_visualSlotStack.Count > visualSlots) PopVisualSlot();
                    while (_layers.Count > layers) PopLayer();
                    while (_stack.Count > stackDepth) _stack.Pop();
                    _state = saved;
                    break;
                }
                case DrawOp.Annotation:
                    break;
                default:
                    _degraded?.Invoke($"Unsupported draw op {reader.Op} ignored.");
                    break;
            }
        }
    }

    internal VisualSlotTable? _visualSlots;

    // 只合并完整的 Push / 单个纯色填充 / Pop。探测失败不移动 reader，保留原回放语义。
    bool TryReplayTranslatedFill(in PushVisualSlotCmd cmd, ref DisplayListReader reader)
    {
        if (_commandBudget < 2 || _visualSlots is not { } table
            || !table.TryGet(cmd.SlotId, cmd.Generation, out var slot)
            || slot.Flags != (VisualSlotFlags.HasTransform | VisualSlotFlags.AffineOnly) || slot.Opacity != 1f)
            return false;
        var peek = reader;
        if (!peek.MoveNext() || peek.Op != DrawOp.FillRoundRect) return false;
        var fill = peek.Read<FillRoundRectCmd>();
        bool aa = (peek.Flags & DrawFlags.AntiAlias) != 0;
        if (fill.Paint.BrushRef >= 0 || !peek.MoveNext() || peek.Op != DrawOp.PopVisualSlot) return false;

        var saved = _state;
        _state = new State(slot.Transform * saved.Ctm, saved.Clip, false, saved.Opacity);
        if (!saved.Clip.IsEmpty && IntersectsClip(fill.Shape.Rect))
        {
            _insideSlotFill = true;
            try { FillRoundRect(fill.Shape, fill.Paint, null, aa); }
            finally { _insideSlotFill = false; _state = saved; }
        }
        else _state = saved;
        _frameCommands += 2;
        _commandBudget -= 2;
        reader = peek;
        if (FrameWork > _workBudget)
        {
            if (!_budgetReported) _degraded?.Invoke($"Frame exceeded the work limit of {_workBudget} pixel operations; the rest of the frame was skipped.");
            _budgetReported = true;
            _commandBudget = 0;
        }
        return true;
    }

    bool _insideSlotFill;
    readonly Stack<byte> _visualSlotStack = new();

    /// <summary>
    /// 应用间接合成槽（design/39 D82）。返回 false 表示槽位完全不可见（Opacity &lt;= 0），调用方跳过整段子树直到配对的 PopVisualSlot。
    /// 与 GPU 后端语义逐像素一致；局部损伤光栅与整帧光栅保持逐字节一致（D36）。
    /// </summary>
    bool PushVisualSlot(in PushVisualSlotCmd cmd, in DisplayListReader readerAfterPush)
    {
        if (_visualSlots is { } table && table.TryGet(cmd.SlotId, cmd.Generation, out var s))
        {
            if ((s.Flags & VisualSlotFlags.Invisible) != 0 || s.Opacity <= 0f)
                return false;

            _stack.Push(_state);
            _state = new State(_state.Ctm, _state.Clip, false, _state.Opacity);
            if ((s.Flags & VisualSlotFlags.HasTransform) != 0)
                _state = _state.With(s.Transform * _state.Ctm);
            if ((s.Flags & VisualSlotFlags.HasClipRect) != 0)
                ClipRect(s.ClipRect, false);

            bool pushLayer = (s.Flags & VisualSlotFlags.HasOpacity) != 0 && s.Opacity < 1f && (cmd.Flags & 1) != 0;
            if (pushLayer)
            {
                if (CanFoldSingleSolidPrimitive(readerAfterPush, DrawOp.PopVisualSlot))
                {
                    _state = _state.WithOpacity(_state.Opacity * s.Opacity);
                    _visualSlotStack.Push(0);
                    return true;
                }
                var bounds = s.LayerBounds.IsEmpty ? cmd.LocalBounds : s.LayerBounds;
                var layerCmd = new PushLayerCmd
                {
                    Bounds = bounds,
                    HasBounds = !bounds.IsEmpty ? (byte)1 : (byte)0,
                    Opacity = s.Opacity,
                    BlendMode = BlendMode.SrcOver,
                };
                PushLayer(layerCmd, isolate: true, filter: null);
                _visualSlotStack.Push(1);
            }
            else
            {
                _visualSlotStack.Push(0);
            }
            return true;
        }
        _stack.Push(_state);
        _state = new State(_state.Ctm, _state.Clip, false, _state.Opacity);
        _visualSlotStack.Push(0);
        return true;
    }

    static bool CanFoldSingleSolidPrimitive(DisplayListReader peek, DrawOp endOp)
    {
        int drawCount = 0;
        return ScanSingleSolidPrimitive(peek, endOp, ref drawCount, 0) && drawCount == 1;
    }

    static bool ScanSingleSolidPrimitive(DisplayListReader peek, DrawOp endOp, ref int drawCount, int depth)
    {
        while (peek.MoveNext())
        {
            var op = peek.Op;
            if (endOp != DrawOp.None && op == endOp) return true;
            switch (op)
            {
                case DrawOp.Save:
                case DrawOp.Restore:
                case DrawOp.Translate:
                case DrawOp.Transform:
                case DrawOp.ClipRect:
                case DrawOp.ClipRoundRect:
                case DrawOp.ClipPath:
                case DrawOp.Annotation:
                    break;
                case DrawOp.DrawDisplayList:
                {
                    if (depth >= 4) return false;
                    var child = peek.GetResource<DisplayList>(peek.Read<DrawDisplayListCmd>().DisplayListRef);
                    if (!child.IsEmpty && !ScanSingleSolidPrimitive(child.GetReader(), DrawOp.None, ref drawCount, depth + 1))
                        return false;
                    break;
                }
                case DrawOp.FillRect:
                {
                    if (++drawCount > 1) return false;
                    var p = peek.Read<FillRectCmd>().Paint;
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.DrawCurve:
                {
                    var c = peek.Read<DrawCurveCmd>();
                    if (++drawCount > 1 || (c.Parts & (CurveFlags.Fill | CurveFlags.Stroke)) == (CurveFlags.Fill | CurveFlags.Stroke)) return false;
                    var p = (c.Parts & CurveFlags.Fill) != 0 ? c.Fill : c.Line;
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.FillEllipse:
                case DrawOp.FillCircleUnion:
                case DrawOp.DrawPolyline:
                {
                    if (++drawCount > 1) return false;
                    var p = peek.Op switch
                    {
                        DrawOp.FillEllipse => peek.Read<FillEllipseCmd>().Paint,
                        DrawOp.FillCircleUnion => peek.Read<FillBatchCmd>().Paint,
                        _ => peek.Read<DrawPolylineCmd>().Paint,
                    };
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.FillRoundRect:
                {
                    if (++drawCount > 1) return false;
                    var p = peek.Read<FillRoundRectCmd>().Paint;
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.StrokeRect:
                {
                    if (++drawCount > 1) return false;
                    var p = peek.Read<StrokeRectCmd>().Paint;
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.StrokeRoundRect:
                {
                    if (++drawCount > 1) return false;
                    var p = peek.Read<StrokeRoundRectCmd>().Paint;
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.FillPath:
                {
                    if (++drawCount > 1) return false;
                    var p = peek.Read<FillPathCmd>().Paint;
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.DrawLine:
                {
                    if (++drawCount > 1) return false;
                    var p = peek.Read<DrawLineCmd>().Paint;
                    if (p.BlendMode != BlendMode.SrcOver || (p.BrushRef >= 0 && peek.GetBrush(p) is not SolidColorBrush)) return false;
                    break;
                }
                case DrawOp.DrawImage:
                {
                    if (++drawCount > 1) return false;
                    break;
                }
                default:
                    return false;
            }
        }
        return endOp == DrawOp.None;
    }

    void PopVisualSlot()
    {
        if (_visualSlotStack.Count == 0) return;
        byte kind = _visualSlotStack.Pop();
        if (kind == 1) PopLayer();
        if (_stack.Count > 0) _state = _stack.Pop();
    }

    // ---------------------------------------------------------------- 裁剪

    /// <summary>把矩形写进可复用构建器并返回共享视图（下一条命令前有效）。</summary>
    VectorPath RectPath(Rect rect)
    {
        _pathScratch.Clear();
        _pathScratch.FillRule = FillRule.NonZero;
        return _pathScratch.AddRect(rect).ToPathShared();
    }

    /// <summary>把圆角矩形写进可复用构建器并返回共享视图（下一条命令前有效）。</summary>
    VectorPath RoundRectPath(in RoundRect shape)
    {
        _pathScratch.Clear();
        _pathScratch.FillRule = FillRule.NonZero;
        return _pathScratch.AddRoundRect(shape).ToPathShared();
    }

    /// <summary>
    /// 均匀缩放 + 无虚线 + 正圆角的圆角矩形描边直接作为外圆角矩形减内圆角矩形的奇偶填充（与 GPU 的 <c>QuadShape.Ring</c> 几何一致），
    /// 省掉折线展平与描边展开。
    /// </summary>
    void StrokeRoundRect(in RoundRect shape, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        var ctm = _state.Ctm;
        var r = shape.Rect;
        if (ctm.M12 == 0 && ctm.M21 == 0 && ctm.M11 > 0 && ctm.M11 == ctm.M22
            && stroke.Dashes is null && stroke.Width > 0 && stroke.Width < r.Width && stroke.Width < r.Height
            && shape.TopLeft.Width == shape.TopLeft.Height && shape.TopRight.Width == shape.TopRight.Height
            && shape.BottomRight.Width == shape.BottomRight.Height && shape.BottomLeft.Width == shape.BottomLeft.Height)
        {
            bool hasSharp = shape.TopLeft.Width == 0 || shape.TopRight.Width == 0
                         || shape.BottomRight.Width == 0 || shape.BottomLeft.Width == 0;
            if (!hasSharp || (stroke.Join == StrokeJoin.Miter && stroke.MiterLimit >= 1.5f))
            {
                float hw = stroke.Width * 0.5f;
                static Size Grow(Size s, float d) => s.Width > 0 ? new Size(s.Width + d, s.Height + d) : default;
                static Size Shrink(Size s, float d) => s.Width > d ? new Size(s.Width - d, s.Height - d) : default;
                var outer = new RoundRect(r.Inflate(hw), Grow(shape.TopLeft, hw), Grow(shape.TopRight, hw),
                    Grow(shape.BottomRight, hw), Grow(shape.BottomLeft, hw));
                var inner = new RoundRect(r.Inflate(-hw), Shrink(shape.TopLeft, hw), Shrink(shape.TopRight, hw),
                    Shrink(shape.BottomRight, hw), Shrink(shape.BottomLeft, hw));
                if (TryEmitCachedRoundRect(outer, inner, hasInner: inner.Rect.Width > 0 && inner.Rect.Height > 0, stroke.Width, paint, brush, aa))
                    return;
                _pathScratch.Clear();
                _pathScratch.FillRule = FillRule.EvenOdd;
                _pathScratch.AddRoundRect(outer);
                if (inner.Rect.Width > 0 && inner.Rect.Height > 0) _pathScratch.AddRoundRect(inner);
                FillPath(_pathScratch.ToPathShared(), paint, brush, aa);
                return;
            }
        }
        StrokePath(RoundRectPath(shape), paint, brush, stroke, aa);
    }

    void ClipRect(Rect rect, bool aa)
    {
        if (_state.Ctm.IsScaleTranslate())
        {
            var dev = rect.TransformBounds(_state.Ctm);
            if (!aa || IsPixelAligned(dev))
            {
                var px = PixelRect.FromLTRB(Round(dev.Left), Round(dev.Top), Round(dev.Right), Round(dev.Bottom));
                _state = _state.With(ClipWithBounds(_state.Clip, px));
                return;
            }
        }
        ClipPath(RectPath(rect), aa);
    }

    // 圆角条带蒙版的小型 LRU 缓存（每个上下文最多 64 项、总计 ≤ 1 MB）：ClipRoundRect、FillRoundRect 与 StrokeRoundRect 共用，
    // 同一容器内大量卡片/按钮或跨帧重绘时零分配复用上下圆角条带，平直中段直接走常量段填充或窄边跳腔。
    const int MaxRoundClipCacheEntries = 64;
    const int MaxRoundClipCacheFloats = 1 << 18; // 256K floats = 1 MB

    internal readonly struct RoundClipKey : IEquatable<RoundClipKey>
    {
        readonly RoundRect _shape;
        readonly Matrix3x2 _ctm;
        readonly float _strokeWidth;
        readonly int _w;
        readonly int _h;
        readonly bool _aa;
        readonly int _hash;

        public RoundClipKey(in RoundRect shape, in Matrix3x2 ctm, int w, int h, bool aa, float strokeWidth = 0f)
        {
            _shape = shape;
            _ctm = ctm;
            _strokeWidth = strokeWidth;
            _w = w;
            _h = h;
            _aa = aa;
            _hash = shape.GetHashCode() ^ ctm.GetHashCode() ^ strokeWidth.GetHashCode() ^ (w * 397) ^ h ^ (aa ? 1 : 0);
        }

        public bool Equals(RoundClipKey o) =>
            _hash == o._hash && _aa == o._aa && _w == o._w && _h == o._h && _strokeWidth == o._strokeWidth && _shape.Equals(o._shape) && _ctm == o._ctm;

        public override bool Equals(object? obj) => obj is RoundClipKey o && Equals(o);
        public override int GetHashCode() => _hash;
    }

    sealed class RoundClipEntry
    {
        public int Hash;
        public RoundClipKey Key;
        public RoundRectMask Mask = null!;
        public long LastUsed;
    }

    /// <summary>圆角条带蒙版的线程安全 LRU 缓存：主上下文与所有条带工作线程共享同一份只读蒙版，避免 4× 重复光栅与内存驻留；预存键哈希以单次整型比较快速拒绝未命中项。</summary>
    internal sealed class RoundClipCache
    {
        // 动态填充不进入持久化的 _entries，也不会被 ClipState 持有。
        // 容量与位图一致。保留过往相位，但只能回收本帧尚未读过的条带。
        const int FillCapacity = 32;
        LocalFill[]? _frameFills;
        uint _leased;
        int _nextFill;

        // 调用方持有缓存锁直至发布，当前帧已经归属一个 key 的条带不可改写。
        public RoundRectMask? FindFill(in RoundClipKey key, out int free, out RoundRectMask? returned)
        {
            var fills = _frameFills ??= new LocalFill[FillCapacity];
            returned = null;
            free = -1;
            for (int i = 0; i < fills.Length; ++i)
            {
                int index = (_nextFill - 1 - i) & (FillCapacity - 1);
                if (fills[index].Mask is not { } match || !fills[index].Key.Equals(key)) continue;
                _leased |= 1u << index;
                return match;
            }
            if (_leased != uint.MaxValue)
            {
                free = _nextFill;
                while ((_leased & (1u << free)) != 0) free = (free + 1) & (FillCapacity - 1);
                returned = fills[free].Mask;
                fills[free] = default;
            }
            return null;
        }

        public void PublishFill(int index, in RoundClipKey key, RoundRectMask mask)
        {
            _frameFills![index] = new LocalFill { Key = key, Mask = mask };
            _leased |= 1u << index;
            _nextFill = (index + 1) & (FillCapacity - 1);
        }

        readonly List<RoundClipEntry> _entries = new();
        long _clock;
        int _floats;
        int _generation;
        int _evictionsThisFrame;
        public int Generation => System.Threading.Volatile.Read(ref _generation);
        public bool IsThrashing => System.Threading.Volatile.Read(ref _evictionsThisFrame) >= 8;

        public void BeginFillFrame()
        {
            _leased = 0;
            System.Threading.Volatile.Write(ref _evictionsThisFrame, 0);
        }

        public RoundRectMask? TryGet(in RoundClipKey key)
        {
            int hash = key.GetHashCode();
            lock (_entries)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    var e = _entries[i];
                    if (e.Hash != hash || !e.Key.Equals(key)) continue;
                    e.LastUsed = ++_clock;
                    return e.Mask;
                }
                return null;
            }
        }

        public void Add(in RoundClipKey key, RoundRectMask mask)
        {
            int floats = mask.Floats;
            if (floats > MaxRoundClipCacheFloats) return;
            int hash = key.GetHashCode();
            lock (_entries)
            {
                for (int i = 0; i < _entries.Count; i++)
                {
                    if (_entries[i].Hash == hash && _entries[i].Key.Equals(key))
                    {
                        _entries[i].LastUsed = ++_clock;
                        return;
                    }
                }
                bool evicted = false;
                while (_entries.Count > 0 && (_floats + floats > MaxRoundClipCacheFloats || _entries.Count >= MaxRoundClipCacheEntries))
                {
                    int oldest = 0;
                    for (int i = 1; i < _entries.Count; i++)
                        if (_entries[i].LastUsed < _entries[oldest].LastUsed) oldest = i;
                    _floats -= _entries[oldest].Mask.Floats;
                    _entries.RemoveAt(oldest);
                    _evictionsThisFrame++;
                    evicted = true;
                }
                if (evicted) System.Threading.Interlocked.Increment(ref _generation);
                _entries.Add(new RoundClipEntry { Hash = hash, Key = key, Mask = mask, LastUsed = ++_clock });
                _floats += floats;
            }
        }

        public void Clear()
        {
            lock (_entries)
            {
                _entries.Clear();
                _frameFills = null;
                _leased = 0;
                _nextFill = 0;
                _floats = 0;
                System.Threading.Interlocked.Increment(ref _generation);
            }
        }
    }

    readonly RoundClipCache _roundClips;

    // 分带线程只在本地缓存共享遮罩的只读引用。未命中仍查共享缓存，避免各带分别光栅化。
    const int SmallMaskFloats = 4096;
    const int LocalFillEntries = 8;
    const int DirectRoundCacheSize = 64;
    const int RoundAdmissionSize = 256;
    struct LocalFill
    {
        public RoundClipKey Key;
        public RoundRectMask? Mask;
    }
    LocalFill[]? _localFills;
    LocalFill[]? _directRoundCache;
    int _directRoundGeneration;
    int[]? _roundSeenHashes;
    readonly OffsetCoverageSink _offsetSink = new();
    int _nextFill;
    float[]? _roundScratch;

    sealed class OffsetCoverageSink : CoverageSink
    {
        CoverageSink _inner = null!;
        int _dx, _dy;

        public OffsetCoverageSink Reset(CoverageSink inner, int dx, int dy)
        {
            _inner = inner; _dx = dx; _dy = dy;
            return this;
        }

        public override void Row(int y, int x, Span<float> coverage) => _inner.Row(y + _dy, x + _dx, coverage);
        public override void Run(int y, int x, int length, float coverage) => _inner.Run(y + _dy, x + _dx, length, coverage);
    }

    RoundRectMask? FindLocalFill(in RoundClipKey key, out int replace)
    {
        var slots = _localFills ??= new LocalFill[LocalFillEntries];
        replace = _nextFill;
        for (int i = 0; i < slots.Length; ++i)
        {
            ref var slot = ref slots[(_nextFill - 1 - i) & (LocalFillEntries - 1)];
            if (slot.Mask is not null && slot.Key.Equals(key))
            {
                replace = -1;
                return slot.Mask;
            }
        }
        return null;
    }

    float[] RoundScratch(int count)
    {
        if (count > SmallMaskFloats) return new float[count];
        if (_roundScratch is null || _roundScratch.Length < count)
            return _roundScratch = new float[Math.Max(1024, count)];
        Array.Clear(_roundScratch, 0, count);
        return _roundScratch;
    }

    RoundStrip RasterizeCompressedStrip(FillRule fillRule, bool aa, PixelRect stripRect, PixelRect normBounds)
        => RasterizeFillStrip(fillRule, aa, stripRect, normBounds, null);

    RoundStrip RasterizeFillStrip(FillRule fillRule, bool aa, PixelRect stripRect, PixelRect normBounds, RoundStrip? returned)
    {
        int count = stripRect.Width * stripRect.Height;
        var buf = RoundScratch(count);
        _rasterizer.FillMask(_poly, fillRule, aa, stripRect, normBounds, buf, stripRect);
        return RoundStrip.CompressFill(buf, stripRect.Width, stripRect.Height, returned);
    }

    void ClipRoundRect(in RoundRect shape, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return;
        var ctm = _state.Ctm;
        // 仅在正向轴对齐缩放+平移下启用圆角条带快路径；旋转、错切或翻转退回通用 ClipPath。
        if (ctm.M12 != 0 || ctm.M21 != 0 || !(ctm.M11 > 0) || !(ctm.M22 > 0)
            || !(shape.Rect.Width > 0) || !(shape.Rect.Height > 0))
        {
            ClipPath(RoundRectPath(shape), aa);
            return;
        }
        var dev = shape.Rect.TransformBounds(ctm);
        if (!dev.IsFinite)
        {
            ClipPath(RoundRectPath(shape), aa);
            return;
        }
        float maxTopRy = MathF.Max(shape.TopLeft.Height, shape.TopRight.Height) * ctm.M22;
        float maxBotRy = MathF.Max(shape.BottomLeft.Height, shape.BottomRight.Height) * ctm.M22;
        if (!(maxTopRy >= 0) || float.IsInfinity(maxTopRy) || !(maxBotRy >= 0) || float.IsInfinity(maxBotRy))
        {
            ClipPath(RoundRectPath(shape), aa);
            return;
        }

        var devBounds = PixelRect.RoundOut(dev);
        var shapeBounds = devBounds.Intersect(_window);
        if (shapeBounds.IsEmpty)
        {
            _state = _state.With(ClipState.Empty);
            return;
        }
        var rect = shapeBounds.Intersect(clip.Bounds);
        if (rect.IsEmpty)
        {
            _state = _state.With(ClipState.Empty);
            return;
        }

        // 当前裁剪条带完全落在上下圆角之外的平直中段、且左右边缘覆盖整条带时，圆角裁剪等价于普通矩形裁剪（零分配零光栅）
        int absTopEnd = Math.Min(devBounds.Bottom, Math.Max(devBounds.Y, (int)MathF.Ceiling(dev.Top + maxTopRy) + 1));
        int absBotStart = Math.Max(absTopEnd, Math.Min(devBounds.Bottom, (int)MathF.Floor(dev.Bottom - maxBotRy) - 1));
        if (rect.Y >= absTopEnd && rect.Bottom <= absBotStart && dev.Left <= rect.X && dev.Right >= rect.Right)
        {
            _state = _state.With(ClipWithBounds(clip, rect));
            return;
        }

        // 平移不变规范化：提取整数设备偏移 (tx, ty)，让滚动中的圆角容器跨帧 100% 复用同一份上下圆角条带数组
        if (devBounds.Width > 16384 || devBounds.Height > 16384 || MathF.Abs(ctm.M31) >= 1e7f || MathF.Abs(ctm.M32) >= 1e7f)
        {
            ClipPath(RoundRectPath(shape), aa);
            return;
        }
        int tx = devBounds.X, ty = devBounds.Y;
        var normShape = new RoundRect(new Rect(0, 0, shape.Rect.Width, shape.Rect.Height),
            shape.TopLeft, shape.TopRight, shape.BottomRight, shape.BottomLeft);
        var normCtm = new Matrix3x2(ctm.M11, ctm.M12, ctm.M21, ctm.M22,
            ctm.M31 + shape.Rect.X * ctm.M11 - tx, ctm.M32 + shape.Rect.Y * ctm.M22 - ty);
        var normBounds = new PixelRect(0, 0, devBounds.Width, devBounds.Height);
        int topEnd = absTopEnd - ty;
        int botStart = absBotStart - ty;

        var key = new RoundClipKey(normShape, normCtm, devBounds.Width, devBounds.Height, aa);
        var cached = _roundClips.TryGet(in key);

        if (cached is null)
        {
            int stripRows = topEnd + (normBounds.Bottom - botStart);
            // 极端大椭圆/全屏圆角（条带几乎覆盖整屏）时直接退回按当前裁剪区域光栅化
            if ((long)normBounds.Width * stripRows > MaxRoundClipCacheFloats)
            {
                ClipPath(RoundRectPath(shape), aa);
                return;
            }

            var path = RoundRectPath(normShape);
            _poly.Clear();
            Flattener.FlattenToPolygons(path, normCtm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(normBounds, 1));
            if (!_poly.TryGetBounds(out _, out _, out _, out _))
            {
                _state = _state.With(ClipState.Empty);
                return;
            }

            RoundStrip? topStrip = topEnd > 0
                ? RasterizeCompressedStrip(path.FillRule, aa, new PixelRect(0, 0, normBounds.Width, topEnd), normBounds)
                : null;

            RoundStrip? botStrip = botStart < normBounds.Bottom
                ? RasterizeCompressedStrip(path.FillRule, aa, new PixelRect(0, botStart, normBounds.Width, normBounds.Bottom - botStart), normBounds)
                : null;

            RoundStrip? midStrip = null;
            if (topEnd < botStart)
            {
                var midRect = new PixelRect(0, topEnd, normBounds.Width, 1);
                var row = new float[normBounds.Width];
                _rasterizer.Fill(_poly, path.FillRule, aa, midRect, normBounds, new MaskSink(row, midRect, null));
                bool allOne = true;
                for (int i = 0; i < row.Length; i++)
                {
                    if (row[i] != 1f) { allOne = false; break; }
                }
                if (!allOne) midStrip = RoundStrip.Compress(row, normBounds.Width, 1);
            }

            cached = new RoundRectMask(normBounds, topEnd, botStart, topStrip, midStrip, botStrip);
            _roundClips.Add(in key, cached);
        }

        _state = _state.With(RentClip(rect, cached, clip.HasMask ? clip : null, tx, ty));
    }

    void ClipPath(VectorPath path, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return;
        _poly.Clear();
        Flattener.FlattenToPolygons(path, _state.Ctm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(_window, 1));
        if (!_poly.TryGetBounds(out var l, out var t, out var r, out var b))
        {
            _state = _state.With(ClipState.Empty);
            return;
        }
        var rect = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)).Intersect(clip.Bounds);
        if (rect.IsEmpty)
        {
            _state = _state.With(ClipState.Empty);
            return;
        }
        var mask = RentFrameMask(rect.Width * rect.Height);
        _rasterizer.Fill(_poly, path.FillRule, aa, rect, _window, new MaskSink(mask, rect, clip));
        _state = _state.With(RentClip(rect, mask, rect));
    }

    static bool IsPixelAligned(Rect r) =>
        IsInt(r.Left) && IsInt(r.Top) && IsInt(r.Right) && IsInt(r.Bottom);

    /// <summary>边恰好落在整像素上（不只落在 <see cref="IsInt"/> 的 1e-3 容差内）：覆盖率恰为 1 的必要条件。</summary>
    static bool IsExactPixelAligned(Rect r) =>
        IsExactInt(r.Left) && IsExactInt(r.Top) && IsExactInt(r.Right) && IsExactInt(r.Bottom);

    static bool IsExactInt(float v) => IsInt(v) && v == MathF.Round(v);

    static bool IsInt(float v) => MathF.Abs(v - MathF.Round(v)) < 1e-3f;
    static int Round(float v) => (int)MathF.Round(v);

    // ---------------------------------------------------------------- 填充与描边

    void FillEllipse(Rect rect, in PaintData paint, object? brush, bool aa, bool batch = false)
    {
        if (_state.Clip.IsEmpty || !IntersectsClip(rect)) return;
        if (TryEmitCachedRoundRect(RoundRect.FromEllipse(rect), default, false, 0f, paint, brush, aa, batch)) return;
        _pathScratch.Clear().AddEllipse(rect);
        _pathScratch.FillRule = FillRule.NonZero;
        FillPath(_pathScratch.ToPathShared(), paint, brush, aa);
    }

    void FillRoundRect(in RoundRect shape, in PaintData paint, object? brush, bool aa, bool batch = false)
    {
        if (shape.IsRect)
        {
            FillRect(shape.Rect, paint, brush, aa);
            return;
        }
        if (TryEmitCachedRoundRect(shape, default, hasInner: false, strokeWidth: 0f, paint, brush, aa, batch))
            return;
        FillPath(RoundRectPath(shape), paint, brush, aa);
    }

    bool TryEmitCachedRoundRect(in RoundRect outer, in RoundRect inner, bool hasInner, float strokeWidth,
        in PaintData paint, object? brush, bool aa, bool batch = false)
    {
        var ctm = _state.Ctm;
        if (ctm.M12 != 0 || ctm.M21 != 0 || !(ctm.M11 > 0) || !(ctm.M22 > 0)
            || !(outer.Rect.Width > 0) || !(outer.Rect.Height > 0))
            return false;

        var dev = outer.Rect.TransformBounds(ctm);
        if (!dev.IsFinite) return false;

        var devBounds = PixelRect.RoundOut(dev);
        // 跨越渲染窗口边界时退回通用路径，确保与窗口边缘裁剪独立性严格一致
        if (devBounds.X < _window.X || devBounds.Y < _window.Y || devBounds.Right > _window.Right || devBounds.Bottom > _window.Bottom)
            return false;
        if (devBounds.Width > 8192 || devBounds.Height > 8192 || MathF.Abs(ctm.M31) >= 1e7f || MathF.Abs(ctm.M32) >= 1e7f)
            return false;

        var area = devBounds.Intersect(_state.Clip.Bounds);
        if (area.IsEmpty) return true;

        float topRy = MathF.Max(outer.TopLeft.Height, outer.TopRight.Height);
        float botRy = MathF.Max(outer.BottomLeft.Height, outer.BottomRight.Height);
        if (hasInner)
        {
            float borderTop = (inner.Rect.Top - outer.Rect.Top) + MathF.Max(inner.TopLeft.Height, inner.TopRight.Height);
            float borderBot = (outer.Rect.Bottom - inner.Rect.Bottom) + MathF.Max(inner.BottomLeft.Height, inner.BottomRight.Height);
            topRy = MathF.Max(topRy, borderTop);
            botRy = MathF.Max(botRy, borderBot);
        }
        float maxTopRy = topRy * ctm.M22;
        float maxBotRy = botRy * ctm.M22;
        if (!(maxTopRy >= 0) || float.IsInfinity(maxTopRy) || !(maxBotRy >= 0) || float.IsInfinity(maxBotRy))
            return false;

        int absTopEnd = Math.Min(devBounds.Bottom, Math.Max(devBounds.Y, (int)MathF.Ceiling(dev.Top + maxTopRy) + 1));
        int absBotStart = Math.Max(absTopEnd, Math.Min(devBounds.Bottom, (int)MathF.Floor(dev.Bottom - maxBotRy) - 1));
        int tx = devBounds.X, ty = devBounds.Y;
        int topEnd = absTopEnd - ty;
        int botStart = absBotStart - ty;
        int stripRows = topEnd + (devBounds.Height - botStart);
        if ((long)devBounds.Width * stripRows > MaxRoundClipCacheFloats)
            return false;

        var normOuter = new RoundRect(new Rect(0, 0, outer.Rect.Width, outer.Rect.Height),
            outer.TopLeft, outer.TopRight, outer.BottomRight, outer.BottomLeft);
        var normCtm = new Matrix3x2(ctm.M11, 0, 0, ctm.M22,
            ctm.M31 + outer.Rect.X * ctm.M11 - tx, ctm.M32 + outer.Rect.Y * ctm.M22 - ty);
        var key = new RoundClipKey(normOuter, normCtm, devBounds.Width, devBounds.Height, aa, strokeWidth);
        // Never publish short-lived subpixel phases to the locked, shared clip cache.
        if (batch && !_state.Clip.HasMask && brush is null && paint.BlendMode == BlendMode.SrcOver &&
            devBounds.Width <= BatchMaskWidth && devBounds.Width * (stripRows + 1) <= BatchMaskSize)
        {
            EmitSmallBatchMask(key, normOuter, normCtm, devBounds, area, topEnd, botStart, paint, aa);
            return true;
        }
        int replace = -1;
        bool local = (_insideSlotFill || _visualSlotStack.Count != 0) && !hasInner && strokeWidth == 0f
            && (long)devBounds.Width * (stripRows + 1) <= SmallMaskFloats;
        var cached = local ? FindLocalFill(in key, out replace) : null;
        int keyHash = key.GetHashCode();
        int directSlot = keyHash & (DirectRoundCacheSize - 1);
        if (cached is null && !local)
        {
            int gen = _roundClips.Generation;
            if (_directRoundCache is null || _directRoundGeneration != gen)
            {
                _directRoundCache = new LocalFill[DirectRoundCacheSize];
                _directRoundGeneration = gen;
            }
            ref var dslot = ref _directRoundCache[directSlot];
            if (dslot.Mask is not null && dslot.Key.Equals(key))
                cached = dslot.Mask;
        }
        if (cached is null)
        {
            cached = _roundClips.TryGet(in key);
            if (cached is not null && !local && _directRoundCache is not null)
                _directRoundCache[directSlot] = new LocalFill { Key = key, Mask = cached };
        }

        if (cached is null)
        {
            // 2-hit 准入过滤 + 抖动熔断：大量尺寸/亚像素相位各不相同的圆与圆角矩形（如 5k 随机圆或动画缩放卡片）
            // 首次未命中或本帧共享缓存已发生抖动淘汰时，在归一化坐标空间直接走零分配单遍光栅化，与 BuildRoundFill 逐位一致且 0 堆分配。
            if (!local && !hasInner && strokeWidth == 0f)
            {
                bool skipCache = _roundClips.IsThrashing;
                if (!skipCache)
                {
                    var seen = _roundSeenHashes ??= new int[RoundAdmissionSize];
                    int seenIdx = keyHash & (RoundAdmissionSize - 1);
                    int tag = keyHash == 0 ? 1 : keyHash;
                    if (seen[seenIdx] != tag)
                    {
                        seen[seenIdx] = tag;
                        skipCache = true;
                    }
                }
                if (skipCache)
                {
                    var directSink = PrepareSink(paint, brush);
                    if (directSink is null) return true;
                    var normBounds = new PixelRect(0, 0, devBounds.Width, devBounds.Height);
                    var normArea = new PixelRect(area.X - tx, area.Y - ty, area.Width, area.Height);
                    _pathScratch.Clear();
                    _pathScratch.FillRule = FillRule.NonZero;
                    _pathScratch.AddRoundRect(normOuter);
                    _poly.Clear();
                    Flattener.FlattenToPolygons(_pathScratch.ToPathShared(), normCtm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(normBounds, 1));
                    _rasterizer.Fill(_poly, FillRule.NonZero, aa, normArea, normBounds, _offsetSink.Reset(directSink, tx, ty));
                    return true;
                }
            }
            cached = BuildRoundFill(key, normOuter, normCtm, devBounds.Width, devBounds.Height, topEnd, botStart,
                aa, hasInner, inner, outer.Rect, local);
            if (cached is null) return true;
            if (!local && _directRoundCache is not null)
                _directRoundCache[directSlot] = new LocalFill { Key = key, Mask = cached };
        }
        if (replace >= 0)
        {
            _localFills![replace] = new LocalFill { Key = key, Mask = cached };
            _nextFill = (replace + 1) & (LocalFillEntries - 1);
        }

        var sink = PrepareSink(paint, brush);
        if (sink is null) return true;

        int colOff = area.X - tx;
        int colLen = area.Width;
        absTopEnd = ty + cached.TopEnd;
        absBotStart = ty + cached.BotStart;
        int topStop = Math.Min(area.Bottom, absTopEnd);
        if (cached.TopStrip is { } ts)
        {
            for (int y = area.Y; y < topStop; y++)
                ts.EmitRow(y - ty, y, tx, colOff, colLen, sink);
        }

        int midFrom = Math.Max(area.Y, absTopEnd);
        int midStop = Math.Min(area.Bottom, absBotStart);
        if (midFrom < midStop)
        {
            if (cached.MidStrip is null)
            {
                for (int y = midFrom; y < midStop; y++)
                    sink.Run(y, area.X, colLen, 1f);
            }
            else
            {
                var ms = cached.MidStrip;
                for (int y = midFrom; y < midStop; y++)
                    ms.EmitRow(0, y, tx, colOff, colLen, sink);
            }
        }

        if (cached.BotStrip is { } bs)
        {
            int botFrom = Math.Max(area.Y, absBotStart);
            for (int y = botFrom; y < area.Bottom; y++)
                bs.EmitRow(y - absBotStart, y, tx, colOff, colLen, sink);
        }
        return true;
    }

    RoundRectMask? BuildRoundFill(RoundClipKey key, RoundRect normOuter, Matrix3x2 normCtm,
        int width, int height, int topEnd, int botStart, bool aa, bool hasInner, RoundRect inner, Rect outerRect, bool local)
    {
        // 分带同时首次遇到同一相位时，只有第一个未命中的线程生成并发布不可变遮罩。
        if (!local) return Build(-1, null);
        lock (_roundClips)
        {
            var mask = _roundClips.FindFill(in key, out int free, out var returned);
            if (mask is not null) return mask;
            if (free < 0 && _roundClips.TryGet(in key) is { } shared) return shared;
            return Build(free, returned);
        }

        RoundRectMask? Build(int free, RoundRectMask? returned)
        {
            var normBounds = new PixelRect(0, 0, width, height);
            _pathScratch.Clear();
            if (hasInner)
            {
                _pathScratch.FillRule = FillRule.EvenOdd;
                _pathScratch.AddRoundRect(normOuter);
                var normInner = new RoundRect(
                    new Rect(inner.Rect.X - outerRect.X, inner.Rect.Y - outerRect.Y, inner.Rect.Width, inner.Rect.Height),
                    inner.TopLeft, inner.TopRight, inner.BottomRight, inner.BottomLeft);
                _pathScratch.AddRoundRect(normInner);
            }
            else
            {
                _pathScratch.FillRule = FillRule.NonZero;
                _pathScratch.AddRoundRect(normOuter);
            }
            var rule = _pathScratch.FillRule;
            _poly.Clear();
            Flattener.FlattenToPolygons(_pathScratch.WrittenVerbs, _pathScratch.WrittenPoints,
                normCtm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(normBounds, 1));
            if (!_poly.TryGetBounds(out _, out _, out _, out _))
                return null;

            RoundStrip? topStrip = topEnd > 0
                ? RasterizeFillStrip(rule, aa, new PixelRect(0, 0, normBounds.Width, topEnd), normBounds, returned?.TopStrip)
                : null;

            RoundStrip? botStrip = botStart < normBounds.Bottom
                ? RasterizeFillStrip(rule, aa, new PixelRect(0, botStart, normBounds.Width, normBounds.Bottom - botStart), normBounds, returned?.BotStrip)
                : null;

            RoundStrip? midStrip = null;
            if (topEnd < botStart)
            {
                var midRect = new PixelRect(0, topEnd, normBounds.Width, 1);
                var row = RoundScratch(normBounds.Width);
                _rasterizer.Fill(_poly, rule, aa, midRect, normBounds, _roundSink.Reset(row, midRect));
                bool allOne = true;
                for (int i = 0; i < normBounds.Width; i++)
                {
                    if (row[i] != 1f) { allOne = false; break; }
                }
                if (!allOne) midStrip = RoundStrip.CompressFill(row, normBounds.Width, 1, returned?.MidStrip);
            }

            var cached = new RoundRectMask(normBounds, topEnd, botStart, topStrip, midStrip, botStrip);
            if (free >= 0) _roundClips.PublishFill(free, in key, cached);
            else _roundClips.Add(in key, cached);
            return cached;
        }
    }

    void FillRect(Rect rect, in PaintData paint, object? brush, bool aa)
    {
        if (!_state.Ctm.IsScaleTranslate())
        {
            FillPath(RectPath(rect), paint, brush, aa);
            return;
        }
        if (!RectArea(rect, aa, out var dev, out var area)) return;
        // 不透明纯色、像素对齐、无蒙版裁剪：整行直接写像素，跳过逐像素覆盖率与混合。
        // 背景铺满、卡片底色这类大面积矩形填充是软件后端的常见热点（整屏 4 个通道的覆盖率乘法）。
        if (!_state.Clip.HasMask && brush is null
            && paint.BlendMode is BlendMode.SrcOver or BlendMode.Src
            && IsInt(dev.Left) && IsInt(dev.Top) && IsInt(dev.Right) && IsInt(dev.Bottom))
        {
            var p = Shader.Premultiply(paint.Color);
            if (_state.Opacity < 1f) p *= _state.Opacity;
            if (paint.BlendMode == BlendMode.Src || p.W >= 1f)
            {
                // 范围取四舍五入后的整像素边（与 ClipRect 的像素对齐路径一致）。按 RoundOut 取会把 227.99997 这样只差浮点舍入误差的边
                // 扩出整整一行 / 一列，与边恰为 228 时的结果不同：同一矩形经由不同的平移组合录制（录制单元复用与整树重建）就差一整行像素
                area = PixelRect.FromLTRB(Round(dev.Left), Round(dev.Top), Round(dev.Right), Round(dev.Bottom)).Intersect(_state.Clip.Bounds);
                if (area.IsEmpty) return;
                // Src 直接写预乘颜色（覆盖率视为 1）；SrcOver 只有在完全不透明时才与 Src 等价
                byte r = ToByte(p.X), g = ToByte(p.Y), b = ToByte(p.Z);
                byte a = paint.BlendMode == BlendMode.Src ? ToByte(p.W) : (byte)255;
                if (_surface.Bitmap.Format == PixelFormat.Bgra8888) (r, b) = (b, r);
                int rowBytes = area.Width * 4;
                int offset = (area.X - _surface.OffsetX) * 4;
                for (int y = area.Y; y < area.Bottom; y++)
                    Kernels.FillPixels(_surface.Bitmap.GetRow(y - _surface.OffsetY).Slice(offset, rowBytes), r, g, b, a);
                _surface.MarkContent(area.X - _surface.OffsetX, area.Y - _surface.OffsetY, area.Width, area.Height);
                return;
            }
            if (paint.BlendMode == BlendMode.SrcOver && p.W > 0f && IsExactPixelAligned(dev))
            {
                area = PixelRect.FromLTRB(Round(dev.Left), Round(dev.Top), Round(dev.Right), Round(dev.Bottom)).Intersect(_state.Clip.Bounds);
                if (area.IsEmpty) return;
                bool bgra = _surface.Bitmap.Format == PixelFormat.Bgra8888;
                int rowBytes = area.Width * 4;
                int offset = (area.X - _surface.OffsetX) * 4;
                for (int y = area.Y; y < area.Bottom; y++)
                    Kernels.SrcOverSolidConst(_surface.Bitmap.GetRow(y - _surface.OffsetY).Slice(offset, rowBytes), bgra, p, 1f);
                long px = (long)area.Width * area.Height;
                _fillSink.Pixels += px;
                _fillSink.RasterPixels += px;
                _surface.MarkContent(area.X - _surface.OffsetX, area.Y - _surface.OffsetY, area.Width, area.Height);
                return;
            }
        }
        // 亚像素纯色 SrcOver 无裁剪蒙版快路径：避免 RectCoverage 每扫描行 3 次虚调用 sink.Run / GetRow / MarkContent。
        if (!_state.Clip.HasMask && brush is null && paint.BlendMode == BlendMode.SrcOver)
        {
            int innerL = Math.Max(area.X, (int)MathF.Ceiling(dev.Left));
            int innerR = Math.Min(area.Right, (int)MathF.Floor(dev.Right));
            if (innerR > innerL && (innerL - area.X <= 1) && (area.Right - innerR <= 1))
            {
                var p = Shader.Premultiply(paint.Color);
                if (_state.Opacity < 1f) p *= _state.Opacity;
                if (p.W <= 0f) return;
                FillFractionalSolidRect(dev, area, innerL, innerR, p);
                return;
            }
        }
        // 不透明渐变、像素对齐、无蒙版裁剪：逐行着色后把预乘字节直接写进帧缓冲，跳过覆盖率数组与逐像素混合。
        // 覆盖率恰为 1，且 Src / SrcOver 在全覆盖、alpha ≥ 1 时都直接写源颜色（A = 255），所以与通用路径逐字节相同。
        // 大面积渐变（背景铺满、整块色带）在软件后端是常见热点。
        Shader? precreated = null;
        if (GradientFastPathEnabled && !_state.Clip.HasMask && brush is GradientBrush gradientBrush
            && paint.BlendMode is BlendMode.Src or BlendMode.SrcOver
            && IsExactPixelAligned(dev))
        {
            precreated = Shader.Prepare(gradientBrush, paint.Color, _state.Ctm, _solidShader, _gradientShader, _luts);
            if (precreated is GradientShader gradient && FillOpaqueGradient(area, gradient)) return;
        }
        var sink = PrepareSink(paint, brush, precreated);
        if (sink == null) return;
        // Fractional, very narrow columns repeatedly blend the same one or two
        // pixels. RepeatSolidScanline checks the destination before reusing a row:
        // grid lines and neighbouring translucent bars can change it underneath.
        if (area.Width <= 2 && area.Height >= 5 && brush is null && paint.BlendMode == BlendMode.SrcOver &&
            !_state.Clip.HasMask && MathF.Ceiling(dev.Left) >= MathF.Floor(dev.Right) &&
            dev.Top >= int.MinValue && dev.Bottom < int.MaxValue)
        {
            int top = Math.Max(area.Y, (int)MathF.Ceiling(dev.Top));
            int bottom = Math.Min(area.Bottom, (int)MathF.Floor(dev.Bottom));
            if (top > area.Y) RectCoverage(dev, new PixelRect(area.X, area.Y, area.Width, 1), sink);
            Span<float> coverage = stackalloc float[2];
            for (int i = 0; i < area.Width; i++)
                coverage[i] = Overlap(area.X + i, area.X + i + 1, dev.Left, dev.Right);
            sink.RepeatSolidScanline(top, bottom, area.X, coverage[..area.Width], false);
            if (bottom < area.Bottom) RectCoverage(dev, new PixelRect(area.X, bottom, area.Width, 1), sink);
            return;
        }
        RectCoverage(dev, area, sink);
    }

    unsafe void FillFractionalSolidRect(Rect dev, PixelRect area, int innerL, int innerR, Vector4 color)
    {
        float leftCov = innerL > area.X ? Overlap(area.X, area.X + 1, dev.Left, dev.Right) : 0f;
        float rightCov = innerR < area.Right ? Overlap(innerR, innerR + 1, dev.Left, dev.Right) : 0f;
        int innerW = innerR - innerL;
        bool hasLeft = innerL == area.X + 1 && leftCov > 0f;
        bool hasRight = innerR + 1 == area.Right && rightCov > 0f;
        var bmp = _surface.Bitmap;
        bool bgra = bmp.Format == PixelFormat.Bgra8888;
        float r = bgra ? color.Z : color.X, g = color.Y, b = bgra ? color.X : color.Z, a = color.W;
        bool opaque = a >= 1f;
        byte br = ToByte(r), bg = ToByte(g), bb = ToByte(b);
        uint opaquePixel = ScalarKernels.Pack(br, bg, bb, 255);
        int ox = _surface.OffsetX, oy = _surface.OffsetY;
        int stride = bmp.RowBytes;
        int leftOff = (area.X - ox) * 4;
        int innerOff = (innerL - ox) * 4;
        int innerBytes = innerW * 4;
        int rightOff = (innerR - ox) * 4;

        // 预计算中间满高行（vy == 1）左右 1px 抗锯齿边的混合系数
        float lrc = r * leftCov, lgc = g * leftCov, lbc = b * leftCov, lac = a * leftCov, lkInv = ScalarKernels.ToFloat * (1f - lac);
        float rrc = r * rightCov, rgc = g * rightCov, rbc = b * rightCov, rac = a * rightCov, rkInv = ScalarKernels.ToFloat * (1f - rac);

        long totalPx = 0;
        int rowPx = (hasLeft ? 1 : 0) + innerW + (hasRight ? 1 : 0);
        fixed (byte* basePtr = &System.Runtime.InteropServices.MemoryMarshal.GetReference(bmp.GetRow(0)))
        {
            for (int y = area.Y; y < area.Bottom; y++)
            {
                float vy = Overlap(y, y + 1, dev.Top, dev.Bottom);
                if (vy <= 0f) continue;
                totalPx += rowPx;
                byte* rowPtr = basePtr + (long)(y - oy) * stride;
                if (vy >= 1f)
                {
                    if (hasLeft)
                    {
                        byte* d = rowPtr + leftOff;
                        d[0] = ToByte(lrc + d[0] * lkInv);
                        d[1] = ToByte(lgc + d[1] * lkInv);
                        d[2] = ToByte(lbc + d[2] * lkInv);
                        d[3] = ToByte(lac + d[3] * lkInv);
                    }
                    if (opaque)
                    {
                        if (innerW <= 32)
                        {
                            uint* u = (uint*)(rowPtr + innerOff);
                            int i = 0;
                            if (System.Runtime.Intrinsics.Vector128.IsHardwareAccelerated && innerW >= 4)
                            {
                                var vp = System.Runtime.Intrinsics.Vector128.Create(opaquePixel);
                                for (; i <= innerW - 4; i += 4) System.Runtime.Intrinsics.Vector128.Store(vp, u + i);
                            }
                            for (; i < innerW; i++) u[i] = opaquePixel;
                        }
                        else
                        {
                            Kernels.FillPixels(new Span<byte>(rowPtr + innerOff, innerBytes), br, bg, bb, 255);
                        }
                    }
                    else
                    {
                        Kernels.SrcOverSolidConst(new Span<byte>(rowPtr + innerOff, innerBytes), bgra, color, 1f);
                    }
                    if (hasRight)
                    {
                        byte* d = rowPtr + rightOff;
                        d[0] = ToByte(rrc + d[0] * rkInv);
                        d[1] = ToByte(rgc + d[1] * rkInv);
                        d[2] = ToByte(rbc + d[2] * rkInv);
                        d[3] = ToByte(rac + d[3] * rkInv);
                    }
                }
                else
                {
                    if (hasLeft) ScalarKernels.SrcOverPixel(rowPtr + leftOff, r, g, b, a, leftCov * vy);
                    Kernels.SrcOverSolidConst(new Span<byte>(rowPtr + innerOff, innerBytes), bgra, color, vy);
                    if (hasRight) ScalarKernels.SrcOverPixel(rowPtr + rightOff, r, g, b, a, rightCov * vy);
                }
            }
        }
        GC.KeepAlive(bmp);
        _fillSink.Pixels += totalPx;
        _fillSink.RasterPixels += totalPx;
        _surface.MarkContent(area.X - ox, area.Y - oy, area.Width, area.Height);
    }

    // 不透明渐变快路径的行缓冲（预乘颜色，按需增长；一次绘制命令内有效）
    Vector4[] _gradientRow = Array.Empty<Vector4>();

    /// <summary>
    /// 不透明渐变的矩形快路径：逐行着色，再由 <see cref="Kernels.TryPackOpaque"/> 按目标的通道顺序直接写入帧缓冲。
    /// 行内出现半透明像素（或 alpha 非有限）时返回 false，由调用方走通用路径；此前已写入的行（或像素）与通用路径的结果
    /// 相同，所以放弃是安全的（通用路径会重画整个矩形，结果不变）。
    /// </summary>
    bool FillOpaqueGradient(PixelRect area, GradientShader shader)
    {
        int width = area.Width, rowBytes = width * 4;
        if (_gradientRow.Length < width) _gradientRow = new Vector4[Math.Max(width, 256)];
        var colors = new Span<Vector4>(_gradientRow, 0, width);
        bool bgra = _surface.Bitmap.Format == PixelFormat.Bgra8888;
        // 静态渐变每帧的结果相同：整行命中时直接搬字节，不再逐像素求 t 与插值查找表
        bool cacheRows = GradientRowCacheEnabled && width >= GradientRowCache.MinSpan;
        long pixels = 0;
        for (int y = area.Y; y < area.Bottom; y++)
        {
            var row = _surface.Bitmap.GetRow(y - _surface.OffsetY).Slice((area.X - _surface.OffsetX) * 4, rowBytes);
            if (cacheRows)
            {
                var key = shader.CreateRowKey(y, area.X, width, bgra);
                if (_gradientRows.TryGet(key, out var packed))
                {
                    packed.AsSpan(0, rowBytes).CopyTo(row);
                    pixels += width;
                    continue;
                }
                if (!shader.TryShadeAndPackLinearOpaque(area.X, y, row, bgra))
                {
                    shader.Shade(area.X, y, colors);
                    if (!Kernels.TryPackOpaque(row, bgra, colors)) return false;
                }
                _gradientRows.Store(key, row);
                pixels += width;
                continue;
            }
            if (!shader.TryShadeAndPackLinearOpaque(area.X, y, row, bgra))
            {
                shader.Shade(area.X, y, colors);
                if (!Kernels.TryPackOpaque(row, bgra, colors)) return false;
            }
            pixels += width;
        }
        // 与通用路径的工作量统计一致：RectCoverage + FillSink 对每个像素计入 Pixels 与 RasterPixels
        _fillSink.Pixels += pixels;
        _fillSink.RasterPixels += pixels;
        _surface.MarkContent(area.X - _surface.OffsetX, area.Y - _surface.OffsetY, area.Width, area.Height);
        return true;
    }

    /// <summary>缩放 + 平移下矩形的设备范围（不抗锯齿时边对齐到整像素）与它和裁剪的交集；不可见时返回 false。</summary>
    bool RectArea(Rect rect, bool aa, out Rect dev, out PixelRect area)
    {
        area = default;
        dev = rect.TransformBounds(_state.Ctm);
        var clip = _state.Clip;
        if (clip.IsEmpty) return false;
        if (!aa) dev = Rect.FromLTRB(MathF.Round(dev.Left), MathF.Round(dev.Top), MathF.Round(dev.Right), MathF.Round(dev.Bottom));
        area = PixelRect.RoundOut(dev).Intersect(clip.Bounds);
        return !area.IsEmpty;
    }

    /// <summary>
    /// 轴对齐矩形的解析式覆盖率（水平覆盖 × 垂直覆盖），逐行交给 <paramref name="sink"/>。每个像素只取决于它自己的坐标，与裁剪区无关。
    /// </summary>
    void RectCoverage(Rect dev, PixelRect area, CoverageSink sink)
    {
        // 解析式覆盖率：水平满覆盖区间 [innerL, innerR) 直接走 sink.Run（直达 FillPixels / SrcOverSolidConst SIMD 通道），
        // 仅在左右边缘 1px 抗锯齿列按标量/单像素输出，彻底省去每行整宽度的 Kernels.Scale 浮点乘与写回。
        int innerL = Math.Max(area.X, (int)MathF.Ceiling(dev.Left));
        int innerR = Math.Min(area.Right, (int)MathF.Floor(dev.Right));
        if (innerR > innerL)
        {
            float leftCov = innerL > area.X ? Overlap(area.X, area.X + 1, dev.Left, dev.Right) : 0f;
            float rightCov = innerR < area.Right ? Overlap(innerR, innerR + 1, dev.Left, dev.Right) : 0f;
            int innerW = innerR - innerL;
            bool hasLeft = innerL == area.X + 1 && leftCov > 0f;
            bool hasRight = innerR + 1 == area.Right && rightCov > 0f;
            if ((innerL - area.X <= 1) && (area.Right - innerR <= 1))
            {
                for (int y = area.Y; y < area.Bottom; y++)
                {
                    float vy = Overlap(y, y + 1, dev.Top, dev.Bottom);
                    if (vy <= 0) continue;
                    if (hasLeft) sink.Run(y, area.X, 1, leftCov * vy);
                    sink.Run(y, innerL, innerW, vy);
                    if (hasRight) sink.Run(y, innerR, 1, rightCov * vy);
                }
                return;
            }
        }
        // Fractional edges on stacked columns normally span one or two pixels.
        // A late helper should not have to grow two 256-float row buffers.
        Span<float> cov = area.Width <= 2 ? stackalloc float[area.Width] : RowScratch(ref _rowA, area.Width);
        Span<float> horizontal = area.Width <= 2 ? stackalloc float[area.Width] : RowScratch(ref _rowB, area.Width);
        for (int x = 0; x < horizontal.Length; x++)
        {
            float px = area.X + x;
            horizontal[x] = Overlap(px, px + 1, dev.Left, dev.Right);
        }
        for (int y = area.Y; y < area.Bottom; y++)
        {
            float vy = Overlap(y, y + 1, dev.Top, dev.Bottom);
            if (vy <= 0) continue;
            if (vy == 1f)
            {
                sink.Row(y, area.X, horizontal);
            }
            else
            {
                Kernels.Scale(horizontal, vy, cov);
                sink.Row(y, area.X, cov);
            }
        }
    }

    // 逐行覆盖率的临时缓冲（只在一次绘制命令内有效；CoverageSink 不保留传入的 Span）
    float[] _rowA = Array.Empty<float>();
    float[] _rowB = Array.Empty<float>();

    static Span<float> RowScratch(ref float[] buffer, int width)
    {
        if (buffer.Length < width) buffer = new float[Math.Max(width, 256)];
        return buffer.AsSpan(0, width);
    }

    static float Overlap(float a0, float a1, float b0, float b1) =>
        MathF.Max(0, MathF.Min(a1, b1) - MathF.Max(a0, b0));

    /// <summary>局部空间包围盒变换到设备空间后是否与当前裁剪范围相交（非有限值保守返回 true）。</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    bool IntersectsClip(Rect localBounds)
    {
        if (!localBounds.IsFinite) return true;
        var dev = localBounds.TransformBounds(_state.Ctm);
        if (!dev.IsFinite) return true;
        return !PixelRect.RoundOut(dev).Intersect(_state.Clip.Bounds).IsEmpty;
    }

    /// <summary>子 DisplayList 的保守包围盒剪枝（外扩 1 设备像素覆盖抗锯齿与字形边缘）。</summary>
    bool IntersectsChildBounds(Rect localBounds)
    {
        if (_state.Clip.IsEmpty) return false;
        if (!localBounds.IsFinite) return true;
        if (localBounds.IsEmpty) return false;
        var dev = localBounds.TransformBounds(_state.Ctm);
        if (!dev.IsFinite) return true;
        return !PixelRect.RoundOut(dev.Inflate(1f)).Intersect(_state.Clip.Bounds).IsEmpty;
    }

    CircleUnionGeometry? _circleUnion;

    void DrawSegment(LineSegment line, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        if (_state.Clip.IsEmpty || !IntersectsClip(line.Bounds.Inflate(stroke.Outset))) return;
        float scale = _state.Ctm.MaxScale();
        if (scale <= 0) return;
        _polylines.Clear();
        var points = _polylines.Rent().Points;
        points.Add(line.P0);
        points.Add(line.P1);
        StrokePolylines(paint, brush, stroke, aa, Flattener.DefaultTolerance / scale,
            stroke.Dashes is not null ? LocalCull(_window, _state.Ctm, stroke) : null);
    }

    // Already straight: feed the same pooled polyline the flattener would have produced,
    // without expanding N verbs or allocating a shared VectorPath wrapper on each replay.
    void StrokeOpenPolyline(scoped ReadOnlySpan<Point> points, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        if (_state.Clip.IsEmpty || points.Length < 2) return;
        float scale = _state.Ctm.MaxScale();
        if (scale <= 0) return;
        if (!IntersectsClip(StrokeBounds(points, stroke))) return;
        LoadPolyline(points);
        StrokePolylines(paint, brush, stroke, aa, Flattener.DefaultTolerance / scale,
            stroke.Dashes is not null ? LocalCull(_window, _state.Ctm, stroke) : null);
    }

    static Rect StrokeBounds(scoped ReadOnlySpan<Point> points, Stroke stroke)
    {
        var lo = new Vector2(float.PositiveInfinity);
        var hi = new Vector2(float.NegativeInfinity);
        foreach (var p in points)
        {
            lo = Vector2.Min(lo, p);
            hi = Vector2.Max(hi, p);
        }
        return Rect.FromLTRB(lo.X, lo.Y, hi.X, hi.Y).Inflate(stroke.Outset);
    }

    void LoadPolyline(scoped ReadOnlySpan<Point> points)
    {
        _polylines.Clear();
        var line = _polylines.Rent().Points;
        line.EnsureCapacity(points.Length);
        foreach (var point in points) line.Add(point);
    }

    void FillPath(VectorPath path, in PaintData paint, object? brush, bool aa, float edgeExponent = 1f)
    {
        if (_state.Clip.IsEmpty || path.IsEmpty || !IntersectsClip(path.Bounds)) return;
        var sink = PrepareSink(paint, brush);
        if (sink == null) return;
        FillPath(path, aa, sink, edgeExponent);
    }

    void FillPath(VectorPath path, bool aa, FillSink sink, float edgeExponent = 1f)
    {
        if (_state.Clip.IsEmpty || path.IsEmpty || !IntersectsClip(path.Bounds)) return;
        _poly.Clear();
        Flattener.FlattenToPolygons(path, _state.Ctm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(_window, 1));
        _rasterizer.Fill(_poly, path.FillRule, aa, _state.Clip.Bounds, _window, _edgeSink.Reset(sink, edgeExponent));
    }

    void StrokePath(VectorPath path, in PaintData paint, object? brush, Stroke stroke, bool aa, float edgeExponent = 1f)
    {
        if (_state.Clip.IsEmpty || path.IsEmpty || !IntersectsClip(path.Bounds.Inflate(stroke.Outset))) return;
        // 在局部空间展平与描边（非均匀缩放下线宽随之变形），再变换到设备空间
        float scale = _state.Ctm.MaxScale();
        if (scale <= 0) return;
        float tol = Flattener.DefaultTolerance / scale;
        // 剔除范围取整个目标而不是裁剪区：范围外以弦代替的曲线、未生成的虚线段会改变同一行上浮点累积的舍入
        var cull = LocalCull(_window, _state.Ctm, stroke);
        // 虚线不能用弦代替范围外的曲线（会改变弧长与可见部分的虚线相位），只在生成虚线时裁剪
        Flattener.FlattenToPolylines(path, tol, stroke.Dashes is null ? cull : null, _polylines);
        StrokePolylines(paint, brush, stroke, aa, tol, cull, edgeExponent);
    }

    void StrokePolylines(in PaintData paint, object? brush, Stroke stroke, bool aa, float tol, CullRect? cull, float edgeExponent = 1f)
    {
        _poly.Clear();
        if (!Stroker.Stroke(_polylines, stroke, tol, _poly, stroke.Dashes is null ? null : cull, _strokePoints, _strokeDirections))
            _degraded?.Invoke($"Dash pattern produces more than {Stroker.MaxDashPieces} visible dashes; stroked as a solid line.");
        _poly.Transform(_state.Ctm);
        var sink = PrepareSink(paint, brush);
        if (sink == null) return;
        _rasterizer.Fill(_poly, FillRule.NonZero, aa, _state.Clip.Bounds, _window, _edgeSink.Reset(sink, edgeExponent));
    }

    /// <summary>
    /// 设备裁剪范围在局部坐标中的外接矩形，按线宽的一半 × 斜接上限（覆盖连接与线帽）外扩；变换不可逆时返回 null（不裁剪）。
    /// 范围外的曲线以弦代替、虚线段不生成几何（GPU 后端共用）。
    /// </summary>
    internal static CullRect? LocalCull(PixelRect device, in Matrix3x2 ctm, Stroke stroke) =>
        CullRect.FromDevice(device, ctm, stroke.Width * 0.5f * MathF.Max(stroke.MiterLimit, 1.5f));

    FillSink? PrepareSink(in PaintData paint, object? brush, Shader? precreated = null)
    {
        var mode = paint.BlendMode;
        if (!Blender.IsSupported(mode))
        {
            _degraded?.Invoke($"Blend mode {mode} is not supported by the software renderer; using SrcOver.");
            mode = BlendMode.SrcOver;
        }
        Shader shader;
        if (precreated is not null)
        {
            shader = precreated;
        }
        else if (brush is null or SolidColorBrush)
        {
            // 纯色填充复用同一个实例（FillSink 会复制颜色，命令结束后不再读取着色器）
            var sc = Shader.Premultiply(brush is SolidColorBrush s ? s.Color : paint.Color);
            if (_state.Opacity < 1f) sc *= _state.Opacity;
            _solidShader.Set(sc);
            shader = _solidShader;
        }
        else
        {
            shader = Shader.Prepare(brush as Brush, paint.Color, _state.Ctm, _solidShader, _gradientShader, _luts);
        }
        if (shader is SolidShader { Color.W: <= 0 } && mode == BlendMode.SrcOver) return null;
        _fillSink.Reset(_surface, _surface.Bitmap, _surface.OffsetX, _surface.OffsetY, _state.Clip, shader, mode,
            _gradientRows, GradientRowCacheEnabled, GradientFastPathEnabled);
        return _fillSink;
    }

    // ---------------------------------------------------------------- 盒阴影

    /// <summary>σ 的上限（设备像素），见 <see cref="ShadowRasterizer.MaxShadowSigma"/>。</summary>
    internal const float MaxShadowSigma = ShadowRasterizer.MaxShadowSigma;

    void BoxShadow(in BoxShadowCmd c)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return;
        if (!ShadowRasterizer.HasFiniteParameters(c))
        {
            _degraded?.Invoke("Box shadow with non-finite parameters ignored.");
            return;
        }
        // 完全透明的阴影不可见：直接跳过，避免浪费整盒模糊、挤出阴影缓存并逐像素混合全零透明值
        if (!(c.Color.A > 0)) return;
        if (!_shadows.ComputePatch(c, _state.Ctm, clip.Bounds, _window, out var patch, _degraded)) return;
        CompositeShadow(c, patch, Shader.Premultiply(c.Color));
    }

    void CompositeShadow(in BoxShadowCmd c, in ShadowRasterizer.ShadowPatch patch, Vector4 color)
    {
        _solidShader.Set(color);
        _fillSink.Reset(_surface, _surface.Bitmap, _surface.OffsetX, _surface.OffsetY, _state.Clip, _solidShader, BlendMode.SrcOver);
        var mask = patch.Mask;
        var maskRect = patch.MaskRect;
        var outRect = patch.OutRect;
        if (patch.IsNineSlice)
        {
            int sx0 = patch.StretchX0, shrinkX = patch.ShrinkX;
            int sy0 = patch.StretchY0, shrinkY = patch.ShrinkY;
            int leftEnd = shrinkX > 0 ? Math.Max(outRect.X, Math.Min(outRect.Right, sx0)) : outRect.Right;
            int midEnd = shrinkX > 0 ? Math.Max(leftEnd, Math.Min(outRect.Right, sx0 + shrinkX)) : outRect.Right;
            int leftW = leftEnd - outRect.X;
            int midW = midEnd - leftEnd;
            int rightW = outRect.Right - midEnd;
            int leftSrcOff = outRect.X - maskRect.X;
            int midSrcCol = sx0 - maskRect.X;
            int rightSrcOff = midEnd - shrinkX - maskRect.X;
            for (int y = outRect.Y; y < outRect.Bottom; y++)
            {
                int sy = shrinkY <= 0 ? y
                    : y < sy0 ? y
                    : y < sy0 + shrinkY ? sy0
                    : y - shrinkY;
                int rowBase = (sy - maskRect.Y) * maskRect.Width;
                if (leftW > 0)
                    _fillSink.Row(y, outRect.X, mask.AsSpan(rowBase + leftSrcOff, leftW));
                if (midW > 0)
                {
                    float midCov = mask[rowBase + midSrcCol];
                    // 卡片内部已被挖空为 0：常数段 O(1) 跳过；上/下平直阴影边带按常量覆盖率一次合成
                    if (midCov > 0f) _fillSink.Run(y, leftEnd, midW, midCov);
                }
                if (rightW > 0)
                    _fillSink.Row(y, midEnd, mask.AsSpan(rowBase + rightSrcOff, rightW));
            }
            return;
        }
        // 非九宫格（小阴影或旋转）：正缩放平移下的外阴影跳过中间已挖空的内接矩形
        var ctm = _state.Ctm;
        if (c.Inset == 0 && ctm.M12 == 0 && ctm.M21 == 0 && ctm.M11 > 0 && ctm.M22 > 0)
        {
            var dev = c.Shape.Rect.TransformBounds(ctm);
            float topR = MathF.Max(c.Shape.TopLeft.Height, c.Shape.TopRight.Height) * ctm.M22;
            float botR = MathF.Max(c.Shape.BottomLeft.Height, c.Shape.BottomRight.Height) * ctm.M22;
            float fl = MathF.Ceiling(dev.Left) + 1f;
            float fr = MathF.Floor(dev.Right) - 1f;
            float ft = MathF.Ceiling(dev.Top + topR) + 1f;
            float fb = MathF.Floor(dev.Bottom - botR) - 1f;
            if (fr > fl && fb > ft)
            {
                int holeLeft = fl <= outRect.X ? outRect.X : fl >= outRect.Right ? outRect.Right : (int)fl;
                int holeRight = fr >= outRect.Right ? outRect.Right : fr <= outRect.X ? outRect.X : (int)fr;
                int holeTop = ft <= outRect.Y ? outRect.Y : ft >= outRect.Bottom ? outRect.Bottom : (int)ft;
                int holeBottom = fb >= outRect.Bottom ? outRect.Bottom : fb <= outRect.Y ? outRect.Y : (int)fb;
                if (holeRight > holeLeft && holeBottom > holeTop)
                {
                    int leftW = holeLeft - outRect.X;
                    int rightW = outRect.Right - holeRight;
                    for (int y = outRect.Y; y < holeTop; y++)
                        _fillSink.Row(y, outRect.X, mask.AsSpan((y - maskRect.Y) * maskRect.Width + (outRect.X - maskRect.X), outRect.Width));
                    for (int y = holeTop; y < holeBottom; y++)
                    {
                        int rowBase = (y - maskRect.Y) * maskRect.Width;
                        if (leftW > 0)
                            _fillSink.Row(y, outRect.X, mask.AsSpan(rowBase + (outRect.X - maskRect.X), leftW));
                        if (rightW > 0)
                            _fillSink.Row(y, holeRight, mask.AsSpan(rowBase + (holeRight - maskRect.X), rightW));
                    }
                    for (int y = holeBottom; y < outRect.Bottom; y++)
                        _fillSink.Row(y, outRect.X, mask.AsSpan((y - maskRect.Y) * maskRect.Width + (outRect.X - maskRect.X), outRect.Width));
                    return;
                }
            }
        }
        // FillSink.Row 不修改传入的覆盖率（有裁剪蒙版时它自己先复制），直接交给它蒙版的行
        for (int y = outRect.Y; y < outRect.Bottom; y++)
            _fillSink.Row(y, outRect.X, mask.AsSpan((y - maskRect.Y) * maskRect.Width + (outRect.X - maskRect.X), outRect.Width));
    }

    // ---------------------------------------------------------------- 图层

    void PushLayer(in PushLayerCmd c, bool isolate, Filter? filter)
    {
        _stack.Push(_state);
        var frame = _freeFrames.Count > 0 ? _freeFrames.Pop() : new LayerFrame();
        frame.Parent = _surface;
        frame.Opacity = c.Opacity;
        frame.BlendMode = c.BlendMode;
        _layers.Push(frame);
        if (filter is not null && PushFilterLayer(c, frame, filter)) return;

        var clip = _state.Clip;
        if (c.HasBounds != 0) clip = ClipWithBounds(clip, PixelRect.RoundOut(c.Bounds.TransformBounds(_state.Ctm)));
        _state = new State(_state.Ctm, clip, true);

        // 不需要隔离的组（不透明度 1、SrcOver、组内全是 SrcOver）等价于直接绘制，不分配离屏
        if (!isolate) return;
        if (clip.IsEmpty || c.Opacity <= 0f && c.BlendMode == BlendMode.SrcOver)
        {
            _state = _state.With(ClipState.Empty);
            return;
        }
        if (_layerDepth >= MaxLayerDepth)
        {
            _degraded?.Invoke($"Layers nested deeper than {MaxLayerDepth} are drawn without an offscreen group (opacity and blend mode ignored).");
            return;
        }
        _layerDepth++;
        frame.Offscreen = true;
        var b = clip.Bounds;
        var bitmap = RentLayerBitmap(b.Size, _surface.Bitmap.Format, exactSize: false);
        frame.OwnedSurface.Reset(bitmap, b.X, b.Y, b.Width, b.Height);
        frame.Layer = frame.OwnedSurface;
        _surface = frame.Layer;
    }

    /// <summary>
    /// 滤镜图层：内容画在不受外层裁剪限制的离屏表面上（范围 = 图层边界 ∩ 渲染目标按滤镜范围外扩，与裁剪无关，所以局部重绘与整帧重绘相同），
    /// 弹出时执行滤镜，再以外层的完整裁剪（含蒙版）合成。返回 false 表示按普通图层处理（超出上限，已上报）。
    /// </summary>
    bool PushFilterLayer(in PushLayerCmd c, LayerFrame frame, Filter filter)
    {
        var ctm = _state.Ctm;
        var parentClip = _state.Clip;
        FilterPlan.DeviceOutset(filter, ctm, out int l, out int t, out int r, out int b);
        var limit = PixelRect.FromLTRB(
            _window.X - Math.Min(l, FilterPlan.MaxOutsideReach), _window.Y - Math.Min(t, FilterPlan.MaxOutsideReach),
            _window.Right + Math.Min(r, FilterPlan.MaxOutsideReach), _window.Bottom + Math.Min(b, FilterPlan.MaxOutsideReach));
        var rect = c.HasBounds != 0 ? PixelRect.RoundOut(c.Bounds.TransformBounds(ctm)).Intersect(limit) : limit;
        // 滤镜输出的范围与外层裁剪不相交（或组不可见）：组内容什么都不用画
        var reach = PixelRect.FromLTRB(rect.X - l, rect.Y - t, rect.Right + r, rect.Bottom + b);
        if (rect.IsEmpty || parentClip.IsEmpty || reach.Intersect(parentClip.Bounds).IsEmpty || c.Opacity <= 0f && c.BlendMode == BlendMode.SrcOver)
        {
            _state = new State(ctm, ClipState.Empty, true);
            return true;
        }
        if ((long)rect.Width * rect.Height > MaxFilterLayerPixels)
        {
            _degraded?.Invoke($"Filter layer larger than {MaxFilterLayerPixels} device pixels drawn without its filter.");
            return false;
        }
        if (_layerDepth >= MaxLayerDepth)
        {
            _degraded?.Invoke($"Layers nested deeper than {MaxLayerDepth} are drawn without an offscreen group (opacity, blend mode and filter ignored).");
            return false;
        }
        _layerDepth++;
        frame.Offscreen = true;
        frame.Filter = filter;
        frame.Ctm = ctm;
        frame.FilterLimit = limit;
        frame.FilterShape = c.HasBounds != 0 ? new RoundRect(c.Bounds, 0f) : null;
        var filterBmp = RentLayerBitmap(rect.Size, _surface.Bitmap.Format, exactSize: true);
        frame.OwnedSurface.Reset(filterBmp, rect.X, rect.Y, rect.Width, rect.Height);
        frame.Layer = frame.OwnedSurface;
        _surface = frame.Layer;
        _state = new State(ctm, RentClip(rect), true);
        return true;
    }

    const int MaxPerspectiveLayerDim = 4096;

    void PushPerspectiveLayer(in PushPerspectiveLayerCmd c, bool aa)
    {
        _stack.Push(_state);
        var frame = _freeFrames.Count > 0 ? _freeFrames.Pop() : new LayerFrame();
        frame.Parent = _surface;
        frame.Opacity = c.Opacity;
        frame.BlendMode = c.BlendMode;
        frame.IsPerspective = true;
        frame.PerspectiveTransform = c.Transform;
        frame.PerspectiveOuterCtm = _state.Ctm;
        frame.PerspectiveBackfaceHidden = c.BackfaceHidden != 0;
        frame.PerspectiveAntiAlias = aa;
        frame.SavedWindow = _window;
        _layers.Push(frame);

        if (_state.Clip.IsEmpty || (c.Opacity <= 0f && c.BlendMode == BlendMode.SrcOver))
        {
            _state = new State(Matrix3x2.Identity, ClipState.Empty, true);
            return;
        }
        if (!PerspectiveQuadRasterizer.IsFinite(in c.Transform))
        {
            _degraded?.Invoke("Perspective layer with non-finite transform ignored.");
            _state = new State(Matrix3x2.Identity, ClipState.Empty, true);
            return;
        }
        if (_layerDepth >= MaxLayerDepth)
        {
            _degraded?.Invoke($"Layers nested deeper than {MaxLayerDepth} are drawn without an offscreen group (perspective, opacity and blend mode ignored).");
            _state = new State(_state.Ctm, _state.Clip, true);
            return;
        }

        Rect localRect;
        if (c.HasBounds != 0)
        {
            localRect = c.Bounds;
        }
        else if (Matrix3x2.Invert(_state.Ctm, out var inv))
        {
            localRect = new Rect(_window.X, _window.Y, _window.Width, _window.Height).TransformBounds(inv);
        }
        else
        {
            localRect = new Rect(0, 0, _window.Width, _window.Height);
        }

        if (!localRect.IsFinite || localRect.IsEmpty)
        {
            _state = new State(Matrix3x2.Identity, ClipState.Empty, true);
            return;
        }

        float layerScale = MathF.Max(_state.Ctm.MaxScale(), 1f);
        float maxDimScale = MathF.Min(
            MaxPerspectiveLayerDim / MathF.Max(localRect.Width, 1e-3f),
            MaxPerspectiveLayerDim / MathF.Max(localRect.Height, 1e-3f));
        if (layerScale > maxDimScale) layerScale = maxDimScale;
        double areaAtScale = (double)localRect.Width * localRect.Height * layerScale * layerScale;
        if (areaAtScale > MaxFilterLayerPixels)
            layerScale *= (float)Math.Sqrt(MaxFilterLayerPixels / areaAtScale);
        if (!(layerScale > 0f) || !float.IsFinite(layerScale))
        {
            _state = new State(Matrix3x2.Identity, ClipState.Empty, true);
            return;
        }

        var scaledRect = new Rect(
            localRect.Left * layerScale,
            localRect.Top * layerScale,
            localRect.Width * layerScale,
            localRect.Height * layerScale);
        var bufRect = PixelRect.RoundOut(scaledRect);
        if (bufRect.IsEmpty)
        {
            _state = new State(Matrix3x2.Identity, ClipState.Empty, true);
            return;
        }
        if (bufRect.Width > MaxPerspectiveLayerDim || bufRect.Height > MaxPerspectiveLayerDim)
        {
            bufRect = new PixelRect(bufRect.X, bufRect.Y,
                Math.Min(bufRect.Width, MaxPerspectiveLayerDim),
                Math.Min(bufRect.Height, MaxPerspectiveLayerDim));
        }

        // 提前投影与裁剪（对背面隐藏、近平面外以及多线程条带光栅中与当前条带不相交的 3D 卡片，
        // 直接跳过离屏位图分配与整棵子树重放）
        var outerCtm = _state.Ctm;
        Span<PerspectiveQuadRasterizer.ClipVertex> earlyClip = stackalloc PerspectiveQuadRasterizer.ClipVertex[6];
        int earlyVerts = PerspectiveQuadRasterizer.ProjectAndClip(
            localRect,
            bufRect.X,
            bufRect.Y,
            layerScale,
            in c.Transform,
            in outerCtm,
            frame.PerspectiveBackfaceHidden,
            earlyClip,
            out var earlyBounds,
            out _);
        if (earlyVerts < 3 || earlyBounds.Intersect(_state.Clip.Bounds).IsEmpty)
        {
            _state = new State(Matrix3x2.Identity, ClipState.Empty, true);
            return;
        }

        _layerDepth++;
        frame.Offscreen = true;
        frame.PerspectiveLocalRect = localRect;
        frame.PerspectiveScale = layerScale;
        var bitmap = RentLayerBitmap(bufRect.Size, _surface.Bitmap.Format, exactSize: true);
        frame.OwnedSurface.Reset(bitmap, bufRect.X, bufRect.Y, bufRect.Width, bufRect.Height);
        frame.Layer = frame.OwnedSurface;
        _surface = frame.Layer;
        _window = bufRect;
        _state = new State(Matrix3x2.CreateScale(layerScale), RentClip(bufRect), true);
    }

    void PopLayer()
    {
        if (_layers.Count == 0) return;
        var frame = _layers.Pop();
        var inner = _state;
        _state = _stack.Count > 0 ? _stack.Pop() : _state;
        if (frame.Offscreen) _layerDepth--;
        if (frame.Layer == null)
        {
            if (frame.IsPerspective) _window = frame.SavedWindow;
            ReleaseFrame(frame);
            return;
        }
        if (frame.IsPerspective)
        {
            PopPerspectiveLayer(frame);
            ReleaseFrame(frame);
            return;
        }
        if (frame.Filter is not null)
        {
            PopFilterLayer(frame);
            ReleaseFrame(frame);
            return;
        }

        _surface = frame.Parent!;
        var layer = frame.Layer;
        var mode = frame.BlendMode;
        if (!Blender.IsSupported(mode))
        {
            _degraded?.Invoke($"Blend mode {mode} is not supported by the software renderer; using SrcOver.");
            mode = BlendMode.SrcOver;
        }
        // 图层内部已经应用过裁剪，合成时只按矩形范围写回。从未写入的像素仍是透明的；
        // 对透明源是恒等操作的混合模式（除 Src / Clear / DstIn 外）可以只合成实际内容的包围盒。
        var layerRect = new PixelRect(layer.OffsetX, layer.OffsetY, layer.Width, layer.Height);
        var contentRect = layer.ContentBounds.IsEmpty ? default
            : new PixelRect(layer.OffsetX + layer.ContentBounds.X, layer.OffsetY + layer.ContentBounds.Y,
                layer.ContentBounds.Width, layer.ContentBounds.Height);
        bool canCropToContent = TransparentSourceIsIdentity(mode);
        var compositeRect = canCropToContent ? contentRect : layerRect;
        if (compositeRect.IsEmpty)
        {
            ReturnLayerBitmap(layer.Bitmap);
            ReleaseFrame(frame);
            return;
        }

        if (mode == BlendMode.SrcOver && layer.Bitmap.Format == _surface.Bitmap.Format)
        {
            var area = compositeRect.Intersect(inner.Clip.Bounds);
            _fillSink.Pixels += (long)area.Width * area.Height;
            if (frame.Opacity > 0 && !area.IsEmpty)
            {
                int srcX = (area.X - layer.OffsetX) * 4;
                int dstX = (area.X - _surface.OffsetX) * 4;
                int width = area.Width * 4;
                for (int y = area.Y; y < area.Bottom; y++)
                {
                    var src = layer.Bitmap.GetRow(y - layer.OffsetY).Slice(srcX, width);
                    var dst = _surface.Bitmap.GetRow(y - _surface.OffsetY).Slice(dstX, width);
                    Kernels.SrcOverBitmapRow(dst, src, frame.Opacity);
                }
                _surface.MarkContent(area.X - _surface.OffsetX, area.Y - _surface.OffsetY, area.Width, area.Height);
            }
            ReturnLayerBitmap(layer.Bitmap);
            ReleaseFrame(frame);
            return;
        }
        _bitmapRowShader.Reset(layer.Bitmap, layer.OffsetX, layer.OffsetY);
        _fillSink.Reset(_surface, _surface.Bitmap, _surface.OffsetX, _surface.OffsetY,
            RentClip(inner.Clip.Bounds), _bitmapRowShader, mode);
        // 行缓冲复用（FillSink 会立即把覆盖率复制走）
        var cov = RowScratch(ref _rowA, compositeRect.Width);
        for (int i = 0; i < cov.Length; i++) cov[i] = frame.Opacity;
        for (int y = compositeRect.Y; y < compositeRect.Bottom; y++) _fillSink.Row(y, compositeRect.X, cov);
        _bitmapRowShader.Clear();
        ReturnLayerBitmap(layer.Bitmap);
        ReleaseFrame(frame);
    }

    /// <summary>源像素完全透明时该混合 / 合成模式是否保持目标不变。Src 与 Clear 会写入透明，DstIn 会把目标裁掉。</summary>
    static bool TransparentSourceIsIdentity(BlendMode mode) =>
        mode is not (BlendMode.Src or BlendMode.Clear or BlendMode.DstIn
            or BlendMode.SrcIn or BlendMode.SrcOut or BlendMode.DstAtop);

    // ---------------- 离屏图层位图池 ----------------
    // 透明度 / 混合模式 / 滤镜图层每帧都要一张与图层范围同尺寸的离屏位图。逐帧 new Bitmap 是一次本机分配加整幅清零，
    // 并注册终结器；同一图层在相邻帧里尺寸通常不变，所以按（尺寸, 格式）精确匹配复用少量位图。位图只在图层弹出之后归还，
    // 归还时它已不再被任何着色器引用。

    const int MaxPooledLayers = 8;
    const long MaxPooledLayerBytes = 16L << 20;
    readonly List<Bitmap> _layerPool = new();

    Bitmap RentLayerBitmap(PixelSize size, PixelFormat format, bool exactSize)
    {
        int best = -1;
        long bestArea = long.MaxValue;
        long reqArea = (long)size.Width * size.Height;
        for (int i = _layerPool.Count - 1; i >= 0; i--)
        {
            var b = _layerPool[i];
            if (b.Format != format) continue;
            if (b.Size == size)
            {
                best = i;
                break;
            }
            if (!exactSize && b.Width >= size.Width && b.Height >= size.Height)
            {
                long area = (long)b.Width * b.Height;
                // 避免用一张大离屏位图长期占据或浪费：面积不超过需求的 4 倍或额外像素不超过 4096（如 64×64）
                if (area < bestArea && (area <= reqArea * 4 || area - reqArea <= 4096))
                {
                    best = i;
                    bestArea = area;
                }
            }
        }
        if (best >= 0)
        {
            var b = _layerPool[best];
            _layerPool.RemoveAt(best);
            // 只清零本次图层实际使用的左上子矩形区域，与新建位图等价
            int clearBytes = size.Width * 4;
            for (int y = 0; y < size.Height; y++) b.GetRow(y).Slice(0, clearBytes).Clear();
            return b;
        }
        return new Bitmap(size, format);
    }

    void ReturnLayerBitmap(Bitmap bitmap)
    {
        if ((long)bitmap.RowBytes * bitmap.Height > MaxPooledLayerBytes)
        {
            bitmap.Dispose();
            return;
        }
        if (_layerPool.Count >= MaxPooledLayers)
        {
            _layerPool[0].Dispose();
            _layerPool.RemoveAt(0);
        }
        _layerPool.Add(bitmap);
    }

    /// <summary>释放池中的离屏位图（渲染目标释放时调用；遗漏时由位图的终结器兜底）。</summary>
    internal void ReleasePooledResources()
    {
        _retainedCurve = _activeCurve = null;
        _retainedPrimitives = _activePrimitives = null;
        _batchPlan = _scheduledBatch = null;
        _batchMasks = null;
        _batchRows = [];
        _strokeDirections.Clear();
        _strokeDirections.Capacity = 0;
        _roundSink.Reset(Array.Empty<float>(), default);
        foreach (var b in _layerPool) b.Dispose();
        _layerPool.Clear();
        _roundClips.Clear();
        _fillRun = null;
        _localFills = null;
        _directRoundCache = null;
        _roundSeenHashes = null;
        _roundScratch = null;
        _frameMasks.Clear();
        _frameMasksUsed = 0;
        _nextFill = 0;
        _shadows.Cache.Clear();
        _glyphCache.Clear();
        _gradientRows.Clear();
        _filters?.ClearPools();
        _filters = null;
        ReleaseBandWorkers();
    }

    /// <summary>把图层帧清空后放回复用池（不留下位图与父表面的引用）。</summary>
    void ReleaseFrame(LayerFrame frame)
    {
        frame.Reset();
        _freeFrames.Push(frame);
    }

    void PopPerspectiveLayer(LayerFrame frame)
    {
        _surface = frame.Parent!;
        _window = frame.SavedWindow;
        var layer = frame.Layer!;
        try
        {
            var mode = frame.BlendMode;
            if (!Blender.IsSupported(mode))
            {
                _degraded?.Invoke($"Blend mode {mode} is not supported by the software renderer; using SrcOver.");
                mode = BlendMode.SrcOver;
            }
            if (layer.ContentBounds.IsEmpty && TransparentSourceIsIdentity(mode)) return;

            PerspectiveQuadRasterizer.Rasterize(
                layer.Bitmap,
                layer.OffsetX,
                layer.OffsetY,
                frame.PerspectiveLocalRect,
                frame.PerspectiveScale,
                in frame.PerspectiveTransform,
                in frame.PerspectiveOuterCtm,
                frame.PerspectiveBackfaceHidden,
                frame.PerspectiveAntiAlias,
                frame.Opacity,
                mode,
                _surface.Bitmap,
                _surface.OffsetX,
                _surface.OffsetY,
                _state.Clip,
                out var writtenBounds,
                out long workPixels);

            if (!writtenBounds.IsEmpty)
                _surface.MarkContent(writtenBounds.X - _surface.OffsetX, writtenBounds.Y - _surface.OffsetY,
                    writtenBounds.Width, writtenBounds.Height);
            _fillSink.Pixels += workPixels;
            _fillSink.RasterPixels += workPixels;
        }
        finally
        {
            ReturnLayerBitmap(layer.Bitmap);
        }
    }

    void PopFilterLayer(LayerFrame frame)
    {
        _surface = frame.Parent!;
        var layer = frame.Layer!;
        var layerRect = new PixelRect(layer.OffsetX, layer.OffsetY, layer.Width, layer.Height);
        long budget = _workBudget - (_rasterizer.Work + _fillSink.Pixels);
        byte[]? result;
        PixelRect rr;
        try
        {
            result = Filters.RunToRgbaBuffer(frame.Filter!, frame.Ctm, layer.Bitmap, layerRect, layerRect, frame.FilterLimit, _degraded, ref _filterWork, budget, out rr, _state.Clip.Bounds, frame.FilterShape);
        }
        finally
        {
            ReturnLayerBitmap(layer.Bitmap);
        }
        if (result is null) return;
        try
        {
            var mode = frame.BlendMode;
            if (!Blender.IsSupported(mode))
            {
                _degraded?.Invoke($"Blend mode {mode} is not supported by the software renderer; using SrcOver.");
                mode = BlendMode.SrcOver;
            }
            // 滤镜的结果受外层的完整裁剪（含圆角 / 路径蒙版）
            var clip = _state.Clip;
            var area = rr.Intersect(clip.Bounds);
            if (area.IsEmpty) return;
            if (mode == BlendMode.SrcOver && !clip.HasMask && _surface.Bitmap.Format == PixelFormat.Rgba8888)
            {
                _fillSink.Pixels += (long)area.Width * area.Height;
                if (frame.Opacity > 0f)
                {
                    int srcOffX = (area.X - rr.X) * 4;
                    int srcStride = rr.Width * 4;
                    int dstOffX = (area.X - _surface.OffsetX) * 4;
                    int widthBytes = area.Width * 4;
                    for (int y = area.Y; y < area.Bottom; y++)
                    {
                        var src = result.AsSpan((y - rr.Y) * srcStride + srcOffX, widthBytes);
                        var dst = _surface.Bitmap.GetRow(y - _surface.OffsetY).Slice(dstOffX, widthBytes);
                        Kernels.SrcOverBitmapRow(dst, src, frame.Opacity);
                    }
                    _surface.MarkContent(area.X - _surface.OffsetX, area.Y - _surface.OffsetY, area.Width, area.Height);
                }
                return;
            }
            _backdropShader.Reset(result, rr);
            _fillSink.Reset(_surface, _surface.Bitmap, _surface.OffsetX, _surface.OffsetY, clip, _backdropShader, mode);
            // 行缓冲复用（FillSink 会立即把覆盖率复制走）
            var cov = RowScratch(ref _rowA, area.Width);
            for (int i = 0; i < cov.Length; i++) cov[i] = frame.Opacity;
            for (int y = area.Y; y < area.Bottom; y++) _fillSink.Row(y, area.X, cov);
        }
        finally
        {
            _backdropShader.Clear();
            _filters?.ReturnBuffer(result);
        }
    }

    // ---------------------------------------------------------------- 背景滤镜

    /// <summary>
    /// 背景滤镜（DisplayList 的 DrawBackdrop）：捕获当前表面执行滤镜，再在形状之内以 Src 写回（覆盖率 × 不透明度插值）。
    /// 捕获像素可来自裁剪外；玻璃滤镜只读取最终输出所需的范围。
    /// </summary>
    void DrawBackdrop(in DrawBackdropCmd c, Filter filter, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty || filter.IsEmpty) return;
        var ctm = _state.Ctm;
        var shapeDev = c.Shape.Rect.TransformBounds(ctm);
        var shapePx = PixelRect.RoundOut(shapeDev);
        var area = shapePx.Intersect(clip.Bounds);
        if (area.IsEmpty) return;
        FilterPlan.DeviceOutset(filter, ctm, out int l, out int t, out int r, out int b);
        var limit = _window;
        var input = PixelRect.FromLTRB(shapePx.X - l, shapePx.Y - t, shapePx.Right + r, shapePx.Bottom + b).Intersect(limit);
        var surfaceRect = new PixelRect(_surface.OffsetX, _surface.OffsetY, _surface.Bitmap.Width, _surface.Bitmap.Height);
        if ((long)input.Width * input.Height > MaxFilterLayerPixels)
        {
            _degraded?.Invoke($"Backdrop filter larger than {MaxFilterLayerPixels} device pixels ignored.");
            return;
        }
        long budget = _workBudget - (_rasterizer.Work + _fillSink.Pixels);
        var result = Filters.RunToRgbaBuffer(filter, ctm, _surface.Bitmap, surfaceRect, input, limit, _degraded, ref _filterWork, budget, out var rr, area, c.Shape, pruneInput: filter.IsShapeDependent);
        if (result is null) return;
        try
        {
            // 滤镜已捕获背景；光栅器发出的段互不重叠，可直接合成，不需要整块覆盖率蒙版。
            _backdropShader.Reset(result, rr);
            _fillSink.Reset(_surface, _surface.Bitmap, _surface.OffsetX, _surface.OffsetY, clip, _backdropShader, BlendMode.Src);
            var sink = _backdropSink.Reset(_fillSink, c.Opacity);
            if (c.Shape.IsRect && ctm.IsScaleTranslate())
            {
                var dev = shapeDev;
                if (!aa) dev = Rect.FromLTRB(MathF.Round(dev.Left), MathF.Round(dev.Top), MathF.Round(dev.Right), MathF.Round(dev.Bottom));
                RectCoverage(dev, area, sink);
            }
            else
            {
                var path = c.Shape.IsRect ? RectPath(c.Shape.Rect) : RoundRectPath(c.Shape);
                _poly.Clear();
                Flattener.FlattenToPolygons(path, ctm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(_window, 1));
                _rasterizer.Fill(_poly, FillRule.NonZero, aa, area, _window, sink);
            }
        }
        finally
        {
            _backdropShader.Clear();
            _filters?.ReturnBuffer(result);
        }
    }

    readonly FilteredBackdropShader _backdropShader = new();
    readonly BackdropCoverageSink _backdropSink = new();

    sealed class BackdropCoverageSink : CoverageSink
    {
        FillSink _fill = null!;
        float _opacity;
        float[] _scaled = Array.Empty<float>();

        public BackdropCoverageSink Reset(FillSink fill, float opacity)
        {
            _fill = fill;
            _opacity = opacity;
            return this;
        }

        public override void Row(int y, int x, Span<float> coverage)
        {
            if (_opacity < 1f)
            {
                var scaled = RowScratch(ref _scaled, coverage.Length);
                Kernels.Scale(coverage, _opacity, scaled);
                _fill.Row(y, x, scaled);
            }
            else _fill.Row(y, x, coverage);
        }

        public override void Run(int y, int x, int length, float coverage)
        {
            float alpha = coverage * _opacity;
            if (alpha != 1f || !_fill.TryCopyBackdropRun(y, x, length))
                _fill.Run(y, x, length, alpha);
        }
    }

    /// <summary>直接读取滤镜产出的 8 位预乘 RGBA 池化缓冲；范围外为透明黑（避免中间位图分配与通道重排）。</summary>
    sealed class FilteredBackdropShader : Shader
    {
        byte[]? _rgba;
        PixelRect _rect;

        public void Reset(byte[] rgba, PixelRect rect)
        {
            _rgba = rgba;
            _rect = rect;
        }

        public void Clear() => _rgba = null;

        public bool TryCopyRow(int x, int y, Span<byte> destination, bool bgra)
        {
            var buf = _rgba;
            int count = destination.Length / 4;
            if (buf is null || y < _rect.Y || y >= _rect.Bottom || x < _rect.X || x > _rect.Right - count) return false;
            var src = buf.AsSpan(((y - _rect.Y) * _rect.Width + (x - _rect.X)) * 4, destination.Length);
            if (!bgra)
            {
                src.CopyTo(destination);
            }
            else
            {
                var from = MemoryMarshal.Cast<byte, uint>(src);
                var to = MemoryMarshal.Cast<byte, uint>(destination);
                for (int i = 0; i < count; i++)
                {
                    uint v = from[i];
                    to[i] = (v & 0xFF00FF00u) | ((v & 0x00FF0000u) >> 16) | ((v & 0x000000FFu) << 16);
                }
            }
            return true;
        }

        public override void Shade(int x, int y, Span<Vector4> destination)
        {
            var buf = _rgba;
            if (buf is null || y < _rect.Y || y >= _rect.Bottom)
            {
                destination.Clear();
                return;
            }
            int rowBase = (y - _rect.Y) * _rect.Width * 4;
            const float k = 1 / 255f;
            for (int i = 0; i < destination.Length; i++)
            {
                int px = x + i - _rect.X;
                if ((uint)px >= (uint)_rect.Width)
                {
                    destination[i] = default;
                    continue;
                }
                int o = rowBase + px * 4;
                destination[i] = new Vector4(buf[o] * k, buf[o + 1] * k, buf[o + 2] * k, buf[o + 3] * k);
            }
        }
    }

    static byte ToByte(float v) => (byte)(Math.Max(0f, Math.Min(1f, v)) * 255f + 0.5f);

    /// <summary>覆盖率 → 裁剪蒙版 → 着色 → 混合 写入当前表面。</summary>
    sealed unsafe partial class FillSink : CoverageSink
    {
        Bitmap _target = null!;
        Surface _surface = null!;
        int _ox, _oy;
        ClipState _clip = null!;
        Shader _shader = null!;
        BlendMode _mode;
        Vector4[] _colors = Array.Empty<Vector4>();
        Vector4 _solid;

        /// <summary>本帧经过裁剪与混合的像素数（工作量统计，见 <see cref="MaxWorkPerFrame"/>）。</summary>
        public long Pixels;

        /// <summary>本帧实际着色的像素数：已按裁剪区域截断并去掉零覆盖的两端（测量用，不计工作量）。</summary>
        public long RasterPixels;
        bool _isSolid;
        bool _hasMask;
        float[] _cov = Array.Empty<float>();
        GradientRowCache? _rows;
        bool _rowsEnabled;
        bool _fastPathEnabled;

        public void Reset(Surface surface, Bitmap target, int ox, int oy, ClipState clip, Shader shader, BlendMode mode,
            GradientRowCache? rows = null, bool rowsEnabled = true, bool fastPathEnabled = true)
        {
            _target = target; _surface = surface; _ox = ox; _oy = oy; _clip = clip; _shader = shader; _mode = mode;
            _isSolid = shader is SolidShader;
            _hasMask = clip.HasMask;
            _solid = shader is SolidShader solid ? solid.Color : default;
            _rows = rows;
            _rowsEnabled = rowsEnabled;
            _fastPathEnabled = fastPathEnabled;
        }

        public override void Row(int y, int x, Span<float> coverage)
        {
            // 限制在裁剪矩形内
            var b = _clip.Bounds;
            if (y < b.Y || y >= b.Bottom) return;
            int start = Math.Max(x, b.X), end = Math.Min(x + coverage.Length, b.Right);
            if (end <= start) return;
            int n = end - start;
            // 没有裁剪蒙版时 Blend 只读覆盖率：直接用调用方的行（光栅器的行缓冲、阴影蒙版），省去逐行复制。
            // 有蒙版时 ClipState.Apply 要原地相乘，先复制到自己的缓冲（调用方的数据可能是共享的缓存）
            if (!_hasMask || !_clip.HasMaskAt(y))
            {
                Blend(y, start, coverage.Slice(start - x, n));
                return;
            }
            if (_cov.Length < n) _cov = new float[Math.Max(n, 256)];
            var cov = new Span<float>(_cov, 0, n);
            coverage.Slice(start - x, n).CopyTo(cov);
            Blend(y, start, cov);
        }

        // 全覆盖的 Src 等价于用滤镜结果直接替换；蒙版裁剪和不完整的结果段仍走常规混合。
        public bool TryCopyBackdropRun(int y, int x, int length)
        {
            var b = _clip.Bounds;
            if (y < b.Y || y >= b.Bottom) return true;
            int start = Math.Max(x, b.X), end = Math.Min(x + length, b.Right);
            if (end <= start) return true;
            if (_mode != BlendMode.Src || (_hasMask && _clip.HasMaskAt(y)) || _shader is not FilteredBackdropShader backdrop) return false;
            int n = end - start;
            var dst = _target.GetRow(y - _oy).Slice((start - _ox) * 4, n * 4);
            if (!backdrop.TryCopyRow(start, y, dst, _target.Format == PixelFormat.Bgra8888)) return false;
            Pixels += n;
            RasterPixels += n;
            _surface.MarkContent(start - _ox, y - _oy, n, 1);
            return true;
        }

        /// <summary>
        /// 常量覆盖率段（形状内部）。不透明纯色、SrcOver、没有裁剪蒙版且全覆盖时直接整段写入打包好的颜色——
        /// 与 SrcOverSolid 在覆盖率 1、alpha 1 时写入的字节相同；其余情况展开后走 <see cref="Row"/>。
        /// </summary>
        public override void Run(int y, int x, int length, float coverage)
        {
            if (coverage > 0f && _isSolid && _mode == BlendMode.SrcOver && (!_hasMask || !_clip.HasMaskAt(y)))
            {
                var b = _clip.Bounds;
                if (y < b.Y || y >= b.Bottom) return;
                int start = Math.Max(x, b.X), end = Math.Min(x + length, b.Right);
                if (end <= start) return;
                int n = end - start;
                Pixels += n;
                RasterPixels += n;
                var dst = _target.GetRow(y - _oy).Slice((start - _ox) * 4, n * 4);
                bool bgra = _target.Format == PixelFormat.Bgra8888;
                if (coverage >= 1f && _solid.W >= 1f)
                {
                    float r = bgra ? _solid.Z : _solid.X, g = _solid.Y, bl = bgra ? _solid.X : _solid.Z;
                    Kernels.FillPixels(dst, ScalarKernels.ToByte(r), ScalarKernels.ToByte(g), ScalarKernels.ToByte(bl), 255);
                }
                else
                {
                    Kernels.SrcOverSolidConst(dst, bgra, _solid, coverage);
                }
                _surface.MarkContent(start - _ox, y - _oy, n, 1);
                return;
            }
            if (coverage >= 1f && _shader is ImageShader { CanShadeOver: true } image && _mode == BlendMode.SrcOver && (!_hasMask || !_clip.HasMaskAt(y)))
            {
                RunImage(image, y, x, length);
                return;
            }
            if (coverage >= 1f && _fastPathEnabled && _shader is GradientShader grad && grad.CanShadeLinearOpaque
                && _mode is BlendMode.Src or BlendMode.SrcOver && (!_hasMask || !_clip.HasMaskAt(y)))
            {
                var b = _clip.Bounds;
                if (y < b.Y || y >= b.Bottom) return;
                int start = Math.Max(x, b.X), end = Math.Min(x + length, b.Right);
                if (end <= start) return;
                int n = end - start;
                var dst = _target.GetRow(y - _oy).Slice((start - _ox) * 4, n * 4);
                bool bgra = _target.Format == PixelFormat.Bgra8888;
                if (_rows is not null && _rowsEnabled && n >= GradientRowCache.MinSpan)
                {
                    var key = grad.CreateRowKey(y, start, n, bgra);
                    if (_rows.TryGet(key, out var packed))
                    {
                        Pixels += n;
                        RasterPixels += n;
                        packed.AsSpan(0, n * 4).CopyTo(dst);
                        _surface.MarkContent(start - _ox, y - _oy, n, 1);
                        return;
                    }
                    if (grad.TryShadeAndPackLinearOpaque(start, y, dst, bgra))
                    {
                        Pixels += n;
                        RasterPixels += n;
                        _rows.Store(key, dst);
                        _surface.MarkContent(start - _ox, y - _oy, n, 1);
                        return;
                    }
                }
                else if (grad.TryShadeAndPackLinearOpaque(start, y, dst, bgra))
                {
                    Pixels += n;
                    RasterPixels += n;
                    _surface.MarkContent(start - _ox, y - _oy, n, 1);
                    return;
                }
            }
            base.Run(y, x, length, coverage);
        }

        /// <summary>图片的全覆盖段：直接合成到目标字节。独立成方法，不增大 <see cref="Run"/> 的栈帧。</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        void RunImage(ImageShader image, int y, int x, int length)
        {
            var b = _clip.Bounds;
            if (y < b.Y || y >= b.Bottom) return;
            int start = Math.Max(x, b.X), end = Math.Min(x + length, b.Right);
            if (end <= start) return;
            int n = end - start;
            Pixels += n;
            RasterPixels += n;
            image.ShadeOver(start, y, _target.GetRow(y - _oy).Slice((start - _ox) * 4, n * 4), _target.Format == PixelFormat.Bgra8888);
            _surface.MarkContent(start - _ox, y - _oy, n, 1);
        }

        /// <summary>
        /// 与 <see cref="Row"/> 相同，但覆盖率为 8 位（字形掩码）：先跳过两端的零字节，再经 <paramref name="lut"/> 转为浮点。
        /// 结果与先转换为浮点再调用 <see cref="Row"/> 逐字节一致。
        /// </summary>
        public void RowA8(int y, int x, ReadOnlySpan<byte> coverage, float[] lut)
        {
            var b = _clip.Bounds;
            if (y < b.Y || y >= b.Bottom) return;
            int start = Math.Max(x, b.X), end = Math.Min(x + coverage.Length, b.Right);
            while (start < end && coverage[start - x] == 0) start++;
            while (end > start && coverage[end - 1 - x] == 0) end--;
            if (end <= start) return;
            int n = end - start;
            if (_isSolid && _mode == BlendMode.SrcOver && (!_hasMask || !_clip.HasMaskAt(y)))
            {
                Pixels += n;
                RasterPixels += n;
                _surface.MarkContent(start - _ox, y - _oy, n, 1);
                var dst = _target.GetRow(y - _oy).Slice((start - _ox) * 4, n * 4);
                Kernels.SrcOverSolidA8(dst, _target.Format == PixelFormat.Bgra8888, _solid, coverage.Slice(start - x, n), lut);
                return;
            }
            if (_cov.Length < n) _cov = new float[Math.Max(n, 256)];
            var cov = new Span<float>(_cov, 0, n);
            var src = coverage.Slice(start - x, n);
            for (int i = 0; i < n; i++) cov[i] = lut[src[i]];
            Blend(y, start, cov);
        }

        /// <summary>
        /// 纯色 SrcOver 的整块 A8 掩码（字形）：裁剪、取行与内容标记每块只做一次；结果与逐行 <see cref="RowA8"/> 逐字节相同。
        /// 有裁剪蒙版或不是纯色时返回 false。[y0, y1) 已在裁剪范围内。
        /// </summary>
        public bool TryBlitMask(byte[] coverage, int width, int left, int top, int y0, int y1)
        {
            if (!_isSolid || _mode != BlendMode.SrcOver || (_hasMask && _clip.HasMaskIn(y0, y1))) return false;
            var b = _clip.Bounds;
            int start = Math.Max(left, b.X), end = Math.Min(left + width, b.Right);
            if (end <= start) return true;
            int n = end - start, h = y1 - y0;
            Pixels += (long)n * h;
            RasterPixels += (long)n * h;
            _surface.MarkContent(start - _ox, y0 - _oy, n, h);
            bool bgra = _target.Format == PixelFormat.Bgra8888;
            int offset = (y0 - top) * width + (start - left), stride = _target.RowBytes, room = b.Right - start;
            int length = (h - 1) * stride + room * 4;
            fixed (byte* d = &System.Runtime.InteropServices.MemoryMarshal.GetReference(_target.GetRow(y0 - _oy)))
                Kernels.SrcOverSolidMask(new Span<byte>(d + (start - _ox) * 4, length), stride, room, bgra, _solid,
                    coverage.AsSpan(offset), width, n, h, s_coverageLut);
            GC.KeepAlive(_target);
            return true;
        }

        void Blend(int y, int start, Span<float> cov)
        {
            int n = cov.Length;
            Pixels += n;
            if (_hasMask && _clip.HasMaskAt(y)) _clip.Apply(y, start, cov);

            // 去掉两端的零覆盖，减少着色量
            int first = 0, last = n - 1;
            while (first <= last && cov[first] <= 0) first++;
            while (last >= first && cov[last] <= 0) last--;
            if (first > last) return;
            int count = last - first + 1;
            RasterPixels += count;
            _surface.MarkContent(start + first - _ox, y - _oy, count, 1);

            var dst = _target.GetRow(y - _oy).Slice((start + first - _ox) * 4, count * 4);
            bool bgra = _target.Format == PixelFormat.Bgra8888;
            if (_isSolid)
            {
                // 纯色不需要逐像素着色；非 SrcOver 混合才需要颜色行暂存
                if (_mode != BlendMode.SrcOver && _colors.Length < count) _colors = new Vector4[Math.Max(count, 256)];
                Blender.BlendSolidRow(dst, bgra, _solid, cov.Slice(first, count), _mode, _colors);
                return;
            }
            if (_colors.Length < count) _colors = new Vector4[Math.Max(count, 256)];
            var colors = new Span<Vector4>(_colors, 0, count);
            // 静态渐变：整行/整段命中行颜色缓存时直接写预乘字节；覆盖率不足 1 的像素仍走 Shade + BlendRow，
            // 所以结果与未命中逐字节相同。只在 Src / SrcOver 下使用（其他混合模式依赖目标像素，不能直接写）。
            if (_rows is not null && _rowsEnabled && count >= GradientRowCache.MinSpan
                && _shader is GradientShader gradient && _mode is BlendMode.Src or BlendMode.SrcOver)
            {
                var covSlice = cov.Slice(first, count);
                var key = gradient.CreateRowKey(y, start + first, count, bgra);
                if (_rows.TryGet(key, out var packed))
                {
                    BlendCachedGradient(gradient, packed, y, start + first, count, covSlice, dst, bgra);
                    return;
                }
                gradient.Shade(start + first, y, colors);
                Blender.BlendRow(dst, bgra, colors, covSlice, _mode);
                // 只缓存整行 alpha ≥ 1 的结果：半透明像素的混合依赖目标，缓存没有意义
                if (AllOpaque(colors) && _rows.CanStore(key, count)) _rows.StoreOwned(key, PackRow(colors, bgra));
                return;
            }
            _shader.Shade(start + first, y, colors);
            Blender.BlendRow(dst, bgra, colors, cov.Slice(first, count), _mode);
        }

        /// <summary>命中行缓存：覆盖率恰为 1 的线段直接写缓存字节，其余线段照旧着色 + 混合（逐像素结果不变）。</summary>
        void BlendCachedGradient(GradientShader shader, ReadOnlySpan<byte> packed, int y, int x, int count,
            Span<float> cov, Span<byte> dst, bool bgra)
        {
            int i = 0;
            while (i < count)
            {
                if (cov[i] >= 1f)
                {
                    int j = i + 1;
                    while (j < count && cov[j] >= 1f) j++;
                    packed.Slice(i * 4, (j - i) * 4).CopyTo(dst.Slice(i * 4, (j - i) * 4));
                    i = j;
                }
                else
                {
                    int j = i + 1;
                    while (j < count && cov[j] < 1f) j++;
                    int len = j - i;
                    var colors = new Span<Vector4>(_colors, 0, len);
                    shader.Shade(x + i, y, colors);
                    Blender.BlendRow(dst.Slice(i * 4, len * 4), bgra, colors, cov.Slice(i, len), _mode);
                    i = j;
                }
            }
        }

        static bool AllOpaque(ReadOnlySpan<Vector4> colors)
        {
            for (int i = 0; i < colors.Length; i++)
                if (!(colors[i].W >= 1f)) return false;   // NaN 也视为不透明失败
            return true;
        }

        static byte[] PackRow(ReadOnlySpan<Vector4> colors, bool bgra)
        {
            var packed = new byte[colors.Length * 4];
            for (int i = 0; i < colors.Length; i++)
            {
                var c = colors[i];
                int o = i * 4;
                packed[o] = ScalarKernels.ToByte(bgra ? c.Z : c.X);
                packed[o + 1] = ScalarKernels.ToByte(c.Y);
                packed[o + 2] = ScalarKernels.ToByte(bgra ? c.X : c.Z);
                packed[o + 3] = 255;
            }
            return packed;
        }
    }
}
