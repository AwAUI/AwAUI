using System;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;
using AwAUI.Render.Gpu.Atlas;
using AwAUI.Render.Raster;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

internal sealed partial class FrameRecorder
{
    // 全部可见的文字行只改变设备像素 Y。缓存压紧的实例而非另一份帧缓冲；
    // 视口边缘、未见过的字形和复杂命令仍由 Replay 逐条求值。
    TextRow?[]? _textRows;
    int _rowCursor;
    static long s_nextRowVersion;
    internal int ReplayedTextRows { get; private set; }

    struct RowRun
    {
        public int Nested, Resource, Size, Bold, First, End, Baseline, TranslateY;
        public uint Revision;
        public long BucketRevision;
        public float OriginY;
        public GlyphStyle Style;
        public Vector4 Color;
    }

    struct RowGlyph
    {
        public int Key;
        public Vector4 Bounds;
        public Vector2 Texture;
    }

    const int MaxRowRuns = 6;

    [System.Runtime.CompilerServices.InlineArray(MaxRowRuns)]
    struct ValidatedBuckets
    {
        GlyphCache.FaceFastBucket _first;
    }

    sealed class TextRow(DisplayList source)
    {
        public readonly WeakReference<DisplayList> Source = new(source);
        // 初见的子列表只占用一个弱引用槽；第二次遇到才为可复用的命令分配缓存。
        public RowRun[] Runs = [];
        public RowGlyph[] Glyphs = [];
        public WeakReference<AtlasPage>? Page;
        public int Commands, RunCount, Count, Written, Y, Generation;
        public float Scale, X;
        public uint Revision;
        public long Pixels, Touched, BucketGeneration, Version;
        public PixelRect Clip, Bounds;
    }

    // 不改变快桶顺序：当前帧尚未命中的桶由原路径先访问。缓存不持有字体、页或掩码。
    GlyphCache.FaceFastBucket? RowBucket(GlyphRun run, in RowRun part)
    {
        foreach (ref readonly var e in _glyphBucketMru.AsSpan())
            if (ReferenceEquals(e.Face, run.Face) && e.SizeBucket == part.Size && e.Style == part.Style
                && e.BoldBucket == part.Bold && e.Variation.Equals(run.Variation)) return e.Bucket;
        return null;
    }

    static bool ExactRowY(float y) => MathF.Abs(y) < 1048576 && y == (int)y;

    bool TryReplayTextRow(DisplayList list, long maxPixels)
    {
        var ctm = _state.Ctm;
        var clip = _state.Clip;
        if (_bakingTemplate || _cachedBackdropTarget is not null || _state.Opacity != 1 || clip.HasMask || clip.ShapeIndex >= 0
            || _lcdGeometry != LcdPixelGeometry.Unknown || !ReferenceEquals(_target, _graph.Main)
            || ctm.M11 != ctm.M22 || ctm.M11 is not (1 or 2) || ctm.M12 != 0 || ctm.M21 != 0 || !ExactRowY(ctm.M32)
            || _glyphBucketMruGeneration != _glyphCache.BucketGeneration || _target.Ops.Count == 0
            || _target.Ops[^1] is not DrawFrameOp { CopyOp: null, Blend: GpuBlendState.PremultipliedOver,
                Coverage: AtlasPage { IsTransient: false } page } tail || tail.Last != _graph.InstanceCount - 1
            || tail.Pipeline != (_supportsSpecializedPipelines ? GpuPipelineKind.QuadFast : GpuPipelineKind.Quad)) return false;

        var rows = _textRows ??= new TextRow?[32];
        // 同一列表相邻帧按绘制顺序探测。空槽只在环形查找结束后才分配，避免短列表在
        // 预热时为同一行重复建槽。替换不需要新分配，也不延长离开视口的资源寿命。
        int start = _rowCursor;
        int free = -1;
        for (int step = 0; step < rows.Length; step++)
        {
            int i = (start + step) & 31;
            var row = rows[i];
            if (row is null)
            {
                // 空槽只可能是连续的后缀，余下的非空槽在数组前端。
                free = i;
                if (start == 0 || i < start) break;
                step = rows.Length - start - 1;
                continue;
            }
            if (!row.Source.TryGetTarget(out var previous) || !ReferenceEquals(list, previous)) continue;
            _rowCursor = (i + 1) & 31;
            if (row.RunCount == 0 || row.Revision != list.CommandRevision || row.Scale != ctm.M11 || row.X != ctm.M31
                || row.BucketGeneration != _glyphCache.BucketGeneration || row.Generation != page.Generation
                || row.Page is null || !row.Page.TryGetTarget(out var oldPage) || !ReferenceEquals(page, oldPage))
            {
                if (!PrepareRow(row, list, ctm, clip.Bounds, page)) { row.RunCount = 0; return false; }
                row.Version = System.Threading.Interlocked.Increment(ref s_nextRowVersion);
            }
            int delta = (int)ctm.M32 - row.Y;
            if (row.Clip.Y + delta < clip.Bounds.Y || row.Clip.Bottom + delta > clip.Bounds.Bottom
                || row.Clip.X < clip.Bounds.X || row.Clip.Right > clip.Bounds.Right
                || Math.Abs(delta) >= 1048576 || _commandBudget < row.Commands || _instancePixels + row.Pixels > maxPixels
                || _graph.TotalInstanceCount + row.Written >= MaxInstancesPerFrame || _graph.AvailableInstances.Length < row.Count)
                return false;
            int first = _graph.InstanceCount;
            if (!EmitRow(list, row, delta, page, tail)) { row.RunCount = 0; return false; }
            if (_supportsSolidQuads) _graph.NoteTextRow(i, row.Version, delta, first, row.Written);
            return true;
        }
        if (free >= 0) rows[free] = new TextRow(list);
        else
        {
            free = start;
            rows[free]!.Source.SetTarget(list);
            rows[free]!.RunCount = 0;
        }
        _rowCursor = (free + 1) & 31;
        return false;
    }

    bool EmitRow(DisplayList list, TextRow row, int dy, AtlasPage page, DrawFrameOp tail)
    {
        var output = _graph.AvailableInstances;
        int n = 0;
        var offset = new Vector4(0, dy, 0, dy);
        var tex = new Vector2(0, dy);
        // 校验过的桶只留在当前栈帧，避免再次查询 MRU，也不让行缓存延长桶的生命周期。
        ValidatedBuckets buckets = default;
        int runIndex = 0;
        // 两阶段提交。缓存被逐出、借用的子命令改写等均不能留下半行统计。
        foreach (ref readonly var r in row.Runs.AsSpan(0, row.RunCount))
        {
            var source = r.Nested < 0 ? list : (DisplayList)list.Resources[r.Nested];
            if (source.CommandRevision != r.Revision || (int)MathF.Floor(r.OriginY + (r.TranslateY + dy) + .5f) != r.Baseline + dy) return false;
            var bucket = RowBucket((GlyphRun)source.Resources[r.Resource], r);
            if (bucket is null || bucket.Revision != r.BucketRevision) return false;
            buckets[runIndex++] = bucket;
        }
        // 主表的成员身份在一次单线程录制中不会自行改变。二级表槽则可能被别的
        // 高编号字形占据，逐字按原次序回填并更新主表 LRU，不能按“快命中”记账。
        runIndex = 0;
        foreach (ref readonly var r in row.Runs.AsSpan(0, row.RunCount))
        {
            var bucket = buckets[runIndex++];
            for (int i = r.First; i < r.End; i++)
            {
                ref readonly var g = ref row.Glyphs[i];
                if (LookupMask(bucket, g.Key) is { } mask) _glyphCache.RecordFastHit(mask);
                else
                {
                    var recovered = _glyphCache.PeekHigh(bucket, (ushort)(g.Key >> 2), g.Key & 3)!;
                    _glyphCache.RecordLookupHit(recovered);
                    bucket.Store(recovered);
                }
                if (g.Bounds.Z <= g.Bounds.X) continue;
                ref var dst = ref output[n++];
                dst.Bounds = g.Bounds + offset;
                dst.Texture = new Vector4(g.Texture - tex, 0, 0);
                dst.Color = r.Color;
                dst.Paint0 = dst.Paint1 = dst.Extra = dst.Clip = default;
                dst.Kinds = new QuadKinds { Shape = QuadShape.Mask, Paint = QuadPaint.Solid };
            }
        }
        _commandBudget -= row.Commands;
        page.Touch(_frame, row.Touched * page.BytesPerPixel);
        _instancePixels += row.Pixels;
        int first = _graph.InstanceCount;
        var b = row.Bounds;
        _graph.CommitInstanceRun(n, tail, new PixelRect(b.X, b.Y + dy, b.Width, b.Height));
        if (_supportsSolidQuads) _graph.ConfirmSolidRun(first);
        ReplayedTextRows++;
        return true;
    }

    bool PrepareRow(TextRow row, DisplayList source, Matrix3x2 ctm, PixelRect outer, AtlasPage page)
    {
        row.Scale = ctm.M11; row.X = ctm.M31; row.Y = (int)ctm.M32;
        row.Revision = source.CommandRevision;
        if (row.Page is null)
        {
            row.Runs = new RowRun[MaxRowRuns];
            row.Glyphs = new RowGlyph[96];
            row.Page = new WeakReference<AtlasPage>(page);
        }
        else row.Page.SetTarget(page);
        row.Generation = page.Generation; row.BucketGeneration = _glyphCache.BucketGeneration;
        row.RunCount = row.Count = row.Written = row.Commands = 0;
        row.Pixels = row.Touched = 0;
        row.Bounds = row.Clip = default;
        return ReadRow(row, source, -1, ctm, outer, page) && row.Written > 0 && row.RunCount > 1;
    }

    // 严格白名单：一个整数矩形裁剪内的水平文字，最多一层不可变子列表。
    bool ReadRow(TextRow row, DisplayList source, int nested, Matrix3x2 ctm, PixelRect outer, AtlasPage page)
    {
        var rd = source.GetReader();
        Span<Matrix3x2> saved = stackalloc Matrix3x2[4];
        int depth = 0, clipped = nested < 0 ? -1 : 0;
        int before = row.RunCount;
        while (rd.MoveNext())
        {
            if (++row.Commands > 64) return false;
            switch (rd.Op)
            {
                case DrawOp.Save:
                    if (depth == saved.Length) return false;
                    saved[depth++] = ctm;
                    break;
                case DrawOp.Restore:
                    if (depth == 0) return false;
                    if (clipped == depth) clipped = -1;
                    ctm = saved[--depth];
                    break;
                case DrawOp.Translate:
                    var t = rd.Read<TranslateCmd>();
                    if (!ExactRowY(t.Dy * row.Scale)) return false;
                    ctm = ctm.PreTranslate(t.Dx, t.Dy);
                    if (!ExactRowY(ctm.M32)) return false;
                    break;
                case DrawOp.ClipRect:
                    if (nested >= 0 || !row.Clip.IsEmpty) return false;
                    var rect = rd.Read<ClipRectCmd>().Rect;
                    var dev = rect.TransformBounds(ctm);
                    if (!ExactRowY(rect.Top * row.Scale) || !ExactRowY(rect.Bottom * row.Scale)
                        || !ExactRowY(dev.Top) || !ExactRowY(dev.Bottom) || !IsPixelAligned(dev)) return false;
                    row.Clip = PixelRect.RoundOut(dev);
                    if (row.Clip.IsEmpty || row.Clip.Intersect(outer) != row.Clip) return false;
                    clipped = depth;
                    break;
                case DrawOp.DrawDisplayList:
                    if (nested >= 0 || clipped < 0) return false;
                    int index = rd.Read<DrawDisplayListCmd>().DisplayListRef;
                    var child = rd.GetResource<DisplayList>(index);
                    var box = child.Bounds.TransformBounds(ctm);
                    if (!box.IsFinite || box.IsEmpty || box.Top >= row.Clip.Bottom - 1 || box.Bottom <= row.Clip.Y + 1
                        || box.Left >= row.Clip.Right || box.Right <= row.Clip.X || Math.Abs(child.Bounds.Y * row.Scale) > 1048576
                        || !ReadRow(row, child, index, ctm, outer, page)) return false;
                    break;
                case DrawOp.DrawGlyphRun:
                    if (clipped < 0 || row.RunCount == row.Runs.Length) return false;
                    var cmd = rd.Read<DrawGlyphRunCmd>();
                    var run = rd.GetGlyphRun(cmd);
                    if (cmd.Paint.BrushRef >= 0 || cmd.Paint.BlendMode != BlendMode.SrcOver || run.Count < 3
                        || run.Count > row.Glyphs.Length - row.Count || run.Face.Metrics.UnitsPerEm <= 0
                        || ColorGlyphTables.Get(run.Face).HasOpenTypeColorTables
                        || !GlyphRasterizer.TryPlan(run, ctm, (rd.Flags & DrawFlags.AntiAlias) != 0, cmd.Paint, out var plan, out bool visible)
                        || !visible) return false;
                    ref var part = ref row.Runs[row.RunCount++];
                    part = new RowRun { Resource = cmd.GlyphRunRef, Nested = nested, Revision = source.CommandRevision,
                        First = row.Count, End = row.Count + run.Count, Style = plan.Style, Size = plan.SizeBucket, Bold = plan.BoldBucket,
                        TranslateY = (int)ctm.M32, OriginY = cmd.Origin.Y * row.Scale, Color = GradientLuts.Premultiply(cmd.Paint.Color) };
                    if (!(part.Color.W > 0 && Math.Abs(part.OriginY) < 1048576)) return false;
                    part.Baseline = (int)MathF.Floor(part.OriginY + ctm.M32 + .5f);
                    if (!PrepareRun(row, run, cmd.Origin.X * row.Scale + ctm.M31, ref part, page)) return false;
                    break;
                default: return false;
            }
        }
        return depth == 0 && row.RunCount > before;
    }

    bool PrepareRun(TextRow row, GlyphRun run, float tx, ref RowRun part, AtlasPage page)
    {
        var bucket = RowBucket(run, part);
        if (bucket is null) return false;
        part.BucketRevision = bucket.Revision;
        int first = row.Written;
        for (int j = 0; j < run.Count; j++)
        {
            var position = run.Positions[j];
            float dx = position.X * row.Scale + tx;
            if (position.Y != 0 || !(Math.Abs(dx) < 1e7f)) return false;
            int x = (int)MathF.Floor(dx);
            int sub = (int)((dx - x) * GlyphKey.SubpixelSteps + .5f);
            if (sub >= GlyphKey.SubpixelSteps) { x++; sub = 0; }
            ref var item = ref row.Glyphs[row.Count++];
            item.Key = (run.Glyphs[j] << 2) | sub;
            item.Bounds = default;
            var mask = LookupMask(bucket, item.Key);
            if (mask is null && item.Key >= bucket.Masks.Length)
                mask = _glyphCache.PeekHigh(bucket, (ushort)(item.Key >> 2), sub);
            if (mask is null || mask.TooLarge) return false;
            if (mask.IsEmpty) continue;
            ref readonly var slot = ref mask.Slot;
            if (!ReferenceEquals(slot.Page, page) || slot.Generation != page.Generation) return false;
            int l = x + mask.Left, t = part.Baseline + mask.Top;
            var b = new PixelRect(l, t, mask.Width, mask.Height).Intersect(row.Clip);
            if (b.IsEmpty) continue;
            item.Bounds = Box(b);
            item.Texture = new Vector2(slot.X - l, slot.Y - t);
            row.Pixels += (long)b.Width * b.Height;
            row.Touched += (long)slot.Width * slot.Height * (row.Written == first ? 2 : 1);
            row.Bounds = row.Written++ == 0 ? b : row.Bounds.Union(b);
        }
        return row.Written > first;
    }
}
