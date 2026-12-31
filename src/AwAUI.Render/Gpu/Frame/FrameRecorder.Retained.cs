using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

// 跨帧复用离屏结果：背景滤镜（内容没变时不再拷贝目标与重新模糊）与放不进图集的大阴影。
internal sealed partial class FrameRecorder
{
    /// <summary>背景滤镜结果的跨帧缓存；为 null 时每帧重新执行（单元测试、无设备）。</summary>
    public RetainedTargetCache? RetainedBackdrops { get; init; }

    /// <summary>大阴影覆盖率的跨帧缓存；为 null 时始终用解析阴影着色器。</summary>
    public RetainedTargetCache? RetainedShadows { get; init; }

    /// <summary>单个保留结果的字节上限。</summary>
    const long MaxRetainedTargetBytes = 8L << 20;

    /// <summary>小于这么多像素的阴影直接用解析着色器：缓存省下的填充量抵不上一次离屏渲染与额外的绑定。</summary>
    const long MinRetainedShadowPixels = 1 << 16;

    readonly RetainedSignature _signature = new();
    PixelRect _recordArea;
    Color _recordBackground;
    int _backdropOrdinal;

    void BeginRetained(Color background)
    {
        _recordBackground = background;
        _backdropOrdinal = 0;
        RetainedBackdrops?.BeginRecord(_frame);
        RetainedShadows?.BeginRecord(_frame);
    }

    /// <summary>
    /// 把「背景滤镜的结果由什么决定」写进 <see cref="_signature"/>：滤镜与几何参数，以及此前画进主目标、与 <paramref name="copyRect"/>
    /// 相交的全部实例。含有无法按值比较的内容（外部表面、透视、读回父目标的图层）时返回 false。
    /// </summary>
    bool TryDescribeBackdrop(in DrawBackdropCmd c, Filter filter, in Matrix3x2 ctm, PixelRect copyRect, PixelRect area)
    {
        // 局部重画时目标中 area 之外的像素来自更早的帧，录制器不知道它们是什么
        if (!ReferenceEquals(_target, _graph.Main) || !ContainsRect(_recordArea, copyRect)) return false;
        var s = _signature;
        s.Reset(filter);
        return s.Write(_window) && s.Write(copyRect) && s.Write(area) && s.Write(ctm) && s.Write(c.Shape) && s.Write(_recordBackground)
            && DescribeOps(_target.Ops, copyRect);
    }

    bool DescribeOps(List<FrameOp> ops, PixelRect? region)
    {
        for (int i = 0; i < ops.Count; i++)
        {
            switch (ops[i])
            {
                case DrawFrameOp draw:
                    if (region is { } r && !Intersects(r, draw.Bounds)) continue;
                    if (!DescribeDraw(draw, region)) return false;
                    break;
                // 目标拷贝只搬运已经描述过的像素；图层与背景拷贝在读取它们的绘制处描述
                case DstCopyFrameOp or RenderLayerFrameOp or CopyToLayerFrameOp:
                    break;
            }
        }
        return true;
    }

    bool DescribeDraw(DrawFrameOp draw, PixelRect? region)
    {
        // 圆批次、胶囊批次、透视四边形与三角形网格使用单独的实例布局
        if (draw.Pipeline is GpuPipelineKind.PerspectiveQuad or GpuPipelineKind.CircleRun or GpuPipelineKind.CapsuleRun or GpuPipelineKind.TriangleMesh) return false;
        var s = _signature;
        bool header = false;
        int index = draw.First;
        for (int n = 0; n < draw.Count; n++, index = _graph.NextInstance(index))
        {
            var q = _graph.At(index);
            if (region is { } r && !(q.Bounds.X < r.Right && r.X < q.Bounds.Z && q.Bounds.Y < r.Bottom && r.Y < q.Bounds.W)) continue;
            if (!header)
            {
                if (!s.Write((uint)draw.Pipeline << 8 | (uint)draw.Blend)) return false;
                header = true;
            }

            int clipShape = (int)q.Clip.W;
            // 裁剪形状按内容比较：它在本帧数组中的下标会随前面的绘制变化。滤镜实例的 Clip 是参数，不是下标
            bool hasClipShape = q.Kinds.Shape != QuadShape.Filter && clipShape > 0;
            if (hasClipShape) q.Clip.W = 1;
            // 就地写入的实例（ReserveUninit）不清零着色器不读的字段，其中是上一帧的残留
            if (q.Kinds.Shape == QuadShape.Rect && q.Kinds.Paint == QuadPaint.Solid)
                q.RadiiX = q.RadiiY = q.Paint0 = q.Paint1 = q.Texture = q.Extra = default;
            else if (q.Kinds.Shape == QuadShape.Capsule && (q.Kinds.Paint & 0xFu) == QuadPaint.Solid)
                q.RadiiX = q.RadiiY = q.Paint0 = q.Paint1 = q.Texture = default;
            else if (q.Kinds.Shape == QuadShape.Mask && q.Texture.Z == 0)
                q.Shape = q.RadiiX = q.RadiiY = default;
            if (!s.Write(q)) return false;
            if (hasClipShape && !s.Write(_graph.ClipShapes[clipShape - 1])) return false;
            if (q.Kinds.Shape != QuadShape.Filter && q.Clip.Z != 0 && !DescribePage(draw.Clip)) return false;

            if (q.Kinds.Shape is QuadShape.Mask or QuadShape.Layer or QuadShape.Filter && !DescribeCoverage(draw.Coverage)) return false;
            if (q.Kinds.Shape == QuadShape.Filter)
            {
                if (!draw.Lut.IsEmpty && (draw.Lut is not FrameTarget second || !DescribeTarget(second))) return false;
                continue;
            }
            switch (q.Kinds.Paint & 0xF)
            {
                case QuadPaint.Solid:
                    break;
                case QuadPaint.Image:
                    if (draw.Lut is not ImageTextures.Entry image || !s.WriteReference(image)) return false;
                    break;
                default:
                    // 查找表的行会被回收后就地改写：行对象随每次分配新建，按引用比较即可识别
                    if (draw.Lut is not GradientLuts.LutPage page || (uint)(int)q.Paint0.W >= GradientLuts.RowsPerPage
                        || page.Owner[(int)q.Paint0.W] is not { } row || !s.WriteReference(row)) return false;
                    break;
            }
        }
        return true;
    }

    bool DescribeCoverage(CoverageSource source) => source switch
    {
        AtlasPage page => DescribePage(page),
        FrameTarget target => DescribeTarget(target),
        null => false,
    };

    /// <summary>图集页内的区域在同一代数里只写一次：页引用 + 代数 + 实例里的偏移唯一确定掩码内容。</summary>
    bool DescribePage(AtlasPage? page) => page is not null && _signature.WriteReference(page) && _signature.Write(page.Generation);

    bool DescribeTarget(FrameTarget target)
    {
        if (target.Retained)
            return target.RetainedEntry is { } entry && _signature.WriteReference(entry) && _signature.Write(entry.Version);
        // 内容拷贝自父目标的图层没有自己的操作
        return !target.CopiedFromParent && _signature.Write(target.Rect) && _signature.Write((int)target.Format) && DescribeOps(target.Ops, null);
    }

    FrameTarget RentRetained(RetainedTargetCache.Entry entry)
    {
        var target = _graph.RentTarget(entry.Rect, entry.Texture);
        target.Retained = target.Rendered = true;
        target.RetainedEntry = entry;
        return target;
    }

    /// <summary>
    /// 折叠后仍放不进图集的大外阴影（高密度屏上的浮层，σ 可达数十像素）：解析着色器每像素约 72 次 exp()，静止时也要每帧重算。
    /// 同一阴影第二帧起渲染成一张 R8 覆盖率纹理，之后每像素只剩一次读取。键不含整数平移与颜色，移动或变色仍然命中。
    /// </summary>
    bool TryEmitRetainedShadow(in GpuQuadInstance analytic, PixelRect full, PixelRect outRect, Rect box, ClipInfo clip)
    {
        if (RetainedShadows is not { } cache) return false;
        long pixels = (long)full.Width * full.Height;
        if (pixels is < MinRetainedShadowPixels or > MaxRetainedTargetBytes || full.Width > _maxTextureSize || full.Height > _maxTextureSize) return false;

        var origin = new Vector4(full.X, full.Y, full.X, full.Y);
        var rect = new PixelRect(0, 0, full.Width, full.Height);
        var coverage = analytic;
        coverage.Bounds = Box(rect);
        coverage.Shape -= origin;
        coverage.Paint0 -= origin;
        coverage.Color = Vector4.One;
        coverage.Clip = default;
        _signature.Reset();
        if (!_signature.Write(coverage)) return false;

        FrameTarget layer;
        if (cache.TryHit(_signature) is { } hit)
        {
            layer = RentRetained(hit);
        }
        else if (cache.ReserveOnRepeat(_signature, rect) is { } entry)
        {
            layer = _graph.RentTarget(rect);
            layer.Format = GpuTextureFormat.R8Unorm;
            layer.FullCoverReplace = true;
            layer.Retained = true;
            layer.RetainedEntry = entry;
            _graph.Layers.Add(layer);
            int index = _graph.Add(coverage);
            _instancePixels += pixels;
            layer.Ops.Add(_graph.RentDrawOp(index, 1, default, default, null, GpuBlendState.Replace, null, GpuPipelineKind.Quad, rect));
            _target.Ops.Add(_graph.RentRenderLayerOp(layer));
            _dstOp = null;
        }
        else
        {
            return false;
        }

        var q = new GpuQuadInstance
        {
            Bounds = Box(outRect),
            Color = analytic.Color,
            Texture = new Vector4(-full.X, -full.Y, 0, 0),
            Kinds = new QuadKinds { Shape = QuadShape.Mask },
        };
        // 被原盒完全盖住的中心恒为 0，不必混合
        if (!TryEmitHollowStrips(ref q, outRect, box, analytic.Paint1, analytic.Texture, default, BlendMode.SrcOver, clip, layer))
            Emit(ref q, layer, default, BlendMode.SrcOver, clip);
        return true;
    }
}
