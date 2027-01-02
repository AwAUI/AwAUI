using System;
using System.Collections.Generic;
using AwAUI.Graphics;
using AwAUI.Svg.Model;
using AwAUI.Svg.Values;

namespace AwAUI.Svg.Rendering;

/// <summary>已解析的节点滤镜：静态 <see cref="Filter"/>，或依赖调用方 <c>currentColor</c> 的动态工厂。</summary>
internal readonly struct ResolvedFilter
{
    public ResolvedFilter(Filter? staticFilter, Func<Color, Filter>? dynamicFilter)
    {
        StaticFilter = staticFilter;
        DynamicFilter = dynamicFilter;
    }

    /// <summary>静态滤镜；动态滤镜时亦保存一份预览滤镜（用于保守包围盒外扩计算）。</summary>
    public Filter? StaticFilter { get; }

    /// <summary>依赖调用方 <c>currentColor</c> 时非空。</summary>
    public Func<Color, Filter>? DynamicFilter { get; }
}

/// <summary>
/// 将 SVG <c>filter</c> 属性（<c>url(#id)</c> 与 CSS 滤镜函数列表）及 <c>&lt;filter&gt;</c> 图元图编译为
/// <see cref="AwAUI.Graphics.Filter"/>。
/// <para>
/// 支持：
/// <list type="bullet">
///   <item>CSS 滤镜函数：<c>drop-shadow()</c>、<c>blur()</c>、<c>brightness()</c>、<c>contrast()</c>、
///   <c>grayscale()</c>、<c>sepia()</c>、<c>saturate()</c>、<c>hue-rotate()</c>、<c>invert()</c>、<c>opacity()</c> 与 <c>url(#id)</c> 混排。</item>
///   <item>SVG 滤镜原语：<c>feDropShadow</c>、<c>feGaussianBlur</c>、<c>feOffset</c>、<c>feColorMatrix</c>、
///   <c>feFlood</c>、<c>feBlend</c>、<c>feComposite</c>、<c>feMerge</c> / <c>feMergeNode</c>。</item>
///   <item>Figma / Fluent UI / Sketch 单层与多层投影链（<c>feFlood(0)</c> → <c>hardAlpha</c> → <c>feOffset</c> →
///   <c>feGaussianBlur</c> → 可选 <c>feComposite(out)</c> → <c>feColorMatrix</c> 或 <c>feFlood + feComposite(in)</c> →
///   <c>feBlend</c> / <c>feMerge</c>）。</item>
/// </list>
/// 每个 <c>&lt;filter&gt;</c> 元素只编译一次并缓存，防止重复引用造成超线性开销。
/// </para>
/// </summary>
internal sealed class SvgFilterCompiler
{
    const int MaxFilterPrimitives = 128;
    const int MaxFilterOperations = 32;
    const int MaxHrefDepth = 16;

    static readonly float[] IdentityMatrix =
    [
        1, 0, 0, 0, 0,
        0, 1, 0, 0, 0,
        0, 0, 1, 0, 0,
        0, 0, 0, 1, 0,
    ];

    static readonly float[] LuminanceToAlphaMatrix =
    [
        0, 0, 0, 0, 0,
        0, 0, 0, 0, 0,
        0, 0, 0, 0, 0,
        0.2125f, 0.7154f, 0.0721f, 0, 0,
    ];

    readonly Dictionary<string, SvgNode> _ids;
    readonly Func<SvgNode, ComputedStyle> _originalStyle;
    readonly Action<SvgDiagnosticCode, string, SvgNode> _report;
    readonly Action<SvgDiagnosticCode, string, SvgNode> _reportOnce;
    readonly Dictionary<SvgNode, FilterTemplate> _cache = new();

    public SvgFilterCompiler(
        Dictionary<string, SvgNode> ids,
        Func<SvgNode, ComputedStyle> originalStyle,
        Action<SvgDiagnosticCode, string, SvgNode> report,
        Action<SvgDiagnosticCode, string, SvgNode> reportOnce)
    {
        _ids = ids;
        _originalStyle = originalStyle;
        _report = report;
        _reportOnce = reportOnce;
    }

    // ---------------------------------------------------------------- 入口：解析 filter 属性

    public ResolvedFilter Resolve(string rawFilter, ComputedStyle elementStyle, Size viewport, Rect localBBox, SvgNode elementNode)
    {
        var s = rawFilter.AsSpan().Trim();
        if (s.Length == 0 || SvgColor.EqualsIgnoreCase(s, "none")) return default;

        var ops = new List<ResolvedOp>();
        int pos = 0;
        while (pos < s.Length)
        {
            SvgNumber.SkipWsp(s, ref pos);
            if (pos >= s.Length) break;

            int nameStart = pos;
            while (pos < s.Length && (s[pos] is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '-')) pos++;
            if (pos == nameStart || pos >= s.Length || s[pos] != '(')
            {
                _report(SvgDiagnosticCode.InvalidValue, "Invalid filter value '" + Truncate(rawFilter) + "' was ignored.", elementNode);
                return default;
            }
            var funcName = s.Slice(nameStart, pos - nameStart);
            pos++; // '('
            int argStart = pos;
            int depth = 1;
            while (pos < s.Length && depth > 0)
            {
                char c = s[pos];
                if (c is '"' or '\'')
                {
                    pos++;
                    while (pos < s.Length && s[pos] != c) pos++;
                    if (pos < s.Length) pos++;
                    continue;
                }
                if (c == '(') depth++;
                else if (c == ')') depth--;
                pos++;
            }
            if (depth != 0)
            {
                _report(SvgDiagnosticCode.InvalidValue, "Invalid filter value '" + Truncate(rawFilter) + "' was ignored.", elementNode);
                return default;
            }
            var args = s.Slice(argStart, pos - argStart - 1);

            if (!ParseFilterFunction(funcName, args, elementStyle, viewport, localBBox, elementNode, ops))
                return default;
        }

        if (ops.Count == 0) return default;
        if (ops.Count > MaxFilterOperations)
        {
            _reportOnce(SvgDiagnosticCode.LimitExceeded, $"Filter chains longer than {MaxFilterOperations} operations were truncated.", elementNode);
            ops.RemoveRange(MaxFilterOperations, ops.Count - MaxFilterOperations);
        }

        bool dynamic = false;
        foreach (var op in ops) if (op.UsesCurrentColor) { dynamic = true; break; }

        if (!dynamic)
            return new ResolvedFilter(Materialize(ops, Color.Black), null);

        var list = ops.ToArray();
        return new ResolvedFilter(Materialize(list, Color.Black), cc => Materialize(list, cc));
    }

    bool ParseFilterFunction(
        ReadOnlySpan<char> funcName,
        ReadOnlySpan<char> args,
        ComputedStyle elementStyle,
        Size viewport,
        Rect localBBox,
        SvgNode elementNode,
        List<ResolvedOp> ops)
    {
        if (SvgColor.EqualsIgnoreCase(funcName, "url"))
        {
            var inner = args.Trim();
            if (inner.Length >= 2 && (inner[0] == '"' || inner[0] == '\'') && inner[inner.Length - 1] == inner[0])
                inner = inner.Slice(1, inner.Length - 2).Trim();
            if (inner.Length < 2 || inner[0] != '#')
            {
                _reportOnce(SvgDiagnosticCode.UnsupportedFeature, "Only local url(#id) filter references are supported; the filter was ignored.", elementNode);
                return false;
            }
            var id = inner.Slice(1).ToString();
            if (!_ids.TryGetValue(id, out var filterNode) || filterNode.Kind != SvgElementKind.Filter)
            {
                _report(SvgDiagnosticCode.MissingReference, "Filter reference '#" + Truncate(id) + "' was not found.", elementNode);
                return false;
            }
            var template = CompileFilterElement(filterNode);
            if (!template.IsSupported)
                return false;
            if (template.Ops.Length == 0)
                return true;

            float scaleX = template.PrimitiveUnitsObb ? Math.Max(0f, localBBox.Width) : 1f;
            float scaleY = template.PrimitiveUnitsObb ? Math.Max(0f, localBBox.Height) : 1f;
            foreach (var op in template.Ops)
            {
                if (ops.Count >= MaxFilterOperations)
                {
                    _reportOnce(SvgDiagnosticCode.LimitExceeded, $"Filter chains longer than {MaxFilterOperations} operations were truncated.", elementNode);
                    break;
                }
                ops.Add(InstantiateOp(op, scaleX, scaleY, elementStyle));
            }
            return true;
        }

        if (SvgColor.EqualsIgnoreCase(funcName, "blur"))
        {
            var trimmed = args.Trim();
            float sigma = 0f;
            if (trimmed.Length > 0)
            {
                if (!SvgLength.TryParse(trimmed.ToString(), out var len) || len.IsPercent || len.Value < 0)
                {
                    _report(SvgDiagnosticCode.InvalidValue, "Invalid blur() filter argument was ignored.", elementNode);
                    return false;
                }
                sigma = len.Resolve(viewport, LengthAxis.Other, elementStyle.FontSize);
            }
            ops.Add(ResolvedOp.Static(FilterOperation.Blur(sigma)));
            return true;
        }

        if (SvgColor.EqualsIgnoreCase(funcName, "drop-shadow"))
            return ParseCssDropShadow(args, elementStyle, viewport, elementNode, ops);

        if (SvgColor.EqualsIgnoreCase(funcName, "hue-rotate"))
        {
            var trimmed = args.Trim();
            float deg = 0f;
            if (trimmed.Length > 0 && !TryParseCssAngle(trimmed, out deg))
            {
                _report(SvgDiagnosticCode.InvalidValue, "Invalid hue-rotate() filter argument was ignored.", elementNode);
                return false;
            }
            ops.Add(ResolvedOp.Static(FilterOperation.HueRotate(deg)));
            return true;
        }

        if (TryParseAmountFunc(funcName, args, out var amountOp, out bool matchedName))
        {
            if (amountOp is null)
            {
                _report(SvgDiagnosticCode.InvalidValue, $"Invalid {funcName.ToString()}() filter argument was ignored.", elementNode);
                return false;
            }
            ops.Add(ResolvedOp.Static(amountOp));
            return true;
        }
        if (matchedName)
            return false;

        _reportOnce(SvgDiagnosticCode.UnsupportedFeature, $"Filter function '{Truncate(funcName.ToString())}()' is not supported; the filter was ignored.", elementNode);
        return false;
    }

    static bool TryParseAmountFunc(ReadOnlySpan<char> funcName, ReadOnlySpan<char> args, out FilterOperation? op, out bool matchedName)
    {
        op = null;
        int kind = SvgColor.EqualsIgnoreCase(funcName, "brightness") ? 1
            : SvgColor.EqualsIgnoreCase(funcName, "contrast") ? 2
            : SvgColor.EqualsIgnoreCase(funcName, "grayscale") ? 3
            : SvgColor.EqualsIgnoreCase(funcName, "sepia") ? 4
            : SvgColor.EqualsIgnoreCase(funcName, "saturate") ? 5
            : SvgColor.EqualsIgnoreCase(funcName, "invert") ? 6
            : SvgColor.EqualsIgnoreCase(funcName, "opacity") ? 7
            : 0;
        matchedName = kind != 0;
        if (!matchedName) return false;

        var trimmed = args.Trim();
        float v = 1f;
        if (trimmed.Length > 0)
        {
            if (!SvgNumber.TryParseNumberOrPercent(trimmed.ToString(), out v) || v < 0)
                return true; // matchedName = true, op = null → invalid argument
        }
        op = kind switch
        {
            1 => FilterOperation.Brightness(v),
            2 => FilterOperation.Contrast(v),
            3 => FilterOperation.Grayscale(v),
            4 => FilterOperation.Sepia(v),
            5 => FilterOperation.Saturate(v),
            6 => FilterOperation.Invert(v),
            _ => FilterOperation.Opacity(v),
        };
        return true;
    }

    bool ParseCssDropShadow(ReadOnlySpan<char> args, ComputedStyle elementStyle, Size viewport, SvgNode elementNode, List<ResolvedOp> ops)
    {
        var tokens = SplitTopLevelWsp(args);
        if (tokens.Count is < 2 or > 4)
        {
            _report(SvgDiagnosticCode.InvalidValue, "Invalid drop-shadow() filter argument was ignored.", elementNode);
            return false;
        }

        bool hasColor = false;
        bool colorIsCurrent = false;
        Color color = default;
        int lengthCount = 0;
        Span<float> lengths = stackalloc float[3];
        bool colorSeenAfterLength = false;

        foreach (var tok in tokens)
        {
            if (SvgLength.TryParse(tok, out var len))
            {
                if (colorSeenAfterLength || len.IsPercent || lengthCount >= 3)
                {
                    _report(SvgDiagnosticCode.InvalidValue, "Invalid drop-shadow() filter argument was ignored.", elementNode);
                    return false;
                }
                var axis = lengthCount == 0 ? LengthAxis.X : lengthCount == 1 ? LengthAxis.Y : LengthAxis.Other;
                lengths[lengthCount++] = len.Resolve(viewport, axis, elementStyle.FontSize);
            }
            else if (!hasColor)
            {
                if (tok.Equals("currentColor", StringComparison.OrdinalIgnoreCase))
                {
                    hasColor = true;
                    colorIsCurrent = true;
                }
                else if (SvgColor.TryParse(tok, out var parsedColor))
                {
                    hasColor = true;
                    color = parsedColor;
                }
                else
                {
                    _report(SvgDiagnosticCode.InvalidValue, "Invalid drop-shadow() filter argument was ignored.", elementNode);
                    return false;
                }
                if (lengthCount > 0) colorSeenAfterLength = true;
            }
            else
            {
                _report(SvgDiagnosticCode.InvalidValue, "Invalid drop-shadow() filter argument was ignored.", elementNode);
                return false;
            }
        }

        if (lengthCount < 2 || (lengthCount == 3 && lengths[2] < 0))
        {
            _report(SvgDiagnosticCode.InvalidValue, "Invalid drop-shadow() filter argument was ignored.", elementNode);
            return false;
        }

        float dx = lengths[0], dy = lengths[1];
        // CSS drop-shadow 的第三个长度是模糊半径，高斯标准差为其一半
        float sigma = lengthCount == 3 ? lengths[2] * 0.5f : 0f;

        if (!hasColor || colorIsCurrent)
        {
            if (elementStyle.CurrentColor is { } explicitColor)
                ops.Add(ResolvedOp.Static(FilterOperation.DropShadow(dx, dy, sigma, explicitColor)));
            else
                ops.Add(ResolvedOp.DynamicDropShadow(dx, dy, sigma, sigma, 1f));
        }
        else
        {
            ops.Add(ResolvedOp.Static(FilterOperation.DropShadow(dx, dy, sigma, color)));
        }
        return true;
    }

    static List<string> SplitTopLevelWsp(ReadOnlySpan<char> s)
    {
        var list = new List<string>(4);
        int i = 0;
        while (i < s.Length)
        {
            SvgNumber.SkipWsp(s, ref i);
            if (i >= s.Length) break;
            int start = i;
            int depth = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '(') depth++;
                else if (c == ')') depth = Math.Max(0, depth - 1);
                else if (depth == 0 && SvgNumber.IsWsp(c)) break;
                i++;
            }
            list.Add(s.Slice(start, i - start).ToString());
        }
        return list;
    }

    static bool TryParseCssAngle(ReadOnlySpan<char> s, out float degrees)
    {
        degrees = 0f;
        int pos = 0;
        if (!SvgNumber.TryScan(s, ref pos, out float v) || !SvgNumber.IsFinite(v)) return false;
        var unit = s.Slice(pos).Trim();
        if (unit.Length == 0)
        {
            if (v != 0f) return false; // CSS 仅允许无单位的 0
            degrees = 0f;
            return true;
        }
        if (SvgColor.EqualsIgnoreCase(unit, "deg")) { degrees = v; return true; }
        if (SvgColor.EqualsIgnoreCase(unit, "rad")) { degrees = v * (180f / MathF.PI); return true; }
        if (SvgColor.EqualsIgnoreCase(unit, "grad")) { degrees = v * 0.9f; return true; }
        if (SvgColor.EqualsIgnoreCase(unit, "turn")) { degrees = v * 360f; return true; }
        return false;
    }

    static ResolvedOp InstantiateOp(in OpTemplate op, float scaleX, float scaleY, ComputedStyle elementStyle)
    {
        switch (op.Kind)
        {
            case OpKind.Blur:
                return ResolvedOp.Static(FilterOperation.Blur(op.Sx * scaleX, op.Sy * scaleY));
            case OpKind.ColorMatrix:
                return ResolvedOp.Static(op.ColorMatrix!);
            case OpKind.DropShadow:
            {
                float dx = op.Dx * scaleX, dy = op.Dy * scaleY;
                float sx = op.Sx * scaleX, sy = op.Sy * scaleY;
                if (op.UsesCurrentColor)
                {
                    if (elementStyle.CurrentColor is { } explicitColor)
                        return ResolvedOp.Static(new DropShadowFilterOperation(dx, dy, sx, sy,
                            explicitColor.WithAlpha(Clamp01(explicitColor.A * op.FloodOpacity))));
                    return ResolvedOp.DynamicDropShadow(dx, dy, sx, sy, op.FloodOpacity);
                }
                return ResolvedOp.Static(new DropShadowFilterOperation(dx, dy, sx, sy, op.Color));
            }
            default:
                return ResolvedOp.Static(FilterOperation.Opacity(0));
        }
    }

    static Filter Materialize(IReadOnlyList<ResolvedOp> ops, Color currentColor)
    {
        var arr = new FilterOperation[ops.Count];
        for (int i = 0; i < arr.Length; i++)
        {
            var r = ops[i];
            arr[i] = r.UsesCurrentColor
                ? new DropShadowFilterOperation(r.Dx, r.Dy, r.Sx, r.Sy,
                    currentColor.WithAlpha(Clamp01(currentColor.A * r.FloodOpacity)))
                : r.StaticOp!;
        }
        return new Filter(arr);
    }

    // ---------------------------------------------------------------- <filter> 元素图编译

    FilterTemplate CompileFilterElement(SvgNode filterNode)
    {
        if (_cache.TryGetValue(filterNode, out var cached)) return cached;

        var template = CompileFilterElementUncached(filterNode);
        _cache[filterNode] = template;
        return template;
    }

    FilterTemplate CompileFilterElementUncached(SvgNode filterNode)
    {
        // 1. 解析 href 继承链（带环检测与长度上限）
        var chain = new List<SvgNode>();
        for (var f = filterNode; f != null;)
        {
            if (chain.Contains(f))
            {
                _report(SvgDiagnosticCode.CircularReference, "Filter href chain is circular.", filterNode);
                return FilterTemplate.Unsupported;
            }
            if (chain.Count >= MaxHrefDepth)
            {
                _reportOnce(SvgDiagnosticCode.LimitExceeded, "Filter href chain is too long.", filterNode);
                break;
            }
            chain.Add(f);
            var hrefId = SvgRef.FragmentId(f.Href);
            if (hrefId == null) break;
            if (!_ids.TryGetValue(hrefId, out var next) || next.Kind != SvgElementKind.Filter)
            {
                _report(SvgDiagnosticCode.MissingReference, "Filter href '#" + Truncate(hrefId) + "' was not found.", f);
                break;
            }
            f = next;
        }

        string? primitiveUnits = null;
        SvgNode? primitivesOwner = null;
        foreach (var f in chain)
        {
            primitiveUnits ??= f.Attr("primitiveUnits");
            if (primitivesOwner == null)
            {
                foreach (var c in f.Children)
                {
                    if (c.Kind is not (SvgElementKind.Descriptive or SvgElementKind.Style))
                    {
                        primitivesOwner = f;
                        break;
                    }
                }
            }
        }
        bool obb = string.Equals(primitiveUnits?.Trim(), "objectBoundingBox", StringComparison.Ordinal);
        if (primitivesOwner == null)
            return new FilterTemplate(obb, Array.Empty<OpTemplate>(), isSupported: true);

        // 2. 符号数据流求值
        var env = new Dictionary<string, SymVal>(StringComparer.Ordinal);
        var last = SymVal.SourceGraphic();
        int count = 0;
        string? unsupportedReason = null;
        SvgNode? unsupportedNode = null;
        bool reportedUnsupported = false;

        foreach (var child in primitivesOwner.Children)
        {
            if (child.Kind is SvgElementKind.Descriptive or SvgElementKind.Style) continue;
            if (count >= MaxFilterPrimitives)
            {
                _reportOnce(SvgDiagnosticCode.LimitExceeded, $"<filter> has more than {MaxFilterPrimitives} primitives; the rest were ignored.", filterNode);
                break;
            }
            count++;

            SymVal output;
            switch (child.Kind)
            {
                case SvgElementKind.FeFlood:
                    output = EvalFlood(child);
                    break;
                case SvgElementKind.FeDropShadow:
                    output = EvalDropShadow(child, env, last, ref unsupportedReason, ref unsupportedNode);
                    break;
                case SvgElementKind.FeGaussianBlur:
                    output = EvalGaussianBlur(child, env, last, ref unsupportedReason, ref unsupportedNode);
                    break;
                case SvgElementKind.FeOffset:
                    output = EvalOffset(child, env, last, ref unsupportedReason, ref unsupportedNode);
                    break;
                case SvgElementKind.FeColorMatrix:
                    output = EvalColorMatrix(child, env, last, ref unsupportedReason, ref unsupportedNode);
                    break;
                case SvgElementKind.FeComposite:
                    output = EvalComposite(child, env, last, ref unsupportedReason, ref unsupportedNode);
                    break;
                case SvgElementKind.FeBlend:
                    output = EvalBlend(child, env, last, ref unsupportedReason, ref unsupportedNode);
                    break;
                case SvgElementKind.FeMerge:
                    output = EvalMerge(child, env, last, ref unsupportedReason, ref unsupportedNode);
                    break;
                default:
                    string msg = $"Filter primitive <{child.Name}> is not supported; the filter was ignored.";
                    _reportOnce(SvgDiagnosticCode.UnsupportedFeature, msg, child);
                    reportedUnsupported = true;
                    unsupportedReason ??= msg;
                    unsupportedNode ??= child;
                    output = SymVal.Unsupported;
                    break;
            }

            last = output;
            var resName = child.Attr("result")?.Trim();
            if (!string.IsNullOrEmpty(resName))
                env[resName!] = output;
        }

        // 3. 把最终符号值落地为 FilterOperation 模板列表
        switch (last.Kind)
        {
            case SymKind.ImageChain:
                return new FilterTemplate(obb, last.Ops is { Count: > 0 } ? last.Ops.ToArray() : Array.Empty<OpTemplate>(), isSupported: true);

            case SymKind.AlphaMask when last.Dx == 0f && last.Dy == 0f:
            {
                // 纯 SourceAlpha 着色/模糊（无偏移，未叠回 SourceGraphic）：可直接用 ColorMatrix + Blur 精确表示
                if (last.UsesCurrentColor)
                {
                    if (!reportedUnsupported)
                        _reportOnce(SvgDiagnosticCode.UnsupportedFeature, unsupportedReason ?? "Filter graph in <filter> is not supported; the filter was ignored.", unsupportedNode ?? filterNode);
                    return FilterTemplate.Unsupported;
                }
                var c = last.Color;
                var tint = FilterOperation.ColorMatrix([
                    0, 0, 0, 0, c.R,
                    0, 0, 0, 0, c.G,
                    0, 0, 0, 0, c.B,
                    0, 0, 0, c.A, 0,
                ]);
                var ops = new List<OpTemplate>(2) { OpTemplate.FromColorMatrix(tint) };
                if (last.Sx > 0f || last.Sy > 0f)
                    ops.Add(OpTemplate.Blur(last.Sx, last.Sy));
                return new FilterTemplate(obb, ops.ToArray(), isSupported: true);
            }

            case SymKind.Transparent:
                return new FilterTemplate(obb, new[] { OpTemplate.FromColorMatrix(FilterOperation.Opacity(0f)) }, isSupported: true);

            default:
                if (!reportedUnsupported)
                {
                    _reportOnce(SvgDiagnosticCode.UnsupportedFeature,
                        unsupportedReason ?? "Filter graph in <filter> is not supported; the filter was ignored.",
                        unsupportedNode ?? filterNode);
                }
                return FilterTemplate.Unsupported;
        }
    }

    SymVal ResolveInput(string? name, Dictionary<string, SymVal> env, SymVal last, SvgNode prim,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        if (string.IsNullOrWhiteSpace(name)) return last;
        var key = name!.Trim();
        if (key == "SourceGraphic") return SymVal.SourceGraphic();
        if (key == "SourceAlpha") return SymVal.SourceAlpha();
        if (key is "BackgroundImage" or "BackgroundAlpha" or "FillPaint" or "StrokePaint")
        {
            unsupportedReason ??= $"Filter input '{key}' is not supported; the filter was ignored.";
            unsupportedNode ??= prim;
            return SymVal.Unsupported;
        }
        return env.TryGetValue(key, out var found) ? found : last;
    }

    SymVal EvalFlood(SvgNode n)
    {
        var style = _originalStyle(n);
        float opacity = Clamp01(style.FloodOpacity);
        if (opacity <= 0f || (!style.FloodColorIsCurrent && style.FloodColor.A <= 0f))
            return SymVal.Transparent;
        if (style.FloodColorIsCurrent)
        {
            if (style.CurrentColor is { } explicitColor)
            {
                float a = Clamp01(explicitColor.A * opacity);
                return a <= 0f ? SymVal.Transparent : SymVal.Flood(explicitColor.WithAlpha(a), false, 1f);
            }
            return SymVal.Flood(Color.Black, true, opacity);
        }
        return SymVal.Flood(style.FloodColor.WithAlpha(Clamp01(style.FloodColor.A * opacity)), false, 1f);
    }

    SymVal EvalDropShadow(SvgNode n, Dictionary<string, SymVal> env, SymVal last,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        var input = ResolveInput(n.Attr("in"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        float dx = ParseAttrFloat(n, "dx", 2f);
        float dy = ParseAttrFloat(n, "dy", 2f);
        ParseStdDeviation(n, 2f, out float sx, out float sy);

        var style = _originalStyle(n);
        float opacity = Clamp01(style.FloodOpacity);
        bool usesCurrent = false;
        Color color;
        if (style.FloodColorIsCurrent)
        {
            if (style.CurrentColor is { } explicitColor)
                color = explicitColor.WithAlpha(Clamp01(explicitColor.A * opacity));
            else
            {
                color = Color.Black;
                usesCurrent = true;
            }
        }
        else
        {
            color = style.FloodColor.WithAlpha(Clamp01(style.FloodColor.A * opacity));
        }

        if (input.Kind == SymKind.Transparent) return SymVal.Transparent;
        if (input.Kind != SymKind.ImageChain) return SymVal.Unsupported;

        var ops = CloneOps(input.Ops);
        ops.Add(OpTemplate.DropShadow(dx, dy, sx, sy, color, usesCurrent, opacity));
        return SymVal.ImageChain(ops);
    }

    SymVal EvalGaussianBlur(SvgNode n, Dictionary<string, SymVal> env, SymVal last,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        var input = ResolveInput(n.Attr("in"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        ParseStdDeviation(n, 0f, out float sx, out float sy);

        switch (input.Kind)
        {
            case SymKind.Transparent:
            case SymKind.Flood:
                return input;
            case SymKind.ImageChain:
                if (sx == 0f && sy == 0f) return input;
                var ops = CloneOps(input.Ops);
                ops.Add(OpTemplate.Blur(sx, sy));
                return SymVal.ImageChain(ops);
            case SymKind.AlphaMask:
                if (sx == 0f && sy == 0f) return input;
                float nsx = input.Sx == 0f ? sx : MathF.Sqrt(input.Sx * input.Sx + sx * sx);
                float nsy = input.Sy == 0f ? sy : MathF.Sqrt(input.Sy * input.Sy + sy * sy);
                return input.WithBlur(nsx, nsy);
            default:
                return SymVal.Unsupported;
        }
    }

    SymVal EvalOffset(SvgNode n, Dictionary<string, SymVal> env, SymVal last,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        var input = ResolveInput(n.Attr("in"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        float dx = ParseAttrFloat(n, "dx", 0f);
        float dy = ParseAttrFloat(n, "dy", 0f);

        switch (input.Kind)
        {
            case SymKind.Transparent:
            case SymKind.Flood:
                return input;
            case SymKind.AlphaMask:
                return dx == 0f && dy == 0f ? input : input.WithOffset(input.Dx + dx, input.Dy + dy);
            case SymKind.ImageChain:
                if (dx == 0f && dy == 0f) return input;
                // 部分工具把纯 alpha 提取矩阵作用在 SourceGraphic 上，再接 feOffset 构造投影
                if (TryPromoteToAlphaMask(input, out var promoted))
                    return promoted.WithOffset(dx, dy);
                unsupportedReason ??= "Filter <feOffset> on SourceGraphic without drop-shadow merge is not supported; the filter was ignored.";
                unsupportedNode ??= n;
                return SymVal.Unsupported;
            default:
                return SymVal.Unsupported;
        }
    }

    SymVal EvalColorMatrix(SvgNode n, Dictionary<string, SymVal> env, SymVal last,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        var input = ResolveInput(n.Attr("in"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        var cm = ParseColorMatrix(n);

        switch (input.Kind)
        {
            case SymKind.Transparent:
                return cm.Matrix[19] == 0f ? SymVal.Transparent : SymVal.Unsupported;

            case SymKind.ImageChain:
            {
                var ops = CloneOps(input.Ops);
                ops.Add(OpTemplate.FromColorMatrix(cm));
                return SymVal.ImageChain(ops);
            }

            case SymKind.AlphaMask:
                return ApplyColorMatrixToAlphaMask(input, cm.Matrix, n, ref unsupportedReason, ref unsupportedNode);

            case SymKind.Flood:
                if (input.UsesCurrentColor) return SymVal.Unsupported;
                var fc = ApplyMatrixToColor(cm.Matrix, input.Color);
                return fc.A <= 0f ? SymVal.Transparent : SymVal.Flood(fc, false, 1f);

            default:
                return SymVal.Unsupported;
        }
    }

    static SymVal ApplyColorMatrixToAlphaMask(SymVal mask, IReadOnlyList<float> m, SvgNode n,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        // 仅当输出 alpha 不依赖 RGB 且无常数偏移时，阴影仍局限于源图形的 alpha 支撑内
        if (m[15] != 0f || m[16] != 0f || m[17] != 0f || m[19] != 0f)
        {
            unsupportedReason ??= "Filter <feColorMatrix> altering alpha from RGB or constant offset on a shadow branch is not supported; the filter was ignored.";
            unsupportedNode ??= n;
            return SymVal.Unsupported;
        }

        bool rgbUsesInput = m[0] != 0f || m[1] != 0f || m[2] != 0f
            || m[5] != 0f || m[6] != 0f || m[7] != 0f
            || m[10] != 0f || m[11] != 0f || m[12] != 0f;
        if (mask.UsesCurrentColor && rgbUsesInput)
            return SymVal.Unsupported;

        var c = mask.Color;
        float r = Clamp01(m[0] * c.R + m[1] * c.G + m[2] * c.B + m[3] + m[4]);
        float g = Clamp01(m[5] * c.R + m[6] * c.G + m[7] * c.B + m[8] + m[9]);
        float b = Clamp01(m[10] * c.R + m[11] * c.G + m[12] * c.B + m[13] + m[14]);
        float a = Clamp01(c.A * m[18]);
        if (a <= 0f) return SymVal.Transparent;

        // Figma hardAlpha 惯用法：0 0 0 0 0 ... 0 0 0 127 0 保持纯未偏移未模糊的 SourceAlpha 标记
        bool isHardAlpha = mask.IsUnmodifiedSourceAlpha && r == 0f && g == 0f && b == 0f && m[18] > 0f;
        return new SymVal(SymKind.AlphaMask, new Color(r, g, b, a), false, 1f, mask.Dx, mask.Dy, mask.Sx, mask.Sy, isHardAlpha, null);
    }

    SymVal EvalComposite(SvgNode n, Dictionary<string, SymVal> env, SymVal last,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        var in1 = ResolveInput(n.Attr("in"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        var in2 = ResolveInput(n.Attr("in2"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        var op = n.Attr("operator")?.Trim() ?? "over";

        if (op.Equals("over", StringComparison.OrdinalIgnoreCase))
            return CompositeOver(in1, in2, n, ref unsupportedReason, ref unsupportedNode);

        if (op.Equals("out", StringComparison.OrdinalIgnoreCase))
        {
            if (in1.Kind == SymKind.Transparent) return SymVal.Transparent;
            // Figma 投影惯用法：<feComposite in2="hardAlpha" operator="out"/> 挖空形状内部，后续再叠回 SourceGraphic 等价于标准 DropShadow
            if (in1.Kind == SymKind.AlphaMask
                && (in2.Kind == SymKind.AlphaMask && in2.IsUnmodifiedSourceAlpha
                    || in2.Kind == SymKind.ImageChain && (in2.Ops == null || in2.Ops.Count == 0)))
                return in1;
            unsupportedReason ??= "Filter <feComposite operator=\"out\"> pattern is not supported; the filter was ignored.";
            unsupportedNode ??= n;
            return SymVal.Unsupported;
        }

        if (op.Equals("in", StringComparison.OrdinalIgnoreCase))
        {
            if (in1.Kind == SymKind.Transparent || in2.Kind == SymKind.Transparent)
                return SymVal.Transparent;
            if (in1.Kind == SymKind.Flood && in2.Kind == SymKind.AlphaMask)
            {
                if (in2.UsesCurrentColor) return SymVal.Unsupported;
                float aScale = in2.Color.A;
                return new SymVal(
                    SymKind.AlphaMask,
                    in1.Color.WithAlpha(Clamp01(in1.Color.A * aScale)),
                    in1.UsesCurrentColor,
                    Clamp01(in1.FloodOpacity * aScale),
                    in2.Dx, in2.Dy, in2.Sx, in2.Sy,
                    isUnmodifiedSourceAlpha: false,
                    ops: null);
            }
            if (in1.Kind == SymKind.Flood && in2.Kind == SymKind.ImageChain && (in2.Ops == null || in2.Ops.Count == 0))
            {
                return new SymVal(
                    SymKind.AlphaMask,
                    in1.Color,
                    in1.UsesCurrentColor,
                    in1.FloodOpacity,
                    0f, 0f, 0f, 0f,
                    isUnmodifiedSourceAlpha: false,
                    ops: null);
            }
            if (in1.Kind == SymKind.AlphaMask && in2.Kind == SymKind.Flood)
            {
                if (in2.UsesCurrentColor) return SymVal.Unsupported;
                float a = Clamp01(in1.Color.A * in2.Color.A);
                return a <= 0f ? SymVal.Transparent : in1.WithAlpha(a);
            }
            unsupportedReason ??= "Filter <feComposite operator=\"in\"> pattern is not supported; the filter was ignored.";
            unsupportedNode ??= n;
            return SymVal.Unsupported;
        }

        unsupportedReason ??= $"Filter <feComposite operator=\"{Truncate(op)}\"> is not supported; the filter was ignored.";
        unsupportedNode ??= n;
        return SymVal.Unsupported;
    }

    SymVal EvalBlend(SvgNode n, Dictionary<string, SymVal> env, SymVal last,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        var in1 = ResolveInput(n.Attr("in"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        var in2 = ResolveInput(n.Attr("in2"), env, last, n, ref unsupportedReason, ref unsupportedNode);
        var mode = n.Attr("mode")?.Trim() ?? "normal";
        if (!mode.Equals("normal", StringComparison.OrdinalIgnoreCase))
        {
            unsupportedReason ??= $"Filter <feBlend mode=\"{Truncate(mode)}\"> is not supported; the filter was ignored.";
            unsupportedNode ??= n;
            return SymVal.Unsupported;
        }
        return CompositeOver(in1, in2, n, ref unsupportedReason, ref unsupportedNode);
    }

    SymVal EvalMerge(SvgNode n, Dictionary<string, SymVal> env, SymVal last,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        var acc = SymVal.Transparent;
        foreach (var child in n.Children)
        {
            if (child.Kind is SvgElementKind.Descriptive or SvgElementKind.Style) continue;
            if (child.Kind != SvgElementKind.FeMergeNode)
            {
                unsupportedReason ??= $"Unexpected element <{child.Name}> inside <feMerge>; the filter was ignored.";
                unsupportedNode ??= child;
                return SymVal.Unsupported;
            }
            var nodeVal = ResolveInput(child.Attr("in"), env, last, child, ref unsupportedReason, ref unsupportedNode);
            acc = CompositeOver(nodeVal, acc, child, ref unsupportedReason, ref unsupportedNode);
            if (acc.Kind == SymKind.Unsupported) return SymVal.Unsupported;
        }
        return acc;
    }

    static SymVal CompositeOver(SymVal top, SymVal bottom, SvgNode n,
        ref string? unsupportedReason, ref SvgNode? unsupportedNode)
    {
        if (top.Kind == SymKind.Unsupported || bottom.Kind == SymKind.Unsupported)
            return SymVal.Unsupported;
        if (bottom.Kind == SymKind.Transparent) return top;
        if (top.Kind == SymKind.Transparent) return bottom;

        // 阴影叠加在阴影上（按声明顺序保留）
        if (top.Kind is SymKind.AlphaMask or SymKind.ShadowStack && bottom.Kind is SymKind.AlphaMask or SymKind.ShadowStack)
        {
            var list = new List<OpTemplate>();
            AppendShadows(list, bottom);
            AppendShadows(list, top);
            return SymVal.ShadowStack(list);
        }

        // SourceGraphic（或仅有 DropShadow 的链）叠加在阴影上 → DropShadow 操作链
        if (top.Kind == SymKind.ImageChain && bottom.Kind is SymKind.AlphaMask or SymKind.ShadowStack)
        {
            bool onlyDrops = true;
            if (top.Ops != null)
            {
                foreach (var op in top.Ops)
                    if (op.Kind != OpKind.DropShadow) { onlyDrops = false; break; }
            }
            if (onlyDrops)
            {
                var list = new List<OpTemplate>();
                AppendShadows(list, bottom);
                if (top.Ops != null) list.AddRange(top.Ops);
                return SymVal.ImageChain(list);
            }
        }

        unsupportedReason ??= "Filter compositing order in <filter> is not supported; the filter was ignored.";
        unsupportedNode ??= n;
        return SymVal.Unsupported;
    }

    static void AppendShadows(List<OpTemplate> dest, SymVal v)
    {
        if (v.Kind == SymKind.AlphaMask)
            dest.Add(OpTemplate.DropShadow(v.Dx, v.Dy, v.Sx, v.Sy, v.Color, v.UsesCurrentColor, v.FloodOpacity));
        else if (v.Kind == SymKind.ShadowStack && v.Ops != null)
            dest.AddRange(v.Ops);
    }

    static bool TryPromoteToAlphaMask(SymVal chain, out SymVal mask)
    {
        mask = default;
        var ops = chain.Ops;
        if (ops == null || ops.Count == 0 || ops.Count > 2) return false;
        if (ops[0].Kind != OpKind.ColorMatrix || ops[0].ColorMatrix is not { } cm) return false;
        var m = cm.Matrix;
        // 确认 RGB 列与 alpha 的 RGB/常数项全为 0，仅依赖源 alpha
        if (m[0] != 0f || m[1] != 0f || m[2] != 0f
            || m[5] != 0f || m[6] != 0f || m[7] != 0f
            || m[10] != 0f || m[11] != 0f || m[12] != 0f
            || m[15] != 0f || m[16] != 0f || m[17] != 0f || m[19] != 0f)
            return false;

        float sx = 0f, sy = 0f;
        if (ops.Count == 2)
        {
            if (ops[1].Kind != OpKind.Blur) return false;
            sx = ops[1].Sx;
            sy = ops[1].Sy;
        }
        var color = new Color(Clamp01(m[3] + m[4]), Clamp01(m[8] + m[9]), Clamp01(m[13] + m[14]), Clamp01(m[18]));
        mask = new SymVal(SymKind.AlphaMask, color, false, 1f, 0f, 0f, sx, sy, false, null);
        return true;
    }

    // ---------------------------------------------------------------- 原语属性解析

    ColorMatrixFilterOperation ParseColorMatrix(SvgNode n)
    {
        var type = n.Attr("type")?.Trim() ?? "matrix";
        var values = n.Attr("values");

        if (type.Equals("matrix", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(values))
                return FilterOperation.ColorMatrix(IdentityMatrix);
            var nums = SvgNumber.ParseList(values!, out bool err, 21);
            if (err || nums.Length != 20)
            {
                _report(SvgDiagnosticCode.InvalidValue, "Invalid <feColorMatrix> matrix values were ignored.", n);
                return FilterOperation.ColorMatrix(IdentityMatrix);
            }
            return FilterOperation.ColorMatrix(nums);
        }

        if (type.Equals("saturate", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(values)) return FilterOperation.Saturate(1f);
            if (!SvgNumber.TryParse(values, out float s))
            {
                _report(SvgDiagnosticCode.InvalidValue, "Invalid <feColorMatrix> saturate value was ignored.", n);
                return FilterOperation.ColorMatrix(IdentityMatrix);
            }
            if (s >= 0f) return FilterOperation.Saturate(s);
            // SVG 允许负饱和度，按 W3C 矩阵公式精确构造
            return FilterOperation.ColorMatrix([
                0.213f + 0.787f * s, 0.715f - 0.715f * s, 0.072f - 0.072f * s, 0, 0,
                0.213f - 0.213f * s, 0.715f + 0.285f * s, 0.072f - 0.072f * s, 0, 0,
                0.213f - 0.213f * s, 0.715f - 0.715f * s, 0.072f + 0.928f * s, 0, 0,
                0, 0, 0, 1, 0,
            ]);
        }

        if (type.Equals("hueRotate", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(values)) return FilterOperation.HueRotate(0f);
            if (!SvgNumber.TryParse(values, out float deg))
            {
                _report(SvgDiagnosticCode.InvalidValue, "Invalid <feColorMatrix> hueRotate value was ignored.", n);
                return FilterOperation.ColorMatrix(IdentityMatrix);
            }
            return FilterOperation.HueRotate(deg);
        }

        if (type.Equals("luminanceToAlpha", StringComparison.OrdinalIgnoreCase))
            return FilterOperation.ColorMatrix(LuminanceToAlphaMatrix);

        _report(SvgDiagnosticCode.InvalidValue, $"Invalid <feColorMatrix> type '{Truncate(type)}' was ignored.", n);
        return FilterOperation.ColorMatrix(IdentityMatrix);
    }

    float ParseAttrFloat(SvgNode n, string attr, float defaultValue)
    {
        var text = n.Attr(attr);
        if (string.IsNullOrWhiteSpace(text)) return defaultValue;
        if (SvgNumber.TryParse(text, out float v)) return v;
        _report(SvgDiagnosticCode.InvalidValue, $"Invalid '{attr}' value '{Truncate(text!)}' on <{n.Name}> was ignored.", n);
        return defaultValue;
    }

    void ParseStdDeviation(SvgNode n, float defaultValue, out float sx, out float sy)
    {
        var text = n.Attr("stdDeviation");
        if (string.IsNullOrWhiteSpace(text))
        {
            sx = sy = defaultValue;
            return;
        }
        var nums = SvgNumber.ParseList(text!, out bool err, 3);
        if (err || nums.Length is < 1 or > 2)
        {
            _report(SvgDiagnosticCode.InvalidValue, $"Invalid stdDeviation '{Truncate(text!)}' on <{n.Name}> was ignored.", n);
            sx = sy = defaultValue;
            return;
        }
        sx = nums[0];
        sy = nums.Length == 2 ? nums[1] : nums[0];
        if (sx < 0f || sy < 0f)
        {
            _report(SvgDiagnosticCode.InvalidValue, $"Negative stdDeviation '{Truncate(text!)}' on <{n.Name}> was treated as 0.", n);
            if (sx < 0f) sx = 0f;
            if (sy < 0f) sy = 0f;
        }
    }

    static Color ApplyMatrixToColor(IReadOnlyList<float> m, Color c) => new(
        Clamp01(m[0] * c.R + m[1] * c.G + m[2] * c.B + m[3] * c.A + m[4]),
        Clamp01(m[5] * c.R + m[6] * c.G + m[7] * c.B + m[8] * c.A + m[9]),
        Clamp01(m[10] * c.R + m[11] * c.G + m[12] * c.B + m[13] * c.A + m[14]),
        Clamp01(m[15] * c.R + m[16] * c.G + m[17] * c.B + m[18] * c.A + m[19]));

    static List<OpTemplate> CloneOps(List<OpTemplate>? ops) =>
        ops is { Count: > 0 } ? new List<OpTemplate>(ops) : new List<OpTemplate>(2);

    static float Clamp01(float v) => float.IsNaN(v) ? 0f : v < 0f ? 0f : v > 1f ? 1f : v;

    static string Truncate(string s) => s.Length > 40 ? s.Substring(0, 40) + "…" : s;

    // ---------------------------------------------------------------- 内部数据结构

    enum OpKind : byte { Blur, DropShadow, ColorMatrix }

    readonly struct OpTemplate
    {
        public readonly OpKind Kind;
        public readonly float Dx, Dy, Sx, Sy;
        public readonly Color Color;
        public readonly bool UsesCurrentColor;
        public readonly float FloodOpacity;
        public readonly ColorMatrixFilterOperation? ColorMatrix;

        OpTemplate(OpKind kind, float dx, float dy, float sx, float sy, Color color, bool usesCurrent, float floodOpacity, ColorMatrixFilterOperation? cm)
        {
            Kind = kind; Dx = dx; Dy = dy; Sx = sx; Sy = sy;
            Color = color; UsesCurrentColor = usesCurrent; FloodOpacity = floodOpacity; ColorMatrix = cm;
        }

        public static OpTemplate Blur(float sx, float sy) => new(OpKind.Blur, 0, 0, sx, sy, default, false, 1f, null);
        public static OpTemplate DropShadow(float dx, float dy, float sx, float sy, Color color, bool usesCurrent, float floodOpacity) =>
            new(OpKind.DropShadow, dx, dy, sx, sy, color, usesCurrent, floodOpacity, null);
        public static OpTemplate FromColorMatrix(ColorMatrixFilterOperation cm) => new(OpKind.ColorMatrix, 0, 0, 0, 0, default, false, 1f, cm);
    }

    readonly struct ResolvedOp
    {
        public readonly FilterOperation? StaticOp;
        public readonly bool UsesCurrentColor;
        public readonly float Dx, Dy, Sx, Sy, FloodOpacity;

        ResolvedOp(FilterOperation? staticOp, bool usesCurrent, float dx, float dy, float sx, float sy, float floodOpacity)
        {
            StaticOp = staticOp; UsesCurrentColor = usesCurrent;
            Dx = dx; Dy = dy; Sx = sx; Sy = sy; FloodOpacity = floodOpacity;
        }

        public static ResolvedOp Static(FilterOperation op) => new(op, false, 0, 0, 0, 0, 1f);
        public static ResolvedOp DynamicDropShadow(float dx, float dy, float sx, float sy, float floodOpacity) =>
            new(null, true, dx, dy, sx, sy, floodOpacity);
    }

    sealed class FilterTemplate
    {
        public static readonly FilterTemplate Unsupported = new(false, Array.Empty<OpTemplate>(), isSupported: false);

        public FilterTemplate(bool primitiveUnitsObb, OpTemplate[] ops, bool isSupported)
        {
            PrimitiveUnitsObb = primitiveUnitsObb;
            Ops = ops;
            IsSupported = isSupported;
        }

        public readonly bool PrimitiveUnitsObb;
        public readonly OpTemplate[] Ops;
        public readonly bool IsSupported;
    }

    enum SymKind : byte { Unsupported, Transparent, Flood, AlphaMask, ShadowStack, ImageChain }

    readonly struct SymVal
    {
        public static readonly SymVal Unsupported = new(SymKind.Unsupported, default, false, 1f, 0, 0, 0, 0, false, null);
        public static readonly SymVal Transparent = new(SymKind.Transparent, default, false, 1f, 0, 0, 0, 0, false, null);

        public readonly SymKind Kind;
        public readonly Color Color;
        public readonly bool UsesCurrentColor;
        public readonly float FloodOpacity;
        public readonly float Dx, Dy, Sx, Sy;
        public readonly bool IsUnmodifiedSourceAlpha;
        public readonly List<OpTemplate>? Ops;

        public SymVal(SymKind kind, Color color, bool usesCurrent, float floodOpacity, float dx, float dy, float sx, float sy,
            bool isUnmodifiedSourceAlpha, List<OpTemplate>? ops)
        {
            Kind = kind; Color = color; UsesCurrentColor = usesCurrent; FloodOpacity = floodOpacity;
            Dx = dx; Dy = dy; Sx = sx; Sy = sy; IsUnmodifiedSourceAlpha = isUnmodifiedSourceAlpha; Ops = ops;
        }

        public static SymVal SourceGraphic() => new(SymKind.ImageChain, default, false, 1f, 0, 0, 0, 0, false, null);
        public static SymVal SourceAlpha() => new(SymKind.AlphaMask, Color.Black, false, 1f, 0, 0, 0, 0, true, null);
        public static SymVal Flood(Color c, bool usesCurrent, float floodOpacity) => new(SymKind.Flood, c, usesCurrent, floodOpacity, 0, 0, 0, 0, false, null);
        public static SymVal ImageChain(List<OpTemplate> ops) => new(SymKind.ImageChain, default, false, 1f, 0, 0, 0, 0, false, ops);
        public static SymVal ShadowStack(List<OpTemplate> ops) => new(SymKind.ShadowStack, default, false, 1f, 0, 0, 0, 0, false, ops);

        public SymVal WithOffset(float dx, float dy) =>
            new(Kind, Color, UsesCurrentColor, FloodOpacity, dx, dy, Sx, Sy, false, Ops);

        public SymVal WithBlur(float sx, float sy) =>
            new(Kind, Color, UsesCurrentColor, FloodOpacity, Dx, Dy, sx, sy, false, Ops);

        public SymVal WithAlpha(float a) =>
            new(Kind, Color.WithAlpha(a), UsesCurrentColor, FloodOpacity, Dx, Dy, Sx, Sy, false, Ops);
    }
}
