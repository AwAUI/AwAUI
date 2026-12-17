using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

internal sealed partial class FrameRecorder
{
    // The general path cache owns immutable paths. Animated inline geometry instead
    // keeps one bounded array per draw position, never an entry per animation tick.
    const int CurveSlots = 8;
    CurveMask[]? _curveMasks;
    int _curveIndex;
    readonly List<Vector2> _curveStrokePoints = [with(capacity: 64)];

    struct CurveMask
    {
        public AtlasSlot Slot;
        public Point[]? Knots;
        public int Count;
        public Matrix3x2 Transform;
        public PixelRect Area;
        public float Baseline;
        public Stroke? Stroke;
        public bool Smooth, AntiAlias;
    }

    static void NormalizeMask(in Matrix3x2 ctm, PixelRect area, out Matrix3x2 normCtm, out PixelRect normArea)
    {
        int tx = 0, ty = 0;
        normCtm = ctm;
        normArea = area;
        if (MathF.Abs(ctm.M31) < 1e7f && MathF.Abs(ctm.M32) < 1e7f)
        {
            tx = (int)MathF.Floor(ctm.M31);
            ty = (int)MathF.Floor(ctm.M32);
            if (tx != 0 || ty != 0)
            {
                normCtm = new Matrix3x2(ctm.M11, ctm.M12, ctm.M21, ctm.M22, ctm.M31 - tx, ctm.M32 - ty);
                normArea = new PixelRect(area.X - tx, area.Y - ty, area.Width, area.Height);
            }
        }
    }

    void EmitCurveMask(scoped ReadOnlySpan<Point> knots, in DrawCurveCmd c, in PaintData paint,
        object? brush, Stroke? stroke, bool aa)
    {
        var ctm = _state.Ctm;
        if (_state.Clip.IsEmpty || (stroke is not null && ctm.MaxScale() <= 0)) return;
        var bounds = stroke is null ? Rect.FromLTRB(c.Bounds.Left, MathF.Min(c.Bounds.Top, c.Baseline),
            c.Bounds.Right, MathF.Max(c.Bounds.Bottom, c.Baseline)) : c.Bounds.Inflate(stroke.Outset);
        var area = PixelRect.RoundOut(bounds.TransformBounds(ctm)).Intersect(_state.Clip.Bounds);
        var q = new GpuQuadInstance();
        if (area.IsEmpty || !SetPaint(ref q, paint, brush, out var lut, out var mode)) return;
        NormalizeMask(ctm, area, out var matrix, out var box);
        bool smooth = (c.Parts & CurveFlags.Smooth) != 0;
        int index = _curveIndex++;
        bool cache = index < CurveSlots && knots.Length <= 4096 && stroke?.Dashes is null;
        if (cache)
        {
            _curveMasks ??= new CurveMask[CurveSlots];
            ref var hit = ref _curveMasks[index];
            if (hit.Slot.IsValid && hit.Area == box && hit.Transform == matrix && hit.Baseline == c.Baseline &&
                hit.Smooth == smooth && hit.AntiAlias == aa && ReferenceEquals(hit.Stroke, stroke) &&
                hit.Count == knots.Length && knots.SequenceEqual(hit.Knots.AsSpan(0, hit.Count)))
            {
                EmitMask(ref q, hit.Slot, area.X, area.Y, area, lut, mode);
                return;
            }
        }
        if (!Allocate(box.Width, box.Height, out var slot)) return;
        // Consume the span now: the frame buffer can be reset as soon as Record returns.
        if (stroke is null)
            Flattener.FlattenArea(knots, smooth, c.Baseline, matrix, _poly, CullRect.FromPixels(box, 1));
        else
        {
            float tolerance = Flattener.DefaultTolerance / matrix.MaxScale();
            var cull = RasterContext.LocalCull(box, matrix, stroke);
            _polylinePool.Clear();
            Flattener.FlattenCurve(knots, tolerance, stroke.Dashes is null ? cull : null, _polylinePool.Rent().Points);
            _poly.Clear();
            if (!Stroker.Stroke(_polylinePool, stroke, tolerance, _poly, stroke.Dashes is null ? null : cull, _curveStrokePoints))
                Degrade($"Dash pattern produces more than {Stroker.MaxDashPieces} visible dashes; stroked as a solid line.");
            _poly.Transform(matrix);
        }
        slot.Clear();
        _rasterizer.Fill(_poly, FillRule.NonZero, aa, box, _byteSink.Reset(slot.Page.Shadow, slot.Offset, slot.Page.Width, box));
        slot.Commit();
        PathMasksRasterized++;
        if (cache && !slot.Page.IsTransient)
        {
            ref var entry = ref _curveMasks![index];
            if (entry.Knots is null || entry.Knots.Length < knots.Length) entry.Knots = new Point[knots.Length];
            knots.CopyTo(entry.Knots);
            entry.Count = knots.Length;
            entry.Area = box;
            entry.Transform = matrix;
            entry.Baseline = c.Baseline;
            entry.Stroke = stroke;
            entry.Smooth = smooth;
            entry.AntiAlias = aa;
            entry.Slot = slot;
        }
        EmitMask(ref q, slot, area.X, area.Y, area, lut, mode);
    }
}
