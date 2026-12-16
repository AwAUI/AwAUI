using System;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

internal sealed partial class FrameRecorder
{
    // 单色圆共用画刷、半径、裁剪和管线。保留混合顺序，直接写到整帧上传区。
    bool FillSolidCircleRun(scoped ReadOnlySpan<Point> centers, float radius, in PaintData paint,
        bool aa, long maxInstancePixels)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty) return true;
        var ctm = _state.Ctm;
        var q = new GpuQuadInstance();
        if (!SetPaint(ref q, paint, null, out _, out _)) return true;
        q.Kinds.Shape = QuadShape.RoundRect;
        if (!aa) q.Kinds.Paint |= QuadPaint.Aliased;
        q.RadiiX = new Vector4(radius * ctm.M11);
        q.RadiiY = new Vector4(radius * ctm.M22);
        if (clip.ShapeIndex >= 0) q.Clip.W = clip.ShapeIndex + 1;

        int first = _graph.InstanceCount;
        int capacity = Math.Min(MaxInstancesPerFrame - _graph.TotalInstanceCount, centers.Length);
        bool compact = _supportsCircleRuns && aa && clip.ShapeIndex < 0 && centers.Length >= 16;
        var shapes = compact ? _graph.BeginCircles(capacity, Box(clip.Bounds), q.Color,
            new Vector4(q.RadiiX.X, q.RadiiY.X, 0, 0)) : default;
        var output = compact ? default : _graph.GetInstanceSpan(capacity);
        int written = 0;
        PixelRect bounds = default;
        bool completed = true;
        for (int i = 0; i < centers.Length; i++)
        {
            // 提交前实例数尚未更新，单独检查本次预留的上限。
            if (i != 0 && (written == capacity || !ConsumeDrawBudget(maxInstancePixels)))
            {
                completed = false;
                break;
            }
            var p = centers[i];
            var rect = new Rect(p.X - radius, p.Y - radius, radius * 2, radius * 2);
            var dev = rect.TransformBounds(ctm);
            var area = PixelRect.RoundOut(dev).Intersect(clip.Bounds);
            if (area.IsEmpty) continue;
            if (compact) shapes[written] = Box(dev);
            else
            {
                q.Bounds = Box(area);
                q.Shape = Box(dev);
                output[written] = q;
            }
            written++;
            bounds = written == 1 ? area : bounds.Union(area);
            _instancePixels += (long)area.Width * area.Height;
        }
        if (written != 0 && compact)
            _target.Ops.Add(_graph.EndCircles(written, bounds));
        else if (written != 0)
        {
            var pipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
            var ops = _target.Ops;
            if (ops.Count > 0 && ops[^1] is DrawFrameOp tail && tail.Last == first - 1
                && tail.Pipeline == pipeline && tail.CopyOp is null && tail.Coverage.IsEmpty
                && tail.Blend == GpuBlendState.PremultipliedOver && tail.Lut.IsEmpty && tail.Clip is null)
            {
                _graph.CommitInstanceRun(written, tail, bounds);
            }
            else
            {
                var draw = _graph.RentDrawOp(first, 1, default, default, null, GpuBlendState.PremultipliedOver, null, pipeline, bounds);
                _graph.CommitInstanceRun(written, draw, bounds);
                ops.Add(draw);
            }
        }
        if (!completed && written == capacity) return ConsumeDrawBudget(maxInstancePixels);
        return completed;
    }
}
