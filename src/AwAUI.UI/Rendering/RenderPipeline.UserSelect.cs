using System.Collections.Generic;
using AwAUI.Css.Values;
using AwAUI.Text;

namespace AwAUI.UI;

// 段落内的 user-select（design/27 §3.6「文本选择」）：开启行内格式化后，块容器中的行内元素并入匿名段落（或 text 段落），
// 选区以「段落 + 字符偏移」表达，段落本身的 user-select 取容器。行内元素自己的 user-select 按元素区间表（TextParagraph.Ranges）
// 在段落内部生效：实际值不是 text / all 的元素（none，以及与段落级处理一致的非输入框的 contain）的区间不画选区、不进复制文本。
//
// 实际值的计算与 GetUsedUserSelect 相同（CSS UI 4 §6.1）：auto 取父元素的实际值为 all / none 时的值，否则为 text；文本节点取父元素的值。
// 区间表按树序排列且严格嵌套，扫描时用栈求父元素的实际值，不必逐个沿祖先链上溯。
//
// 开销：没有元素区间表（关闭行内格式化）或区间表中没有任何元素显式设置 user-select 时只做一次区间表扫描、不写输出；
// 只在选区相关的操作（取选中文本、录制有选区的段落）中调用，不进入每帧的路径。
public sealed partial class RenderPipeline
{
    /// <summary>扫描区间表的栈：每个打开的区间的结束位置与实际值。</summary>
    readonly List<(int End, CssUserSelect Used)> _userSelectStack = new();

    /// <summary>
    /// 段落 <paramref name="paragraph"/>（<paramref name="element"/> 的段落）中 <c>[start, end)</c> 内可以选择的子区间。
    /// 返回 false 表示整个区间都可以选择（不写 <paramref name="output"/>）；返回 true 时 <paramref name="output"/> 是按顺序、不相交的可选子区间（可能为空）。
    /// </summary>
    internal bool GetSelectableSpans(Element element, TextParagraph paragraph, int start, int end, List<TextRange> output)
    {
        output.Clear();
        if (paragraph.Ranges is not { Length: > 0 } ranges || start >= end) return false;
        bool any = false;
        foreach (var r in ranges)
        {
            if (!r.Element.IsTextNode && r.Element.Render?.Style is { UserSelect: not CssUserSelect.Auto })
            {
                any = true;
                break;
            }
        }
        if (!any) return false;

        var rootUsed = GetUsedUserSelect(element);
        var stack = _userSelectStack;
        stack.Clear();
        int pos = start;
        foreach (var r in ranges)
        {
            if (r.Start >= end) break;
            // 关闭在 r 之前结束的区间：它们覆盖的剩余部分按各自的实际值输出
            while (stack.Count > 0 && stack[stack.Count - 1].End <= r.Start)
            {
                var top = stack[stack.Count - 1];
                Emit(output, ref pos, top.End, top.Used, start, end);
                stack.RemoveAt(stack.Count - 1);
            }
            var parent = stack.Count > 0 ? stack[stack.Count - 1].Used : rootUsed;
            Emit(output, ref pos, r.Start, parent, start, end);
            CssUserSelect used;
            if (r.Element.IsTextNode) used = parent;
            else
            {
                var own = r.Element.Render?.Style?.UserSelect ?? CssUserSelect.Auto;
                used = own != CssUserSelect.Auto ? own : parent is CssUserSelect.All or CssUserSelect.None ? parent : CssUserSelect.Text;
            }
            stack.Add((r.End, used));
        }
        while (stack.Count > 0)
        {
            var top = stack[stack.Count - 1];
            Emit(output, ref pos, top.End, top.Used, start, end);
            stack.RemoveAt(stack.Count - 1);
        }
        Emit(output, ref pos, end, rootUsed, start, end);
        return true;

        static void Emit(List<TextRange> output, ref int pos, int to, CssUserSelect used, int start, int end)
        {
            int a = pos < start ? start : pos, b = to > end ? end : to;
            if (to > pos) pos = to;
            if (a >= b || used is not (CssUserSelect.Text or CssUserSelect.All)) return;
            // 与上一段相接时合并（同一个元素被子元素分成几段）
            if (output.Count > 0 && output[output.Count - 1].End == a) output[output.Count - 1] = new TextRange(output[output.Count - 1].Start, b);
            else output.Add(new TextRange(a, b));
        }
    }

    /// <summary>
    /// 行内元素 <paramref name="inline"/> 处于 <c>user-select: all</c> 之中时，按 all 作为整体选中的范围在段落 <paramref name="paragraph"/> 中的区间：
    /// 实际值为 all 的最外层行内祖先（含自身）的区间。不在段落的区间表中（all 来自段落本身或更外层）时返回 false。
    /// </summary>
    internal bool TryGetUserSelectAllRange(Element inline, TextParagraph paragraph, out int start, out int end)
    {
        start = end = 0;
        if (paragraph.Ranges is not { Length: > 0 } ranges) return false;
        Element? outer = null;
        for (var e = inline.IsTextNode ? inline.Parent : inline; e is not null && e.Render is { Kind: BoxKind.Inline }; e = e.Parent)
        {
            if (e.Render.Style?.UserSelect == CssUserSelect.All) outer = e;
            else if (e.Render.Style?.UserSelect is not (null or CssUserSelect.Auto)) break;
        }
        if (outer is null) return false;
        foreach (var r in ranges)
        {
            if (!ReferenceEquals(r.Element, outer)) continue;
            start = r.Start;
            end = r.End;
            return true;
        }
        return false;
    }
}
