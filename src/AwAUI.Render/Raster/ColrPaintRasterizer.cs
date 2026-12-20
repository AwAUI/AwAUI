using System;
using System.Buffers;
using System.Numerics;
using AwAUI.ColorFonts;
using AwAUI.Graphics;
using AwAUI.Graphics.Text;

namespace AwAUI.Render.Raster;

/// <summary>
/// 把一个 COLR v1 彩色字形（绘制图，见 src/Shared/OpenType/ColrTables.cs）一次性光栅化为预乘 RGBA8 位图。
/// <para>
/// 结果按（字形、设备字号、1/4 px 子像素、前景色……）缓存在 <see cref="ColorGlyphTables"/>，之后与 sbix / CBDT 位图字形走同一条
/// 「彩色位图」路径绘制，软件与 GPU 后端都不需要新的着色器。
/// </para>
/// <para>
/// 实现：浮点预乘 RGBA 图层；PaintGlyph 用共享的 <see cref="Rasterizer"/>（与字形掩码相同的解析覆盖率）生成轮廓覆盖率并与当前裁剪相乘；
/// 纯色与线性 / 两圆锥形径向 / 扫掠渐变逐像素求值（像素中心经逆变换回到设计单位）；PaintComposite 把背景与源分别渲染到独立图层，
/// 再用 <see cref="Blender.Blend"/> 按 Porter-Duff / 可分离 / 非可分离模式合成，结果按当前裁剪 SrcOver 到目标。
/// 颜色在 sRGB 编码值上做插值与合成（与 FreeType / Skia / HarfBuzz 一致），渐变色标在预乘空间插值。
/// </para>
/// 不是线程安全的：每个线程一个实例（见 <see cref="ColorGlyphTables"/>）。
/// </summary>
internal sealed class ColrPaintRasterizer
{
    /// <summary>位图最大像素数；超出时按比例缩小光栅化，绘制时再放大（与大字号的位图字形一样）。</summary>
    public const int MaxBitmapPixels = 512 * 512;

    static readonly Matrix3x2 FlipY = Matrix3x2.CreateScale(1, -1);

    readonly Rasterizer _rasterizer = new();
    readonly PolyList _poly = new();
    readonly MaskSink _maskSink = new();
    readonly PathBuilder _pb = new();

    FontFace _face = null!;
    FontVariation _variation;
    CpalTable? _cpal;
    int _palette;
    Color _foreground;
    int _w, _h;
    int _steps;

    /// <summary>
    /// 光栅化 <paramref name="glyph"/>。<paramref name="fontToDevice"/> 把设计单位（y 向上）映射到设备像素（y 向下），原点即字形原点。
    /// 返回 null 表示没有可见内容；否则 <paramref name="deviceRect"/> 是位图在同一设备坐标系中的目标矩形（通常与像素对齐、1:1；
    /// 位图被缩小时宽高大于位图尺寸）。
    /// </summary>
    public Bitmap? Render(FontFace face, in FontVariation variation, ColrGlyph glyph, CpalTable? cpal, int palette, Color foreground,
        Matrix3x2 fontToDevice, out Rect deviceRect)
    {
        deviceRect = default;
        if (!TryGetDeviceBounds(face, variation, glyph, fontToDevice, out var dev)) return null;
        var rect = PixelRect.RoundOut(dev);
        if (rect.Width <= 0 || rect.Height <= 0) return null;

        // 过大时缩小光栅化（绕设备原点缩放，再按比例放大回 deviceRect）
        float down = 1f;
        long pixels = (long)rect.Width * rect.Height;
        if (pixels > MaxBitmapPixels)
        {
            down = MathF.Sqrt(MaxBitmapPixels / (float)pixels) * 0.999f;
            fontToDevice *= Matrix3x2.CreateScale(down);
            rect = PixelRect.RoundOut(new Rect(dev.X * down, dev.Y * down, dev.Width * down, dev.Height * down));
            if (rect.Width <= 0 || rect.Height <= 0 || (long)rect.Width * rect.Height > MaxBitmapPixels) return null;
        }

        _face = face;
        _variation = variation;
        _cpal = cpal;
        _palette = palette;
        _foreground = foreground;
        _w = rect.Width;
        _h = rect.Height;
        _steps = 0;
        int n = _w * _h;
        var local = fontToDevice * Matrix3x2.CreateTranslation(-rect.X, -rect.Y);

        var target = RentClear(n * 4);
        float[]? clip = null;
        try
        {
            if (glyph.ClipBox is { } box)
            {
                clip = RentClear(n);
                if (!FillClipBox(box, local, clip)) return null;
            }
            RenderPaint(glyph.Root, local, target, clip, 0);
            var bmp = ToBitmap(target);
            if (bmp is null) return null;
            float inv = 1f / down;
            deviceRect = new Rect(rect.X * inv, rect.Y * inv, rect.Width * inv, rect.Height * inv);
            return bmp;
        }
        finally
        {
            Return(target);
            if (clip is not null) Return(clip);
            _face = null!;
            _cpal = null;
        }
    }

    /// <summary>
    /// 设备空间的绘制范围：有裁剪框时取裁剪框（规范：框外的内容不得绘制）；否则取绘制图中 PaintGlyph 轮廓的并集，
    /// 有无界填充（不在任何 PaintGlyph 之内）时并上字体的 'head' 包围盒。
    /// </summary>
    static bool TryGetDeviceBounds(FontFace face, in FontVariation variation, ColrGlyph glyph, in Matrix3x2 m, out Rect dev)
    {
        if (glyph.ClipBox is { } box)
        {
            dev = new Rect(box.XMin, box.YMin, box.XMax - box.XMin, box.YMax - box.YMin).TransformBounds(m);
        }
        else
        {
            bool any = glyph.TryGetPaintBounds(face, variation, m, out dev, out bool bounded);
            if (!bounded)
            {
                var fm = face.Metrics;
                if (fm.XMax > fm.XMin && fm.YMax > fm.YMin)
                {
                    var head = new Rect(fm.XMin, fm.YMin, fm.XMax - fm.XMin, fm.YMax - fm.YMin).TransformBounds(m);
                    dev = any ? Rect.FromLTRB(MathF.Min(dev.Left, head.Left), MathF.Min(dev.Top, head.Top),
                        MathF.Max(dev.Right, head.Right), MathF.Max(dev.Bottom, head.Bottom)) : head;
                    any = true;
                }
            }
            if (!any) return false;
        }
        // 损坏的字体可能给出巨大或非有限的坐标：先在浮点上判断，避免取整溢出
        return float.IsFinite(dev.X) && float.IsFinite(dev.Y) && float.IsFinite(dev.Width) && float.IsFinite(dev.Height)
            && Math.Abs(dev.X) < 1e6f && Math.Abs(dev.Y) < 1e6f && dev.Width < 1e6f && dev.Height < 1e6f
            && dev.Width > 0 && dev.Height > 0;
    }

    // ---------------------------------------------------------------- 绘制图

    void RenderPaint(ColrPaint? paint, Matrix3x2 m, float[] target, float[]? clip, int depth)
    {
        if (paint is null || depth > ColrTable.MaxDepth || ++_steps > ColrTable.MaxRenderSteps) return;
        switch (paint)
        {
            case ColrPaintLayers layers:
                foreach (var layer in layers.Layers) RenderPaint(layer, m, target, clip, depth + 1);
                break;

            case ColrPaintSolid solid:
            {
                var c = Resolve(solid.PaletteIndex, solid.Alpha);
                if (c.W > 0) FillSolid(target, clip, c);
                break;
            }

            case ColrPaintLinearGradient or ColrPaintRadialGradient or ColrPaintSweepGradient:
                FillGradient(paint, m, target, clip);
                break;

            case ColrPaintGlyph g:
            {
                var mask = RentClear(_w * _h);
                try
                {
                    if (!FillOutline(g.GlyphId, m, mask)) return;
                    if (clip is not null) Multiply(mask, clip);
                    RenderPaint(g.Child, m, target, mask, depth + 1);
                }
                finally
                {
                    Return(mask);
                }
                break;
            }

            case ColrPaintColrGlyph cg:
            {
                // 与 HarfBuzz 一致：被引用字形若有裁剪框，在它的子图外再裁一次
                if (cg.ClipBox is not { } box)
                {
                    RenderPaint(cg.Child, m, target, clip, depth + 1);
                    break;
                }
                var mask = RentClear(_w * _h);
                try
                {
                    if (!FillClipBox(box, m, mask)) return;
                    if (clip is not null) Multiply(mask, clip);
                    RenderPaint(cg.Child, m, target, mask, depth + 1);
                }
                finally
                {
                    Return(mask);
                }
                break;
            }

            case ColrPaintTransform t:
                RenderPaint(t.Child, t.Matrix * m, target, clip, depth + 1);
                break;

            case ColrPaintComposite c:
                Composite(c, m, target, clip, depth);
                break;
        }
    }

    void Composite(ColrPaintComposite c, in Matrix3x2 m, float[] target, float[]? clip, int depth)
    {
        int n = _w * _h;
        var backdrop = RentClear(n * 4);
        var source = RentClear(n * 4);
        try
        {
            // 背景与源各自在独立（不裁剪）的图层中渲染；当前裁剪只作用于合成结果
            RenderPaint(c.Backdrop, m, backdrop, null, depth + 1);
            RenderPaint(c.Source, m, source, null, depth + 1);
            bool dest = c.Mode == ColrCompositeMode.Dest;
            var mode = ToBlendMode(c.Mode);
            for (int i = 0; i < n; i++)
            {
                float cov = clip is null ? 1f : clip[i];
                if (cov <= 0) continue;
                int o = i * 4;
                var b = new Vector4(backdrop[o], backdrop[o + 1], backdrop[o + 2], backdrop[o + 3]);
                Vector4 r;
                if (dest) r = b;
                else
                {
                    var s = new Vector4(source[o], source[o + 1], source[o + 2], source[o + 3]);
                    if (s.W <= 0 && b.W <= 0) continue;
                    r = Vector4.Clamp(Blender.Blend(s, b, mode), Vector4.Zero, Vector4.One);
                }
                Over(target, o, r, cov);
            }
        }
        finally
        {
            Return(backdrop);
            Return(source);
        }
    }

    static BlendMode ToBlendMode(ColrCompositeMode mode) => mode switch
    {
        ColrCompositeMode.Clear => BlendMode.Clear,
        ColrCompositeMode.Src => BlendMode.Src,
        ColrCompositeMode.SrcOver => BlendMode.SrcOver,
        ColrCompositeMode.DestOver => BlendMode.DstOver,
        ColrCompositeMode.SrcIn => BlendMode.SrcIn,
        ColrCompositeMode.DestIn => BlendMode.DstIn,
        ColrCompositeMode.SrcOut => BlendMode.SrcOut,
        ColrCompositeMode.DestOut => BlendMode.DstOut,
        ColrCompositeMode.SrcAtop => BlendMode.SrcAtop,
        ColrCompositeMode.DestAtop => BlendMode.DstAtop,
        ColrCompositeMode.Xor => BlendMode.Xor,
        ColrCompositeMode.Plus => BlendMode.Plus,
        ColrCompositeMode.Screen => BlendMode.Screen,
        ColrCompositeMode.Overlay => BlendMode.Overlay,
        ColrCompositeMode.Darken => BlendMode.Darken,
        ColrCompositeMode.Lighten => BlendMode.Lighten,
        ColrCompositeMode.ColorDodge => BlendMode.ColorDodge,
        ColrCompositeMode.ColorBurn => BlendMode.ColorBurn,
        ColrCompositeMode.HardLight => BlendMode.HardLight,
        ColrCompositeMode.SoftLight => BlendMode.SoftLight,
        ColrCompositeMode.Difference => BlendMode.Difference,
        ColrCompositeMode.Exclusion => BlendMode.Exclusion,
        ColrCompositeMode.Multiply => BlendMode.Multiply,
        ColrCompositeMode.HslHue => BlendMode.Hue,
        ColrCompositeMode.HslSaturation => BlendMode.Saturation,
        ColrCompositeMode.HslColor => BlendMode.Color,
        ColrCompositeMode.HslLuminosity => BlendMode.Luminosity,
        _ => BlendMode.Clear,
    };

    // ---------------------------------------------------------------- 覆盖率

    /// <summary>把字形轮廓（设计单位）在 <paramref name="m"/> 下的覆盖率写入 <paramref name="mask"/>（已清零）。没有轮廓时返回 false。</summary>
    bool FillOutline(ushort glyphId, in Matrix3x2 m, float[] mask)
    {
        _pb.Clear();
        _pb.FillRule = FillRule.NonZero;
        if (!_face.GetOutline(glyphId, _variation, _pb, FlipY * m)) return false;
        var path = _pb.ToPathShared();
        if (path.IsEmpty) return false;
        _poly.Clear();
        Flattener.FlattenToPolygons(path, Matrix3x2.Identity, Flattener.DefaultTolerance, _poly);
        return FillPoly(mask);
    }

    bool FillClipBox(in ColrClipBox box, in Matrix3x2 m, float[] mask)
    {
        _poly.Clear();
        _poly.BeginContour();
        _poly.Add(Vector2.Transform(new Vector2(box.XMin, box.YMin), m));
        _poly.Add(Vector2.Transform(new Vector2(box.XMax, box.YMin), m));
        _poly.Add(Vector2.Transform(new Vector2(box.XMax, box.YMax), m));
        _poly.Add(Vector2.Transform(new Vector2(box.XMin, box.YMax), m));
        return FillPoly(mask);
    }

    bool FillPoly(float[] mask)
    {
        if (!_poly.TryGetBounds(out float l, out float t, out float r, out float b)) return false;
        // 巨大或非有限的坐标（损坏的变换）：不光栅化，避免取整溢出
        if (!(Math.Abs(l) < 1e7f && Math.Abs(t) < 1e7f && Math.Abs(r) < 1e7f && Math.Abs(b) < 1e7f)) return false;
        var rect = new PixelRect(0, 0, _w, _h);
        _rasterizer.Fill(_poly, FillRule.NonZero, true, rect, _maskSink.Reset(mask, rect));
        return true;
    }

    void Multiply(float[] mask, float[] clip)
    {
        int n = _w * _h;
        for (int i = 0; i < n; i++) mask[i] *= clip[i];
    }

    // ---------------------------------------------------------------- 填充

    /// <summary>调色板颜色（预乘）。0xFFFF 为前景色，alpha 相乘；缺少 CPAL 或索引越界时用黑色（与 v0 图层一致）。</summary>
    Vector4 Resolve(ushort paletteIndex, float alpha)
    {
        Color c;
        if (paletteIndex == 0xFFFF) c = _foreground;
        else if (_cpal is null || !_cpal.TryGetColor(_palette, paletteIndex, out c)) c = Color.Black;
        float a = Math.Clamp(c.A * alpha, 0f, 1f);
        return new Vector4(c.R * a, c.G * a, c.B * a, a);
    }

    void FillSolid(float[] target, float[]? clip, Vector4 c)
    {
        int n = _w * _h;
        for (int i = 0; i < n; i++)
        {
            float cov = clip is null ? 1f : clip[i];
            if (cov > 0) Over(target, i * 4, c, cov);
        }
    }

    static void Over(float[] t, int o, Vector4 c, float cov)
    {
        if (cov < 1f) c *= cov;
        float k = 1f - c.W;
        t[o] = c.X + t[o] * k;
        t[o + 1] = c.Y + t[o + 1] * k;
        t[o + 2] = c.Z + t[o + 2] * k;
        t[o + 3] = c.W + t[o + 3] * k;
    }

    void FillGradient(ColrPaint paint, in Matrix3x2 m, float[] target, float[]? clip)
    {
        // 变换把圆压成线（或任何退化变换）时渐变是退化的，规范要求不绘制
        if (!Matrix3x2.Invert(m, out var inv) || !float.IsFinite(inv.M11 + inv.M12 + inv.M21 + inv.M22 + inv.M31 + inv.M32)) return;

        ColrColorLine line;
        int kind;
        // 线性：t = (p − p₀)·g / |g|²；径向：两圆锥形；扫掠：角度
        Vector2 p0 = default, g = default, c0 = default, cd = default;
        float r0 = 0, dr = 0, a = 0, start = 0, end = 0;
        switch (paint)
        {
            case ColrPaintLinearGradient lin:
            {
                line = lin.ColorLine;
                kind = 0;
                p0 = lin.P0;
                Vector2 v1 = lin.P1 - lin.P0, v2 = lin.P2 - lin.P0;
                if (v1 == Vector2.Zero || v2 == Vector2.Zero) return;   // p₁ 或 p₂ 与 p₀ 重合：不绘制
                // 把 p₁ 投影到过 p₀、垂直于 p₀p₂ 的直线上（等色线平行于 p₀p₂）
                var perp = new Vector2(-v2.Y, v2.X);
                float pp = Vector2.Dot(perp, perp);
                g = perp * (Vector2.Dot(v1, perp) / pp);
                float gg = Vector2.Dot(g, g);
                // p₀p₂ 与 p₀p₁ 平行（或几乎平行）：不绘制
                if (!(gg > 1e-6f * Vector2.Dot(v1, v1))) return;
                g /= gg;
                break;
            }
            case ColrPaintRadialGradient rad:
            {
                line = rad.ColorLine;
                kind = 1;
                c0 = rad.C0;
                cd = rad.C1 - rad.C0;
                r0 = rad.R0;
                dr = rad.R1 - rad.R0;
                if (cd == Vector2.Zero && dr == 0) return;           // 两圆相同
                if (rad.R0 == 0 && rad.R1 == 0) return;              // 两个半径都为 0
                a = Vector2.Dot(cd, cd) - dr * dr;
                break;
            }
            case ColrPaintSweepGradient sweep:
                line = sweep.ColorLine;
                kind = 2;
                c0 = sweep.Center;
                start = sweep.StartAngle;
                end = sweep.EndAngle;
                break;
            default:
                return;
        }

        var ramp = new ColorRamp(line, this);
        if (!ramp.Drawable) return;
        bool sweepPadStep = kind == 2 && start == end;
        if (sweepPadStep && line.Extend != ColrExtend.Pad) return;   // 起止角相同且 repeat / reflect：不绘制

        for (int y = 0; y < _h; y++)
        {
            for (int x = 0; x < _w; x++)
            {
                int i = y * _w + x;
                float cov = clip is null ? 1f : clip[i];
                if (cov <= 0) continue;
                var p = Vector2.Transform(new Vector2(x + 0.5f, y + 0.5f), inv);
                float t;
                if (kind == 0)
                {
                    t = Vector2.Dot(p - p0, g);
                }
                else if (kind == 1)
                {
                    if (!RadialT(p - c0, cd, r0, dr, a, out t)) continue;
                }
                else
                {
                    var d = p - c0;
                    float angle = MathF.Atan2(d.Y, d.X) * (180f / MathF.PI);
                    if (angle < 0) angle += 360f;
                    if (angle >= 360f) angle -= 360f;
                    t = sweepPadStep
                        ? (angle < start ? float.NegativeInfinity : float.PositiveInfinity)
                        : (angle - start) / (end - start);
                }
                if (!ramp.TrySample(t, out var c) || c.W <= 0) continue;
                Over(target, i * 4, c, cov);
            }
        }
    }

    /// <summary>
    /// 两圆锥形渐变（与 HTML canvas 的 createRadialGradient 相同）：圆心 c(t) = c₀ + t·cd、半径 r(t) = r₀ + t·dr，
    /// 取使 |p − c(t)| = r(t) 且 r(t) ≥ 0 的最大 t；无解时该像素不绘制。<paramref name="pd"/> = p − c₀。
    /// </summary>
    static bool RadialT(Vector2 pd, Vector2 cd, float r0, float dr, float a, out float t)
    {
        float b = Vector2.Dot(pd, cd) + r0 * dr;
        float c = Vector2.Dot(pd, pd) - r0 * r0;
        if (MathF.Abs(a) < 1e-6f * MathF.Max(1f, Vector2.Dot(cd, cd) + dr * dr))
        {
            if (b == 0) { t = 0; return false; }
            t = c / (2 * b);
            return r0 + t * dr >= 0;
        }
        float disc = b * b - a * c;
        if (disc < 0) { t = 0; return false; }
        float sq = MathF.Sqrt(disc);
        float t1 = (b + sq) / a, t2 = (b - sq) / a;
        float hi = MathF.Max(t1, t2), lo = MathF.Min(t1, t2);
        if (r0 + hi * dr >= 0) { t = hi; return true; }
        if (r0 + lo * dr >= 0) { t = lo; return true; }
        t = 0;
        return false;
    }

    /// <summary>
    /// 颜色线采样：色标位置的范围 [s₀, s₁] 归一化到 [0, 1] 后按延伸方式（pad / repeat / reflect）折回，再在相邻色标之间按预乘颜色线性插值。
    /// 同一位置的多个色标：低于该位置用第一个，等于或高于用最后一个（色标已稳定排序）。
    /// </summary>
    readonly struct ColorRamp
    {
        readonly float[] _offsets;
        readonly Vector4[] _colors;
        readonly ColrExtend _extend;
        readonly float _s0, _range;

        public ColorRamp(ColrColorLine line, ColrPaintRasterizer owner)
        {
            var stops = line.Stops;
            _extend = line.Extend;
            _offsets = new float[stops.Length];
            _colors = new Vector4[stops.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                _offsets[i] = stops[i].Offset;
                _colors[i] = owner.Resolve(stops[i].PaletteIndex, stops[i].Alpha);
            }
            _s0 = stops.Length > 0 ? stops[0].Offset : 0;
            _range = stops.Length > 0 ? stops[^1].Offset - _s0 : 0;
            // 没有色标：全透明；所有色标同一位置且 repeat / reflect：颜色线不合法，不绘制
            Drawable = stops.Length > 0 && (_range > 0 || stops.Length == 1 || _extend == ColrExtend.Pad);
        }

        public bool Drawable { get; }

        public bool TrySample(float t, out Vector4 color)
        {
            int n = _offsets.Length;
            if (n == 1)
            {
                color = _colors[0];
                return true;
            }
            if (float.IsNaN(t))
            {
                color = default;
                return false;
            }
            float x;
            if (_range <= 0)
            {
                // 所有色标同一位置（pad）：低于该位置用第一个色标，等于或高于用最后一个
                color = t < _s0 ? _colors[0] : _colors[n - 1];
                return true;
            }
            float u = (t - _s0) / _range;
            switch (_extend)
            {
                case ColrExtend.Repeat:
                    if (!float.IsFinite(u)) { color = default; return false; }
                    u -= MathF.Floor(u);
                    break;
                case ColrExtend.Reflect:
                    if (!float.IsFinite(u)) { color = default; return false; }
                    u -= 2f * MathF.Floor(u * 0.5f);
                    if (u > 1f) u = 2f - u;
                    break;
                default:
                    u = u < 0 ? 0 : u > 1 ? 1 : u;
                    break;
            }
            x = _s0 + u * _range;
            int k = 0;
            while (k < n && _offsets[k] <= x) k++;
            if (k == 0) color = _colors[0];
            else if (k == n) color = _colors[n - 1];
            else
            {
                float span = _offsets[k] - _offsets[k - 1];
                float f = span > 0 ? (x - _offsets[k - 1]) / span : 0f;
                color = Vector4.Lerp(_colors[k - 1], _colors[k], f);
            }
            return true;
        }
    }

    // ---------------------------------------------------------------- 输出与缓冲

    Bitmap? ToBitmap(float[] layer)
    {
        bool any = false;
        int n = _w * _h;
        for (int i = 0; i < n && !any; i++) any = layer[i * 4 + 3] * 255f >= 0.5f;
        if (!any) return null;
        var bmp = new Bitmap(new PixelSize(_w, _h), PixelFormat.Rgba8888);
        for (int y = 0; y < _h; y++)
        {
            var row = bmp.GetRow(y);
            for (int x = 0; x < _w; x++)
            {
                int o = (y * _w + x) * 4;
                float alpha = Math.Clamp(layer[o + 3], 0f, 1f);
                // 预乘：颜色分量不超过 alpha
                row[x * 4] = ScalarKernels.ToByte(Math.Clamp(layer[o], 0f, alpha));
                row[x * 4 + 1] = ScalarKernels.ToByte(Math.Clamp(layer[o + 1], 0f, alpha));
                row[x * 4 + 2] = ScalarKernels.ToByte(Math.Clamp(layer[o + 2], 0f, alpha));
                row[x * 4 + 3] = ScalarKernels.ToByte(alpha);
            }
        }
        bmp.Invalidate();
        return bmp;
    }

    static float[] RentClear(int n)
    {
        var a = ArrayPool<float>.Shared.Rent(n);
        Array.Clear(a, 0, n);
        return a;
    }

    static void Return(float[] a) => ArrayPool<float>.Shared.Return(a);
}
