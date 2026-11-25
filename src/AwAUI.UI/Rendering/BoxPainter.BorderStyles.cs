using System;
using System.Numerics;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI;

// 边框样式（CSS Backgrounds 3 §3.2；配色与几何参照 Chromium 的 BoxBorderPainter）。每条边分解为至多两条「色带」，
// 色带是从外缘起、按设备像素取整的一段内缩范围 [起点, 终点]（W 为该边的设备像素宽度）：
//   double         外带 [0, ⌊(W+1)/3⌋]、内带 [⌊(2W+1)/3⌋, W]，中间留空（露出背景）；W < 3 时退化为 solid。
//   groove / ridge 外半 [0, ⌊W/2⌋] 与内半 [⌊W/2⌋, W]；groove 外半按 inset、内半按 outset 着色，ridge 相反。
//   inset / outset 整条边一色；inset 上左变暗、下右变亮，outset 相反（ShadeBorderColor）。
// 同一种色带在四边用同一个内缩函数（作用于各边自己的宽度）得到内外两个圆角矩形，色带区域即二者之间的圆环。
// 四边同色时整环一次填充；否则按与 solid 多色边框相同的对角线（圆角时经过弧心）分角，同色的边合并成一条路径——
// 直角时直接填充色带与各边梯形的交（四边形），圆角时用梯形裁剪色带圆环。分边不同样式时，一条边的色带与相邻边的
// 色带在对角线上相接，各自停在自己的内缩线上（与 Chromium 相同）。
// 分边的 dashed / dotted（四边样式、颜色、宽度不全相同）在直角盒上沿各边中线描边并裁剪到该边梯形；圆角盒上沿整圈的
// 圆角中线（外缘按各边半宽内缩）描边、按周长调整虚线周期，再裁剪到该边经过弧心的梯形与边框环（与 Chromium 的
// DrawDashedDottedBoxSideFromPath 相同的思路：每条边用自己的宽度描整圈路径、只保留自己的扇区）。
// 只用 DisplayList 的路径填充、路径裁剪与虚线描边，不依赖后端特性。
internal static partial class BoxPainter
{
    /// <summary>一条边：样式、已解析的颜色与对齐后的宽度（逻辑像素）。</summary>
    readonly struct StyledSide
    {
        public StyledSide(CssLineStyle style, Color color, float width)
        {
            Style = style;
            Color = color;
            Width = width;
        }

        public CssLineStyle Style { get; }
        public Color Color { get; }
        public float Width { get; }
    }

    /// <summary>四条边，下标 0..3 依次为上、右、下、左。</summary>
    readonly struct StyledSides
    {
        readonly StyledSide _top, _right, _bottom, _left;

        public StyledSides(StyledSide top, StyledSide right, StyledSide bottom, StyledSide left)
        {
            _top = top;
            _right = right;
            _bottom = bottom;
            _left = left;
        }

        public StyledSide this[int side] => side switch { 0 => _top, 1 => _right, 2 => _bottom, _ => _left };
    }

    enum BandKind : byte { None, Full, DoubleOuter, DoubleInner, HalfOuter, HalfInner }

    /// <summary>一条边的分解结果：至多两条色带，或一条沿中线的虚线 / 点线描边。</summary>
    readonly struct SideBands
    {
        public SideBands(BandKind k0, Color c0, BandKind k1 = BandKind.None, Color c1 = default, CssLineStyle stroke = CssLineStyle.None)
        {
            K0 = k0;
            C0 = c0;
            K1 = k1;
            C1 = c1;
            Stroke = stroke;
        }

        public BandKind K0 { get; }
        public Color C0 { get; }
        public BandKind K1 { get; }
        public Color C1 { get; }
        /// <summary><see cref="CssLineStyle.Dashed"/> / <see cref="CssLineStyle.Dotted"/>：描边；否则为 None。</summary>
        public CssLineStyle Stroke { get; }

        public bool TryGet(BandKind kind, out Color color)
        {
            if (K0 == kind) { color = C0; return true; }
            if (K1 == kind) { color = C1; return true; }
            color = default;
            return false;
        }
    }

    readonly struct FourBands
    {
        readonly SideBands _top, _right, _bottom, _left;

        public FourBands(SideBands top, SideBands right, SideBands bottom, SideBands left)
        {
            _top = top;
            _right = right;
            _bottom = bottom;
            _left = left;
        }

        public SideBands this[int side] => side switch { 0 => _top, 1 => _right, 2 => _bottom, _ => _left };
    }

    /// <summary>需要分解为色带的样式（第 1 期曾按 solid 绘制）。</summary>
    internal static bool IsBandedStyle(CssLineStyle s) =>
        s is CssLineStyle.Double or CssLineStyle.Groove or CssLineStyle.Ridge or CssLineStyle.Inset or CssLineStyle.Outset;

    /// <summary>
    /// 是否走色带分解：任一可见边是 double / groove / ridge / inset / outset；或有分边的 dashed / dotted（直角与圆角盒都是；
    /// 调用方已先处理四边完全相同的 dashed / dotted）。纯 solid 仍走原来的整环 / 梯形路径，输出不变。
    /// </summary>
    static bool NeedsStyledPainter(in StyledSides sides)
    {
        bool stroked = false;
        for (int i = 0; i < 4; i++)
        {
            var side = sides[i];
            if (!(side.Width > 0)) continue;
            if (IsBandedStyle(side.Style)) return true;
            if (side.Style is CssLineStyle.Dashed or CssLineStyle.Dotted) stroked = true;
        }
        return stroked;
    }

    static float SideWidth(in BorderWidths w, int side) => side switch { 0 => w.Top, 1 => w.Right, 2 => w.Bottom, _ => w.Left };

    /// <summary>设备像素宽度（宽度已对齐到设备像素，这里只消去浮点误差）。</summary>
    static int DeviceWidth(float width, float scale) => width > 0 ? (int)Math.Round(width * scale) : 0;

    /// <summary>色带起点：距外缘的内缩量（逻辑像素）。</summary>
    static float BandStart(BandKind kind, float width, float scale)
    {
        int w = DeviceWidth(width, scale);
        return kind switch
        {
            BandKind.DoubleInner => (2 * w + 1) / 3 / scale,
            BandKind.HalfInner => w / 2 / scale,
            _ => 0,
        };
    }

    /// <summary>色带终点：距外缘的内缩量（逻辑像素）；到内缘的色带返回原宽度（不经设备像素往返）。</summary>
    static float BandEnd(BandKind kind, float width, float scale)
    {
        int w = DeviceWidth(width, scale);
        return kind switch
        {
            BandKind.DoubleOuter => (w + 1) / 3 / scale,
            BandKind.HalfOuter => w / 2 / scale,
            _ => Math.Max(0, width),
        };
    }

    /// <summary>把一条边分解为色带。<paramref name="topLeft"/>：上边或左边（inset / outset 的明暗分组）。</summary>
    static SideBands Decompose(in StyledSide side, bool topLeft, float scale)
    {
        if (!(side.Width > 0)) return default;
        var c = side.Color;
        switch (side.Style)
        {
            case CssLineStyle.Double:
                // 浏览器行为：不足 3 个设备像素放不下「线-空-线」，画成实线
                if (DeviceWidth(side.Width, scale) < 3) return new SideBands(BandKind.Full, c);
                return new SideBands(BandKind.DoubleOuter, c, BandKind.DoubleInner, c);
            case CssLineStyle.Groove:
                // 外半按 inset 着色（上左暗），内半按 outset 着色（上左亮）
                return Halves(ShadeBorderColor(c, darken: topLeft), ShadeBorderColor(c, darken: !topLeft));
            case CssLineStyle.Ridge:
                return Halves(ShadeBorderColor(c, darken: !topLeft), ShadeBorderColor(c, darken: topLeft));
            case CssLineStyle.Inset:
                return new SideBands(BandKind.Full, ShadeBorderColor(c, darken: topLeft));
            case CssLineStyle.Outset:
                return new SideBands(BandKind.Full, ShadeBorderColor(c, darken: !topLeft));
            case CssLineStyle.Dashed:
            case CssLineStyle.Dotted:
                return new SideBands(BandKind.None, c, stroke: side.Style);
            default:
                return new SideBands(BandKind.Full, c);
        }
    }

    /// <summary>
    /// groove / ridge 的两半。外半不透明时先按整个宽度画外半颜色、再把内半盖上去（同 Chromium）：两半的分界在圆弧上
    /// 各自抗锯齿，若严格分成两条色带，分界像素的覆盖率相加不足 100%，会透出一圈背景。半透明时叠加会改变内半的颜色
    /// （两半的透明度相同，见 ShadeBorderColor），所以仍严格分带。
    /// </summary>
    static SideBands Halves(Color outer, Color inner) =>
        outer.IsOpaque && inner.IsOpaque ? new SideBands(BandKind.Full, outer, BandKind.HalfInner, inner) : new SideBands(BandKind.HalfOuter, outer, BandKind.HalfInner, inner);

    /// <summary>
    /// 按色带分解绘制边框环（<paramref name="outer"/> 与 <paramref name="inner"/> 之间，各边宽度为 <paramref name="w"/>）。
    /// 边框与 outline 共用；outline 的 inner 由外扩得到，色带到内缘时直接用它，保证与 solid 的几何一致。
    /// </summary>
    static void PaintStyledBorder(DrawingContext dc, in RoundRect outer, in RoundRect inner, in BorderWidths w, in StyledSides sides, float scale)
    {
        bool rect = outer.IsRect && inner.IsRect;
        var bands = new FourBands(Decompose(sides[0], true, scale), Decompose(sides[1], false, scale),
            Decompose(sides[2], false, scale), Decompose(sides[3], true, scale));

        for (var kind = BandKind.Full; kind <= BandKind.HalfInner; kind++)
        {
            bool any = false, nonEmpty = false, uniform = true;
            Color color = default;
            for (int i = 0; i < 4; i++)
            {
                float wi = SideWidth(w, i);
                if (!(wi > 0)) continue;
                if (!bands[i].TryGet(kind, out var c))
                {
                    uniform = false;
                    continue;
                }
                if (!any) color = c;
                else if (c != color) uniform = false;
                any = true;
                if (BandEnd(kind, wi, scale) > BandStart(kind, wi, scale)) nonEmpty = true;
            }
            if (!any || !nonEmpty) continue;

            var bandOuter = BandShape(outer, inner, w, kind, start: true, scale);
            var bandInner = BandShape(outer, inner, w, kind, start: false, scale);
            if (uniform)
            {
                if (!color.IsTransparent) dc.FillPath(Ring(bandOuter, bandInner), color);
                continue;
            }
            // 同色的边合并为一条路径（各边的四边形 / 梯形作为子路径，按非零规则取并集）：相邻同色边在对角线上
            // 不再各自抗锯齿而透出接缝，半透明色也不会在重叠处叠加两次。不同颜色之间按 solid 多色边框的方式相接。
            var ring = rect ? null : Ring(bandOuter, bandInner);
            int done = 0;
            for (int i = 0; i < 4; i++)
            {
                if ((done & (1 << i)) != 0 || !HasBand(bands, w, kind, i, scale, out var c)) continue;
                var pb = Scratch(FillRule.NonZero);
                for (int j = i; j < 4; j++)
                {
                    if ((done & (1 << j)) != 0 || !HasBand(bands, w, kind, j, scale, out var cj) || cj != c) continue;
                    done |= 1 << j;
                    float wj = SideWidth(w, j);
                    if (ring is null) AddBandQuad(pb, outer.Rect, inner.Rect, j, wj, BandStart(kind, wj, scale), BandEnd(kind, wj, scale));
                    else AddSideTrapezoid(pb, outer, inner, j, scale);
                }
                if (c.IsTransparent) continue;
                var path = pb.ToPath();
                if (ring is null)
                {
                    dc.FillPath(path, c);
                    continue;
                }
                dc.Save();
                dc.ClipPath(path);
                dc.FillPath(ring, c);
                dc.Restore();
            }
        }

        for (int i = 0; i < 4; i++)
        {
            var b = bands[i];
            float wi = SideWidth(w, i);
            if (b.Stroke == CssLineStyle.None || !(wi > 0) || b.C0.IsTransparent) continue;
            if (rect) StrokeSide(dc, outer.Rect, inner.Rect, w, i, b.Stroke, b.C0);
            else StrokeRoundedSide(dc, outer, inner, w, i, b.Stroke, b.C0, scale);
        }
    }

    /// <summary>
    /// 圆角盒上一条边的 dashed / dotted：沿中线（外缘按各边半宽内缩的圆角矩形）中属于这条边的一段描边——从起始角的对角线
    /// （外角经弧心的连线）与中线弧的交点起，经该边的直线段，到终止角的交点止。对角线上的点处弧的法向与对角线重合（圆角、
    /// 相邻边等宽时精确），所以平头的端面恰好落在对角线上，不需要裁剪（没有逐边的裁剪蒙版，光栅化不为它分配）。
    /// dashed：段长 3×宽度，两端各是半段（与相邻边的半段在角上拼成一整段），间隔补足为整数个周期，放不下一个周期时画成实线；
    /// dotted：直径 = 宽度，间距约 2×宽度并调整为整数个，两端各留半个间距（与相邻边的间距相接）。
    /// 与 Chromium 的出入：Chromium 用整圈路径描边再裁剪到该边的扇区，周期按各边的长度取整的细节不同；椭圆角或相邻边不等宽时
    /// 端面与对角线有细小的夹角；直角（半径为 0）的角上按相邻边半宽延长，两边在角方块上可能重叠。
    /// </summary>
    static void StrokeRoundedSide(DrawingContext dc, in RoundRect outer, in RoundRect inner, in BorderWidths w, int side, CssLineStyle style, Color color, float scale)
    {
        float width = SideWidth(w, side);
        var mid = InnerShape(outer, new BorderWidths(w.Top / 2, w.Right / 2, w.Bottom / 2, w.Left / 2));
        var pb = Scratch(FillRule.NonZero);
        float length = AddSideCenterline(pb, outer, mid, w, side);
        if (!(length > 0) || float.IsInfinity(length)) return;
        Stroke stroke;
        if (style == CssLineStyle.Dotted)
        {
            int n = Math.Max(1, (int)Math.Round(length / (2 * width)));
            float period = length / n;
            stroke = new Stroke(width, StrokeCap.Round, StrokeJoin.Round, 4, new[] { 0f, period }, period / 2);
        }
        else
        {
            float dash = 3 * width;
            int n = (int)Math.Round(length / (2 * dash));
            float gap = n >= 1 ? length / n - dash : 0;
            stroke = n >= 1 && gap > 0
                ? new Stroke(width, StrokeCap.Butt, StrokeJoin.Miter, 4, new[] { dash, gap }, dash / 2)
                : new Stroke(width, StrokeCap.Butt, StrokeJoin.Miter, 4);
        }
        dc.StrokePath(pb.ToPath(), color, stroke);
    }

    /// <summary>角的半径（0 左上、1 右上、2 右下、3 左下）。</summary>
    static Size CornerRadius(in RoundRect r, int corner) => corner switch { 0 => r.TopLeft, 1 => r.TopRight, 2 => r.BottomRight, _ => r.BottomLeft };

    /// <summary>
    /// 角 <paramref name="corner"/> 的中线弧上、顺时针参数 α ∈ [0, π/2] 处的点（α = 0 为该角顺时针方向的起点：左上角的左端、右上角的上端……），
    /// <paramref name="d"/> 为对 α 的导数。弧心 c、半径 a × b。
    /// </summary>
    static Point ArcPoint(int corner, Point c, float a, float b, double alpha, out Vector2 d)
    {
        float cos = (float)Math.Cos(alpha), sin = (float)Math.Sin(alpha);
        switch (corner)
        {
            case 0: d = new Vector2(a * sin, -b * cos); return new Point(c.X - a * cos, c.Y - b * sin);
            case 1: d = new Vector2(a * cos, b * sin); return new Point(c.X + a * sin, c.Y - b * cos);
            case 2: d = new Vector2(-a * sin, b * cos); return new Point(c.X + a * cos, c.Y + b * sin);
            default: d = new Vector2(-a * cos, -b * sin); return new Point(c.X - a * sin, c.Y + b * cos);
        }
    }

    /// <summary>
    /// 角的中线弧与对角线（外角 → 弧心）的交点处的参数 α*：(a·|cos|, b·|sin|) 与外圆角半径 (Rw, Rh) 同向。
    /// 左上 / 右下的 α 从水平端起算，右上 / 左下从竖直端起算。
    /// </summary>
    static double SplitAngle(int corner, float a, float b, Size outerRadius) =>
        corner is 0 or 2 ? Math.Atan2(a * outerRadius.Height, b * outerRadius.Width) : Math.Atan2(b * outerRadius.Width, a * outerRadius.Height);

    /// <summary>
    /// 把第 <paramref name="side"/> 条边的中线段（起始角的后半段弧 → 直线 → 终止角的前半段弧）加入路径，返回其长度。
    /// 弧按参数角分成至多两段三次贝塞尔（对仿射后的圆弧精确到 ~1e-4），长度按 Simpson 求积。半径为 0 的角按相邻边的半宽延长。
    /// </summary>
    static float AddSideCenterline(PathBuilder pb, in RoundRect outerShape, in RoundRect midShape, in BorderWidths widths, int side)
    {
        // 局部函数不能捕获 in 参数：复制一份
        var outer = outerShape;
        var mid = midShape;
        var w = widths;
        int c0 = side, c1 = (side + 1) % 4;
        var r = mid.Rect;
        double length = 0;
        bool started = false;
        var current = default(Point);
        // 起始角：α ∈ [α*, π/2]
        AddCorner(c0, true);
        // 终止角：α ∈ [0, α*]（直线段由它的第一个点连上）
        AddCorner(c1, false);
        return (float)length;

        void AddCorner(int corner, bool tail)
        {
            var radius = CornerRadius(mid, corner);
            float a = radius.Width, b = radius.Height;
            var cornerPoint = corner switch
            {
                0 => new Point(r.Left, r.Top),
                1 => new Point(r.Right, r.Top),
                2 => new Point(r.Right, r.Bottom),
                _ => new Point(r.Left, r.Bottom),
            };
            if (!(a > 0) || !(b > 0))
            {
                // 直角：按相邻边的半宽延长到角方块的外缘
                float ext = SideWidth(w, tail ? (side + 3) % 4 : (side + 1) % 4) / 2;
                var dir = side switch { 0 => new Vector2(1, 0), 1 => new Vector2(0, 1), 2 => new Vector2(-1, 0), _ => new Vector2(0, -1) };
                var p = tail ? new Point(cornerPoint.X - dir.X * ext, cornerPoint.Y - dir.Y * ext) : new Point(cornerPoint.X + dir.X * ext, cornerPoint.Y + dir.Y * ext);
                Line(tail ? p : cornerPoint, tail ? cornerPoint : p);
                return;
            }
            var center = corner switch
            {
                0 => new Point(r.Left + a, r.Top + b),
                1 => new Point(r.Right - a, r.Top + b),
                2 => new Point(r.Right - a, r.Bottom - b),
                _ => new Point(r.Left + a, r.Bottom - b),
            };
            double split = SplitAngle(corner, a, b, CornerRadius(outer, corner));
            double from = tail ? split : 0, to = tail ? Math.PI / 2 : split;
            if (!(to - from > 1e-6))
            {
                var only = ArcPoint(corner, center, a, b, tail ? to : from, out _);
                Line(only, only);
                return;
            }
            int segments = to - from > Math.PI / 4 ? 2 : 1;
            double step = (to - from) / segments;
            for (int i = 0; i < segments; i++)
            {
                double s0 = from + i * step, s1 = s0 + step;
                var p0 = ArcPoint(corner, center, a, b, s0, out var d0);
                var p1 = ArcPoint(corner, center, a, b, s1, out var d1);
                float k = (float)(4.0 / 3 * Math.Tan(step / 4));
                if (!started)
                {
                    pb.MoveTo(p0);
                    started = true;
                }
                else if (p0.X != current.X || p0.Y != current.Y)
                {
                    length += Distance(current, p0);
                    pb.LineTo(p0);
                }
                pb.CubicTo(new Point(p0.X + d0.X * k, p0.Y + d0.Y * k), new Point(p1.X - d1.X * k, p1.Y - d1.Y * k), p1);
                current = p1;
                length += ArcLength(corner, center, a, b, s0, s1);
            }
        }

        void Line(Point p0, Point p1)
        {
            if (!started)
            {
                pb.MoveTo(p0);
                started = true;
            }
            else if (p0.X != current.X || p0.Y != current.Y)
            {
                length += Distance(current, p0);
                pb.LineTo(p0);
            }
            if (p1.X != p0.X || p1.Y != p0.Y)
            {
                length += Distance(p0, p1);
                pb.LineTo(p1);
            }
            current = p1;
        }
    }

    static double Distance(Point a, Point b) => Math.Sqrt((double)(b.X - a.X) * (b.X - a.X) + (double)(b.Y - a.Y) * (b.Y - a.Y));

    /// <summary>椭圆弧 [α0, α1] 的长度：|dP/dα| 的 Simpson 求积（8 段）。</summary>
    static double ArcLength(int corner, Point c, float a, float b, double a0, double a1)
    {
        const int N = 8;
        double h = (a1 - a0) / N, sum = 0;
        for (int i = 0; i <= N; i++)
        {
            ArcPoint(corner, c, a, b, a0 + i * h, out var d);
            double f = Math.Sqrt((double)d.X * d.X + (double)d.Y * d.Y);
            sum += f * (i == 0 || i == N ? 1 : i % 2 == 1 ? 4 : 2);
        }
        return sum * h / 3;
    }

    /// <summary>色带的外（<paramref name="start"/>）或内边界：外缘按各边的内缩量收缩；内缩为 0 / 全宽时直接用外缘 / 内缘。</summary>
    static RoundRect BandShape(in RoundRect outer, in RoundRect inner, in BorderWidths w, BandKind kind, bool start, float scale)
    {
        float Inset(float width) => start ? BandStart(kind, width, scale) : BandEnd(kind, width, scale);
        float t = Inset(w.Top), r = Inset(w.Right), b = Inset(w.Bottom), l = Inset(w.Left);
        if (t == 0 && r == 0 && b == 0 && l == 0) return outer;
        if (t == Math.Max(0, w.Top) && r == Math.Max(0, w.Right) && b == Math.Max(0, w.Bottom) && l == Math.Max(0, w.Left)) return inner;
        return InnerShape(outer, new BorderWidths(t, r, b, l));
    }

    /// <summary>
    /// 第 <paramref name="side"/> 条边的外缘端点 A→B 与对应的内缘端点（顺序与 <see cref="PaintSide"/> 的梯形一致：
    /// 上边左→右、右边上→下、下边右→左、左边下→上）。
    /// </summary>
    static void SideCorners(Rect o, Rect i, int side, out Point oa, out Point ob, out Point ia, out Point ib)
    {
        switch (side)
        {
            case 0:
                oa = new Point(o.Left, o.Top); ob = new Point(o.Right, o.Top);
                ia = new Point(i.Left, i.Top); ib = new Point(i.Right, i.Top);
                break;
            case 1:
                oa = new Point(o.Right, o.Top); ob = new Point(o.Right, o.Bottom);
                ia = new Point(i.Right, i.Top); ib = new Point(i.Right, i.Bottom);
                break;
            case 2:
                oa = new Point(o.Right, o.Bottom); ob = new Point(o.Left, o.Bottom);
                ia = new Point(i.Right, i.Bottom); ib = new Point(i.Left, i.Bottom);
                break;
            default:
                oa = new Point(o.Left, o.Bottom); ob = new Point(o.Left, o.Top);
                ia = new Point(i.Left, i.Bottom); ib = new Point(i.Left, i.Top);
                break;
        }
    }

    /// <summary>
    /// 角部对角线（外角 → 内角）上、距外缘 <paramref name="depth"/> 处的点：法向坐标精确取「外缘 ± depth」
    /// （色带边界落在设备像素上，不因插值产生半像素抗锯齿），切向坐标按比例插值。
    /// </summary>
    static Point OnDiagonal(Point o, Point i, int side, float depth, float width)
    {
        if (depth <= 0) return o;
        float t = depth / width;
        return side is 0 or 2
            ? new Point(o.X + (i.X - o.X) * t, side == 0 ? o.Y + depth : o.Y - depth)
            : new Point(side == 3 ? o.X + depth : o.X - depth, o.Y + (i.Y - o.Y) * t);
    }

    /// <summary>第 <paramref name="side"/> 条边有宽度且有非空的 <paramref name="kind"/> 色带。</summary>
    static bool HasBand(in FourBands bands, in BorderWidths w, BandKind kind, int side, float scale, out Color color)
    {
        float width = SideWidth(w, side);
        if (!(width > 0) || !bands[side].TryGet(kind, out color)) { color = default; return false; }
        return BandEnd(kind, width, scale) > BandStart(kind, width, scale);
    }

    /// <summary>直角盒：色带 [s0, s1] 与该边梯形的交是一个四边形，作为子路径加入（直接填充，不需要裁剪）。</summary>
    static void AddBandQuad(PathBuilder pb, Rect o, Rect i, int side, float width, float s0, float s1)
    {
        SideCorners(o, i, side, out var oa, out var ob, out var ia, out var ib);
        var a0 = OnDiagonal(oa, ia, side, s0, width);
        var b0 = OnDiagonal(ob, ib, side, s0, width);
        var b1 = s1 >= width ? ib : OnDiagonal(ob, ib, side, s1, width);
        var a1 = s1 >= width ? ia : OnDiagonal(oa, ia, side, s1, width);
        // 四条边的四边形同为顺时针，同色相邻边的公共对角线在非零规则下精确相消
        pb.MoveTo(a0).LineTo(b0).LineTo(b1).LineTo(a1).Close();
    }

    /// <summary>
    /// 圆角盒：该边的裁剪梯形（经过弧心的对角线；接缝处沿边方向外扩一个设备像素，与 solid 多色边框的 <see cref="PaintSide"/> 相同），
    /// 作为子路径加入。
    /// </summary>
    static void AddSideTrapezoid(PathBuilder pb, in RoundRect outer, in RoundRect inner, int side, float scale)
    {
        var o = outer.Rect;
        var i = inner.Rect;
        float d = 1f / scale;
        var ctl = CornerSplit(outer.TopLeft, o.Left, o.Top, i.Left, i.Top);
        var ctr = CornerSplit(outer.TopRight, o.Right, o.Top, i.Right, i.Top);
        var cbr = CornerSplit(outer.BottomRight, o.Right, o.Bottom, i.Right, i.Bottom);
        var cbl = CornerSplit(outer.BottomLeft, o.Left, o.Bottom, i.Left, i.Bottom);
        switch (side)
        {
            case 0:
                pb.MoveTo(new Point(o.Left, o.Top)).LineTo(new Point(o.Right, o.Top)).LineTo(Shift(ctr, d, 0)).LineTo(Shift(ctl, -d, 0)).Close();
                break;
            case 1:
                pb.MoveTo(new Point(o.Right, o.Top)).LineTo(new Point(o.Right, o.Bottom)).LineTo(Shift(cbr, 0, d)).LineTo(Shift(ctr, 0, -d)).Close();
                break;
            case 2:
                pb.MoveTo(new Point(o.Right, o.Bottom)).LineTo(new Point(o.Left, o.Bottom)).LineTo(Shift(cbl, -d, 0)).LineTo(Shift(cbr, d, 0)).Close();
                break;
            default:
                pb.MoveTo(new Point(o.Left, o.Bottom)).LineTo(new Point(o.Left, o.Top)).LineTo(Shift(ctl, 0, -d)).LineTo(Shift(cbl, 0, d)).Close();
                break;
        }
    }

    /// <summary>
    /// 直角盒上一条边的 dashed / dotted：沿该边中线描边，裁剪到该边梯形（角上的方块由相邻两边沿对角线各画一半）。
    /// dashed：段长 3×宽度，间隔按边长调整为两端都是整段（边太短放不下两段时画成实线）；
    /// dotted：直径 = 宽度，圆点从一个角方块的中心排到另一个，间距调整为约 2×宽度。
    /// </summary>
    static void StrokeSide(DrawingContext dc, Rect o, Rect i, in BorderWidths w, int side, CssLineStyle style, Color color)
    {
        float width = SideWidth(w, side);
        // 两端相邻边的宽度（A 端、B 端）
        float wa = SideWidth(w, (side + 3) % 4), wb = SideWidth(w, (side + 1) % 4);
        SideCorners(o, i, side, out var oa, out var ob, out var ia, out var ib);
        // 沿边方向的单位向量与指向盒内的法向
        bool horizontal = side is 0 or 2;
        float length = horizontal ? Math.Abs(ob.X - oa.X) : Math.Abs(ob.Y - oa.Y);
        if (!(length > 0)) return;
        float dx = horizontal ? Math.Sign(ob.X - oa.X) : 0, dy = horizontal ? 0 : Math.Sign(ob.Y - oa.Y);
        float nx = side == 1 ? -1 : side == 3 ? 1 : 0, ny = side == 0 ? 1 : side == 2 ? -1 : 0;
        var mid = new Point(oa.X + nx * width / 2, oa.Y + ny * width / 2);

        Point p0, p1;
        Stroke stroke;
        if (style == CssLineStyle.Dotted)
        {
            // 圆点中心落在两端角方块的中心（相邻边宽为 0 时按本边宽度）
            float startOff = (wa > 0 ? wa : width) / 2, endOff = (wb > 0 ? wb : width) / 2;
            float span = Math.Max(0, length - startOff - endOff);
            int n = Math.Max(1, (int)Math.Round(span / (2 * width)));
            float period = span > 0 ? span / n : 2 * width;
            // 模式 {0, period} 从「关」开始（零长度的「开」段在起点被跳过），所以线段前后各延长半个周期、
            // 虚线偏移半个周期：圆点恰好落在 start、start + period、…、end，延长的部分被梯形裁掉
            float half = period / 2;
            var start = new Point(mid.X + dx * startOff, mid.Y + dy * startOff);
            p0 = new Point(start.X - dx * half, start.Y - dy * half);
            p1 = new Point(start.X + dx * (span + half), start.Y + dy * (span + half));
            stroke = new Stroke(width, StrokeCap.Round, StrokeJoin.Round, 4, new[] { 0f, period }, half);
        }
        else
        {
            p0 = mid;
            p1 = new Point(mid.X + dx * length, mid.Y + dy * length);
            float dash = 3 * width;
            int n = (int)Math.Round((length + dash) / (2 * dash));
            float gap = n >= 2 ? (length - n * dash) / (n - 1) : 0;
            stroke = n >= 2 && gap > 0
                ? new Stroke(width, StrokeCap.Butt, StrokeJoin.Miter, 4, new[] { dash, gap })
                : new Stroke(width, StrokeCap.Butt, StrokeJoin.Miter, 4);
        }

        var trapezoid = Scratch(FillRule.NonZero).MoveTo(oa).LineTo(ob).LineTo(ib).LineTo(ia).Close().ToPath();
        dc.Save();
        dc.ClipPath(trapezoid);
        dc.DrawLine(p0, p1, color, stroke);
        dc.Restore();
    }

    // ------------------------------------------------------------ 配色

    /// <summary>
    /// inset / outset / groove / ridge 的明暗变体（Chromium 的 CalculateBorderStyleColor）：
    /// 变暗时，颜色与黑色的距离不超过 #202020 则不变，否则取 <see cref="DarkVariant"/>；
    /// 变亮时，与白色的距离不超过 #ebebeb 则不变，否则取 <see cref="LightVariant"/>。距离为 0..255 通道差的平方和。透明度不变。
    /// </summary>
    internal static Color ShadeBorderColor(Color c, bool darken)
    {
        int r = Channel(c.R), g = Channel(c.G), b = Channel(c.B);
        if (darken)
        {
            const int Threshold = 3 * 0x20 * 0x20;
            return r * r + g * g + b * b > Threshold ? DarkVariant(r, g, b, c.A) : c;
        }
        else
        {
            const int Threshold = 3 * (0xFF - 0xEB) * (0xFF - 0xEB);
            int dr = 255 - r, dg = 255 - g, db = 255 - b;
            return dr * dr + dg * dg + db * db > Threshold ? LightVariant(r, g, b, c.A) : c;
        }
    }

    static int Channel(float v) => (int)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);

    /// <summary>Chromium 的 <c>nextafterf(256, 0)</c>：把 0..1 映射回 0..255 时截断而不溢出。</summary>
    const float ChannelScale = 255.99998f;

    /// <summary>Chromium <c>Color::Dark()</c>：最大分量 v 减 0.33，其余分量等比缩放（白色得 #ababab）。</summary>
    static Color DarkVariant(int r, int g, int b, float alpha)
    {
        float v = Math.Max(r, Math.Max(g, b)) / 255f;
        float m = v == 0 ? 0 : Math.Max(0, (v - 0.33f) / v);
        return Scaled(r, g, b, m, alpha);
    }

    /// <summary>Chromium <c>Color::Light()</c>：最大分量 v 加 0.33（不超过 1），其余分量等比缩放；黑色得 #545454。</summary>
    static Color LightVariant(int r, int g, int b, float alpha)
    {
        float v = Math.Max(r, Math.Max(g, b)) / 255f;
        if (v == 0) return new Color(0x54 / 255f, 0x54 / 255f, 0x54 / 255f, alpha);
        float m = Math.Min(1, v + 0.33f) / v;
        return Scaled(r, g, b, m, alpha);
    }

    static Color Scaled(int r, int g, int b, float m, float alpha)
    {
        static int Ch(int c, float m) => Math.Min(255, (int)(m * (c / 255f) * ChannelScale));
        return new Color(Ch(r, m) / 255f, Ch(g, m) / 255f, Ch(b, m) / 255f, alpha);
    }
}
