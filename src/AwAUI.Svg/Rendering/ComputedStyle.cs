using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Graphics;
using AwAUI.Svg.Model;
using AwAUI.Svg.Values;

namespace AwAUI.Svg.Rendering;

/// <summary>表示 SVG 画法为 <c>currentColor</c> 的标记值。</summary>
internal readonly struct CurrentColorPaint;

/// <summary>表示 SVG 画法为 <c>context-fill</c> 的标记值（用于 marker / use）。</summary>
internal readonly struct ContextFillPaint;

/// <summary>表示 SVG 画法为 <c>context-stroke</c> 的标记值（用于 marker / use）。</summary>
internal readonly struct ContextStrokePaint;

/// <summary>SVG <c>url(#id)</c> 的可选回退画法（零装箱自定义 C# 15 Union）：<c>default</c> 表示无回退（<c>none</c>）。</summary>
[Union]
internal readonly struct SvgPaintFallback
{
    const byte TagColor = 1;
    const byte TagCurrentColor = 2;

    readonly Color _color;
    readonly byte _tag;

    public SvgPaintFallback(Color color)
    {
        _tag = TagColor;
        _color = color;
    }

    public SvgPaintFallback(CurrentColorPaint _)
    {
        _tag = TagCurrentColor;
        _color = default;
    }

    public bool HasValue => _tag != 0;

    public object? Value => _tag switch
    {
        TagColor => _color,
        TagCurrentColor => default(CurrentColorPaint),
        _ => null,
    };

    public bool TryGetValue(out Color value)
    {
        if (_tag == TagColor) { value = _color; return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out CurrentColorPaint value)
    {
        value = default;
        return _tag == TagCurrentColor;
    }
}

/// <summary>SVG <c>url(#id)</c> 画法服务器引用及其可选回退。</summary>
internal readonly record struct UrlPaint(string Id, SvgPaintFallback Fallback = default);

/// <summary>
/// fill / stroke 的值（零装箱自定义 C# 15 Union）：<c>default</c>（<see cref="None"/>）表示 <c>none</c>，
/// 其余变体为 <see cref="Color"/>、<see cref="CurrentColorPaint"/> 或 <see cref="UrlPaint"/>。
/// </summary>
[Union]
internal readonly struct SvgPaint
{
    const byte TagColor = 1;
    const byte TagCurrentColor = 2;
    const byte TagUrl = 3;
    const byte TagUrlColorFallback = 4;
    const byte TagUrlCurrentColorFallback = 5;
    const byte TagContextFill = 6;
    const byte TagContextStroke = 7;

    readonly string? _url;
    readonly Color _color;
    readonly byte _tag;

    public SvgPaint(Color color)
    {
        _tag = TagColor;
        _url = null;
        _color = color;
    }

    public SvgPaint(CurrentColorPaint _)
    {
        _tag = TagCurrentColor;
        _url = null;
        _color = default;
    }

    public SvgPaint(ContextFillPaint _)
    {
        _tag = TagContextFill;
        _url = null;
        _color = default;
    }

    public SvgPaint(ContextStrokePaint _)
    {
        _tag = TagContextStroke;
        _url = null;
        _color = default;
    }

    public SvgPaint(UrlPaint url)
    {
        _url = url.Id;
        switch (url.Fallback)
        {
            case Color c:
                _tag = TagUrlColorFallback;
                _color = c;
                break;
            case CurrentColorPaint:
                _tag = TagUrlCurrentColorFallback;
                _color = default;
                break;
            default:
                _tag = TagUrl;
                _color = default;
                break;
        }
    }

    public static SvgPaint None => default;

    public bool HasValue => _tag != 0;

    public object? Value => _tag switch
    {
        TagColor => _color,
        TagCurrentColor => default(CurrentColorPaint),
        TagUrl => new UrlPaint(_url!),
        TagUrlColorFallback => new UrlPaint(_url!, _color),
        TagUrlCurrentColorFallback => new UrlPaint(_url!, default(CurrentColorPaint)),
        TagContextFill => default(ContextFillPaint),
        TagContextStroke => default(ContextStrokePaint),
        _ => null,
    };

    public bool TryGetValue(out ContextFillPaint value)
    {
        value = default;
        return _tag == TagContextFill;
    }

    public bool TryGetValue(out ContextStrokePaint value)
    {
        value = default;
        return _tag == TagContextStroke;
    }

    public bool TryGetValue(out Color value)
    {
        if (_tag == TagColor) { value = _color; return true; }
        value = default;
        return false;
    }

    public bool TryGetValue(out CurrentColorPaint value)
    {
        value = default;
        return _tag == TagCurrentColor;
    }

    public bool TryGetValue(out UrlPaint value)
    {
        switch (_tag)
        {
            case TagUrl:
                value = new UrlPaint(_url!);
                return true;
            case TagUrlColorFallback:
                value = new UrlPaint(_url!, _color);
                return true;
            case TagUrlCurrentColorFallback:
                value = new UrlPaint(_url!, default(CurrentColorPaint));
                return true;
            default:
                value = default;
                return false;
        }
    }

    public static bool TryParse(string text, out SvgPaint paint)
    {
        paint = None;
        var s = text.Trim();
        if (s.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            if (!SvgRef.TryParseUrl(s, out var id, out int end)) return false;
            var rest = s.Substring(end).Trim();
            if (rest.Length == 0) { paint = new UrlPaint(id); return true; }
            if (!TryParseFallback(rest, out var fallback)) return false;
            paint = new UrlPaint(id, fallback);
            return true;
        }
        if (s.Equals("context-fill", StringComparison.OrdinalIgnoreCase)) { paint = default(ContextFillPaint); return true; }
        if (s.Equals("context-stroke", StringComparison.OrdinalIgnoreCase)) { paint = default(ContextStrokePaint); return true; }
        if (!TryParseFallback(s, out var simple)) return false;
        paint = simple switch
        {
            Color c => c,
            CurrentColorPaint => default(CurrentColorPaint),
            _ => None,
        };
        return true;
    }

    static bool TryParseFallback(string s, out SvgPaintFallback fallback)
    {
        fallback = default;
        if (s.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        if (s.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) { fallback = default(CurrentColorPaint); return true; }
        // context-fill / context-stroke 只对 marker 与 use 有意义，此处按 none 处理
        if (s.Equals("context-fill", StringComparison.OrdinalIgnoreCase) || s.Equals("context-stroke", StringComparison.OrdinalIgnoreCase))
            return true;
        if (SvgColor.TryParse(s, out var c)) { fallback = c; return true; }
        return false;
    }
}

/// <summary>url(#id) 与 "#id" 引用的解析。外部文件引用不支持。</summary>
internal static class SvgRef
{
    /// <summary>解析 url(#id)、url('#id')、url("#id")。<paramref name="end"/> 为 ')' 之后的位置。</summary>
    public static bool TryParseUrl(string s, out string id, out int end)
    {
        id = string.Empty;
        end = 0;
        if (!s.StartsWith("url(", StringComparison.OrdinalIgnoreCase)) return false;
        int close = s.IndexOf(')', 4);
        if (close < 0) return false;
        var inner = s.Substring(4, close - 4).Trim();
        if (inner.Length >= 2 && (inner[0] == '"' || inner[0] == '\'') && inner[inner.Length - 1] == inner[0])
            inner = inner.Substring(1, inner.Length - 2).Trim();
        end = close + 1;
        if (inner.Length < 2 || inner[0] != '#') return false;
        id = inner.Substring(1);
        return true;
    }

    /// <summary>href 属性形式的 "#id"。</summary>
    public static string? FragmentId(string? href)
    {
        if (href == null) return null;
        var s = href.Trim();
        return s.Length >= 2 && s[0] == '#' ? s.Substring(1) : null;
    }
}

/// <summary>
/// 计算样式。可继承属性从父样式复制，其余取初始值；然后应用元素的已声明值。
/// 不可变使用：计算完成后不再修改，可被多个子元素共享为父样式。
/// </summary>
internal sealed class ComputedStyle
{
    // 可继承
    public SvgPaint Fill = Color.Black;
    public float FillOpacity = 1;
    public FillRule FillRule = FillRule.NonZero;
    public SvgPaint Stroke = SvgPaint.None;
    public float StrokeWidth = 1;
    public float StrokeOpacity = 1;
    public StrokeCap StrokeCap = StrokeCap.Butt;
    public StrokeJoin StrokeJoin = StrokeJoin.Miter;
    public float StrokeMiterLimit = 4;
    public float[]? StrokeDashes;
    public float StrokeDashOffset;
    /// <summary>color 属性；null 表示沿用调用方提供的 currentColor。</summary>
    public Color? CurrentColor;
    public bool Visible = true;
    public FillRule ClipRule = FillRule.NonZero;
    public float FontSize = 16;
    public string FontFamily = "sans-serif";
    public int FontWeight = 400;
    public SvgFontStyle FontStyle = SvgFontStyle.Normal;
    public SvgTextAnchor TextAnchor = SvgTextAnchor.Start;
    public SvgDominantBaseline DominantBaseline = SvgDominantBaseline.Auto;
    public float LetterSpacing;
    public SvgTextDecoration TextDecoration = SvgTextDecoration.None;
    public string? MarkerStart;
    public string? MarkerMid;
    public string? MarkerEnd;
    public bool StrokeFirst;
    public bool AntiAlias = true;
    /// <summary>image-rendering 为 pixelated / crisp-edges / optimizeSpeed：&lt;image&gt; 用最近邻采样。</summary>
    public bool PixelatedImages;

    // 不可继承
    public float Opacity = 1;
    public bool DisplayNone;
    public bool OverflowVisible;
    public string? ClipPath;
    public bool StopColorIsCurrent;
    public Color StopColor = Color.Black;
    public float StopOpacity = 1;
    public bool FloodColorIsCurrent;
    public Color FloodColor = Color.Black;
    public float FloodOpacity = 1;
    public string? Mask;
    public string? Filter;

    public bool HasMarkers => MarkerStart != null || MarkerMid != null || MarkerEnd != null;

    public static ComputedStyle Initial { get; } = new();

    ComputedStyle InheritFrom()
    {
        return new ComputedStyle
        {
            Fill = Fill, FillOpacity = FillOpacity, FillRule = FillRule,
            Stroke = Stroke, StrokeWidth = StrokeWidth, StrokeOpacity = StrokeOpacity,
            StrokeCap = StrokeCap, StrokeJoin = StrokeJoin, StrokeMiterLimit = StrokeMiterLimit,
            StrokeDashes = StrokeDashes, StrokeDashOffset = StrokeDashOffset,
            CurrentColor = CurrentColor, Visible = Visible, ClipRule = ClipRule, FontSize = FontSize,
            FontFamily = FontFamily, FontWeight = FontWeight, FontStyle = FontStyle,
            TextAnchor = TextAnchor, DominantBaseline = DominantBaseline, LetterSpacing = LetterSpacing,
            TextDecoration = TextDecoration,
            MarkerStart = MarkerStart, MarkerMid = MarkerMid, MarkerEnd = MarkerEnd,
            StrokeFirst = StrokeFirst, AntiAlias = AntiAlias, PixelatedImages = PixelatedImages,
        };
    }

    /// <summary>计算 <paramref name="node"/> 的样式。<paramref name="viewport"/> 用于百分比长度。</summary>
    public static ComputedStyle Compute(ComputedStyle parent, SvgNode node, Size viewport, DiagnosticBag? diag)
    {
        var s = parent.InheritFrom();
        var decl = node.Style;
        if (decl == null) return s;

        // font-size 先算：其他属性的 em 依赖它
        if (decl[SvgProperty.FontSize] is { } fs) s.ApplyFontSize(fs, parent, viewport, node, diag);
        for (int i = 0; i < SvgProperties.Count; i++)
        {
            var p = (SvgProperty)i;
            if (p == SvgProperty.FontSize) continue;
            var v = decl[p];
            if (v == null) continue;
            var key = Keyword(v);
            if (key == "inherit" || key == "unset" && SvgProperties.IsInherited(p))
            {
                s.CopyFrom(parent, p);
                continue;
            }
            if (key == "initial" || key == "unset")
            {
                s.CopyFrom(Initial, p);
                continue;
            }
            if (!s.Apply(p, v, viewport))
                diag?.Add(SvgDiagnosticCode.InvalidValue, $"Invalid value '{Truncate(v)}' for property '{Name(p)}' was ignored.", node.Offset);
        }
        return s;
    }

    static string Truncate(string s) => s.Length > 40 ? s.Substring(0, 40) + "…" : s;

    static string Name(SvgProperty p) => SvgProperties.NameOf(p);

    static string Keyword(string v)
    {
        var t = v.Trim();
        return t.Length <= 8 ? t.ToLowerInvariant() : string.Empty;
    }

    void ApplyFontSize(string v, ComputedStyle parent, Size viewport, SvgNode node, DiagnosticBag? diag)
    {
        var key = Keyword(v);
        if (key is "inherit" or "unset") { FontSize = parent.FontSize; return; }
        if (key == "initial") { FontSize = 16; return; }
        if (SvgLength.TryParse(v, out var len) && len.Value >= 0)
        {
            FontSize = len.Unit == SvgUnit.Percent ? parent.FontSize * len.Value / 100f : len.Resolve(viewport, LengthAxis.Other, parent.FontSize);
            return;
        }
        diag?.Add(SvgDiagnosticCode.InvalidValue, $"Invalid font-size '{Truncate(v)}' was ignored.", node.Offset);
    }

    void CopyFrom(ComputedStyle o, SvgProperty p)
    {
        switch (p)
        {
            case SvgProperty.Fill: Fill = o.Fill; break;
            case SvgProperty.FillOpacity: FillOpacity = o.FillOpacity; break;
            case SvgProperty.FillRule: FillRule = o.FillRule; break;
            case SvgProperty.Stroke: Stroke = o.Stroke; break;
            case SvgProperty.StrokeWidth: StrokeWidth = o.StrokeWidth; break;
            case SvgProperty.StrokeOpacity: StrokeOpacity = o.StrokeOpacity; break;
            case SvgProperty.StrokeLinecap: StrokeCap = o.StrokeCap; break;
            case SvgProperty.StrokeLinejoin: StrokeJoin = o.StrokeJoin; break;
            case SvgProperty.StrokeMiterlimit: StrokeMiterLimit = o.StrokeMiterLimit; break;
            case SvgProperty.StrokeDasharray: StrokeDashes = o.StrokeDashes; break;
            case SvgProperty.StrokeDashoffset: StrokeDashOffset = o.StrokeDashOffset; break;
            case SvgProperty.Opacity: Opacity = o.Opacity; break;
            case SvgProperty.Color: CurrentColor = o.CurrentColor; break;
            case SvgProperty.Display: DisplayNone = o.DisplayNone; break;
            case SvgProperty.Visibility: Visible = o.Visible; break;
            case SvgProperty.Overflow: OverflowVisible = o.OverflowVisible; break;
            case SvgProperty.ClipPath: ClipPath = o.ClipPath; break;
            case SvgProperty.ClipRule: ClipRule = o.ClipRule; break;
            case SvgProperty.StopColor: StopColor = o.StopColor; StopColorIsCurrent = o.StopColorIsCurrent; break;
            case SvgProperty.StopOpacity: StopOpacity = o.StopOpacity; break;
            case SvgProperty.FloodColor: FloodColor = o.FloodColor; FloodColorIsCurrent = o.FloodColorIsCurrent; break;
            case SvgProperty.FloodOpacity: FloodOpacity = o.FloodOpacity; break;
            case SvgProperty.PaintOrder: StrokeFirst = o.StrokeFirst; break;
            case SvgProperty.ShapeRendering: AntiAlias = o.AntiAlias; break;
            case SvgProperty.ImageRendering: PixelatedImages = o.PixelatedImages; break;
            case SvgProperty.Mask: Mask = o.Mask; break;
            case SvgProperty.Filter: Filter = o.Filter; break;
            case SvgProperty.FontFamily: FontFamily = o.FontFamily; break;
            case SvgProperty.FontWeight: FontWeight = o.FontWeight; break;
            case SvgProperty.FontStyle: FontStyle = o.FontStyle; break;
            case SvgProperty.TextAnchor: TextAnchor = o.TextAnchor; break;
            case SvgProperty.DominantBaseline: DominantBaseline = o.DominantBaseline; break;
            case SvgProperty.LetterSpacing: LetterSpacing = o.LetterSpacing; break;
            case SvgProperty.TextDecoration: TextDecoration = o.TextDecoration; break;
            case SvgProperty.MarkerStart: MarkerStart = o.MarkerStart; break;
            case SvgProperty.MarkerMid: MarkerMid = o.MarkerMid; break;
            case SvgProperty.MarkerEnd: MarkerEnd = o.MarkerEnd; break;
            case SvgProperty.Marker:
                MarkerStart = o.MarkerStart;
                MarkerMid = o.MarkerMid;
                MarkerEnd = o.MarkerEnd;
                break;
        }
    }

    /// <summary>
    /// 声明在语法上是否有效（CSS 关键字 inherit / initial / unset 总是有效）。CSS 声明（&lt;style&gt; 与 style=""）
    /// 在层叠前就要丢弃无效值，否则一条写错的规则会盖掉有效的表现属性。
    /// </summary>
    public static bool IsValidDeclaration(SvgProperty p, string value)
    {
        var key = Keyword(value);
        if (key is "inherit" or "initial" or "unset") return true;
        if (p == SvgProperty.FontSize) return SvgLength.TryParse(value, out var len) && len.Value >= 0;
        return new ComputedStyle().Apply(p, value, default);
    }

    /// <summary>应用一个已声明值；值无效时返回 false（保持继承值或初始值）。</summary>
    bool Apply(SvgProperty p, string raw, Size viewport)
    {
        var v = raw.Trim();
        switch (p)
        {
            case SvgProperty.Fill:
                if (!SvgPaint.TryParse(v, out var fill)) return false;
                Fill = fill;
                return true;
            case SvgProperty.Stroke:
                if (!SvgPaint.TryParse(v, out var stroke)) return false;
                Stroke = stroke;
                return true;
            case SvgProperty.FillOpacity: return TryOpacity(v, ref FillOpacity);
            case SvgProperty.StrokeOpacity: return TryOpacity(v, ref StrokeOpacity);
            case SvgProperty.Opacity: return TryOpacity(v, ref Opacity);
            case SvgProperty.StopOpacity: return TryOpacity(v, ref StopOpacity);
            case SvgProperty.FloodOpacity: return TryOpacity(v, ref FloodOpacity);
            case SvgProperty.FillRule: return TryFillRule(v, ref FillRule);
            case SvgProperty.ClipRule: return TryFillRule(v, ref ClipRule);
            case SvgProperty.StrokeWidth:
            {
                if (!SvgLength.TryParse(v, out var len) || len.Value < 0) return false;
                StrokeWidth = len.Resolve(viewport, LengthAxis.Other, FontSize);
                return true;
            }
            case SvgProperty.StrokeLinecap:
                switch (v.ToLowerInvariant())
                {
                    case "butt": StrokeCap = StrokeCap.Butt; return true;
                    case "round": StrokeCap = StrokeCap.Round; return true;
                    case "square": StrokeCap = StrokeCap.Square; return true;
                    default: return false;
                }
            case SvgProperty.StrokeLinejoin:
                switch (v.ToLowerInvariant())
                {
                    case "miter": case "miter-clip": case "arcs": StrokeJoin = StrokeJoin.Miter; return true;
                    case "round": StrokeJoin = StrokeJoin.Round; return true;
                    case "bevel": StrokeJoin = StrokeJoin.Bevel; return true;
                    default: return false;
                }
            case SvgProperty.StrokeMiterlimit:
                if (!SvgNumber.TryParse(v, out float ml) || ml < 1) return false;
                StrokeMiterLimit = ml;
                return true;
            case SvgProperty.StrokeDasharray: return TryDashArray(v, viewport);
            case SvgProperty.StrokeDashoffset:
            {
                if (!SvgLength.TryParse(v, out var len)) return false;
                StrokeDashOffset = len.Resolve(viewport, LengthAxis.Other, FontSize);
                return true;
            }
            case SvgProperty.Color:
                if (v.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) return true; // 等同于 inherit
                if (!SvgColor.TryParse(v, out var color)) return false;
                CurrentColor = color;
                return true;
            case SvgProperty.Display:
                DisplayNone = v.Equals("none", StringComparison.OrdinalIgnoreCase);
                return true;
            case SvgProperty.Visibility:
                switch (v.ToLowerInvariant())
                {
                    case "visible": Visible = true; return true;
                    case "hidden": case "collapse": Visible = false; return true;
                    default: return false;
                }
            case SvgProperty.Overflow:
                switch (v.ToLowerInvariant())
                {
                    case "visible": case "auto": OverflowVisible = true; return true;
                    case "hidden": case "scroll": case "clip": OverflowVisible = false; return true;
                    default: return false;
                }
            case SvgProperty.ClipPath:
                ClipPath = v.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : v;
                return true;
            case SvgProperty.StopColor:
                if (v.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) { StopColorIsCurrent = true; return true; }
                if (!SvgColor.TryParse(v, out var sc)) return false;
                StopColor = sc;
                StopColorIsCurrent = false;
                return true;
            case SvgProperty.FloodColor:
                if (v.Equals("currentColor", StringComparison.OrdinalIgnoreCase)) { FloodColorIsCurrent = true; return true; }
                if (!SvgColor.TryParse(v, out var fc)) return false;
                FloodColor = fc;
                FloodColorIsCurrent = false;
                return true;
            case SvgProperty.PaintOrder:
            {
                var t = v.ToLowerInvariant();
                if (t == "normal") { StrokeFirst = false; return true; }
                var parts = t.Split(new[] { ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0 || parts.Length > 3) return false;
                foreach (var part in parts) if (part is not ("fill" or "stroke" or "markers")) return false;
                int fi = Array.IndexOf(parts, "fill"), si = Array.IndexOf(parts, "stroke");
                // 省略的关键字按 fill → stroke → markers 的默认顺序补在后面
                StrokeFirst = si >= 0 && (fi < 0 || si < fi);
                return true;
            }
            case SvgProperty.ShapeRendering:
                switch (v.ToLowerInvariant())
                {
                    case "auto": case "geometricprecision": AntiAlias = true; return true;
                    case "crispedges": case "optimizespeed": AntiAlias = false; return true;
                    default: return false;
                }
            case SvgProperty.ImageRendering:
                switch (v.ToLowerInvariant())
                {
                    case "auto": case "optimizequality": case "smooth": case "high-quality": PixelatedImages = false; return true;
                    case "pixelated": case "crisp-edges": case "optimizespeed": PixelatedImages = true; return true;
                    default: return false;
                }
            case SvgProperty.Mask:
                Mask = v.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : v;
                return true;
            case SvgProperty.Filter:
                Filter = v.Equals("none", StringComparison.OrdinalIgnoreCase) ? null : v;
                return true;
            case SvgProperty.FontFamily:
                if (v.Length == 0) return false;
                FontFamily = v;
                return true;
            case SvgProperty.FontWeight:
                return TryFontWeight(v, ref FontWeight);
            case SvgProperty.FontStyle:
                switch (v.ToLowerInvariant())
                {
                    case "normal": FontStyle = SvgFontStyle.Normal; return true;
                    case "italic": FontStyle = SvgFontStyle.Italic; return true;
                    case "oblique": FontStyle = SvgFontStyle.Oblique; return true;
                    default: return false;
                }
            case SvgProperty.TextAnchor:
                switch (v.ToLowerInvariant())
                {
                    case "start": TextAnchor = SvgTextAnchor.Start; return true;
                    case "middle": TextAnchor = SvgTextAnchor.Middle; return true;
                    case "end": TextAnchor = SvgTextAnchor.End; return true;
                    default: return false;
                }
            case SvgProperty.DominantBaseline:
                switch (v.ToLowerInvariant())
                {
                    case "auto": DominantBaseline = SvgDominantBaseline.Auto; return true;
                    case "alphabetic": DominantBaseline = SvgDominantBaseline.Alphabetic; return true;
                    case "middle": DominantBaseline = SvgDominantBaseline.Middle; return true;
                    case "central": DominantBaseline = SvgDominantBaseline.Central; return true;
                    case "hanging": DominantBaseline = SvgDominantBaseline.Hanging; return true;
                    case "text-top": case "text-before-edge": DominantBaseline = SvgDominantBaseline.TextTop; return true;
                    case "text-bottom": case "text-after-edge": case "ideographic": DominantBaseline = SvgDominantBaseline.TextBottom; return true;
                    case "mathematical": DominantBaseline = SvgDominantBaseline.Mathematical; return true;
                    default: return false;
                }
            case SvgProperty.LetterSpacing:
                if (v.Equals("normal", StringComparison.OrdinalIgnoreCase)) { LetterSpacing = 0; return true; }
                if (!SvgLength.TryParse(v, out var ls)) return false;
                LetterSpacing = ls.Resolve(viewport, LengthAxis.X, FontSize);
                return true;
            case SvgProperty.TextDecoration:
                return TryTextDecoration(v, ref TextDecoration);
            case SvgProperty.MarkerStart:
                return TryMarkerRef(v, out MarkerStart);
            case SvgProperty.MarkerMid:
                return TryMarkerRef(v, out MarkerMid);
            case SvgProperty.MarkerEnd:
                return TryMarkerRef(v, out MarkerEnd);
            case SvgProperty.Marker:
                if (!TryMarkerRef(v, out var mref)) return false;
                MarkerStart = MarkerMid = MarkerEnd = mref;
                return true;
        }
        return false;
    }

    static bool TryMarkerRef(string v, out string? markerId)
    {
        markerId = null;
        if (v.Equals("none", StringComparison.OrdinalIgnoreCase)) return true;
        if (SvgRef.TryParseUrl(v, out var id, out int end) && end == v.Length)
        {
            markerId = id;
            return true;
        }
        return false;
    }

    static bool TryFontWeight(string v, ref int target)
    {
        switch (v.ToLowerInvariant())
        {
            case "normal": target = 400; return true;
            case "bold": target = 700; return true;
            case "bolder": target = Math.Min(900, target + 200); return true;
            case "lighter": target = Math.Max(100, target - 200); return true;
        }
        if (SvgNumber.TryParse(v, out float n) && n >= 1 && n <= 1000)
        {
            target = (int)Math.Round(n);
            return true;
        }
        return false;
    }

    static bool TryTextDecoration(string v, ref SvgTextDecoration target)
    {
        var lower = v.ToLowerInvariant();
        if (lower == "none") { target = SvgTextDecoration.None; return true; }
        SvgTextDecoration dec = SvgTextDecoration.None;
        foreach (var part in lower.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            switch (part)
            {
                case "underline": dec |= SvgTextDecoration.Underline; break;
                case "line-through": dec |= SvgTextDecoration.LineThrough; break;
                case "overline": dec |= SvgTextDecoration.Overline; break;
                default: return false;
            }
        }
        if (dec == SvgTextDecoration.None) return false;
        target = dec;
        return true;
    }

    static bool TryOpacity(string v, ref float target)
    {
        if (!SvgNumber.TryParseNumberOrPercent(v, out float o)) return false;
        target = o < 0 ? 0 : o > 1 ? 1 : o;
        return true;
    }

    static bool TryFillRule(string v, ref FillRule target)
    {
        if (v.Equals("nonzero", StringComparison.OrdinalIgnoreCase)) { target = FillRule.NonZero; return true; }
        if (v.Equals("evenodd", StringComparison.OrdinalIgnoreCase)) { target = FillRule.EvenOdd; return true; }
        return false;
    }

    bool TryDashArray(string v, Size viewport)
    {
        if (v.Equals("none", StringComparison.OrdinalIgnoreCase)) { StrokeDashes = null; return true; }
        var s = v.AsSpan();
        int pos = 0;
        var list = new List<float>();
        SvgNumber.SkipWsp(s, ref pos);
        while (pos < s.Length)
        {
            if (list.Count >= 1024) return false;
            if (!SvgLength.TryScan(s, ref pos, out var len) || len.Value < 0) return false;
            list.Add(len.Resolve(viewport, LengthAxis.Other, FontSize));
            bool comma = SvgNumber.SkipCommaWsp(s, ref pos);
            if (comma && pos >= s.Length) return false;
        }
        if (list.Count == 0) return false;
        double sum = 0;
        foreach (var d in list) sum += d;
        StrokeDashes = sum > 0 ? list.ToArray() : null; // 全为 0 时按实线
        return true;
    }
}
