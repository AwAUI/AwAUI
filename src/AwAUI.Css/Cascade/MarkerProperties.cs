using System;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

/// <summary>
/// <c>::marker</c> 上生效的属性（CSS Pseudo-Elements 4 §4.3、CSS Lists 3 §3.1）：字体属性、<c>white-space</c>（含 <c>text-wrap-mode</c>）、
/// <c>color</c>、<c>direction</c>、<c>content</c>、动画与过渡属性，外加浏览器同样允许的 <c>letter-spacing / word-spacing / text-transform /
/// text-shadow / line-height</c>。其余声明在级联时被忽略：标记是一段文字，不承载盒模型、背景或定位，非继承属性保持初始值，
/// 继承属性取原始元素（列表项）的值。自定义属性总是参与。
/// </summary>
internal static class MarkerProperties
{
    static readonly bool[] s_allowed = Build();

    public static bool Applies(CssPropertyId id) => (uint)id < (uint)s_allowed.Length && s_allowed[(int)id];

    static bool[] Build()
    {
        var table = new bool[CssProperties.LonghandCount];
        for (int i = 0; i < table.Length; i++)
        {
            var name = CssProperties.All[i].Name;
            table[i] = name.StartsWith("font-", StringComparison.Ordinal) || name.StartsWith("animation-", StringComparison.Ordinal)
                       || name.StartsWith("transition-", StringComparison.Ordinal)
                       || name is "color" or "content" or "direction" or "white-space" or "text-wrap-mode" or "letter-spacing" or "word-spacing"
                           or "text-transform" or "text-shadow" or "line-height" or "-webkit-font-smoothing" or "-moz-osx-font-smoothing";
        }
        return table;
    }
}
