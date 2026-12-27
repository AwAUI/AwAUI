using System;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;

namespace AwAUI.Render.Raster;

// 字形串绘制（DrawOp.DrawGlyphRun）。
//
// 快速路径：变换为「均匀正缩放 + 平移」且设备字号不超过 GlyphRasterizer.MaxCachedGlyphSize 时，每个字形按
// （字型、字形、设备字号桶、1/4 px 子像素 x 偏移、样式）光栅化为 A8 掩码并放入 LRU 缓存；
// 绘制时把掩码逐行转换为覆盖率交给 FillSink，与其他图元共用裁剪、图层、混合与着色（渐变等）路径。
// y 方向对齐到整像素。Windows 支持的字型由 DirectWrite 做 hinting，其余使用轮廓覆盖率。规则与掩码生成在 GlyphRasterizer（GPU 后端共用）。
//
// 回退路径：旋转、错切、非均匀缩放、翻转、超大字号或掩码超出上限时，把字形轮廓变换到局部坐标后
// 合并成一条路径直接填充（不缓存）。
//
// 彩色字形：COLR v1 绘制图光栅化为位图（ColrPaintRasterizer）、COLR v0 / CPAL 分层矢量按层、sbix / CBDT 按位图绘制，并复用掩码 / 位图缓存。
internal sealed partial class RasterContext
{
    /// <summary>入缓存的最大设备字号（px）。</summary>
    internal const float MaxCachedGlyphSize = GlyphRasterizer.MaxCachedGlyphSize;

    /// <summary>单个字形掩码的最大像素数；超出时该字形改走路径填充。</summary>
    internal const int MaxGlyphMaskPixels = GlyphRasterizer.MaxGlyphMaskPixels;

    readonly GlyphCache _glyphCache;
    readonly GlyphRasterizer _glyphRasterizer;
    internal bool UseNativeGlyphRasterization
    {
        get => _glyphRasterizer.UseNativeGlyphRasterization;
        init => _glyphRasterizer.UseNativeGlyphRasterization = value;
    }
    FontFace? _lastColorFace;
    ColorGlyphTables? _lastColorTables;
    GlyphCache.FaceFastBucket? _lastGlyphBucket;
    long _lastGlyphBucketGeneration;
    LcdPixelGeometry _lcdGeometry;

    ColorGlyphTables GetColorTables(FontFace face)
    {
        if (ReferenceEquals(_lastColorFace, face) && _lastColorTables is not null)
            return _lastColorTables;
        var tables = ColorGlyphTables.Get(face);
        _lastColorFace = face;
        _lastColorTables = tables;
        return tables;
    }

    GlyphCache.FaceFastBucket GetFastBucket(FontFace face, FontVariation variation, int sizeBucket, GlyphStyle style, int boldBucket)
    {
        if (_lastGlyphBucket is { } last
            && _lastGlyphBucketGeneration == _glyphCache.BucketGeneration
            && last.Matches(face, variation, sizeBucket, style, boldBucket))
            return last;
        var bucket = _glyphCache.GetOrCreateBucket(face, variation, sizeBucket, style, boldBucket);
        _lastGlyphBucket = bucket;
        _lastGlyphBucketGeneration = _glyphCache.BucketGeneration;
        return bucket;
    }

    /// <summary>字节覆盖率到浮点的查找表：i * (1/255f)，与 SIMD A8 内核逐位一致，且 255 精确映射为 1。</summary>
    static readonly float[] s_coverageLut = BuildCoverageLut();

    static float[] BuildCoverageLut()
    {
        var lut = new float[256];
        for (int i = 0; i < 255; i++) lut[i] = i * ScalarKernels.ToFloat;
        lut[255] = 1f;
        return lut;
    }

    /// <summary>本上下文的字形掩码缓存（测试与诊断用）。</summary>
    internal GlyphCache GlyphCache => _glyphCache;

    void DrawGlyphRunInline(FontFace face, float size, GlyphRunFlags runFlags, ReadOnlySpan<ushort> glyphs, ReadOnlySpan<float> xs, Point origin, in PaintData paint, object? brush, bool aa, FontVariation variation = default)
    {
        var clip = _state.Clip;
        int count = glyphs.Length;
        if (clip.IsEmpty || count == 0 || face.Metrics.UnitsPerEm <= 0) return;

        var colorTables = GetColorTables(face);
        if (colorTables.HasOpenTypeColorTables || !GlyphRasterizer.TryPlan(face, size, runFlags, _state.Ctm, aa, in paint, out var plan, out bool visible))
        {
            DrawGlyphRun(MaterializeInlineGlyphRun(face, size, runFlags, glyphs, xs, variation), origin, in paint, brush, aa);
            return;
        }
        if (!visible) return;

        var bounds = clip.Bounds;
        float scale = plan.Scale;
        float tx = origin.X * scale + plan.TranslateX;
        float dy = origin.Y * scale + plan.TranslateY;
        if (!(Math.Abs(dy) < 1e7f)) return;
        int iy = (int)MathF.Floor(dy + 0.5f);
        // 水平串共用基线；滚动只露出窄条时，在查字型桶之前跳过整行。
        if (iy + plan.CullBottom < bounds.Y || iy + plan.CullTop > bounds.Bottom) return;

        bool lcd = CanDrawLcd(plan.Style, in paint, aa);
        var lcdPaint = lcd ? PrepareLcdPaint(paint.Color) : default;
        var style = lcd ? plan.Style | GlyphStyle.Lcd : plan.Style;
        var bucket = GetFastBucket(face, variation, plan.SizeBucket, style, plan.BoldBucket);
        var fastMasks = bucket.Masks;
        FillSink? sink = null;

        for (int i = 0; i < count; i++)
        {
            float dx = xs[i] * scale + tx;
            if (!(Math.Abs(dx) < 1e7f)) continue;
            float fx = MathF.Floor(dx);
            int ix = (int)fx;
            int sub = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
            if (sub >= GlyphKey.SubpixelSteps) { ix++; sub = 0; }

            // 每条分带都会回放整串；明显在分带外的字形不查缓存，也不刷新 LRU。
            if (ix + plan.CullRight < bounds.X || ix + plan.CullLeft > bounds.Right) continue;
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
                    mask = _glyphRasterizer.Rasterize(key);
                    _glyphCache.Add(mask);
                }
            }
            if (mask.TooLarge)
            {
                DrawGlyphsAsPath(MaterializeInlineGlyphRun(face, size, runFlags, glyphs.Slice(i, 1), xs.Slice(i, 1), variation), origin, 0, 1, paint, brush, aa);
                sink = null;
                continue;
            }
            if (mask.IsEmpty) continue;
            if (lcd)
            {
                CompositeLcdGlyphMask(mask, ix, iy, bounds, in paint, lcdPaint, ref sink);
                continue;
            }
            sink ??= PrepareSink(paint, brush);
            if (sink == null) return;
            CompositeGlyphMask(mask, ix + mask.Left, iy + mask.Top, bounds, sink);
        }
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

        var colorTables = GetColorTables(run.Face);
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
        var bounds = clip.Bounds;
        bool hasColorTables = colorTables.HasOpenTypeColorTables;
        var runBounds = run.Bounds;
        // sbix / 自定义彩色位图字形可能超出字体 head 边界框，只在无彩色表时做整串 head 预剔除
        if (!hasColorTables && runBounds.IsFinite && !runBounds.IsEmpty)
        {
            float pad = deviceSize + 2f;
            float rx0 = (origin.X + runBounds.X) * plan.Scale + plan.TranslateX - pad;
            float ry0 = (origin.Y + runBounds.Y) * plan.Scale + plan.TranslateY - pad;
            float rx1 = (origin.X + runBounds.Right) * plan.Scale + plan.TranslateX + pad;
            float ry1 = (origin.Y + runBounds.Bottom) * plan.Scale + plan.TranslateY + pad;
            if (rx1 <= bounds.X || rx0 >= bounds.Right || ry1 <= bounds.Y || ry0 >= bounds.Bottom)
                return;
        }
        FillSink? sink = null;
        var glyphs = run.Glyphs;
        if (!hasColorTables)
        {
            // 非彩色字形快路径：复用 FaceFastBucket 直映表，跳过每字符 GlyphKey 构造与字典哈希探查
            var face = run.Face;
            var variation = run.Variation;
            var positions = run.Positions;
            float scale = plan.Scale;
            float tx = origin.X * scale + plan.TranslateX;
            float ty = origin.Y * scale + plan.TranslateY;
            bool lcd = CanDrawLcd(plan.Style, in paint, aa);
            var lcdPaint = lcd ? PrepareLcdPaint(paint.Color) : default;
            var style = lcd ? plan.Style | GlyphStyle.Lcd : plan.Style;
            var bucket = GetFastBucket(face, variation, plan.SizeBucket, style, plan.BoldBucket);
            var fastMasks = bucket.Masks;
            for (int i = 0; i < run.Count; i++)
            {
                var p = positions[i];
                float dx = p.X * scale + tx;
                float dy = p.Y * scale + ty;
                if (!(Math.Abs(dx) < 1e7f && Math.Abs(dy) < 1e7f)) continue;
                float fx = MathF.Floor(dx);
                int ix = (int)fx;
                int sub = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
                if (sub >= GlyphKey.SubpixelSteps) { ix++; sub = 0; }
                int iy = (int)MathF.Floor(dy + 0.5f);

                // 每条分带都会回放整串；明显在分带外的字形不查缓存，也不刷新 LRU。
                if (GlyphRasterizer.IsCulled(plan, ix, iy, bounds)) continue;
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
                        mask = _glyphRasterizer.Rasterize(key);
                        _glyphCache.Add(mask);
                    }
                }
                if (mask.TooLarge)
                {
                    DrawGlyphsAsPath(run, origin, i, 1, paint, brush, aa);
                    sink = null;
                    continue;
                }
                if (mask.IsEmpty) continue;
                if (lcd)
                {
                    CompositeLcdGlyphMask(mask, ix, iy, bounds, in paint, lcdPaint, ref sink);
                    continue;
                }
                sink ??= PrepareSink(paint, brush);
                if (sink == null) return;
                CompositeGlyphMask(mask, ix + mask.Left, iy + mask.Top, bounds, sink);
            }
            return;
        }
        for (int i = 0; i < run.Count; i++)
        {
            if (!GlyphRasterizer.TryPlace(plan, origin, i, out var key, out int ix, out int iy)) continue;

            if (hasColorTables)
            {
                // 优先级：COLR v1 → COLR v0 → 位图（sbix / CBDT）→ 轮廓
                if (colorTables.IsColrV1Glyph(glyphs[i]))
                {
                    if (!GlyphRasterizer.IsCulled(plan, ix, iy, bounds)
                        && colorTables.TryGetColrV1Bitmap(run.Face, run.Variation, glyphs[i], key.DeviceSize, key.SubpixelX,
                            (plan.Style & GlyphStyle.SyntheticOblique) != 0, paint, out var v1, out var v1Rect) && v1 is not null)
                    {
                        DrawColrV1Bitmap(v1, v1Rect, ix, iy, plan, paint, aa);
                        sink = null;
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
                            }
                            if (layerMask.TooLarge)
                            {
                                DrawSingleGlyphAsPath(run, origin, i, layer.GlyphId, layerPaint, layerBrush, aa);
                                continue;
                            }
                            if (layerMask.IsEmpty) continue;
                            var layerSink = PrepareSink(layerPaint, layerBrush);
                            if (layerSink != null) CompositeGlyphMask(layerMask, ix + layerMask.Left, iy + layerMask.Top, bounds, layerSink);
                        }
                        sink = null;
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
                        // 直接按目标矩形做分带剔除（不依赖 sbix 字体可能偏小的 head 边界框），避开完整 DrawImage/mip 开销
                        var devDst = dst.TransformBounds(_state.Ctm);
                        if (!PixelRect.RoundOut(devDst).Intersect(bounds).IsEmpty)
                        {
                            var src = new Rect(0, 0, bmp.Width, bmp.Height);
                            DrawImage(new DrawImageCmd(-1, src, dst, ImageSampling.Linear, opacity), bmp, aa);
                            sink = null;
                        }
                    }
                    continue;
                }
            }

            if (!_glyphCache.TryGet(key, out var mask))
            {
                if (GlyphRasterizer.IsCulled(plan, ix, iy, bounds)) continue;
                mask = _glyphRasterizer.Rasterize(key);
                _glyphCache.Add(mask);
            }
            if (mask.TooLarge)
            {
                DrawGlyphsAsPath(run, origin, i, 1, paint, brush, aa);
                sink = null;   // 路径填充重置了共享的 FillSink
                continue;
            }
            if (mask.IsEmpty) continue;
            sink ??= PrepareSink(paint, brush);
            if (sink == null) return;
            CompositeGlyphMask(mask, ix + mask.Left, iy + mask.Top, bounds, sink);
        }
    }

    /// <summary>COLR v1 字形的位图：设备像素对齐、1:1 最近邻绘制（位图被缩小时线性放大）；整体不透明度取纯色画刷的 alpha。</summary>
    void DrawColrV1Bitmap(Bitmap bmp, Rect deviceRect, int ix, int iy, in GlyphRunPlan plan, in PaintData paint, bool aa)
    {
        float opacity = paint.IsSolid ? paint.Color.A : 1f;
        if (opacity <= 0f) return;
        DrawImage(ColorGlyphTables.ColrV1ImageCommand(bmp, deviceRect, ix, iy, plan, opacity), bmp, aa);
    }

    void CompositeGlyphMask(GlyphMask mask, int left, int top, PixelRect bounds, FillSink sink)
    {
        int y0 = Math.Max(top, bounds.Y), y1 = Math.Min(top + mask.Height, bounds.Bottom);
        if (y0 >= y1 || left >= bounds.Right || left + mask.Width <= bounds.X) return;
        var coverage = mask.Coverage!;
        int w = mask.Width;
        if (sink.TryBlitMask(coverage, w, left, top, y0, y1)) return;
        for (int y = y0; y < y1; y++)
            sink.RowA8(y, left, new ReadOnlySpan<byte>(coverage, (y - top) * w, w), s_coverageLut);
    }

    /// <summary>回退路径：把 [start, start + count) 的字形轮廓变换到局部坐标，合并为一条路径在当前变换下填充。</summary>
    void DrawGlyphsAsPath(GlyphRun run, Point origin, int start, int count, in PaintData paint, object? brush, bool aa)
    {
        var pb = _pathScratch;
        pb.Clear();
        pb.FillRule = FillRule.NonZero;
        GlyphRasterizer.AppendOutlines(run, origin, start, count, _state.Ctm, _window, pb);   // 按整个目标剔除，见 _window
        var path = pb.ToPathShared();
        if (!path.IsEmpty) FillPath(path, paint, brush, aa);
    }

    void DrawSingleGlyphAsPath(GlyphRun run, Point origin, int index, ushort glyphId, in PaintData paint, object? brush, bool aa)
    {
        var pb = _pathScratch;
        pb.Clear();
        pb.FillRule = FillRule.NonZero;
        GlyphRasterizer.AppendSingleOutline(run, origin, index, glyphId, _state.Ctm, _window, pb);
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
