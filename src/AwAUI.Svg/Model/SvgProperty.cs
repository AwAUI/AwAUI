using System;
using System.Collections.Generic;

namespace AwAUI.Svg.Model;

/// <summary>支持的样式属性（既可作表现属性，也可写在 style="" 与 &lt;style&gt; 中）。</summary>
internal enum SvgProperty : byte
{
    Fill, FillOpacity, FillRule,
    Stroke, StrokeWidth, StrokeOpacity, StrokeLinecap, StrokeLinejoin, StrokeMiterlimit, StrokeDasharray, StrokeDashoffset,
    Opacity, Color, Display, Visibility, Overflow,
    ClipPath, ClipRule, StopColor, StopOpacity, FloodColor, FloodOpacity, FontSize, FontFamily, FontWeight, FontStyle,
    TextAnchor, DominantBaseline, LetterSpacing, TextDecoration,
    PaintOrder, ShapeRendering, ImageRendering,
    MarkerStart, MarkerMid, MarkerEnd, Marker,
    Filter,
    // 只为诊断而识别（不支持）
    Mask,
}

internal static class SvgProperties
{
    public const int Count = (int)SvgProperty.Mask + 1;

    // 与 SvgProperty 的值顺序一致，前向和反向查询共享同一份名字。
    static readonly string[] Names =
    [
        "fill", "fill-opacity", "fill-rule", "stroke", "stroke-width",
        "stroke-opacity", "stroke-linecap", "stroke-linejoin", "stroke-miterlimit", "stroke-dasharray",
        "stroke-dashoffset", "opacity", "color", "display", "visibility",
        "overflow", "clip-path", "clip-rule", "stop-color", "stop-opacity",
        "flood-color", "flood-opacity", "font-size", "font-family", "font-weight", "font-style",
        "text-anchor", "dominant-baseline", "letter-spacing", "text-decoration", "paint-order",
        "shape-rendering", "image-rendering", "marker-start", "marker-mid", "marker-end",
        "marker", "filter", "mask",
    ];
    static readonly Dictionary<string, int> ByName = BuildIndex();

    static Dictionary<string, int> BuildIndex()
    {
        var index = new Dictionary<string, int>(Count, StringComparer.Ordinal);
        for (int i = 0; i < Names.Length; i++) index.Add(Names[i], i);
        return index;
    }

    public static bool TryGet(string name, out SvgProperty property)
    {
        bool found = ByName.TryGetValue(name, out int id);
        property = (SvgProperty)id;
        return found;
    }

    public static string NameOf(SvgProperty p) => Names[(int)p];

    /// <summary>可继承的属性（SVG 2 属性索引）。</summary>
    public static bool IsInherited(SvgProperty p) => p switch
    {
        SvgProperty.Opacity or SvgProperty.Display or SvgProperty.Overflow or SvgProperty.ClipPath or
        SvgProperty.StopColor or SvgProperty.StopOpacity or SvgProperty.FloodColor or SvgProperty.FloodOpacity or
        SvgProperty.Mask or SvgProperty.Filter => false,
        _ => true,
    };
}

/// <summary>一个元素上的已声明值（层叠后的胜出者）。</summary>
internal sealed class DeclaredStyle
{
    readonly string?[] _values = new string?[SvgProperties.Count];

    public string? this[SvgProperty p] => _values[(int)p];

    public void Set(SvgProperty p, string value) => _values[(int)p] = value;

    public bool IsEmpty
    {
        get
        {
            foreach (var v in _values) if (v != null) return false;
            return true;
        }
    }
}
