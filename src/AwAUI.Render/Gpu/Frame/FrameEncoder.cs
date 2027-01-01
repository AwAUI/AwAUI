using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Interop;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

/// <summary>
/// 把 <see cref="FrameGraph"/> 编码成 RHI 命令：先上传（图集脏区、查找表、整帧实例数组一次），再按操作顺序编码主目标。
/// 渲染通道在第一次绘制时才打开；图层（<see cref="RenderLayerFrameOp"/>）与目标拷贝（<see cref="DstCopyFrameOp"/>）
/// 会结束已打开的通道，之后以 Load 重新打开。图层纹理在编码图层时租用、在它的合成绘制编码之后归还：
/// 同一队列上的命令按序执行，归还后的复用总是发生在合成读取之后。冗余的管线、纹理与常量绑定被跳过。
/// </summary>
internal sealed class FrameEncoder : IDisposable
{
    readonly GpuDevice _device;
    readonly TexturePool _pool;
    readonly Action<string>? _degraded;
    readonly List<GpuSurfaceFrame> _consumedFrames = new();
    GpuTexture? _placeholder;
    GpuTexture? _dstRgba, _dstBgra;
    long _dstRgbaLastUsed, _dstBgraLastUsed;
    GpuCommandList _commands = null!;
    GpuBufferRange _instances;
    GpuBufferRange _perspectiveInstances;
    GpuBufferRange _triangleInstances;
    GpuBufferRange _circleInstances;
    GpuBufferRange _clipShapes;
    GpuPipelineKind _fastPipeline;
    long _frame;

    public FrameEncoder(GpuDevice device, TexturePool pool, Action<string>? degraded = null)
    {
        _device = device;
        _pool = pool;
        _degraded = degraded;
    }

    public int DrawCalls { get; private set; }
    public int RenderPasses { get; private set; }
    public int DstCopies { get; private set; }
    public long UploadBytes { get; private set; }

    /// <summary>最近一次成功编码消费的外部 GPU 表面帧（供后端在命令提交后触发 <see cref="GpuSurfaceFrame.NotifyConsumed"/>）。</summary>
    public IReadOnlyList<GpuSurfaceFrame> ConsumedFrames => _consumedFrames;

    /// <summary>1×1 透明纹理：管线读取的槽位都必须绑定。</summary>
    GpuTexture Placeholder()
    {
        if (_placeholder is not null) return _placeholder;
        _placeholder = _device.CreateTexture(new GpuTextureDesc(1, 1, GpuTextureFormat.Rgba8Unorm, GpuTextureUsage.Sampled, "AwAUI placeholder"));
        Span<byte> zero = stackalloc byte[4];
        zero.Clear();
        _commands.UploadTextureImmediate(_placeholder, new PixelRect(0, 0, 1, 1), zero, 4);
        return _placeholder;
    }

    public void Encode(GpuCommandList commands, FrameGraph graph, GpuTexture mainTexture, GpuLoadAction mainLoad, Color clear,
        MaskAtlas atlas, GradientLuts luts, long frame, ImageTextures? images = null, MaskAtlas? lcdAtlas = null)
    {
        DrawCalls = RenderPasses = DstCopies = 0;
        _consumedFrames.Clear();
        _commands = commands;
        _mainTexture = mainTexture;
        _frame = frame;
        long uploaded = 0;
        Placeholder();
        graph.FinalizeOrder();
        graph.Main.Texture = mainTexture;
        PrepareDstTextures(graph, mainTexture.Format);
        CountUses(graph);

        atlas.Upload(commands, ref uploaded);
        lcdAtlas?.Upload(commands, ref uploaded);
        luts.Upload(commands, ref uploaded);
        images?.Upload(commands, ref uploaded);
        // 实例合批及模板重放完成后统一选择，避免按字形切换管线。任一复杂实例都沿用原管线。
        _fastPipeline = _device.Capabilities.SupportsSolidQuads && graph.CanUseSolidQuads()
            ? GpuPipelineKind.QuadSolid : GpuPipelineKind.QuadFast;
        // 仅限无图层、无额外依赖的完整单批。必须保持原始叠放顺序和清屏语义。
        if (_fastPipeline == GpuPipelineKind.QuadSolid && mainLoad == GpuLoadAction.Clear
            && commands is ISolidFrameEncoder encoder
            && GetSingleSolidDraw(graph, mainTexture.Size) is { } draw
            && encoder.TryEncodeSolidFrame(mainTexture, draw.Coverage.Texture ?? _placeholder!, clear, graph.Instances, graph.TextRows, out int bytes))
        {
            DrawCalls = RenderPasses = 1;
            UploadBytes = uploaded + bytes;
            _commands = null!;
            return;
        }
        var instances = MemoryMarshal.AsBytes(graph.Instances);
        _instances = instances.Length > 0 ? commands.Upload(instances) : default;
        uploaded += instances.Length;
        var perspectiveInstances = MemoryMarshal.AsBytes(graph.PerspectiveInstances);
        _perspectiveInstances = perspectiveInstances.Length > 0 ? commands.Upload(perspectiveInstances) : default;
        uploaded += perspectiveInstances.Length;
        var triangleInstances = MemoryMarshal.AsBytes(graph.TriangleInstances);
        _triangleInstances = triangleInstances.Length > 0 ? commands.Upload(triangleInstances) : default;
        uploaded += triangleInstances.Length;
        // 着色器只在实例引用时读裁剪形状数组，但槽位必须绑定：没有形状时绑定实例缓冲
        var clips = MemoryMarshal.AsBytes(graph.ClipShapes);
        var circles = MemoryMarshal.AsBytes(graph.CircleData);
        _circleInstances = circles.IsEmpty ? default : commands.Upload(circles);
        uploaded += circles.Length;
        var fallbackBuffer = _instances.Buffer is not null ? _instances
            : _perspectiveInstances.Buffer is not null ? _perspectiveInstances
            : _triangleInstances.Buffer is not null ? _triangleInstances : _circleInstances;
        _clipShapes = clips.Length > 0 ? commands.Upload(clips) : fallbackBuffer;
        uploaded += clips.Length;
        UploadBytes = uploaded;

        var externals = graph.ExternalSurfaces;
        for (int i = 0; i < externals.Count; i++)
        {
            var ext = externals[i];
            ext.Acquired = commands.AcquireExternalSync(ext.Texture, in ext.Sync);
            if (!ext.Acquired)
                _degraded?.Invoke("External GPU surface sync acquisition timed out or failed; surface skipped.");
        }

        bool completed = false;
        try
        {
            EncodeTarget(graph.Main, mainLoad, clear, graph.RenderLayerOpCount > 0);
            completed = true;
            for (int i = 0; i < graph.Layers.Count; i++) graph.Layers[i].RetainedEntry?.Commit();
        }
        finally
        {
            for (int i = 0; i < externals.Count; i++)
            {
                var ext = externals[i];
                if (ext.Acquired)
                {
                    commands.ReleaseExternalSync(ext.Texture, in ext.Sync);
                    if (completed) _consumedFrames.Add(ext.Frame);
                }
            }
            if (completed)
            {
                for (int i = 0; i < graph.FallbackConsumedFrames.Count; i++)
                    _consumedFrames.Add(graph.FallbackConsumedFrames[i]);
            }
            _commands = null!;
            _instances = _perspectiveInstances = _circleInstances = _clipShapes = default;
        }
    }

    // 录制完成后才知道整帧是否仅有这一批。开启可写交换链和实际编码共用同一前置条件。
    internal static DrawFrameOp? GetSingleSolidDraw(FrameGraph graph, PixelSize size) =>
        graph.Layers.Count == 0 && graph.ExternalSurfaces.Count == 0 && graph.FallbackConsumedFrames.Count == 0
        && graph.Main.Rect == new PixelRect(0, 0, size.Width, size.Height)
        && graph.Main.Ops is [DrawFrameOp { Pipeline: GpuPipelineKind.QuadFast, Blend: GpuBlendState.PremultipliedOver,
            First: 0, CopyOp: null, Clip: null } draw] && draw.Count == graph.InstanceCount && draw.Lut.IsEmpty
            ? draw : null;

    internal static bool CanUseSolidQuads(ReadOnlySpan<GpuQuadInstance> instances)
    {
        foreach (ref readonly var q in instances)
        {
            if (q.Kinds.Paint != QuadPaint.Solid || q.Kinds.Blend != 0 || q.Clip.Z != 0 || q.Clip.W != 0)
                return false;
            if (q.Kinds.Shape is QuadShape.Rect or QuadShape.RoundRect) continue;
            if (q.Kinds.Shape != QuadShape.Mask || q.Texture.Z != 0) return false;
        }
        return !instances.IsEmpty;
    }

    /// <summary>
    /// 用一个渲染通道把 <paramref name="source"/> 逐像素铺满同尺寸的 <paramref name="destination"/>：
    /// 给不能作为 <see cref="GpuCommandList.CopyTexture"/> 目标的交换链图像用。
    /// </summary>
    public void DrawTexture(GpuCommandList commands, GpuTexture source, GpuTexture destination)
    {
        _commands = commands;
        try
        {
            var placeholder = Placeholder();
            var quad = new GpuQuadInstance
            {
                Bounds = new Vector4(0, 0, destination.Width, destination.Height),
                Color = new Vector4(1, 0, 0, 0),
                Kinds = new QuadKinds { Shape = QuadShape.Layer },
            };
            var instance = commands.Upload(MemoryMarshal.AsBytes(new ReadOnlySpan<GpuQuadInstance>(in quad)));
            var pass = commands.BeginRenderPass(new GpuRenderPassDesc(destination, GpuLoadAction.DontCare, default));
            RenderPasses++;
            pass.SetBuffer(GpuQuadUniforms.InstanceSlot, instance);
            pass.SetBuffer(GpuQuadUniforms.ClipShapeSlot, instance);
            pass.SetPipeline(_device.Capabilities.SupportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad, GpuBlendState.Replace);
            pass.SetTexture(GpuQuadUniforms.CoverageTextureSlot, source);
            pass.SetTexture(GpuQuadUniforms.GradientTextureSlot, placeholder);
            pass.SetTexture(GpuQuadUniforms.ClipTextureSlot, placeholder);
            pass.SetTexture(GpuQuadUniforms.DstTextureSlot, placeholder);
            SetUniforms(pass, new GpuQuadUniforms { Target = new Vector4(0, 0, 2f / destination.Width, 2f / destination.Height) });
            pass.DrawInstanced(GpuQuadUniforms.VertexCount, 1, 0);
            DrawCalls++;
            pass.End();
        }
        finally
        {
            _commands = null!;
        }
    }

    /// <summary>
    /// 统计每个离屏目标被多少个绘制操作读取（槽位 0 与 1）：最后一次读取编码之后纹理归还给纹理池。
    /// 普通图层只被它的合成读取一次；滤镜的中间图像可能被读取两次（投影的原图）。
    /// </summary>
    static void CountUses(FrameGraph graph)
    {
        graph.Main.Uses = 0;
        graph.Main.Rendered = true;
        var layers = graph.Layers;
        if (layers.Count == 0) return;
        for (int i = 0; i < layers.Count; i++)
        {
            var l = layers[i];
            l.Uses = 0;
            l.Rendered = false;
        }
        static void Count(FrameTarget t)
        {
            var ops = t.Ops;
            for (int i = 0; i < ops.Count; i++)
            {
                if (ops[i] is not DrawFrameOp draw) continue;
                if (draw.Coverage is FrameTarget a) a.Uses++;
                if (draw.Lut is FrameTarget b && !(draw.Coverage is FrameTarget c && ReferenceEquals(b, c))) b.Uses++;
            }
        }
        Count(graph.Main);
        for (int i = 0; i < layers.Count; i++) Count(layers[i]);
    }

    void Release(FrameTarget t)
    {
        if (t.Retained || --t.Uses > 0 || t.Texture is null || ReferenceEquals(t.Texture, _mainTexture)) return;
        _pool.Return(t.Texture);
        t.Texture = null;
    }

    GpuTexture? _mainTexture;

    /// <summary>为每种目标格式准备够大的目标拷贝纹理（同一帧内顺序复用同一张）。</summary>
    void PrepareDstTextures(FrameGraph graph, GpuTextureFormat mainFormat)
    {
        int rw = 0, rh = 0, bw = 0, bh = 0;
        if (graph.DstCopyOpCount > 0)
        {
            void Scan(FrameTarget t, GpuTextureFormat f)
            {
                var ops = t.Ops;
                for (int i = 0; i < ops.Count; i++)
                {
                    if (ops[i] is not DstCopyFrameOp dstCopy) continue;
                    if (f == GpuTextureFormat.Bgra8Unorm) { bw = Math.Max(bw, dstCopy.CopyRect.Width); bh = Math.Max(bh, dstCopy.CopyRect.Height); }
                    else { rw = Math.Max(rw, dstCopy.CopyRect.Width); rh = Math.Max(rh, dstCopy.CopyRect.Height); }
                }
            }
            Scan(graph.Main, mainFormat);
            var layers = graph.Layers;
            for (int i = 0; i < layers.Count; i++) Scan(layers[i], GpuTextureFormat.Rgba8Unorm);
        }
        const long DstTextureMaxIdleFrames = 24;
        if (rw > 0 && rh > 0)
        {
            _dstRgba = Ensure(_dstRgba, rw, rh, GpuTextureFormat.Rgba8Unorm);
            _dstRgbaLastUsed = _frame;
        }
        else if (_dstRgba is not null && _frame - _dstRgbaLastUsed > DstTextureMaxIdleFrames)
        {
            _dstRgba.Dispose();
            _dstRgba = null;
        }
        if (bw > 0 && bh > 0)
        {
            _dstBgra = Ensure(_dstBgra, bw, bh, GpuTextureFormat.Bgra8Unorm);
            _dstBgraLastUsed = _frame;
        }
        else if (_dstBgra is not null && _frame - _dstBgraLastUsed > DstTextureMaxIdleFrames)
        {
            _dstBgra.Dispose();
            _dstBgra = null;
        }
    }

    GpuTexture? Ensure(GpuTexture? current, int w, int h, GpuTextureFormat format)
    {
        if (w == 0 || h == 0) return current;
        if (current is not null && current.Width >= w && current.Height >= h) return current;
        int nw = Math.Max(w, current?.Width ?? 0), nh = Math.Max(h, current?.Height ?? 0);
        current?.Dispose();
        return _device.CreateTexture(new GpuTextureDesc(nw, nh, format, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "AwAUI dst copy"));
    }

    /// <summary>一个目标的编码状态：值类型零堆分配，渲染通道按需打开，记录已绑定的状态以跳过冗余调用。</summary>
    struct TargetState
    {
        public GpuRenderPass? Pass;
        public GpuLoadAction NextLoad;
        public Color Clear;
        public bool HasPipeline, HasUniforms;
        public GpuPipelineKind Pipeline;
        public GpuBlendState Blend;
        public int BoundInstanceKind; // 0 = 未绑定，1 = Quad 实例，2 = PerspectiveQuad 实例，3 = CircleRun 实例
        public GpuTexture? Coverage, Lut, Clip, Dst;
        public Vector4 DstOrigin;
    }

    void EncodeTarget(FrameTarget target, GpuLoadAction load, Color clear, bool hasRenderLayers)
    {
        var texture = target.Texture!;
        var dst = texture.Format == GpuTextureFormat.Bgra8Unorm ? _dstBgra : _dstRgba;
        var placeholder = _placeholder!;
        var uniforms = new GpuQuadUniforms
        {
            Target = new Vector4(target.Rect.X, target.Rect.Y, 2f / texture.Width, 2f / texture.Height),
        };
        var st = new TargetState { NextLoad = load, Clear = clear };

        const long MaxHoistBytes = 16L << 20;
        const int MaxHoistLayers = 16;

        void HoistIndependentLayers(int startIndex)
        {
            long hoistedBytes = 0;
            int hoistedCount = 0;
            var ops = target.Ops;
            for (int j = startIndex; j < ops.Count; j++)
            {
                var nextOp = ops[j];
                if (nextOp is CopyToLayerFrameOp or DstCopyFrameOp)
                    break;
                if (nextOp is not RenderLayerFrameOp rl)
                    continue;
                var layer = rl.Layer;
                if (layer.Rendered) continue;
                if (layer.Uses <= 0)
                {
                    layer.Rendered = true;
                    continue;
                }
                long bpp = GpuTexture.BytesPerPixel(layer.Format);
                long estBytes = (long)Math.Max(1, layer.Rect.Width) * Math.Max(1, layer.Rect.Height) * bpp;
                if (hoistedCount > 0 && (hoistedCount >= MaxHoistLayers || hoistedBytes + estBytes > MaxHoistBytes))
                    break;
                layer.Rendered = true;
                layer.Texture = layer.RetainedEntry is { } retained
                    ? retained.BeginRender(_device, layer.Rect.Width, layer.Rect.Height, layer.Format)
                    : _pool.Rent(layer.Rect.Width, layer.Rect.Height, layer.Format, _frame);
                EncodeTarget(layer, layer.FullCoverReplace ? GpuLoadAction.DontCare : GpuLoadAction.Clear, default, hasRenderLayers);
                hoistedBytes += (long)layer.Texture.Width * layer.Texture.Height * bpp;
                hoistedCount++;
            }
        }

        // 在打开本目标的第一个渲染通道之前，批量前置编码全部不依赖本目标像素的离屏图层（如 preserve-3d 多面卡片），
        // 避免交替渲染离屏层与主目标导致主帧缓冲 TBDR RenderPass 被反复打断（Load/Store 带宽倍增）
        if (hasRenderLayers)
            HoistIndependentLayers(0);

        var opsList = target.Ops;
        for (int opIdx = 0; opIdx < opsList.Count; opIdx++)
        {
            var op = opsList[opIdx];
            switch (op)
            {
                case RenderLayerFrameOp renderLayer:
                {
                    var layer = renderLayer.Layer;
                    // 滤镜的中间图像或已前置编码的离屏图层：只渲染一次
                    if (layer.Rendered) continue;
                    EndPass(ref st);
                    HoistIndependentLayers(opIdx);
                    continue;
                }
                case CopyToLayerFrameOp copyToLayer:
                {
                    if (st.Pass is null && st.NextLoad == GpuLoadAction.Clear) st.Pass = BeginPass(texture, ref st);
                    EndPass(ref st);
                    var layer = copyToLayer.Layer;
                    layer.Rendered = true;
                    var r = copyToLayer.CopyRect;
                    layer.Texture = _pool.Rent(r.Width, r.Height, texture.Format, _frame);
                    _commands.CopyTexture(texture, new PixelRect(r.X - target.Rect.X, r.Y - target.Rect.Y, r.Width, r.Height), layer.Texture, 0, 0);
                    if (layer.Uses <= 0)
                    {
                        _pool.Return(layer.Texture);
                        layer.Texture = null;
                    }
                    continue;
                }
                case DstCopyFrameOp dstCopy:
                {
                    // 还没清屏的目标要先清，否则拷贝到的是旧内容
                    if (st.Pass is null && st.NextLoad == GpuLoadAction.Clear) st.Pass = BeginPass(texture, ref st);
                    EndPass(ref st);
                    var src = new PixelRect(dstCopy.CopyRect.X - target.Rect.X, dstCopy.CopyRect.Y - target.Rect.Y, dstCopy.CopyRect.Width, dstCopy.CopyRect.Height);
                    _commands.CopyTexture(texture, src, dst!, 0, 0);
                    DstCopies++;
                    continue;
                }
                case DrawFrameOp draw:
                {
                    if (draw.Lut is ExternalSurfaceRef ext && !ext.Acquired) continue;
                    var pass = st.Pass ??= BeginPass(texture, ref st);
                    int wantBuffer = draw.Pipeline switch
                    {
                        GpuPipelineKind.PerspectiveQuad => 2,
                        GpuPipelineKind.CircleRun or GpuPipelineKind.CapsuleRun => 3,
                        GpuPipelineKind.TriangleMesh => 4,
                        _ => 1,
                    };
                    if (st.BoundInstanceKind != wantBuffer)
                    {
                        var range = wantBuffer switch
                        {
                            2 => _perspectiveInstances,
                            3 => _circleInstances,
                            4 => _triangleInstances,
                            _ => _instances,
                        };
                        if (range.Buffer is not null) pass.SetBuffer(GpuQuadUniforms.InstanceSlot, range);
                        st.BoundInstanceKind = wantBuffer;
                    }
                    if (st.Pipeline != draw.Pipeline || st.Blend != draw.Blend || !st.HasPipeline)
                    {
                        pass.SetPipeline(draw.Pipeline == GpuPipelineKind.QuadFast ? _fastPipeline : draw.Pipeline, draw.Blend);
                        st.Pipeline = draw.Pipeline;
                        st.Blend = draw.Blend;
                        st.HasPipeline = true;
                    }
                    Bind(pass, GpuQuadUniforms.CoverageTextureSlot, draw.Coverage.Texture ?? placeholder, ref st.Coverage);
                    if (draw.Pipeline != GpuPipelineKind.PerspectiveQuad)
                        Bind(pass, GpuQuadUniforms.GradientTextureSlot, draw.Lut.Texture ?? placeholder, ref st.Lut);
                    Bind(pass, GpuQuadUniforms.ClipTextureSlot, draw.Clip?.Texture ?? placeholder, ref st.Clip);
                    Bind(pass, GpuQuadUniforms.DstTextureSlot, draw.CopyOp is not null ? dst! : placeholder, ref st.Dst);
                    var dstOrigin = draw.CopyOp is { } copy ? new Vector4(copy.CopyRect.X, copy.CopyRect.Y, 0, 0) : default;
                    if (!st.HasUniforms || st.DstOrigin != dstOrigin)
                    {
                        uniforms.Dst = dstOrigin;
                        SetUniforms(pass, uniforms);
                        st.DstOrigin = dstOrigin;
                        st.HasUniforms = true;
                    }
                    int vertexCount = draw.Pipeline == GpuPipelineKind.TriangleMesh
                        ? GpuTriangleInstance.VertexCount
                        : GpuQuadUniforms.VertexCount;
                    pass.DrawInstanced(vertexCount, draw.Count, draw.First);
                    DrawCalls++;

                    // 图层的合成（或滤镜的最后一次读取）已经编码：纹理可以给后面的图层复用
                    if (draw.Coverage is FrameTarget composited)
                    {
                        Release(composited);
                        if (composited.Texture is null) st.Coverage = null;
                    }
                    if (draw.Lut is FrameTarget second && !(draw.Coverage is FrameTarget same && ReferenceEquals(second, same)))
                    {
                        Release(second);
                        if (second.Texture is null) st.Lut = null;
                    }
                    break;
                }
            }
        }
        // 没有任何绘制的目标也要执行清屏
        if (st.Pass is null && st.NextLoad == GpuLoadAction.Clear) st.Pass = BeginPass(texture, ref st);
        EndPass(ref st);
    }

    GpuRenderPass BeginPass(GpuTexture texture, ref TargetState st)
    {
        var pass = _commands.BeginRenderPass(new GpuRenderPassDesc(texture, st.NextLoad, st.Clear));
        RenderPasses++;
        if (_instances.Buffer is not null)
        {
            pass.SetBuffer(GpuQuadUniforms.InstanceSlot, _instances);
            st.BoundInstanceKind = 1;
        }
        else if (_perspectiveInstances.Buffer is not null)
        {
            pass.SetBuffer(GpuQuadUniforms.InstanceSlot, _perspectiveInstances);
            st.BoundInstanceKind = 2;
        }
        else
        {
            st.BoundInstanceKind = 0;
        }
        if (_clipShapes.Buffer is not null) pass.SetBuffer(GpuQuadUniforms.ClipShapeSlot, _clipShapes);
        st.NextLoad = GpuLoadAction.Load;
        st.HasPipeline = st.HasUniforms = false;
        st.Coverage = st.Lut = st.Clip = st.Dst = null;
        return pass;
    }

    static void EndPass(ref TargetState st)
    {
        if (st.Pass is null) return;
        st.Pass.End();
        st.Pass = null;
    }

    static unsafe void SetUniforms(GpuRenderPass pass, GpuQuadUniforms uniforms) =>
        pass.SetUniforms(GpuQuadUniforms.Slot, new ReadOnlySpan<byte>(&uniforms, sizeof(GpuQuadUniforms)));

    static void Bind(GpuRenderPass pass, int slot, GpuTexture texture, ref GpuTexture? current)
    {
        if (ReferenceEquals(current, texture)) return;
        pass.SetTexture(slot, texture);
        current = texture;
    }

    /// <summary>在非编码阶段立即释放目标拷贝临时纹理（<c>_dstRgba</c> / <c>_dstBgra</c>）。</summary>
    internal void TrimTransientTextures(bool includeRecent = true)
    {
        if (_commands is not null) return;
        if (_dstRgba is not null && (includeRecent || _frame - _dstRgbaLastUsed >= 4))
        {
            _dstRgba.Dispose();
            _dstRgba = null;
        }
        if (_dstBgra is not null && (includeRecent || _frame - _dstBgraLastUsed >= 4))
        {
            _dstBgra.Dispose();
            _dstBgra = null;
        }
    }

    public void Dispose()
    {
        _placeholder?.Dispose();
        _dstRgba?.Dispose();
        _dstBgra?.Dispose();
        _placeholder = _dstRgba = _dstBgra = null;
    }
}
