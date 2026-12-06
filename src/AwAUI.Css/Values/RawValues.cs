using System.Collections.Generic;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>
/// 只做语法校验、计算值保留为规范化文本的属性（<c>mask-repeat</c>、<c>mask-position</c>、<c>mask-size</c>）：
/// 渲染尚未实现，但声明有效、参与级联、可在 DevTools 中查看。
/// </summary>
internal static class RawParsers
{
    /// <summary>逗号分隔的列表，每项由 <paramref name="item"/> 校验；返回规范化文本。</summary>
    delegate bool ItemParser(ref ValueReader r);

    static CssValue? List(ref ValueReader r, ItemParser item)
    {
        var sb = new StringBuilder();
        int items = 0;
        while (true)
        {
            r.SkipWhitespace();
            int start = r.Position;
            if (!item(ref r) || ++items > 1024) return null;
            if (items > 1) sb.Append(", ");
            AppendNormalized(sb, in r, start, r.Position);
            if (r.AtEnd) break;
            if (!r.TryComma()) return null;
        }
        return new PrecomputedValue<string>(sb.ToString());
    }

    internal static string SliceNormalized(in ValueReader r, int start, int end)
    {
        var sb = new StringBuilder();
        AppendNormalized(sb, in r, start, end);
        return sb.ToString();
    }

    static void AppendNormalized(StringBuilder sb, in ValueReader r, int start, int end)
    {
        bool wrote = false, pendingSpace = false;
        for (int i = start; i < end; i++)
        {
            var v = r.PeekAt(i)!;
            if (v is CssToken { Type: CssTokenType.Whitespace })
            {
                if (wrote) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }
            sb.Append(v.ToCss());
            wrote = true;
        }
    }

    /// <summary><c>&lt;repeat-style&gt;# = repeat-x | repeat-y | [ repeat | space | round | no-repeat ]{1,2}</c></summary>
    public static CssValue? MaskRepeat(ref ValueReader r) => List(ref r, RepeatItem);

    internal static bool RepeatItem(ref ValueReader x)
    {
        var k = x.PeekIdentLower();
        if (k is "repeat-x" or "repeat-y") { x.Advance(); return true; }
        int n = 0;
        while (n < 2 && x.PeekIdentLower() is "repeat" or "space" or "round" or "no-repeat") { x.Advance(); n++; }
        return n > 0;
    }

    /// <summary><c>&lt;position&gt;#</c></summary>
    public static CssValue? MaskPosition(ref ValueReader r) => List(ref r, PositionItem);

    internal static bool PositionItem(ref ValueReader x) => BackgroundParsers.Position(ref x, out _, out _);

    /// <summary><c>&lt;bg-size&gt;# = [ &lt;length-percentage [0,∞]&gt; | auto ]{1,2} | cover | contain</c></summary>
    public static CssValue? MaskSize(ref ValueReader r) => List(ref r, SizeItem);

    internal static bool SizeItem(ref ValueReader x) => BackgroundParsers.Size(ref x, out _);
}
