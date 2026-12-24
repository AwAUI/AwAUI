using System;
using System.Numerics;
using AwAUI.Graphics;
using AwAUI.Graphics.Commands;
using AwAUI.Graphics.Text;

namespace AwAUI.Render.Raster;

/// <summary>
/// 一条字形串在当前变换下的缓存路径参数（design/03「渲染相关」）。软件后端与 GPU 后端共用：两者按同一规则决定哪些字形走缓存、
/// 怎样量化位置，所以同一字形得到逐字节相同的 A8 掩码。
/// </summary>
internal readonly struct GlyphRunPlan
{
    public GlyphRunPlan(GlyphRun run, float scale, float translateX, float translateY, int sizeBucket, GlyphStyle style, int boldBucket,
        float cullLeft, float cullTop, float cullRight, float cullBottom)
    {
        Run = run;
        Scale = scale;
        TranslateX = translateX;
        TranslateY = translateY;
        SizeBucket = sizeBucket;
        Style = style;
        BoldBucket = boldBucket;
        CullLeft = cullLeft;
        CullTop = cullTop;
        CullRight = cullRight;
        CullBottom = cullBottom;
    }

    public GlyphRun Run { get; }
    public float Scale { get; }
    public float TranslateX { get; }
    public float TranslateY { get; }
    public int SizeBucket { get; }
    public GlyphStyle Style { get; }
    public int BoldBucket { get; }

    /// <summary>未缓存字形的剔除范围（相对整像素原点，设备像素）。</summary>
    public float CullLeft { get; }
    public float CullTop { get; }
    public float CullRight { get; }
    public float CullBottom { get; }
}

/// <summary>
/// 字形掩码的光栅化与字形串的回退路径（软件后端与 GPU 后端共用的唯一实现）。持有可复用的临时缓冲；不是线程安全的。
/// </summary>
internal sealed class GlyphRasterizer
{
    /// <summary>入缓存的最大设备字号（px）；更大的字形直接填充路径（design/03：大字号不入图集）。</summary>
    public const float MaxCachedGlyphSize = 128f;

    /// <summary>单个字形掩码的最大像素数；超出时该字形改走路径填充。</summary>
    public const int MaxGlyphMaskPixels = 256 * 256;

    /// <summary>
    /// 合成加粗的四个平移副本（各自独立光栅化后逐像素取 max 求并）：(0, 0)、(w, 0)、(w/2, ±w/2)，即横、竖方向各加宽 w。
    /// 独立光栅化后取最大值可避免将四份重叠轮廓直接合并到同一 NonZero 路径时，边缘半透明抗锯齿覆盖率被叠加放大 2–4 倍而导致加粗文字发虚。
    /// </summary>
    static readonly Vector2[] BoldOffsets = { new(1, 0), new(0.5f, -0.5f), new(0.5f, 0.5f) };

    /// <summary>
    /// 感知伽马补偿查表（与 Skia SkMaskGamma / DirectWrite 思路一致）：
    /// 在非 sRGB 帧缓冲中直接以线性面积覆盖率做 SrcOver 混合时，深底浅字（如暗黑主题编辑器）的半透明边缘会损失约 40% 物理亮度，
    /// 导致小字号（11–18px）笔画发虚偏淡；按前景色亮度分档应用感知伽马补偿，兼顾深色/浅色主题且 GPU 与软件后端逐字节一致。
    /// </summary>
    static readonly byte[] LightUiGammaLut = BuildGammaLut(gamma: 1.55f, contrast: 0.08f);
    static readonly byte[] LightLargeGammaLut = BuildGammaLut(gamma: 1.40f, contrast: 0f);
    static readonly byte[] MidGammaLut = BuildGammaLut(gamma: 1.25f, contrast: 0.04f);

    static byte[] BuildGammaLut(float gamma, float contrast)
    {
        var lut = new byte[256];
        lut[0] = 0;
        lut[255] = 255;
        float invGamma = 1f / gamma;
        for (int i = 1; i < 255; i++)
        {
            float c = i / 255f;
            float g = MathF.Pow(c, invGamma);
            if (contrast > 0f)
            {
                // 温和的 S 型对比度微调，收敛半透明晕边同时保留平滑抗锯齿
                float s = g * g * (3f - 2f * g);
                g += (s - g) * contrast;
            }
            int v = (int)(Math.Clamp(g, 0f, 1f) * 255f + 0.5f);
            lut[i] = (byte)Math.Clamp(v, 0, 255);
        }
        return lut;
    }

    /// <summary>按画刷前景色亮度返回对应的字形伽马补偿样式位（深色文字保持 None，确保浅底黑字不被过度加粗）。</summary>
    internal static GlyphStyle ClassifyForegroundStyle(in PaintData paint)
    {
        if (!paint.IsSolid) return GlyphStyle.None;
        var c = paint.Color;
        if (c.A <= 0f) return GlyphStyle.None;
        float lum = 0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B;
        if (lum >= 0.58f) return GlyphStyle.LightForeground;
        if (lum >= 0.30f) return GlyphStyle.MidForeground;
        return GlyphStyle.None;
    }

    readonly Rasterizer _rasterizer;
    readonly PolyList _poly = new();
    readonly PolyList _scratch = new();
    readonly MaskSink _maskSink = new();
    readonly MaxMaskSink _maxMaskSink = new();
    PathBuilder? _outlinePath;
    float[] _coverage = new float[256];

    sealed class MaxMaskSink : CoverageSink
    {
        float[] _mask = Array.Empty<float>();
        PixelRect _rect;

        public MaxMaskSink Reset(float[] mask, PixelRect rect)
        {
            _mask = mask;
            _rect = rect;
            return this;
        }

        public override void Row(int y, int x, Span<float> coverage)
        {
            int offset = (y - _rect.Y) * _rect.Width + (x - _rect.X);
            var dst = new Span<float>(_mask, offset, coverage.Length);
            for (int i = 0; i < coverage.Length; i++)
            {
                if (coverage[i] > dst[i]) dst[i] = coverage[i];
            }
        }

        public override void Run(int y, int x, int length, float coverage)
        {
            int offset = (y - _rect.Y) * _rect.Width + (x - _rect.X);
            var dst = new Span<float>(_mask, offset, length);
            for (int i = 0; i < length; i++)
            {
                if (coverage > dst[i]) dst[i] = coverage;
            }
        }
    }

    internal bool UseNativeGlyphRasterization { get; set; } = true;

    public GlyphRasterizer(Rasterizer rasterizer) => _rasterizer = rasterizer;

    /// <summary>
    /// 变换为「均匀正缩放 + 平移」且设备字号不超过 <see cref="MaxCachedGlyphSize"/> 时给出缓存路径的参数，否则返回 false
    /// （调用方整串走 <see cref="AppendOutlines"/> 的路径填充）。设备字号小于 1/128 px 时 <paramref name="visible"/> 为 false。
    /// </summary>
    public static bool TryPlan(GlyphRun run, in Matrix3x2 ctm, bool antiAlias, out GlyphRunPlan plan, out bool visible) =>
        TryPlanCore(run, run.Face, run.Size, run.Flags, in ctm, antiAlias, GlyphStyle.None, out plan, out visible);

    /// <summary>带前景画刷亮度感知伽马分档的规划重载（用于正常字形绘制，提升深色主题文字清晰度）。</summary>
    public static bool TryPlan(GlyphRun run, in Matrix3x2 ctm, bool antiAlias, in PaintData paint, out GlyphRunPlan plan, out bool visible) =>
        TryPlanCore(run, run.Face, run.Size, run.Flags, in ctm, antiAlias, ClassifyForegroundStyle(in paint), out plan, out visible);

    /// <summary>内联水平字形串的零分配规划重载（不依赖堆分配的 <see cref="GlyphRun"/> 对象）。</summary>
    public static bool TryPlan(FontFace face, float size, GlyphRunFlags flags, in Matrix3x2 ctm, bool antiAlias, out GlyphRunPlan plan, out bool visible) =>
        TryPlanCore(null!, face, size, flags, in ctm, antiAlias, GlyphStyle.None, out plan, out visible);

    /// <summary>带前景画刷亮度感知伽马分档的内联水平字形串规划重载。</summary>
    public static bool TryPlan(FontFace face, float size, GlyphRunFlags flags, in Matrix3x2 ctm, bool antiAlias, in PaintData paint, out GlyphRunPlan plan, out bool visible) =>
        TryPlanCore(null!, face, size, flags, in ctm, antiAlias, ClassifyForegroundStyle(in paint), out plan, out visible);

    static bool TryPlanCore(GlyphRun run, FontFace face, float size, GlyphRunFlags flags, in Matrix3x2 ctm, bool antiAlias, GlyphStyle foregroundStyle, out GlyphRunPlan plan, out bool visible)
    {
        plan = default;
        visible = true;
        float s = ctm.M11;
        float deviceSize = size * s;
        if (!(ctm.M12 == 0 && ctm.M21 == 0 && ctm.M22 == s && s > 0 && deviceSize <= MaxCachedGlyphSize)) return false;
        int sizeBucket = (int)(deviceSize * GlyphKey.SizeScale + 0.5f);
        if (sizeBucket <= 0)
        {
            visible = false;   // 小于 1/128 px，不可见
            return true;
        }
        var style = antiAlias ? foregroundStyle : GlyphStyle.Aliased;
        int boldBucket = 0;
        if ((flags & GlyphRunFlags.SyntheticBold) != 0)
        {
            // 加宽量按逻辑字号计算再乘以缩放（与回退路径及 GlyphRun.Bounds 一致），不随设备像素比改变字重
            style |= GlyphStyle.SyntheticBold;
            boldBucket = (int)(GlyphRun.GetSyntheticBoldExtent(size) * s * GlyphKey.BoldScale + 0.5f);
        }
        bool syntheticOblique = (flags & GlyphRunFlags.SyntheticOblique) != 0;
        if (syntheticOblique) style |= GlyphStyle.SyntheticOblique;
        // 未缓存的字形若明显落在裁剪区之外就不光栅化：按 'head' 边界框外扩 1 em 估计墨迹范围；
        // 掩码可能延伸到整像素原点之外 1 px（子像素偏移与外扩取整），再留 1 px 余量
        GetCullExtents(face, syntheticOblique, deviceSize, 2, out float l, out float t, out float r, out float b);
        plan = new GlyphRunPlan(run, s, ctm.M31, ctm.M32, sizeBucket, style, boldBucket, l, t, r, b);
        return true;
    }

    /// <summary>
    /// 第 <paramref name="index"/> 个字形的缓存键与整像素原点（x 量化到 1/4 px、≥ 0.875 进位；y 对齐到整像素）。
    /// 位置不是有限值或超出 ±10⁷ 设备像素时返回 false（跳过该字形）。
    /// </summary>
    public static bool TryPlace(in GlyphRunPlan plan, Point origin, int index, out GlyphKey key, out int ix, out int iy)
    {
        var run = plan.Run;
        var pos = run.Positions[index];
        float dx = (origin.X + pos.X) * plan.Scale + plan.TranslateX;
        float dy = (origin.Y + pos.Y) * plan.Scale + plan.TranslateY;
        if (!(Math.Abs(dx) < 1e7f) || !(Math.Abs(dy) < 1e7f))   // 同时排除 NaN
        {
            key = default;
            ix = iy = 0;
            return false;
        }
        float fx = MathF.Floor(dx);
        ix = (int)fx;
        int q = (int)((dx - fx) * GlyphKey.SubpixelSteps + 0.5f);
        if (q >= GlyphKey.SubpixelSteps) { ix++; q = 0; }
        iy = (int)MathF.Floor(dy + 0.5f);
        key = new GlyphKey(run.Face, run.Variation, run.Glyphs[index], plan.SizeBucket, (byte)q, plan.Style, plan.BoldBucket);
        return true;
    }

    /// <summary>未缓存的字形是否明显在 <paramref name="bounds"/> 之外（不必光栅化）。</summary>
    public static bool IsCulled(in GlyphRunPlan plan, int ix, int iy, PixelRect bounds) =>
        ix + plan.CullRight < bounds.X || ix + plan.CullLeft > bounds.Right || iy + plan.CullBottom < bounds.Y || iy + plan.CullTop > bounds.Bottom;

    /// <summary>
    /// 剔除用的保守墨迹范围（相对字形原点，单位与 <paramref name="size"/> 相同）：'head' 边界框外扩 1 em 再加 <paramref name="margin"/>；
    /// 没有边界框时按 [−2, 3] em × [−2.5, 1.5] em。只用来跳过明显不可见的字形，边界框严重失实的字体可能被误剔除。
    /// </summary>
    static void GetCullExtents(FontFace face, bool oblique, float size, float margin, out float left, out float top, out float right, out float bottom)
    {
        var m = face.Metrics;
        float scale = size / m.UnitsPerEm;
        if (m.XMax > m.XMin && m.YMax > m.YMin)
        {
            left = m.XMin * scale - size;
            right = m.XMax * scale + size;
            top = -m.YMax * scale - size;
            bottom = -m.YMin * scale + size;
        }
        else
        {
            left = -2 * size; right = 3 * size;
            top = -2.5f * size; bottom = 1.5f * size;
        }
        if (oblique)
        {
            float k = GlyphRun.SyntheticObliqueSkew;
            left -= Math.Abs(bottom) * k;
            right += Math.Abs(top) * k;
        }
        left -= margin; top -= margin; right += margin; bottom += margin;
    }

    /// <summary>字形轮廓到「原点在字形原点、单位为设备像素（或局部坐标）」的变换：缩放 + 合成倾斜。</summary>
    static Matrix3x2 GlyphMatrix(float scale, bool oblique)
    {
        var m = Matrix3x2.CreateScale(scale, scale);
        if (oblique) m *= new Matrix3x2(1, 0, -GlyphRun.SyntheticObliqueSkew, 1, 0, 0);
        return m;
    }

    /// <summary>按键光栅化一个字形的 A8 或 LCD 掩码（空字形、过大的掩码分别给出空掩码与 <see cref="GlyphMask.TooLarge"/>）。</summary>
    public GlyphMask Rasterize(in GlyphKey key)
    {
        if (OperatingSystem.IsWindows() && UseNativeGlyphRasterization && DirectWriteGlyphRasterizer.TryRasterize(key, GetGammaLut(key)) is { } native)
            return native;

        var face = key.Face;
        float deviceSize = key.DeviceSize;
        var m = GlyphMatrix(deviceSize / face.Metrics.UnitsPerEm, (key.Style & GlyphStyle.SyntheticOblique) != 0)
                * Matrix3x2.CreateTranslation(key.SubpixelX / (float)GlyphKey.SubpixelSteps, 0);
        // 路径只在本次光栅化期间使用，不进入缓存；避免每次 miss 分配和复制两份路径数组。
        var pb = (_outlinePath ??= new PathBuilder()).Clear();
        pb.FillRule = FillRule.NonZero;
        if (!face.GetOutline(key.Glyph, key.Variation, pb, m)) return new GlyphMask(key, null, 0, 0, 0, 0);
        var path = pb.ToPathShared();
        if (path.IsEmpty) return new GlyphMask(key, null, 0, 0, 0, 0);

        _poly.Clear();
        Flattener.FlattenToPolygons(path, Matrix3x2.Identity, Flattener.DefaultTolerance, _poly);
        if (!_poly.TryGetBounds(out float l, out float t, out float r, out float b))
            return new GlyphMask(key, null, 0, 0, 0, 0);
        float boldWidth = key.BoldBucket > 0 ? key.BoldExtent : 0f;
        if (boldWidth > 0f)
        {
            r += boldWidth;
            t -= 0.5f * boldWidth;
            b += 0.5f * boldWidth;
        }
        // 损坏的字体可能给出巨大或非有限的坐标：先在浮点上判断尺寸，避免取整溢出与大量分配
        float fw = r - l + 2, fh = b - t + 2;
        if (!(fw * fh <= MaxGlyphMaskPixels) || !(Math.Abs(l) < 1e5f) || !(Math.Abs(t) < 1e5f))
            return new GlyphMask(key, null, 0, 0, 0, 0, tooLarge: true);

        var rect = PixelRect.RoundOut(Rect.FromLTRB(l, t, r, b));
        if (rect.IsEmpty) return new GlyphMask(key, null, 0, 0, 0, 0);
        if ((key.Style & GlyphStyle.Lcd) != 0) return RasterizeLcd(key, path, rect, boldWidth);
        int n = rect.Width * rect.Height;
        if (_coverage.Length < n) _coverage = new float[Math.Max(n, _coverage.Length * 2)];
        Array.Clear(_coverage, 0, n);
        bool aa = (key.Style & GlyphStyle.Aliased) == 0;
        if (boldWidth > 0f)
        {
            _scratch.Clear();
            _scratch.AppendFrom(_poly);
            _rasterizer.Fill(_scratch, FillRule.NonZero, aa, rect, _maskSink.Reset(_coverage, rect));
            foreach (var o in BoldOffsets)
            {
                _poly.Clear();
                _poly.AppendFrom(_scratch, o * boldWidth);
                _rasterizer.Fill(_poly, FillRule.NonZero, aa, rect, _maxMaskSink.Reset(_coverage, rect));
            }
        }
        else
        {
            _rasterizer.Fill(_poly, FillRule.NonZero, aa, rect, _maskSink.Reset(_coverage, rect));
        }

        byte[]? gammaLut = aa ? GetGammaLut(key) : null;

        var bytes = new byte[n];
        bool any = false;
        if (gammaLut is not null)
        {
            for (int i = 0; i < n; i++)
            {
                byte v = gammaLut[ScalarKernels.ToByte(_coverage[i])];
                bytes[i] = v;
                any |= v != 0;
            }
        }
        else
        {
            for (int i = 0; i < n; i++)
            {
                byte v = ScalarKernels.ToByte(_coverage[i]);
                bytes[i] = v;
                any |= v != 0;
            }
        }
        return any ? new GlyphMask(key, bytes, rect.X, rect.Y, rect.Width, rect.Height) : new GlyphMask(key, null, 0, 0, 0, 0);
    }

    static byte[]? GetGammaLut(in GlyphKey key) => (key.Style & GlyphStyle.LightForeground) != 0
        ? key.DeviceSize <= 32f ? LightUiGammaLut : LightLargeGammaLut
        : (key.Style & GlyphStyle.MidForeground) != 0 ? MidGammaLut : null;

    // 横向每设备像素取三份覆盖率；对相邻子像素用对称五抽头滤波压低彩边。
    // 写入范围和 A8 相同，避免字形在局部重绘时越过现有的损伤边界。
    GlyphMask RasterizeLcd(in GlyphKey key, VectorPath path, PixelRect rect, float boldWidth)
    {
        const int radius = 2;
        int width = rect.Width * 3, stride = width + radius * 2;
        var samples = new PixelRect(rect.X * 3 - radius, rect.Y, stride, rect.Height);
        int n = stride * rect.Height;
        if (_coverage.Length < n) _coverage = new float[Math.Max(n, _coverage.Length * 2)];
        Array.Clear(_coverage, 0, n);
        _poly.Clear();
        Flattener.FlattenToPolygons(path, Matrix3x2.CreateScale(3f, 1f), Flattener.DefaultTolerance, _poly);
        _rasterizer.Fill(_poly, FillRule.NonZero, true, samples, _maskSink.Reset(_coverage, samples));
        if (boldWidth > 0f)
        {
            // 合成加粗与 A8 路径相同（平移副本取 max），横向平移量同样放大三倍；取 max 在滤波之前，子像素边缘不会叠加。
            _scratch.Clear();
            _scratch.AppendFrom(_poly);
            foreach (var o in BoldOffsets)
            {
                _poly.Clear();
                _poly.AppendFrom(_scratch, new Vector2(o.X * 3f, o.Y) * boldWidth);
                _rasterizer.Fill(_poly, FillRule.NonZero, true, samples, _maxMaskSink.Reset(_coverage, samples));
            }
        }

        var gamma = GetGammaLut(key);
        var coverage = new byte[width * rect.Height];
        for (int y = 0; y < rect.Height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * stride + x;
                float filtered = (8f * (_coverage[i] + _coverage[i + 4])
                    + 77f * (_coverage[i + 1] + _coverage[i + 3]) + 86f * _coverage[i + 2]) * (1f / 256f);
                byte b = ScalarKernels.ToByte(filtered);
                coverage[y * width + x] = gamma is null ? b : gamma[b];
            }
        }
        return new GlyphMask(key, coverage, rect.X, rect.Y, rect.Width, rect.Height);
    }

    /// <summary>
    /// 回退路径：把 [start, start + count) 的字形轮廓变换到局部坐标、追加到 <paramref name="pb"/>（调用方在当前变换下填充）。
    /// 逐字形按「'head' 包围盒 + 1 em」对设备裁剪范围 <paramref name="clip"/> 剔除：超大字号下只有少数字形可见，避免为不可见的字形展平大量曲线。
    /// </summary>
    public static void AppendOutlines(GlyphRun run, Point origin, int start, int count, in Matrix3x2 ctm, PixelRect clip, PathBuilder pb)
    {
        var face = run.Face;
        float scale = run.Size / face.Metrics.UnitsPerEm;
        var glyphMatrix = GlyphMatrix(scale, run.IsSyntheticOblique);
        float bold = run.IsSyntheticBold ? GlyphRun.GetSyntheticBoldExtent(run.Size) : 0;
        var glyphs = run.Glyphs;
        var positions = run.Positions;
        GetCullExtents(face, run.IsSyntheticOblique, run.Size, 0, out float cl, out float ct, out float cr, out float cb);
        for (int i = start; i < start + count; i++)
        {
            float x = origin.X + positions[i].X, y = origin.Y + positions[i].Y;
            if (!(Math.Abs(x) < 1e7f) || !(Math.Abs(y) < 1e7f)) continue;
            var dev = Rect.FromLTRB(x + cl, y + ct, x + cr, y + cb).TransformBounds(ctm);
            if (!(dev.Right >= clip.X - 1 && dev.Left <= clip.Right + 1 && dev.Bottom >= clip.Y - 1 && dev.Top <= clip.Bottom + 1)) continue;
            if (!face.GetOutline(glyphs[i], run.Variation, pb, glyphMatrix * Matrix3x2.CreateTranslation(x, y))) continue;
            if (bold > 0)
                foreach (var o in BoldOffsets)
                    face.GetOutline(glyphs[i], run.Variation, pb, glyphMatrix * Matrix3x2.CreateTranslation(x + o.X * bold, y + o.Y * bold));
        }
    }

    /// <summary>把指定位置与字形 ID（用于 COLR 图层）的轮廓追加到 <paramref name="pb"/>。</summary>
    public static void AppendSingleOutline(GlyphRun run, Point origin, int index, ushort glyphId, in Matrix3x2 ctm, PixelRect clip, PathBuilder pb)
    {
        var face = run.Face;
        float scale = run.Size / face.Metrics.UnitsPerEm;
        var glyphMatrix = GlyphMatrix(scale, run.IsSyntheticOblique);
        float bold = run.IsSyntheticBold ? GlyphRun.GetSyntheticBoldExtent(run.Size) : 0;
        var pos = run.Positions[index];
        float x = origin.X + pos.X, y = origin.Y + pos.Y;
        if (!(Math.Abs(x) < 1e7f) || !(Math.Abs(y) < 1e7f)) return;
        GetCullExtents(face, run.IsSyntheticOblique, run.Size, 0, out float cl, out float ct, out float cr, out float cb);
        var dev = Rect.FromLTRB(x + cl, y + ct, x + cr, y + cb).TransformBounds(ctm);
        if (!(dev.Right >= clip.X - 1 && dev.Left <= clip.Right + 1 && dev.Bottom >= clip.Y - 1 && dev.Top <= clip.Bottom + 1)) return;
        if (!face.GetOutline(glyphId, run.Variation, pb, glyphMatrix * Matrix3x2.CreateTranslation(x, y))) return;
        if (bold > 0)
            foreach (var o in BoldOffsets)
                face.GetOutline(glyphId, run.Variation, pb, glyphMatrix * Matrix3x2.CreateTranslation(x + o.X * bold, y + o.Y * bold));
    }
}
