using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI;

// 表格部件的绘制（design/27 §5.2 第 4 项，表格第 1 期）：
// - 折叠边框模型中的表格、行组、行、列、列组、单元格只画背景与阴影，边框由表格按格线统一绘制；border-radius 不适用（CSS Backgrounds 3 §4.4：
//   border-collapse 为 collapse 的表格与内部表格元素忽略圆角），背景按直角边框盒绘制，padding-box / content-box 按布局使用的边框宽度
//   （格线宽度的一半）计算。分离边框模型中的行、行组、列、列组按 CSS 2.1 §17.6.1 没有边框，只画背景。
// - 一段格线按一条单边的盒绘制，复用边框样式的色带分解（BoxPainter.BorderStyles.cs）：double / groove / ridge / dashed / dotted 与普通边框一致，
//   inset 按 ridge、outset 按 groove（CSS 2.1 §17.6.2「折叠边框模型中 inset 同 ridge、outset 同 groove」），明暗按来源元素的那条边（上 / 左边变暗的分组）。
internal static partial class BoxPainter
{
    /// <summary>
    /// 表格部件的背景（外阴影、背景色与背景图层、内阴影），不画边框。<paramref name="square"/>：忽略圆角（折叠边框模型）。
    /// <paramref name="widths"/> 是背景裁剪 / 定位区域使用的边框宽度。
    /// </summary>
    public static void PaintTablePartBackground(DrawingContext dc, ComputedStyle s, Rect border, in BorderWidths widths, bool square, float scale,
        in BackgroundContext background)
    {
        if (border.Width <= 0 && border.Height <= 0) return;
        var outer = square ? new RoundRect(border, 0) : OuterShape(s, border);
        if ((border.X == 0 && border.Y == 0) || IsPixelExact(s, in outer, widths, skipBackgroundColor: false, paintBorder: false))
        {
            PaintBoxCore(dc, s, in outer, widths, scale, skipBackgroundColor: false, background.At(border.X, border.Y), paintBorder: false);
            return;
        }
        // 与 PaintBox 相同：非平凡的几何在盒局部坐标中录制
        var local = new Rect(0, 0, border.Width, border.Height);
        dc.Save();
        dc.Translate(border.X, border.Y);
        PaintBoxCore(dc, s, square ? new RoundRect(local, 0) : OuterShape(s, local), widths, scale, skipBackgroundColor: false,
            background.LocalTo(border.X, border.Y), paintBorder: false);
        dc.Restore();
    }

    /// <summary>
    /// 折叠边框的一段格线：<paramref name="rect"/> 是这段线（含交点处的延伸）的矩形，<paramref name="side"/> 是来源元素的哪条边
    /// （0 上、1 右、2 下、3 左；上 / 下边的矩形高度、左 / 右边的矩形宽度即线宽）。
    /// </summary>
    public static void PaintCollapsedBorderSegment(DrawingContext dc, Rect rect, int side, CssLineStyle style, Color color, float scale)
    {
        if (color.IsTransparent || rect.Width <= 0 || rect.Height <= 0) return;
        // 折叠边框模型：inset 同 ridge，outset 同 groove
        style = style switch
        {
            CssLineStyle.Inset => CssLineStyle.Ridge,
            CssLineStyle.Outset => CssLineStyle.Groove,
            _ => style,
        };
        if (style is not (CssLineStyle.Double or CssLineStyle.Groove or CssLineStyle.Ridge or CssLineStyle.Dashed or CssLineStyle.Dotted))
        {
            dc.FillRect(rect, color);
            return;
        }
        float width = side is 0 or 2 ? rect.Height : rect.Width;
        var w = side switch
        {
            0 => new BorderWidths(width, 0, 0, 0),
            1 => new BorderWidths(0, width, 0, 0),
            2 => new BorderWidths(0, 0, width, 0),
            _ => new BorderWidths(0, 0, 0, width),
        };
        var one = new StyledSide(style, color, width);
        var none = new StyledSide(CssLineStyle.None, color, 0);
        var sides = new StyledSides(side == 0 ? one : none, side == 1 ? one : none, side == 2 ? one : none, side == 3 ? one : none);
        var outer = new RoundRect(rect, 0);
        PaintStyledBorder(dc, outer, InnerShape(outer, w), w, sides, scale);
    }
}
