using System;
using System.Collections.Generic;
using System.Globalization;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.Css;

/// <summary>
/// 元素的内联样式（<c>Style = "padding: 8px"</c>）：声明列表 + 按需解析并缓存的属性值。
/// 内联样式属于作者来源，以「元素附着」的方式排在所有作者规则之上（CSS Cascade 5 §6.2）。
/// </summary>
public sealed class CssInlineStyle
{
    PropertyDeclarationBlock? _block;

    /// <summary>用已解析的声明列表构造（如编译期生成的代码）。</summary>
    public CssInlineStyle(IReadOnlyList<CssDeclaration> declarations)
        => Declarations = declarations ?? throw new ArgumentNullException(nameof(declarations));

    CssInlineStyle(string text, IReadOnlyList<CssDeclaration> declarations, PropertyDeclarationBlock block)
    {
        Text = text;
        Declarations = declarations;
        _block = block;
    }

    /// <summary>
    /// 解析 style 属性文本。语法诊断与值诊断（AW2002 / AW2003）都追加到 <paramref name="diagnostics"/>。
    /// </summary>
    public static CssInlineStyle Parse(string text, List<CssDiagnostic>? diagnostics = null)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (TryParseSimpleFast(text, out var fast))
            return fast!;
        var declarations = ParseDeclarations(text, diagnostics);
        return new CssInlineStyle(text, declarations, PropertyDeclarationBlock.ParseCore(declarations, diagnostics, releaseParsedTokens: true));
    }

    /// <summary>
    /// 高频动态内联样式零词法器快路径：直接从 <see cref="ReadOnlySpan{Char}"/> 解析 1–4 条常见定位/尺寸/不透明度声明
    /// （如 <c>"top: 123.4px; height: 214.6px;"</c>、<c>"width: 65.2%;"</c>、<c>"opacity: 0.5;"</c>），
    /// 跳过 <c>CssTokenizer</c>、<c>List&lt;CssToken&gt;</c> 与 <c>CalcNode</c> 堆分配，失败时无副作用回退完整解析器。
    /// </summary>
    static bool TryParseSimpleFast(string text, out CssInlineStyle? result)
    {
        result = null;
        var span = text.AsSpan();
        int len = span.Length;
        if (len == 0 || len > 160) return false;

        // 含 !important、函数调用、注释、转义、引号或自定义属性时直接走完整解析器
        for (int i = 0; i < len; i++)
        {
            char c = span[i];
            if (c is '!' or '(' or '/' or '\\' or '"' or '\'' or '{' or '}')
                return false;
        }

        // 最多 4 条简单声明
        CssPropertyId id0 = default, id1 = default, id2 = default, id3 = default;
        CssValue? v0 = null, v1 = null, v2 = null, v3 = null;
        string? n0 = null, n1 = null, n2 = null, n3 = null;
        int valStart0 = 0, valLen0 = 0, valStart1 = 0, valLen1 = 0, valStart2 = 0, valLen2 = 0, valStart3 = 0, valLen3 = 0;
        int count = 0;

        int pos = 0;
        while (pos < len)
        {
            while (pos < len && IsAsciiWs(span[pos])) pos++;
            if (pos >= len) break;
            if (span[pos] == ';') { pos++; continue; }

            int semi = span.Slice(pos).IndexOf(';');
            int declEnd = semi < 0 ? len : pos + semi;
            var declSpan = span.Slice(pos, declEnd - pos);
            int colon = declSpan.IndexOf(':');
            if (colon <= 0) return false;

            var nameSpan = TrimAscii(declSpan.Slice(0, colon));
            int vOff = pos + colon + 1;
            int vEnd = declEnd;
            while (vOff < vEnd && IsAsciiWs(span[vOff])) vOff++;
            while (vEnd > vOff && IsAsciiWs(span[vEnd - 1])) vEnd--;
            if (nameSpan.IsEmpty || vOff >= vEnd) return false;

            if (!TryMatchFastProperty(nameSpan, out var propId, out var canonicalName, out var kind))
                return false;

            var valSpan = span.Slice(vOff, vEnd - vOff);
            if (!TryParseFastValue(valSpan, kind, out var cssVal))
                return false;

            switch (count)
            {
                case 0: id0 = propId; v0 = cssVal; n0 = canonicalName; valStart0 = vOff; valLen0 = vEnd - vOff; break;
                case 1: id1 = propId; v1 = cssVal; n1 = canonicalName; valStart1 = vOff; valLen1 = vEnd - vOff; break;
                case 2: id2 = propId; v2 = cssVal; n2 = canonicalName; valStart2 = vOff; valLen2 = vEnd - vOff; break;
                case 3: id3 = propId; v3 = cssVal; n3 = canonicalName; valStart3 = vOff; valLen3 = vEnd - vOff; break;
                default: return false;
            }
            count++;
            pos = semi < 0 ? len : declEnd + 1;
        }

        if (count == 0) return false;

        var decls = new CssDeclaration[count];
        var parsed = new ParsedDeclaration[count];
        for (int i = 0; i < count; i++)
        {
            CssPropertyId id; CssValue val; string name; int vs, vl;
            if (i == 0) { id = id0; val = v0!; name = n0!; vs = valStart0; vl = valLen0; }
            else if (i == 1) { id = id1; val = v1!; name = n1!; vs = valStart1; vl = valLen1; }
            else if (i == 2) { id = id2; val = v2!; name = n2!; vs = valStart2; vl = valLen2; }
            else { id = id3; val = v3!; name = n3!; vs = valStart3; vl = valLen3; }

            var d = new CssDeclaration(name, null!, important: false, text.Substring(vs, vl), default, default, default);
            decls[i] = d;
            parsed[i] = new ParsedDeclaration(id, null, val, d);
        }

        result = new CssInlineStyle(text, decls, PropertyDeclarationBlock.CreateSimple(parsed));
        return true;
    }

    internal bool IsOffsetVariant { get; private init; }

    // 虚拟列表等会生成大量只有定位像素不同的长内联样式。仅复用已无诊断地解析过的模板，
    // 并要求新旧坐标都是同长的 ASCII 整数 px：不改变后续声明的源位置、词法边界或单位。
    internal CssInlineStyle? WithPixelOffset(string text)
    {
        if (Text is not { } old || old.Length != text.Length || old.Length > 256
            || Block.Important.Length != 0 || Block.Rejected.Length != 0) return null;
        var normal = Block.Normal;
        for (int i = 0; i < normal.Length; i++)
        {
            ref readonly var p = ref normal[i];
            if (p.Id is not (CssPropertyId.Top or CssPropertyId.Left or CssPropertyId.Right or CssPropertyId.Bottom
                or CssPropertyId.InsetInlineStart or CssPropertyId.InsetInlineEnd)) continue;
            var source = p.Source;
            var range = source.ValueRange;
            int start = range.Start.Offset, length = range.Length - 2;
            if (length is < 1 or > 7 || p.Name != source.Name || source.ValueText.Length != range.Length
                || !source.ValueText.EndsWith("px", StringComparison.Ordinal)
                || start < 0 || start > old.Length - range.Length
                || !old.AsSpan(start, range.Length).SequenceEqual(source.ValueText.AsSpan())
                || !old.AsSpan(0, start).SequenceEqual(text.AsSpan(0, start))
                || !old.AsSpan(start + length).SequenceEqual(text.AsSpan(start + length))) continue;
            int px = 0;
            for (int j = start; j < start + length; j++)
            {
                if (old[j] is < '0' or > '9' || text[j] is < '0' or > '9') return null;
                px = px * 10 + (text[j] - '0');
            }
            var d = new CssDeclaration(source.Name, null!, false, text.Substring(start, range.Length), source.Range, source.NameRange, range);
            var declarations = new CssDeclaration[Declarations.Count];
            for (int j = 0; j < declarations.Length; j++)
                declarations[j] = ReferenceEquals(Declarations[j], source) ? d : Declarations[j];
            var parsed = (ParsedDeclaration[])normal.Clone();
            parsed[i] = new ParsedDeclaration(p.Id, null, SizeSpecifiedValue.FromPrecomputed(LengthPercentage.FromPx(px)), d);
            return new CssInlineStyle(text, declarations, PropertyDeclarationBlock.CreateSimple(parsed)) { IsOffsetVariant = true };
        }
        return null;
    }

    enum FastPropKind : byte
    {
        LengthPercentageSigned,
        LengthPercentageNonNeg,
        Opacity,
    }

    static bool TryMatchFastProperty(ReadOnlySpan<char> name, out CssPropertyId id, out string canonical, out FastPropKind kind)
    {
        id = default; canonical = ""; kind = default;
        switch (name.Length)
        {
            case 3:
                if (name.Equals("top".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.Top; canonical = "top"; kind = FastPropKind.LengthPercentageSigned; return true; }
                return false;
            case 4:
                if (name.Equals("left".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.Left; canonical = "left"; kind = FastPropKind.LengthPercentageSigned; return true; }
                return false;
            case 5:
                if (name.Equals("width".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.Width; canonical = "width"; kind = FastPropKind.LengthPercentageNonNeg; return true; }
                if (name.Equals("right".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.Right; canonical = "right"; kind = FastPropKind.LengthPercentageSigned; return true; }
                return false;
            case 6:
                if (name.Equals("height".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.Height; canonical = "height"; kind = FastPropKind.LengthPercentageNonNeg; return true; }
                if (name.Equals("bottom".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.Bottom; canonical = "bottom"; kind = FastPropKind.LengthPercentageSigned; return true; }
                return false;
            case 7:
                if (name.Equals("opacity".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.Opacity; canonical = "opacity"; kind = FastPropKind.Opacity; return true; }
                return false;
            case 9:
                if (name.Equals("min-width".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.MinWidth; canonical = "min-width"; kind = FastPropKind.LengthPercentageNonNeg; return true; }
                if (name.Equals("max-width".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.MaxWidth; canonical = "max-width"; kind = FastPropKind.LengthPercentageNonNeg; return true; }
                return false;
            case 10:
                if (name.Equals("min-height".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.MinHeight; canonical = "min-height"; kind = FastPropKind.LengthPercentageNonNeg; return true; }
                if (name.Equals("max-height".AsSpan(), StringComparison.OrdinalIgnoreCase))
                { id = CssPropertyId.MaxHeight; canonical = "max-height"; kind = FastPropKind.LengthPercentageNonNeg; return true; }
                return false;
            default:
                return false;
        }
    }

    static bool TryParseFastValue(ReadOnlySpan<char> val, FastPropKind kind, out CssValue? result)
    {
        result = null;
        if (kind == FastPropKind.Opacity)
        {
            if (val[val.Length - 1] == '%')
            {
                if (!TryParseFloatStrict(val.Slice(0, val.Length - 1), out float pct)) return false;
                result = new NumericValue(pct * 0.01f);
                return true;
            }
            if (!TryParseFloatStrict(val, out float num)) return false;
            result = new NumericValue(num);
            return true;
        }

        // 0（无单位长度）
        bool nonNeg = kind == FastPropKind.LengthPercentageNonNeg;
        if (val.Length == 1 && val[0] == '0')
        {
            result = SizeSpecifiedValue.FromPrecomputed(LengthPercentage.Zero, nonNeg);
            return true;
        }
        // <num>%
        if (val.Length >= 2 && val[val.Length - 1] == '%')
        {
            if (!TryParseFloatStrict(val.Slice(0, val.Length - 1), out float pct)) return false;
            if (nonNeg && pct < 0f) return false;
            result = SizeSpecifiedValue.FromPrecomputed(LengthPercentage.FromPercentage(pct), nonNeg);
            return true;
        }
        // <num>px
        if (val.Length >= 3 && (val[val.Length - 2] is 'p' or 'P') && (val[val.Length - 1] is 'x' or 'X'))
        {
            if (!TryParseFloatStrict(val.Slice(0, val.Length - 2), out float px)) return false;
            if (nonNeg && px < 0f) return false;
            result = SizeSpecifiedValue.FromPrecomputed(LengthPercentage.FromPx(px), nonNeg);
            return true;
        }
        return false;
    }

    static bool TryParseFloatStrict(ReadOnlySpan<char> s, out float value)
    {
        value = 0f;
        if (s.IsEmpty) return false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!((uint)(c - '0') <= 9u || c == '.' || (i == 0 && (c == '-' || c == '+'))))
                return false;
        }
        return float.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
            && !float.IsNaN(value) && !float.IsInfinity(value);
    }

    static bool IsAsciiWs(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    static ReadOnlySpan<char> TrimAscii(ReadOnlySpan<char> s)
    {
        int start = 0, end = s.Length;
        while (start < end && IsAsciiWs(s[start])) start++;
        while (end > start && IsAsciiWs(s[end - 1])) end--;
        return s.Slice(start, end - start);
    }

    /// <summary>
    /// 零中间对象分配的简单内联样式直用快路径：当元素仅内联样式变化且已缓存不含内联样式的基础 <see cref="ComputedStyle"/> 时，
    /// 直接从 <paramref name="text"/> 解析 1–4 条定位/尺寸/不透明度声明并写时复制修改对应样式分组，
    /// 彻底跳过 <see cref="CssInlineStyle"/>、<see cref="PropertyDeclarationBlock"/>、选择器索引与完整级联。
    /// </summary>
    internal static bool TryApplySimpleFast(ComputedStyle baseStyle, string text, StyleBuilder builder, out ComputedStyle result)
    {
        result = baseStyle;
        var span = text.AsSpan();
        int len = span.Length;
        if (len == 0 || len > 160) return false;

        for (int i = 0; i < len; i++)
        {
            char c = span[i];
            if (c is '!' or '(' or '/' or '\\' or '"' or '\'' or '{' or '}')
                return false;
        }

        // 最多 4 条声明，全部在栈上收集，校验整串合法后再写入 builder
        CssPropertyId id0 = default, id1 = default, id2 = default, id3 = default;
        LengthPercentage lp0 = default, lp1 = default, lp2 = default, lp3 = default;
        float op0 = 0f, op1 = 0f, op2 = 0f, op3 = 0f;
        int count = 0;

        int pos = 0;
        while (pos < len)
        {
            while (pos < len && IsAsciiWs(span[pos])) pos++;
            if (pos >= len) break;
            if (span[pos] == ';') { pos++; continue; }

            int semi = span.Slice(pos).IndexOf(';');
            int declEnd = semi < 0 ? len : pos + semi;
            var declSpan = span.Slice(pos, declEnd - pos);
            int colon = declSpan.IndexOf(':');
            if (colon <= 0) return false;

            var nameSpan = TrimAscii(declSpan.Slice(0, colon));
            int vOff = pos + colon + 1;
            int vEnd = declEnd;
            while (vOff < vEnd && IsAsciiWs(span[vOff])) vOff++;
            while (vEnd > vOff && IsAsciiWs(span[vEnd - 1])) vEnd--;
            if (nameSpan.IsEmpty || vOff >= vEnd) return false;

            if (!TryMatchFastProperty(nameSpan, out var propId, out _, out var kind))
                return false;

            var valSpan = span.Slice(vOff, vEnd - vOff);
            LengthPercentage lp = default;
            float op = 0f;
            if (kind == FastPropKind.Opacity)
            {
                if (valSpan[valSpan.Length - 1] == '%')
                {
                    if (!TryParseFloatStrict(valSpan.Slice(0, valSpan.Length - 1), out float pct)) return false;
                    op = Math.Clamp(pct * 0.01f, 0f, 1f);
                }
                else
                {
                    if (!TryParseFloatStrict(valSpan, out float num)) return false;
                    op = Math.Clamp(num, 0f, 1f);
                }
            }
            else
            {
                bool nonNeg = kind == FastPropKind.LengthPercentageNonNeg;
                if (valSpan.Length == 1 && valSpan[0] == '0')
                {
                    lp = LengthPercentage.Zero;
                }
                else if (valSpan.Length >= 2 && valSpan[valSpan.Length - 1] == '%')
                {
                    if (!TryParseFloatStrict(valSpan.Slice(0, valSpan.Length - 1), out float pct)) return false;
                    if (nonNeg && pct < 0f) return false;
                    lp = LengthPercentage.FromPercentage(pct);
                }
                else if (valSpan.Length >= 3 && (valSpan[valSpan.Length - 2] is 'p' or 'P') && (valSpan[valSpan.Length - 1] is 'x' or 'X'))
                {
                    if (!TryParseFloatStrict(valSpan.Slice(0, valSpan.Length - 2), out float px)) return false;
                    if (nonNeg && px < 0f) return false;
                    lp = LengthPercentage.FromPx(px);
                }
                else return false;
            }

            switch (count)
            {
                case 0: id0 = propId; lp0 = lp; op0 = op; break;
                case 1: id1 = propId; lp1 = lp; op1 = op; break;
                case 2: id2 = propId; lp2 = lp; op2 = op; break;
                case 3: id3 = propId; lp3 = lp; op3 = op; break;
                default: return false;
            }
            count++;
            pos = semi < 0 ? len : declEnd + 1;
        }

        if (count == 0) return false;

        builder.ResetGroupsFrom(baseStyle);
        builder.CustomProperties = baseStyle.CustomProperties;
        builder.RootFontSize = baseStyle.RootFontSize;
        builder.RootLineHeight = baseStyle.RootLineHeight;
        builder.Flags = baseStyle.Flags;
        bool changed = false;

        for (int i = 0; i < count; i++)
        {
            CssPropertyId id; LengthPercentage lp; float op;
            if (i == 0) { id = id0; lp = lp0; op = op0; }
            else if (i == 1) { id = id1; lp = lp1; op = op1; }
            else if (i == 2) { id = id2; lp = lp2; op = op2; }
            else { id = id3; lp = lp3; op = op3; }

            switch (id)
            {
                case CssPropertyId.Width:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Box.Width.Equals(sv)) { builder.MutableBox().Width = sv; changed = true; }
                    break;
                }
                case CssPropertyId.Height:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Box.Height.Equals(sv)) { builder.MutableBox().Height = sv; changed = true; }
                    break;
                }
                case CssPropertyId.MinWidth:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Box.MinWidth.Equals(sv)) { builder.MutableBox().MinWidth = sv; changed = true; }
                    break;
                }
                case CssPropertyId.MaxWidth:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Box.MaxWidth.Equals(sv)) { builder.MutableBox().MaxWidth = sv; changed = true; }
                    break;
                }
                case CssPropertyId.MinHeight:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Box.MinHeight.Equals(sv)) { builder.MutableBox().MinHeight = sv; changed = true; }
                    break;
                }
                case CssPropertyId.MaxHeight:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Box.MaxHeight.Equals(sv)) { builder.MutableBox().MaxHeight = sv; changed = true; }
                    break;
                }
                case CssPropertyId.Top:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Position.Top.Equals(sv)) { builder.MutablePosition().Top = sv; changed = true; }
                    break;
                }
                case CssPropertyId.Right:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Position.Right.Equals(sv)) { builder.MutablePosition().Right = sv; changed = true; }
                    break;
                }
                case CssPropertyId.Bottom:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Position.Bottom.Equals(sv)) { builder.MutablePosition().Bottom = sv; changed = true; }
                    break;
                }
                case CssPropertyId.Left:
                {
                    var sv = new SizeValue(SizeKind.LengthPercentage, lp);
                    if (!builder.Position.Left.Equals(sv)) { builder.MutablePosition().Left = sv; changed = true; }
                    break;
                }
                case CssPropertyId.Opacity:
                {
                    if (!builder.Effects.Opacity.Equals(op)) { builder.MutableEffects().Opacity = op; changed = true; }
                    break;
                }
                default:
                    return false;
            }
        }

        result = changed ? new ComputedStyle(builder) : baseStyle;
        return true;
    }

    /// <summary>把 style 属性文本解析为声明列表（只做语法层解析）。</summary>
    public static IReadOnlyList<CssDeclaration> ParseDeclarations(string text, List<CssDiagnostic>? diagnostics = null)
        => StyleSheet.ParseDeclarations(text ?? throw new ArgumentNullException(nameof(text)), diagnostics);

    /// <summary>原始文本；由声明列表构造时为 null。</summary>
    public string? Text { get; }

    public IReadOnlyList<CssDeclaration> Declarations { get; }

    /// <summary>解析后的属性值（首次访问时解析并缓存）。</summary>
    public PropertyDeclarationBlock Block => _block ??= PropertyDeclarationBlock.Parse(Declarations);

    public override string ToString() => Text ?? string.Join("; ", Declarations);
}
