using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

/// <summary>
/// 一帧录制的结果：所有实例放在同一个数组里（一次上传），每个渲染目标（主目标或离屏图层）是一串按顺序执行的操作。
/// 图层在父目标的操作序列中以 <see cref="RenderLayerFrameOp"/> 出现在它的合成之前：编码时就地渲染，合成后纹理立即归还，
/// 因此同时占用的离屏纹理数只取决于嵌套深度，而不是本帧的图层总数。父目标的渲染通道在第一次绘制时才打开，
/// 位于开头的图层不会打断它。
/// </summary>
internal sealed class FrameGraph
{
    // 小窗口先用短数组，避免一开始就为每个图分配 176 KiB 的实例。首次溢出直接扩至常规容量。
    const int InitialCapacity = 64;
    const int StandardCapacity = 1024;
    // 大批次以 768 KiB 的实例数据为起点，再按两倍增长，减少跨越 4,096 项时的整批拷贝。
    const int LargeCapacity = (768 << 10) / GpuQuadInstance.SizeInBytes;
    GpuQuadInstance[] _instances = new GpuQuadInstance[InitialCapacity];
    int[] _nextInstance = new int[InitialCapacity];
    GpuQuadInstance[] _reorderedInstances = Array.Empty<GpuQuadInstance>();
    bool _needsReorder;
    // 已由录制器证明或逐项检查过的连续纯色前缀。-1 表示已发现不兼容实例。
    int _solidPrefix;
    GpuPerspectiveQuadInstance[] _perspectiveInstances = [];
    GpuTriangleInstance[] _triangleInstances = [];
    GpuClipShape[] _clips = new GpuClipShape[16];

    // 帧内目标与操作对象池（按帧游标复用，Reset 时清空全部引用避免滞留纹理 / 图集页）
    readonly List<FrameTarget> _targetPool = new();
    int _targetPoolUsed;
    readonly List<DrawFrameOp> _drawOpPool = new();
    int _drawOpUsed;
    readonly List<DstCopyFrameOp> _dstCopyOpPool = new();
    int _dstCopyOpUsed;
    readonly List<RenderLayerFrameOp> _renderLayerOpPool = new();
    int _renderLayerOpUsed;
    readonly List<CopyToLayerFrameOp> _copyToLayerOpPool = new();
    int _copyToLayerOpUsed;
    readonly List<ExternalSurfaceRef> _externalRefPool = new();
    int _externalRefPoolUsed;

    public FrameGraph()
    {
        Main = new FrameTarget(default, null);
    }

    public FrameTarget Main { get; }

    public int InstanceCount { get; private set; }

    public ReadOnlySpan<GpuQuadInstance> Instances => new(_instances, 0, InstanceCount);

    /// <summary>仅限连续录制期间使用。超出已有容量时回到逐项追加，避免为裁掉的字形扩容。</summary>
    public Span<GpuQuadInstance> AvailableInstances => _instances.AsSpan(InstanceCount);

    Vector4[] _circleData = [];
    int _circleWords;
    public int CircleCount { get; private set; }
    public int TotalInstanceCount => InstanceCount + PerspectiveInstanceCount + TriangleInstanceCount + CircleCount;
    public ReadOnlySpan<Vector4> CircleData => _circleData.AsSpan(0, _circleWords);

    public Span<Vector4> BeginCircles(int capacity, Vector4 clip, Vector4 color, Vector4 radius)
    {
        int required = checked(_circleWords + 3 + capacity);
        if (required > _circleData.Length) Array.Resize(ref _circleData, Math.Max(required, 2 * _circleData.Length));
        var span = _circleData.AsSpan(_circleWords, 3 + capacity);
        span[0] = clip;
        span[1] = color;
        span[2] = radius;
        return span[3..];
    }

    public DrawFrameOp EndCircles(int count, PixelRect bounds)
    {
        int first = _circleWords + 3;
        _circleWords = first + count;
        CircleCount += count;
        return RentDrawOp(first, count, default, default, null, GpuBlendState.PremultipliedOver,
            null, GpuPipelineKind.CircleRun, bounds);
    }

    public Span<Vector4> BeginCapsules(int capacity, Vector4 clip, Vector4 color, Vector4 radiusAndCap) =>
        BeginCircles(capacity, clip, color, radiusAndCap);

    public DrawFrameOp EndCapsules(int count, PixelRect bounds, GpuBlendState blend = GpuBlendState.PremultipliedOver)
    {
        int first = _circleWords + 3;
        _circleWords = first + count;
        CircleCount += count;
        return RentDrawOp(first, count, default, default, null, blend,
            null, GpuPipelineKind.CapsuleRun, bounds);
    }

    public int PerspectiveInstanceCount { get; private set; }

    public ReadOnlySpan<GpuPerspectiveQuadInstance> PerspectiveInstances => new(_perspectiveInstances, 0, PerspectiveInstanceCount);

    public int TriangleInstanceCount { get; private set; }

    public ReadOnlySpan<GpuTriangleInstance> TriangleInstances => new(_triangleInstances, 0, TriangleInstanceCount);

    public int ClipShapeCount { get; private set; }

    /// <summary>本帧的解析裁剪形状（实例以下标 + 1 引用）。</summary>
    public ReadOnlySpan<GpuClipShape> ClipShapes => new(_clips, 0, ClipShapeCount);

    public int AddClipShape(in GpuClipShape shape)
    {
        if (ClipShapeCount == _clips.Length) Array.Resize(ref _clips, _clips.Length * 2);
        _clips[ClipShapeCount] = shape;
        return ClipShapeCount++;
    }

    /// <summary>整块拷贝预烘焙的裁剪形状数组（编译帧模板快路径）。</summary>
    public void CopyClipShapes(ReadOnlySpan<GpuClipShape> source)
    {
        int n = source.Length;
        if (n == 0) return;
        int required = ClipShapeCount + n;
        if (required > _clips.Length) Array.Resize(ref _clips, Math.Max(required, _clips.Length * 2));
        source.CopyTo(_clips.AsSpan(ClipShapeCount, n));
        ClipShapeCount = required;
    }

    /// <summary>直接整块拷贝静态实例段到末尾（仅用于单批无乱序的编译帧模板快路径）。</summary>
    public void AppendStaticInstancesContiguous(ReadOnlySpan<GpuQuadInstance> source)
    {
        int n = source.Length;
        if (n == 0) return;
        var dst = GetInstanceSpan(n);
        source.CopyTo(dst);
        InstanceCount += n;
    }

    public int AddPerspective(in GpuPerspectiveQuadInstance instance)
    {
        if (PerspectiveInstanceCount == _perspectiveInstances.Length)
            Array.Resize(ref _perspectiveInstances, Math.Max(64, _perspectiveInstances.Length * 2));
        int index = PerspectiveInstanceCount++;
        _perspectiveInstances[index] = instance;
        return index;
    }

    public int AddTriangle(in GpuTriangleInstance instance)
    {
        if (TriangleInstanceCount == _triangleInstances.Length)
            Array.Resize(ref _triangleInstances, Math.Max(64, _triangleInstances.Length * 2));
        int index = TriangleInstanceCount++;
        _triangleInstances[index] = instance;
        return index;
    }

    /// <summary>本帧所有图层目标（诊断用）。</summary>
    public List<FrameTarget> Layers { get; } = new();

    /// <summary>本帧录制的 <see cref="DstCopyFrameOp"/> 数量（为 0 时编码器可跳过整帧扫描）。</summary>
    public int DstCopyOpCount => _dstCopyOpUsed;

    /// <summary>本帧录制的 <see cref="RenderLayerFrameOp"/> 数量（为 0 时编码器可跳过离屏层前置提升扫描）。</summary>
    public int RenderLayerOpCount => _renderLayerOpUsed;

    /// <summary>本帧引用的零拷贝外部 GPU 表面（编码前 Acquire、编码后 Release、提交后 NotifyConsumed）。</summary>
    public List<ExternalSurfaceRef> ExternalSurfaces { get; } = new();

    /// <summary>本帧经软件兜底位图路径绘制的外部 GPU 表面帧（提交后 NotifyConsumed）。</summary>
    public List<GpuSurfaceFrame> FallbackConsumedFrames { get; } = new();

    public ExternalSurfaceRef RegisterExternalSurface(GpuTexture texture, in ExternalGpuFrameSync sync, GpuSurfaceFrame frame)
    {
        for (int i = 0; i < ExternalSurfaces.Count; i++)
        {
            var existing = ExternalSurfaces[i];
            if (ReferenceEquals(existing.Texture, texture) && ReferenceEquals(existing.Frame, frame))
                return existing;
        }
        ExternalSurfaceRef entry;
        if (_externalRefPoolUsed < _externalRefPool.Count)
        {
            entry = _externalRefPool[_externalRefPoolUsed++];
            entry.Reset(texture, in sync, frame);
        }
        else
        {
            entry = new ExternalSurfaceRef();
            entry.Reset(texture, in sync, frame);
            _externalRefPool.Add(entry);
            _externalRefPoolUsed++;
        }
        ExternalSurfaces.Add(entry);
        return entry;
    }

    SolidTextRow[]? _textRows;
    int _textRowCount;
    uint _occupiedRows;
    internal ReadOnlySpan<SolidTextRow> TextRows => _textRows.AsSpan(0, _textRowCount);

    internal void NoteTextRow(int slot, long version, int offsetY, int first, int count)
    {
        // 同一帧可能反复绘制同一子列表。每槽只保留第一个提示，后续实例仍按原顺序上传。
        uint bit = 1u << slot;
        if ((_occupiedRows & bit) != 0) return;
        _occupiedRows |= bit;
        _textRows ??= new SolidTextRow[32];
        _textRows[_textRowCount++] = new SolidTextRow(version, slot, first, count, offsetY);
    }

    public void Reset(PixelRect mainRect)
    {
        InstanceCount = 0;
        _textRowCount = 0;
        _occupiedRows = 0;
        _solidPrefix = 0;
        PerspectiveInstanceCount = 0;
        TriangleInstanceCount = 0;
        _circleWords = CircleCount = 0;
        ClipShapeCount = 0;
        _needsReorder = false;
        Main.Reset(mainRect, null);
        Layers.Clear();
        ExternalSurfaces.Clear();
        FallbackConsumedFrames.Clear();
        for (int i = 0; i < _targetPoolUsed; i++) _targetPool[i].ClearReferences();
        _targetPoolUsed = 0;
        for (int i = 0; i < _drawOpUsed; i++) _drawOpPool[i].ClearReferences();
        _drawOpUsed = 0;
        _dstCopyOpUsed = 0;
        for (int i = 0; i < _renderLayerOpUsed; i++) _renderLayerOpPool[i].ClearReferences();
        _renderLayerOpUsed = 0;
        for (int i = 0; i < _copyToLayerOpUsed; i++) _copyToLayerOpPool[i].ClearReferences();
        _copyToLayerOpUsed = 0;
        for (int i = 0; i < _externalRefPoolUsed; i++) _externalRefPool[i].ClearReferences();
        _externalRefPoolUsed = 0;
    }

    public FrameTarget RentTarget(PixelRect rect, GpuTexture? texture = null)
    {
        FrameTarget target;
        if (_targetPoolUsed < _targetPool.Count)
        {
            target = _targetPool[_targetPoolUsed++];
            target.Reset(rect, texture);
        }
        else
        {
            target = new FrameTarget(rect, texture);
            _targetPool.Add(target);
            _targetPoolUsed++;
        }
        return target;
    }

    public DrawFrameOp RentDrawOp(int first, int count, CoverageSource coverage, LutSource lut, Atlas.AtlasPage? clip, GpuBlendState blend, DstCopyFrameOp? copyOp = null, GpuPipelineKind pipeline = GpuPipelineKind.Quad, PixelRect bounds = default)
    {
        DrawFrameOp op;
        if (_drawOpUsed < _drawOpPool.Count) op = _drawOpPool[_drawOpUsed++];
        else { op = new DrawFrameOp(); _drawOpPool.Add(op); _drawOpUsed++; }
        op.First = first;
        op.Last = first + count - 1;
        op.Count = count;
        op.Bounds = bounds;
        op.Coverage = coverage;
        op.Lut = lut;
        op.Clip = clip;
        op.Blend = blend;
        op.CopyOp = copyOp;
        op.Pipeline = pipeline;
        return op;
    }

    public DstCopyFrameOp RentDstCopyOp(PixelRect copyRect)
    {
        DstCopyFrameOp op;
        if (_dstCopyOpUsed < _dstCopyOpPool.Count) op = _dstCopyOpPool[_dstCopyOpUsed++];
        else { op = new DstCopyFrameOp(); _dstCopyOpPool.Add(op); _dstCopyOpUsed++; }
        op.CopyRect = copyRect;
        return op;
    }

    public RenderLayerFrameOp RentRenderLayerOp(FrameTarget layer)
    {
        RenderLayerFrameOp op;
        if (_renderLayerOpUsed < _renderLayerOpPool.Count)
        {
            op = _renderLayerOpPool[_renderLayerOpUsed++];
            op.Reset(layer);
        }
        else
        {
            op = new RenderLayerFrameOp(layer);
            _renderLayerOpPool.Add(op);
            _renderLayerOpUsed++;
        }
        return op;
    }

    public CopyToLayerFrameOp RentCopyToLayerOp(FrameTarget layer, PixelRect copyRect)
    {
        layer.CopiedFromParent = true;
        CopyToLayerFrameOp op;
        if (_copyToLayerOpUsed < _copyToLayerOpPool.Count)
        {
            op = _copyToLayerOpPool[_copyToLayerOpUsed++];
            op.Reset(layer, copyRect);
        }
        else
        {
            op = new CopyToLayerFrameOp(layer, copyRect);
            _copyToLayerOpPool.Add(op);
            _copyToLayerOpUsed++;
        }
        return op;
    }

    void GrowInstances(int required)
    {
        int minimum = _instances.Length < 2 * StandardCapacity ? StandardCapacity : LargeCapacity;
        int capacity = Math.Max(required, Math.Max(minimum, _instances.Length * 2));
        Array.Resize(ref _instances, capacity);
        Array.Resize(ref _nextInstance, capacity);
    }

    public int Add(in GpuQuadInstance instance)
    {
        if (InstanceCount == _instances.Length) GrowInstances(InstanceCount + 1);
        int index = InstanceCount++;
        _instances[index] = instance;
        _nextInstance[index] = -1;
        return index;
    }

    /// <summary>在实例数组末尾就地预留槽位返回引用（不重复清零），调用方负责写入着色器读取的全部字段。</summary>
    // 写入 FrameEncoder 上传的同一块内存。调用者仅提交经过裁剪的有效前缀。
    public Span<GpuQuadInstance> GetInstanceSpan(int count)
    {
        int required = checked(InstanceCount + count);
        if (required > _instances.Length) GrowInstances(required);
        return _instances.AsSpan(InstanceCount, count);
    }

    public void CommitInstanceRun(int count, DrawFrameOp draw, PixelRect bounds)
    {
        int first = InstanceCount;
        InstanceCount += count;
        _nextInstance[InstanceCount - 1] = -1;
        // 新 draw 已包含第一个实例；旧 draw 从当前批次的首实例开始追加。
        if (draw.Last == first) { first++; count--; }
        if (count > 0) AppendContiguousRunToDrawOp(draw, first, count, bounds);
    }

    public ref GpuQuadInstance ReserveUninit(out int index)
    {
        if (InstanceCount == _instances.Length) GrowInstances(InstanceCount + 1);
        index = InstanceCount++;
        _nextInstance[index] = -1;
        return ref _instances[index];
    }

    /// <summary>将紧邻的一整段连续实例一次性挂入当前尾批，更新链指针与包围盒一次。</summary>
    public void AppendContiguousRunToDrawOp(DrawFrameOp op, int firstAdded, int countAdded, PixelRect runBounds)
    {
        int prev = op.Last;
        var next = _nextInstance;
        int end = firstAdded + countAdded;
        for (int idx = firstAdded; idx < end; idx++)
        {
            next[prev] = idx;
            prev = idx;
        }
        op.Last = end - 1;
        op.Count += countAdded;
        op.Bounds = op.Bounds.Union(runBounds);
    }

    /// <summary>在实例数组末尾就地预留并清零一个槽位返回引用，避免调用方在栈上构造 176B 结构体再整块拷贝。</summary>
    public ref GpuQuadInstance ReserveZeroed(out int index)
    {
        if (InstanceCount == _instances.Length) GrowInstances(InstanceCount + 1);
        index = InstanceCount++;
        _nextInstance[index] = -1;
        ref var slot = ref _instances[index];
        slot = default;
        return ref slot;
    }

    public void AppendToDrawOp(DrawFrameOp op, int index, PixelRect bounds, CoverageSource coverage, LutSource lut, Atlas.AtlasPage? clip)
    {
        if (op.Last + 1 != index) _needsReorder = true;
        _nextInstance[op.Last] = index;
        op.Last = index;
        op.Count++;
        op.Bounds = op.Bounds.Union(bounds);
        if (op.Coverage.IsEmpty) op.Coverage = coverage;
        if (op.Lut.IsEmpty) op.Lut = lut;
        op.Clip ??= clip;
    }

    /// <summary>已知同批次、同图集页且与前一个实例紧邻时的快路径追加（字形串循环热路径）。</summary>
    public void AppendContiguousToDrawOp(DrawFrameOp op, int index, PixelRect bounds)
    {
        _nextInstance[op.Last] = index;
        op.Last = index;
        op.Count++;
        op.Bounds = op.Bounds.Union(bounds);
    }

    public bool NeedsReorder => _needsReorder;

    /// <summary>
    /// 当向前回看合批使批次内的实例不再连续时，按各目标的操作顺序沿侵入式链表把实例紧凑拷贝到连续缓冲并更新每个
    /// <see cref="DrawFrameOp.First"/>；未发生乱序合并时零拷贝直接返回。
    /// </summary>
    public void FinalizeOrder()
    {
        if (!_needsReorder) return;
        _textRowCount = 0; // 旧的连续下标不再可用。
        // 重排只会打散部分验证的前缀，已判定整帧兼容或不兼容时仍可沿用。
        if (_solidPrefix > 0 && _solidPrefix < InstanceCount) _solidPrefix = 0;
        if (_reorderedInstances.Length < _instances.Length)
            _reorderedInstances = new GpuQuadInstance[_instances.Length];
        int cursor = 0;
        ReorderTarget(Main, ref cursor);
        for (int i = 0; i < Layers.Count; i++)
            ReorderTarget(Layers[i], ref cursor);
        (_instances, _reorderedInstances) = (_reorderedInstances, _instances);
        System.Diagnostics.Debug.Assert(cursor == InstanceCount);
        InstanceCount = cursor;
        _needsReorder = false;
    }

    void ReorderTarget(FrameTarget target, ref int cursor)
    {
        var src = _instances;
        var dst = _reorderedInstances;
        var next = _nextInstance;
        var ops = target.Ops;
        for (int i = 0; i < ops.Count; i++)
        {
            if (ops[i] is not DrawFrameOp draw || draw.Pipeline is GpuPipelineKind.PerspectiveQuad or GpuPipelineKind.CircleRun or GpuPipelineKind.CapsuleRun or GpuPipelineKind.TriangleMesh) continue;
            int start = cursor;
            int idx = draw.First;
            int remaining = draw.Count;
            while (remaining > 0)
            {
                int runStart = idx;
                int runLen = 1;
                while (runLen < remaining && next[idx] == idx + 1)
                {
                    idx++;
                    runLen++;
                }
                if (runLen == 1)
                {
                    dst[cursor++] = src[runStart];
                }
                else
                {
                    Array.Copy(src, runStart, dst, cursor, runLen);
                    cursor += runLen;
                }
                idx = next[idx];
                remaining -= runLen;
            }
            draw.First = start;
            draw.Last = cursor - 1;
        }
    }

    public ref GpuQuadInstance At(int index)
    {
        _solidPrefix = 0; // 外部可能通过返回的引用修改实例。
        return ref _instances[index];
    }

    /// <summary>调用者保证刚写入的 [first, InstanceCount) 全部兼容纯色管线。只需检查前方的未分类区间。</summary>
    public void ConfirmSolidRun(int first)
    {
        if (_solidPrefix < 0 || first >= InstanceCount) return;
        System.Diagnostics.Debug.Assert(FrameEncoder.CanUseSolidQuads(Instances.Slice(first)));
        _solidPrefix = first <= _solidPrefix || FrameEncoder.CanUseSolidQuads(Instances.Slice(_solidPrefix, first - _solidPrefix))
            ? InstanceCount : -1;
    }

    public bool CanUseSolidQuads() => InstanceCount > 0 && _solidPrefix >= 0
        && (_solidPrefix == InstanceCount || FrameEncoder.CanUseSolidQuads(Instances.Slice(_solidPrefix)));

    /// <summary>同一批次中 <paramref name="index"/> 之后的实例（<see cref="FinalizeOrder"/> 之前有效）；末尾为 −1。</summary>
    public int NextInstance(int index) => _nextInstance[index];
}

/// <summary>一个渲染目标：主目标（纹理在编码时给出）或离屏图层（编码时从纹理池租用，合成后归还）。</summary>
internal sealed class FrameTarget
{
    public FrameTarget(PixelRect rect, GpuTexture? texture)
    {
        Rect = rect;
        Texture = texture;
    }

    /// <summary>目标覆盖的设备像素区域；纹理左上角对应 Rect 的左上角。</summary>
    public PixelRect Rect { get; private set; }

    public GpuTexture? Texture { get; set; }

    /// <summary>离屏图层的纹理像素格式（默认 RGBA8；半透明胶囊描边覆盖率图层使用 R8Unorm）。</summary>
    public GpuTextureFormat Format { get; set; } = GpuTextureFormat.Rgba8Unorm;

    public List<FrameOp> Ops { get; } = new();

    /// <summary>编码时：还有多少个绘制操作要读取本目标的纹理（为 0 时归还给纹理池）。</summary>
    internal int Uses;

    /// <summary>纹理已经渲染（或拷贝）完成：再次出现的 <see cref="RenderLayerFrameOp"/> 跳过它。</summary>
    internal bool Rendered;

    /// <summary>保留层缓存纹理：编码结束后不归还给 <see cref="TexturePool"/>。</summary>
    internal bool Retained;

    /// <summary>跨帧缓存条目：由它提供纹理（<see cref="Retained"/> 为 true）；内容变化以其版本号标识。</summary>
    internal RetainedTargetCache.Entry? RetainedEntry;

    /// <summary>内容由 <see cref="CopyToLayerFrameOp"/> 从父目标拷贝而来，<see cref="Ops"/> 不描述它。</summary>
    internal bool CopiedFromParent;

    /// <summary>目标由单个 Replace 实例完整覆盖（如滤镜中间层），渲染通道可用 <see cref="GpuLoadAction.DontCare"/> 免清屏。</summary>
    internal bool FullCoverReplace;

    internal void Reset(PixelRect rect, GpuTexture? texture)
    {
        Rect = rect;
        Texture = texture;
        Format = GpuTextureFormat.Rgba8Unorm;
        Ops.Clear();
        Uses = 0;
        Rendered = false;
        Retained = false;
        FullCoverReplace = false;
        RetainedEntry = null;
        CopiedFromParent = false;
    }

    internal void ClearReferences()
    {
        Texture = null;
        RetainedEntry = null;
        Ops.Clear();
    }
}

/// <summary>槽位 0 的纹理来源：<see cref="Atlas.AtlasPage"/>（掩码 / 字形）或 <see cref="FrameTarget"/>（图层）；<c>default</c> 表示未绑定。</summary>
internal union CoverageSource(Atlas.AtlasPage, FrameTarget)
{
    public bool IsEmpty => Value is null;

    public GpuTexture? Texture => this switch
    {
        Atlas.AtlasPage p => p.Texture,
        FrameTarget t => t.Texture,
        null => null,
    };

    public static bool Compatible(CoverageSource a, CoverageSource b) =>
        a.Value is null || b.Value is null || ReferenceEquals(a.Value, b.Value);
}

/// <summary>一帧中登记的外部零拷贝 GPU 纹理及其跨 API 同步信息。</summary>
internal sealed class ExternalSurfaceRef
{
    public GpuTexture Texture = null!;
    public ExternalGpuFrameSync Sync;
    public GpuSurfaceFrame Frame = null!;
    public bool Acquired;

    public void Reset(GpuTexture texture, in ExternalGpuFrameSync sync, GpuSurfaceFrame frame)
    {
        Texture = texture;
        Sync = sync;
        Frame = frame;
        Acquired = false;
    }

    public void ClearReferences()
    {
        Texture = null!;
        Sync = default;
        Frame = null!;
        Acquired = false;
    }
}

/// <summary>槽位 1 的纹理来源：<see cref="Atlas.GradientLuts.LutPage"/>、<see cref="Atlas.ImageTextures.Entry"/>、<see cref="FrameTarget"/> 或 <see cref="ExternalSurfaceRef"/>；<c>default</c> 表示未绑定。</summary>
internal union LutSource(Atlas.GradientLuts.LutPage, Atlas.ImageTextures.Entry, FrameTarget, ExternalSurfaceRef)
{
    public bool IsEmpty => Value is null;

    public GpuTexture? Texture => this switch
    {
        Atlas.GradientLuts.LutPage l => l.Texture,
        Atlas.ImageTextures.Entry i => i.Texture,
        FrameTarget t => t.Texture,
        ExternalSurfaceRef e => e.Texture,
        null => null,
    };

    public static bool Compatible(LutSource a, LutSource b)
    {
        // 外部纹理批次不与普通实例合批，以免 AcquireExternalSync 超时跳过外部纹理时误伤同批其他实例
        if (a.Value is ExternalSurfaceRef || b.Value is ExternalSurfaceRef)
            return ReferenceEquals(a.Value, b.Value);
        return a.Value is null || b.Value is null || ReferenceEquals(a.Value, b.Value);
    }
}

/// <summary>帧内的一个操作（C# 15 封闭继承层次）。</summary>
internal closed class FrameOp;

/// <summary>一批连续的实例绘制。</summary>
internal sealed class DrawFrameOp : FrameOp
{
    public int First;
    public int Last;
    public int Count;
    /// <summary>本批次所有实例边界的并集（用于向前回看合批时的精确重叠检测）。</summary>
    public PixelRect Bounds;
    /// <summary>槽位 0 的纹理来源：<see cref="Atlas.AtlasPage"/>（掩码 / 字形）或 <see cref="FrameTarget"/>（图层）；空值时绑定占位纹理。</summary>
    public CoverageSource Coverage;
    /// <summary>槽位 1：<see cref="Atlas.GradientLuts.LutPage"/>、位图纹理（<see cref="Atlas.ImageTextures.Entry"/>）或滤镜的第二输入（<see cref="FrameTarget"/>）。</summary>
    public LutSource Lut;
    /// <summary>槽位 2：裁剪蒙版所在的 <see cref="Atlas.AtlasPage"/>。</summary>
    public Atlas.AtlasPage? Clip;
    public GpuBlendState Blend;
    public GpuPipelineKind Pipeline;
    /// <summary>读目标的绘制：它所依赖的 <see cref="DstCopyFrameOp"/>（着色器常量取其区域左上角）。</summary>
    public DstCopyFrameOp? CopyOp;

    internal void ClearReferences()
    {
        Coverage = default;
        Lut = default;
        Clip = null;
        CopyOp = null;
    }
}

/// <summary>把目标的 <see cref="CopyRect"/> 拷贝到目标拷贝纹理（读目标的混合模式需要），会打断渲染通道。</summary>
internal sealed class DstCopyFrameOp : FrameOp
{
    public PixelRect CopyRect;
}

/// <summary>渲染图层 <see cref="Layer"/> 的内容（在它的合成之前），会打断已打开的渲染通道。</summary>
internal sealed class RenderLayerFrameOp(FrameTarget layer) : FrameOp
{
    public FrameTarget Layer { get; private set; } = layer;
    internal void Reset(FrameTarget layer) => Layer = layer;
    internal void ClearReferences() => Layer = null!;
}

/// <summary>
/// 把当前目标的 <see cref="CopyRect"/> 拷贝到新租用的纹理，作为 <see cref="Layer"/> 的内容（背景滤镜的输入，格式与当前目标相同），
/// 会打断渲染通道。
/// </summary>
internal sealed class CopyToLayerFrameOp(FrameTarget layer, PixelRect copyRect) : FrameOp
{
    public FrameTarget Layer { get; private set; } = layer;
    public PixelRect CopyRect { get; private set; } = copyRect;
    internal void Reset(FrameTarget layer, PixelRect copyRect) { Layer = layer; CopyRect = copyRect; }
    internal void ClearReferences() => Layer = null!;
}
