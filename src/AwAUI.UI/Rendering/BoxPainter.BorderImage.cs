using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI;

// border-image（CSS Backgrounds 3 §6）：源图像（url() 位图 / SVG，或渐变）按 border-image-slice 切成九块，
// 角块缩放到四个角区，边块按 border-image-repeat（stretch / repeat / round / space）沿边铺放，fill 时中间块铺满内区。
// 边框图像区域 = 边框盒按 border-image-outset 外扩；各区宽度由 border-image-width 给出（数 = border-width 的倍数，
// 百分比相对区域，auto = 切片的固有尺寸），相对两边之和超过区域时按同一比例缩小。存在可显示的边框图像时它替代
// border-style 的绘制（url 图像加载中或失败时仍按 border-style 绘制，规范如此）。
//
// 几何在盒局部坐标中构造（与其他非平凡装饰相同，见 BoxPainter 的类型说明）；各区边界与图块边界对齐设备像素，相邻图块
// 首尾相接、不留缝。命令数：每个图块一条 DrawImage（位图）/ FillRect（渐变）/ 一组变换 + 嵌套列表（SVG），只录制落在
// 剔除矩形内的图块；连续重复且图块小于 MinBlockDevicePixels 的位图边块拼成条带位图（按源位图缓存，有上限），一条命令覆盖多块。
internal static partial class BoxPainter
{
    /// <summary>是否设置了边框图像源（url / 渐变 / image-set；不论是否已加载）。初始值是单例 <see cref="ImageList.None"/>，比较一次引用即可。</summary>
    internal static bool HasBorderImage(ComputedStyle s)
    {
        var src = s.BorderImageSource;
        return !ReferenceEquals(src, ImageList.None) && src.Layers.Count > 0 && src.Layers[0] is not null;
    }

    /// <summary>border-image-outset 使墨迹伸出边框盒的最大距离（px）；没有边框图像时为 0。</summary>
    internal static float BorderImageReach(ComputedStyle s, float scale)
    {
        if (!HasBorderImage(s)) return 0;
        var outset = s.BorderImageOutset;
        if (outset.IsZero) return 0;
        var w = GetBorderWidths(s, scale);
        float reach = 0;
        for (int i = 0; i < 4; i++) reach = Math.Max(reach, outset[i].Resolve(0, SideWidth(w, i), 0));
        return !(reach >= 0) || reach > 1e6f ? 1e6f : reach;
    }

    /// <summary>边框图像的源：位图、SVG 显示列表或渐变画刷，以及源坐标空间（切片的单位）的尺寸与固有尺寸（CSS px）。</summary>
    readonly struct BorderImageSource
    {
        public BorderImageSource(Bitmap? bitmap, DisplayList? vector, Brush? gradient, float width, float height, float naturalWidth, float naturalHeight)
        {
            Bitmap = bitmap;
            Vector = vector;
            Gradient = gradient;
            Width = width;
            Height = height;
            NaturalWidth = naturalWidth;
            NaturalHeight = naturalHeight;
        }

        public Bitmap? Bitmap { get; }
        public DisplayList? Vector { get; }
        public Brush? Gradient { get; }

        /// <summary>源坐标空间的尺寸：位图为像素，SVG 为固有尺寸（CSS px），渐变为边框图像区域。</summary>
        public float Width { get; }
        public float Height { get; }

        /// <summary>固有尺寸（CSS px）；渐变没有固有尺寸时等于区域。</summary>
        public float NaturalWidth { get; }
        public float NaturalHeight { get; }

        public bool HasNaturalSize => Gradient is null;
    }

    /// <summary>
    /// 绘制边框图像。返回 false 表示没有可显示的边框图像（未设置、url 加载中或失败、尺寸退化），调用方按 border-style 绘制。
    /// <paramref name="outer"/> 是盒局部坐标的边框盒（与其他装饰相同的坐标空间）。
    /// </summary>
    static bool PaintBorderImage(DrawingContext dc, ComputedStyle s, in RoundRect outer, in BorderWidths widths, float scale, in BackgroundContext ctx)
    {
        var image = s.BorderImageSource.Layers[0];
        double resolution = 1;
        if (image is ImageSet set)
        {
            if (set.Selected is not { } selected || selected is ImageSet) return false;
            image = selected;
            if (set.SelectedResolution > 0 && !double.IsInfinity(set.SelectedResolution)) resolution = set.SelectedResolution;
        }

        // 1. 边框图像区域：边框盒按 outset 外扩（数 = 边框宽度的倍数），对齐设备像素
        var box = outer.Rect;
        var outset = s.BorderImageOutset;
        var area = box;
        if (!outset.IsZero)
        {
            float ot = SnapLength(outset.Top.Resolve(0, widths.Top, 0), scale), or = SnapLength(outset.Right.Resolve(0, widths.Right, 0), scale);
            float ob = SnapLength(outset.Bottom.Resolve(0, widths.Bottom, 0), scale), ol = SnapLength(outset.Left.Resolve(0, widths.Left, 0), scale);
            area = Rect.FromLTRB(box.Left - ol, box.Top - ot, box.Right + or, box.Bottom + ob);
        }
        if (!(area.Width > 0) || !(area.Height > 0) || area.Width > 1e7f || area.Height > 1e7f) return false;

        // 2. 源
        BorderImageSource src;
        if (image is UrlImage url)
        {
            var content = ctx.Images?.GetContent(url.Url);
            if (content is null) return false;
            var natural = content.NaturalSize;
            float nw = (float)(natural.Width / resolution), nh = (float)(natural.Height / resolution);
            if (!(nw > 0) || !(nh > 0) || float.IsInfinity(nw) || float.IsInfinity(nh)) return false;
            if (content.Vector is { } doc)
            {
                var list = ctx.Images!.GetSvgList(doc, nw, nh);
                if (list.IsEmpty) return false;
                src = new BorderImageSource(null, list, null, nw, nh, nw, nh);
            }
            else if (content.Bitmap is { IsDisposed: false } bitmap)
                src = new BorderImageSource(bitmap, null, null, bitmap.Width, bitmap.Height, nw, nh);
            else return false;
        }
        else if (image is Gradient g)
        {
            // 渐变没有固有尺寸：图像尺寸取边框图像区域（规范的默认对象尺寸）
            var brush = CreateGradientBrush(s, g, new Rect(0, 0, area.Width, area.Height));
            if (brush is null) return false;
            src = new BorderImageSource(null, null, brush, area.Width, area.Height, area.Width, area.Height);
        }
        else return false;

        // 3. 切片（源坐标）
        var slice = s.BorderImageSlice;
        float sw = src.Width, sh = src.Height;
        float st = slice.Resolve(0, sw, sh), sr = slice.Resolve(1, sw, sh), sb = slice.Resolve(2, sw, sh), sl = slice.Resolve(3, sw, sh);
        // 源坐标 → CSS px 的固有比例（auto 宽度取切片的固有尺寸）
        float kx = src.NaturalWidth / sw, ky = src.NaturalHeight / sh;

        // 4. 各区宽度：数 = 边框宽度的倍数，百分比相对区域，auto = 切片的固有尺寸（无固有尺寸时取边框宽度）；相对两边之和超出区域时等比缩小
        var bw = s.BorderImageWidth;
        float wt = bw.Top.Resolve(area.Height, widths.Top, src.HasNaturalSize ? st * ky : widths.Top);
        float wr = bw.Right.Resolve(area.Width, widths.Right, src.HasNaturalSize ? sr * kx : widths.Right);
        float wb = bw.Bottom.Resolve(area.Height, widths.Bottom, src.HasNaturalSize ? sb * ky : widths.Bottom);
        float wl = bw.Left.Resolve(area.Width, widths.Left, src.HasNaturalSize ? sl * kx : widths.Left);
        float f = 1;
        if (wl + wr > area.Width) f = Math.Min(f, area.Width / (wl + wr));
        if (wt + wb > area.Height) f = Math.Min(f, area.Height / (wt + wb));
        if (f < 1)
        {
            wt *= f; wr *= f; wb *= f; wl *= f;
        }

        // 5. 九宫格的分界（对齐设备像素，分界只取整一次，相邻区共用）
        float x0 = area.Left, x3 = area.Right, y0 = area.Top, y3 = area.Bottom;
        float x1 = Math.Min(x3, SnapPos(x0 + wl, scale)), x2 = Math.Max(x1, SnapPos(x3 - wr, scale));
        float y1 = Math.Min(y3, SnapPos(y0 + wt, scale)), y2 = Math.Max(y1, SnapPos(y3 - wb, scale));
        float midW = sw - sl - sr, midH = sh - st - sb;

        var visible = ctx.HasCull ? area.Intersect(ctx.Cull) : area;
        if (!(visible.Width > 0) || !(visible.Height > 0)) return true;
        var repeat = s.BorderImageRepeat;
        var painter = new PiecePainter(dc, src, s.ImageRendering, visible, scale);

        // 角：整块缩放
        painter.Piece(new Rect(0, 0, sl, st), Rect.FromLTRB(x0, y0, x1, y1));
        painter.Piece(new Rect(sw - sr, 0, sr, st), Rect.FromLTRB(x2, y0, x3, y1));
        painter.Piece(new Rect(sw - sr, sh - sb, sr, sb), Rect.FromLTRB(x2, y2, x3, y3));
        painter.Piece(new Rect(0, sh - sb, sl, sb), Rect.FromLTRB(x0, y2, x1, y3));

        // 边：横向的边块高度缩放到区高，宽度按同一比例，再沿边铺放（纵向的边同理）
        if (midW > 0)
        {
            if (st > 0) painter.Edge(new Rect(sl, 0, midW, st), Rect.FromLTRB(x1, y0, x2, y1), midW * (y1 - y0) / st, repeat.Horizontal, horizontal: true);
            if (sb > 0) painter.Edge(new Rect(sl, sh - sb, midW, sb), Rect.FromLTRB(x1, y2, x2, y3), midW * (y3 - y2) / sb, repeat.Horizontal, horizontal: true);
        }
        if (midH > 0)
        {
            if (sr > 0) painter.Edge(new Rect(sw - sr, st, sr, midH), Rect.FromLTRB(x2, y1, x3, y2), midH * (x3 - x2) / sr, repeat.Vertical, horizontal: false);
            if (sl > 0) painter.Edge(new Rect(0, st, sl, midH), Rect.FromLTRB(x0, y1, x1, y2), midH * (x1 - x0) / sl, repeat.Vertical, horizontal: false);
        }

        // 中间（fill）：宽度按上边块的比例缩放（为 0 或无穷时取下边块的，再不行不缩放），高度按左边块的（再右边块）
        if (slice.Fill && midW > 0 && midH > 0)
        {
            float hx = Factor(y1 - y0, st, Factor(y3 - y2, sb, kx));
            float vy = Factor(x1 - x0, sl, Factor(x3 - x2, sr, ky));
            painter.Middle(new Rect(sl, st, midW, midH), Rect.FromLTRB(x1, y1, x2, y2), midW * hx, midH * vy, repeat);
        }
        return true;

        static float Factor(float dst, float srcLen, float fallback)
        {
            float k = srcLen > 0 ? dst / srcLen : 0;
            return k > 0 && !float.IsInfinity(k) ? k : fallback;
        }
    }

    /// <summary>长度对齐到设备像素（就近；非有限按 0）。</summary>
    static float SnapLength(float v, float scale)
    {
        if (!(v > 0) || float.IsInfinity(v)) return 0;
        return SnapPos(v, scale);
    }

    /// <summary>一个轴上的图块：第 k 块位于 origin + k·step、长 size，k ∈ [first, last]；对应 border-image-repeat 的一个方向。</summary>
    readonly struct PieceAxis
    {
        public PieceAxis(double origin, double step, double size, long first, long last)
        {
            Origin = origin;
            Step = step;
            Size = size;
            First = first;
            Last = last;
        }

        public double Origin { get; }
        public double Step { get; }
        public double Size { get; }
        public long First { get; }
        public long Last { get; }

        /// <summary>首尾相接（repeat / round / stretch）：块的终点取下一块的起点，对齐后不留缝。</summary>
        public bool Contiguous => Step == Size;

        /// <summary>
        /// 区间 [<paramref name="start"/>, <paramref name="end"/>) 上、自然图块长 <paramref name="tile"/> 的铺放。
        /// stretch：一块铺满；repeat：图块原长、居中（中线上是一块的中心）；round：调整为整数块恰好铺满；
        /// space：放下整数块、余量均分到块之间与两端（一块也放不下时不画）。
        /// </summary>
        public static PieceAxis For(CssBorderImageRepeatStyle style, double start, double end, double tile)
        {
            double len = end - start;
            if (!(len > 0)) return new PieceAxis(start, 1, 0, 0, -1);
            if (style == CssBorderImageRepeatStyle.Stretch || !(tile > 0) || double.IsInfinity(tile)) return new PieceAxis(start, len, len, 0, 0);
            switch (style)
            {
                case CssBorderImageRepeatStyle.Round:
                {
                    double n = Math.Max(1, Math.Round(len / tile, MidpointRounding.AwayFromZero));
                    double t = len / n;
                    return new PieceAxis(start, t, t, 0, (long)n - 1);
                }
                case CssBorderImageRepeatStyle.Space:
                {
                    double n = Math.Floor(len / tile + 1e-6);
                    if (n < 1) return new PieceAxis(start, 1, 0, 0, -1);
                    double gap = Math.Max(0, (len - n * tile) / (n + 1));
                    return new PieceAxis(start + gap, tile + gap, tile, 0, (long)n - 1);
                }
                default:
                {
                    // repeat：一块的中心在区间中点
                    double origin = start + (len - tile) / 2;
                    long first = (long)Math.Floor((start - origin) / tile);
                    long last = (long)Math.Ceiling((end - origin) / tile) - 1;
                    return new PieceAxis(origin, tile, tile, first, last);
                }
            }
        }

        /// <summary>只保留与 [lo, hi) 相交的块（剔除）。</summary>
        public PieceAxis Cull(double lo, double hi)
        {
            if (First > Last || !(Step > 0)) return this;
            long f = Math.Max(First, (long)Math.Floor((lo - Size - Origin) / Step) + 1);
            long l = Math.Min(Last, (long)Math.Ceiling((hi - Origin) / Step) - 1);
            return new PieceAxis(Origin, Step, Size, f, l);
        }

        public long Count => Last >= First ? Last - First + 1 : 0;
    }

    /// <summary>九宫格的录制器：源 → 目标的映射、剔除与对齐。按值传递的局部状态，不分配。</summary>
    readonly struct PiecePainter
    {
        readonly DrawingContext _dc;
        readonly BorderImageSource _src;
        readonly CssImageRendering _rendering;
        readonly Rect _visible;
        readonly float _scale;

        public PiecePainter(DrawingContext dc, in BorderImageSource src, CssImageRendering rendering, Rect visible, float scale)
        {
            _dc = dc;
            _src = src;
            _rendering = rendering;
            _visible = visible;
            _scale = scale;
        }

        /// <summary>一块（角，或 stretch 的边）：源矩形整块缩放到目标矩形。</summary>
        public void Piece(Rect source, Rect dst)
        {
            if (!(source.Width > 0) || !(source.Height > 0) || !(dst.Width > 0) || !(dst.Height > 0)) return;
            Draw(source, dst, dst);
        }

        /// <summary>
        /// 边块：沿边方向按 <paramref name="style"/> 铺放，横向的块长 <paramref name="tile"/>（已按区高缩放）；纵向同理。
        /// 图块超出区域的部分裁掉（repeat 的两端）。
        /// </summary>
        public void Edge(Rect source, Rect region, float tile, CssBorderImageRepeatStyle style, bool horizontal)
        {
            if (!(region.Width > 0) || !(region.Height > 0)) return;
            var axis = horizontal
                ? PieceAxis.For(style, region.Left, region.Right, tile).Cull(_visible.Left, _visible.Right)
                : PieceAxis.For(style, region.Top, region.Bottom, tile).Cull(_visible.Top, _visible.Bottom);
            if (axis.Count == 0) return;
            if (horizontal ? (region.Bottom <= _visible.Top || region.Top >= _visible.Bottom) : (region.Right <= _visible.Left || region.Left >= _visible.Right)) return;
            // 小图块的位图连续铺放：拼成 k 块一条的条带，一条命令画 k 块（块的网格锚定在图块序号上，与剔除无关）
            float lo = horizontal ? region.Left : region.Top, hi = horizontal ? region.Right : region.Bottom;
            int k = StripFactor(source, axis, horizontal);
            Bitmap? strip = k > 1 && _src.Bitmap is { } bitmap ? Strip(bitmap, source, k, horizontal) : null;
            if (strip is null) k = 1;
            long first = FloorDiv(axis.First, k), last = FloorDiv(axis.Last, k);
            int drawn = 0;
            for (long b = first; b <= last && drawn < MaxTilesPerLayer; b++, drawn++)
            {
                Bounds(axis, b * k, (b + 1) * k, lo, hi, out float pLo, out float pHi, out float fLo, out float fHi);
                var part = horizontal ? Rect.FromLTRB(pLo, region.Top, pHi, region.Bottom) : Rect.FromLTRB(region.Left, pLo, region.Right, pHi);
                var full = horizontal ? Rect.FromLTRB(fLo, region.Top, fHi, region.Bottom) : Rect.FromLTRB(region.Left, fLo, region.Right, fHi);
                if (strip is not null) DrawBitmapPart(strip, new Rect(0, 0, strip.Width, strip.Height), full, part);
                else Draw(source, full, part);
            }
        }

        /// <summary>中间块：两个方向各按自己的规则铺放（块大小 <paramref name="tileW"/> × <paramref name="tileH"/>）。</summary>
        public void Middle(Rect source, Rect region, float tileW, float tileH, CssBorderImageRepeat repeat)
        {
            if (!(region.Width > 0) || !(region.Height > 0)) return;
            var ax = PieceAxis.For(repeat.Horizontal, region.Left, region.Right, tileW).Cull(_visible.Left, _visible.Right);
            var ay = PieceAxis.For(repeat.Vertical, region.Top, region.Bottom, tileH).Cull(_visible.Top, _visible.Bottom);
            int n = 0;
            for (long y = ay.First; y <= ay.Last && n < MaxTilesPerLayer; y++)
            {
                Bounds(ay, y, y + 1, region.Top, region.Bottom, out float pt, out float pb, out float ft, out float fb);
                for (long x = ax.First; x <= ax.Last && n < MaxTilesPerLayer; x++, n++)
                {
                    Bounds(ax, x, x + 1, region.Left, region.Right, out float pl, out float pr, out float fl, out float fr);
                    Draw(source, Rect.FromLTRB(fl, ft, fr, fb), Rect.FromLTRB(pl, pt, pr, pb));
                }
            }
        }

        /// <summary>
        /// 第 [from, to) 块在轴上的范围：<paramref name="fLo"/>..<paramref name="fHi"/> 为未裁剪的完整范围（源矩形映射到它），
        /// <paramref name="pLo"/>..<paramref name="pHi"/> 为裁剪到区域 [lo, hi) 后实际绘制的部分。落在区域内的端点对齐设备像素
        /// （首尾相接时终点取下一块的起点，相邻块共用同一个对齐值、不留缝），伸出区域的端点保持原值以便按比例裁小源矩形。
        /// </summary>
        void Bounds(in PieceAxis a, long from, long to, float lo, float hi, out float pLo, out float pHi, out float fLo, out float fHi)
        {
            double s = a.Origin + from * a.Step;
            double e = a.Contiguous ? a.Origin + to * a.Step : a.Origin + (to - 1) * a.Step + a.Size;
            fLo = Math.Abs(s - lo) <= 1e-4 ? lo : s > lo ? SnapPos(s, _scale) : (float)s;
            fHi = Math.Abs(e - hi) <= 1e-4 ? hi : e < hi ? SnapPos(e, _scale) : (float)e;
            pLo = Math.Max(lo, fLo);
            pHi = Math.Min(hi, fHi);
        }

        /// <summary>
        /// 源矩形 <paramref name="source"/> 映射到 <paramref name="full"/>，只画其中 <paramref name="part"/>（裁到边框图像的区）。
        /// 与可见矩形不相交的块整块跳过，但从不按可见矩形裁小（与背景图层相同：录制结果在可见范围内与不剔除时逐像素相同）。
        /// </summary>
        void Draw(Rect source, Rect full, Rect part)
        {
            if (!Overlaps(part, _visible) || !(full.Width > 0) || !(full.Height > 0)) return;
            var vis = part;
            if (_src.Bitmap is { } bitmap)
            {
                DrawBitmapPart(bitmap, source, full, vis);
                return;
            }
            // 源坐标 → 目标：x' = full.X + (x − source.X)·sx
            float sx = full.Width / source.Width, sy = full.Height / source.Height;
            var m = new Matrix3x2(sx, 0, 0, sy, full.X - source.X * sx, full.Y - source.Y * sy);
            if (_src.Gradient is { } brush)
            {
                _dc.FillRect(vis, new Paint(WithTransform(brush, m)));
                return;
            }
            if (_src.Vector is { } list)
            {
                _dc.Save();
                _dc.ClipRect(vis);
                _dc.Transform(m);
                _dc.DrawDisplayList(list);
                _dc.Restore();
            }
        }

        /// <summary>位图的源矩形映射到 <paramref name="full"/>，只画 <paramref name="part"/> 的部分（源矩形随之裁小，不需要裁剪命令）。</summary>
        void DrawBitmapPart(Bitmap bitmap, Rect source, Rect full, Rect part)
        {
            if (!Overlaps(part, _visible) || !(full.Width > 0) || !(full.Height > 0)) return;
            var vis = part;
            double kx = source.Width / (double)full.Width, ky = source.Height / (double)full.Height;
            double l = source.X + (vis.Left - (double)full.Left) * kx, r = source.X + (vis.Right - (double)full.Left) * kx;
            double t = source.Y + (vis.Top - (double)full.Top) * ky, b = source.Y + (vis.Bottom - (double)full.Top) * ky;
            l = Math.Max(source.Left, l);
            r = Math.Min(source.Right, Math.Max(l, r));
            t = Math.Max(source.Top, t);
            b = Math.Min(source.Bottom, Math.Max(t, b));
            var src = Rect.FromLTRB((float)l, (float)t, (float)r, (float)b);
            if (!(src.Width > 0) || !(src.Height > 0)) return;
            ImagePainter.DrawBitmap(_dc, bitmap, src, vis, _rendering);
        }

        /// <summary>条带的块数：只对位图、连续铺放（repeat / round）、源矩形为整数像素且图块小于 MinBlockDevicePixels 的边块拼条带。</summary>
        int StripFactor(Rect source, in PieceAxis axis, bool horizontal)
        {
            if (_src.Bitmap is null || !axis.Contiguous || axis.Count < 2) return 1;
            if (!IsInteger(source.X) || !IsInteger(source.Y) || !IsInteger(source.Width) || !IsInteger(source.Height)) return 1;
            double device = axis.Size * Math.Max(_scale, 1e-3f);
            if (!(device > 0) || device >= MinBlockDevicePixels) return 1;
            int pixels = (int)(horizontal ? source.Width : source.Height);
            if (pixels <= 0) return 1;
            int k = (int)Math.Ceiling(MinBlockDevicePixels / device);
            return Math.Max(1, Math.Min(k, MaxStripSide / pixels));

            static bool IsInteger(float v) => v == Math.Floor(v) && v >= 0;
        }
    }

    static long FloorDiv(long a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

    /// <summary>两个矩形的交集非空（宽高都为正）。</summary>
    static bool Overlaps(Rect a, Rect b) =>
        a.Width > 0 && a.Height > 0 && a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    /// <summary>变换后的渐变画刷（源坐标 → 盒局部坐标）。纯色原样返回。</summary>
    static Brush WithTransform(Brush brush, in Matrix3x2 m) => brush switch
    {
        SolidColorBrush => brush,
        LinearGradientBrush l => new LinearGradientBrush(l.Start, l.End, l.Stops, l.Spread, l.Transform * m),
        RadialGradientBrush r => new RadialGradientBrush(r.Center, r.Radius, r.FocalPoint, r.FocalRadius, r.Stops, r.Spread, r.Transform * m),
        ConicGradientBrush c => new ConicGradientBrush(c.Center, c.StartAngle, c.Stops, c.Spread, c.SweepStart, c.SweepEnd, c.Transform * m),
    };

    // ------------------------------------------------------------ 条带缓存

    /// <summary>条带位图沿铺放方向的最大像素数。</summary>
    const int MaxStripSide = 2048;

    /// <summary>每个源位图最多缓存的条带数（不同切片 / 块数）；满了淘汰最早的。</summary>
    const int MaxStripsPerBitmap = 8;

    /// <summary>单条条带的字节上限（切片横向很厚的大图不拼条带，退回逐块绘制）：每个源位图的条带合计不超过 8 × 2 MB。</summary>
    const long MaxStripBytes = 2L << 20;

    sealed class StripCache
    {
        public readonly List<(long Version, Rect Source, int K, bool Horizontal, Bitmap Strip)> Items = new();
    }

    static readonly ConditionalWeakTable<Bitmap, StripCache> s_strips = new();

    /// <summary>
    /// 位图中整数像素矩形 <paramref name="source"/> 沿铺放方向复制 <paramref name="k"/> 次的条带（原始像素复制，不重采样）。
    /// 按源位图缓存（<see cref="ConditionalWeakTable{TKey, TValue}"/>：随源位图回收，与背景的拼贴位图相同的生命周期），
    /// 每个源位图至多 <see cref="MaxStripsPerBitmap"/> 条、每条至多 <see cref="MaxStripSide"/> 像素长且不超过 <see cref="MaxStripBytes"/>
    /// （超出时返回 null，调用方逐块绘制）；内容版本变化（动画换帧）后重建。
    /// 被淘汰的条带不显式释放：已录制的帧可能仍引用它，不再被引用后由位图的终结器释放像素。
    /// </summary>
    static Bitmap? Strip(Bitmap bitmap, Rect source, int k, bool horizontal)
    {
        int sx = (int)source.X, sy = (int)source.Y, w = (int)source.Width, h = (int)source.Height;
        if (sx < 0 || sy < 0 || w <= 0 || h <= 0 || sx + w > bitmap.Width || sy + h > bitmap.Height) return null;
        if ((long)w * h * k * 4 > MaxStripBytes) return null;
        var cache = s_strips.GetOrCreateValue(bitmap);
        lock (cache)
        {
            long version = bitmap.Version;
            var items = cache.Items;
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it.K == k && it.Horizontal == horizontal && it.Source == source)
                {
                    if (it.Version == version) return it.Strip;
                    items.RemoveAt(i);
                    break;
                }
            }
            var strip = new Bitmap(horizontal ? new PixelSize(w * k, h) : new PixelSize(w, h * k), bitmap.Format);
            int bpp = 4;
            for (int y = 0; y < h; y++)
            {
                var row = bitmap.GetRow(sy + y).Slice(sx * bpp, w * bpp);
                if (horizontal)
                {
                    var dst = strip.GetRow(y);
                    for (int i = 0; i < k; i++) row.CopyTo(dst.Slice(i * w * bpp));
                }
                else
                {
                    for (int i = 0; i < k; i++) row.CopyTo(strip.GetRow(i * h + y));
                }
            }
            strip.Invalidate();
            GC.KeepAlive(bitmap);
            if (items.Count >= MaxStripsPerBitmap) items.RemoveAt(0);
            items.Add((version, source, k, horizontal, strip));
            return strip;
        }
    }
}
