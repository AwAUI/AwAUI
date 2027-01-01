using System;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

// 字形串（DrawOp.DrawGlyphRun）。规则与掩码生成用软件后端的同一实现（GlyphRasterizer）：
// 「均匀正缩放 + 平移」且设备字号不超过 128px 时，每个字形按（字型、字形、设备字号桶、1/4 px 子像素 x、样式）光栅化为 A8 掩码，
// 掩码放进 GPU 图集，每个字形一个实例；y 对齐到整像素。其他变换、超大字号或超大掩码时整串（或单个字形）按路径填充。
// 彩色字形与软件后端同源：COLR v1 由 ColrPaintRasterizer 在 CPU 上光栅化成位图后按图片绘制（纹理按位图缓存），不需要额外的着色器。
internal sealed partial class FrameRecorder
{
    internal const float MaxCachedGlyphSize = GlyphRasterizer.MaxCachedGlyphSize;
    internal const int MaxGlyphMaskPixels = GlyphRasterizer.MaxGlyphMaskPixels;

    bool CanDrawLcd(GlyphStyle style, in PaintData paint, bool aa) =>
        _lcdGeometry is LcdPixelGeometry.Rgb or LcdPixelGeometry.Bgr
        && _supportsDualSourceBlend
        && _targetStartedOpaque
        && ReferenceEquals(_target, _graph.Main)
        && aa && paint.IsSolid && paint.Color.IsOpaque && paint.BlendMode == BlendMode.SrcOver
        && (style & GlyphStyle.SyntheticOblique) == 0
        && _state.Opacity == 1f && _layers.Count == 0;

    void DrawGlyphRunInline(FontFace face, float size, GlyphRunFlags runFlags, ReadOnlySpan<ushort> glyphs, ReadOnlySpan<float> xs, Point origin, in PaintData paint, object? brush, bool aa, FontVariation variation = default)
    {
        var clip = _state.Clip;
        int count = glyphs.Length;
        if (clip.IsEmpty || count == 0 || face.Metrics.UnitsPerEm <= 0) return;

        ColorGlyphTables colorTables;
        if (ReferenceEquals(_lastColorFace, face))
        {
            colorTables = _lastColorTables!;
        }
        else
        {
            colorTables = ColorGlyphTables.Get(face);
            _lastColorFace = face;
            _lastColorTables = colorTables;
        }
        if (colorTables.HasOpenTypeColorTables || !GlyphRasterizer.TryPlan(face, size, runFlags, _state.Ctm, aa, in paint, out var plan, out bool visible))
        {
            DrawGlyphRun(MaterializeInlineGlyphRun(face, size, runFlags, glyphs, xs, variation), origin, in paint, brush, aa);
            return;
        }
        if (!visible) return;

        bool lcd = CanDrawLcd(plan.Style, in paint, aa);
        var style = lcd ? plan.Style | GlyphStyle.Lcd : plan.Style;
        bool bgr = _lcdGeometry == LcdPixelGeometry.Bgr;

        var bucket = LookupGlyphBucket(face, variation, plan.SizeBucket, style, plan.BoldBucket);

        var bounds = clip.Bounds;
        float scale = plan.Scale;
        float tx = origin.X * scale + plan.TranslateX;
        float dy = origin.Y * scale + plan.TranslateY;
        if (!(Math.Abs(dy) < 1e7f)) return;
        int iy = (int)MathF.Floor(dy + 0.5f);

        bool allowFastBatch = !clip.HasMask && _cachedBackdropTarget is null;
        int glyphStart = _graph.InstanceCount;
        int clipShapeW = clip.ShapeIndex >= 0 ? clip.ShapeIndex + 1 : 0;
        DrawFrameOp? batchOp = null;
        Atlas.AtlasPage? batchPage = null;
        int start = allowFastBatch && !lcd && clipShapeW == 0 && count >= 3
            && paint.IsSolid && paint.BlendMode == BlendMode.SrcOver && brush is null
            ? AppendCachedGlyphs(glyphs, xs, default, scale, tx, iy, bounds, bucket, paint.Color,
                ref batchOp, ref batchPage) : 0;
        // 完整命中的水平字形串已经写入实例流，无需再准备逐字形的画刷与临时实例。
        if (start == count)
        {
            if (_supportsSolidQuads) _graph.ConfirmSolidRun(glyphStart);
            return;
        }

        var q = new GpuQuadInstance();
        bool hasPaint = false;
        LutSource lut = default;
        BlendMode mode = default;
        var fastMasks = bucket.Masks;
        var ops = _target.Ops;
        for (int i = start; i < count; i++)
        {
            float dx = xs[i] * scale + tx;
            if (!(Math.Abs(dx) < 1e7f)) continue;
            float fx = MathF.Floor(dx);
            int ix = (int)fx;
            int sub = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
            if (sub >= GlyphKey.SubpixelSteps) { ix++; sub = 0; }

            ushort gid = glyphs[i];
            GlyphMask? mask = gid < GlyphCache.FaceFastBucket.FastGlyphLimit ? fastMasks[(gid << 2) | sub] : bucket.LookupHigh(gid, sub);
            if (mask is not null)
            {
                _glyphCache.RecordFastHit(mask);
            }
            else
            {
                var key = new GlyphKey(face, variation, gid, plan.SizeBucket, (byte)sub, style, plan.BoldBucket);
                if (_glyphCache.TryGet(key, out mask))
                {
                    bucket.Store(mask);
                }
                else
                {
                    if (GlyphRasterizer.IsCulled(plan, ix, iy, bounds)) continue;
                    mask = _glyphRasterizer.Rasterize(key);
                    _glyphCache.Add(mask);
                    GlyphsRasterized++;
                }
            }
            if (mask.TooLarge)
            {
                batchOp = null;
                batchPage = null;
                DrawGlyphsAsPath(MaterializeInlineGlyphRun(face, size, runFlags, glyphs.Slice(i, 1), xs.Slice(i, 1), variation), origin, 0, 1, paint, brush, aa);
                glyphStart = _graph.InstanceCount; // 路径回退可能写入其他类型的实例。
                continue;
            }
            if (mask.IsEmpty) continue;
            int left = ix + mask.Left, top = iy + mask.Top;
            var rect = new PixelRect(left, top, mask.Width, mask.Height).Intersect(bounds);
            if (rect.IsEmpty) continue;
            if (!hasPaint)
            {
                if (!SetPaint(ref q, paint, brush, out lut, out mode)) return;
                hasPaint = true;
                if (mode != BlendMode.SrcOver) allowFastBatch = false;
                else
                {
                    q.Kinds.Shape = QuadShape.Mask;
                    q.Kinds.Blend = 0;
                    if (clipShapeW != 0) q.Clip.W = clipShapeW;
                }
            }
            if (lcd)
            {
                // 若主目标中先前有 Src/Clear 等操作挖出了非不透明区域且与本字形相交，该字形回退到 A8 灰度路径。
                if (!_nonOpaqueBounds.IsEmpty && !rect.Intersect(_nonOpaqueBounds).IsEmpty)
                {
                    batchOp = null;
                    batchPage = null;
                    EmitFallbackGrayGlyph(mask.Key, ix, iy, bounds, ref q, lut, mode);
                    continue;
                }
                if (!GlyphSlotLcd(mask, out var lcdSlot)) continue;
                if (allowFastBatch && batchOp is not null && ReferenceEquals(lcdSlot.Page, batchPage))
                {
                    ref var dst = ref _graph.ReserveUninit(out int idx);
                    dst.Bounds = new Vector4(rect.X, rect.Y, rect.Right, rect.Bottom);
                    dst.Color = q.Color;
                    dst.Paint0 = q.Paint0;
                    dst.Paint1 = q.Paint1;
                    dst.Extra = q.Extra;
                    dst.Texture = new Vector4(lcdSlot.X - left, lcdSlot.Y - top, 0, bgr ? 1f : 0f);
                    dst.Clip = clipShapeW != 0 && !clip.IsInsideSafeCore(rect) ? new Vector4(0f, 0f, 0f, clipShapeW) : default;
                    dst.Kinds = q.Kinds;
                    _graph.AppendContiguousToDrawOp(batchOp, idx, rect);
                    _instancePixels += (long)rect.Width * rect.Height;
                }
                else
                {
                    EmitLcdMask(ref q, lcdSlot, left, top, rect, bgr);
                    if (allowFastBatch && ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                        && tail.Last == _graph.InstanceCount - 1
                        && tail.Pipeline == GpuPipelineKind.QuadLcd
                        && tail.Coverage is Atlas.AtlasPage tailPage
                        && ReferenceEquals(tailPage, lcdSlot.Page))
                    {
                        batchOp = tail;
                        batchPage = lcdSlot.Page;
                    }
                    else
                    {
                        batchOp = null;
                        batchPage = null;
                    }
                }
                continue;
            }
            if (!GlyphSlot(mask, out var slot)) continue;
            if (allowFastBatch && batchOp is not null && ReferenceEquals(slot.Page, batchPage))
            {
                ref var dst = ref _graph.ReserveUninit(out int idx);
                dst.Bounds = new Vector4(rect.X, rect.Y, rect.Right, rect.Bottom);
                dst.Color = q.Color;
                dst.Paint0 = q.Paint0;
                dst.Paint1 = q.Paint1;
                dst.Extra = q.Extra;
                dst.Texture = new Vector4(slot.X - left, slot.Y - top, 0, 0);
                dst.Clip = clipShapeW != 0 && !clip.IsInsideSafeCore(rect) ? new Vector4(0f, 0f, 0f, clipShapeW) : default;
                dst.Kinds = q.Kinds;
                _graph.AppendContiguousToDrawOp(batchOp, idx, rect);
                _instancePixels += (long)rect.Width * rect.Height;
            }
            else
            {
                EmitMask(ref q, slot, left, top, rect, lut, mode);
                if (allowFastBatch && ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                    && tail.Last == _graph.InstanceCount - 1
                    && tail.Coverage is Atlas.AtlasPage tailPage
                    && ReferenceEquals(tailPage, slot.Page))
                {
                    batchOp = tail;
                    batchPage = slot.Page;
                }
                else
                {
                    batchOp = null;
                    batchPage = null;
                }
            }
        }
        if (_supportsSolidQuads && allowFastBatch && !lcd && clipShapeW == 0 && q.Kinds.Paint == QuadPaint.Solid)
            _graph.ConfirmSolidRun(glyphStart);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    GlyphCache.FaceFastBucket LookupGlyphBucket(FontFace face, FontVariation variation, int sizeBucket, GlyphStyle style, int boldBucket)
    {
        long gen = _glyphCache.BucketGeneration;
        var mru = _glyphBucketMru;
        if (_glyphBucketMruGeneration == gen)
        {
            for (int i = 0; i < mru.Length; i++)
            {
                ref readonly var e = ref mru[i];
                if (ReferenceEquals(e.Face, face)
                    && e.SizeBucket == sizeBucket
                    && e.Style == style
                    && e.BoldBucket == boldBucket
                    && e.Variation.Equals(variation)
                    && e.Bucket is not null)
                    return e.Bucket;
            }
        }
        else
        {
            Array.Clear(mru, 0, mru.Length);
            _glyphBucketMruGeneration = gen;
            _glyphBucketMruNext = 0;
        }
        var bucket = _glyphCache.GetOrCreateBucket(face, variation, sizeBucket, style, boldBucket);
        int slot = _glyphBucketMruNext;
        _glyphBucketMruNext = (slot + 1) & 3;
        mru[slot] = new GlyphBucketMru
        {
            Face = face,
            Variation = variation,
            SizeBucket = sizeBucket,
            Style = style,
            BoldBucket = boldBucket,
            Bucket = bucket,
        };
        return bucket;
    }

    static GlyphRun MaterializeInlineGlyphRun(FontFace face, float size, GlyphRunFlags flags, ReadOnlySpan<ushort> glyphs, ReadOnlySpan<float> xs, FontVariation variation = default)
    {
        var g = glyphs.ToArray();
        var p = new Point[g.Length];
        for (int i = 0; i < g.Length; i++) p[i] = new Point(xs[i], 0f);
        return GlyphRun.CreateOwned(face, size, g, p, flags, variation);
    }

    void DrawGlyphRun(GlyphRun run, Point origin, in PaintData paint, object? brush, bool aa)
    {
        var clip = _state.Clip;
        if (clip.IsEmpty || run.IsEmpty) return;
        if (run.Face.Metrics.UnitsPerEm <= 0) return;

        ColorGlyphTables colorTables;
        if (ReferenceEquals(_lastColorFace, run.Face))
        {
            colorTables = _lastColorTables!;
        }
        else
        {
            colorTables = ColorGlyphTables.Get(run.Face);
            _lastColorFace = run.Face;
            _lastColorTables = colorTables;
        }
        if (!GlyphRasterizer.TryPlan(run, _state.Ctm, aa, in paint, out var plan, out bool visible))
        {
            if (!colorTables.HasOpenTypeColorTables)
                DrawGlyphsAsPath(run, origin, 0, run.Count, paint, brush, aa);
            else
                DrawColorGlyphsAsPath(run, origin, paint, brush, aa, colorTables);
            return;
        }
        if (!visible) return;

        float deviceSize = run.Size * plan.Scale;
        var q = new GpuQuadInstance();
        bool hasPaint = false;
        LutSource lut = default;
        BlendMode mode = default;
        var bounds = clip.Bounds;
        var glyphs = run.Glyphs;
        int count = run.Count;

        // 快路径：绝大多数 UI 字体不含 OpenType 彩色字形表，将桶查找提到循环外并走 O(1) 直映数组，
        // 同时对同图集页的 SrcOver 字形直接紧邻追加到当前批次，避免逐字形 176B 结构体值传递与回看合批扫描。
        if (!colorTables.HasOpenTypeColorTables)
        {
            bool lcd = CanDrawLcd(plan.Style, in paint, aa);
            var style = lcd ? plan.Style | GlyphStyle.Lcd : plan.Style;
            bool bgr = _lcdGeometry == LcdPixelGeometry.Bgr;

            var bucket = LookupGlyphBucket(run.Face, run.Variation, plan.SizeBucket, style, plan.BoldBucket);
            var fastMasks = bucket.Masks;
            var positions = run.Positions;
            float scale = plan.Scale;
            float tx = origin.X * scale + plan.TranslateX;
            float ty = origin.Y * scale + plan.TranslateY;
            bool allowFastBatch = !clip.HasMask && _cachedBackdropTarget is null;
            int glyphStart = _graph.InstanceCount;
            int clipShapeW = clip.ShapeIndex >= 0 ? clip.ShapeIndex + 1 : 0;
            DrawFrameOp? batchOp = null;
            Atlas.AtlasPage? batchPage = null;
            var ops = _target.Ops;
            int start = allowFastBatch && !lcd && clipShapeW == 0 && count >= 3
                && paint.IsSolid && paint.BlendMode == BlendMode.SrcOver && brush is null
                ? AppendCachedGlyphs(glyphs, default, positions, scale, tx, ty, bounds, bucket, paint.Color,
                    ref batchOp, ref batchPage, run, style) : 0;

            for (int i = start; i < count; i++)
            {
                var pos = positions[i];
                float dx = pos.X * scale + tx;
                float dy = pos.Y * scale + ty;
                if (!(Math.Abs(dx) < 1e7f) || !(Math.Abs(dy) < 1e7f)) continue;
                float fx = MathF.Floor(dx);
                int ix = (int)fx;
                int sub = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
                if (sub >= GlyphKey.SubpixelSteps) { ix++; sub = 0; }
                int iy = (int)MathF.Floor(dy + 0.5f);

                ushort gid = glyphs[i];
                GlyphMask? mask = gid < GlyphCache.FaceFastBucket.FastGlyphLimit ? fastMasks[(gid << 2) | sub] : bucket.LookupHigh(gid, sub);
                if (mask is not null)
                {
                    _glyphCache.RecordFastHit(mask);
                }
                else
                {
                    var key = new GlyphKey(run.Face, run.Variation, gid, plan.SizeBucket, (byte)sub, style, plan.BoldBucket);
                    if (_glyphCache.TryGet(key, out mask))
                    {
                        bucket.Store(mask);
                    }
                    else
                    {
                        if (GlyphRasterizer.IsCulled(plan, ix, iy, bounds)) continue;
                        mask = _glyphRasterizer.Rasterize(key);
                        _glyphCache.Add(mask);
                        GlyphsRasterized++;
                    }
                }
                if (mask.TooLarge)
                {
                    batchOp = null;
                    batchPage = null;
                    DrawGlyphsAsPath(run, origin, i, 1, paint, brush, aa);
                    glyphStart = _graph.InstanceCount;
                    continue;
                }
                if (mask.IsEmpty) continue;
                int left = ix + mask.Left, top = iy + mask.Top;
                var rect = new PixelRect(left, top, mask.Width, mask.Height).Intersect(bounds);
                if (rect.IsEmpty) continue;
                if (!hasPaint)
                {
                    if (!SetPaint(ref q, paint, brush, out lut, out mode)) return;
                    hasPaint = true;
                    if (mode != BlendMode.SrcOver) allowFastBatch = false;
                    else
                    {
                        q.Kinds.Shape = QuadShape.Mask;
                        q.Kinds.Blend = 0;
                        if (clipShapeW != 0) q.Clip.W = clipShapeW;
                    }
                }
                if (lcd)
                {
                    if (!_nonOpaqueBounds.IsEmpty && !rect.Intersect(_nonOpaqueBounds).IsEmpty)
                    {
                        batchOp = null;
                        batchPage = null;
                        EmitFallbackGrayGlyph(mask.Key, ix, iy, bounds, ref q, lut, mode);
                        continue;
                    }
                    if (!GlyphSlotLcd(mask, out var lcdSlot)) continue;
                    if (allowFastBatch && batchOp is not null && ReferenceEquals(lcdSlot.Page, batchPage))
                    {
                        ref var dst = ref _graph.ReserveUninit(out int idx);
                        dst.Bounds = new Vector4(rect.X, rect.Y, rect.Right, rect.Bottom);
                        dst.Color = q.Color;
                        dst.Paint0 = q.Paint0;
                        dst.Paint1 = q.Paint1;
                        dst.Extra = q.Extra;
                        dst.Texture = new Vector4(lcdSlot.X - left, lcdSlot.Y - top, 0, bgr ? 1f : 0f);
                        dst.Clip = clipShapeW != 0 && !clip.IsInsideSafeCore(rect) ? new Vector4(0f, 0f, 0f, clipShapeW) : default;
                        dst.Kinds = q.Kinds;
                        _graph.AppendContiguousToDrawOp(batchOp, idx, rect);
                        _instancePixels += (long)rect.Width * rect.Height;
                    }
                    else
                    {
                        EmitLcdMask(ref q, lcdSlot, left, top, rect, bgr);
                        if (allowFastBatch && ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                            && tail.Last == _graph.InstanceCount - 1
                            && tail.Pipeline == GpuPipelineKind.QuadLcd
                            && tail.Coverage is Atlas.AtlasPage tailPage
                            && ReferenceEquals(tailPage, lcdSlot.Page))
                        {
                            batchOp = tail;
                            batchPage = lcdSlot.Page;
                        }
                        else
                        {
                            batchOp = null;
                            batchPage = null;
                        }
                    }
                    continue;
                }
                if (!GlyphSlot(mask, out var slot)) continue;
                if (allowFastBatch && batchOp is not null && ReferenceEquals(slot.Page, batchPage))
                {
                    ref var dst = ref _graph.ReserveUninit(out int idx);
                    dst.Bounds = new Vector4(rect.X, rect.Y, rect.Right, rect.Bottom);
                    dst.Color = q.Color;
                    dst.Paint0 = q.Paint0;
                    dst.Paint1 = q.Paint1;
                    dst.Extra = q.Extra;
                    dst.Texture = new Vector4(slot.X - left, slot.Y - top, 0, 0);
                    dst.Clip = clipShapeW != 0 && !clip.IsInsideSafeCore(rect) ? new Vector4(0f, 0f, 0f, clipShapeW) : default;
                    dst.Kinds = q.Kinds;
                    _graph.AppendContiguousToDrawOp(batchOp, idx, rect);
                    _instancePixels += (long)rect.Width * rect.Height;
                }
                else
                {
                    EmitMask(ref q, slot, left, top, rect, lut, mode);
                    if (allowFastBatch && ops.Count > 0 && ops[ops.Count - 1] is DrawFrameOp tail
                        && tail.Last == _graph.InstanceCount - 1
                        && tail.Coverage is Atlas.AtlasPage tailPage
                        && ReferenceEquals(tailPage, slot.Page))
                    {
                        batchOp = tail;
                        batchPage = slot.Page;
                    }
                    else
                    {
                        batchOp = null;
                        batchPage = null;
                    }
                }
            }
            if (_supportsSolidQuads && allowFastBatch && !lcd && clipShapeW == 0 && q.Kinds.Paint == QuadPaint.Solid)
                _graph.ConfirmSolidRun(glyphStart);
            return;
        }

        for (int i = 0; i < count; i++)
        {
            if (!GlyphRasterizer.TryPlace(plan, origin, i, out var key, out int ix, out int iy)) continue;

            // 优先级：COLR v1 → COLR v0 → 位图（sbix / CBDT）→ 轮廓
            if (colorTables.IsColrV1Glyph(glyphs[i]))
            {
                if (!GlyphRasterizer.IsCulled(plan, ix, iy, bounds)
                    && colorTables.TryGetColrV1Bitmap(run.Face, run.Variation, glyphs[i], key.DeviceSize, key.SubpixelX,
                        (plan.Style & GlyphStyle.SyntheticOblique) != 0, paint, out var v1, out var v1Rect) && v1 is not null)
                {
                    float opacity = paint.IsSolid ? paint.Color.A : 1f;
                    if (opacity > 0f) DrawImage(ColorGlyphTables.ColrV1ImageCommand(v1, v1Rect, ix, iy, plan, opacity), v1, aa);
                }
                continue;
            }

            if (colorTables.TryGetColrLayers(glyphs[i], out var layers))
            {
                if (!GlyphRasterizer.IsCulled(plan, ix, iy, bounds))
                {
                    foreach (var layer in layers)
                    {
                        ColorGlyphTables.ResolveLayerPaint(layer, paint, brush, out var layerPaint, out var layerBrush);
                        var layerKey = new GlyphKey(key.Face, key.Variation, layer.GlyphId, key.SizeBucket, key.SubpixelX, key.Style, key.BoldBucket);
                        if (!_glyphCache.TryGet(layerKey, out var layerMask))
                        {
                            layerMask = _glyphRasterizer.Rasterize(layerKey);
                            _glyphCache.Add(layerMask);
                            GlyphsRasterized++;
                        }
                        if (layerMask.TooLarge)
                        {
                            DrawSingleGlyphAsPath(run, origin, i, layer.GlyphId, layerPaint, layerBrush, aa);
                            continue;
                        }
                        if (layerMask.IsEmpty) continue;
                        int lLeft = ix + layerMask.Left, lTop = iy + layerMask.Top;
                        var lRect = new PixelRect(lLeft, lTop, layerMask.Width, layerMask.Height).Intersect(bounds);
                        if (lRect.IsEmpty) continue;
                        var lq = new GpuQuadInstance();
                        if (SetPaint(ref lq, layerPaint, layerBrush, out var lLut, out var lMode) && GlyphSlot(layerMask, out var lSlot))
                            EmitMask(ref lq, lSlot, lLeft, lTop, lRect, lLut, lMode);
                    }
                }
                continue;
            }

            if (colorTables.TryGetBitmapGlyph(run.Face, glyphs[i], run.Size, deviceSize, out var bmp, out var relDst) && bmp is not null)
            {
                float opacity = paint.IsSolid ? paint.Color.A : 1f;
                if (opacity > 0f)
                {
                    var pos = run.Positions[i];
                    var dst = new Rect(origin.X + pos.X + relDst.X, origin.Y + pos.Y + relDst.Y, relDst.Width, relDst.Height);
                    var src = new Rect(0, 0, bmp.Width, bmp.Height);
                    DrawImage(new DrawImageCmd(-1, src, dst, ImageSampling.Linear, opacity), bmp, aa);
                }
                continue;
            }

            if (!_glyphCache.TryGet(key, out var mask))
            {
                if (GlyphRasterizer.IsCulled(plan, ix, iy, bounds)) continue;
                mask = _glyphRasterizer.Rasterize(key);
                _glyphCache.Add(mask);
                GlyphsRasterized++;
            }
            if (mask.TooLarge)
            {
                DrawGlyphsAsPath(run, origin, i, 1, paint, brush, aa);
                continue;
            }
            if (mask.IsEmpty) continue;
            int left = ix + mask.Left, top = iy + mask.Top;
            var rect = new PixelRect(left, top, mask.Width, mask.Height).Intersect(bounds);
            if (rect.IsEmpty) continue;
            if (!hasPaint)
            {
                if (!SetPaint(ref q, paint, brush, out lut, out mode)) return;
                hasPaint = true;
            }
            if (GlyphSlot(mask, out var slot)) EmitMask(ref q, slot, left, top, rect, lut, mode);
        }
    }

    // 系统字体的数字和拉丁字母也可能使用高编号。二级表会核对完整字形编号和相位，
    // 槽冲突时由调用方在首个未命中处退回逐字形处理，不扩大每个字型的常驻表。
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    static GlyphMask? LookupMask(GlyphCache.FaceFastBucket bucket, int key) =>
        key < bucket.Masks.Length ? bucket.Masks[key] : bucket.LookupHigh((ushort)(key >> 2), key & 3);

    // 滚动时，多数字形来自同一张已绑定的图集。就地提交连续的缓存命中前缀，包围盒、
    // 图集热度与像素预算各更新一次。换页、未命中或实例缓冲耗尽时，余下部分仍走原录制路径。
    int AppendCachedGlyphs(ReadOnlySpan<ushort> glyphs, ReadOnlySpan<float> xs, ReadOnlySpan<Point> positions,
        float scale, float tx, float ty, PixelRect bounds, GlyphCache.FaceFastBucket bucket, Color color,
        ref DrawFrameOp? batchOp, ref Atlas.AtlasPage? batchPage, GlyphRun? run = null, GlyphStyle style = default)
    {
        var ops = _target.Ops;
        var pipeline = _supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad;
        if (ops.Count == 0 || ops[^1] is not DrawFrameOp tail || tail.Last != _graph.InstanceCount - 1
            || tail.CopyOp is not null || tail.Pipeline != pipeline || tail.Blend != GpuBlendState.PremultipliedOver
            || tail.Coverage is not Atlas.AtlasPage page)
            return 0;
        var solid = Atlas.GradientLuts.Premultiply(color);
        if (_state.Opacity < 1f) solid *= _state.Opacity;
        if (solid.W <= 0) return 0;

        var output = _graph.AvailableInstances;
        var kinds = new QuadKinds { Shape = QuadShape.Mask, Paint = QuadPaint.Solid };
        if (run is { Count: >= 16 and <= 64 } && Math.Abs(ty) < 1e7f
            && TryAppendHorizontalRun(run, style, bucket, scale, tx, (int)MathF.Floor(ty + 0.5f),
                bounds, page, tail, output, solid, kinds))
        {
            batchOp = tail;
            batchPage = page;
            return glyphs.Length;
        }
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        int right = bounds.Right, bottom = bounds.Bottom;
        int generation = page.Generation;
        long pixels = 0, touched = 0;
        int written = 0, i = 0;
        for (; i < glyphs.Length && written < output.Length; i++)
        {
            float dx;
            int iy;
            if (!xs.IsEmpty)
            {
                dx = xs[i] * scale + tx;
                iy = (int)ty; // 内联水平串已在外层完成 y 对齐。
            }
            else
            {
                var pos = positions[i];
                dx = pos.X * scale + tx;
                float dy = pos.Y * scale + ty;
                if (!(Math.Abs(dy) < 1e7f)) continue;
                iy = (int)MathF.Floor(dy + 0.5f);
            }
            if (!(Math.Abs(dx) < 1e7f)) continue;
            float fx = MathF.Floor(dx);
            int ix = (int)fx;
            int sub = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
            if (sub >= GlyphKey.SubpixelSteps) { ix++; sub = 0; }
            int key = (glyphs[i] << 2) | sub;
            var mask = LookupMask(bucket, key);
            bool fromMap = mask is null;
            if (mask is null && key >= bucket.Masks.Length) mask = _glyphCache.PeekHigh(bucket, glyphs[i], sub);
            if (mask is null || mask.TooLarge) break;
            ref readonly var slot = ref mask.Slot;
            if (!mask.IsEmpty && (!ReferenceEquals(slot.Page, page) || slot.Generation != generation)) break;
            if (fromMap)
            {
                _glyphCache.RecordLookupHit(mask);
                bucket.Store(mask);
            }
            else _glyphCache.RecordFastHit(mask);
            if (mask.IsEmpty) continue;
            int left = ix + mask.Left, top = iy + mask.Top;
            int l = Math.Max(left, bounds.X), t = Math.Max(top, bounds.Y);
            int r = Math.Min(left + mask.Width, right), b = Math.Min(top + mask.Height, bottom);
            if (l >= r || t >= b) continue;

            // 首个可见字形在常规路径中分别经 GlyphSlot 和 EmitMask 使用一次。
            long area = (long)slot.Width * slot.Height;
            touched += written == 0 ? area * 2 : area;
            pixels += (long)(r - l) * (b - t);
            x0 = Math.Min(x0, l);
            y0 = Math.Min(y0, t);
            x1 = Math.Max(x1, r);
            y1 = Math.Max(y1, b);
            ref var dst = ref output[written++];
            dst.Bounds = new Vector4(l, t, r, b);
            dst.Color = solid;
            dst.Paint0 = dst.Paint1 = dst.Extra = default;
            dst.Texture = new Vector4(slot.X - left, slot.Y - top, 0, 0);
            dst.Clip = default;
            dst.Kinds = kinds;
        }
        if (written > 0)
        {
            page.Touch(_frame, touched * page.BytesPerPixel);
            _instancePixels += pixels;
            _graph.CommitInstanceRun(written, tail, PixelRect.FromLTRB(x0, y0, x1, y1));
            batchOp = tail;
            batchPage = page;
        }
        return i;
    }

    // 垂直滚动只改变基线。只缓存不可变 GlyphRun 的几何，不保存图集页、掩码或可变的内联文本。
    // 首次遇到只登记，第二次才构建。每槽至多 64 个位置，换行、缩放和横向滚动自动失配。
    HorizontalRun?[]? _horizontalRuns;

    sealed class HorizontalRun(GlyphRun run)
    {
        public readonly WeakReference<GlyphRun> Run = new(run);
        public float Scale, Tx;
        public GlyphStyle Style;
        public PixelRect Bounds;
        public long Pixels, Touched;
        public readonly (int Key, Vector4 Rect)[] Glyphs = new (int, Vector4)[64];

        public bool Prepare(GlyphRun source, GlyphStyle style, GlyphCache.FaceFastBucket bucket, float scale, float tx)
        {
            Scale = 0;
            var ids = source.Glyphs;
            var positions = source.Positions;
            int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
            long pixels = 0, first = 0;
            for (int i = 0; i < ids.Length; i++)
            {
                var pos = positions[i];
                float dx = pos.X * scale + tx;
                if (pos.Y != 0 || !(Math.Abs(dx) < 1e7f)) return false;
                float fx = MathF.Floor(dx);
                int ix = (int)fx;
                int sub = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
                if (sub >= GlyphKey.SubpixelSteps) { ix++; sub = 0; }
                int key = (ids[i] << 2) | sub;
                if (LookupMask(bucket, key) is not { } mask || mask.TooLarge) return false;
                if (mask.IsEmpty) { Glyphs[i] = (key, default); continue; }
                int l = ix + mask.Left, t = mask.Top, r = l + mask.Width, b = t + mask.Height;
                Glyphs[i] = (key, new Vector4(l, t, r, b));
                x0 = Math.Min(x0, l);
                y0 = Math.Min(y0, t);
                x1 = Math.Max(x1, r);
                y1 = Math.Max(y1, b);
                long area = (long)mask.Width * mask.Height;
                if (pixels == 0) first = area;
                pixels += area;
            }
            if (pixels == 0) return false;
            Scale = scale;
            Tx = tx;
            Style = style;
            Bounds = PixelRect.FromLTRB(x0, y0, x1, y1);
            Pixels = pixels;
            Touched = pixels + first;
            return true;
        }
    }

    bool TryAppendHorizontalRun(GlyphRun source, GlyphStyle style, GlyphCache.FaceFastBucket bucket, float scale, float tx, int iy,
        PixelRect clip, Atlas.AtlasPage page, DrawFrameOp tail, Span<GpuQuadInstance> output, Vector4 solid, QuadKinds kinds)
    {
        if (output.Length < source.Count) return false;
        var cache = _horizontalRuns ??= new HorizontalRun?[32];
        // 两路组相联，命中后放在组首。长文本交替落入同一个槽时也能复用，
        // 槽位总数不增长，仍然只弱引用源串。
        int index = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(source) & 15;
        ref var entry = ref cache[index];
        if (entry is not { } run)
        {
            entry = new HorizontalRun(source);
            return false;
        }
        if (!run.Run.TryGetTarget(out var previous) || !ReferenceEquals(previous, source))
        {
            ref var other = ref cache[index + 16];
            var second = other;
            other = run;
            if (second is null)
            {
                entry = new HorizontalRun(source);
                return false;
            }
            run = entry = second;
            if (!run.Run.TryGetTarget(out previous) || !ReferenceEquals(previous, source))
            {
                run.Run.SetTarget(source);
                run.Scale = 0;
                return false;
            }
        }
        if ((scale != run.Scale || tx != run.Tx || style != run.Style)
            && !run.Prepare(source, style, bucket, scale, tx)) return false;
        var box = run.Bounds;
        if (box.X < clip.X || box.Right > clip.Right || box.Y + iy < clip.Y || box.Bottom + iy > clip.Bottom)
            return false;

        // 掩码可能在两帧之间被回收。验证完当前槽位后才提交实例、命中计数及图集热度。
        var offset = new Vector4(0, iy, 0, iy);
        var items = run.Glyphs.AsSpan(0, source.Count);
        int written = 0;
        foreach (ref readonly var item in items)
        {
            if (LookupMask(bucket, item.Key) is not { } mask || mask.TooLarge) return false;
            if (mask.IsEmpty) continue;
            ref readonly var slot = ref mask.Slot;
            if (!ReferenceEquals(slot.Page, page) || slot.Generation != page.Generation) return false;
            var rect = item.Rect + offset;
            ref var dst = ref output[written++];
            dst.Bounds = rect;
            dst.Color = solid;
            dst.Paint0 = dst.Paint1 = dst.Extra = default;
            dst.Texture = new Vector4(slot.X - rect.X, slot.Y - rect.Y, 0, 0);
            dst.Clip = default;
            dst.Kinds = kinds;
        }
        foreach (ref readonly var item in items) _glyphCache.RecordFastHit(LookupMask(bucket, item.Key)!);
        page.Touch(_frame, run.Touched * page.BytesPerPixel);
        _instancePixels += run.Pixels;
        _graph.CommitInstanceRun(written, tail, new PixelRect(box.X, box.Y + iy, box.Width, box.Height));
        return true;
    }

    /// <summary>字形掩码在图集中的位置；所在页被淘汰后从缓存的字节重新上传。</summary>
    bool GlyphSlot(GlyphMask mask, out Atlas.AtlasSlot slot)
    {
        if (mask.Slot.IsValid)
        {
            mask.Slot.Touch(_frame);
            slot = mask.Slot;
            return true;
        }
        if (!Allocate(mask.Width, mask.Height, out slot)) return false;
        var src = mask.Coverage!;
        var dst = slot.Page.Shadow;
        for (int y = 0; y < mask.Height; y++)
            Buffer.BlockCopy(src, y * mask.Width, dst, slot.Offset + y * slot.Page.Width, mask.Width);
        slot.Commit();
        if (!slot.Page.IsTransient) mask.Slot = slot;
        return true;
    }

    /// <summary>LCD 字形掩码（3 字节 RGB）写入 RGBA8 专页图集。</summary>
    bool GlyphSlotLcd(GlyphMask mask, out Atlas.AtlasSlot slot)
    {
        if (mask.Slot.IsValid && mask.Slot.Page.Format == GpuTextureFormat.Rgba8Unorm)
        {
            mask.Slot.Touch(_frame);
            slot = mask.Slot;
            return true;
        }
        if (!AllocateLcd(mask.Width, mask.Height, out slot)) return false;
        var src = mask.Coverage!;
        var dst = slot.Page.Shadow;
        int w = mask.Width, h = mask.Height;
        int dstRowBytes = slot.Page.RowBytes;
        int dstStart = slot.ByteOffset;
        for (int y = 0; y < h; y++)
        {
            int si = y * w * 3;
            int di = dstStart + y * dstRowBytes;
            for (int x = 0; x < w; x++, si += 3, di += 4)
            {
                dst[di] = src[si];
                dst[di + 1] = src[si + 1];
                dst[di + 2] = src[si + 2];
                dst[di + 3] = 255;
            }
        }
        slot.Commit();
        if (!slot.Page.IsTransient) mask.Slot = slot;
        return true;
    }

    void EmitFallbackGrayGlyph(in GlyphKey lcdKey, int ix, int iy, PixelRect bounds, ref GpuQuadInstance q, LutSource lut, BlendMode mode)
    {
        var grayKey = new GlyphKey(lcdKey.Face, lcdKey.Variation, lcdKey.Glyph, lcdKey.SizeBucket, lcdKey.SubpixelX, lcdKey.Style & ~GlyphStyle.Lcd, lcdKey.BoldBucket);
        if (!_glyphCache.TryGet(grayKey, out var grayMask))
        {
            grayMask = _glyphRasterizer.Rasterize(grayKey);
            _glyphCache.Add(grayMask);
            GlyphsRasterized++;
        }
        if (grayMask.IsEmpty || grayMask.TooLarge) return;
        int left = ix + grayMask.Left, top = iy + grayMask.Top;
        var rect = new PixelRect(left, top, grayMask.Width, grayMask.Height).Intersect(bounds);
        if (rect.IsEmpty) return;
        if (GlyphSlot(grayMask, out var slot))
            EmitMask(ref q, slot, left, top, rect, lut, mode);
    }

    void DrawGlyphsAsPath(GlyphRun run, Point origin, int start, int count, in PaintData paint, object? brush, bool aa)
    {
        var pb = _polylineScratch ??= new PathBuilder();
        pb.Clear();
        pb.FillRule = FillRule.NonZero;
        GlyphRasterizer.AppendOutlines(run, origin, start, count, _state.Ctm, _state.Clip.Bounds, pb);
        var path = pb.ToPathShared();
        if (!path.IsEmpty) FillPath(path, paint, brush, aa);
    }

    void DrawSingleGlyphAsPath(GlyphRun run, Point origin, int index, ushort glyphId, in PaintData paint, object? brush, bool aa)
    {
        var pb = _polylineScratch ??= new PathBuilder();
        pb.Clear();
        pb.FillRule = FillRule.NonZero;
        GlyphRasterizer.AppendSingleOutline(run, origin, index, glyphId, _state.Ctm, _state.Clip.Bounds, pb);
        var path = pb.ToPathShared();
        if (!path.IsEmpty) FillPath(path, paint, brush, aa);
    }

    void DrawColorGlyphsAsPath(GlyphRun run, Point origin, in PaintData paint, object? brush, bool aa, ColorGlyphTables colorTables)
    {
        float approxSize = run.Size * MathF.Sqrt(MathF.Abs(_state.Ctm.M11 * _state.Ctm.M22 - _state.Ctm.M12 * _state.Ctm.M21));
        var glyphs = run.Glyphs;
        for (int i = 0; i < run.Count; i++)
        {
            if (colorTables.IsColrV1Glyph(glyphs[i]))
            {
                if (colorTables.TryGetColrV1Bitmap(run.Face, run.Variation, glyphs[i], approxSize, 0, run.IsSyntheticOblique, paint, out var v1, out var v1Rect)
                    && v1 is not null && ColorGlyphTables.ColrV1FallbackImageCommand(v1, v1Rect, run, origin, i, approxSize, paint, out var cmd))
                    DrawImage(cmd, v1, aa);
            }
            else if (colorTables.TryGetColrLayers(glyphs[i], out var layers))
            {
                foreach (var layer in layers)
                {
                    ColorGlyphTables.ResolveLayerPaint(layer, paint, brush, out var layerPaint, out var layerBrush);
                    DrawSingleGlyphAsPath(run, origin, i, layer.GlyphId, layerPaint, layerBrush, aa);
                }
            }
            else if (colorTables.TryGetBitmapGlyph(run.Face, glyphs[i], run.Size, approxSize, out var bmp, out var relDst) && bmp is not null)
            {
                float opacity = paint.IsSolid ? paint.Color.A : 1f;
                if (opacity > 0f)
                {
                    var pos = run.Positions[i];
                    var dst = new Rect(origin.X + pos.X + relDst.X, origin.Y + pos.Y + relDst.Y, relDst.Width, relDst.Height);
                    var src = new Rect(0, 0, bmp.Width, bmp.Height);
                    DrawImage(new DrawImageCmd(-1, src, dst, ImageSampling.Linear, opacity), bmp, aa);
                }
            }
            else
            {
                DrawSingleGlyphAsPath(run, origin, i, glyphs[i], paint, brush, aa);
            }
        }
    }
}
