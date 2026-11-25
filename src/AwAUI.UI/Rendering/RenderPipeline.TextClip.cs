using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;
using AwAUI.Text;

namespace AwAUI.UI;

// background-clip: text（CSS Backgrounds 4 §2.1；-webkit-background-clip 为别名）：背景只画在元素及其在流后代的文字字形内。
// 盒绘制器把 text 图层画进一个离屏组，再以 DstIn 合成这里录制的文字遮罩（BoxPainter.Background.cs 的 PaintBackground）。
// 遮罩只含字形（不含阴影、装饰线、选区、列表标记的图形与输入框的文字），按与真正的文字完全相同的坐标录制，所以两者逐像素重合；
// 常见用法是同时把文字设为 color: transparent / -webkit-text-fill-color: transparent。
//
// 与 Chromium 的出入：只收集在流后代（层叠项——定位元素、建立层叠上下文的元素——及其子树不参与，规范也只要求在流与浮动的后代）；
// 后代的溢出裁剪不作用于遮罩；遮罩组画在背景阶段（边框之下），同一元素上 text 与非 text 图层交错时按图层顺序分段成组。
//
// 行内元素（开启行内格式化，design/27 P2 的行内盒片段）：遮罩是该元素在所在段落中的文字区间（含行内后代与 ::before / ::after）的字形
// （TextLayout.PaintGlyphMask 的区间重载，字形位置与整段绘制逐位相同）；背景按 slice 语义在整条上铺放、裁剪到各片段
// （RenderPipeline.InlineDecorations.cs 的 PaintInlineBoxes），所以渐变横跨所有片段连续。原子行内盒的内容不在遮罩中。
// 遮罩随段落录在段落的录制单元里，段落重建 / 重排 / 改色都会重录。
//
// 增量一致性：遮罩录在元素自己的录制单元里。后代文字的任何变化（重排、改色、移动）都会沿祖先链作废缓存（InvalidatePaintDirtyCaches /
// OnGeometryChanged），所以该元素随之重录，与整树重建相同。没有 text 图层的元素不经过这里，零开销。
public sealed partial class RenderPipeline : ITextMaskPainter
{
    /// <summary>遮罩的画笔：不透明（DstIn 只读 alpha）。</summary>
    static readonly Paint s_textMaskPaint = new(Color.Black);

    /// <summary>遮罩遍历的显式栈（复用，不受树深限制）。</summary>
    readonly List<RenderBox> _textMaskStack = new();

    /// <summary>正在绘制的行内盒的遮罩：所在段落的布局与元素的文字区间（<see cref="PaintInlineBoxes"/> 在调用盒绘制器期间设置）。</summary>
    TextLayout? _inlineMaskLayout;
    RenderBox? _inlineMaskBox;
    TextRange _inlineMaskRange;

    void ITextMaskPainter.PaintTextMask(DrawingContext dc, RenderBox box, float dx, float dy)
    {
        bool shift = dx != 0 || dy != 0;
        if (_inlineMaskLayout is { } tl && ReferenceEquals(box, _inlineMaskBox))
        {
            // 行内盒的片段：遮罩与背景都在段落局部坐标中（平移量把盒局部坐标换回段落局部坐标）
            if (shift) dc.Translate(dx, dy);
            tl.PaintGlyphMask(dc, default, s_textMaskPaint, _inlineMaskRange);
            if (shift) dc.Translate(-dx, -dy);
            return;
        }
        if (shift) dc.Translate(dx, dy);
        var stack = _textMaskStack;
        int bottom = stack.Count;
        stack.Add(box);
        var scratch = RentOrderScratch();
        while (stack.Count > bottom)
        {
            var b = stack[stack.Count - 1];
            stack.RemoveAt(stack.Count - 1);
            if (b.Kind is BoxKind.Paragraph or BoxKind.AnonymousText)
            {
                PaintParagraphMask(dc, b);
                continue;
            }
            if (b.Kind != BoxKind.Container) continue;
            var ch = LayoutMapper.PaintOrder(b.Element, scratch);
            for (int i = ch.Count - 1; i >= 0; i--)
            {
                var cb = ch[i].Render;
                if (cb is null || !cb.HasBox || cb.Style is null) continue;
                if (cb.Kind != BoxKind.AnonymousText && (IsLayered(cb) || cb.Style.Display == CssDisplay.None)) continue;
                stack.Add(cb);
            }
            scratch.Clear();
        }
        ReturnOrderScratch(scratch);
        if (shift) dc.Translate(-dx, -dy);
    }

    /// <summary>一个段落的字形（与 <see cref="PaintParagraph"/> 相同的排版宽度与原点）。</summary>
    void PaintParagraphMask(DrawingContext dc, RenderBox b)
    {
        var para = b.Paragraph;
        if (para is null || para.IsEmpty) return;
        var style = b.Kind == BoxKind.AnonymousText ? b.Element.Parent?.Render?.Style : b.Style;
        if (style is null || style.Visibility != CssVisibility.Visible) return;
        if (b.Element is InputElement || b.Element is GeneratedContentElement { Symbol: > 0 }) return;
        var tl = para.Layout;
        tl.Layout(b.ContentWidth + TextParagraph.WidthSlack);
        tl.PaintGlyphMask(dc, ContentOrigin(b), s_textMaskPaint);
    }
}
