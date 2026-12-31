using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using CssShadow = AwAUI.Css.Values.Shadow;

namespace AwAUI.UI;

/// <summary>
/// 盒绘制器（design/05「绘制与层」）：按计算样式与布局结果录制一个元素的背景、边框、圆角、盒阴影与轮廓。
/// 所有矩形为逻辑坐标，已对齐设备像素；边框宽度按 CSS 规则向下对齐到设备像素（非零时至少 1 个设备像素）。
/// <para>
/// 盒局部坐标：传入的边框盒原点（对齐设备像素）只用作平移量，几何在以它为原点的局部坐标 (0, 0, 宽, 高) 中构造并录制
/// （<c>Save → Translate(原点) → 局部绘制 → Restore</c>）。录制单元被整体平移复用时（design/05 单元复用），设备空间的整数平移增量
/// 精确累加（<see cref="MatrixExtensions.PreTranslate"/>），所以渐变起点、虚线相位、圆角曲线、阴影等非整数几何与整树重建逐位相同；
/// 若按「原点 + 局部偏移」的绝对坐标录制，两者在分数缩放下的末位舍入不同，落在量化边界上就差一级抗锯齿。
/// 只由对齐设备像素的不透明纯色矩形组成的装饰（最常见的纯色背景、直角实线边框）在绝对坐标中也逐位相同，
/// 省掉这三条命令（<see cref="IsPixelExact"/>）。宽高必须与重建路径同源（布局的对齐尺寸或局部对齐结果），不能由两个绝对坐标相减得到。
/// </para>
/// </summary>
internal static partial class BoxPainter
{
    /// <summary>四边（上、右、下、左）对齐到设备像素后的边框宽度；样式为 none / hidden 时为 0。</summary>
    public readonly struct BorderWidths
    {
        public BorderWidths(float top, float right, float bottom, float left)
        {
            Top = top;
            Right = right;
            Bottom = bottom;
            Left = left;
        }

        public float Top { get; }
        public float Right { get; }
        public float Bottom { get; }
        public float Left { get; }
        public bool IsZero => Top <= 0 && Right <= 0 && Bottom <= 0 && Left <= 0;
    }

    public static float SnapWidth(float w, float scale)
    {
        if (!(w > 0) || float.IsInfinity(w)) return 0;
        float device = (float)Math.Floor(w * scale + 1e-3f);
        return Math.Max(1, device) / scale;
    }

    static bool Visible(CssLineStyle s) => s is not (CssLineStyle.None or CssLineStyle.Hidden);

    public static BorderWidths GetBorderWidths(ComputedStyle s, float scale) => new(
        Visible(s.BorderTopStyle) ? SnapWidth(s.BorderTopWidth, scale) : 0,
        Visible(s.BorderRightStyle) ? SnapWidth(s.BorderRightWidth, scale) : 0,
        Visible(s.BorderBottomStyle) ? SnapWidth(s.BorderBottomWidth, scale) : 0,
        Visible(s.BorderLeftStyle) ? SnapWidth(s.BorderLeftWidth, scale) : 0);

    static Size Corner(CornerRadius r, Rect rect)
    {
        float h = r.Horizontal.Resolve(rect.Width), v = r.Vertical.Resolve(rect.Height);
        if (!(h > 0) || !(v > 0) || float.IsInfinity(h) || float.IsInfinity(v)) return default;
        return new Size(h, v);
    }

    /// <summary>边框盒的圆角矩形（百分比半径相对边框盒；重叠时按 CSS 等比缩小）。</summary>
    public static RoundRect OuterShape(ComputedStyle s, Rect r)
    {
        var tl = s.BorderTopLeftRadius;
        var tr = s.BorderTopRightRadius;
        var br = s.BorderBottomRightRadius;
        var bl = s.BorderBottomLeftRadius;
        if (tl.IsZero && tr.IsZero && br.IsZero && bl.IsZero) return new RoundRect(r, 0);
        return new(r, Corner(tl, r), Corner(tr, r), Corner(br, r), Corner(bl, r));
    }

    /// <summary>内边距盒（边框内缘）的圆角矩形：内缘半径 = 外缘半径 − 相邻边框宽度（不小于 0）。</summary>
    public static RoundRect InnerShape(in RoundRect outer, in BorderWidths b)
    {
        var r = outer.Rect;
        var rect = Rect.FromLTRB(r.Left + b.Left, r.Top + b.Top, Math.Max(r.Left + b.Left, r.Right - b.Right), Math.Max(r.Top + b.Top, r.Bottom - b.Bottom));
        if (outer.IsRect) return new RoundRect(rect, 0);
        static Size Shrink(Size s, float w, float h) => new(Math.Max(0, s.Width - w), Math.Max(0, s.Height - h));
        return new RoundRect(rect, Shrink(outer.TopLeft, b.Left, b.Top), Shrink(outer.TopRight, b.Right, b.Top),
            Shrink(outer.BottomRight, b.Right, b.Bottom), Shrink(outer.BottomLeft, b.Left, b.Bottom));
    }

    /// <summary>
    /// 外阴影 → 背景色 → 背景图层（渐变与图片）→ 内阴影 → 边框。<paramref name="background"/> 给出内容盒（相对边框盒原点）、已解码的图片与剔除矩形。
    /// 非平凡的几何在盒局部坐标中录制（见类型说明）。
    /// </summary>
    public static void PaintBox(DrawingContext dc, ComputedStyle s, Rect border, float scale, bool skipBackgroundColor, in BackgroundContext background = default)
    {
        if (border.Width <= 0 && border.Height <= 0) return;
        PaintBox(dc, s, border, OuterShape(s, border), scale, skipBackgroundColor, in background);
    }

    /// <summary>复用调用方已计算的 <paramref name="outer"/>，避免同一元素在绘制与命中测试间重复求圆角盒。</summary>
    public static void PaintBox(DrawingContext dc, ComputedStyle s, Rect border, in RoundRect outer, float scale, bool skipBackgroundColor, in BackgroundContext background = default)
    {
        if (border.Width <= 0 && border.Height <= 0) return;
        var widths = GetBorderWidths(s, scale);
        // 高频无圆角/无边框/无阴影/无背景图的纯色矩形直出快路径（如仪表盘/表格单元格），跳过 IsPixelExact 与 PaintBoxCore 分发
        if (outer.IsRect && widths.IsZero && s.BoxShadow.IsNone && s.BackgroundImage.IsNone && !HasBorderImage(s))
        {
            if (skipBackgroundColor) return;
            var bg = s.ResolveColor(s.BackgroundColor);
            if (bg.IsTransparent) return;
            if (bg.IsOpaque && s.BackgroundClip.GetRepeated(0) is CssBackgroundClip.BorderBox or CssBackgroundClip.PaddingBox)
            {
                dc.FillRect(border, bg);
                return;
            }
        }
        if ((border.X == 0 && border.Y == 0) || IsPixelExact(s, in outer, widths, skipBackgroundColor, paintBorder: true))
        {
            PaintBoxCore(dc, s, in outer, widths, scale, skipBackgroundColor, background.At(border.X, border.Y), paintBorder: true);
            return;
        }
        dc.Save();
        dc.Translate(border.X, border.Y);
        var localOuter = outer.IsRect
            ? new RoundRect(new Rect(0, 0, border.Width, border.Height), 0)
            : new RoundRect(new Rect(0, 0, border.Width, border.Height), outer.TopLeft, outer.TopRight, outer.BottomRight, outer.BottomLeft);
        PaintBoxCore(dc, s, in localOuter, widths, scale, skipBackgroundColor,
            background.LocalTo(border.X, border.Y), paintBorder: true);
        dc.Restore();
    }

    /// <summary>
    /// 盒装饰是否只由对齐设备像素的不透明纯色矩形组成：直角、没有阴影与背景图层，背景色不透明且裁剪到边框盒或内边距盒
    /// （内容盒可能含未对齐的内边距），边框四边同色、不透明且都是实线（整环）。这样的命令覆盖率只有 0 / 1（快路径按四舍五入取整像素），
    /// 按绝对坐标录制与盒局部坐标录制逐位相同，不必平移。
    /// </summary>
    static bool IsPixelExact(ComputedStyle s, in RoundRect outer, in BorderWidths widths, bool skipBackgroundColor, bool paintBorder)
    {
        if (!s.BoxShadow.IsNone || !s.BackgroundImage.IsNone) return false;
        if (paintBorder && HasBorderImage(s)) return false;
        if (!outer.IsRect) return false;
        if (!skipBackgroundColor)
        {
            var bg = s.ResolveColor(s.BackgroundColor);
            if (!bg.IsTransparent && (!bg.IsOpaque || s.BackgroundClip.GetRepeated(0) is not (CssBackgroundClip.BorderBox or CssBackgroundClip.PaddingBox)))
                return false;
        }
        if (!paintBorder || widths.IsZero) return true;
        if (!SolidOrEmpty(s.BorderTopStyle, widths.Top) || !SolidOrEmpty(s.BorderRightStyle, widths.Right)
            || !SolidOrEmpty(s.BorderBottomStyle, widths.Bottom) || !SolidOrEmpty(s.BorderLeftStyle, widths.Left)) return false;
        // 各边颜色不同时按梯形分角（对角线上的覆盖率在 0 与 1 之间），不平凡；只比较非零宽度的可见边
        Color? active = null;
        if (widths.Top > 0) active = s.ResolveColor(s.BorderTopColor);
        if (widths.Right > 0) { var cr = s.ResolveColor(s.BorderRightColor); if (active is null) active = cr; else if (active.Value != cr) return false; }
        if (widths.Bottom > 0) { var cb = s.ResolveColor(s.BorderBottomColor); if (active is null) active = cb; else if (active.Value != cb) return false; }
        if (widths.Left > 0) { var cl = s.ResolveColor(s.BorderLeftColor); if (active is null) active = cl; else if (active.Value != cl) return false; }
        return active is not { } c || c.IsOpaque || c.IsTransparent;

        static bool SolidOrEmpty(CssLineStyle style, float width) => !(width > 0) || style == CssLineStyle.Solid;
    }

    /// <param name="widths">背景的 padding-box / content-box 与内阴影使用的边框宽度。</param>
    /// <param name="paintBorder">是否画边框（折叠边框模型的表格部件由表格按格线画边框，见 BoxPainter.Tables.cs）。</param>
    static void PaintBoxCore(DrawingContext dc, ComputedStyle s, in RoundRect outer, in BorderWidths widths, float scale, bool skipBackgroundColor,
        in BackgroundContext background, bool paintBorder)
    {
        var shadows = s.BoxShadow;

        // 1. 外阴影：列表中的第一个在最上面，所以倒序绘制
        if (!shadows.IsNone)
        {
            for (int i = shadows.Shadows.Count - 1; i >= 0; i--)
            {
                var sh = shadows.Shadows[i];
                if (sh.Inset) continue;
                var bs = ToBoxShadow(s, sh);
                // 跳过完全透明的阴影层（如 Tailwind v4 未激活的 --tw-ring-shadow 占位层）
                if (bs.Color.IsTransparent) continue;
                dc.DrawBoxShadow(outer, bs);
            }
        }

        // 2–3. 背景色与背景图层（第一层在最上面），见 BoxPainter.Background.cs
        PaintBackground(dc, s, outer, widths, scale, skipBackgroundColor, background);

        // 4. 内阴影：画在内边距盒内
        if (!shadows.IsNone)
        {
            RoundRect? inner = null;
            for (int i = shadows.Shadows.Count - 1; i >= 0; i--)
            {
                var sh = shadows.Shadows[i];
                if (!sh.Inset) continue;
                var bs = ToBoxShadow(s, sh);
                if (bs.Color.IsTransparent) continue;
                inner ??= InnerShape(outer, widths);
                dc.DrawBoxShadow(inner.Value, bs);
            }
        }

        // 5. 边框：有可显示的边框图像时它替代 border-style（BoxPainter.BorderImage.cs；图像加载中或失败时仍按样式绘制）
        if (paintBorder)
        {
            if (HasBorderImage(s) && PaintBorderImage(dc, s, outer, widths, scale, background)) return;
            if (!widths.IsZero) PaintBorder(dc, s, outer, widths, scale);
        }
    }

    static BoxShadow ToBoxShadow(ComputedStyle s, in CssShadow sh) =>
        new(sh.OffsetX, sh.OffsetY, sh.Blur, sh.Spread, s.ResolveColor(sh.Color), sh.Inset);

    // ------------------------------------------------------------ 边框

    static void PaintBorder(DrawingContext dc, ComputedStyle s, in RoundRect outer, in BorderWidths w, float scale)
    {
        var inner = InnerShape(outer, w);
        var ct = s.ResolveColor(s.BorderTopColor);
        var cr = s.ResolveColor(s.BorderRightColor);
        var cb = s.ResolveColor(s.BorderBottomColor);
        var cl = s.ResolveColor(s.BorderLeftColor);
        var st = s.BorderTopStyle;
        bool uniformStyle = st == s.BorderRightStyle && st == s.BorderBottomStyle && st == s.BorderLeftStyle;
        bool uniformWidth = w.Top == w.Right && w.Top == w.Bottom && w.Top == w.Left;
        // 统一颜色只比较实际可见（宽度 > 0）的边，避免单边边框因不可见边颜色不同退化为梯形路径
        Color? activeColor = null;
        bool uniformColor = true;
        if (w.Top > 0) activeColor = ct;
        if (w.Right > 0) { if (activeColor is null) activeColor = cr; else if (activeColor.Value != cr) uniformColor = false; }
        if (w.Bottom > 0) { if (activeColor is null) activeColor = cb; else if (activeColor.Value != cb) uniformColor = false; }
        if (w.Left > 0) { if (activeColor is null) activeColor = cl; else if (activeColor.Value != cl) uniformColor = false; }

        if (uniformStyle && uniformColor && uniformWidth && st is CssLineStyle.Dashed or CssLineStyle.Dotted)
        {
            // 虚线 / 点线：沿边框中线描边
            float width = w.Top;
            var mid = new RoundRect(outer.Rect.Inflate(-width / 2), Half(outer.TopLeft, inner.TopLeft), Half(outer.TopRight, inner.TopRight),
                Half(outer.BottomRight, inner.BottomRight), Half(outer.BottomLeft, inner.BottomLeft));
            var stroke = st == CssLineStyle.Dashed
                ? new Stroke(width, StrokeCap.Butt, StrokeJoin.Miter, 4, new[] { width * 3, width * 3 })
                : new Stroke(width, StrokeCap.Round, StrokeJoin.Round, 4, new[] { 0f, width * 2 });
            if (mid.IsRect) dc.StrokeRect(mid.Rect, ct, stroke);
            else dc.StrokeRoundRect(mid, ct, stroke);
            return;
        }

        // double / groove / ridge / inset / outset 与分边的 dashed / dotted：按色带分解（BoxPainter.BorderStyles.cs）
        var sides = new StyledSides(new StyledSide(st, ct, w.Top), new StyledSide(s.BorderRightStyle, cr, w.Right),
            new StyledSide(s.BorderBottomStyle, cb, w.Bottom), new StyledSide(s.BorderLeftStyle, cl, w.Left));
        if (NeedsStyledPainter(sides))
        {
            PaintStyledBorder(dc, outer, inner, w, sides, scale);
            return;
        }

        // 其余：solid
        if (uniformColor)
        {
            if (activeColor is not { } color || color.IsTransparent) return;
            // 1. 直角边框：分解为至多 4 条互不重叠的轴对齐矩形条带，避免构造覆盖整盒的 EvenOdd 路径掩码
            if (outer.IsRect)
            {
                var r = outer.Rect;
                float topB = Math.Min(r.Bottom, r.Top + w.Top);
                float botT = Math.Max(topB, r.Bottom - w.Bottom);
                if (topB > r.Top) dc.FillRect(Rect.FromLTRB(r.Left, r.Top, r.Right, topB), color);
                if (r.Bottom > botT) dc.FillRect(Rect.FromLTRB(r.Left, botT, r.Right, r.Bottom), color);
                if (botT > topB)
                {
                    float leftR = Math.Min(r.Right, r.Left + w.Left);
                    float rightL = Math.Max(leftR, r.Right - w.Right);
                    if (leftR > r.Left) dc.FillRect(Rect.FromLTRB(r.Left, topB, leftR, botT), color);
                    if (r.Right > rightL) dc.FillRect(Rect.FromLTRB(rightL, topB, r.Right, botT), color);
                }
                return;
            }
            // 2. 单边边框且该边两端为直角（如带顶部圆角的标题栏底部 1px 分隔线）：直接画单条 FillRect
            if (TryPaintSingleStraightSide(dc, outer, w, color)) return;
            // 3. 均匀等宽圆角实线边框（圆角为正圆且半径为 0 或大于半线宽）：用 StrokeRoundRect 走 GPU 解析环快路径
            if (uniformWidth && TryPaintUniformRoundBorder(dc, outer, w.Top, color)) return;
            dc.FillPath(Ring(outer, inner), color);
            return;
        }

        // 各边颜色不同：每条边是从外角到内角的梯形。圆角处必须沿经过圆心的对角线分角——
        // 若内顶点取内边距盒的直角角点，圆角外侧的楔形不在任何梯形内，四个角会失去边框（漏出背景）。
        // 内外圆角弧同心（内半径 = 外半径 − 相邻边框宽度），所以角点就是外圆角的弧心；方角时退回内角。
        // 相邻梯形沿对角线各自抗锯齿，覆盖率相加仍小于 100%，接缝处会透出背景；圆角时把每条边的
        // 两个角点沿该边方向外扩一个设备像素（仍被边框环裁剪），让相邻梯形在接缝处重叠。
        var o = outer.Rect;
        var i = inner.Rect;
        var ring = outer.IsRect && inner.IsRect ? null : Ring(outer, inner);
        var ctl = CornerSplit(outer.TopLeft, o.Left, o.Top, i.Left, i.Top);
        var ctr = CornerSplit(outer.TopRight, o.Right, o.Top, i.Right, i.Top);
        var cbr = CornerSplit(outer.BottomRight, o.Right, o.Bottom, i.Right, i.Bottom);
        var cbl = CornerSplit(outer.BottomLeft, o.Left, o.Bottom, i.Left, i.Bottom);
        float d = ring is null ? 0 : 1f / scale;

        PaintSide(dc, ring, ct, w.Top, new Point(o.Left, o.Top), new Point(o.Right, o.Top), Shift(ctr, d, 0), Shift(ctl, -d, 0));
        PaintSide(dc, ring, cr, w.Right, new Point(o.Right, o.Top), new Point(o.Right, o.Bottom), Shift(cbr, 0, d), Shift(ctr, 0, -d));
        PaintSide(dc, ring, cb, w.Bottom, new Point(o.Right, o.Bottom), new Point(o.Left, o.Bottom), Shift(cbl, -d, 0), Shift(cbr, d, 0));
        PaintSide(dc, ring, cl, w.Left, new Point(o.Left, o.Bottom), new Point(o.Left, o.Top), Shift(ctl, 0, -d), Shift(cbl, 0, d));
    }

    /// <summary>圆角的对角线分割点：有半径时取外圆角的弧心，方角时取内角。</summary>
    static Point CornerSplit(Size radius, float outerX, float outerY, float innerX, float innerY)
    {
        if (radius.IsEmpty) return new Point(innerX, innerY);
        return new Point(outerX + (outerX < innerX ? radius.Width : -radius.Width),
                         outerY + (outerY < innerY ? radius.Height : -radius.Height));
    }

    static Point Shift(Point p, float dx, float dy) => new(p.X + dx, p.Y + dy);

    static Size Half(Size a, Size b) => a.IsEmpty ? a : new Size((a.Width + b.Width) / 2, (a.Height + b.Height) / 2);

    /// <summary>只有一条边有宽度、且该边两端角为直角时，边框就是一条轴对齐矩形。</summary>
    static bool TryPaintSingleStraightSide(DrawingContext dc, in RoundRect outer, in BorderWidths w, Color color)
    {
        var o = outer.Rect;
        int sides = (w.Top > 0 ? 1 : 0) + (w.Right > 0 ? 1 : 0) + (w.Bottom > 0 ? 1 : 0) + (w.Left > 0 ? 1 : 0);
        if (sides != 1) return false;
        if (w.Top > 0 && outer.TopLeft.IsEmpty && outer.TopRight.IsEmpty)
        {
            dc.FillRect(Rect.FromLTRB(o.Left, o.Top, o.Right, Math.Min(o.Bottom, o.Top + w.Top)), color);
            return true;
        }
        if (w.Bottom > 0 && outer.BottomLeft.IsEmpty && outer.BottomRight.IsEmpty)
        {
            dc.FillRect(Rect.FromLTRB(o.Left, Math.Max(o.Top, o.Bottom - w.Bottom), o.Right, o.Bottom), color);
            return true;
        }
        if (w.Left > 0 && outer.TopLeft.IsEmpty && outer.BottomLeft.IsEmpty)
        {
            dc.FillRect(Rect.FromLTRB(o.Left, o.Top, Math.Min(o.Right, o.Left + w.Left), o.Bottom), color);
            return true;
        }
        if (w.Right > 0 && outer.TopRight.IsEmpty && outer.BottomRight.IsEmpty)
        {
            dc.FillRect(Rect.FromLTRB(Math.Max(o.Left, o.Right - w.Right), o.Top, o.Right, o.Bottom), color);
            return true;
        }
        return false;
    }

    /// <summary>
    /// 均匀等宽圆角实线边框转 <see cref="DrawingContext.StrokeRoundRect"/>：外缘半径 R 与半线宽 hw 满足 R == 0 或 R &gt; hw
    /// 且水平/垂直半径相等时，中线圆角矩形描边的外缘与内缘与 <see cref="Ring"/> 几何完全一致，GPU 可直接走解析圆环而不分配路径掩码。
    /// </summary>
    static bool TryPaintUniformRoundBorder(DrawingContext dc, in RoundRect outer, float width, Color color)
    {
        var r = outer.Rect;
        if (!(width > 0) || width * 2 >= r.Width || width * 2 >= r.Height) return false;
        float hw = width * 0.5f;
        if (!IsStrokeableCorner(outer.TopLeft, hw) || !IsStrokeableCorner(outer.TopRight, hw)
            || !IsStrokeableCorner(outer.BottomRight, hw) || !IsStrokeableCorner(outer.BottomLeft, hw))
            return false;
        static Size Shrink(Size s, float d) => s.Width > 0 ? new Size(s.Width - d, s.Height - d) : default;
        var mid = new RoundRect(r.Inflate(-hw), Shrink(outer.TopLeft, hw), Shrink(outer.TopRight, hw),
            Shrink(outer.BottomRight, hw), Shrink(outer.BottomLeft, hw));
        dc.StrokeRoundRect(mid, color, CachedSolidStroke(width));
        return true;

        static bool IsStrokeableCorner(Size s, float halfWidth) =>
            s.Width == s.Height && (s.Width == 0 || s.Width > halfWidth);
    }

    // 常用圆角实线边框的不可变 Stroke 缓存（0.5px 步进，覆盖 0.5..8px）：
    // 消除每个圆角卡片/按钮/输入框录制时的 new Stroke 分配，并恢复 DrawingContext._resources 的引用去重。
    static readonly Stroke[] s_solidStrokes = BuildSolidStrokes();

    static Stroke[] BuildSolidStrokes()
    {
        var arr = new Stroke[16];
        for (int i = 0; i < arr.Length; i++)
            arr[i] = new Stroke((i + 1) * 0.5f, StrokeCap.Butt, StrokeJoin.Miter, 4);
        return arr;
    }

    static Stroke CachedSolidStroke(float width)
    {
        float halfSteps = width * 2f;
        int idx = (int)halfSteps - 1;
        if ((uint)idx < (uint)s_solidStrokes.Length && (idx + 1) * 0.5f == width)
            return s_solidStrokes[idx];
        return new Stroke(width, StrokeCap.Butt, StrokeJoin.Miter, 4);
    }

    static void PaintSide(DrawingContext dc, VectorPath? ring, Color color, float width, Point a, Point b, Point c, Point d)
    {
        if (width <= 0 || color.IsTransparent) return;
        // 复用构建器：ToPath 复制出精确长度的不可变路径（DisplayList 持有它），构建器自身的缓冲不必每次分配
        var trapezoid = Scratch(FillRule.NonZero).MoveTo(a).LineTo(b).LineTo(c).LineTo(d).Close().ToPath();
        if (ring is null)
        {
            dc.FillPath(trapezoid, color);
            return;
        }
        // 圆角：用梯形裁剪圆环
        dc.Save();
        dc.ClipPath(trapezoid);
        dc.FillPath(ring, color);
        dc.Restore();
    }

    sealed class RingKey : IEquatable<RingKey>
    {
        public RoundRect Outer;
        public RoundRect Inner;

        public bool Equals(RingKey? other) => other is not null && Outer.Equals(other.Outer) && Inner.Equals(other.Inner);

        public override bool Equals(object? obj) => obj is RingKey k && Equals(k);

        public override int GetHashCode() => HashCodeCompat.Combine(Outer.GetHashCode(), Inner.GetHashCode());
    }

    [ThreadStatic] static PathBuilder? t_scratch;
    [ThreadStatic] static Dictionary<RingKey, VectorPath>? t_rings;
    [ThreadStatic] static RingKey? t_ringProbe;

    /// <summary>边框环路径缓存的上限；满了整体清空（边框形状的种类通常远少于此）。</summary>
    const int MaxCachedRings = 512;

    static PathBuilder Scratch(FillRule rule)
    {
        var pb = t_scratch ??= new PathBuilder();
        pb.Clear();
        pb.FillRule = rule;
        return pb;
    }

    /// <summary>
    /// 外圆角矩形减去内圆角矩形（奇偶规则）。路径不可变，按形状缓存：边框在帧间几乎不变，
    /// 重录时复用同一条路径，既不分配，也让按路径引用缓存的后端（GPU 路径掩码）能够命中。
    /// </summary>
    static VectorPath Ring(in RoundRect outer, in RoundRect inner)
    {
        var cache = t_rings ??= new Dictionary<RingKey, VectorPath>();
        var probe = t_ringProbe ??= new RingKey();
        probe.Outer = outer;
        probe.Inner = inner;
        if (cache.TryGetValue(probe, out var cached)) return cached;
        var pb = Scratch(FillRule.EvenOdd);
        pb.AddRoundRect(outer);
        if (inner.Rect.Width > 0 && inner.Rect.Height > 0) pb.AddRoundRect(inner);
        var path = pb.ToPath();
        if (cache.Count >= MaxCachedRings) cache.Clear();
        cache[new RingKey { Outer = outer, Inner = inner }] = path;
        return path;
    }

    // ------------------------------------------------------------ 轮廓

    /// <summary>
    /// <c>outline</c>：画在边框盒之外 <c>outline-offset</c> 处，不占布局空间；圆角随边框盒的圆角外扩。
    /// </summary>
    public static void PaintOutline(DrawingContext dc, ComputedStyle s, Rect border, float scale) => PaintOutline(dc, s, border, scale, false, false);

    /// <summary>
    /// <c>outline</c>；<paramref name="squareLeft"/> / <paramref name="squareRight"/> 时该侧的两个角不带圆角（行内盒在该侧开口的片段，
    /// 见 RenderPipeline.InlineDecorations.cs）。
    /// </summary>
    public static void PaintOutline(DrawingContext dc, ComputedStyle s, Rect border, float scale, bool squareLeft, bool squareRight)
    {
        var style = s.OutlineStyle;
        if (!Visible(style)) return;
        float width = SnapWidth(s.OutlineWidth, scale);
        if (width <= 0) return;
        var color = s.ResolveColor(s.OutlineColor);
        if (color.IsTransparent) return;
        float offset = s.OutlineOffset.Resolve(0);
        if (float.IsNaN(offset) || float.IsInfinity(offset)) offset = 0;
        offset = (float)Math.Round(offset * scale) / scale;
        var shape = Square(OuterShape(s, border), squareLeft, squareRight);
        // 直角的不透明实线轮廓是对齐设备像素的整环（偏移与宽度都已对齐）：绝对坐标与局部坐标逐位相同；其余（圆角、虚线 / 点线、色带、半透明）在盒局部坐标中录制
        if ((border.X == 0 && border.Y == 0) || (shape.IsRect && style == CssLineStyle.Solid && color.IsOpaque))
        {
            PaintOutlineCore(dc, shape, color, style, width, offset, scale);
            return;
        }
        dc.Save();
        dc.Translate(border.X, border.Y);
        PaintOutlineCore(dc, Square(OuterShape(s, new Rect(0, 0, border.Width, border.Height)), squareLeft, squareRight), color, style, width, offset, scale);
        dc.Restore();
    }

    /// <summary>去掉左侧 / 右侧两个角的圆角。</summary>
    static RoundRect Square(in RoundRect r, bool left, bool right) =>
        !left && !right ? r : new RoundRect(r.Rect, left ? default : r.TopLeft, right ? default : r.TopRight, right ? default : r.BottomRight, left ? default : r.BottomLeft);

    static void PaintOutlineCore(DrawingContext dc, in RoundRect shape, Color color, CssLineStyle style, float width, float offset, float scale)
    {
        var inner = Grow(shape, offset);
        var outer = Grow(shape, offset + width);
        if (style is CssLineStyle.Dashed or CssLineStyle.Dotted)
        {
            var mid = Grow(shape, offset + width / 2);
            var stroke = style == CssLineStyle.Dashed
                ? new Stroke(width, StrokeCap.Butt, StrokeJoin.Miter, 4, new[] { width * 3, width * 3 })
                : new Stroke(width, StrokeCap.Round, StrokeJoin.Round, 4, new[] { 0f, width * 2 });
            dc.StrokeRoundRect(mid, color, stroke);
            return;
        }
        if (IsBandedStyle(style))
        {
            // 四边同样式的边框：同一套色带分解（inset 上左暗、下右亮，与边框一致）
            var side = new StyledSide(style, color, width);
            PaintStyledBorder(dc, outer, inner, new BorderWidths(width, width, width, width), new StyledSides(side, side, side, side), scale);
            return;
        }
        if (outer.IsRect)
        {
            var o = outer.Rect;
            float topB = Math.Min(o.Bottom, o.Top + width);
            float botT = Math.Max(topB, o.Bottom - width);
            if (topB > o.Top) dc.FillRect(Rect.FromLTRB(o.Left, o.Top, o.Right, topB), color);
            if (o.Bottom > botT) dc.FillRect(Rect.FromLTRB(o.Left, botT, o.Right, o.Bottom), color);
            if (botT > topB)
            {
                float leftR = Math.Min(o.Right, o.Left + width);
                float rightL = Math.Max(leftR, o.Right - width);
                if (leftR > o.Left) dc.FillRect(Rect.FromLTRB(o.Left, topB, leftR, botT), color);
                if (o.Right > rightL) dc.FillRect(Rect.FromLTRB(rightL, topB, o.Right, botT), color);
            }
            return;
        }
        if (TryPaintUniformRoundBorder(dc, outer, width, color)) return;
        dc.FillPath(Ring(outer, inner), color);
    }

    static RoundRect Grow(in RoundRect r, float d)
    {
        var rect = r.Rect.Inflate(d);
        if (rect.Width <= 0 || rect.Height <= 0) return new RoundRect(new Rect(rect.X, rect.Y, Math.Max(0, rect.Width), Math.Max(0, rect.Height)), 0);
        static Size G(Size s, float d) => s.IsEmpty ? s : new Size(Math.Max(0, s.Width + d), Math.Max(0, s.Height + d));
        return new RoundRect(rect, G(r.TopLeft, d), G(r.TopRight, d), G(r.BottomRight, d), G(r.BottomLeft, d));
    }

    // ------------------------------------------------------------ 渐变

    /// <summary>CSS 渐变 → 画刷。<paramref name="area"/> 是背景定位区域（内边距盒）。退化的渐变返回纯色画刷或 null。</summary>
    internal static Brush? CreateGradientBrush(ComputedStyle s, Gradient g, Rect area)
    {
        if (area.Width <= 0 || area.Height <= 0) return null;
        switch (g)
        {
            case LinearGradient lin:
            {
                double angle = lin.Corner switch
                {
                    GradientCorner.TopRight => Math.Atan2(area.Height, area.Width) * 180 / Math.PI,
                    GradientCorner.BottomRight => 180 - Math.Atan2(area.Height, area.Width) * 180 / Math.PI,
                    GradientCorner.BottomLeft => 180 + Math.Atan2(area.Height, area.Width) * 180 / Math.PI,
                    GradientCorner.TopLeft => 360 - Math.Atan2(area.Height, area.Width) * 180 / Math.PI,
                    _ => lin.AngleDegrees,
                };
                if (double.IsNaN(angle) || double.IsInfinity(angle)) angle = 180;
                double rad = angle * Math.PI / 180;
                float dx = (float)Math.Sin(rad), dy = (float)-Math.Cos(rad);
                float length = Math.Abs(area.Width * dx) + Math.Abs(area.Height * dy);
                if (!(length > 0)) return null;
                var c = area.Center;
                var start = new Vector2(c.X - dx * length / 2, c.Y - dy * length / 2);
                var dir = new Vector2(dx, dy);
                var stops = ResolveStops(s, g, length, out float lo, out float hi);
                if (stops is null) return null;
                if (stops.Length == 1) return new SolidColorBrush(stops[0].Color);
                var p0 = start + dir * lo;
                var p1 = start + dir * hi;
                return new LinearGradientBrush(new Point(p0.X, p0.Y), new Point(p1.X, p1.Y), stops, g.Repeating ? SpreadMode.Repeat : SpreadMode.Pad);
            }
            case RadialGradient radial:
            {
                float cx = area.X + radial.CenterX.Resolve(area.Width);
                float cy = area.Y + radial.CenterY.Resolve(area.Height);
                if (!IsFinite(cx) || !IsFinite(cy)) return null;
                RadialRadii(radial, area, cx, cy, out float rx, out float ry);
                if (!(rx > 0) || !(ry > 0) || !IsFinite(rx) || !IsFinite(ry))
                {
                    // 退化的椭圆：按规范画成最后一个色标的颜色
                    var last = LastColor(s, g);
                    return last is { } lc ? new SolidColorBrush(lc) : null;
                }
                int n = g.Stops.Count;
                if (n == 0) return null;
                Span<ResolvedStop> buf = n <= StackGradientStopLimit ? stackalloc ResolvedStop[n] : new ResolvedStop[n];
                int count = ResolveStopList(s, g, rx, buf);
                if (count == 0) return null;
                if (count == 1) return new SolidColorBrush(buf[0].Color);
                // 渐变空间：以圆心为原点的圆，y 方向按 ry/rx 拉伸得到椭圆。径向渐变的半径不能为负：
                // 非重复时按 [0, max(rx, 末色标)] 归一化（负位置截到 0）；重复时周期为 [首色标, 末色标]，
                // 首色标大于 0 时近似为从 0 开始的周期（相位差未补偿）
                float firstPos = Math.Max(0, buf[0].Pos), lastPos = buf[count - 1].Pos;
                float radius = g.Repeating ? lastPos - firstPos : Math.Max(rx, lastPos);
                if (!(radius > 1e-4f)) return new SolidColorBrush(buf[count - 1].Color);
                float origin = g.Repeating ? firstPos : 0;
                Span<GradientStop> stops = count <= StackGradientStopLimit ? stackalloc GradientStop[count] : new GradientStop[count];
                for (int i = 0; i < count; i++) stops[i] = new GradientStop(Math.Max(0, (buf[i].Pos - origin) / radius), buf[i].Color);
                var transform = Matrix3x2.CreateScale(1, ry / rx) * Matrix3x2.CreateTranslation(cx, cy);
                return new RadialGradientBrush(new Point(0, 0), radius, stops, g.Repeating ? SpreadMode.Repeat : SpreadMode.Pad, transform);
            }
            case ConicGradient conic:
            {
                // 锥形渐变（css-images-4 §3.4）：色标位置以整圈为单位（角度已换算为百分比），按与线性渐变相同的规则修正，
                // 非重复时按 [min(0, 首色标), max(1, 末色标)] 归一化（Pad），重复时周期为 [首色标, 末色标]（Repeat）。
                // CSS 的 0deg 指向上方、顺时针；画刷的起始角从 +x 起算（y 向下即顺时针），所以减去 90°
                float cx = area.X + conic.CenterX.Resolve(area.Width);
                float cy = area.Y + conic.CenterY.Resolve(area.Height);
                if (!IsFinite(cx) || !IsFinite(cy)) return null;
                var stops = ResolveStops(s, g, 1, out float lo, out float hi);
                if (stops is null) return null;
                if (stops.Length == 1) return new SolidColorBrush(stops[0].Color);
                double from = conic.FromDegrees;
                if (double.IsNaN(from) || double.IsInfinity(from)) from = 0;
                float start = (float)((from % 360 - 90) * Math.PI / 180);
                return new ConicGradientBrush(new Point(cx, cy), start, stops, g.Repeating ? SpreadMode.Repeat : SpreadMode.Pad, lo, hi);
            }
            default:
                return null;
        }
    }

    static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    static Color? LastColor(ComputedStyle s, Gradient g)
    {
        for (int i = g.Stops.Count - 1; i >= 0; i--)
            if (!g.Stops[i].IsHint) return s.ResolveColor(g.Stops[i].Color);
        return null;
    }

    static void RadialRadii(RadialGradient g, Rect area, float cx, float cy, out float rx, out float ry)
    {
        float left = Math.Abs(cx - area.Left), right = Math.Abs(area.Right - cx);
        float top = Math.Abs(cy - area.Top), bottom = Math.Abs(area.Bottom - cy);
        bool circle = g.Shape == RadialShape.Circle;
        switch (g.Size)
        {
            case RadialSizeKeyword.Explicit:
                rx = g.RadiusX.Resolve(area.Width);
                ry = circle ? rx : g.RadiusY.Resolve(area.Height);
                return;
            case RadialSizeKeyword.ClosestSide:
            {
                float sx = Math.Min(left, right), sy = Math.Min(top, bottom);
                if (circle) rx = ry = Math.Min(sx, sy);
                else { rx = sx; ry = sy; }
                return;
            }
            case RadialSizeKeyword.FarthestSide:
            {
                float sx = Math.Max(left, right), sy = Math.Max(top, bottom);
                if (circle) rx = ry = Math.Max(sx, sy);
                else { rx = sx; ry = sy; }
                return;
            }
            case RadialSizeKeyword.ClosestCorner:
            {
                float sx = Math.Min(left, right), sy = Math.Min(top, bottom);
                if (circle) rx = ry = (float)Math.Sqrt(sx * sx + sy * sy);
                else { rx = sx * 1.41421356f; ry = sy * 1.41421356f; }
                return;
            }
            default: // farthest-corner
            {
                float sx = Math.Max(left, right), sy = Math.Max(top, bottom);
                if (circle) rx = ry = (float)Math.Sqrt(sx * sx + sy * sy);
                else { rx = sx * 1.41421356f; ry = sy * 1.41421356f; }
                return;
            }
        }
    }

    /// <summary>渐变色标栈上缓冲上限：不超过此数时完全免堆分配。</summary>
    const int StackGradientStopLimit = 16;

    readonly struct ResolvedStop
    {
        public ResolvedStop(float pos, Color color)
        {
            Pos = pos;
            Color = color;
        }

        public readonly float Pos;
        public readonly Color Color;
    }

    /// <summary>
    /// 色标位置的 CSS 修正（css-images-4 §3.5.3）：首尾缺省为 0% / 100%，位置不小于之前的最大值，缺省的中间色标均匀分布；
    /// 插值提示近似为该位置上两侧颜色各半的色标。返回按 [lo, hi] 归一化的色标（lo/hi 为渐变线上的像素位置）。
    /// </summary>
    static GradientStop[]? ResolveStops(ComputedStyle s, Gradient g, float length, out float lo, out float hi)
    {
        lo = hi = 0;
        int n = g.Stops.Count;
        if (n == 0) return null;
        Span<ResolvedStop> buf = n <= StackGradientStopLimit ? stackalloc ResolvedStop[n] : new ResolvedStop[n];
        int count = ResolveStopList(s, g, length, buf);
        if (count == 0) return null;
        if (count == 1) return new[] { new GradientStop(0, buf[0].Color) };

        float firstPos = buf[0].Pos, lastPos = buf[count - 1].Pos;
        if (g.Repeating)
        {
            lo = firstPos;
            hi = lastPos;
        }
        else
        {
            lo = Math.Min(0, firstPos);
            hi = Math.Max(length, lastPos);
        }
        if (!(hi - lo > 1e-4f)) return new[] { new GradientStop(0, buf[count - 1].Color) };
        var stops = new GradientStop[count];
        float span = hi - lo;
        for (int i = 0; i < count; i++) stops[i] = new GradientStop((buf[i].Pos - lo) / span, buf[i].Color);
        return stops;
    }

    /// <summary>色标修正后的（像素位置, 颜色）写入 <paramref name="dest"/>，返回写入条数（没有颜色色标时为 0）。</summary>
    static int ResolveStopList(ComputedStyle s, Gradient g, float length, Span<ResolvedStop> dest)
    {
        var src = g.Stops;
        int n = src.Count;
        if (n == 0) return 0;
        Span<float> pos = n <= StackGradientStopLimit ? stackalloc float[n] : new float[n];
        Span<bool> known = n <= StackGradientStopLimit ? stackalloc bool[n] : new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (src[i].Position is { } p)
            {
                float v = p.Resolve(length);
                if (IsFinite(v)) { pos[i] = v; known[i] = true; continue; }
            }
            pos[i] = 0;
            known[i] = false;
        }
        // 首尾颜色色标
        int first = -1, last = -1;
        for (int i = 0; i < n; i++)
        {
            if (src[i].IsHint) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0) return 0;
        if (!known[first]) { pos[first] = 0; known[first] = true; }
        if (!known[last]) { pos[last] = length; known[last] = true; }
        // 单调不减
        float max = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            if (!known[i]) continue;
            if (pos[i] < max) pos[i] = max;
            max = pos[i];
        }
        // 缺省位置均匀分布
        for (int i = first; i <= last;)
        {
            if (known[i]) { i++; continue; }
            int a = i - 1, b = i;
            while (b <= last && !known[b]) b++;
            int count = b - a;
            for (int k = a + 1; k < b; k++) { pos[k] = pos[a] + (pos[b] - pos[a]) * (k - a) / count; known[k] = true; }
            i = b;
        }

        int written = 0;
        for (int i = first; i <= last; i++)
        {
            if (!src[i].IsHint)
            {
                dest[written++] = new ResolvedStop(pos[i], s.ResolveColor(src[i].Color));
                continue;
            }
            // 插值提示：找前后颜色色标，放一个各半颜色的色标
            int prev = i - 1, next = i + 1;
            while (prev >= first && src[prev].IsHint) prev--;
            while (next <= last && src[next].IsHint) next++;
            if (prev < first || next > last) continue;
            var c0 = s.ResolveColor(src[prev].Color);
            var c1 = s.ResolveColor(src[next].Color);
            float h = Math.Max(pos[prev], Math.Min(pos[next], pos[i]));
            dest[written++] = new ResolvedStop(h, Color.Lerp(c0, c1, 0.5f));
        }
        return written;
    }
}
