using System;
using System.Collections.Generic;

namespace AwAUI.Css.Values;

/// <summary>CSS Color 4 §6.2 的系统颜色关键字（不区分大小写；已弃用的关键字在解析时映射到其中之一）。</summary>
public enum CssSystemColor : byte
{
    Canvas,
    CanvasText,
    LinkText,
    VisitedText,
    ActiveText,
    ButtonFace,
    ButtonText,
    ButtonBorder,
    Field,
    FieldText,
    Highlight,
    HighlightText,
    SelectedItem,
    SelectedItemText,
    Mark,
    MarkText,
    GrayText,
    AccentColor,
    AccentColorText,
}

/// <summary>
/// 系统颜色的取值（CSS Color 4 §6.2）：按元素的 used color-scheme（浅色 / 深色）、环境的强制颜色模式
/// （<see cref="Media.MediaEnvironment.ForcedColors"/>）与平台强调色（<see cref="CssEnvironment.AccentColor"/>）选取；
/// 平台可经 <see cref="CssEnvironment.SetSystemColor"/> 覆盖单个颜色。
/// 默认值参照 Chromium（浅色 / 深色）与 Windows 高对比主题（强制颜色）。
/// 用到系统颜色的计算样式标记为 <see cref="ComputedStyleFlags.DependsOnEnvironment"/>：环境变化后（调用
/// <see cref="Cascade.StyleEngine.EnvironmentChanged"/>）需要重算。
/// </summary>
public static class CssSystemColors
{
    internal const int Count = (int)CssSystemColor.AccentColorText + 1;

    static readonly string[] s_names =
    {
        "canvas", "canvastext", "linktext", "visitedtext", "activetext", "buttonface", "buttontext", "buttonborder", "field", "fieldtext",
        "highlight", "highlighttext", "selecteditem", "selecteditemtext", "mark", "marktext", "graytext", "accentcolor", "accentcolortext",
    };

    // 0xRRGGBB，与 CssSystemColor 的顺序一一对应
    static readonly int[] s_light =
    {
        0xFFFFFF, 0x000000, 0x0000EE, 0x551A8B, 0xFF0000, 0xEFEFEF, 0x000000, 0x767676, 0xFFFFFF, 0x000000,
        0xB4D5FE, 0x000000, 0x0075FF, 0xFFFFFF, 0xFFFF00, 0x000000, 0x6D6D6D, 0x0075FF, 0xFFFFFF,
    };

    static readonly int[] s_dark =
    {
        0x121212, 0xFFFFFF, 0x9E9EFF, 0xD0ADF0, 0xFF9E9E, 0x6B6B6B, 0xFFFFFF, 0x6B6B6B, 0x3B3B3B, 0xFFFFFF,
        0x2C4E7A, 0xFFFFFF, 0x99C8FF, 0x3B3B3B, 0x665A00, 0xFFFFFF, 0x8E8E8E, 0x99C8FF, 0x000000,
    };

    // 强制颜色（高对比）：深色为 Windows「高对比度黑色」，浅色为「高对比度白色」
    static readonly int[] s_forcedDark =
    {
        0x000000, 0xFFFFFF, 0xFFFF00, 0xFFFF00, 0xFFFF00, 0x000000, 0xFFFFFF, 0xFFFFFF, 0x000000, 0xFFFFFF,
        0x1AEBFF, 0x000000, 0x1AEBFF, 0x000000, 0xFFFF00, 0x000000, 0x3FF23F, 0x1AEBFF, 0x000000,
    };

    static readonly int[] s_forcedLight =
    {
        0xFFFFFF, 0x000000, 0x00009F, 0x00009F, 0x00009F, 0xFFFFFF, 0x000000, 0x000000, 0xFFFFFF, 0x000000,
        0x37006E, 0xFFFFFF, 0x37006E, 0xFFFFFF, 0xFFFF00, 0x000000, 0x600000, 0x37006E, 0xFFFFFF,
    };

    /// <summary>关键字的规范（小写）写法。</summary>
    public static string NameOf(CssSystemColor color) => s_names[(int)color];

    /// <summary>识别系统颜色关键字（含 CSS Color 4 §6.2.1 中已弃用、映射到现有关键字的写法）。<paramref name="lowerName"/> 须为 ASCII 小写。</summary>
    internal static bool TryParse(string lowerName, out CssSystemColor color)
    {
        bool found = s_index.TryGetValue(lowerName, out int id);
        color = (CssSystemColor)id;
        return found;
    }

    static readonly Dictionary<string, int> s_index = BuildIndex();

    static Dictionary<string, int> BuildIndex()
    {
        // 和 CSS Color 4 §6.2.1 旧名共用一次查表。
        var index = new Dictionary<string, int>(Count + 23, StringComparer.Ordinal);
        for (int i = 0; i < s_names.Length; i++) index.Add(s_names[i], i);
        index.Add("activeborder", (int)CssSystemColor.ButtonBorder);
        index.Add("activecaption", (int)CssSystemColor.Canvas);
        index.Add("appworkspace", (int)CssSystemColor.Canvas);
        index.Add("background", (int)CssSystemColor.Canvas);
        index.Add("buttonhighlight", (int)CssSystemColor.ButtonFace);
        index.Add("buttonshadow", (int)CssSystemColor.ButtonFace);
        index.Add("captiontext", (int)CssSystemColor.CanvasText);
        index.Add("inactiveborder", (int)CssSystemColor.ButtonBorder);
        index.Add("inactivecaption", (int)CssSystemColor.Canvas);
        index.Add("inactivecaptiontext", (int)CssSystemColor.GrayText);
        index.Add("infobackground", (int)CssSystemColor.Canvas);
        index.Add("infotext", (int)CssSystemColor.CanvasText);
        index.Add("menu", (int)CssSystemColor.Canvas);
        index.Add("menutext", (int)CssSystemColor.CanvasText);
        index.Add("scrollbar", (int)CssSystemColor.Canvas);
        index.Add("threeddarkshadow", (int)CssSystemColor.ButtonBorder);
        index.Add("threedface", (int)CssSystemColor.ButtonFace);
        index.Add("threedhighlight", (int)CssSystemColor.ButtonBorder);
        index.Add("threedlightshadow", (int)CssSystemColor.ButtonBorder);
        index.Add("threedshadow", (int)CssSystemColor.ButtonBorder);
        index.Add("window", (int)CssSystemColor.Canvas);
        index.Add("windowframe", (int)CssSystemColor.ButtonBorder);
        index.Add("windowtext", (int)CssSystemColor.CanvasText);
        return index;
    }

    /// <summary>
    /// 系统颜色在给定环境与配色方案下的值：平台覆盖 &gt; 强制颜色调色板 &gt; 强调色（AccentColor、SelectedItem 及其文字色）&gt; 默认调色板。
    /// <paramref name="environment"/> 为 null 时取默认的浅色 / 深色调色板。
    /// </summary>
    public static Color Resolve(CssSystemColor color, bool dark, CssEnvironment? environment)
    {
        int i = (int)color;
        if (environment is not null)
        {
            if (environment.TryGetSystemColorOverride(color, dark, out var overridden)) return overridden;
            if (environment.Media.ForcedColors) return FromRgb((dark ? s_forcedDark : s_forcedLight)[i]);
            if (environment.AccentColor is { } accent)
            {
                switch (color)
                {
                    case CssSystemColor.AccentColor:
                    case CssSystemColor.SelectedItem:
                        return new Color(accent.R, accent.G, accent.B, 1);
                    case CssSystemColor.AccentColorText:
                    case CssSystemColor.SelectedItemText:
                        return ContrastText(accent);
                }
            }
        }
        return FromRgb((dark ? s_dark : s_light)[i]);
    }

    /// <summary>与背景色对比度更高的黑或白（按 WCAG 相对亮度）。</summary>
    static Color ContrastText(Color background)
    {
        double l = 0.2126 * Linear(background.R) + 0.7152 * Linear(background.G) + 0.0722 * Linear(background.B);
        // 与白色的对比度 (1.05)/(l+0.05) 与与黑色的对比度 (l+0.05)/0.05 相等处 l ≈ 0.179
        return l > 0.179 ? new Color(0, 0, 0) : new Color(1, 1, 1);

        static double Linear(float c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    static Color FromRgb(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);
}

/// <summary>颜色中的系统颜色关键字：在计算值阶段按元素的 used color-scheme 与环境选定（与 <c>light-dark()</c> 同一时机）。每个关键字一个实例。</summary>
internal sealed class CssSystemColorExpression : CssDeferredColor, IEquatable<CssSystemColorExpression>
{
    static readonly CssSystemColorExpression[] s_instances = Create();

    CssSystemColorExpression(CssSystemColor color) => Color = color;

    static CssSystemColorExpression[] Create()
    {
        var a = new CssSystemColorExpression[CssSystemColors.Count];
        for (int i = 0; i < a.Length; i++) a[i] = new CssSystemColorExpression((CssSystemColor)i);
        return a;
    }

    public static CssSystemColorExpression Of(CssSystemColor color) => s_instances[(int)color];

    public CssSystemColor Color { get; }

    public string Text => CssSystemColors.NameOf(Color);

    public bool Equals(CssSystemColorExpression? other) => ReferenceEquals(this, other);
    public override bool Equals(object? obj) => ReferenceEquals(this, obj);
    public override int GetHashCode() => 0x5C00 + (int)Color;
}

/// <summary>计算值阶段选定颜色分支所需的上下文：used color-scheme 与系统颜色的来源环境。</summary>
internal readonly struct ColorSchemeContext
{
    public ColorSchemeContext(bool dark, CssEnvironment? environment)
    {
        Dark = dark;
        Environment = environment;
    }

    public bool Dark { get; }

    /// <summary>系统颜色的来源；为 null 时取默认调色板。</summary>
    public CssEnvironment? Environment { get; }

    public WideColor System(CssSystemColor color) => WideColor.FromSrgb(CssSystemColors.Resolve(color, Dark, Environment));
}
