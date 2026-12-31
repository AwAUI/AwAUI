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
        // 常见的完整声明列表首项就不是尺寸、定位、opacity，避免创建快路径的栈缓冲。
        if (text.Length is > 0 and <= 160 && CanStartSimple(text[0]) && TryParseSimpleFast(text, out var fast))
            return fast!;
        var declarations = ParseDeclarations(text, diagnostics);
        return new CssInlineStyle(text, declarations, PropertyDeclarationBlock.ParseCore(declarations, diagnostics, releaseParsedTokens: true));
    }

    static bool CanStartSimple(char c) => (c | 32) is 't' or 'l' or 'r' or 'b' or 'w' or 'h' or 'm' or 'o' || c == ';' || IsAsciiWs(c);

    /// <summary>
    /// 高频动态内联样式零词法器快路径：直接从 <see cref="ReadOnlySpan{Char}"/> 解析 1–4 条常见定位/尺寸/不透明度声明
    /// （如 <c>"top: 123.4px; height: 214.6px;"</c>、<c>"width: 65.2%;"</c>、<c>"opacity: 0.5;"</c>），
    /// 跳过 <c>CssTokenizer</c>、<c>List&lt;CssToken&gt;</c> 与 <c>CalcNode</c> 堆分配，失败时无副作用回退完整解析器。
    /// </summary>
    static bool TryParseSimpleFast(string text, out CssInlineStyle? result)
    {
        result = null;
        if (!TryReadSimple(text, out var items, out int count)) return false;
        var decls = new CssDeclaration[count];
        var parsed = new ParsedDeclaration[count];
        for (int i = 0; i < count; i++)
        {
            ref readonly var item = ref items[i];
            CssValue value = item.Kind == FastPropKind.Opacity ? new NumericValue(item.Number)
                : SizeSpecifiedValue.FromPrecomputed(item.Length, item.Kind == FastPropKind.LengthPercentageNonNeg);
            var d = new CssDeclaration(item.Name, null!, important: false, text.Substring(item.Start, item.LengthInText), default, default, default);
            decls[i] = d;
            parsed[i] = new ParsedDeclaration(item.Id, null, value, d);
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
            var d = new CssDeclaration(source.Name, null!, false, text.Substring(start, range.Length), source.Range.End, source.NameRange, range);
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

    struct SimpleItem
    {
        public CssPropertyId Id;
        public FastPropKind Kind;
        public string Name;
        public int Start, LengthInText;
        public float Number;
        public LengthPercentage Length;
    }

    [System.Runtime.CompilerServices.InlineArray(4)]
    struct SimpleItems { SimpleItem _first; }

    // 两条快路径使用同一套严格语法。先完全验证，再构造声明或写入分组；
    // 名称和数字必须匹配整个切片，注释、转义、函数、!important 等都会回退。
    static bool TryReadSimple(string text, out SimpleItems items, out int count)
    {
        items = default;
        count = 0;
        var span = text.AsSpan();
        int len = span.Length;
        if (len == 0 || len > 160) return false;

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

            if (count == 4 || !TryMatchFastProperty(nameSpan, out var propId, out var name, out var kind))
                return false;

            var valSpan = span.Slice(vOff, vEnd - vOff);
            LengthPercentage lp = default;
            float op = 0f;
            if (kind == FastPropKind.Opacity)
            {
                if (valSpan[valSpan.Length - 1] == '%')
                {
                    if (!TryParseFloatStrict(valSpan.Slice(0, valSpan.Length - 1), out float pct)) return false;
                    op = pct * 0.01f;
                }
                else
                {
                    if (!TryParseFloatStrict(valSpan, out float num)) return false;
                    op = num;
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

            items[count++] = new SimpleItem { Id = propId, Kind = kind, Name = name, Start = vOff,
                LengthInText = vEnd - vOff, Number = op, Length = lp };
            pos = semi < 0 ? len : declEnd + 1;
        }
        return count != 0;
    }

    static bool TryParseFloatStrict(ReadOnlySpan<char> s, out float value)
    {
        value = 0f;
        if (s.IsEmpty) return false;
        // 不超过七位的非负十进制整数可由 float 精确表示。符号、小数和长数字仍由原解析器处理。
        if (s.Length <= 7)
        {
            int n = 0, digits = 0;
            while (digits < s.Length && (uint)(s[digits] - '0') <= 9)
                n = n * 10 + (s[digits++] - '0');
            if (digits == s.Length) { value = n; return true; }
        }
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
        if (!TryReadSimple(text, out var items, out int count)) return false;

        builder.ResetGroupsFrom(baseStyle);
        builder.CustomProperties = baseStyle.CustomProperties;
        builder.RootFontSize = baseStyle.RootFontSize;
        builder.RootLineHeight = baseStyle.RootLineHeight;
        builder.Flags = baseStyle.Flags;
        for (int i = 0; i < count; i++)
        {
            ref readonly var item = ref items[i];
            var size = new SizeValue(SizeKind.LengthPercentage, item.Length);
            switch (item.Id)
            {
                case CssPropertyId.Width: builder.SetWidth(size); break;
                case CssPropertyId.Height: builder.SetHeight(size); break;
                case CssPropertyId.MinWidth: builder.SetMinWidth(size); break;
                case CssPropertyId.MaxWidth: builder.SetMaxWidth(size); break;
                case CssPropertyId.MinHeight: builder.SetMinHeight(size); break;
                case CssPropertyId.MaxHeight: builder.SetMaxHeight(size); break;
                case CssPropertyId.Top: builder.SetTop(size); break;
                case CssPropertyId.Right: builder.SetRight(size); break;
                case CssPropertyId.Bottom: builder.SetBottom(size); break;
                case CssPropertyId.Left: builder.SetLeft(size); break;
                case CssPropertyId.Opacity: builder.SetOpacity(Math.Clamp(item.Number, 0f, 1f)); break;
                default: return false;
            }
        }
        result = builder.AnyGroupOwned ? new ComputedStyle(builder) : baseStyle;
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
