using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

/// <summary>
/// GPU 后端的 DisplayList 解释器（design/03 管线的「解释 → 资源准备 → 批处理」三步）：把命令变成 <see cref="GpuQuadInstance"/>，
/// 准备好图集与查找表，按（纹理、混合）合批而不改变绘制顺序。不接触 GPU：输出 <see cref="FrameGraph"/> 交给 <see cref="FrameEncoder"/>。
/// <para>
/// 语义以软件后端（<see cref="RasterContext"/>）为准，逐条对照：
/// 轴对齐矩形、圆角矩形、矩形描边与无虚线的圆角描边走解析覆盖率（着色器）；任意路径、描边与旋转/错切下的形状在 CPU 上用软件后端的同一份
/// 光栅器代码（Raster/：展平、描边、光栅化、阴影、字形、图层隔离判定、渐变查找表）生成 A8 掩码；
/// 字形掩码与软件后端逐字节相同、放进图集；裁剪矩形对齐像素时只收缩范围，否则生成浮点蒙版（与软件后端相同的算法）后上传；
/// 图层渲染到离屏纹理再合成；非 SrcOver 的混合模式先拷贝目标区域，在着色器里混合。
/// </para>
/// </summary>
internal sealed partial class FrameRecorder
{
    /// <summary>嵌套 DisplayList 的最大深度（与软件后端相同）；更深的部分忽略并上报降级（防止恶意构造的深嵌套耗尽栈）。</summary>
    public const int MaxNestingDepth = RasterContext.MaxNestingDepth;

    /// <summary>一帧最多重放的命令数（含嵌套展开），与软件后端相同，见 <see cref="RasterContext.MaxCommandsPerFrame"/>。</summary>
    public const long MaxCommandsPerFrame = RasterContext.MaxCommandsPerFrame;

    /// <summary>
    /// 离屏图层的最大嵌套深度（与软件后端相同）。更深的图层不再分配离屏纹理，内容直接画进父目标（组透明度与混合模式被忽略，并上报降级），
    /// 防止恶意构造的深嵌套占用无界的显存。
    /// </summary>
    public const int MaxLayerDepth = RasterContext.MaxLayerDepth;

    /// <summary>
    /// 一帧在 CPU 上光栅化掩码（路径、描边、裁剪、字形、阴影回退）的工作量上限，与软件后端相同（<see cref="RasterContext.MaxWorkPerFrame"/>）。
    /// 与下面两个上限一起挡住「少量命令、每条都很贵」的输入（嵌套 DisplayList 的扇出）；超出任一上限时停止本帧其余的绘制并上报降级。
    /// </summary>
    public const long MaxWorkPerFrame = RasterContext.MaxWorkPerFrame;

    /// <summary>一帧所有实例覆盖的像素总数上限（GPU 的填充量；2³⁴ 约为 4K 全屏重画 2000 次）。</summary>
    public const long MaxInstancePixelsPerFrame = 1L << 34;

    /// <summary>一帧的实例数上限（实例缓冲约 180 MB）。正常界面帧在 10⁴ 量级。</summary>
    public const int MaxInstancesPerFrame = 1 << 20;

    /// <summary>一个读目标的组最多容纳的实例数（组内两两不重叠的检查是 O(n²)）。</summary>
    const int MaxDstGroup = 64;

    /// <summary>向前回看合批扫描的连续 <see cref="DrawFrameOp"/> 窗口深度。</summary>
    const int LookbackWindow = 16;

    readonly MaskAtlas _atlas;
    readonly GradientLuts _luts;
    readonly GlyphCache _glyphCache;
    readonly PathMaskCache _pathCache;
    readonly Action<string>? _degraded;
    readonly Action<string>? _degradedSink;
    readonly HashSet<string> _reportedThisFrame = new();

    readonly Rasterizer _rasterizer = new();
    readonly PolyList _poly = new();
    readonly PolyList _scratch = new();
    readonly PolylinePool _polylinePool = new();

    // 不可变小路径（例如 Lucide SVG 图标描边）按 (VectorPath 引用, 量化缩放桶) 缓存展平后的折线顶点，
    // 避免整帧回放每帧重复执行贝塞尔细分；有界上限 256 条（约数十 KB），TrimMemory(aggressive) 时清空。
    const int MaxCachedCapsulePolylines = 256;
    const int MaxCacheablePathVerbs = 256;
    const int MaxCacheableFlattenedPoints = 512;

    // 多段抗锯齿/非直画的不可变小路径（如列表/工具栏中的 SVG 图标）或小曲线优先回退到 MaskAtlas 路径掩码缓存，
    // 避免为每个小图标单独创建离屏 R8Unorm 图层、打断主目标渲染通道并破坏合批（#312）。
    const int MaxAtlasCapsuleMaskDim = 256;

    readonly struct CapsulePolylineKey : IEquatable<CapsulePolylineKey>
    {
        public readonly VectorPath Path;
        public readonly int ScaleBucket;

        public CapsulePolylineKey(VectorPath path, int scaleBucket)
        {
            Path = path;
            ScaleBucket = scaleBucket;
        }

        public bool Equals(CapsulePolylineKey other) => ReferenceEquals(Path, other.Path) && ScaleBucket == other.ScaleBucket;
        public override bool Equals(object? obj) => obj is CapsulePolylineKey other && Equals(other);
        public override int GetHashCode() => HashCodeCompat.Combine(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Path), ScaleBucket);
    }

    readonly struct PolylineRun
    {
        public readonly int Start;
        public readonly int Count;
        public readonly bool Closed;

        public PolylineRun(int start, int count, bool closed)
        {
            Start = start;
            Count = count;
            Closed = closed;
        }
    }

    sealed class CachedPolylines
    {
        public readonly Vector2[] Points;
        public readonly PolylineRun[] Runs;
        public readonly int TotalSegments;
        public long LastUsed;

        public CachedPolylines(Vector2[] points, PolylineRun[] runs, int totalSegments, long lastUsed)
        {
            Points = points;
            Runs = runs;
            TotalSegments = totalSegments;
            LastUsed = lastUsed;
        }
    }

    readonly Dictionary<CapsulePolylineKey, CachedPolylines> _capsulePolylineCache = new();
    readonly ByteMaskSink _byteSink = new();
    readonly List<PendingPathJob> _pendingPaths = new();
    static readonly ConcurrentBag<PathRasterWorker> s_pathWorkers = new();

    readonly struct PendingPathJob
    {
        public float EdgeExponent { get; }

        public PendingPathJob(VectorPath path, Stroke? stroke, in Matrix3x2 ctm, PixelRect area, bool aa, AtlasSlot slot, float edgeExponent)
        {
            EdgeExponent = edgeExponent;
            Path = path;
            Stroke = stroke;
            Ctm = ctm;
            Area = area;
            AntiAlias = aa;
            Slot = slot;
        }
        public readonly VectorPath Path;
        public readonly Stroke? Stroke;
        public readonly Matrix3x2 Ctm;
        public readonly PixelRect Area;
        public readonly bool AntiAlias;
        public readonly AtlasSlot Slot;
    }

    sealed class PathRasterWorker
    {
        public readonly Rasterizer Rasterizer = new();
        public readonly PolyList Poly = new();
        public readonly PolylinePool Polylines = new();
        public readonly ByteMaskSink Sink = new();
    }
    readonly GlyphRasterizer _glyphRasterizer;
    readonly ShadowRasterizer _shadows;
    // 4 槽 MRU 缓存：卡片/表格/电平表等交替出现 2–4 种字号/字重的界面直接 O(1) 命中，跳过每串字典查询与可变轴哈希
    struct GlyphBucketMru
    {
        public AwAUI.Graphics.Text.FontFace? Face;
        public AwAUI.Graphics.Text.FontVariation Variation;
        public int SizeBucket;
        public GlyphStyle Style;
        public int BoldBucket;
        public GlyphCache.FaceFastBucket? Bucket;
    }
    AwAUI.Graphics.Text.FontFace? _lastColorFace;
    ColorGlyphTables? _lastColorTables;
    readonly GlyphBucketMru[] _glyphBucketMru = new GlyphBucketMru[4];
    long _glyphBucketMruGeneration = -1;
    int _glyphBucketMruNext;
    readonly Stack<State> _stack = new();
    readonly Stack<LayerFrame> _layers = new();
    readonly Stack<LayerFrame> _freeLayerFrames = new();
    readonly List<ClipInfo> _clipPool = new();
    int _clipPoolUsed;
    readonly List<PixelRect> _dstRects = new();
    readonly List<FilterImage> _filterImages = new();
    readonly List<FilterPass> _filterPasses = new();
    readonly List<FrameTarget?> _filterTargets = new();
    /// <summary>裁剪蒙版浮点临时缓冲池（单块 ≤ 4 MiB、总驻留 ≤ 4 MiB），既避免嵌套裁剪每帧向 LOH 反复分配，又防止大弹窗动画把数十上百 MB 永久锁死在静态池中。</summary>
    const int MaxPooledClipMaskFloats = 1 << 20;
    const long MaxPooledClipMaskBytes = 4L << 20;
    const long ClipMaskPoolIdleEvictFrames = 60;
    static readonly BoundedBufferPool<float> s_clipMaskPool = new(
        maxArrayLength: MaxPooledClipMaskFloats,
        maxTotalBytes: MaxPooledClipMaskBytes,
        maxArraysPerBucket: 2);
    long _lastClipMaskRentFrame = -1;

    const int MaxCachedNestedClips = 16;
    const int NestedClipEvictFrames = 8;
    const int MaxCachedBackdropClips = 16;
    const int BackdropClipEvictFrames = 8;

    readonly List<ShadowSlotEntry> _shadowSlots = new();
    const int MaxTransformedShadows = 24;
    const int TransformedShadowEvictFrames = 8;
    readonly List<TransformedShadow> _transformedShadows = new();
    readonly record struct TransformedShadow(ShadowRasterizer.CacheKey Key, PixelRect LocalBounds, AtlasSlot Slot, long Frame)
    {
        public override string ToString() => nameof(TransformedShadow);
    }
    readonly List<NestedRoundClipEntry> _nestedRoundClips = new();
    readonly List<NestedMaskRoundClipEntry> _nestedMaskRoundClips = new();
    readonly List<BackdropClipEntry> _backdropClips = new();
    float[]? _outerClipScratch;
    bool _outerClipScratchPooled;

    readonly record struct NestedRoundClipKey(
        PixelRect Rect,
        Vector4 OuterRect,
        Vector4 OuterRadiiX,
        Vector4 OuterRadiiY,
        float OuterAaFlag,
        RoundRect InnerShape,
        Matrix3x2 InnerCtm,
        bool InnerAa)
    {
        public override string ToString() => nameof(NestedRoundClipKey);
    }

    struct NestedRoundClipEntry
    {
        public NestedRoundClipKey Key;
        public AtlasSlot Slot;
        public long LastUsed;
    }

    readonly record struct NestedMaskRoundClipKey(
        PixelRect Rect,
        AtlasPage OuterPage,
        int OuterGeneration,
        int OuterSlotX,
        int OuterSlotY,
        PixelRect OuterMaskRect,
        RoundRect InnerShape,
        Matrix3x2 InnerCtm,
        bool InnerAa)
    {
        public override string ToString() => nameof(NestedMaskRoundClipKey);
    }

    struct NestedMaskRoundClipEntry
    {
        public NestedMaskRoundClipKey Key;
        public AtlasSlot Slot;
        public long LastUsed;
    }

    readonly record struct BackdropClipKey(RoundRect Shape, Matrix3x2 Transform, PixelRect OuterBounds, bool AntiAlias)
    {
        public override string ToString() => nameof(BackdropClipKey);
    }
    readonly record struct BackdropClipEntry(BackdropClipKey Key, PixelRect MaskRect, AtlasSlot Slot, long LastUsed)
    {
        public override string ToString() => nameof(BackdropClipEntry);
    }

    struct ShadowSlotEntry
    {
        public float[] Mask;
        public AtlasSlot Slot;
        public long LastUsed;
    }

    Filter? _cachedBackdropFilter;
    RoundRect _cachedBackdropShape;
    Matrix3x2 _cachedBackdropCtm;
    float _cachedBackdropSx, _cachedBackdropSy;
    PixelRect _cachedBackdropInput;
    FrameTarget? _cachedBackdropTarget;
    FusedLayerTail _cachedBackdropTail;
    PixelRect _dirtySinceBackdrop;

    FrameGraph _graph = null!;
    FrameTarget _target = null!;
    /// <summary>整个目标（阴影 CPU 回退的光栅窗口，与软件后端的 RasterContext._window 相同）。</summary>
    PixelRect _window;
    State _state;
    long _frame;
    int _depth;
    int _layerDepth;
    long _commandBudget;
    long _workBudget;
    long _instancePixels;
    bool _budgetReported;
    bool _targetStartedOpaque;
    PixelRect _nonOpaqueBounds;
    LcdPixelGeometry _lcdGeometry;
    DrawFrameOp? _dstOp;

    readonly bool _supportsFramebufferFetch;
    readonly bool _supportsFusedFilterLayer;
    readonly bool _supportsSpecializedPipelines;
    readonly bool _supportsSolidQuads;
    readonly bool _supportsPerspectiveQuad;
    readonly bool _supportsTriangleMesh;
    readonly bool _supportsCapsuleQuad;
    readonly bool _supportsSegmentCapQuad;
    readonly bool _supportsCircleRuns;
    readonly bool _supportsCapsuleRuns;
    readonly bool _supportsMaxBlend;
    readonly bool _supportsDualSourceBlend;
    readonly int _maxTextureSize;

    public Func<MaskAtlas>? GetLcdAtlas { get; init; }

    /// <summary>字形掩码是否可用系统的原生光栅器生成（见 <see cref="RenderCacheOptions.UseNativeGlyphRasterization"/>）。</summary>
    internal bool UseNativeGlyphRasterization
    {
        get => _glyphRasterizer.UseNativeGlyphRasterization;
        set
        {
            if (_glyphRasterizer.UseNativeGlyphRasterization == value) return;
            _glyphRasterizer.UseNativeGlyphRasterization = value;
            // Different rasterizers can produce different mask offsets and dimensions.
            _horizontalRuns = null;
            _textRows = null;
        }
    }

    public FrameRecorder(MaskAtlas atlas, GradientLuts luts, GlyphCache glyphCache, PathMaskCache pathCache, Action<string>? degraded, GpuCapabilities? capabilities = null)
    {
        _atlas = atlas;
        _luts = luts;
        _glyphCache = glyphCache;
        _pathCache = pathCache;
        _degradedSink = degraded;
        // 同一帧内相同的降级信息只上报一次（与软件后端相同）
        _degraded = degraded is null ? null : ReportOnce;
        _glyphRasterizer = new GlyphRasterizer(_rasterizer);
        // GPU 后端九宫格阴影上传后驻留于 MaskAtlas，CPU 浮点缓存收紧到 4 MB（1 << 20 floats）避免长期滞留 LOH
        _shadows = new ShadowRasterizer(_rasterizer, new ShadowRasterizer.MaskCache(1 << 20));
        _supportsFramebufferFetch = capabilities?.SupportsFramebufferFetch ?? false;
        _supportsFusedFilterLayer = capabilities?.SupportsFusedFilterLayer ?? false;
        _supportsSpecializedPipelines = capabilities?.SupportsSpecializedPipelines ?? false;
        _supportsSolidQuads = capabilities?.SupportsSolidQuads ?? false;
        _supportsPerspectiveQuad = capabilities?.SupportsPerspectiveQuad ?? false;
        _supportsTriangleMesh = capabilities?.SupportsTriangleMesh ?? false;
        _supportsCapsuleQuad = capabilities?.SupportsCapsuleQuad ?? false;
        _supportsSegmentCapQuad = capabilities?.SupportsSegmentCapQuad ?? false;
        _supportsCircleRuns = capabilities?.SupportsCircleRuns ?? false;
        _supportsCapsuleRuns = capabilities?.SupportsCapsuleRuns ?? false;
        _supportsMaxBlend = capabilities?.SupportsMaxBlend ?? false;
        _supportsDualSourceBlend = capabilities?.SupportsDualSourceBlend ?? false;
        _maxTextureSize = capabilities?.MaxTextureSize > 0 ? capabilities.MaxTextureSize : 8192;
    }

    /// <summary>本帧新光栅化的路径掩码数（诊断）。</summary>
    public int PathMasksRasterized { get; private set; }

    /// <summary>本帧新光栅化的字形数（诊断）。</summary>
    public int GlyphsRasterized { get; private set; }

    readonly struct State
    {
        public State(Matrix3x2 ctm, ClipInfo clip, float opacity = 1f) { Ctm = ctm; Clip = clip; Opacity = opacity; }
        public Matrix3x2 Ctm { get; }
        public ClipInfo Clip { get; }
        public float Opacity { get; }
        public State With(Matrix3x2 ctm) => new(ctm, Clip, Opacity);
        public State With(ClipInfo clip) => new(Ctm, clip, Opacity);
        public State WithOpacity(float opacity) => new(Ctm, Clip, opacity);
    }

    /// <summary>
    /// 裁剪：像素矩形 + 可选的浮点蒙版（与软件后端的 ClipState 相同），或一个解析的圆角矩形（design/03：「圆角矩形裁剪在着色器内用 SDF 相乘」）。
    /// 解析裁剪只用于正缩放 + 平移下、外层没有蒙版或解析形状的情形；再嵌套一层非矩形裁剪时把它光栅化为蒙版（<see cref="FrameRecorder.Materialize"/>）。
    /// 蒙版在第一次被绘制用到时上传进图集。
    /// </summary>
    sealed class ClipInfo
    {
        public static readonly ClipInfo Empty = new(default);

        public ClipInfo(PixelRect bounds, float[]? mask = null, PixelRect maskRect = default)
        {
            Bounds = bounds;
            Mask = mask;
            MaskRect = maskRect;
        }

        public PixelRect Bounds { get; private set; }
        public float[]? Mask { get; private set; }
        public bool MaskOwned { get; set; }
        public ClipInfo? MaskSource { get; set; }
        public PixelRect MaskRect { get; private set; }
        public AtlasSlot Slot;
        public long SlotFrame = -1;

        /// <summary>解析裁剪形状在 <see cref="FrameGraph.ClipShapes"/> 中的下标；−1 表示没有。</summary>
        public int ShapeIndex = -1;
        /// <summary>解析形状覆盖率恒为 1 的保守内接矩形（含 1px 抗锯齿余量），实例完全落入其中时可跳过片元裁剪计算。</summary>
        public bool HasSafeCore;
        public float SafeL, SafeT, SafeR, SafeB;
        /// <summary>解析形状几何（仅在需要嵌套非矩形裁剪、调用 <see cref="FrameRecorder.Materialize"/> 时才惰性构造成路径，避免热路径分配）。</summary>
        public RoundRect ShapeRoundRect;
        public Matrix3x2 ShapeCtm;
        public bool ShapeAntiAlias;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public bool IsInsideSafeCore(PixelRect bounds) =>
            HasSafeCore && bounds.X >= SafeL && bounds.Y >= SafeT && bounds.Right <= SafeR && bounds.Bottom <= SafeB;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public bool IsInsideSafeCore(Vector4 bounds) =>
            HasSafeCore && bounds.X >= SafeL && bounds.Y >= SafeT && bounds.Z <= SafeR && bounds.W <= SafeB;

        public void SetSafeCore(in GpuClipShape shape)
        {
            float rxL = MathF.Max(shape.RadiiX.X, shape.RadiiX.W);
            float rxR = MathF.Max(shape.RadiiX.Y, shape.RadiiX.Z);
            float ryT = MathF.Max(shape.RadiiY.X, shape.RadiiY.Y);
            float ryB = MathF.Max(shape.RadiiY.Z, shape.RadiiY.W);
            float l = shape.Rect.X + rxL + 1f;
            float t = shape.Rect.Y + ryT + 1f;
            float r = shape.Rect.Z - rxR - 1f;
            float b = shape.Rect.W - ryB - 1f;
            if (l < r && t < b)
            {
                HasSafeCore = true;
                SafeL = l; SafeT = t; SafeR = r; SafeB = b;
            }
            else
            {
                HasSafeCore = false;
            }
        }

        public bool IsEmpty => Bounds.IsEmpty;
        public bool HasMask => Mask is not null || (SlotFrame >= 0 && Slot.IsValid) || (MaskSource is { } src && src.HasMask);

        public void Reset(PixelRect bounds, float[]? mask = null, PixelRect maskRect = default, bool maskOwned = false)
        {
            ReturnMask();
            Bounds = bounds;
            Mask = mask;
            MaskOwned = maskOwned;
            MaskSource = null;
            MaskRect = maskRect;
            Slot = default;
            SlotFrame = -1;
            ShapeIndex = -1;
            HasSafeCore = false;
            ShapeRoundRect = default;
            ShapeCtm = default;
            ShapeAntiAlias = false;
        }

        public void ClearReferences()
        {
            ReturnMask();
            MaskSource = null;
            Slot = default;
            SlotFrame = -1;
        }

        public void ReturnMask()
        {
            if (MaskOwned && Mask is not null)
            {
                s_clipMaskPool.Return(Mask);
            }
            Mask = null;
            MaskOwned = false;
        }
    }

    ClipInfo RentClip(PixelRect bounds, float[]? mask = null, PixelRect maskRect = default, bool maskOwned = false)
    {
        if (bounds.IsEmpty)
        {
            if (maskOwned && mask is not null) s_clipMaskPool.Return(mask);
            return ClipInfo.Empty;
        }
        ClipInfo c;
        if (_clipPoolUsed < _clipPool.Count)
        {
            c = _clipPool[_clipPoolUsed++];
            c.Reset(bounds, mask, maskRect, maskOwned);
        }
        else
        {
            c = new ClipInfo(bounds, mask, maskRect) { MaskOwned = maskOwned };
            _clipPool.Add(c);
            _clipPoolUsed++;
        }
        return c;
    }

    float[] RentClipMaskBuffer(int needed, out bool pooled)
    {
        _lastClipMaskRentFrame = _frame;
        if (needed <= MaxPooledClipMaskFloats)
        {
            var buf = s_clipMaskPool.Rent(needed);
            Array.Clear(buf, 0, needed);
            pooled = true;
            return buf;
        }
        pooled = false;
        return new float[needed];
    }

    float[] RentOuterScratch(int needed)
    {
        if (_outerClipScratch is not null && _outerClipScratch.Length >= needed)
        {
            Array.Clear(_outerClipScratch, 0, needed);
            return _outerClipScratch;
        }
        ReleaseOuterScratch();
        _outerClipScratch = RentClipMaskBuffer(needed, out _outerClipScratchPooled);
        return _outerClipScratch;
    }

    void ReleaseOuterScratch()
    {
        if (_outerClipScratch is not null)
        {
            if (_outerClipScratchPooled) s_clipMaskPool.Return(_outerClipScratch);
            _outerClipScratch = null;
            _outerClipScratchPooled = false;
        }
    }

    ClipInfo ClipWithBounds(ClipInfo clip, PixelRect bounds)
    {
        var inter = clip.Bounds.Intersect(bounds);
        if (inter.IsEmpty) return ClipInfo.Empty;
        if (inter.Equals(clip.Bounds)) return clip;
        var src = clip.MaskSource ?? (clip.Mask is not null ? clip : null);
        var next = RentClip(inter, mask: null, clip.MaskRect);
        next.MaskSource = src;
        next.Slot = clip.Slot;
        next.SlotFrame = clip.SlotFrame;
        next.ShapeIndex = clip.ShapeIndex;
        next.HasSafeCore = clip.HasSafeCore;
        next.SafeL = clip.SafeL; next.SafeT = clip.SafeT; next.SafeR = clip.SafeR; next.SafeB = clip.SafeB;
        next.ShapeRoundRect = clip.ShapeRoundRect;
        next.ShapeCtm = clip.ShapeCtm;
        next.ShapeAntiAlias = clip.ShapeAntiAlias;
        return next;
    }

    sealed class LayerFrame
    {
        public FrameTarget Parent = null!;
        public FrameTarget? Layer;
        public float Opacity;
        public BlendMode BlendMode;
        public bool Offscreen;

        /// <summary>滤镜图层：滤镜、录制时的变换与滤镜的范围上限（与软件后端相同，见 <see cref="FilterPlan"/>）。</summary>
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
        public PerspectiveQuadRasterizer.ClipVertex[]? PerspectiveClippedVerts;
        public int PerspectiveVertCount;
        public PixelRect PerspectiveScreenBounds;

        public void Reset()
        {
            Parent = null!;
            Layer = null;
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
            PerspectiveVertCount = 0;
            PerspectiveScreenBounds = default;
        }
    }

    LayerFrame RentLayerFrame(FrameTarget parent, float opacity, BlendMode blendMode)
    {
        var f = _freeLayerFrames.Count > 0 ? _freeLayerFrames.Pop() : new LayerFrame();
        f.Parent = parent;
        f.Opacity = opacity;
        f.BlendMode = blendMode;
        return f;
    }

    void ReturnLayerFrame(LayerFrame f)
    {
        f.Reset();
        _freeLayerFrames.Push(f);
    }

    /// <summary>
    /// 录制一帧。<paramref name="area"/> 是要绘制的设备像素区域（整个目标或受损区域），<paramref name="clear"/> 非空时
    /// 先在区域内用 Replace 写入清屏色（局部重画；整帧时由渲染通道的清屏完成）。<paramref name="background"/> 是渲染通道清屏的颜色，
    /// 只用于判断背景滤镜的输入是否变化。
    /// </summary>
    public void Record(DisplayList list, FrameGraph graph, PixelRect target, PixelRect area, double scale, long frame, Color? clear, bool targetOpaque = false, VisualSlotTable? visualSlots = null, LcdPixelGeometry lcdGeometry = LcdPixelGeometry.Unknown, Color background = default, long retainSince = long.MaxValue)
    {
        ReadOnlySpan<PixelRect> areas = stackalloc PixelRect[] { area };
        Record(list, graph, target, areas, scale, frame, clear, targetOpaque, visualSlots, lcdGeometry, background, retainSince);
    }

    /// <summary>
    /// 录制一帧中若干互不相交的区域：它们共用同一份实例数据与同一个渲染通道，多块小损伤不必各自提交一次。
    /// <paramref name="retainSince"/> 是上一次整帧的帧号：从那一帧起用过的缓存仍对应画面上的内容（局部帧没有重放它们），不按帧数淘汰。
    /// </summary>
    public void Record(DisplayList list, FrameGraph graph, PixelRect target, ReadOnlySpan<PixelRect> areas, double scale, long frame, Color? clear, bool targetOpaque = false, VisualSlotTable? visualSlots = null, LcdPixelGeometry lcdGeometry = LcdPixelGeometry.Unknown, Color background = default, long retainSince = long.MaxValue)
    {
        _visualSlots = visualSlots;
        _visualSlotStack.Clear();
        _graph = graph;
        _frame = frame;
        _window = target;
        graph.Reset(target);
        _target = graph.Main;
        // 局部重画先用不透明的清屏色铺满各区域，区域内与整帧重画的起点相同
        _targetStartedOpaque = targetOpaque || clear is { A: >= 1f };
        _nonOpaqueBounds = default;
        _lcdGeometry = _supportsDualSourceBlend && _targetStartedOpaque ? lcdGeometry : LcdPixelGeometry.Unknown;
        BeginRetained(background);
        _workBudget = RasterContext.WorkBudgetOverride ?? MaxWorkPerFrame;
        _rasterizer.Work = 0;
        _instancePixels = 0;
        _budgetReported = false;
        _reportedThisFrame.Clear();
        PathMasksRasterized = 0;
        _curveIndex = 0;
        GlyphsRasterized = 0;
        ReplayedTextRows = 0;
        for (int i = _nestedRoundClips.Count - 1; i >= 0; i--)
        {
            var e = _nestedRoundClips[i];
            if (!e.Slot.IsValid || IsStale(e.LastUsed, NestedClipEvictFrames))
                _nestedRoundClips.RemoveAt(i);
        }
        for (int i = _nestedMaskRoundClips.Count - 1; i >= 0; i--)
        {
            var e = _nestedMaskRoundClips[i];
            if (!e.Slot.IsValid || e.Key.OuterPage.Generation != e.Key.OuterGeneration || IsStale(e.LastUsed, NestedClipEvictFrames))
                _nestedMaskRoundClips.RemoveAt(i);
        }
        for (int i = _backdropClips.Count - 1; i >= 0; i--)
        {
            var entry = _backdropClips[i];
            if (IsStale(entry.LastUsed, BackdropClipEvictFrames) || (entry.Slot.Page is not null && !entry.Slot.IsValid))
                _backdropClips.RemoveAt(i);
        }
        for (int i = 0; i < _clipPoolUsed; i++) _clipPool[i].ClearReferences();
        _clipPoolUsed = 0;
        _pendingPaths.Clear();
        bool templateEligible = CanUseTemplateForCall(list, target, areas, clear, visualSlots);
        bool replayedTemplate = false;
        if (templateEligible && MatchesBakedTemplate(list, target, areas[0], clear, scale))
        {
            if (TryReplayTemplate(visualSlots!))
            {
                replayedTemplate = true;
            }
            else
            {
                _tplValid = false;
                graph.Reset(target);
                _instancePixels = 0;
                _nonOpaqueBounds = default;
            }
        }
        if (!replayedTemplate)
        {
            bool bake = templateEligible && ReferenceEquals(list, _lastFullList);
            if (bake) BeginTemplateBake();
            try
            {
                if (clear is { } c) FillAreas(areas, c);
                foreach (var area in areas)
                    if (!area.IsEmpty) RecordArea(list, area, scale);
                FlushPendingPaths();
            }
            finally
            {
                if (bake)
                {
                    if (!_budgetReported) FinishTemplateBake(list, target, areas[0], clear, scale);
                    else _bakingTemplate = false;
                }
                _pendingPaths.Clear();
            }
            _lastFullList = templateEligible ? list : null;
        }
        _visualSlots = null;
        _graph.FinalizeOrder();
        for (int i = 0; i < _clipPoolUsed; i++) _clipPool[i].ClearReferences();
        _clipPoolUsed = 0;
        ReleaseOuterScratch();
        if (_lastClipMaskRentFrame >= 0 && _frame - _lastClipMaskRentFrame > ClipMaskPoolIdleEvictFrames && s_clipMaskPool.PooledBytes > 0)
        {
            s_clipMaskPool.Clear();
            _lastClipMaskRentFrame = -1;
        }
        _lastColorFace = null;
        _lastColorTables = null;
        Array.Clear(_glyphBucketMru, 0, _glyphBucketMru.Length);
        _glyphBucketMruGeneration = -1;
        _glyphBucketMruNext = 0;
        _graph = null!;
        _target = null!;

        bool IsStale(long lastUsed, int maxIdleFrames) => lastUsed < retainSince && frame - lastUsed > maxIdleFrames;
    }

    /// <summary>局部重画的清屏：各区域互不相交，先一次画完，后面区域的绘制仍能与前面的合批。</summary>
    void FillAreas(ReadOnlySpan<PixelRect> areas, Color clear)
    {
        int first = -1, count = 0;
        var bounds = default(PixelRect);
        foreach (var area in areas)
        {
            if (area.IsEmpty) continue;
            int index = _graph.Add(new GpuQuadInstance
            {
                Bounds = Box(area),
                Shape = Box(area),
                Color = GradientLuts.Premultiply(clear),
                Kinds = new QuadKinds { Shape = QuadShape.Rect },
            });
            if (count++ == 0) (first, bounds) = (index, area);
            else bounds = bounds.Union(area);
        }
        if (count == 0) return;
        var op = _graph.RentDrawOp(first, 1, default, default, null, GpuBlendState.Replace, bounds: bounds);
        if (count > 1) _graph.AppendContiguousRunToDrawOp(op, first + 1, count - 1, bounds);
        _target.Ops.Add(op);
    }

    /// <summary>重放整个 DisplayList，只画 <paramref name="area"/> 内的部分。每个区域的起始状态都与单独录制它时相同。</summary>
    void RecordArea(DisplayList list, PixelRect area, double scale)
    {
        _recordArea = area;
        _cachedBackdropFilter = null;
        _cachedBackdropTarget = null;
        _cachedBackdropTail = default;
        _dirtySinceBackdrop = default;
        _stack.Clear();
        _layers.Clear();
        _depth = 0;
        _layerDepth = 0;
        _commandBudget = MaxCommandsPerFrame;
        _dstOp = null;
        _state = new State(Matrix3x2.CreateScale((float)scale), RentClip(area));
        Replay(list);
        while (_visualSlotStack.Count > 0) PopVisualSlot();
        while (_layers.Count > 0) PopLayer();
    }

    static Vector4 Box(PixelRect r) => new(r.X, r.Y, r.Right, r.Bottom);
    static Vector4 Box(Rect r) => new(r.Left, r.Top, r.Right, r.Bottom);

    void Degrade(string message) => _degraded?.Invoke(message);

    void ReportOnce(string message)
    {
        if (_reportedThisFrame.Count < 1024 && _reportedThisFrame.Add(message)) _degradedSink!(message);
    }

    /// <summary>当前帧（或最近一帧）在 CPU 上光栅化的工作量（诊断与测试）。</summary>
    internal long FrameWork => _rasterizer.Work;

    /// <summary>当前帧（或最近一帧）实例覆盖的像素总数（诊断与测试）。</summary>
    internal long InstancePixels => _instancePixels;

    bool OverBudget(out string reason)
    {
        reason = _rasterizer.Work > _workBudget ? $"Frame exceeded the work limit of {_workBudget} rasterized pixel operations"
            : _instancePixels > (RasterContext.WorkBudgetOverride is { } o ? o << 4 : MaxInstancePixelsPerFrame) ? "Frame exceeded the work limit for GPU fill"
            : _graph.TotalInstanceCount >= MaxInstancesPerFrame ? $"Frame exceeded the work limit of {MaxInstancesPerFrame} instances"
            : "";
        return reason.Length > 0;
    }

    bool ConsumeDrawBudget(long maxInstancePixels)
    {
        if (--_commandBudget < 0)
        {
            if (!_budgetReported) Degrade($"More than {MaxCommandsPerFrame} draw commands in one frame (including nested display lists); the rest were skipped.");
            _budgetReported = true;
            return false;
        }
        if ((_rasterizer.Work > _workBudget
                || _instancePixels > maxInstancePixels
                || _graph.TotalInstanceCount >= MaxInstancesPerFrame)
            && OverBudget(out var reason))
        {
            if (!_budgetReported) Degrade(reason + "; the rest of the frame was skipped.");
            _budgetReported = true;
            _commandBudget = 0;
            return false;
        }
        return true;
    }

    void Replay(DisplayList list)
    {
        var reader = list.GetReader();
        LayerIsolation.Summary? isolation = null;
        int layerIndex = 0;
        long maxInstancePixels = RasterContext.WorkBudgetOverride is { } ov ? ov << 4 : MaxInstancePixelsPerFrame;
        replay: while (reader.MoveNext())
        {
            if (!ConsumeDrawBudget(maxInstancePixels)) return;
            bool aa = (reader.Flags & DrawFlags.AntiAlias) != 0;
            switch (reader.Op)
            {
                case DrawOp.Save:
                    _stack.Push(_state);
                    break;
                case DrawOp.Restore:
                    if (_stack.Count > 0) _state = _stack.Pop();
                    break;
                case DrawOp.Translate:
                {
                    var c = reader.Read<TranslateCmd>();
                    // 与软件光栅器相同的平移累加（MatrixExtensions.PreTranslate）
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
                    else if (!TryClipShape(c.Shape, aa) && !TryClipNestedRoundRect(c.Shape, aa))
                        ClipPath(VectorPath.FromRoundRect(c.Shape), aa);
                    break;
                }
                case DrawOp.ClipPath:
                    ClipPath(reader.GetResource<VectorPath>(reader.Read<ClipPathCmd>().PathRef), aa);
                    break;
                case DrawOp.FillRect:
                {
                    var c = reader.Read<FillRectCmd>();
                    if (!_bakeInVisualSlot && c.Paint.BrushRef < 0 && c.Paint.BlendMode == BlendMode.SrcOver
                        && _state.Ctm.M12 == 0f && _state.Ctm.M21 == 0f && _state.Ctm.M11 > 0f && _state.Ctm.M22 > 0f
                        && !_state.Clip.IsEmpty && !_state.Clip.HasMask && _cachedBackdropTarget is null)
                    {
                        FillSolidRectRun(ref reader, c, aa);
                        break;
                    }
                    int instBefore = _bakeInVisualSlot ? _graph.InstanceCount : 0;
                    var brush = reader.GetBrush(c.Paint);
                    FillRect(c.Rect, c.Paint, brush, aa);
                    if (_bakeInVisualSlot)
                        BakeNoteVisualPrimitive(new RoundRect(c.Rect, 0f), isRoundRect: false, in c.Paint, brush, aa, instBefore, _graph.InstanceCount);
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
                    for (int i = 0; i < circles.Length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget(maxInstancePixels)) break replay;
                        ref readonly var item = ref circles[i];
                        paint.Color = item.Color;
                        FillEllipse(item.Bounds, paint, null, aa);
                    }
                    break;
                }
                case DrawOp.FillCircleUnion:
                {
                    var c = reader.Read<FillBatchCmd>();
                    var path = (_circleUnion ??= new()).GetPath(reader.GetPoints(), c.Radius);
                    FillPath(path, c.Paint, reader.GetBrush(c.Paint), aa);
                    break;
                }
                case DrawOp.FillRoundRects:
                {
                    var c = reader.Read<FillBatchCmd>();
                    var rects = reader.GetRects();
                    var brush = reader.GetBrush(c.Paint);
                    for (int i = 0; i < rects.Length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget(maxInstancePixels)) break replay;
                        FillRoundRect(new RoundRect(rects[i], c.Radius), c.Paint, brush, aa);
                    }
                    break;
                }
                case DrawOp.FillRects:
                {
                    var c = reader.Read<FillBatchCmd>();
                    var rects = reader.GetRects();
                    if (c.Paint.IsSolid && c.Paint.BlendMode == BlendMode.SrcOver && IsPositiveScaleTranslate(_state.Ctm)
                        && !_state.Clip.IsEmpty && !_state.Clip.HasMask && _cachedBackdropTarget is null)
                    {
                        var first = new FillRectCmd { Rect = rects[0], Paint = c.Paint };
                        if (!FillSolidRectRun(ref reader, first, aa, rects)) break replay;
                        break;
                    }
                    var brush = reader.GetBrush(c.Paint);
                    for (int i = 0; i < rects.Length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget(maxInstancePixels)) break replay;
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
                    if (c.Paint.IsSolid && c.Paint.BlendMode == BlendMode.SrcOver && IsPositiveScaleTranslate(_state.Ctm)
                        && !_state.Clip.HasMask && _cachedBackdropTarget is null)
                    {
                        if (!FillSolidCircleRun(centers, r, c.Paint, aa, maxInstancePixels)) break replay;
                        break;
                    }
                    for (int i = 0; i < centers.Length; i++)
                    {
                        if (i != 0 && !ConsumeDrawBudget(maxInstancePixels)) break replay;
                        var p = centers[i];
                        FillEllipse(new Rect(p.X - r, p.Y - r, 2 * r, 2 * r), c.Paint, brush, aa);
                    }
                    break;
                }
                case DrawOp.DrawCurve:
                {
                    var c = reader.Read<DrawCurveCmd>();
                    var points = reader.GetPoints();
                    if ((c.Parts & CurveFlags.Fill) != 0)
                    {
                        EmitCurveMask(points, c, c.Fill, reader.GetBrush(c.Fill), null, (c.Parts & CurveFlags.FillAntiAlias) != 0);
                        if ((c.Parts & CurveFlags.Stroke) == 0) break;
                        if (!ConsumeDrawBudget(maxInstancePixels)) break replay;
                    }
                    var stroke = reader.GetResource<Stroke>(c.StrokeRef);
                    var brush = reader.GetBrush(c.Line);
                    bool lineAa = (c.Parts & CurveFlags.StrokeAntiAlias) != 0;
                    if (!TryEmitCapsuleStroke(null, c.Line, brush, stroke, lineAa, points, c.Bounds))
                        EmitCurveMask(points, c, c.Line, brush, stroke, lineAa);
                    break;
                }
                case DrawOp.DrawPolyline:
                {
                    var c = reader.Read<DrawPolylineCmd>();
                    var stroke = reader.GetResource<Stroke>(c.StrokeRef);
                    var builder = _polylineScratch ??= new PathBuilder();
                    builder.Clear().AddPolyline(reader.GetPoints());
                    builder.FillRule = FillRule.NonZero;
                    StrokePath(builder.ToPathShared(), c.Paint, reader.GetBrush(c.Paint), stroke, aa);
                    break;
                }
                case DrawOp.FillRoundRect:
                {
                    var c = reader.Read<FillRoundRectCmd>();
                    int instBefore = _bakeInVisualSlot ? _graph.InstanceCount : 0;
                    var brush = reader.GetBrush(c.Paint);
                    FillRoundRect(c.Shape, c.Paint, brush, aa);
                    if (_bakeInVisualSlot)
                        BakeNoteVisualPrimitive(in c.Shape, isRoundRect: true, in c.Paint, brush, aa, instBefore, _graph.InstanceCount);
                    break;
                }
                case DrawOp.StrokeRect:
                {
                    var c = reader.Read<StrokeRectCmd>();
                    StrokeRect(c.Rect, c.Paint, reader.GetBrush(c.Paint), reader.GetResource<Stroke>(c.StrokeRef), aa);
                    break;
                }
                case DrawOp.StrokeRoundRect:
                {
                    var c = reader.Read<StrokeRoundRectCmd>();
                    StrokeRoundRect(c.Shape, c.Paint, reader.GetBrush(c.Paint), reader.GetResource<Stroke>(c.StrokeRef), aa);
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
                        if (i != 0 && !ConsumeDrawBudget(maxInstancePixels)) break replay;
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
                    if (_bakingTemplate) BakeBeforeLiveTextSlot(in c, aa);
                    if (_visualSlots is { } slots && slots.TryGetTextSlot(c.SlotId, c.Generation, out var lt) && lt.Face is { } face)
                        DrawGlyphRunInline(face, lt.Size, lt.RunFlags, lt.Glyphs.AsSpan(0, lt.Count), lt.Xs.AsSpan(0, lt.Count), lt.Origin, in lt.Paint, null, aa, lt.Variation);
                    if (_bakingTemplate) BakeAfterLiveTextSlot();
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
                    // 与软件后端相同：不透明度为 1 的 SrcOver 组只在组内有读目标的绘制时才需要离屏（见 LayerIsolation）；滤镜图层总是离屏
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
                    var c = reader.Read<PushVisualSlotCmd>();
                    var parentCtm = _state.Ctm;
                    var parentClip = _state.Clip;
                    if (!PushVisualSlot(in c, in reader))
                    {
                        if (_bakingTemplate) _bakeAborted = true;
                        int skip = 1;
                        while (skip > 0 && reader.MoveNext())
                        {
                            if (reader.Op == DrawOp.PushVisualSlot) skip++;
                            else if (reader.Op == DrawOp.PopVisualSlot) skip--;
                        }
                    }
                    else if (_bakingTemplate)
                    {
                        BakeEnterVisualSlot(in c, in parentCtm, parentClip);
                    }
                    break;
                }
                case DrawOp.PopVisualSlot:
                    if (_bakingTemplate) BakeExitVisualSlot();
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
                    // 同 RasterContext：除深度上限外也检查剩余栈空间，避免未优化构建或小栈线程上栈溢出崩溃（浅层嵌套直接放行，免每条 DrawDisplayList 调运行时栈探测）
                    if (_depth >= MaxNestingDepth || (_depth >= 16 && !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()))
                    {
                        Degrade($"DisplayList nesting deeper than {MaxNestingDepth} (or than the remaining stack allows) ignored.");
                        break;
                    }
                    if (_depth == 0 && child.CommandCount is >= 6 and <= 64 && !child.HasVisualSlot && !child.HasBackdrop
                        && TryReplayTextRow(child, maxInstancePixels)) break;
                    var saved = _state;
                    int depth = _stack.Count;
                    int layers = _layers.Count;
                    int visualSlots = _visualSlotStack.Count;
                    _depth++;
                    Replay(child);
                    _depth--;
                    // 子列表里未配对的合成槽、图层与 Save 在这里关闭（录制器保证配对，这里只防御损坏的输入）
                    while (_visualSlotStack.Count > visualSlots) PopVisualSlot();
                    while (_layers.Count > layers) PopLayer();
                    while (_stack.Count > depth) _stack.Pop();
                    _state = saved;
                    break;
                }
                case DrawOp.Annotation:
                    break;
                default:
                    Degrade($"Unsupported draw op {reader.Op} ignored.");
                    break;
            }
        }
    }

    VisualSlotTable? _visualSlots;
    readonly Stack<byte> _visualSlotStack = new();

    /// <summary>
    /// 应用间接合成槽（design/39 D82）。返回 false 表示槽位完全不可见（Opacity &lt;= 0），调用方跳过整段子树直到配对的 PopVisualSlot。
    /// 透明度为 1 时不开离屏 FBO，仅做 Save + Transform（+ 可选 ClipRect），保持 GPU 解析快路径。
    /// </summary>
    bool PushVisualSlot(in PushVisualSlotCmd cmd, in DisplayListReader readerAfterPush)
    {
        if (_visualSlots is { } table && table.TryGet(cmd.SlotId, cmd.Generation, out var s))
        {
            if ((s.Flags & VisualSlotFlags.Invisible) != 0 || s.Opacity <= 0f)
                return false;

            _stack.Push(_state);
            if ((s.Flags & VisualSlotFlags.HasTransform) != 0)
                _state = _state.With(s.Transform * _state.Ctm);
            if ((s.Flags & VisualSlotFlags.HasClipRect) != 0)
                ClipRect(s.ClipRect, false);

            bool pushLayer = (s.Flags & VisualSlotFlags.HasOpacity) != 0 && s.Opacity < 1f && (cmd.Flags & 1) != 0;
            if (pushLayer)
            {
                // 单图元纯色叶子槽位：组内不存在自重叠混合，直接将透明度折算到图元 alpha 与离屏合成在光学上严格等价，
                // 彻底避免数千个并发半透明合成槽逐帧分配离屏 RT 与切换 GPU 渲染通道。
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

    // ---------------------------------------------------------------- 裁剪（与软件后端相同）

    bool IntersectsChildBounds(Rect localBounds)
    {
        if (_state.Clip.IsEmpty) return false;
        if (!localBounds.IsFinite) return true;
        if (localBounds.IsEmpty) return false;
        var dev = localBounds.TransformBounds(_state.Ctm);
        if (!dev.IsFinite) return true;
        return !PixelRect.RoundOut(dev.Inflate(1f)).Intersect(_state.Clip.Bounds).IsEmpty;
    }

    void ClipRect(Rect rect, bool aa, bool cacheBackdropMask = false)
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
        var rr = new RoundRect(rect, 0);
        if (TryClipShape(rr, aa) || TryClipNestedRoundRect(rr, aa)) return;
        if (cacheBackdropMask) ClipBackdropPath(rr, aa);
        else ClipPath(VectorPath.FromRect(rect), aa);
    }

    /// <summary>
    /// 解析裁剪（圆角）矩形：正缩放 + 平移、外层无蒙版时可用；外层已有解析形状时，优先判断是否严格包含，
    /// 否则尝试把两个轴对齐圆角矩形的交集解析合并为单个 <see cref="GpuClipShape"/>（例如圆角弹窗内的滚动容器与分栏在
    /// 缩放动画或小数 DPI 下与外圆角相切），避免回退到 CPU 整屏浮点蒙版光栅化。
    /// </summary>
    bool TryClipShape(in RoundRect shape, bool aa)
    {
        var clip = _state.Clip;
        var ctm = _state.Ctm;
        if (clip.HasMask || !IsPositiveScaleTranslate(ctm)) return false;
        if (clip.IsEmpty) return true;
        var dev = shape.Rect.TransformBounds(ctm);
        var bounds = PixelRect.RoundOut(dev).Intersect(clip.Bounds);
        if (bounds.IsEmpty)
        {
            _state = _state.With(ClipInfo.Empty);
            return true;
        }
        var q = new GpuQuadInstance();
        SetRadii(ref q, shape, ctm.M11, ctm.M22);
        var innerShape = new GpuClipShape
        {
            Rect = Box(dev), RadiiX = q.RadiiX, RadiiY = q.RadiiY, Flags = new Vector4(aa ? 0 : 1, 0, 0, 0),
        };
        if (clip.ShapeIndex >= 0)
        {
            var outerShape = _graph.ClipShapes[clip.ShapeIndex];
            if (!IsInsideClipShape(outerShape, innerShape))
            {
                if (IsInsideClipShape(innerShape, outerShape))
                {
                    _state = _state.With(ClipWithBounds(clip, bounds));
                    return true;
                }
                if (!TryIntersectClipShapes(outerShape, innerShape, out var merged, out bool empty))
                    return false;
                if (empty)
                {
                    _state = _state.With(ClipInfo.Empty);
                    return true;
                }
                var mergedRect = Rect.FromLTRB(merged.Rect.X, merged.Rect.Y, merged.Rect.Z, merged.Rect.W);
                var mergedBounds = PixelRect.RoundOut(mergedRect).Intersect(clip.Bounds);
                if (mergedBounds.IsEmpty)
                {
                    _state = _state.With(ClipInfo.Empty);
                    return true;
                }
                int mergedIndex = _graph.AddClipShape(merged);
                var mergedClip = RentClip(mergedBounds);
                mergedClip.ShapeIndex = mergedIndex;
                mergedClip.SetSafeCore(in merged);
                mergedClip.ShapeRoundRect = new RoundRect(
                    mergedRect,
                    new Size(merged.RadiiX.X, merged.RadiiY.X),
                    new Size(merged.RadiiX.Y, merged.RadiiY.Y),
                    new Size(merged.RadiiX.Z, merged.RadiiY.Z),
                    new Size(merged.RadiiX.W, merged.RadiiY.W));
                mergedClip.ShapeCtm = Matrix3x2.Identity;
                mergedClip.ShapeAntiAlias = aa;
                _state = _state.With(mergedClip);
                return true;
            }
        }
        int index = _graph.AddClipShape(innerShape);
        var next = RentClip(bounds);
        next.ShapeIndex = index;
        next.SetSafeCore(in innerShape);
        next.ShapeRoundRect = shape;
        next.ShapeCtm = ctm;
        next.ShapeAntiAlias = aa;
        _state = _state.With(next);
        return true;
    }

    /// <summary>
    /// 尝试把两个轴对齐解析裁剪形状（<paramref name="outer"/> 与 <paramref name="inner"/>）的交集精确合并为单个
    /// <see cref="GpuClipShape"/>。仅在每个角都能唯一确定为直角或其中一方的原圆角（无边缘斜切圆弧）时返回 <c>true</c>。
    /// </summary>
    internal static bool TryIntersectClipShapes(in GpuClipShape outer, in GpuClipShape inner, out GpuClipShape merged, out bool empty)
    {
        merged = default;
        empty = false;
        if (outer.Flags.X != inner.Flags.X) return false;

        float l = MathF.Max(outer.Rect.X, inner.Rect.X);
        float t = MathF.Max(outer.Rect.Y, inner.Rect.Y);
        float r = MathF.Min(outer.Rect.Z, inner.Rect.Z);
        float b = MathF.Min(outer.Rect.W, inner.Rect.W);
        if (!(l < r && t < b))
        {
            empty = true;
            return true;
        }

        if (!TryMergeCorner(l - outer.Rect.X, t - outer.Rect.Y, outer.RadiiX.X, outer.RadiiY.X,
                l - inner.Rect.X, t - inner.Rect.Y, inner.RadiiX.X, inner.RadiiY.X, out float rxTL, out float ryTL))
            return false;
        if (!TryMergeCorner(outer.Rect.Z - r, t - outer.Rect.Y, outer.RadiiX.Y, outer.RadiiY.Y,
                inner.Rect.Z - r, t - inner.Rect.Y, inner.RadiiX.Y, inner.RadiiY.Y, out float rxTR, out float ryTR))
            return false;
        if (!TryMergeCorner(outer.Rect.Z - r, outer.Rect.W - b, outer.RadiiX.Z, outer.RadiiY.Z,
                inner.Rect.Z - r, inner.Rect.W - b, inner.RadiiX.Z, inner.RadiiY.Z, out float rxBR, out float ryBR))
            return false;
        if (!TryMergeCorner(l - outer.Rect.X, outer.Rect.W - b, outer.RadiiX.W, outer.RadiiY.W,
                l - inner.Rect.X, inner.Rect.W - b, inner.RadiiX.W, inner.RadiiY.W, out float rxBL, out float ryBL))
            return false;

        float w = r - l, h = b - t;
        if (rxTL + rxTR > w + 1e-3f || rxBL + rxBR > w + 1e-3f ||
            ryTL + ryBL > h + 1e-3f || ryTR + ryBR > h + 1e-3f)
            return false;

        merged = new GpuClipShape
        {
            Rect = new Vector4(l, t, r, b),
            RadiiX = new Vector4(rxTL, rxTR, rxBR, rxBL),
            RadiiY = new Vector4(ryTL, ryTR, ryBR, ryBL),
            Flags = outer.Flags,
        };
        return true;

        static bool TryMergeCorner(
            float oDx, float oDy, float oRx, float oRy,
            float iDx, float iDy, float iRx, float iRy,
            out float rx, out float ry)
        {
            const float eps = 1e-4f;
            bool oActive = oRx > 0f && oRy > 0f && oDx < oRx + 1f && oDy < oRy + 1f;
            bool iActive = iRx > 0f && iRy > 0f && iDx < iRx + 1f && iDy < iRy + 1f;

            if (!oActive && !iActive)
            {
                rx = 0f;
                ry = 0f;
                return true;
            }
            if (oActive && !iActive)
            {
                if (oDx <= eps && oDy <= eps)
                {
                    rx = oRx;
                    ry = oRy;
                    return true;
                }
                rx = ry = 0f;
                return false;
            }
            if (!oActive && iActive)
            {
                if (iDx <= eps && iDy <= eps)
                {
                    rx = iRx;
                    ry = iRy;
                    return true;
                }
                rx = ry = 0f;
                return false;
            }
            if (oDx <= eps && oDy <= eps && iDx <= eps && iDy <= eps)
            {
                if (oRx >= iRx && oRy >= iRy)
                {
                    rx = oRx;
                    ry = oRy;
                    return true;
                }
                if (iRx >= oRx && iRy >= oRy)
                {
                    rx = iRx;
                    ry = iRy;
                    return true;
                }
            }
            rx = ry = 0f;
            return false;
        }
    }

    /// <summary>
    /// 判断 <paramref name="innerDev"/> 触及的全部设备像素（含 1 像素抗锯齿余量）是否严格落在 <paramref name="outer"/> 覆盖率恒为 1 的安全内部
    /// （即完全在四边之内且不与任一圆角包围盒相交）。
    /// </summary>
    static bool IsInsideClipShape(in GpuClipShape outer, Rect innerDev)
    {
        float bx0 = MathF.Floor(innerDev.Left), by0 = MathF.Floor(innerDev.Top);
        float bx1 = MathF.Ceiling(innerDev.Right), by1 = MathF.Ceiling(innerDev.Bottom);
        float oL = outer.Rect.X, oT = outer.Rect.Y, oR = outer.Rect.Z, oB = outer.Rect.W;
        if (bx0 < oL + 1f || bx1 > oR - 1f || by0 < oT + 1f || by1 > oB - 1f) return false;
        if (outer.RadiiX.X > 0f && outer.RadiiY.X > 0f && bx0 < oL + outer.RadiiX.X + 1f && by0 < oT + outer.RadiiY.X + 1f) return false;
        if (outer.RadiiX.Y > 0f && outer.RadiiY.Y > 0f && bx1 > oR - outer.RadiiX.Y - 1f && by0 < oT + outer.RadiiY.Y + 1f) return false;
        if (outer.RadiiX.Z > 0f && outer.RadiiY.Z > 0f && bx1 > oR - outer.RadiiX.Z - 1f && by1 > oB - outer.RadiiY.Z - 1f) return false;
        if (outer.RadiiX.W > 0f && outer.RadiiY.W > 0f && bx0 < oL + outer.RadiiX.W + 1f && by1 > oB - outer.RadiiY.W - 1f) return false;
        return true;
    }

    /// <summary>
    /// 判断圆角矩形 <paramref name="inner"/>（含抗锯齿边缘）是否严格落在圆角矩形 <paramref name="outer"/> 覆盖率恒为 1 的内部：
    /// 除包围盒不触及外圆角的情况外，也识别常见同心/内边距圆角卡片（如外 18px + 16px 内边距 + 内 14px），避免回退到 CPU 蒙版。
    /// </summary>
    static bool IsInsideClipShape(in GpuClipShape outer, in GpuClipShape inner)
    {
        float iL = inner.Rect.X, iT = inner.Rect.Y, iR = inner.Rect.Z, iB = inner.Rect.W;
        float bx0 = MathF.Floor(iL), by0 = MathF.Floor(iT);
        float bx1 = MathF.Ceiling(iR), by1 = MathF.Ceiling(iB);
        float oL = outer.Rect.X, oT = outer.Rect.Y, oR = outer.Rect.Z, oB = outer.Rect.W;
        if (bx0 < oL + 1f || bx1 > oR - 1f || by0 < oT + 1f || by1 > oB - 1f) return false;
        if (!CornerInside(iL - oL, iT - oT, bx0 - oL, by0 - oT, outer.RadiiX.X, outer.RadiiY.X, inner.RadiiX.X, inner.RadiiY.X)) return false;
        if (!CornerInside(oR - iR, iT - oT, oR - bx1, by0 - oT, outer.RadiiX.Y, outer.RadiiY.Y, inner.RadiiX.Y, inner.RadiiY.Y)) return false;
        if (!CornerInside(oR - iR, oB - iB, oR - bx1, oB - by1, outer.RadiiX.Z, outer.RadiiY.Z, inner.RadiiX.Z, inner.RadiiY.Z)) return false;
        if (!CornerInside(iL - oL, oB - iB, bx0 - oL, oB - by1, outer.RadiiX.W, outer.RadiiY.W, inner.RadiiX.W, inner.RadiiY.W)) return false;
        return true;

        static bool CornerInside(float dx, float dy, float bxDx, float byDy, float orx, float ory, float irx, float iry)
        {
            if (orx <= 0f || ory <= 0f) return true;
            if (bxDx >= orx + 1f || byDy >= ory + 1f) return true;
            if (dx < 1.5f || dy < 1.5f) return false;
            if (MathF.Abs(orx - ory) > 1e-3f || irx <= 0f || MathF.Abs(irx - iry) > 1e-3f) return false;
            const float margin = 1.5f;
            float ro = orx - margin;
            if (ro <= 0f) return false;
            float rp = irx + margin;
            float a = dx + irx - orx;
            float b = dy + irx - orx;
            if (a >= 0f && b >= 0f)
            {
                if (a >= rp || b >= rp) return true;
                float maxU = MathF.Sqrt(rp * rp - b * b) - a;
                float maxV = MathF.Sqrt(rp * rp - a * a) - b;
                return maxU <= ro && maxV <= ro;
            }
            if (a <= 0f && b <= 0f)
            {
                return MathF.Sqrt(a * a + b * b) + rp <= ro;
            }
            return false;
        }
    }

    /// <summary>
    /// 嵌套圆角矩形裁剪的快速缓存路径：当外层是解析圆角矩形或已缓存蒙版、内层也是圆角矩形且两者相交时，
    /// 把合成后的 A8 蒙版按几何键缓存到图集（超大尺寸走 <see cref="MaskAtlas.TryAllocateCachedLarge"/>），
    /// 滚动列表或同帧多子项共享同一嵌套裁剪时命中缓存，实现零 LOH 浮点分配、零重复光栅化、零 GPU 纹理抖动。
    /// </summary>
    bool TryClipNestedRoundRect(in RoundRect shape, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return false;
        if (clip.HasMask) return TryClipNestedMaskRoundRect(shape, aa);
        if (clip.ShapeIndex < 0) return false;
        var ctm = _state.Ctm;
        var rect = PixelRect.RoundOut(shape.Rect.TransformBounds(ctm)).Intersect(clip.Bounds);
        if (rect.IsEmpty)
        {
            _state = _state.With(ClipInfo.Empty);
            return true;
        }

        var outerShape = _graph.ClipShapes[clip.ShapeIndex];
        // Drop only the common integer translation. Coverage depends on both
        // clips' relative positions, including their subpixel offsets.
        NormalizeMask(ctm, rect, out var localCtm, out var localRect);
        int dx = rect.X - localRect.X, dy = rect.Y - localRect.Y;
        var localOuter = outerShape.Rect - new Vector4(dx, dy, dx, dy);
        var key = new NestedRoundClipKey(localRect, localOuter, outerShape.RadiiX, outerShape.RadiiY, outerShape.Flags.X, shape, localCtm, aa);

        for (int i = 0; i < _nestedRoundClips.Count; i++)
        {
            var entry = _nestedRoundClips[i];
            // 蒙版只取决于几何；局部重画需要的是整块蒙版的一部分，直接引用已缓存的那一块
            if (ContainsRect(entry.Key.Rect, localRect) && entry.Slot.IsValid && entry.Key.Equals(key with { Rect = entry.Key.Rect }))
            {
                entry.Slot.Touch(_frame);
                entry.LastUsed = _frame;
                _nestedRoundClips[i] = entry;
                var stored = entry.Key.Rect;
                var maskRect = new PixelRect(stored.X + dx, stored.Y + dy, stored.Width, stored.Height);
                var hit = RentClip(rect, mask: null, maskRect: maskRect);
                hit.Slot = entry.Slot;
                hit.SlotFrame = _frame;
                _state = _state.With(hit);
                return true;
            }
        }

        // Cache miss: rasterize outer + inner into pooled buffers, upload once into atlas/cached-large page, and release floats immediately.
        int needed = rect.Width * rect.Height;
        var outerBuf = RentOuterScratch(needed);
        _scratch.Clear();
        var outerPath = clip.ShapeRoundRect.IsRect ? VectorPath.FromRect(clip.ShapeRoundRect.Rect) : VectorPath.FromRoundRect(clip.ShapeRoundRect);
        Flattener.FlattenToPolygons(outerPath, clip.ShapeCtm, Flattener.DefaultTolerance, _scratch, CullRect.FromPixels(rect, 1));
        _rasterizer.Fill(_scratch, FillRule.NonZero, clip.ShapeAntiAlias, rect, new MaskSink(outerBuf, rect, null));
        var outer = new ClipState(rect, outerBuf, rect);

        _poly.Clear();
        var innerPath = shape.IsRect ? VectorPath.FromRect(shape.Rect) : VectorPath.FromRoundRect(shape);
        Flattener.FlattenToPolygons(innerPath, ctm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(rect, 1));
        if (!_poly.TryGetBounds(out _, out _, out _, out _))
        {
            _state = _state.With(ClipInfo.Empty);
            return true;
        }

        var mask = RentClipMaskBuffer(needed, out bool maskPooled);
        try
        {
            _rasterizer.Fill(_poly, innerPath.FillRule, aa, rect, new MaskSink(mask, rect, outer));

            AtlasSlot slot;
            bool allocated = rect.Width > _atlas.PageSize || rect.Height > _atlas.PageSize
                ? _atlas.TryAllocateCachedLarge(rect.Width, rect.Height, out slot)
                : _atlas.TryAllocate(rect.Width, rect.Height, out slot);
            if (!allocated)
            {
                Degrade($"Mask atlas budget exceeded; a {rect.Width}x{rect.Height} clip mask was dropped.");
                _state = _state.With(ClipInfo.Empty);
                return true;
            }

            var data = slot.Page.Shadow;
            int stride = slot.Page.Width;
            for (int y = 0; y < rect.Height; y++)
            {
                int o = slot.Offset + y * stride, m = y * rect.Width;
                for (int x = 0; x < rect.Width; x++) data[o + x] = ScalarKernels.ToByte(mask[m + x]);
            }
            slot.Commit();

            if (_nestedRoundClips.Count >= MaxCachedNestedClips)
            {
                int oldest = 0;
                for (int i = 1; i < _nestedRoundClips.Count; i++)
                    if (_nestedRoundClips[i].LastUsed < _nestedRoundClips[oldest].LastUsed) oldest = i;
                _nestedRoundClips.RemoveAt(oldest);
            }
            _nestedRoundClips.Add(new NestedRoundClipEntry { Key = key, Slot = slot, LastUsed = _frame });

            var next = RentClip(rect, mask: null, maskRect: rect);
            next.Slot = slot;
            next.SlotFrame = _frame;
            _state = _state.With(next);
            return true;
        }
        finally
        {
            if (maskPooled) s_clipMaskPool.Return(mask);
        }
    }

    /// <summary>
    /// 3+ 层嵌套圆角矩形裁剪的缓存路径：外层已是图集蒙版时，按外层槽位 + 内层几何键缓存合成结果，
    /// 避免同帧多个定位子项重复 ApplyClipChain 时反复分配大块浮点缓冲与临时 GPU 纹理。
    /// </summary>
    bool TryClipNestedMaskRoundRect(in RoundRect shape, bool aa)
    {
        var clip = _state.Clip;
        var ctm = _state.Ctm;
        var rect = PixelRect.RoundOut(shape.Rect.TransformBounds(ctm)).Intersect(clip.Bounds);
        if (rect.IsEmpty)
        {
            _state = _state.With(ClipInfo.Empty);
            return true;
        }

        if (!ClipSlot(clip, out var outerSlot))
        {
            _state = _state.With(ClipInfo.Empty);
            return true;
        }

        var key = new NestedMaskRoundClipKey(rect, outerSlot.Page, outerSlot.Generation, outerSlot.X, outerSlot.Y, clip.MaskRect, shape, ctm, aa);
        for (int i = 0; i < _nestedMaskRoundClips.Count; i++)
        {
            var entry = _nestedMaskRoundClips[i];
            if (ContainsRect(entry.Key.Rect, rect) && entry.Slot.IsValid && entry.Key.Equals(key with { Rect = entry.Key.Rect }))
            {
                outerSlot.Touch(_frame);
                entry.Slot.Touch(_frame);
                entry.LastUsed = _frame;
                _nestedMaskRoundClips[i] = entry;
                var hit = RentClip(rect, mask: null, maskRect: entry.Key.Rect);
                hit.Slot = entry.Slot;
                hit.SlotFrame = _frame;
                _state = _state.With(hit);
                return true;
            }
        }

        _poly.Clear();
        var innerPath = shape.IsRect ? VectorPath.FromRect(shape.Rect) : VectorPath.FromRoundRect(shape);
        Flattener.FlattenToPolygons(innerPath, ctm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(rect, 1));
        if (!_poly.TryGetBounds(out _, out _, out _, out _))
        {
            _state = _state.With(ClipInfo.Empty);
            return true;
        }

        int needed = rect.Width * rect.Height;
        var outerBuf = RentOuterScratch(needed);
        UnpackSlotIntoMask(outerSlot, clip.MaskRect, rect, outerBuf);
        var outer = new ClipState(rect, outerBuf, rect);

        var mask = RentClipMaskBuffer(needed, out bool maskPooled);
        try
        {
            _rasterizer.Fill(_poly, innerPath.FillRule, aa, rect, new MaskSink(mask, rect, outer));

            AtlasSlot slot;
            bool allocated = rect.Width > _atlas.PageSize || rect.Height > _atlas.PageSize
                ? _atlas.TryAllocateCachedLarge(rect.Width, rect.Height, out slot)
                : _atlas.TryAllocate(rect.Width, rect.Height, out slot);
            if (!allocated)
            {
                Degrade($"Mask atlas budget exceeded; a {rect.Width}x{rect.Height} clip mask was dropped.");
                _state = _state.With(ClipInfo.Empty);
                return true;
            }

            var data = slot.Page.Shadow;
            int stride = slot.Page.Width;
            for (int y = 0; y < rect.Height; y++)
            {
                int o = slot.Offset + y * stride, m = y * rect.Width;
                for (int x = 0; x < rect.Width; x++) data[o + x] = ScalarKernels.ToByte(mask[m + x]);
            }
            slot.Commit();

            if (_nestedMaskRoundClips.Count >= MaxCachedNestedClips)
            {
                int oldest = 0;
                for (int i = 1; i < _nestedMaskRoundClips.Count; i++)
                    if (_nestedMaskRoundClips[i].LastUsed < _nestedMaskRoundClips[oldest].LastUsed) oldest = i;
                _nestedMaskRoundClips.RemoveAt(oldest);
            }
            _nestedMaskRoundClips.Add(new NestedMaskRoundClipEntry { Key = key, Slot = slot, LastUsed = _frame });

            var next = RentClip(rect, mask: null, maskRect: rect);
            next.Slot = slot;
            next.SlotFrame = _frame;
            _state = _state.With(next);
            return true;
        }
        finally
        {
            if (maskPooled) s_clipMaskPool.Return(mask);
        }
    }

    static void UnpackSlotIntoMask(in AtlasSlot slot, PixelRect mr, PixelRect rect, float[] outerBuf)
    {
        var shadow = slot.Page.Shadow;
        int stride = slot.Page.Width;
        int offX = slot.X - mr.X;
        int offY = slot.Y - mr.Y;
        const float inv255 = 1f / 255f;
        for (int y = 0; y < rect.Height; y++)
        {
            int sy = rect.Y + y;
            if (sy < mr.Y || sy >= mr.Bottom) continue;
            int rowOut = y * rect.Width;
            int rowSrc = (sy + offY) * stride + offX;
            int x0 = Math.Max(rect.X, mr.X);
            int x1 = Math.Min(rect.Right, mr.Right);
            for (int sx = x0; sx < x1; sx++)
                outerBuf[rowOut + (sx - rect.X)] = shadow[rowSrc + sx] * inv255;
        }
    }

    // 背景内容每帧仍重新捕获；只复用最终合成用的 A8 覆盖率。外层若有蒙版或解析形状，沿用原光栅化路径。
    void ClipBackdropPath(in RoundRect shape, bool aa)
    {
        var outer = _state.Clip;
        bool cacheable = !outer.HasMask && outer.ShapeIndex < 0;
        // 只取外层与形状相交的部分：局部重画时外层是受损区域，它的其余部分不影响蒙版
        var key = new BackdropClipKey(shape, _state.Ctm, PixelRect.RoundOut(shape.Rect.TransformBounds(_state.Ctm)).Intersect(outer.Bounds), aa);
        int found = -1;
        if (cacheable)
        {
            for (int i = 0; i < _backdropClips.Count; i++)
            {
                var entry = _backdropClips[i];
                if (!entry.Key.Equals(key)) continue;
                found = i;
                if (entry.Slot.IsValid)
                {
                    _backdropClips[i] = entry with { LastUsed = _frame };
                    var hit = RentClip(entry.MaskRect, maskRect: entry.MaskRect);
                    hit.Slot = entry.Slot;
                    hit.SlotFrame = _frame;
                    _state = _state.With(hit);
                    return;
                }
                break;
            }
        }

        ClipPath(shape.IsRect ? VectorPath.FromRect(shape.Rect) : VectorPath.FromRoundRect(shape), aa);
        if (!cacheable || _state.Clip.IsEmpty) return;
        var clip = _state.Clip;
        var rect = clip.MaskRect;
        bool large = rect.Width > _atlas.PageSize || rect.Height > _atlas.PageSize;
        // 大蒙版首次走临时纹理池，只有后续帧确实复用时才晋升到有上限的持久页（避免旋转动画逐帧新建纹理）。
        bool promote = found >= 0 && _backdropClips[found].LastUsed != _frame;
        AtlasSlot cached = default;
        if (!large || promote)
        {
            if (!ClipSlot(clip, out var slot, preferCachedLarge: large))
            {
                _state = _state.With(ClipInfo.Empty);
                return;
            }
            if (!slot.Page.IsTransient) cached = slot;
        }
        var updated = new BackdropClipEntry(key, rect, cached, _frame);
        if (found >= 0) _backdropClips[found] = updated;
        else if (_backdropClips.Count < MaxCachedBackdropClips) _backdropClips.Add(updated);
        else
        {
            int oldest = 0;
            for (int i = 1; i < _backdropClips.Count; i++)
                if (_backdropClips[i].LastUsed < _backdropClips[oldest].LastUsed) oldest = i;
            _backdropClips[oldest] = updated;
        }
    }

    void ClipPath(VectorPath path, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return;
        _poly.Clear();
        Flattener.FlattenToPolygons(path, _state.Ctm, Flattener.DefaultTolerance, _poly, CullRect.FromPixels(clip.Bounds, 1));
        if (!_poly.TryGetBounds(out var l, out var t, out var r, out var b))
        {
            _state = _state.With(ClipInfo.Empty);
            return;
        }
        var rect = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b)).Intersect(clip.Bounds);
        if (rect.IsEmpty)
        {
            _state = _state.With(ClipInfo.Empty);
            return;
        }
        ClipState? outer = null;
        var outerClip = clip.MaskSource ?? clip;
        if (outerClip.Mask is not null)
        {
            outer = new ClipState(clip.Bounds, outerClip.Mask, outerClip.MaskRect);
        }
        else if (outerClip.SlotFrame >= 0 && outerClip.Slot.IsValid)
        {
            // 3+ 层嵌套裁剪：从外层缓存的图集影子副本还原覆盖率到复用临时缓冲
            int needed = rect.Width * rect.Height;
            var outerBuf = RentOuterScratch(needed);
            UnpackSlotIntoMask(outerClip.Slot, outerClip.MaskRect, rect, outerBuf);
            outer = new ClipState(rect, outerBuf, rect);
        }
        else if (clip.ShapeIndex >= 0 && !IsInsideClipShape(_graph.ClipShapes[clip.ShapeIndex], new Rect(rect.X, rect.Y, rect.Width, rect.Height)))
        {
            // 仅在交集 rect 上把外层解析形状光栅化到可复用临时缓冲，避免按外层整容器尺寸分配数 MB 蒙版
            int needed = rect.Width * rect.Height;
            var outerBuf = RentOuterScratch(needed);
            _scratch.Clear();
            var shapePath = clip.ShapeRoundRect.IsRect ? VectorPath.FromRect(clip.ShapeRoundRect.Rect) : VectorPath.FromRoundRect(clip.ShapeRoundRect);
            Flattener.FlattenToPolygons(shapePath, clip.ShapeCtm, Flattener.DefaultTolerance, _scratch, CullRect.FromPixels(rect, 1));
            _rasterizer.Fill(_scratch, FillRule.NonZero, clip.ShapeAntiAlias, rect, new MaskSink(outerBuf, rect, null));
            outer = new ClipState(rect, outerBuf, rect);
        }
        var mask = RentClipMaskBuffer(rect.Width * rect.Height, out bool maskPooled);
        _rasterizer.Fill(_poly, path.FillRule, aa, rect, new MaskSink(mask, rect, outer));
        _state = _state.With(RentClip(rect, mask, rect, maskOwned: maskPooled));
    }

    static bool IsPixelAligned(Rect r) => IsInt(r.Left) && IsInt(r.Top) && IsInt(r.Right) && IsInt(r.Bottom);
    static bool IsInt(float v) => MathF.Abs(v - MathF.Round(v)) < 1e-3f;
    static int Round(float v) => (int)MathF.Round(v);

    /// <summary>图集分配；超出本帧预算时上报降级并返回 false（调用方跳过该绘制）。</summary>
    bool Allocate(int width, int height, out AtlasSlot slot)
    {
        if (_atlas.TryAllocate(width, height, out slot)) return true;
        Degrade($"Mask atlas budget exceeded; a {width}x{height} mask was dropped.");
        return false;
    }

    bool AllocateLcd(int width, int height, out AtlasSlot slot)
    {
        var lcdAtlas = GetLcdAtlas?.Invoke();
        if (lcdAtlas is not null && lcdAtlas.TryAllocate(width, height, out slot)) return true;
        slot = default;
        Degrade($"LCD mask atlas budget exceeded; a {width}x{height} glyph was dropped.");
        return false;
    }

    /// <summary>裁剪蒙版在图集中的位置（本帧第一次用到时量化为 8 位并上传，上传后立即归还浮点临时缓冲）。</summary>
    bool ClipSlot(ClipInfo clip, out AtlasSlot slot, bool preferCachedLarge = false)
    {
        if (clip.SlotFrame == _frame && clip.Slot.IsValid)
        {
            clip.Slot.Touch(_frame);
            slot = clip.Slot;
            return true;
        }
        var src = clip.MaskSource ?? clip;
        if (!ReferenceEquals(src, clip) && src.SlotFrame == _frame && src.Slot.IsValid)
        {
            src.Slot.Touch(_frame);
            slot = src.Slot;
            clip.Slot = slot;
            clip.SlotFrame = _frame;
            return true;
        }
        var r = src.MaskRect;
        if (!(preferCachedLarge && _atlas.TryAllocateCachedLarge(r.Width, r.Height, out slot))
            && !Allocate(r.Width, r.Height, out slot)) return false;
        var data = slot.Page.Shadow;
        var mask = src.Mask!;
        int stride = slot.Page.Width;
        for (int y = 0; y < r.Height; y++)
        {
            int o = slot.Offset + y * stride, m = y * r.Width;
            for (int x = 0; x < r.Width; x++) data[o + x] = ScalarKernels.ToByte(mask[m + x]);
        }
        slot.Commit();
        src.Slot = slot;
        src.SlotFrame = _frame;
        src.ReturnMask();
        if (!ReferenceEquals(src, clip))
        {
            clip.Slot = slot;
            clip.SlotFrame = _frame;
        }
        return true;
    }

    // ---------------------------------------------------------------- 画刷与混合

    static bool IsSupported(BlendMode mode) => mode is >= BlendMode.SrcOver and <= BlendMode.Xor;

    BlendMode ResolveBlend(BlendMode mode)
    {
        if (IsSupported(mode)) return mode;
        Degrade($"Blend mode {mode} is not supported by the GPU renderer; using SrcOver.");
        return BlendMode.SrcOver;
    }

    /// <summary>
    /// 填写实例的画刷部分（与软件后端的 Shader.Create 相同的规则）。返回 false 表示不可见（透明纯色 + SrcOver），调用方跳过绘制。
    /// </summary>
    bool SetPaint(ref GpuQuadInstance q, in PaintData paint, object? brush, out LutSource lut, out BlendMode mode)
    {
        mode = ResolveBlend(paint.BlendMode);
        lut = default;
        Vector4 solid;
        switch (brush)
        {
            case GradientBrush g:
                if (!Matrix3x2.Invert(g.Transform * _state.Ctm, out var inv))
                {
                    solid = GradientLuts.Premultiply(g.Stops[g.Stops.Count - 1].Color);
                    break;
                }
                if (!_luts.TryGet(g, out var page, out int row))
                {
                    Degrade($"More than {GradientLuts.MaxPages * GradientLuts.RowsPerPage} distinct gradients in one frame; drawing the rest with their average colour.");
                    solid = GradientLuts.Sample(g.Stops, 0.5f);
                    break;
                }
                SetGradient(ref q, g, inv, row);
                lut = page;
                return true;
            case SolidColorBrush s:
                solid = GradientLuts.Premultiply(s.Color);
                break;
            default:
                solid = GradientLuts.Premultiply(paint.Color);
                break;
        }
        if (_state.Opacity < 1f) solid *= _state.Opacity;
        if (solid.W <= 0 && mode == BlendMode.SrcOver) return false;
        q.Color = solid;
        q.Kinds.Paint = QuadPaint.Solid;
        return true;
    }

    /// <summary>把「设备像素 → 渐变空间」的逆变换与渐变参数合并成着色器的两行仿射式。</summary>
    static void SetGradient(ref GpuQuadInstance q, GradientBrush g, in Matrix3x2 inv, int row)
    {
        uint spread = (uint)g.Spread << QuadPaint.SpreadShift;
        switch (g)
        {
            case LinearGradientBrush lin:
            {
                float ax = lin.End.X - lin.Start.X, ay = lin.End.Y - lin.Start.Y;
                float lenSq = ax * ax + ay * ay;
                float k = lenSq > 1e-12f ? 1 / lenSq : 0;
                q.Paint0 = new Vector4(
                    (inv.M11 * ax + inv.M12 * ay) * k,
                    (inv.M21 * ax + inv.M22 * ay) * k,
                    ((inv.M31 - lin.Start.X) * ax + (inv.M32 - lin.Start.Y) * ay) * k,
                    row);
                q.Kinds.Paint = QuadPaint.Linear | spread;
                break;
            }
            case RadialGradientBrush { HasFocus: true } focal:
            {
                // 双点锥形：以焦点为原点、按 norm 归一化的坐标（与软件后端 GradientShader 相同的参数），着色器解二次方程
                GradientShader.ConicalParameters(focal, out double fx, out double fy, out double norm,
                    out double cdx, out double cdy, out double r0, out double dr, out double a);
                float k = (float)(1 / norm);
                q.Paint0 = new Vector4(inv.M11 * k, inv.M21 * k, (float)((inv.M31 - fx) / norm), row);
                q.Paint1 = new Vector4(inv.M12 * k, inv.M22 * k, (float)((inv.M32 - fy) / norm), (float)a);
                q.Extra = new Vector4((float)cdx, (float)cdy, (float)r0, (float)dr);
                q.Kinds.Paint = QuadPaint.TwoPointConical | spread;
                break;
            }
            case RadialGradientBrush rad:
            {
                float k = rad.Radius > 1e-6f ? 1 / rad.Radius : 0;
                if (k == 0)
                {
                    // 软件后端：半径为 0 时 t 恒为 1（再按扩展模式处理）
                    q.Paint0 = new Vector4(0, 0, 1, row);
                    q.Paint1 = default;
                }
                else
                {
                    q.Paint0 = new Vector4(inv.M11 * k, inv.M21 * k, (inv.M31 - rad.Center.X) * k, row);
                    q.Paint1 = new Vector4(inv.M12 * k, inv.M22 * k, (inv.M32 - rad.Center.Y) * k, 0);
                }
                q.Kinds.Paint = QuadPaint.Radial | spread;
                break;
            }
            case ConicGradientBrush con:
            {
                // Extra.xy：转数 → t 的仿射参数（与软件后端相同，见 ConicGradientBrush.SweepParameters）；t 再按扩展模式映射
                con.SweepParameters(out float bias, out float sweepScale);
                q.Paint0 = new Vector4(inv.M11, inv.M21, inv.M31 - con.Center.X, row);
                q.Paint1 = new Vector4(inv.M12, inv.M22, inv.M32 - con.Center.Y, con.StartAngle);
                q.Extra = new Vector4(bias, sweepScale, 0, 0);
                q.Kinds.Paint = QuadPaint.Conic | spread;
                break;
            }
        }
    }

    // ---------------------------------------------------------------- 合批

    /// <summary>
    /// 追加一个实例。与上一批的纹理（不用的槽位不算）、混合相同且紧接其后时并入该批；读目标的混合模式按「组内两两不重叠」分组，
    /// 每组前插入一次目标拷贝（Replace 写回：组内每个像素只被一个实例写，覆盖率为 0 处写回拷贝的原值）。
    /// </summary>
    void Emit(ref GpuQuadInstance q, CoverageSource coverage, LutSource lut, BlendMode mode, ClipInfo clip)
    {
        AtlasPage? clipKey = null;
        if (clip.HasMask)
        {
            if (!ClipSlot(clip, out var slot)) return;
            q.Clip = new Vector4(slot.X - clip.MaskRect.X, slot.Y - clip.MaskRect.Y, 1, 0);
            clipKey = slot.Page;
        }
        q.Clip.W = clip.ShapeIndex >= 0 && !clip.IsInsideSafeCore(q.Bounds) ? clip.ShapeIndex + 1 : 0;
        bool readsDst = mode != BlendMode.SrcOver;
        q.Kinds.Blend = readsDst ? (uint)mode + 1 : 0;
        var ops = _target.Ops;
        int index = _graph.Add(q);
        var last = ops.Count > 0 ? ops[ops.Count - 1] : null;
        var bounds = PixelRect.FromLTRB((int)q.Bounds.X, (int)q.Bounds.Y, (int)q.Bounds.Z, (int)q.Bounds.W);
        if (MayReduceAlpha(mode) && ReferenceEquals(_target, _graph.Main) && _targetStartedOpaque)
            MarkNonOpaque(bounds);
        if (ReferenceEquals(_target, _graph.Main) && _cachedBackdropTarget is not null)
            _dirtySinceBackdrop = _dirtySinceBackdrop.IsEmpty ? bounds : _dirtySinceBackdrop.Union(bounds);
        _instancePixels += (long)bounds.Width * bounds.Height;

        if (!readsDst)
        {
            var pipeline = _supportsSpecializedPipelines
                && (q.Kinds.Shape is not (QuadShape.OuterShadow or QuadShape.InsetShadow)
                    || (q.Kinds.Shape == QuadShape.InsetShadow && q.Extra.X < 0.3f))
                ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
            if (TryMergeLookback(ops, index, bounds, coverage, lut, clipKey, GpuBlendState.PremultipliedOver, pipeline))
                return;
            ops.Add(_graph.RentDrawOp(index, 1, coverage, lut, clipKey, GpuBlendState.PremultipliedOver, null, pipeline, bounds));
            return;
        }

        // Apple Silicon 等支持片上帧缓冲直读 [[color(0)]] 的 GPU：不拷贝目标纹理、不打断渲染通道、支持任意重叠合批
        if (_supportsFramebufferFetch)
        {
            if (TryMergeLookback(ops, index, bounds, coverage, lut, clipKey, GpuBlendState.Replace, GpuPipelineKind.QuadFramebufferFetch))
                return;
            ops.Add(_graph.RentDrawOp(index, 1, coverage, lut, clipKey, GpuBlendState.Replace, null, GpuPipelineKind.QuadFramebufferFetch, bounds));
            return;
        }

        if (last is DrawFrameOp dstDraw && ReferenceEquals(dstDraw, _dstOp)
            && CoverageSource.Compatible(dstDraw.Coverage, coverage) && LutSource.Compatible(dstDraw.Lut, lut) && Compatible(dstDraw.Clip, clipKey)
            && _dstRects.Count < MaxDstGroup && !OverlapsGroup(bounds))
        {
            _graph.AppendToDrawOp(dstDraw, index, bounds, coverage, lut, clipKey);
            dstDraw.CopyOp!.CopyRect = dstDraw.CopyOp.CopyRect.Union(bounds);
            _dstRects.Add(bounds);
            return;
        }
        var copy = _graph.RentDstCopyOp(bounds);
        ops.Add(copy);
        _dstOp = _graph.RentDrawOp(index, 1, coverage, lut, clipKey, GpuBlendState.Replace, copy, GpuPipelineKind.Quad, bounds);
        ops.Add(_dstOp);
        _dstRects.Clear();
        _dstRects.Add(bounds);
    }

    /// <summary>
    /// 向前回看至多 <see cref="LookbackWindow"/> 个连续 <see cref="DrawFrameOp"/>，在不跨越任何屏障操作、且不越过任何与
    /// <paramref name="bounds"/> 相交的前序批次的前提下，把实例链入兼容批次并保持精确的画家顺序。
    /// </summary>
    bool TryMergeLookback(List<FrameOp> ops, int index, PixelRect bounds, CoverageSource coverage, LutSource lut, AtlasPage? clipKey, GpuBlendState blend, GpuPipelineKind pipeline)
    {
        int min = Math.Max(0, ops.Count - LookbackWindow);
        for (int i = ops.Count - 1; i >= min; i--)
        {
            if (ops[i] is not DrawFrameOp candidate) break;
            if (candidate.CopyOp is null
                && candidate.Pipeline == pipeline
                && candidate.Blend == blend
                && CoverageSource.Compatible(candidate.Coverage, coverage)
                && LutSource.Compatible(candidate.Lut, lut)
                && Compatible(candidate.Clip, clipKey))
            {
                _graph.AppendToDrawOp(candidate, index, bounds, coverage, lut, clipKey);
                return true;
            }
            if (Intersects(bounds, candidate.Bounds)) break;
        }
        return false;
    }

    static bool Intersects(PixelRect a, PixelRect b) =>
        !a.IsEmpty && !b.IsEmpty && a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    /// <summary>不读裁剪槽位的实例（键为 null）与任何绑定兼容：合批后该槽位绑定另一方的纹理。</summary>
    static bool Compatible(AtlasPage? a, AtlasPage? b) => a is null || b is null || ReferenceEquals(a, b);

    bool OverlapsGroup(PixelRect r)
    {
        foreach (var g in _dstRects)
            if (!g.Intersect(r).IsEmpty) return true;
        return false;
    }

    /// <summary>A8 掩码实例：覆盖率取自图集 <paramref name="slot"/>，掩码左上角对应设备像素 (<paramref name="left"/>, <paramref name="top"/>)。</summary>
    void EmitMask(ref GpuQuadInstance q, AtlasSlot slot, int left, int top, PixelRect bounds, LutSource lut, BlendMode mode)
    {
        slot.Touch(_frame);
        q.Bounds = Box(bounds);
        q.Kinds.Shape = QuadShape.Mask;
        q.Texture = new Vector4(slot.X - left, slot.Y - top, 0, 0);
        Emit(ref q, slot.Page, lut, mode, _state.Clip);
    }

    /// <summary>LCD 三通道子像素掩码实例：走 <see cref="GpuPipelineKind.QuadLcd"/> 与 <see cref="GpuBlendState.LcdDualSource"/>。</summary>
    void EmitLcdMask(ref GpuQuadInstance q, AtlasSlot slot, int left, int top, PixelRect bounds, bool bgr)
    {
        var clip = _state.Clip;
        AtlasPage? clipKey = null;
        q.Clip = default;
        if (clip.HasMask)
        {
            if (!ClipSlot(clip, out var clipSlot)) return;
            q.Clip = new Vector4(clipSlot.X - clip.MaskRect.X, clipSlot.Y - clip.MaskRect.Y, 1, 0);
            clipKey = clipSlot.Page;
        }
        q.Clip.W = clip.ShapeIndex >= 0 && !clip.IsInsideSafeCore(bounds) ? clip.ShapeIndex + 1 : 0;
        slot.Touch(_frame);
        q.Bounds = Box(bounds);
        q.Kinds.Shape = QuadShape.Mask;
        q.Kinds.Blend = 0;
        q.Texture = new Vector4(slot.X - left, slot.Y - top, 0, bgr ? 1f : 0f);
        var ops = _target.Ops;
        int index = _graph.Add(q);
        if (ReferenceEquals(_target, _graph.Main) && _cachedBackdropTarget is not null)
            _dirtySinceBackdrop = _dirtySinceBackdrop.IsEmpty ? bounds : _dirtySinceBackdrop.Union(bounds);
        _instancePixels += (long)bounds.Width * bounds.Height;
        if (TryMergeLookback(ops, index, bounds, slot.Page, default, clipKey, GpuBlendState.LcdDualSource, GpuPipelineKind.QuadLcd))
            return;
        ops.Add(_graph.RentDrawOp(index, 1, slot.Page, default, clipKey, GpuBlendState.LcdDualSource, null, GpuPipelineKind.QuadLcd, bounds));
    }

    // ---------------------------------------------------------------- 填充与描边

    /// <summary>
    /// 连续纯色 SrcOver 正缩放平移矩形批量录制热路径（编辑器 Minimap / 网格色块）：
    /// 将 CTM、裁剪盒、不透明度与尾批指针提到寄存器中，零重复清零未读字段、同色免重复预乘、循环退出后一次合并包围盒。
    /// </summary>
    bool FillSolidRectRun(ref DisplayListReader reader, FillRectCmd cmd, bool aa, scoped ReadOnlySpan<Rect> batch = default)
    {
        int batchIndex = 1;
        int first = _graph.InstanceCount;
        var ctm = _state.Ctm;
        float sx = ctm.M11, sy = ctm.M22, tx = ctm.M31, ty = ctm.M32;
        var clip = _state.Clip;
        var cb = clip.Bounds;
        int cbX = cb.X, cbY = cb.Y, cbRight = cb.Right, cbBottom = cb.Bottom;
        Vector4 clipVec = clip.ShapeIndex >= 0 ? new Vector4(0f, 0f, 0f, clip.ShapeIndex + 1) : default;
        var kinds = new QuadKinds { Shape = QuadShape.Rect, Paint = QuadPaint.Solid };
        float opacity = _state.Opacity;
        var pipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
        var ops = _target.Ops;

        DrawFrameOp? tail = null;
        if (ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp existingTail
            && existingTail.Last == _graph.InstanceCount - 1
            && existingTail.CopyOp is null
            && existingTail.Pipeline == pipeline
            && existingTail.Blend == GpuBlendState.PremultipliedOver
            && existingTail.Coverage.IsEmpty
            && existingTail.Lut.IsEmpty
            && existingTail.Clip is null)
        {
            tail = existingTail;
        }

        Color lastColor = default;
        Vector4 lastPremul = default;
        bool hasLastColor = false;

        int runFirstIdx = -1;
        int runCount = 0;
        int runMinX = int.MaxValue, runMinY = int.MaxValue, runMaxX = int.MinValue, runMaxY = int.MinValue;
        long addedPixels = 0;
        long maxInstancePixels = RasterContext.WorkBudgetOverride is { } ov ? ov << 4 : MaxInstancePixelsPerFrame;
        int maxQuadInstances = MaxInstancesPerFrame - _graph.PerspectiveInstanceCount - _graph.CircleCount;

        while (true)
        {
            var r = cmd.Rect;
            float dl = r.Left * sx + tx;
            float dt = r.Top * sy + ty;
            float dr = r.Right * sx + tx;
            float db = r.Bottom * sy + ty;
            if (!aa)
            {
                dl = MathF.Round(dl);
                dt = MathF.Round(dt);
                dr = MathF.Round(dr);
                db = MathF.Round(db);
            }
            int ax0 = (int)MathF.Floor(dl); if (ax0 < cbX) ax0 = cbX;
            int ay0 = (int)MathF.Floor(dt); if (ay0 < cbY) ay0 = cbY;
            int ax1 = (int)MathF.Ceiling(dr); if (ax1 > cbRight) ax1 = cbRight;
            int ay1 = (int)MathF.Ceiling(db); if (ay1 > cbBottom) ay1 = cbBottom;

            if (ax1 > ax0 && ay1 > ay0)
            {
                var col = cmd.Paint.Color;
                Vector4 solid;
                if (hasLastColor && col.Equals(lastColor))
                {
                    solid = lastPremul;
                }
                else
                {
                    solid = GradientLuts.Premultiply(col);
                    if (opacity < 1f) solid *= opacity;
                    lastColor = col;
                    lastPremul = solid;
                    hasLastColor = true;
                }

                if (solid.W > 0f)
                {
                    ref var dst = ref _graph.ReserveUninit(out int idx);
                    dst.Bounds = new Vector4(ax0, ay0, ax1, ay1);
                    dst.Shape = new Vector4(dl, dt, dr, db);
                    dst.Color = solid;
                    dst.Clip = clipVec;
                    dst.Kinds = kinds;

                    addedPixels += (long)(ax1 - ax0) * (ay1 - ay0);
                    if (tail is not null)
                    {
                        if (runCount == 0) runFirstIdx = idx;
                        runCount++;
                        if (ax0 < runMinX) runMinX = ax0;
                        if (ay0 < runMinY) runMinY = ay0;
                        if (ax1 > runMaxX) runMaxX = ax1;
                        if (ay1 > runMaxY) runMaxY = ay1;
                    }
                    else
                    {
                        var areaFast = new PixelRect(ax0, ay0, ax1 - ax0, ay1 - ay0);
                        if (!TryMergeLookback(ops, idx, areaFast, default, default, null, GpuBlendState.PremultipliedOver, pipeline))
                        {
                            tail = _graph.RentDrawOp(idx, 1, default, default, null, GpuBlendState.PremultipliedOver, null, pipeline, areaFast);
                            ops.Add(tail);
                        }
                        else if (ops[ops.Count - 1] is DrawFrameOp mergedTail
                            && mergedTail.Last == idx
                            && mergedTail.CopyOp is null
                            && mergedTail.Pipeline == pipeline
                            && mergedTail.Blend == GpuBlendState.PremultipliedOver
                            && mergedTail.Coverage.IsEmpty
                            && mergedTail.Lut.IsEmpty
                            && mergedTail.Clip is null)
                        {
                            tail = mergedTail;
                        }
                    }
                }
            }

            if (_instancePixels + addedPixels > maxInstancePixels || _graph.InstanceCount >= maxQuadInstances) break;
            if (!batch.IsEmpty)
            {
                if (batchIndex == batch.Length || _commandBudget == 0) break;
                cmd.Rect = batch[batchIndex++];
            }
            else if (_commandBudget <= 1 || !reader.TryMoveNextSolidFillRect(out cmd, out aa)) break;
            _commandBudget--;
        }

        _instancePixels += addedPixels;
        if (tail is not null && runCount > 0)
        {
            _graph.AppendContiguousRunToDrawOp(
                tail,
                runFirstIdx,
                runCount,
                new PixelRect(runMinX, runMinY, runMaxX - runMinX, runMaxY - runMinY));
        }
        if (_supportsSolidQuads && clipVec.W == 0) _graph.ConfirmSolidRun(first);
        // 包内没有下一个命令头来触发超限检查。
        return batchIndex >= batch.Length || ConsumeDrawBudget(maxInstancePixels);
    }

    void FillRect(Rect rect, in PaintData paint, object? brush, bool aa)
    {
        var ctm = _state.Ctm;
        if (!ctm.IsScaleTranslate())
        {
            FillPath(VectorPath.FromRect(rect), paint, brush, aa);
            return;
        }
        var clip = _state.Clip;
        if (clip.IsEmpty) return;

        // 快路径：纯色 SrcOver 正缩放平移矩形（编辑器 Minimap 数千个语法色块与大多数 UI 背景块），
        // 跳过 4 角矩阵变换、176B 栈拷贝、通用 SetPaint 与回看合批扫描，直接就地写入并紧邻追加到尾批。
        if (brush is null && paint.BlendMode == BlendMode.SrcOver
            && ctm.M11 > 0f && ctm.M22 > 0f
            && !clip.HasMask && _cachedBackdropTarget is null)
        {
            float sx = ctm.M11, sy = ctm.M22, tx = ctm.M31, ty = ctm.M32;
            float dl = rect.Left * sx + tx;
            float dt = rect.Top * sy + ty;
            float dr = rect.Right * sx + tx;
            float db = rect.Bottom * sy + ty;
            if (!aa)
            {
                dl = MathF.Round(dl);
                dt = MathF.Round(dt);
                dr = MathF.Round(dr);
                db = MathF.Round(db);
            }
            var cb = clip.Bounds;
            int ax0 = Math.Max((int)MathF.Floor(dl), cb.X);
            int ay0 = Math.Max((int)MathF.Floor(dt), cb.Y);
            int ax1 = Math.Min((int)MathF.Ceiling(dr), cb.Right);
            int ay1 = Math.Min((int)MathF.Ceiling(db), cb.Bottom);
            if (ax1 <= ax0 || ay1 <= ay0) return;

            var solid = GradientLuts.Premultiply(paint.Color);
            if (_state.Opacity < 1f) solid *= _state.Opacity;
            if (solid.W <= 0f) return;

            ref var dst = ref _graph.ReserveZeroed(out int idx);
            dst.Bounds = new Vector4(ax0, ay0, ax1, ay1);
            dst.Shape = new Vector4(dl, dt, dr, db);
            dst.Color = solid;
            dst.Kinds.Shape = QuadShape.Rect;
            dst.Kinds.Paint = QuadPaint.Solid;
            if (clip.ShapeIndex >= 0) dst.Clip.W = clip.ShapeIndex + 1;

            var areaFast = new PixelRect(ax0, ay0, ax1 - ax0, ay1 - ay0);
            _instancePixels += (long)areaFast.Width * areaFast.Height;
            var pipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
            var ops = _target.Ops;
            if (ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                && tail.Last == idx - 1
                && tail.CopyOp is null
                && tail.Pipeline == pipeline
                && tail.Blend == GpuBlendState.PremultipliedOver
                && tail.Coverage.IsEmpty
                && tail.Lut.IsEmpty
                && tail.Clip is null)
            {
                _graph.AppendContiguousToDrawOp(tail, idx, areaFast);
                return;
            }
            if (TryMergeLookback(ops, idx, areaFast, default, default, null, GpuBlendState.PremultipliedOver, pipeline))
                return;
            ops.Add(_graph.RentDrawOp(idx, 1, default, default, null, GpuBlendState.PremultipliedOver, null, pipeline, areaFast));
            return;
        }

        var dev = rect.TransformBounds(ctm);
        if (!aa) dev = Rect.FromLTRB(MathF.Round(dev.Left), MathF.Round(dev.Top), MathF.Round(dev.Right), MathF.Round(dev.Bottom));
        var area = PixelRect.RoundOut(dev).Intersect(clip.Bounds);
        if (area.IsEmpty) return;
        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return;
        q.Bounds = Box(area);
        q.Shape = Box(dev);
        q.Kinds.Shape = QuadShape.Rect;
        Emit(ref q, default, lut, mode, clip);
    }

    /// <summary>变换是否为正缩放 + 平移（解析形状快速路径的前提：角的顺序不变）。</summary>
    static bool IsPositiveScaleTranslate(in Matrix3x2 m) => m.M12 == 0 && m.M21 == 0 && m.M11 > 0 && m.M22 > 0;

    PathBuilder? _polylineScratch;

    void FillEllipse(Rect rect, in PaintData paint, object? brush, bool aa)
    {
        if (IsPositiveScaleTranslate(_state.Ctm))
            FillRoundRect(RoundRect.FromEllipse(rect), paint, brush, aa);
        else
            FillPath(VectorPath.FromEllipse(rect), paint, brush, aa);
    }

    void FillRoundRect(in RoundRect shape, in PaintData paint, object? brush, bool aa)
    {
        var ctm = _state.Ctm;
        if (!IsPositiveScaleTranslate(ctm))
        {
            FillPath(VectorPath.FromRoundRect(shape), paint, brush, aa);
            return;
        }
        var clip = _state.Clip;
        if (clip.IsEmpty) return;

        float sx = ctm.M11, sy = ctm.M22, tx = ctm.M31, ty = ctm.M32;
        var r = shape.Rect;
        float dl = r.Left * sx + tx;
        float dt = r.Top * sy + ty;
        float dr = r.Right * sx + tx;
        float db = r.Bottom * sy + ty;
        var cb = clip.Bounds;
        int ax0 = Math.Max((int)MathF.Floor(dl), cb.X);
        int ay0 = Math.Max((int)MathF.Floor(dt), cb.Y);
        int ax1 = Math.Min((int)MathF.Ceiling(dr), cb.Right);
        int ay1 = Math.Min((int)MathF.Ceiling(db), cb.Bottom);
        if (ax1 <= ax0 || ay1 <= ay0) return;

        // 快路径：纯色 SrcOver 正缩放平移圆角矩形（卡片、按钮、输入框、标签、弹窗背景），
        // 跳过 4 角矩阵变换、176B 栈拷贝、通用 SetPaint 与全窗回看扫描，直接就地写入并紧邻追加到尾批。
        if (brush is null && paint.BlendMode == BlendMode.SrcOver
            && !clip.HasMask && _cachedBackdropTarget is null)
        {
            var solid = GradientLuts.Premultiply(paint.Color);
            if (_state.Opacity < 1f) solid *= _state.Opacity;
            if (solid.W <= 0f) return;

            ref var dst = ref _graph.ReserveZeroed(out int idx);
            dst.Bounds = new Vector4(ax0, ay0, ax1, ay1);
            dst.Shape = new Vector4(dl, dt, dr, db);
            dst.RadiiX = new Vector4(shape.TopLeft.Width, shape.TopRight.Width, shape.BottomRight.Width, shape.BottomLeft.Width) * sx;
            dst.RadiiY = new Vector4(shape.TopLeft.Height, shape.TopRight.Height, shape.BottomRight.Height, shape.BottomLeft.Height) * sy;
            dst.Color = solid;
            dst.Kinds.Shape = QuadShape.RoundRect;
            dst.Kinds.Paint = aa ? QuadPaint.Solid : (QuadPaint.Solid | QuadPaint.Aliased);
            if (clip.ShapeIndex >= 0) dst.Clip.W = clip.ShapeIndex + 1;

            var areaFast = new PixelRect(ax0, ay0, ax1 - ax0, ay1 - ay0);
            _instancePixels += (long)areaFast.Width * areaFast.Height;
            var pipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
            var ops = _target.Ops;
            if (ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                && tail.Last == idx - 1
                && tail.CopyOp is null
                && tail.Pipeline == pipeline
                && tail.Blend == GpuBlendState.PremultipliedOver
                && tail.Coverage.IsEmpty
                && tail.Lut.IsEmpty
                && tail.Clip is null)
            {
                _graph.AppendContiguousToDrawOp(tail, idx, areaFast);
                return;
            }
            if (TryMergeLookback(ops, idx, areaFast, default, default, null, GpuBlendState.PremultipliedOver, pipeline))
                return;
            ops.Add(_graph.RentDrawOp(idx, 1, default, default, null, GpuBlendState.PremultipliedOver, null, pipeline, areaFast));
            return;
        }

        var area = new PixelRect(ax0, ay0, ax1 - ax0, ay1 - ay0);
        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return;
        q.Bounds = Box(area);
        q.Shape = new Vector4(dl, dt, dr, db);
        SetRadii(ref q, shape, sx, sy);
        q.Kinds.Shape = QuadShape.RoundRect;
        if (!aa) q.Kinds.Paint |= QuadPaint.Aliased;
        Emit(ref q, default, lut, mode, clip);
    }

    static void SetRadii(ref GpuQuadInstance q, in RoundRect s, float sx, float sy)
    {
        q.RadiiX = new Vector4(s.TopLeft.Width, s.TopRight.Width, s.BottomRight.Width, s.BottomLeft.Width) * sx;
        q.RadiiY = new Vector4(s.TopLeft.Height, s.TopRight.Height, s.BottomRight.Height, s.BottomLeft.Height) * sy;
    }

    /// <summary>
    /// 矩形描边：正缩放 + 平移、无虚线、斜接（且斜接上限允许直角）、线宽小于矩形边长时是精确的「外矩形 − 内矩形」；
    /// 其余情况与软件后端一样展开为路径。
    /// </summary>
    void StrokeRect(Rect rect, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        var ctm = _state.Ctm;
        if (IsPositiveScaleTranslate(ctm) && stroke.Dashes is null && stroke.Join == StrokeJoin.Miter && stroke.MiterLimit >= 1.5f
            && stroke.Width > 0 && stroke.Width < rect.Width && stroke.Width < rect.Height)
        {
            float hw = stroke.Width * 0.5f;
            EmitRing(rect.Inflate(hw), rect.Inflate(-hw), default, default, paint, brush, aa);
            return;
        }
        var path = VectorPath.FromRect(rect);
        if (IsPositiveScaleTranslate(ctm) && TryStrokeHollowStrips(path, rect, default, default, paint, brush, stroke, aa)) return;
        StrokePath(path, paint, brush, stroke, aa);
    }

    /// <summary>
    /// 圆角矩形描边：均匀缩放、无虚线、圆角（各角水平与垂直半径相等）、线宽小于边长时是「外圈 − 内圈」，外圈半径 r + w/2、
    /// 内圈 max(r − w/2, 0)；直角处要求斜接。其余情况展开为路径。
    /// </summary>
    void StrokeRoundRect(in RoundRect shape, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        var ctm = _state.Ctm;
        var r = shape.Rect;
        if (IsPositiveScaleTranslate(ctm) && ctm.M11 == ctm.M22 && stroke.Dashes is null
            && stroke.Width > 0 && stroke.Width < r.Width && stroke.Width < r.Height
            && IsCircular(shape, out bool hasSharpCorner)
            && (!hasSharpCorner || stroke.Join == StrokeJoin.Miter && stroke.MiterLimit >= 1.5f))
        {
            float hw = stroke.Width * 0.5f;
            static float Grow(float v, float d) => v > 0 ? v + d : 0;
            var outerR = new Vector4(Grow(shape.TopLeft.Width, hw), Grow(shape.TopRight.Width, hw), Grow(shape.BottomRight.Width, hw), Grow(shape.BottomLeft.Width, hw));
            EmitRing(r.Inflate(hw), r.Inflate(-hw), outerR, outerR, paint, brush, aa);
            return;
        }
        var path = VectorPath.FromRoundRect(shape);
        if (IsPositiveScaleTranslate(ctm))
        {
            var rx = new Vector4(shape.TopLeft.Width, shape.TopRight.Width, shape.BottomRight.Width, shape.BottomLeft.Width) * ctm.M11;
            var ry = new Vector4(shape.TopLeft.Height, shape.TopRight.Height, shape.BottomRight.Height, shape.BottomLeft.Height) * ctm.M22;
            if (TryStrokeHollowStrips(path, r, rx, ry, paint, brush, stroke, aa)) return;
        }
        StrokePath(path, paint, brush, stroke, aa);
    }

    static bool IsCircular(in RoundRect s, out bool hasSharpCorner)
    {
        hasSharpCorner = s.TopLeft.Width == 0 || s.TopRight.Width == 0 || s.BottomRight.Width == 0 || s.BottomLeft.Width == 0;
        return s.TopLeft.Width == s.TopLeft.Height && s.TopRight.Width == s.TopRight.Height
            && s.BottomRight.Width == s.BottomRight.Height && s.BottomLeft.Width == s.BottomLeft.Height;
    }

    /// <summary>外圈（局部坐标，半径同样是局部坐标）减内圈；内圈半径由着色器按线宽推出。</summary>
    void EmitRing(Rect outer, Rect inner, Vector4 radiiX, Vector4 radiiY, in PaintData paint, object? brush, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return;
        var ctm = _state.Ctm;
        float sx = ctm.M11, sy = ctm.M22, tx = ctm.M31, ty = ctm.M32;
        float ol = outer.Left * sx + tx, ot = outer.Top * sy + ty, or = outer.Right * sx + tx, ob = outer.Bottom * sy + ty;
        var cb = clip.Bounds;
        int ax0 = Math.Max((int)MathF.Floor(ol), cb.X);
        int ay0 = Math.Max((int)MathF.Floor(ot), cb.Y);
        int ax1 = Math.Min((int)MathF.Ceiling(or), cb.Right);
        int ay1 = Math.Min((int)MathF.Ceiling(ob), cb.Bottom);
        if (ax1 <= ax0 || ay1 <= ay0) return;

        float il = inner.Left * sx + tx, it = inner.Top * sy + ty, ir = inner.Right * sx + tx, ib = inner.Bottom * sy + ty;
        var area = new PixelRect(ax0, ay0, ax1 - ax0, ay1 - ay0);
        var devInner = Rect.FromLTRB(il, it, ir, ib);
        var rx = radiiX * sx;
        var ry = radiiY * sy;

        // 快路径：纯色 SrcOver 无掩码且无需拆条带时直接就地写入实例槽，跳过 176B 栈拷贝与通用 SetPaint/Emit。
        if (brush is null && paint.BlendMode == BlendMode.SrcOver
            && !clip.HasMask && _cachedBackdropTarget is null)
        {
            var solid = GradientLuts.Premultiply(paint.Color);
            if (_state.Opacity < 1f) solid *= _state.Opacity;
            if (solid.W <= 0f) return;

            float lw = il - ol, lh = it - ot;
            var irx = Vector4.Max(rx - new Vector4(lw), Vector4.Zero);
            var iry = Vector4.Max(ry - new Vector4(lh), Vector4.Zero);
            int holeL = (int)MathF.Ceiling(il + MathF.Max(irx.X, irx.W)) + 1;
            int holeR = (int)MathF.Floor(ir - MathF.Max(irx.Y, irx.Z)) - 1;
            int holeT = (int)MathF.Ceiling(it + MathF.Max(iry.X, iry.Y)) + 1;
            int holeB = (int)MathF.Floor(ib - MathF.Max(iry.Z, iry.W)) - 1;
            bool hasLargeHole = false;
            if (holeR > holeL && holeB > holeT)
            {
                int hl = Math.Max(holeL, ax0), ht = Math.Max(holeT, ay0);
                int hr = Math.Min(holeR, ax1), hb = Math.Min(holeB, ay1);
                if (hr > hl && hb > ht && (long)(hr - hl) * (hb - ht) >= 4096)
                    hasLargeHole = true;
            }
            if (!hasLargeHole)
            {
                ref var dst = ref _graph.ReserveZeroed(out int idx);
                dst.Bounds = new Vector4(ax0, ay0, ax1, ay1);
                dst.Shape = new Vector4(ol, ot, or, ob);
                dst.Texture = new Vector4(il, it, ir, ib);
                dst.RadiiX = rx;
                dst.RadiiY = ry;
                dst.Color = solid;
                dst.Kinds.Shape = QuadShape.Ring;
                dst.Kinds.Paint = aa ? QuadPaint.Solid : (QuadPaint.Solid | QuadPaint.Aliased);
                if (clip.ShapeIndex >= 0) dst.Clip.W = clip.ShapeIndex + 1;

                _instancePixels += (long)area.Width * area.Height;
                var pipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
                var ops = _target.Ops;
                if (ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                    && tail.Last == idx - 1
                    && tail.CopyOp is null
                    && tail.Pipeline == pipeline
                    && tail.Blend == GpuBlendState.PremultipliedOver
                    && tail.Coverage.IsEmpty
                    && tail.Lut.IsEmpty
                    && tail.Clip is null)
                {
                    _graph.AppendContiguousToDrawOp(tail, idx, area);
                    return;
                }
                if (TryMergeLookback(ops, idx, area, default, default, null, GpuBlendState.PremultipliedOver, pipeline))
                    return;
                ops.Add(_graph.RentDrawOp(idx, 1, default, default, null, GpuBlendState.PremultipliedOver, null, pipeline, area));
                return;
            }
        }

        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return;
        q.Shape = new Vector4(ol, ot, or, ob);
        q.Texture = new Vector4(il, it, ir, ib);
        q.RadiiX = rx;
        q.RadiiY = ry;
        q.Kinds.Shape = QuadShape.Ring;
        if (!aa) q.Kinds.Paint |= QuadPaint.Aliased;
        if (mode == BlendMode.SrcOver)
        {
            float lw = il - ol, lh = it - ot;
            var irx = Vector4.Max(rx - new Vector4(lw), Vector4.Zero);
            var iry = Vector4.Max(ry - new Vector4(lh), Vector4.Zero);
            if (TryEmitHollowStrips(ref q, area, devInner, irx, iry, lut, mode, clip)) return;
        }
        q.Bounds = Box(area);
        Emit(ref q, default, lut, mode, clip);
    }

    /// <summary>
    /// 跳过保证覆盖率为 0 的矩形核心（圆环内部或外阴影被原盒完全盖住的区域），把实例拆成至多 4 条互不重叠的边缘条带。
    /// 4 条带共享同一管线与纹理绑定，自动合入同一绘制调用，片元输出逐位相同。
    /// </summary>
    bool TryEmitHollowStrips(ref GpuQuadInstance q, PixelRect area, Rect coreRect, Vector4 coreRx, Vector4 coreRy,
        LutSource lut, BlendMode mode, ClipInfo clip, CoverageSource coverage = default)
    {
        int holeL = (int)MathF.Ceiling(coreRect.Left + MathF.Max(coreRx.X, coreRx.W)) + 1;
        int holeR = (int)MathF.Floor(coreRect.Right - MathF.Max(coreRx.Y, coreRx.Z)) - 1;
        int holeT = (int)MathF.Ceiling(coreRect.Top + MathF.Max(coreRy.X, coreRy.Y)) + 1;
        int holeB = (int)MathF.Floor(coreRect.Bottom - MathF.Max(coreRy.Z, coreRy.W)) - 1;
        if (holeR <= holeL || holeB <= holeT) return false;
        var hole = PixelRect.FromLTRB(holeL, holeT, holeR, holeB).Intersect(area);
        if (hole.IsEmpty || (long)hole.Width * hole.Height < 4096) return false;
        if (hole.Y > area.Y)
        {
            q.Bounds = Box(PixelRect.FromLTRB(area.X, area.Y, area.Right, hole.Y));
            Emit(ref q, coverage, lut, mode, clip);
        }
        if (area.Bottom > hole.Bottom)
        {
            q.Bounds = Box(PixelRect.FromLTRB(area.X, hole.Bottom, area.Right, area.Bottom));
            Emit(ref q, coverage, lut, mode, clip);
        }
        if (hole.X > area.X)
        {
            q.Bounds = Box(PixelRect.FromLTRB(area.X, hole.Y, hole.X, hole.Bottom));
            Emit(ref q, coverage, lut, mode, clip);
        }
        if (area.Right > hole.Right)
        {
            q.Bounds = Box(PixelRect.FromLTRB(hole.Right, hole.Y, area.Right, hole.Bottom));
            Emit(ref q, coverage, lut, mode, clip);
        }
        return true;
    }

    CircleUnionGeometry? _circleUnion;

    void DrawSegment(LineSegment line, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        if (TryEmitBoxLine(line.P0, line.P1, paint, brush, stroke, aa)) return;
        if (TryEmitCapsuleLine(line.P0, line.P1, paint, brush, stroke, aa)) return;
        var builder = _polylineScratch ??= new PathBuilder();
        builder.Clear().MoveTo(line.P0).LineTo(line.P1);
        builder.FillRule = FillRule.NonZero;
        StrokePath(builder.ToPathShared(), paint, brush, stroke, aa);
    }

    /// <summary>轴对齐平头/方头直线段直接作为解析 <see cref="QuadShape.Rect"/> 发射，避免退回 CPU 路径光栅化与掩码分配。</summary>
    bool TryEmitBoxLine(Point p0, Point p1, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        if (!aa || stroke.Dashes is not null || stroke.Cap == StrokeCap.Round || !(stroke.Width > 0f)) return false;
        bool horiz = p0.Y == p1.Y;
        bool vert = p0.X == p1.X;
        if (!horiz && !vert) return false;
        if (horiz && vert)
        {
            if (stroke.Cap == StrokeCap.Butt) return true;
        }
        var ctm = _state.Ctm;
        if (!IsPositiveScaleTranslate(ctm)) return false;
        float half = stroke.Width * 0.5f;
        float ext = stroke.Cap == StrokeCap.Square ? half : 0f;
        Rect r = horiz
            ? Rect.FromLTRB(MathF.Min(p0.X, p1.X) - ext, p0.Y - half, MathF.Max(p0.X, p1.X) + ext, p0.Y + half)
            : Rect.FromLTRB(p0.X - half, MathF.Min(p0.Y, p1.Y) - ext, p0.X + half, MathF.Max(p0.Y, p1.Y) + ext);
        FillRect(r, paint, brush, aa);
        return true;
    }

    void FillPath(VectorPath path, in PaintData paint, object? brush, bool aa, float edgeExponent = 1f)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty || path.IsEmpty) return;
        var ctm = _state.Ctm;
        // 控制点包围盒是曲线的保守范围：掩码按它分配，命中缓存时无需展平
        var area = PixelRect.RoundOut(path.Bounds.TransformBounds(ctm)).Intersect(clip.Bounds);
        if (area.IsEmpty) return;
        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return;

        if (PathMask(path, null, ctm, area, aa, out var slot, edgeExponent)) EmitMask(ref q, slot, area.X, area.Y, area, lut, mode);
    }

    /// <summary>
    /// 跳过虚线/点线矩形或圆角矩形描边保证为空的内部核心，按至多 4 条薄边缘条带光栅化，并将超过图集页尺寸的细长条带
    /// 切分为不超过 <see cref="MaskAtlas.PageSize"/> 的块：避免大虚线框退回每帧分配销毁的临时专用页，使其 100% 驻留常规图集并跨帧命中缓存。
    /// </summary>
    bool TryStrokeHollowStrips(VectorPath path, Rect localRect, Vector4 radiiX, Vector4 radiiY, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return true;
        var ctm = _state.Ctm;
        if (ctm.MaxScale() <= 0) return true;
        var area = PixelRect.RoundOut(localRect.Inflate(stroke.Outset).TransformBounds(ctm)).Intersect(clip.Bounds);
        if (area.IsEmpty) return true;

        var dev = localRect.TransformBounds(ctm);
        float outX = stroke.Outset * ctm.M11;
        float outY = stroke.Outset * ctm.M22;
        int holeL = (int)MathF.Ceiling(dev.Left + MathF.Max(radiiX.X, radiiX.W) + outX) + 1;
        int holeR = (int)MathF.Floor(dev.Right - MathF.Max(radiiX.Y, radiiX.Z) - outX) - 1;
        int holeT = (int)MathF.Ceiling(dev.Top + MathF.Max(radiiY.X, radiiY.Y) + outY) + 1;
        int holeB = (int)MathF.Floor(dev.Bottom - MathF.Max(radiiY.Z, radiiY.W) - outY) - 1;
        if (holeR <= holeL || holeB <= holeT) return false;
        var hole = PixelRect.FromLTRB(holeL, holeT, holeR, holeB).Intersect(area);
        if (hole.IsEmpty || (long)hole.Width * hole.Height < 16384) return false;

        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return true;

        if (hole.Y > area.Y)
            EmitTiledPathMask(ref q, path, stroke, ctm, PixelRect.FromLTRB(area.X, area.Y, area.Right, hole.Y), aa, lut, mode);
        if (area.Bottom > hole.Bottom)
            EmitTiledPathMask(ref q, path, stroke, ctm, PixelRect.FromLTRB(area.X, hole.Bottom, area.Right, area.Bottom), aa, lut, mode);
        if (hole.X > area.X)
            EmitTiledPathMask(ref q, path, stroke, ctm, PixelRect.FromLTRB(area.X, hole.Y, hole.X, hole.Bottom), aa, lut, mode);
        if (area.Right > hole.Right)
            EmitTiledPathMask(ref q, path, stroke, ctm, PixelRect.FromLTRB(hole.Right, hole.Y, area.Right, hole.Bottom), aa, lut, mode);
        return true;
    }

    void EmitTiledPathMask(ref GpuQuadInstance q, VectorPath path, Stroke stroke, in Matrix3x2 ctm, PixelRect strip, bool aa, LutSource lut, BlendMode mode)
    {
        int max = _atlas.PageSize;
        for (int y = strip.Y; y < strip.Bottom; y += max)
        {
            int h = Math.Min(max, strip.Bottom - y);
            for (int x = strip.X; x < strip.Right; x += max)
            {
                int w = Math.Min(max, strip.Right - x);
                var tile = new PixelRect(x, y, w, h);
                if (PathMask(path, stroke, ctm, tile, aa, out var slot))
                    EmitMask(ref q, slot, tile.X, tile.Y, tile, lut, mode);
            }
        }
    }

    bool TryEmitCapsuleLine(Point p0, Point p1, in PaintData paint, object? brush, Stroke stroke, bool aa)
    {
        if (!_supportsCapsuleQuad || stroke.Dashes is not null || !(stroke.Width > 0f))
            return false;
        float capKind = stroke.Cap switch
        {
            StrokeCap.Round => 0f,
            StrokeCap.Butt when _supportsSegmentCapQuad => 1f,
            StrokeCap.Square when _supportsSegmentCapQuad => 2f,
            _ => -1f,
        };
        if (capKind < 0f) return false;
        var ctm = _state.Ctm;
        if (!IsPositiveScaleTranslate(ctm) || MathF.Abs(ctm.M11 - ctm.M22) > 1e-4f) return false;
        var clip = _state.Clip;
        if (clip.IsEmpty) return true;
        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return true;

        float scale = ctm.M11;
        float radius = stroke.Width * 0.5f * scale;
        // 方头端点在 45° 斜线处向两侧外扩 √2 · radius，按保守包围盒留足余量
        float margin = (capKind > 1.5f ? radius * 1.4142136f : radius) + 1.5f;
        float ax = p0.X * scale + ctm.M31, ay = p0.Y * scale + ctm.M32;
        float bx = p1.X * scale + ctm.M31, by = p1.Y * scale + ctm.M32;
        var segRect = PixelRect.RoundOut(new Rect(
            MathF.Min(ax, bx) - margin, MathF.Min(ay, by) - margin,
            MathF.Abs(bx - ax) + margin * 2f, MathF.Abs(by - ay) + margin * 2f));
        var clipped = segRect.Intersect(clip.Bounds);
        if (clipped.IsEmpty) return true;

        q.Bounds = Box(clipped);
        q.Shape = new Vector4(ax, ay, bx, by);
        q.Extra = new Vector4(radius, clipped == segRect ? 0f : 1f, capKind, 0f);
        q.Kinds.Shape = QuadShape.Capsule;
        if (!aa) q.Kinds.Paint |= QuadPaint.Aliased;
        Emit(ref q, default, lut, mode, clip);
        return true;
    }

    bool TryEmitCapsuleStroke(VectorPath? path, in PaintData paint, object? brush, Stroke stroke, bool aa,
        scoped ReadOnlySpan<Point> knots = default, Rect curveBounds = default)
    {
        if (!_supportsCapsuleQuad || stroke.Dashes is not null
            || stroke.Cap != StrokeCap.Round || stroke.Join != StrokeJoin.Round || !(stroke.Width > 0f))
            return false;

        var ctm = _state.Ctm;
        if (!IsPositiveScaleTranslate(ctm) || MathF.Abs(ctm.M11 - ctm.M22) > 1e-4f) return false;
        var clip = _state.Clip;
        if (clip.IsEmpty) return true;

        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return true;

        // 仅非抗锯齿的不透明纯色 SrcOver 描边可逐段直接绘制到目标而不产生边缘重叠变粗；
        // 抗锯齿描边在相邻胶囊接头处存在半透明边缘覆盖，直接 SrcOver 会产生 2c - c² 周期性加粗（#257），
        // 需要先折叠严格共线顶点（单段直画零离屏开销），多段时统一经 R8Unorm 硬件 Max 混合求无重叠覆盖率。
        bool canDirectMultiSegment = !aa
            && (brush is null || brush is SolidColorBrush)
            && mode == BlendMode.SrcOver
            && q.Color.W >= 1f;

        float scale = ctm.M11;
        float tx = ctm.M31, ty = ctm.M32;
        float radius = stroke.Width * 0.5f * scale;
        float margin = radius + 1.5f;
        var area = PixelRect.RoundOut((path?.Bounds ?? curveBounds).Inflate(stroke.Outset).TransformBounds(ctm)).Intersect(clip.Bounds);
        if (area.IsEmpty) return true;

        bool preferAtlasMask = !canDirectMultiSegment && ShouldPreferPathMaskForMultiSegmentStroke(path, area, knots.Length);
        float tol = Flattener.DefaultTolerance / scale;
        CachedPolylines? cachedPolylines = null;
        if (path is not null && !path.IsShared && path.Verbs.Length <= MaxCacheablePathVerbs && scale > 0f && scale < 1024f)
        {
            int scaleBucket = Math.Max(1, (int)MathF.Round(scale * 64f));
            var cacheKey = new CapsulePolylineKey(path, scaleBucket);
            if (_capsulePolylineCache.TryGetValue(cacheKey, out cachedPolylines))
            {
                cachedPolylines.LastUsed = _frame;
            }
            else
            {
                float cacheTol = Flattener.DefaultTolerance / (scaleBucket / 64f);
                Flattener.FlattenToPolylines(path, cacheTol, null, _polylinePool);
                CollapseCollinearPolylines(_polylinePool);
                // 小尺寸多段路径即将回退到 PathMask（写入 PathMaskCache），不写入 _capsulePolylineCache 以免多余分配与挤占 256 槽位
                if (!preferAtlasMask || CountPolylineSegments(_polylinePool) <= 1)
                    cachedPolylines = TryCacheFlattenedPolylines(cacheKey, _polylinePool);
            }
        }
        else if (path is not null)
        {
            var cull = RasterContext.LocalCull(area, ctm, stroke);
            Flattener.FlattenToPolylines(path, tol, cull, _polylinePool);
            CollapseCollinearPolylines(_polylinePool);
        }
        else
        {
            var cull = RasterContext.LocalCull(area, ctm, stroke);
            _polylinePool.Clear();
            Flattener.FlattenCurve(knots, tol, cull, _polylinePool.Rent().Points);
            CollapseCollinearPolylines(_polylinePool);
        }

        if (canDirectMultiSegment)
        {
            bool allowFastBatch = !clip.HasMask && _cachedBackdropTarget is null && mode == BlendMode.SrcOver;
            q.Kinds.Shape = QuadShape.Capsule;
            q.Kinds.Paint |= QuadPaint.Aliased;

            int clipShapeW = clip.ShapeIndex >= 0 ? clip.ShapeIndex + 1 : 0;
            if (allowFastBatch && clipShapeW != 0) q.Clip.W = clipShapeW;
            DrawFrameOp? batchOp = null;
            var ops = _target.Ops;

            if (cachedPolylines is not null)
            {
                var allPts = cachedPolylines.Points;
                var runs = cachedPolylines.Runs;
                for (int ri = 0; ri < runs.Length; ri++)
                {
                    var run = runs[ri];
                    int n = run.Count;
                    if (n == 0) continue;
                    int start = run.Start;
                    if (n == 1)
                    {
                        float ax = allPts[start].X * scale + tx, ay = allPts[start].Y * scale + ty;
                        EmitCapsuleSegment(ref q, ax, ay, ax, ay, radius, margin, clip, lut, mode, allowFastBatch, ops, ref batchOp);
                        continue;
                    }
                    int segCount = run.Closed ? n : n - 1;
                    for (int i = 0; i < segCount; i++)
                    {
                        var p0 = allPts[start + i];
                        var p1 = allPts[start + ((i + 1) % n)];
                        float ax = p0.X * scale + tx, ay = p0.Y * scale + ty;
                        float bx = p1.X * scale + tx, by = p1.Y * scale + ty;
                        EmitCapsuleSegment(ref q, ax, ay, bx, by, radius, margin, clip, lut, mode, allowFastBatch, ops, ref batchOp);
                    }
                }
                return true;
            }

            for (int pi = 0; pi < _polylinePool.Count; pi++)
            {
                var pts = _polylinePool[pi].Points;
                int n = pts.Count;
                if (n == 0) continue;
                if (n == 1)
                {
                    float ax = pts[0].X * scale + tx, ay = pts[0].Y * scale + ty;
                    EmitCapsuleSegment(ref q, ax, ay, ax, ay, radius, margin, clip, lut, mode, allowFastBatch, ops, ref batchOp);
                    continue;
                }
                int segCount = _polylinePool[pi].Closed ? n : n - 1;
                for (int i = 0; i < segCount; i++)
                {
                    var p0 = pts[i];
                    var p1 = pts[(i + 1) % n];
                    float ax = p0.X * scale + tx, ay = p0.Y * scale + ty;
                    float bx = p1.X * scale + tx, by = p1.Y * scale + ty;
                    EmitCapsuleSegment(ref q, ax, ay, bx, by, radius, margin, clip, lut, mode, allowFastBatch, ops, ref batchOp);
                }
            }
            return true;
        }

        if (cachedPolylines is not null)
        {
            if (cachedPolylines.TotalSegments == 0) return true;
            if (cachedPolylines.TotalSegments > 1 && preferAtlasMask)
                return false;
            CopyCachedPolylinesToPool(cachedPolylines, _polylinePool);
        }
        else if (preferAtlasMask && CountPolylineSegments(_polylinePool) > 1)
        {
            return false;
        }

        // 半透明 / 渐变 / 非 SrcOver 混合的多段圆端描边：先用硬件 Max 混合把各胶囊段的无重叠联合覆盖率
        // 渲染到离屏 R8Unorm 图层，再以 QuadShape.Mask 一次合成到当前目标（杜绝接头双重混合发亮，零 CPU 光栅化）。
        int totalSegs = 0;
        float singleAx = 0f, singleAy = 0f, singleBx = 0f, singleBy = 0f;
        PixelRect tightRect = default;
        for (int pi = 0; pi < _polylinePool.Count; pi++)
        {
            var pts = _polylinePool[pi].Points;
            int n = pts.Count;
            if (n == 0) continue;
            if (n == 1)
            {
                float ax = pts[0].X * scale + tx, ay = pts[0].Y * scale + ty;
                var clipped = CapsuleSegRect(ax, ay, ax, ay, margin).Intersect(clip.Bounds);
                if (clipped.IsEmpty) continue;
                tightRect = tightRect.IsEmpty ? clipped : tightRect.Union(clipped);
                if (totalSegs == 0) { singleAx = ax; singleAy = ay; singleBx = ax; singleBy = ay; }
                totalSegs++;
                continue;
            }
            int segCount = _polylinePool[pi].Closed ? n : n - 1;
            for (int i = 0; i < segCount; i++)
            {
                var p0 = pts[i];
                var p1 = pts[(i + 1) % n];
                float ax = p0.X * scale + tx, ay = p0.Y * scale + ty;
                float bx = p1.X * scale + tx, by = p1.Y * scale + ty;
                var clipped = CapsuleSegRect(ax, ay, bx, by, margin).Intersect(clip.Bounds);
                if (clipped.IsEmpty) continue;
                tightRect = tightRect.IsEmpty ? clipped : tightRect.Union(clipped);
                if (totalSegs == 0) { singleAx = ax; singleAy = ay; singleBx = bx; singleBy = by; }
                totalSegs++;
            }
        }
        if (totalSegs == 0 || tightRect.IsEmpty) return true;

        // 单段不存在接头重叠：直接绘制到当前目标，零离屏开销
        if (totalSegs == 1)
        {
            var segRect = CapsuleSegRect(singleAx, singleAy, singleBx, singleBy, margin);
            q.Bounds = Box(tightRect);
            q.Shape = new Vector4(singleAx, singleAy, singleBx, singleBy);
            q.Extra = new Vector4(radius, tightRect == segRect ? 0f : 1f, 0f, 0f);
            q.Kinds.Shape = QuadShape.Capsule;
            if (!aa) q.Kinds.Paint |= QuadPaint.Aliased;
            Emit(ref q, default, lut, mode, clip);
            return true;
        }

        if (preferAtlasMask) return false;

        if (!_supportsMaxBlend || _layerDepth >= MaxLayerDepth || !FitsTexture(tightRect)) return false;

        var layer = _graph.RentTarget(tightRect);
        layer.Format = GpuTextureFormat.R8Unorm;
        _graph.Layers.Add(layer);

        if (_supportsCapsuleRuns && aa && totalSegs >= 16 && totalSegs <= MaxInstancesPerFrame - _graph.TotalInstanceCount)
        {
            var dst = _graph.BeginCapsules(totalSegs, Box(tightRect), Vector4.One, new Vector4(radius, 0f, 0f, 0f));
            int written = 0;
            PixelRect runBounds = default;
            for (int pi = 0; pi < _polylinePool.Count; pi++)
            {
                var pts = _polylinePool[pi].Points;
                int n = pts.Count;
                if (n == 0) continue;
                if (n == 1)
                {
                    float ax = pts[0].X * scale + tx, ay = pts[0].Y * scale + ty;
                    var clipped = CapsuleSegRect(ax, ay, ax, ay, margin).Intersect(tightRect);
                    if (clipped.IsEmpty) continue;
                    dst[written++] = new Vector4(ax, ay, ax, ay);
                    runBounds = written == 1 ? clipped : runBounds.Union(clipped);
                    _instancePixels += (long)clipped.Width * clipped.Height;
                    continue;
                }
                int segCount = _polylinePool[pi].Closed ? n : n - 1;
                for (int i = 0; i < segCount; i++)
                {
                    var p0 = pts[i];
                    var p1 = pts[(i + 1) % n];
                    float ax = p0.X * scale + tx, ay = p0.Y * scale + ty;
                    float bx = p1.X * scale + tx, by = p1.Y * scale + ty;
                    var clipped = CapsuleSegRect(ax, ay, bx, by, margin).Intersect(tightRect);
                    if (clipped.IsEmpty) continue;
                    dst[written++] = new Vector4(ax, ay, bx, by);
                    runBounds = written == 1 ? clipped : runBounds.Union(clipped);
                    _instancePixels += (long)clipped.Width * clipped.Height;
                }
            }
            if (written > 0)
                layer.Ops.Add(_graph.EndCapsules(written, runBounds, GpuBlendState.Max));
        }
        else
        {
            var cq = new GpuQuadInstance
            {
                Color = Vector4.One,
                Extra = new Vector4(radius, 0f, 0f, 0f),
                Kinds = new QuadKinds
                {
                    Shape = QuadShape.Capsule,
                    Paint = aa ? QuadPaint.Solid : (QuadPaint.Solid | QuadPaint.Aliased),
                },
            };
            var covPipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
            DrawFrameOp? covBatch = null;
            for (int pi = 0; pi < _polylinePool.Count; pi++)
            {
                var pts = _polylinePool[pi].Points;
                int n = pts.Count;
                if (n == 0) continue;
                if (n == 1)
                {
                    float ax = pts[0].X * scale + tx, ay = pts[0].Y * scale + ty;
                    AppendCoverageCapsule(layer, ref cq, ax, ay, ax, ay, margin, tightRect, covPipeline, ref covBatch);
                    continue;
                }
                int segCount = _polylinePool[pi].Closed ? n : n - 1;
                for (int i = 0; i < segCount; i++)
                {
                    var p0 = pts[i];
                    var p1 = pts[(i + 1) % n];
                    float ax = p0.X * scale + tx, ay = p0.Y * scale + ty;
                    float bx = p1.X * scale + tx, by = p1.Y * scale + ty;
                    AppendCoverageCapsule(layer, ref cq, ax, ay, bx, by, margin, tightRect, covPipeline, ref covBatch);
                }
            }
        }

        _target.Ops.Add(_graph.RentRenderLayerOp(layer));
        _dstOp = null;

        q.Bounds = Box(tightRect);
        q.Texture = new Vector4(-tightRect.X, -tightRect.Y, 0f, 0f);
        q.Kinds.Shape = QuadShape.Mask;
        Emit(ref q, layer, lut, mode, clip);
        return true;
    }

    /// <summary>折叠折线中相邻重复点与严格同向共线的中间顶点，减少胶囊段数并避免冗余直线切分。</summary>
    static void CollapseCollinearPolylines(PolylinePool pool)
    {
        for (int pi = 0; pi < pool.Count; pi++)
        {
            var pts = pool[pi].Points;
            int n = pts.Count;
            if (n <= 2) continue;
            int write = 1;
            for (int i = 1; i < n; i++)
            {
                var c = pts[i];
                var b = pts[write - 1];
                float bcx = c.X - b.X, bcy = c.Y - b.Y;
                float bcLenSq = bcx * bcx + bcy * bcy;
                if (bcLenSq <= 1e-10f) continue;
                if (write >= 2)
                {
                    var a = pts[write - 2];
                    float abx = b.X - a.X, aby = b.Y - a.Y;
                    float abLenSq = abx * abx + aby * aby;
                    float dot = abx * bcx + aby * bcy;
                    if (dot > 0f)
                    {
                        float cross = abx * bcy - aby * bcx;
                        if (cross * cross <= 1e-10f * abLenSq * bcLenSq)
                        {
                            pts[write - 1] = c;
                            continue;
                        }
                    }
                }
                pts[write++] = c;
            }
            if (write < n) pts.RemoveRange(write, n - write);
        }
    }

    static PixelRect CapsuleSegRect(float ax, float ay, float bx, float by, float margin) =>
        PixelRect.RoundOut(new Rect(
            MathF.Min(ax, bx) - margin, MathF.Min(ay, by) - margin,
            MathF.Abs(bx - ax) + margin * 2f, MathF.Abs(by - ay) + margin * 2f));

    void AppendCoverageCapsule(
        FrameTarget layer, ref GpuQuadInstance cq, float ax, float ay, float bx, float by,
        float margin, PixelRect tightRect, GpuPipelineKind pipeline, ref DrawFrameOp? batchOp)
    {
        var clipped = CapsuleSegRect(ax, ay, bx, by, margin).Intersect(tightRect);
        if (clipped.IsEmpty) return;
        cq.Bounds = Box(clipped);
        cq.Shape = new Vector4(ax, ay, bx, by);
        int idx = _graph.Add(in cq);
        if (batchOp is null)
        {
            batchOp = _graph.RentDrawOp(idx, 1, default, default, null, GpuBlendState.Max, null, pipeline, clipped);
            layer.Ops.Add(batchOp);
        }
        else
        {
            _graph.AppendContiguousToDrawOp(batchOp, idx, clipped);
        }
        _instancePixels += (long)clipped.Width * clipped.Height;
    }

    void EmitCapsuleSegment(
        ref GpuQuadInstance q, float ax, float ay, float bx, float by,
        float radius, float margin, ClipInfo clip, LutSource lut, BlendMode mode,
        bool allowFastBatch, List<FrameOp> ops, ref DrawFrameOp? batchOp)
    {
        var segRect = CapsuleSegRect(ax, ay, bx, by, margin);
        var clipped = segRect.Intersect(clip.Bounds);
        if (clipped.IsEmpty) return;

        q.Bounds = Box(clipped);
        q.Shape = new Vector4(ax, ay, bx, by);
        q.Extra = new Vector4(radius, clipped == segRect ? 0f : 1f, 0f, 0f);

        if (allowFastBatch && batchOp is not null)
        {
            ref var dst = ref _graph.ReserveUninit(out int idx);
            dst.Bounds = Box(clipped);
            dst.Shape = new Vector4(ax, ay, bx, by);
            dst.Color = q.Color;
            dst.Clip = clip.ShapeIndex >= 0 && !clip.IsInsideSafeCore(clipped) ? new Vector4(0f, 0f, 0f, clip.ShapeIndex + 1) : default;
            dst.Extra = new Vector4(radius, clipped == segRect ? 0f : 1f, 0f, 0f);
            dst.Kinds = q.Kinds;
            _graph.AppendContiguousToDrawOp(batchOp, idx, clipped);
            _instancePixels += (long)clipped.Width * clipped.Height;
        }
        else
        {
            Emit(ref q, default, lut, mode, clip);
            var expectPipe = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
            if (allowFastBatch && ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                && tail.Pipeline == expectPipe
                && tail.CopyOp is null
                && tail.Blend == GpuBlendState.PremultipliedOver
                && tail.Last == _graph.InstanceCount - 1
                && tail.Coverage.IsEmpty && tail.Lut.IsEmpty && tail.Clip is null)
            {
                batchOp = tail;
            }
            else
            {
                batchOp = null;
            }
        }
    }

    void StrokePath(VectorPath path, in PaintData paint, object? brush, Stroke stroke, bool aa, float edgeExponent = 1f)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty || path.IsEmpty) return;
        var ctm = _state.Ctm;
        if (ctm.MaxScale() <= 0) return;
        var area = PixelRect.RoundOut(path.Bounds.Inflate(stroke.Outset).TransformBounds(ctm)).Intersect(clip.Bounds);
        if (area.IsEmpty) return;
        // 已有图集掩码缓存的小型多段描边（如重复或跨帧的 SVG 图标）直接 O(1) 命中，跳过展平与胶囊缓存探测（#312）
        if (_pathCache.Count > 0 && !path.IsShared && PathMaskKey.IsCacheable(path))
        {
            NormalizeMask(ctm, area, out var normCtm, out var normArea);
            if (_pathCache.TryGetHit(new PathMaskKey(path, stroke, normCtm, normArea, aa, edgeExponent), _frame, out var cachedSlot))
            {
                var cq = new GpuQuadInstance();
                if (SetPaint(ref cq, paint, brush, out var cachedLut, out var cachedMode))
                    EmitMask(ref cq, cachedSlot, area.X, area.Y, area, cachedLut, cachedMode);
                return;
            }
        }
        // 胶囊线段在着色器里解析覆盖度；要补偿的描边改走 CPU 掩码，与软件后端用同一条曲线
        if (edgeExponent == 1f && TryEmitCapsuleStroke(path, paint, brush, stroke, aa)) return;
        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, brush, out var lut, out var mode)) return;

        if (PathMask(path, stroke, ctm, area, aa, out var slot, edgeExponent)) EmitMask(ref q, slot, area.X, area.Y, area, lut, mode);
    }

    /// <summary>路径（或其描边）在 <paramref name="area"/> 内的 A8 覆盖率：先查跨帧缓存，未命中时用与软件后端相同的光栅器生成。</summary>
    bool PathMask(VectorPath path, Stroke? stroke, in Matrix3x2 ctm, PixelRect area, bool aa, out AtlasSlot slot, float edgeExponent = 1f)
    {
        // 提取整数设备像素平移：滚动或平移同一路径时只改变整数平移量，归一化到 [0, 1) 子像素偏移后可跨帧 100% 命中缓存
        NormalizeMask(ctm, area, out var normCtm, out var normArea);
        bool cacheable = PathMaskKey.IsCacheable(path);
        var key = cacheable ? new PathMaskKey(path, stroke, normCtm, normArea, aa, edgeExponent) : default;
        if (cacheable && _pathCache.TryGet(key, _frame, out slot)) return true;
        bool large = normArea.Width > _atlas.PageSize || normArea.Height > _atlas.PageSize;
        if (!(large && cacheable && _pathCache.RepeatsAcrossFrames(key, _frame) && _atlas.TryAllocateSpareLarge(normArea.Width, normArea.Height, out slot))
            && !Allocate(normArea.Width, normArea.Height, out slot)) return false;

        slot.Commit();
        PathMasksRasterized++;
        if (cacheable && !slot.Page.IsTransient)
        {
            // Look up using borrowed geometry, but never retain it past the next builder.Clear().
            if (path.IsShared)
            {
                path = path.Snapshot();
                key = new PathMaskKey(path, stroke, normCtm, normArea, aa, edgeExponent);
            }
            _pathCache.Add(key, slot, _frame);
        }

        var job = new PendingPathJob(path, stroke, normCtm, normArea, aa, slot, edgeExponent);
        // Oversized/transient borrowed paths must finish before their scratch storage is reused.
        if (path.IsShared || RasterContext.WorkBudgetOverride is not null)
        {
            // 预算/模糊测试模式：同步立即光栅化以便 OverBudget 在同一帧录制期间立刻截断。
            if (RasterizePathJob(in job, _rasterizer, _poly, _polylinePool, _byteSink))
                Degrade($"Dash pattern produces more than {Stroker.MaxDashPieces} visible dashes; stroked as a solid line.");
            return true;
        }
        _pendingPaths.Add(job);
        return true;
    }

    internal static void ClearPathWorkers()
    {
        while (s_pathWorkers.TryTake(out _)) { }
    }

    void FlushPendingPaths()
    {
        int count = _pendingPaths.Count;
        if (count == 0) return;
        long totalArea = 0;
        if (count < 16)
        {
            for (int i = 0; i < count; i++)
                totalArea += (long)_pendingPaths[i].Area.Width * _pendingPaths[i].Area.Height;
        }
        if (count == 1 || (count < 16 && totalArea < 16384))
        {
            for (int i = 0; i < count; i++)
            {
                var job = _pendingPaths[i];
                if (RasterizePathJob(in job, _rasterizer, _poly, _polylinePool, _byteSink))
                    Degrade($"Dash pattern produces more than {Stroker.MaxDashPieces} visible dashes; stroked as a solid line.");
            }
            return;
        }

        // 多条动态路径（每个 job 拥有互不重叠的 AtlasSlot 区域）：并行写入 Shadow 缓冲，逐像素与软件后端位一致。
        var jobs = _pendingPaths;
        long extraWork = 0;
        int dashDegraded = 0;
        Parallel.For(
            0, count,
            () => s_pathWorkers.TryTake(out var w) ? w : new PathRasterWorker(),
            (i, _, worker) =>
            {
                worker.Rasterizer.Work = 0;
                var job = jobs[i];
                if (RasterizePathJob(in job, worker.Rasterizer, worker.Poly, worker.Polylines, worker.Sink))
                    Volatile.Write(ref dashDegraded, 1);
                Interlocked.Add(ref extraWork, worker.Rasterizer.Work);
                return worker;
            },
            worker => s_pathWorkers.Add(worker));
        _rasterizer.Work += extraWork;
        if (dashDegraded != 0)
            Degrade($"Dash pattern produces more than {Stroker.MaxDashPieces} visible dashes; stroked as a solid line.");
    }

    static bool RasterizePathJob(in PendingPathJob job, Rasterizer rasterizer, PolyList poly, PolylinePool polylines, ByteMaskSink sink)
    {
        bool dashDegraded = false;
        poly.Clear();
        if (job.Stroke is null)
        {
            Flattener.FlattenToPolygons(job.Path, job.Ctm, Flattener.DefaultTolerance, poly, CullRect.FromPixels(job.Area, 1));
        }
        else
        {
            float tol = Flattener.DefaultTolerance / job.Ctm.MaxScale();
            var cull = RasterContext.LocalCull(job.Area, job.Ctm, job.Stroke);
            Flattener.FlattenToPolylines(job.Path, tol, job.Stroke.Dashes is null ? cull : null, polylines);
            if (!Stroker.Stroke(polylines, job.Stroke, tol, poly, job.Stroke.Dashes is null ? null : cull))
                dashDegraded = true;
            poly.Transform(job.Ctm);
        }
        job.Slot.Clear();
        rasterizer.Fill(poly, job.Stroke is null ? job.Path.FillRule : FillRule.NonZero, job.AntiAlias, job.Area,
            sink.Reset(job.Slot.Page.Shadow, job.Slot.Offset, job.Slot.Page.Width, job.Area, job.EdgeExponent));
        return dashDegraded;
    }

    // ---------------------------------------------------------------- 盒阴影

    /// <summary>阴影外扩量 ⌈3σ⌉ + 1，钳制到 2^24 以免整数溢出（远大于任何渲染目标）。</summary>
    static int ShadowMargin(float sigma) => (int)Math.Min(MathF.Ceiling(sigma * 3) + 1, 1 << 24);

    void BoxShadow(in BoxShadowCmd c)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return;
        if (!ShadowRasterizer.HasFiniteParameters(c))
        {
            Degrade("Box shadow with non-finite parameters ignored.");
            return;
        }
        if (!(c.Color.A > 0)) return;
        var ctm = _state.Ctm;
        if (!IsPositiveScaleTranslate(ctm))
        {
            BoxShadowOnCpu(c);
            return;
        }
        float sigma = ShadowRasterizer.Sigma(c, ctm, out bool clamped);
        if (clamped) Degrade(ShadowRasterizer.SigmaClampedMessage);
        // 模糊外阴影优先走九宫格 A8 图集缓存：不同位置/同尺寸卡片共享同一小块掩码（1 次图集读替代 72 次 exp()/像素），并全程留在 QuadFast 单批次
        if (_supportsFusedFilterLayer && c.Inset == 0 && sigma >= 0.3f && ShouldBakeShadow(c, ctm) && TryEmitNineSliceShadow(c, ctm, clip))
            return;
        int margin = ShadowMargin(sigma);
        var offsetShape = new RoundRect(c.Shape.Rect.Offset(c.OffsetX, c.OffsetY),
            c.Shape.TopLeft, c.Shape.TopRight, c.Shape.BottomRight, c.Shape.BottomLeft);
        var color = GradientLuts.Premultiply(c.Color);
        var q = new GpuQuadInstance { Color = color };
        // 原始形状（外阴影挖掉 / 内阴影所在）放在 Paint0 / Paint1 / Texture
        var box = c.Shape;
        q.Paint0 = Box(box.Rect.TransformBounds(ctm));
        q.Paint1 = new Vector4(box.TopLeft.Width, box.TopRight.Width, box.BottomRight.Width, box.BottomLeft.Width) * ctm.M11;
        q.Texture = new Vector4(box.TopLeft.Height, box.TopRight.Height, box.BottomRight.Height, box.BottomLeft.Height) * ctm.M22;
        q.Extra = new Vector4(sigma, 0, 0, 0);

        PixelRect outRect;
        RoundRect blurred;
        if (c.Inset == 0)
        {
            blurred = c.Spread != 0 ? offsetShape.Inflate(c.Spread) : offsetShape;
            var bounds = PixelRect.RoundOut(blurred.Rect.TransformBounds(ctm));
            if (bounds.IsEmpty) return;   // 负扩展把形状缩没了
            outRect = Inflate(bounds, margin).Intersect(clip.Bounds);
            q.Kinds.Shape = QuadShape.OuterShadow;
        }
        else
        {
            blurred = offsetShape.Inflate(-c.Spread);
            outRect = PixelRect.RoundOut(box.Rect.TransformBounds(ctm)).Intersect(clip.Bounds);
            q.Kinds.Shape = QuadShape.InsetShadow;
        }
        if (outRect.IsEmpty) return;
        var blurredDev = blurred.Rect.TransformBounds(ctm);
        q.Shape = Box(blurredDev);
        SetRadii(ref q, blurred, ctm.M11, ctm.M22);
        if (c.Inset == 0)
        {
            if (sigma >= 0.3f && TryEmitRetainedShadow(q, Inflate(PixelRect.RoundOut(blurredDev), margin), outRect, box.Rect.TransformBounds(ctm), clip))
                return;
            if (TryEmitHollowStrips(ref q, outRect, box.Rect.TransformBounds(ctm), q.Paint1, q.Texture, default, BlendMode.SrcOver, clip))
                return;
        }
        else
        {
            // 内阴影在 blurred 内部安全区（退让模糊边距）处 shadowShape 恒为 1，覆盖率 (1 - shadowShape) * box == 0，可跳过内部核心
            var core = sigma < 0.3f
                ? blurredDev
                : Rect.FromLTRB(blurredDev.Left + margin, blurredDev.Top + margin, blurredDev.Right - margin, blurredDev.Bottom - margin);
            if (core.Width > 0 && core.Height > 0
                && TryEmitHollowStrips(ref q, outRect, core, q.RadiiX, q.RadiiY, default, BlendMode.SrcOver, clip))
                return;
        }
        q.Bounds = Box(outRect);
        Emit(ref q, default, default, BlendMode.SrcOver, clip);
    }

    static PixelRect Inflate(PixelRect r, int d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);

    /// <summary>
    /// 外阴影九宫格 A8 图集缓存：复用 <see cref="ShadowRasterizer.ComputePatch"/> 的折叠结果（相同几何跨帧/跨卡片共享同一 <see cref="AtlasSlot"/>），
    /// 通过至多 8 条带（4 角 + 4 拉伸平直边带，跳过全零中心）以 <see cref="QuadShape.Mask"/> 渲染，零解析高斯开销且不打断 <see cref="GpuPipelineKind.QuadFast"/> 合批。
    /// </summary>
    bool TryEmitNineSliceShadow(in BoxShadowCmd c, in Matrix3x2 ctm, ClipInfo clip)
    {
        int maxDim = Math.Max(64, _atlas.PageSize - 64);
        if (!_shadows.TryComputeAtlasPatch(c, ctm, clip.Bounds, _window, maxDim, 360_000, out var patch, out bool invisible, _degraded))
            return invisible; // 阴影不可见时直接返回 true（与软件后端一致）；超出图集上限时返回 false 交由解析阴影着色器
        var mr = patch.MaskRect;
        if (!TryGetShadowSlot(patch.Mask, mr.Width, mr.Height, out var slot))
            return false;

        slot.Touch(_frame);
        var color = GradientLuts.Premultiply(c.Color);
        var outRect = patch.OutRect;
        var q = new GpuQuadInstance { Color = color };
        q.Kinds.Shape = QuadShape.Mask;
        q.Kinds.Paint = QuadPaint.Solid;

        if (!patch.IsNineSlice)
        {
            q.Bounds = Box(outRect);
            q.Texture = new Vector4(slot.X - mr.X, slot.Y - mr.Y, 0, 0);
            Emit(ref q, slot.Page, default, BlendMode.SrcOver, clip);
            return true;
        }

        int sx0 = patch.StretchX0, shrinkX = patch.ShrinkX;
        int sy0 = patch.StretchY0, shrinkY = patch.ShrinkY;
        int x0 = outRect.X;
        int x1 = shrinkX > 0 ? Math.Max(x0, Math.Min(outRect.Right, sx0)) : outRect.Right;
        int x2 = shrinkX > 0 ? Math.Max(x1, Math.Min(outRect.Right, sx0 + shrinkX)) : outRect.Right;
        int x3 = outRect.Right;
        int y0 = outRect.Y;
        int y1 = shrinkY > 0 ? Math.Max(y0, Math.Min(outRect.Bottom, sy0)) : outRect.Bottom;
        int y2 = shrinkY > 0 ? Math.Max(y1, Math.Min(outRect.Bottom, sy0 + shrinkY)) : outRect.Bottom;
        int y3 = outRect.Bottom;

        int slotMinX = slot.X, slotMaxX = slot.X + mr.Width - 1;
        int slotMinY = slot.Y, slotMaxY = slot.Y + mr.Height - 1;
        int clampCol = Math.Max(slotMinX, Math.Min(slotMaxX, slot.X + (sx0 - mr.X)));
        int clampRow = Math.Max(slotMinY, Math.Min(slotMaxY, slot.Y + (sy0 - mr.Y)));

        void EmitSlice(int l, int t, int r, int b, int offX, int offY, bool clampX, bool clampY)
        {
            if (r <= l || b <= t) return;
            q.Bounds = new Vector4(l, t, r, b);
            if (clampX || clampY)
            {
                q.Texture = new Vector4(offX, offY, 1, 0);
                q.Shape = new Vector4(
                    clampX ? clampCol : slotMinX,
                    clampY ? clampRow : slotMinY,
                    clampX ? clampCol : slotMaxX,
                    clampY ? clampRow : slotMaxY);
            }
            else
            {
                q.Texture = new Vector4(offX, offY, 0, 0);
            }
            Emit(ref q, slot.Page, default, BlendMode.SrcOver, clip);
        }

        int oxL = slot.X - mr.X;
        int oxR = slot.X - mr.X - shrinkX;
        int oyT = slot.Y - mr.Y;
        int oyB = slot.Y - mr.Y - shrinkY;

        // 顶行：左上角、上中拉伸带、右上角
        EmitSlice(x0, y0, x1, y1, oxL, oyT, false, false);
        EmitSlice(x1, y0, x2, y1, oxL, oyT, true, false);
        EmitSlice(x2, y0, x3, y1, oxR, oyT, false, false);
        // 中行：左中拉伸带、右中拉伸带（卡片内部中心已挖空为 0，非零时才画）
        EmitSlice(x0, y1, x1, y2, oxL, oyT, false, true);
        if (x2 > x1 && y2 > y1)
        {
            int ci = (sy0 - mr.Y) * mr.Width + (sx0 - mr.X);
            if ((uint)ci < (uint)patch.Mask.Length && patch.Mask[ci] > 0f)
                EmitSlice(x1, y1, x2, y2, oxL, oyT, true, true);
        }
        EmitSlice(x2, y1, x3, y2, oxR, oyT, false, true);
        // 底行：左下角、下中拉伸带、右下角
        EmitSlice(x0, y2, x1, y3, oxL, oyB, false, false);
        EmitSlice(x1, y2, x2, y3, oxL, oyB, true, false);
        EmitSlice(x2, y2, x3, y3, oxR, oyB, false, false);
        return true;
    }

    bool TryGetShadowSlot(float[] mask, int w, int h, out AtlasSlot slot)
    {
        for (int i = 0; i < _shadowSlots.Count; i++)
        {
            var e = _shadowSlots[i];
            if (ReferenceEquals(e.Mask, mask))
            {
                if (e.Slot.IsValid)
                {
                    e.LastUsed = _frame;
                    _shadowSlots[i] = e;
                    slot = e.Slot;
                    return true;
                }
                _shadowSlots.RemoveAt(i);
                break;
            }
        }
        if (!_atlas.TryAllocate(w, h, out slot)) return false;
        var data = slot.Page.Shadow;
        int stride = slot.Page.Width;
        for (int y = 0; y < h; y++)
        {
            int o = slot.Offset + y * stride;
            int m = y * w;
            for (int x = 0; x < w; x++) data[o + x] = ScalarKernels.ToByte(mask[m + x]);
        }
        slot.Commit();
        if (!slot.Page.IsTransient)
        {
            if (_shadowSlots.Count >= 64)
            {
                int oldest = 0;
                for (int i = 1; i < _shadowSlots.Count; i++)
                    if (_shadowSlots[i].LastUsed < _shadowSlots[oldest].LastUsed) oldest = i;
                _shadowSlots.RemoveAt(oldest);
            }
            _shadowSlots.Add(new ShadowSlotEntry { Mask = mask, Slot = slot, LastUsed = _frame });
        }
        return true;
    }

    /// <summary>清除已失效或长期未用的阴影图集槽位，避免在图集淘汰或阴影缓存驱逐后继续保活旧 <see cref="AtlasPage"/> 与 <c>float[]</c>。</summary>
    internal void PruneShadowSlots(long currentFrame, long maxIdleFrames = 120, long retainSince = long.MaxValue)
    {
        for (int i = _shadowSlots.Count - 1; i >= 0; i--)
        {
            var e = _shadowSlots[i];
            if (!e.Slot.IsValid || (e.LastUsed < retainSince && currentFrame - e.LastUsed > maxIdleFrames))
                _shadowSlots.RemoveAt(i);
        }
        for (int i = _transformedShadows.Count - 1; i >= 0; i--)
        {
            var e = _transformedShadows[i];
            if (!e.Slot.IsValid || currentFrame - e.Frame > TransformedShadowEvictFrames ||
                (e.Frame < retainSince && currentFrame - e.Frame > maxIdleFrames))
                _transformedShadows.RemoveAt(i);
        }
        PruneSeenShadows(currentFrame);
    }

    CachedPolylines? TryCacheFlattenedPolylines(in CapsulePolylineKey key, PolylinePool pool)
    {
        int totalPts = 0;
        int contourCount = pool.Count;
        for (int i = 0; i < contourCount; i++)
            totalPts += pool[i].Points.Count;
        if (totalPts > MaxCacheableFlattenedPoints)
            return null;

        if (_capsulePolylineCache.Count >= MaxCachedCapsulePolylines)
        {
            CapsulePolylineKey oldestKey = default;
            long oldestFrame = long.MaxValue;
            bool hasOldest = false;
            foreach (var kv in _capsulePolylineCache)
            {
                if (kv.Value.LastUsed < oldestFrame)
                {
                    oldestFrame = kv.Value.LastUsed;
                    oldestKey = kv.Key;
                    hasOldest = true;
                }
            }
            if (hasOldest) _capsulePolylineCache.Remove(oldestKey);
        }

        var pts = totalPts > 0 ? new Vector2[totalPts] : Array.Empty<Vector2>();
        var runs = contourCount > 0 ? new PolylineRun[contourCount] : Array.Empty<PolylineRun>();
        int offset = 0;
        int totalSegments = 0;
        for (int i = 0; i < contourCount; i++)
        {
            var c = pool[i];
            int n = c.Points.Count;
            c.Points.CopyTo(0, pts, offset, n);
            runs[i] = new PolylineRun(offset, n, c.Closed);
            offset += n;
            if (n == 1) totalSegments++;
            else if (n > 1) totalSegments += c.Closed ? n : n - 1;
        }
        var entry = new CachedPolylines(pts, runs, totalSegments, _frame);
        _capsulePolylineCache[key] = entry;
        return entry;
    }

    static int CountPolylineSegments(PolylinePool pool)
    {
        int total = 0;
        for (int i = 0; i < pool.Count; i++)
        {
            int n = pool[i].Points.Count;
            if (n == 1) total++;
            else if (n > 1) total += pool[i].Closed ? n : n - 1;
        }
        return total;
    }

    bool ShouldPreferPathMaskForMultiSegmentStroke(VectorPath? path, PixelRect bounds, int knotCount)
    {
        if (path is not null)
        {
            if (path.IsShared || !PathMaskKey.IsCacheable(path)) return false;
        }
        else if (knotCount > PathMaskCache.MaxCachedPoints)
        {
            return false;
        }
        int maxDim = Math.Min(MaxAtlasCapsuleMaskDim, _atlas.PageSize);
        return bounds.Width <= maxDim && bounds.Height <= maxDim;
    }

    static void CopyCachedPolylinesToPool(CachedPolylines cached, PolylinePool pool)
    {
        pool.Clear();
        var allPts = cached.Points;
        var runs = cached.Runs;
        for (int i = 0; i < runs.Length; i++)
        {
            var run = runs[i];
            var dst = pool.Rent();
            dst.Closed = run.Closed;
            for (int k = 0; k < run.Count; k++)
                dst.Points.Add(allPts[run.Start + k]);
        }
    }

    internal void ClearShadowSlots()
    {
        _shadowSlots.Clear();
        _transformedShadows.Clear();
        ClearSeenShadows();
        _nestedRoundClips.Clear();
        _nestedMaskRoundClips.Clear();
        _backdropClips.Clear();
        _capsulePolylineCache.Clear();
        _horizontalRuns = null;
        _textRows = null;
        _shadows.ClearCache();
        InvalidateTemplate();
        _curveMasks = null;
        s_clipMaskPool.Clear();
        _lastClipMaskRentFrame = -1;
        Blur.ClearPool();
    }

    internal static long ClipMaskPoolBytes => s_clipMaskPool.PooledBytes;

    /// <summary>本录制器在当前帧是否租用过 CPU 裁剪蒙版缓冲（即走了蒙版回退）。按实例记录，不受并行录制的其他实例影响。</summary>
    internal bool RentedClipMaskThisFrame => _lastClipMaskRentFrame >= 0 && _lastClipMaskRentFrame == _frame;

    // 只复用完全可见、未降采样的小型外阴影。矩阵保留小数平移，颜色在合成时单独传入。
    bool TryTransformedShadowKey(in BoxShadowCmd c, out ShadowRasterizer.CacheKey key, out PixelRect bounds, out int dx, out int dy)
    {
        key = default;
        bounds = default;
        dx = dy = 0;
        var ctm = _state.Ctm;
        if (c.Inset != 0 || ShadowRasterizer.WorkPixelsOverride is not null ||
            !(MathF.Abs(ctm.M31) < 1e6f && MathF.Abs(ctm.M32) < 1e6f)) return false;
        float sigma = ShadowRasterizer.Sigma(c, ctm);
        if (!(sigma is >= 0.3f and < 4f) || Blur.DownsampleFactor(sigma) != 1) return false;

        var shadow = c.Shape.Rect.Offset(c.OffsetX, c.OffsetY).Inflate(c.Spread);
        bounds = Inflate(PixelRect.RoundOut(shadow.TransformBounds(ctm)), ShadowMargin(sigma) + 1);
        if (bounds.Width is <= 0 or > 512 || bounds.Height is <= 0 or > 512 ||
            !ContainsRect(_state.Clip.Bounds, bounds) || !ContainsRect(_window, bounds)) return false;
        NormalizeMask(ctm, bounds, out var localCtm, out var area);
        dx = bounds.X - area.X;
        dy = bounds.Y - area.Y;
        key = new ShadowRasterizer.CacheKey(c, localCtm, area, ShadowRasterizer.MaxShadowWorkPixels);
        return true;
    }

    bool TryEmitTransformedShadow(ref GpuQuadInstance q, in ShadowRasterizer.CacheKey key, int dx, int dy)
    {
        for (int i = _transformedShadows.Count - 1; i >= 0; --i)
        {
            var item = _transformedShadows[i];
            if (!item.Slot.IsValid || _frame - item.Frame > TransformedShadowEvictFrames)
            {
                _transformedShadows.RemoveAt(i);
                continue;
            }
            if (!item.Key.Equals(key)) continue;
            var r = item.LocalBounds;
            var placed = new PixelRect(r.X + dx, r.Y + dy, r.Width, r.Height);
            _transformedShadows[i] = item with { Frame = _frame };
            EmitMask(ref q, item.Slot, placed.X, placed.Y, placed, default, BlendMode.SrcOver);
            return true;
        }
        return false;
    }

    /// <summary>旋转、错切或翻转下的盒阴影：用软件后端的同一实现（<see cref="ShadowRasterizer"/>）在 CPU 上生成覆盖率，再作为 A8 掩码绘制。</summary>
    void BoxShadowOnCpu(in BoxShadowCmd c)
    {
        var q = new GpuQuadInstance { Color = GradientLuts.Premultiply(c.Color) };
        bool reuse = TryTransformedShadowKey(c, out var key, out var bounds, out int dx, out int dy);
        if (reuse && TryEmitTransformedShadow(ref q, key, dx, dy)) return;
        if (!_shadows.Compute(c, _state.Ctm, _state.Clip.Bounds, _window, out var mask, out var maskRect, out var outRect, _degraded)) return;
        if (!Allocate(outRect.Width, outRect.Height, out var slot)) return;
        var data = slot.Page.Shadow;
        for (int y = 0; y < outRect.Height; y++)
        {
            int o = slot.Offset + y * slot.Page.Width;
            int m = (outRect.Y - maskRect.Y + y) * maskRect.Width + (outRect.X - maskRect.X);
            for (int x = 0; x < outRect.Width; x++) data[o + x] = ScalarKernels.ToByte(mask[m + x]);
        }
        slot.Commit();
        if (reuse && ContainsRect(bounds, outRect))
        {
            if (_transformedShadows.Count >= MaxTransformedShadows) _transformedShadows.RemoveAt(0);
            var area = new PixelRect(outRect.X - dx, outRect.Y - dy, outRect.Width, outRect.Height);
            _transformedShadows.Add(new TransformedShadow(key, area, slot, _frame));
        }
        EmitMask(ref q, slot, outRect.X, outRect.Y, outRect, default, BlendMode.SrcOver);
    }

    // ---------------------------------------------------------------- 图层

    void PushLayer(in PushLayerCmd c, bool isolate, Filter? filter)
    {
        _stack.Push(_state);
        var frame = RentLayerFrame(_target, c.Opacity, c.BlendMode);
        _layers.Push(frame);
        if (filter is not null && PushFilterLayer(c, frame, filter)) return;

        var clip = _state.Clip;
        if (c.HasBounds != 0) clip = ClipWithBounds(clip, PixelRect.RoundOut(c.Bounds.TransformBounds(_state.Ctm)));
        _state = _state.With(clip);

        // 不需要隔离的组（不透明度 1、SrcOver、组内全是 SrcOver）等价于直接绘制，不分配离屏
        if (!isolate) return;
        if (clip.IsEmpty || c.Opacity <= 0f && c.BlendMode == BlendMode.SrcOver)
        {
            _state = _state.With(ClipInfo.Empty);
            return;
        }
        if (_layerDepth >= MaxLayerDepth)
        {
            Degrade($"Layers nested deeper than {MaxLayerDepth} are drawn without an offscreen group (opacity and blend mode ignored).");
            return;
        }
        _layerDepth++;
        frame.Offscreen = true;
        var layer = _graph.RentTarget(clip.Bounds);
        _graph.Layers.Add(layer);
        frame.Layer = layer;
        _target = layer;
        _dstOp = null;
    }

    void PushPerspectiveLayer(in PushPerspectiveLayerCmd c, bool aa)
    {
        _stack.Push(_state);
        var frame = RentLayerFrame(_target, c.Opacity, c.BlendMode);
        frame.IsPerspective = true;
        frame.PerspectiveTransform = c.Transform;
        frame.PerspectiveOuterCtm = _state.Ctm;
        frame.PerspectiveBackfaceHidden = c.BackfaceHidden != 0;
        frame.PerspectiveAntiAlias = aa;
        frame.SavedWindow = _window;
        _layers.Push(frame);

        if (_state.Clip.IsEmpty || (c.Opacity <= 0f && c.BlendMode == BlendMode.SrcOver))
        {
            _state = new State(Matrix3x2.Identity, ClipInfo.Empty);
            return;
        }
        if (!PerspectiveQuadRasterizer.IsFinite(in c.Transform))
        {
            Degrade("Perspective layer with non-finite transform ignored.");
            _state = new State(Matrix3x2.Identity, ClipInfo.Empty);
            return;
        }
        if (_layerDepth >= MaxLayerDepth)
        {
            Degrade($"Layers nested deeper than {MaxLayerDepth} are drawn without an offscreen group (perspective, opacity and blend mode ignored).");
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
            _state = new State(Matrix3x2.Identity, ClipInfo.Empty);
            return;
        }

        int maxDim = Math.Min(_maxTextureSize, MaxFilterTextureSize);
        float layerScale = MathF.Max(_state.Ctm.MaxScale(), 1f);
        float maxDimScale = MathF.Min(
            maxDim / MathF.Max(localRect.Width, 1e-3f),
            maxDim / MathF.Max(localRect.Height, 1e-3f));
        if (layerScale > maxDimScale) layerScale = maxDimScale;
        double areaAtScale = (double)localRect.Width * localRect.Height * layerScale * layerScale;
        if (areaAtScale > RasterContext.MaxFilterLayerPixels)
            layerScale *= (float)Math.Sqrt(RasterContext.MaxFilterLayerPixels / areaAtScale);
        if (!(layerScale > 0f) || !float.IsFinite(layerScale))
        {
            _state = new State(Matrix3x2.Identity, ClipInfo.Empty);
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
            _state = new State(Matrix3x2.Identity, ClipInfo.Empty);
            return;
        }
        if (bufRect.Width > maxDim || bufRect.Height > maxDim)
        {
            bufRect = new PixelRect(bufRect.X, bufRect.Y,
                Math.Min(bufRect.Width, maxDim),
                Math.Min(bufRect.Height, maxDim));
        }

        // 提前投影与裁剪：背面隐藏、落在近平面之后或投影包围盒完全在当前裁剪区之外时，
        // 跳过离屏纹理分配与整个子树绘制，避免无用离屏 RenderPass
        var outerCtm = _state.Ctm;
        var clippedBuf = frame.PerspectiveClippedVerts ??= new PerspectiveQuadRasterizer.ClipVertex[6];
        int vertCount = PerspectiveQuadRasterizer.ProjectAndClip(
            localRect,
            bufRect.X,
            bufRect.Y,
            layerScale,
            in c.Transform,
            in outerCtm,
            frame.PerspectiveBackfaceHidden,
            clippedBuf,
            out var screenBounds,
            out _);
        if (vertCount < 3 || screenBounds.Intersect(_state.Clip.Bounds).IsEmpty)
        {
            _state = new State(Matrix3x2.Identity, ClipInfo.Empty);
            return;
        }

        _layerDepth++;
        frame.Offscreen = true;
        frame.PerspectiveLocalRect = localRect;
        frame.PerspectiveScale = layerScale;
        frame.PerspectiveVertCount = vertCount;
        frame.PerspectiveScreenBounds = screenBounds;
        var layer = _graph.RentTarget(bufRect);
        _graph.Layers.Add(layer);
        frame.Layer = layer;
        _target = layer;
        _dstOp = null;
        _window = bufRect;
        _state = new State(Matrix3x2.CreateScale(layerScale), RentClip(bufRect));
    }

    void PopPerspectiveLayer(LayerFrame frame)
    {
        _target = frame.Parent;
        _dstOp = null;
        _window = frame.SavedWindow;
        var layer = frame.Layer!;
        if (layer.Ops.Count == 0 && frame.BlendMode == BlendMode.SrcOver) return;

        int vertCount = frame.PerspectiveVertCount;
        if (vertCount < 3 || frame.PerspectiveClippedVerts is null) return;
        var clipped = frame.PerspectiveClippedVerts.AsSpan(0, vertCount);
        var screenBounds = frame.PerspectiveScreenBounds;

        var clip = _state.Clip;
        var drawBounds = screenBounds.Intersect(clip.Bounds);
        if (drawBounds.IsEmpty) return;

        var mode = ResolveBlend(frame.BlendMode);

        if (!_supportsPerspectiveQuad)
        {
            // 设备不支持 PerspectiveQuad 管线时上报降级并安全回退为投影包围盒 2D 合成，绝不崩溃
            Degrade("GPU device does not support PerspectiveQuad pipeline; falling back to 2D projected quad composite.");
            _target.Ops.Add(_graph.RentRenderLayerOp(layer));
            float kx = layer.Rect.Width / (float)Math.Max(1, screenBounds.Width);
            float ky = layer.Rect.Height / (float)Math.Max(1, screenBounds.Height);
            var fallbackQuad = new GpuQuadInstance
            {
                Bounds = Box(drawBounds),
                Shape = Box(drawBounds),
                Paint0 = new Vector4(kx, 0f, -screenBounds.X * kx, 0f),
                Paint1 = new Vector4(0f, ky, -screenBounds.Y * ky, Math.Clamp(frame.Opacity, 0f, 1f)),
                Extra = new Vector4(0f, 0f, layer.Rect.Width - 1, layer.Rect.Height - 1),
                Kinds = new QuadKinds
                {
                    Shape = QuadShape.Rect,
                    Paint = QuadPaint.Image | (1u << QuadPaint.SpreadShift),
                },
            };
            Emit(ref fallbackQuad, default, layer, mode, clip);
            return;
        }

        Vector4 clipVec = default;
        AtlasPage? clipKey = null;
        if (clip.HasMask)
        {
            if (!ClipSlot(clip, out var slot)) return;
            clipVec = new Vector4(slot.X - clip.MaskRect.X, slot.Y - clip.MaskRect.Y, 1f, 0f);
            clipKey = slot.Page;
        }
        if (clip.ShapeIndex >= 0) clipVec.W = clip.ShapeIndex + 1;

        bool readsDst = mode != BlendMode.SrcOver;
        var texClamp = new Vector4(0f, 0f, layer.Rect.Width - 1, layer.Rect.Height - 1);
        var drawParams = new Vector4(
            Math.Clamp(frame.Opacity, 0f, 1f),
            readsDst ? (uint)mode + 1 : 0f,
            1f, // bit0 = 双线性采样
            frame.PerspectiveAntiAlias ? 1f : 0f);

        Span<GpuPerspectiveQuadInstance> quads = stackalloc GpuPerspectiveQuadInstance[4];
        int quadCount = PerspectiveQuadRasterizer.DecomposeToQuadInstances(
            clipped.Slice(0, vertCount), texClamp, clipVec, drawParams, quads);
        if (quadCount == 0) return;

        int firstIdx = _graph.PerspectiveInstanceCount;
        for (int i = 0; i < quadCount; i++)
            _graph.AddPerspective(in quads[i]);

        _instancePixels += (long)drawBounds.Width * drawBounds.Height;
        if (MayReduceAlpha(mode) && ReferenceEquals(_target, _graph.Main) && _targetStartedOpaque)
            MarkNonOpaque(drawBounds);
        if (ReferenceEquals(_target, _graph.Main) && _cachedBackdropTarget is not null)
            _dirtySinceBackdrop = _dirtySinceBackdrop.IsEmpty ? drawBounds : _dirtySinceBackdrop.Union(drawBounds);

        _target.Ops.Add(_graph.RentRenderLayerOp(layer));
        if (!readsDst)
        {
            _target.Ops.Add(_graph.RentDrawOp(
                firstIdx, quadCount, layer, default, clipKey,
                GpuBlendState.PremultipliedOver, null, GpuPipelineKind.PerspectiveQuad, drawBounds));
        }
        else
        {
            var copy = _graph.RentDstCopyOp(drawBounds);
            _target.Ops.Add(copy);
            _target.Ops.Add(_graph.RentDrawOp(
                firstIdx, quadCount, layer, default, clipKey,
                GpuBlendState.Replace, copy, GpuPipelineKind.PerspectiveQuad, drawBounds));
        }
    }

    void PopLayer()
    {
        if (_layers.Count == 0) return;
        var frame = _layers.Pop();
        try
        {
            var inner = _state;
            _state = _stack.Count > 0 ? _stack.Pop() : _state;
            if (frame.Offscreen) _layerDepth--;
            if (frame.Layer is null)
            {
                if (frame.IsPerspective) _window = frame.SavedWindow;
                return;
            }
            if (frame.IsPerspective)
            {
                PopPerspectiveLayer(frame);
                return;
            }
            if (frame.Filter is not null)
            {
                PopFilterLayer(frame);
                return;
            }

            _target = frame.Parent;
            _dstOp = null;
            var layer = frame.Layer;
            var mode = ResolveBlend(frame.BlendMode);
            var bounds = layer.Rect.Intersect(inner.Clip.Bounds);
            if (bounds.IsEmpty) return;
            _target.Ops.Add(_graph.RentRenderLayerOp(layer));
            var q = new GpuQuadInstance
            {
                Bounds = Box(bounds),
                Color = new Vector4(frame.Opacity, 0, 0, 0),
                Texture = new Vector4(-layer.Rect.X, -layer.Rect.Y, 0, 0),
                Kinds = new QuadKinds { Shape = QuadShape.Layer },
            };
            // 图层内部已经应用过裁剪，合成时只按矩形范围写回
            Emit(ref q, layer, default, mode, RentClip(inner.Clip.Bounds));
        }
        finally
        {
            ReturnLayerFrame(frame);
        }
    }

    // ---------------------------------------------------------------- 滤镜（与软件后端相同的 FilterPlan）

    /// <summary>离屏滤镜图像的最大边长（设备像素）；超出时不应用滤镜并上报降级。</summary>
    const int MaxFilterTextureSize = 8192;

    /// <summary>
    /// 滤镜图层（见软件后端的 RasterContext.PushFilterLayer）：内容画在不受外层裁剪限制的离屏目标上，弹出时执行滤镜，再以外层的完整裁剪合成。
    /// 返回 false 表示按普通图层处理。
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
        var reach = PixelRect.FromLTRB(rect.X - l, rect.Y - t, rect.Right + r, rect.Bottom + b);
        if (rect.IsEmpty || parentClip.IsEmpty || reach.Intersect(parentClip.Bounds).IsEmpty || c.Opacity <= 0f && c.BlendMode == BlendMode.SrcOver)
        {
            _state = _state.With(ClipInfo.Empty);
            return true;
        }
        if ((long)rect.Width * rect.Height > RasterContext.MaxFilterLayerPixels || !FitsTexture(limit))
        {
            Degrade($"Filter layer larger than {RasterContext.MaxFilterLayerPixels} device pixels drawn without its filter.");
            return false;
        }
        if (_layerDepth >= MaxLayerDepth)
        {
            Degrade($"Layers nested deeper than {MaxLayerDepth} are drawn without an offscreen group (opacity, blend mode and filter ignored).");
            return false;
        }
        _layerDepth++;
        frame.Offscreen = true;
        frame.Filter = filter;
        frame.Ctm = ctm;
        frame.FilterLimit = limit;
        frame.FilterShape = c.HasBounds != 0 ? new RoundRect(c.Bounds, 0f) : null;
        var layer = _graph.RentTarget(rect);
        _graph.Layers.Add(layer);
        frame.Layer = layer;
        _target = layer;
        _dstOp = null;
        _state = _state.With(RentClip(rect));
        return true;
    }

    /// <summary>滤镜的所有中间图像都在 limit 之内：limit 的边长不超过纹理上限时它们都能放进一张纹理。</summary>
    static bool FitsTexture(PixelRect limit) => limit.Width <= MaxFilterTextureSize && limit.Height <= MaxFilterTextureSize;

    internal struct FusedLayerTail
    {
        public PixelRect OutputRect;
        public uint Mode;          // bit 0 = Upsample, bit 1 = ColorMatrix
        public int UpsampleScale;
        public float[]? Matrix;
    }

    static void ApplyFusedTail(ref GpuQuadInstance q, FrameTarget source, in FusedLayerTail tail)
    {
        q.Texture = new Vector4(-source.Rect.X, -source.Rect.Y, tail.UpsampleScale, 0);
        q.Kinds.Reserved = tail.Mode;
        if ((tail.Mode & 1u) != 0)
            q.RadiiY = new Vector4(0, 0, source.Rect.Width, source.Rect.Height);
        if ((tail.Mode & 2u) != 0 && tail.Matrix is { } m)
        {
            q.Paint0 = new Vector4(m[0], m[1], m[2], m[3]);
            q.Paint1 = new Vector4(m[5], m[6], m[7], m[8]);
            q.Shape = new Vector4(m[10], m[11], m[12], m[13]);
            q.RadiiX = new Vector4(m[15], m[16], m[17], m[18]);
            q.Extra = new Vector4(m[4], m[9], m[14], m[19]);
        }
    }

    void PopFilterLayer(LayerFrame frame)
    {
        _target = frame.Parent;
        _dstOp = null;
        var clip = _state.Clip;
        var result = RecordFilter(frame.Filter!, frame.Ctm, frame.Layer!, frame.FilterLimit, clip.Bounds, out var tail, frame.FilterShape);
        if (result is null) return;
        var mode = ResolveBlend(frame.BlendMode);
        // 滤镜的结果受外层的完整裁剪（含解析形状与蒙版）
        var bounds = tail.OutputRect.Intersect(clip.Bounds);
        if (bounds.IsEmpty) return;
        _target.Ops.Add(_graph.RentRenderLayerOp(result));
        var q = new GpuQuadInstance
        {
            Bounds = Box(bounds),
            Color = new Vector4(frame.Opacity, 0, 0, 0),
            Kinds = new QuadKinds { Shape = QuadShape.Layer },
        };
        ApplyFusedTail(ref q, result, in tail);
        Emit(ref q, result, default, mode, clip);
    }

    /// <summary>
    /// 把滤镜的执行计划录制成一串离屏目标：每一步一个目标，先渲染它读取的输入，再画一个 <see cref="QuadShape.Filter"/> 实例。
    /// 支持尾部融合时剥离末尾的 <c>Upsample</c> / <c>ColorMatrix</c>，由最终 <see cref="QuadShape.Layer"/> 在合成通道内一次完成。
    /// 返回要读取的源目标；结果为空（或超出预算）时返回 null。
    /// </summary>
    FrameTarget? RecordFilter(Filter filter, in Matrix3x2 ctm, FrameTarget source, PixelRect limit, PixelRect? outputDemand, out FusedLayerTail tail,
        RoundRect? contextShape = null, bool pruneInput = false)
    {
        int last = FilterPlan.Build(filter, ctm, source.Rect, limit, _filterImages, _filterPasses, _degraded, outputDemand, contextShape, pruneInput);
        var images = _filterImages;
        // 背景捕获尚未入图，缩小纹理仍保留采样需要的裁剪外像素。
        if (pruneInput && !source.Rect.Equals(images[0].Rect)) source.Reset(images[0].Rect, null);
        var finalRect = images[last].Rect;
        tail = new FusedLayerTail { OutputRect = finalRect };
        if (finalRect.IsEmpty) return null;

        int passCount = _filterPasses.Count;
        int finalImage = last;
        if (_supportsFusedFilterLayer && passCount > 0)
        {
            if (_filterPasses[passCount - 1] is ColorMatrixPass cmTail && cmTail.Output == finalImage)
            {
                tail.Mode |= 2u;
                tail.Matrix = cmTail.Matrix;
                finalImage = cmTail.Input;
                passCount--;
            }
            if (passCount > 0 && _filterPasses[passCount - 1] is UpsamplePass upTail && upTail.Output == finalImage)
            {
                tail.Mode |= 1u;
                tail.UpsampleScale = upTail.Scale;
                finalImage = upTail.Input;
                passCount--;
            }
        }

        var filterPipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFilter : GpuPipelineKind.Quad;
        var targets = _filterTargets;
        targets.Clear();
        for (int i = 0; i < images.Count; i++) targets.Add(null);
        targets[0] = source;
        for (int pi = 0; pi < passCount; pi++)
        {
            var p = _filterPasses[pi];
            var outRect = images[p.Output].Rect;
            var inRect = images[p.Input].Rect;
            if (outRect.IsEmpty || inRect.IsEmpty) { targets.Clear(); return null; }
            var input = targets[p.Input]!;

            // 大倍率降采样（k >= 6）拆成可分离水平 + 垂直两步：单线程采样数从 k²（144/400）降至 2k 并打满全部 GPU 核心
            if (_supportsFusedFilterLayer && p is DownsamplePass dsSep && dsSep.Scale >= 6)
            {
                int k = dsSep.Scale;
                int midY0 = Math.Max(inRect.Y, outRect.Y * k);
                int midY1 = Math.Min(inRect.Bottom, outRect.Bottom * k);
                if (midY1 > midY0)
                {
                    var midRect = PixelRect.FromLTRB(outRect.X, midY0, outRect.Right, midY1);
                    var midTarget = _graph.RentTarget(midRect);
                    midTarget.FullCoverReplace = true;
                    _graph.Layers.Add(midTarget);
                    midTarget.Ops.Add(_graph.RentRenderLayerOp(input));
                    var qx = new GpuQuadInstance
                    {
                        Bounds = Box(midRect),
                        Texture = new Vector4(-inRect.X, -inRect.Y, 0, 0),
                        RadiiY = new Vector4(0, 0, inRect.Width, inRect.Height),
                        Extra = new Vector4(k, 0, 0, 0),
                        Kinds = new QuadKinds { Shape = QuadShape.Filter, Reserved = QuadFilterOp.DownsampleX },
                    };
                    int ix = _graph.Add(qx);
                    _instancePixels += (long)midRect.Width * midRect.Height * k;
                    midTarget.Ops.Add(_graph.RentDrawOp(ix, 1, input, default, null, GpuBlendState.Replace, null, filterPipeline, midRect));

                    var tSep = _graph.RentTarget(outRect);
                    tSep.FullCoverReplace = true;
                    _graph.Layers.Add(tSep);
                    tSep.Ops.Add(_graph.RentRenderLayerOp(midTarget));
                    var qy = new GpuQuadInstance
                    {
                        Bounds = Box(outRect),
                        Texture = new Vector4(-midRect.X, -midRect.Y, 0, 0),
                        RadiiY = new Vector4(0, 0, midRect.Width, midRect.Height),
                        Extra = new Vector4(k, 0, 0, 0),
                        Kinds = new QuadKinds { Shape = QuadShape.Filter, Reserved = QuadFilterOp.DownsampleY },
                    };
                    int iy = _graph.Add(qy);
                    _instancePixels += (long)outRect.Width * outRect.Height * k;
                    tSep.Ops.Add(_graph.RentDrawOp(iy, 1, midTarget, default, null, GpuBlendState.Replace, null, filterPipeline, outRect));
                    targets[p.Output] = tSep;
                    continue;
                }
            }

            var t = _graph.RentTarget(outRect);
            t.FullCoverReplace = true;
            _graph.Layers.Add(t);
            t.Ops.Add(_graph.RentRenderLayerOp(input));
            FrameTarget? second = null;
            if (p is DropShadowPass dsPass)
            {
                second = targets[dsPass.Input2];
                if (second is null || images[dsPass.Input2].Rect.IsEmpty) { targets.Clear(); return null; }
                t.Ops.Add(_graph.RentRenderLayerOp(second));
            }
            var q = new GpuQuadInstance
            {
                Bounds = Box(outRect),
                Texture = new Vector4(-inRect.X, -inRect.Y, 0, 0),
                RadiiY = new Vector4(0, 0, inRect.Width, inRect.Height),
                Kinds = new QuadKinds { Shape = QuadShape.Filter },
            };
            long taps = 1;
            var pipeline = filterPipeline;
            switch (p)
            {
                case ColorMatrixPass cm:
                {
                    var m = cm.Matrix;
                    q.Kinds.Reserved = QuadFilterOp.ColorMatrix;
                    q.Paint0 = new Vector4(m[0], m[1], m[2], m[3]);
                    q.Paint1 = new Vector4(m[5], m[6], m[7], m[8]);
                    q.Shape = new Vector4(m[10], m[11], m[12], m[13]);
                    q.RadiiX = new Vector4(m[15], m[16], m[17], m[18]);
                    q.Extra = new Vector4(m[4], m[9], m[14], m[19]);
                    break;
                }
                case DownsamplePass d:
                    q.Kinds.Reserved = QuadFilterOp.Downsample;
                    q.Extra = new Vector4(d.Scale, 0, 0, 0);
                    taps = (long)d.Scale * d.Scale;
                    break;
                case BlurXPass bx:
                {
                    float sum = FilterPlan.WeightSum(bx.Sigma, bx.Radius);
                    q.Kinds.Reserved = QuadFilterOp.BlurX;
                    q.Extra = new Vector4(1 / (2 * bx.Sigma * bx.Sigma), bx.Radius, 1 / sum, 0);
                    taps = 2L * bx.Radius + 1;
                    break;
                }
                case BlurYPass by:
                {
                    float sum = FilterPlan.WeightSum(by.Sigma, by.Radius);
                    q.Kinds.Reserved = QuadFilterOp.BlurY;
                    q.Extra = new Vector4(1 / (2 * by.Sigma * by.Sigma), by.Radius, 1 / sum, 0);
                    taps = 2L * by.Radius + 1;
                    break;
                }
                case UpsamplePass u:
                    q.Kinds.Reserved = QuadFilterOp.Upsample;
                    q.Extra = new Vector4(u.Scale, 0, 0, 0);
                    taps = 4;
                    break;
                case DropShadowPass ds:
                {
                    var r2 = images[ds.Input2].Rect;
                    q.Kinds.Reserved = QuadFilterOp.DropShadow;
                    q.Color = ds.Color;
                    q.Paint0 = new Vector4(-(ds.Dx + r2.X), -(ds.Dy + r2.Y), 0, 0);
                    q.RadiiX = new Vector4(0, 0, r2.Width, r2.Height);
                    taps = 2;
                    break;
                }
                case GlassPass g:
                {
                    if (_supportsSpecializedPipelines) pipeline = GpuPipelineKind.QuadGlass;
                    // 布局见 QuadFilterOp.Glass
                    var a = g.Params;
                    q.Kinds.Reserved = QuadFilterOp.Glass;
                    var shape = new GlassMath.Shape(a);
                    q.Shape = new Vector4(shape.Cx, shape.Cy, shape.Hx, shape.Hy);
                    q.RadiiX = shape.RadiiX;
                    q.Color = shape.RadiiY;
                    q.Paint0 = new Vector4(a[GlassMath.InvM11], a[GlassMath.InvM12], a[GlassMath.InvM21], a[GlassMath.InvM22]);
                    q.Paint1 = new Vector4(a[GlassMath.InvM31], a[GlassMath.InvM32], a[GlassMath.Bezel], a[GlassMath.Displacement]);
                    q.Clip = new Vector4(a[GlassMath.ForwardM11], a[GlassMath.ForwardM12], a[GlassMath.ForwardM21], a[GlassMath.ForwardM22]);
                    q.Texture.Z = a[GlassMath.LightX];
                    q.Texture.W = a[GlassMath.LightY];
                    q.Extra = new Vector4(a[GlassMath.Dispersion], a[GlassMath.SpecularIntensity], a[GlassMath.SpecularWidth], 0);
                    taps = a[GlassMath.Dispersion] > 0 ? 16 : 8;
                    break;
                }
            }
            int index = _graph.Add(q);
            _instancePixels += (long)outRect.Width * outRect.Height * taps;
            t.Ops.Add(_graph.RentDrawOp(index, 1, input, second is not null ? (LutSource)second : default, null, GpuBlendState.Replace, null, pipeline, outRect));
            targets[p.Output] = t;
        }
        var result = targets[finalImage];
        targets.Clear();
        return result is null || result.Rect.IsEmpty ? null : result;
    }

    /// <summary>
    /// 背景滤镜（见软件后端的 RasterContext.DrawBackdrop）：把当前目标在读取范围内的像素拷贝到离屏纹理，执行滤镜，再在形状之内以 Src
    /// 写回（覆盖率 × 不透明度插值）。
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
        var unclippedInput = PixelRect.FromLTRB(shapePx.X - l, shapePx.Y - t, shapePx.Right + r, shapePx.Bottom + b);
        var input = unclippedInput.Intersect(_window);
        if ((long)input.Width * input.Height > RasterContext.MaxFilterLayerPixels || !FitsTexture(_window))
        {
            Degrade($"Backdrop filter larger than {RasterContext.MaxFilterLayerPixels} device pixels ignored.");
            return;
        }
        var copyRect = input.Intersect(_target.Rect);
        if (copyRect.IsEmpty) return;

        // 精确背景滤镜复用：若当前主目标已有同滤镜且覆盖 copyRect 的已模糊背景、且其间无任何绘制落入 copyRect，则零拷贝零模糊直接复用
        FrameTarget? result = null;
        FusedLayerTail tail = default;
        bool reusedBackdrop = ReferenceEquals(_target, _graph.Main)
            && _cachedBackdropTarget is not null
            && _cachedBackdropFilter is not null
            && _cachedBackdropSx == ctm.M11 && _cachedBackdropSy == ctm.M22
            && ContainsRect(_cachedBackdropInput, copyRect)
            && ContainsRect(_cachedBackdropTail.OutputRect, area)
            && (_dirtySinceBackdrop.IsEmpty || _dirtySinceBackdrop.Intersect(copyRect).IsEmpty)
            && _cachedBackdropFilter.Equals(filter)
            // 液态玻璃的结果取决于形状与完整变换：只有同一形状、同一变换才能复用
            && (!filter.IsShapeDependent || (_cachedBackdropShape.Equals(c.Shape) && _cachedBackdropCtm.Equals(ctm)));
        if (reusedBackdrop)
        {
            result = _cachedBackdropTarget;
            tail = _cachedBackdropTail;
            tail.OutputRect = tail.OutputRect.Intersect(area);
        }
        else
        {
            int ordinal = _backdropOrdinal++;
            // 跨帧复用：读取范围内的内容与上次逐字节相同（例如浮层自身在动、背后的页面静止），直接采样上次的结果
            bool described = RetainedBackdrops is not null && TryDescribeBackdrop(c, filter, ctm, copyRect, area);
            if (described && RetainedBackdrops!.TryHit(_signature) is { } hit)
            {
                result = RentRetained(hit);
                tail = hit.Tail;
                RememberBackdrop(filter, c.Shape, ctm, hit.InputRect, result, tail);
                goto Composite;
            }
            var source = _graph.RentTarget(copyRect);
            _graph.Layers.Add(source);
            result = RecordFilter(filter, ctm, source, _window, area, out tail, c.Shape, pruneInput: filter.IsShapeDependent);
            if (result is null) return;
            // 没有单独滤镜步骤（全部融合到合成）时结果就是拷贝本身，不保留
            if (described && !ReferenceEquals(result, source) && (long)result.Rect.Width * result.Rect.Height * 4 <= MaxRetainedTargetBytes
                && RetainedBackdrops!.Reserve(_signature, HashCode.Combine(ordinal, _window.Width, _window.Height), result.Rect) is { } entry)
            {
                entry.InputRect = source.Rect;
                entry.Tail = tail;
                result.Retained = true;
                result.RetainedEntry = entry;
            }
            _target.Ops.Add(_graph.RentCopyToLayerOp(source, source.Rect));
            _dstOp = null;
            _target.Ops.Add(_graph.RentRenderLayerOp(result));
            if (ReferenceEquals(_target, _graph.Main)) RememberBackdrop(filter, c.Shape, ctm, source.Rect, result, tail);
        }
    Composite:
        if (result is null || tail.OutputRect.IsEmpty) return;

        // 形状作为裁剪：解析的圆角矩形或蒙版（与软件后端的覆盖率相同的算法）
        var saved = _state;
        if (c.Shape.IsRect) ClipRect(c.Shape.Rect, aa, cacheBackdropMask: true);
        else if (!TryClipShape(c.Shape, aa)) ClipBackdropPath(c.Shape, aa);
        var shapeClip = _state.Clip;
        _state = saved;
        var bounds = area.Intersect(shapeClip.Bounds).Intersect(tail.OutputRect);
        if (bounds.IsEmpty) return;
        var q = new GpuQuadInstance
        {
            Bounds = Box(bounds),
            Color = new Vector4(c.Opacity, 0, 0, 0),
            Kinds = new QuadKinds { Shape = QuadShape.Layer },
        };
        ApplyFusedTail(ref q, result, in tail);
        // 主目标全不透明、滤镜支撑完整落在目标内且未触及先前可能降低 alpha 的区域、滤镜本身保不透明 alpha 时，
        // result.a 恒为 1，SrcOver 与 Src 逐位等价，可省去 DstCopy
        bool opaqueBackdrop = ReferenceEquals(_target, _graph.Main) && _targetStartedOpaque
            && copyRect.Equals(unclippedInput) && ContainsRect(_recordArea, copyRect)
            && (_nonOpaqueBounds.IsEmpty || copyRect.Intersect(_nonOpaqueBounds).IsEmpty)
            && FilterPlan.PreservesOpaqueAlpha(filter);
        if (opaqueBackdrop)
        {
            Emit(ref q, result, default, BlendMode.SrcOver, shapeClip);
            return;
        }
        // 使用 Src 写回时，仅在支撑触及裁剪边缘或已有非不透明区时记录可能降 alpha 的最小子区域，避免单个靠边卡片污染整帧
        var prevNonOpaque = _nonOpaqueBounds;
        Emit(ref q, result, default, BlendMode.Src, shapeClip);
        if (ReferenceEquals(_target, _graph.Main) && _targetStartedOpaque
            && FilterPlan.PreservesOpaqueAlpha(filter)
            && (prevNonOpaque.IsEmpty || copyRect.Intersect(prevNonOpaque).IsEmpty))
        {
            _nonOpaqueBounds = prevNonOpaque;
            if (copyRect.X > unclippedInput.X)
                MarkNonOpaque(bounds.Intersect(PixelRect.FromLTRB(bounds.X, bounds.Y, copyRect.X + l, bounds.Bottom)));
            if (copyRect.Right < unclippedInput.Right)
                MarkNonOpaque(bounds.Intersect(PixelRect.FromLTRB(copyRect.Right - r, bounds.Y, bounds.Right, bounds.Bottom)));
            if (copyRect.Y > unclippedInput.Y)
                MarkNonOpaque(bounds.Intersect(PixelRect.FromLTRB(bounds.X, bounds.Y, bounds.Right, copyRect.Y + t)));
            if (copyRect.Bottom < unclippedInput.Bottom)
                MarkNonOpaque(bounds.Intersect(PixelRect.FromLTRB(bounds.X, copyRect.Bottom - b, bounds.Right, bounds.Bottom)));
        }
    }

    /// <summary>记录主目标上最近一次背景滤镜的结果，供同一帧内后续相同的背景滤镜复用。</summary>
    void RememberBackdrop(Filter filter, in RoundRect shape, in Matrix3x2 ctm, PixelRect input, FrameTarget result, in FusedLayerTail tail)
    {
        _cachedBackdropFilter = filter;
        _cachedBackdropShape = shape;
        _cachedBackdropCtm = ctm;
        _cachedBackdropSx = ctm.M11;
        _cachedBackdropSy = ctm.M22;
        _cachedBackdropInput = input;
        _cachedBackdropTarget = result;
        _cachedBackdropTail = tail;
        _dirtySinceBackdrop = default;
    }

    static bool ContainsRect(PixelRect outer, PixelRect inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

    /// <summary>
    /// 画在全不透明的目标上时，结果可能变透明的混合模式。其余模式（包括 CSS 的全部 <c>mix-blend-mode</c>）保持不透明，
    /// 不应让它们包围盒里的文字退回灰度：那样同一行字用哪种抗锯齿会取决于本帧重画了哪些区域。
    /// </summary>
    static bool MayReduceAlpha(BlendMode mode) => mode is BlendMode.Src or BlendMode.Clear or BlendMode.DstIn or BlendMode.DstOut
        or BlendMode.SrcIn or BlendMode.SrcOut or BlendMode.DstAtop or BlendMode.Xor;

    /// <summary>
    /// 刚录制的内容里，文字的抗锯齿方式取决于整帧的绘制顺序（LCD 文字，且主目标上有可能变透明的区域）：
    /// 只重画其中一部分会得到不同的结果。
    /// </summary>
    internal bool TextDependsOnWholeFrame => _lcdGeometry != LcdPixelGeometry.Unknown && !_nonOpaqueBounds.IsEmpty;

    void MarkNonOpaque(PixelRect r)
    {
        if (r.IsEmpty) return;
        _nonOpaqueBounds = _nonOpaqueBounds.IsEmpty ? r : _nonOpaqueBounds.Union(r);
    }
}
