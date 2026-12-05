using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Syntax;
using AwAUI.Css.Values;

namespace AwAUI.UI;

internal static partial class BoxPainter
{
    /// <summary>
    /// mask-position / mask-size / mask-repeat 的计算值在样式层保留为规范化文本（这三个属性只有渲染层使用）。
    /// 这里在首次绘制某个计算样式时解析一次；长度在绘制时按元素的字体与视口环境求值。
    /// </summary>
    sealed class MaskGeometry
    {
        public static readonly MaskGeometry Initial = new(
            new[] { MaskPosition.Initial }, new[] { CssBackgroundRepeat.Repeat }, new[] { MaskSize.Auto });

        public readonly MaskPosition[] Positions;
        public readonly CssBackgroundRepeat[] Repeats;
        public readonly MaskSize[] Sizes;

        MaskGeometry(MaskPosition[] positions, CssBackgroundRepeat[] repeats, MaskSize[] sizes)
        {
            Positions = positions;
            Repeats = repeats;
            Sizes = sizes;
        }

        public MaskPosition Position(int i) => Positions[i % Positions.Length];
        public CssBackgroundRepeat Repeat(int i) => Repeats[i % Repeats.Length];
        public MaskSize Size(int i) => Sizes[i % Sizes.Length];

        public static MaskGeometry Parse(ComputedStyle style)
        {
            var positions = ParseList(style.MaskPosition, ParsePosition, MaskPosition.Initial);
            var repeats = ParseList(style.MaskRepeat, ParseRepeat, CssBackgroundRepeat.Repeat);
            var sizes = ParseList(style.MaskSize, ParseSize, MaskSize.Auto);
            return new MaskGeometry(positions, repeats, sizes);
        }

        static T[] ParseList<T>(string text, Func<IReadOnlyList<CssComponentValue>, T?> parse, T initial) where T : struct
        {
            var items = SplitItems(text);
            if (items.Count == 0) return new[] { initial };
            var result = new T[items.Count];
            for (int i = 0; i < items.Count; i++) result[i] = parse(items[i]) ?? initial;
            return result;
        }

        static List<List<CssComponentValue>> SplitItems(string text)
        {
            var values = CssComponentValue.ParseList(text ?? string.Empty);
            var result = new List<List<CssComponentValue>>();
            var current = new List<CssComponentValue>();
            foreach (var v in values)
            {
                if (v is CssToken { Type: CssTokenType.Comma })
                {
                    AddItem(result, current);
                    continue;
                }
                current.Add(v);
            }
            AddItem(result, current);
            return result;
        }

        static void AddItem(List<List<CssComponentValue>> result, List<CssComponentValue> item)
        {
            Trim(item);
            if (item.Count > 0) result.Add(new List<CssComponentValue>(item));
            item.Clear();
        }

        static void Trim(List<CssComponentValue> item)
        {
            while (item.Count > 0 && item[0] is CssToken { Type: CssTokenType.Whitespace }) item.RemoveAt(0);
            while (item.Count > 0 && item[item.Count - 1] is CssToken { Type: CssTokenType.Whitespace }) item.RemoveAt(item.Count - 1);
        }

        static List<CssComponentValue> Terms(IReadOnlyList<CssComponentValue> values)
        {
            var result = new List<CssComponentValue>();
            foreach (var v in values)
                if (v is not CssToken { Type: CssTokenType.Whitespace }) result.Add(v);
            return result;
        }

        // ------------------------------------------------------------ repeat

        static CssBackgroundRepeat? ParseRepeat(IReadOnlyList<CssComponentValue> values)
        {
            var t = Terms(values);
            if (t.Count is < 1 or > 2 || t[0] is not CssToken first || first.Type != CssTokenType.Ident) return null;
            var k = CssSerializer.ToAsciiLower(first.Value);
            if (k == "repeat-x" && t.Count == 1) return new CssBackgroundRepeat(CssBackgroundRepeatStyle.Repeat, CssBackgroundRepeatStyle.NoRepeat);
            if (k == "repeat-y" && t.Count == 1) return new CssBackgroundRepeat(CssBackgroundRepeatStyle.NoRepeat, CssBackgroundRepeatStyle.Repeat);
            if (RepeatStyle(k) is not { } x) return null;
            var y = x;
            if (t.Count == 2)
            {
                if (t[1] is not CssToken second || second.Type != CssTokenType.Ident || RepeatStyle(CssSerializer.ToAsciiLower(second.Value)) is not { } sy) return null;
                y = sy;
            }
            return new CssBackgroundRepeat(x, y);
        }

        static CssBackgroundRepeatStyle? RepeatStyle(string k) => k switch
        {
            "repeat" => CssBackgroundRepeatStyle.Repeat,
            "space" => CssBackgroundRepeatStyle.Space,
            "round" => CssBackgroundRepeatStyle.Round,
            "no-repeat" => CssBackgroundRepeatStyle.NoRepeat,
            _ => null,
        };

        // ------------------------------------------------------------ size

        static MaskSize? ParseSize(IReadOnlyList<CssComponentValue> values)
        {
            var t = Terms(values);
            if (t.Count is < 1 or > 2) return null;
            if (t.Count == 1 && t[0] is CssToken { Type: CssTokenType.Ident } id)
            {
                if (id.IsIdent("cover")) return MaskSize.Cover;
                if (id.IsIdent("contain")) return MaskSize.Contain;
            }
            var width = SizeComponent(t[0], out bool autoWidth);
            if (width is null && !autoWidth) return null;
            LengthExpression? height = null;
            bool autoHeight = true;
            if (t.Count == 2)
            {
                height = SizeComponent(t[1], out autoHeight);
                if (height is null && !autoHeight) return null;
            }
            return new ExplicitMaskSize(width, height);
        }

        static LengthExpression? SizeComponent(CssComponentValue v, out bool auto)
        {
            auto = v is CssToken { Type: CssTokenType.Ident } id && id.IsIdent("auto");
            if (auto) return null;
            return IsLengthComponent(v) ? new LengthExpression(new[] { v }, false) : null;
        }

        static bool IsLengthComponent(CssComponentValue v) =>
            v is CssToken { Type: CssTokenType.Dimension or CssTokenType.Percentage or CssTokenType.Number }
            || v is CssFunction f && IsMathFunction(f.Name)
            || v is CssSimpleBlock { Open: '(' };

        static bool IsMathFunction(string name)
        {
            var n = CssSerializer.ToAsciiLower(name);
            return n is "calc" or "min" or "max" or "clamp";
        }

        // ------------------------------------------------------------ position（CSS Backgrounds 3 的 1/2/3/4 值语法）

        static MaskPosition? ParsePosition(IReadOnlyList<CssComponentValue> values)
        {
            var t = Terms(values);
            if (t.Count is < 1 or > 4) return null;
            var items = new (string? Keyword, LengthExpression? Length)[4];
            int count = 0;
            foreach (var v in t)
            {
                if (v is CssToken { Type: CssTokenType.Ident } id)
                {
                    var k = CssSerializer.ToAsciiLower(id.Value);
                    if (k is not ("left" or "right" or "top" or "bottom" or "center")) return null;
                    items[count++] = (k, null);
                }
                else
                {
                    if (!IsLengthComponent(v)) return null;
                    items[count++] = (null, new LengthExpression(new[] { v }, false));
                }
            }
            LengthExpression x, y;
            switch (count)
            {
                case 1:
                {
                    var (k, l) = items[0];
                    if (l is not null) { x = l; y = MaskPosition.Center; break; }
                    if (k is "top" or "bottom") { x = MaskPosition.Center; y = Edge(k!, null); break; }
                    x = Edge(k!, null);
                    y = MaskPosition.Center;
                    break;
                }
                case 2:
                {
                    var (k1, l1) = items[0];
                    var (k2, l2) = items[1];
                    if (k1 is "top" or "bottom" || k2 is "left" or "right")
                    {
                        if (l1 is not null || l2 is not null) return null;
                        if (k1 is "left" or "right" || k2 is "top" or "bottom") return null;
                        (k1, k2) = (k2, k1);
                    }
                    x = l1 ?? Edge(k1!, null);
                    y = l2 ?? Edge(k2!, null);
                    break;
                }
                case 3:
                {
                    var (k1, _) = items[0];
                    var (k2, l2) = items[1];
                    var (k3, l3) = items[2];
                    if (k1 is null) return null;
                    string a, b;
                    LengthExpression? aOff, bOff;
                    if (l2 is not null && k3 is not null) { a = k1; aOff = l2; b = k3; bOff = null; }
                    else if (k2 is not null && l3 is not null) { a = k1; aOff = null; b = k2; bOff = l3; }
                    else return null;
                    return Pair(a, aOff, b, bOff);
                }
                default:
                {
                    var (k1, l1) = items[0];
                    var (k2, l2) = items[1];
                    var (k3, l3) = items[2];
                    var (k4, l4) = items[3];
                    if (k1 is null || l1 is not null || k2 is not null || l2 is null || k3 is null || l3 is not null || k4 is not null || l4 is null)
                        return null;
                    return Pair(k1, l2, k3, l4);
                }
            }
            return new MaskPosition(x, y);

            static MaskPosition? Pair(string a, LengthExpression? aOff, string b, LengthExpression? bOff)
            {
                if ((aOff is not null && a == "center") || (bOff is not null && b == "center")) return null;
                if (a is "top" or "bottom" || b is "left" or "right")
                {
                    (a, b) = (b, a);
                    (aOff, bOff) = (bOff, aOff);
                }
                if (a is not ("left" or "right" or "center") || b is not ("top" or "bottom" or "center")) return null;
                return new MaskPosition(Edge(a, aOff), Edge(b, bOff));
            }

            static LengthExpression Edge(string keyword, LengthExpression? offset)
            {
                if (keyword is "right" or "bottom")
                    return offset is null ? LengthExpression.Full : new LengthExpression(offset.Values, true);
                if (keyword == "center") return MaskPosition.Center;
                return offset ?? LengthExpression.Zero;
            }
        }
    }

    /// <summary>mask-position 一层：两个轴各一个长度百分比表达式；right/bottom 带偏移时以 <c>100% - 偏移</c> 表示。</summary>
    readonly struct MaskPosition
    {
        public static readonly LengthExpression Zero = LengthExpression.Zero;
        public static readonly LengthExpression Center = LengthExpression.Percent(50);
        public static readonly MaskPosition Initial = new(LengthExpression.Zero, LengthExpression.Zero);

        public readonly LengthExpression X;
        public readonly LengthExpression Y;

        public MaskPosition(LengthExpression x, LengthExpression y)
        {
            X = x;
            Y = y;
        }
    }

    /// <summary>绘制时求值的长度百分比表达式。计算值字符串已在样式层通过语法校验；这里支持 calc/min/max/clamp 的常用算术形式。</summary>
    sealed class LengthExpression
    {
        public static readonly LengthExpression Zero = new(null, false, 0, 0);
        public static readonly LengthExpression Full = new(null, false, 0, 100);
        public static LengthExpression Percent(double percent) => new(null, false, 0, percent);

        public readonly IReadOnlyList<CssComponentValue>? Values;
        public readonly bool Invert;
        readonly double _px;
        readonly double _percent;

        public LengthExpression(IReadOnlyList<CssComponentValue>? values, bool invert, double px = 0, double percent = 0)
        {
            Values = values;
            Invert = invert;
            _px = px;
            _percent = percent;
        }

        public float Resolve(float basis, in LengthContext context)
        {
            double v = Values is null ? _px + _percent / 100 * basis : Evaluator.Evaluate(Values, basis, context);
            if (Invert) v = basis - v;
            if (double.IsNaN(v)) return 0;
            if (v > 1e7) return 1e7f;
            if (v < -1e7) return -1e7f;
            return (float)v;
        }

        /// <summary>calc 表达式的简化求值器。绘制时百分比基准已知，因此百分比直接换算为 px；乘除按数值运算（合法的长度表达式结果仍是长度）。</summary>
        static class Evaluator
        {
            public static double Evaluate(IReadOnlyList<CssComponentValue> values, float basis, in LengthContext context)
                => EvaluateSlice(values, 0, values.Count, basis, context);

            static double EvaluateSlice(IReadOnlyList<CssComponentValue> t, int start, int end, float basis, in LengthContext context)
            {
                int i = start;
                SkipWhitespace(t, ref i, end);
                double result = Expr(t, ref i, end, 0, basis, context);
                SkipWhitespace(t, ref i, end);
                return i == end ? result : double.NaN;
            }

            static void SkipWhitespace(IReadOnlyList<CssComponentValue> t, ref int i, int end)
            {
                while (i < end && t[i] is CssToken { Type: CssTokenType.Whitespace }) i++;
            }

            static double Expr(IReadOnlyList<CssComponentValue> t, ref int i, int end, int minPrec, float basis, in LengthContext context)
            {
                double left = Unary(t, ref i, end, basis, context);
                while (true)
                {
                    SkipWhitespace(t, ref i, end);
                    if (i >= end || t[i] is not CssToken { Type: CssTokenType.Delim } op) break;
                    int prec = op.Delim is '+' or '-' ? 1 : op.Delim is '*' or '/' ? 2 : 0;
                    if (prec < minPrec || prec == 0) break;
                    i++;
                    SkipWhitespace(t, ref i, end);
                    double right = Expr(t, ref i, end, prec + 1, basis, context);
                    left = op.Delim switch
                    {
                        '+' => left + right,
                        '-' => left - right,
                        '*' => left * right,
                        _ => right == 0 ? double.NaN : left / right,
                    };
                }
                return left;
            }

            static double Unary(IReadOnlyList<CssComponentValue> t, ref int i, int end, float basis, in LengthContext context)
            {
                SkipWhitespace(t, ref i, end);
                if (i < end && t[i] is CssToken { Type: CssTokenType.Delim } d && d.Delim is '+' or '-')
                {
                    char sign = d.Delim;
                    i++;
                    double v = Unary(t, ref i, end, basis, context);
                    return sign == '-' ? -v : v;
                }
                if (i >= end) return double.NaN;
                return Primary(t[i++], basis, context);
            }

            static double Primary(CssComponentValue v, float basis, in LengthContext context)
            {
                switch (v)
                {
                    case CssToken { Type: CssTokenType.Number, Number: var number }:
                        return number;
                    case CssToken { Type: CssTokenType.Percentage, Number: var pct }:
                        return pct / 100 * basis;
                    case CssToken { Type: CssTokenType.Dimension, Number: var number, Unit: var unit }:
                        return CssLength.TryParseUnit(unit, out var u) ? new CssLength(number, u).ToPx(context) : double.NaN;
                    case CssSimpleBlock { Open: '(' } block:
                        return EvaluateSlice(block.Values, 0, block.Values.Count, basis, context);
                    case CssFunction f:
                        return Function(f, basis, context);
                    default:
                        return double.NaN;
                }
            }

            static double Function(CssFunction f, float basis, in LengthContext context)
            {
                var args = f.Arguments;
                int count = args.Count;
                if (string.Equals(f.Name, "calc", StringComparison.OrdinalIgnoreCase))
                {
                    for (int k = 0; k < count; k++)
                        if (args[k] is CssToken { Type: CssTokenType.Comma }) return double.NaN;
                    return EvaluateSlice(args, 0, count, basis, context);
                }

                bool isMin = string.Equals(f.Name, "min", StringComparison.OrdinalIgnoreCase);
                if (isMin || string.Equals(f.Name, "max", StringComparison.OrdinalIgnoreCase))
                {
                    int segStart = 0;
                    bool hasResult = false;
                    double result = double.NaN;
                    for (int k = 0; k <= count; k++)
                    {
                        if (k < count && args[k] is not CssToken { Type: CssTokenType.Comma }) continue;
                        double v = EvaluateSlice(args, segStart, k, basis, context);
                        result = !hasResult ? v : isMin ? Math.Min(result, v) : Math.Max(result, v);
                        hasResult = true;
                        segStart = k + 1;
                    }
                    return result;
                }

                if (string.Equals(f.Name, "clamp", StringComparison.OrdinalIgnoreCase))
                {
                    int c1 = -1, c2 = -1;
                    for (int k = 0; k < count; k++)
                    {
                        if (args[k] is not CssToken { Type: CssTokenType.Comma }) continue;
                        if (c1 < 0) c1 = k;
                        else if (c2 < 0) c2 = k;
                        else return double.NaN;
                    }
                    if (c1 < 0 || c2 < 0) return double.NaN;
                    double minV = EvaluateSlice(args, 0, c1, basis, context);
                    double prefV = EvaluateSlice(args, c1 + 1, c2, basis, context);
                    double maxV = EvaluateSlice(args, c2 + 1, count, basis, context);
                    return Math.Max(minV, Math.Min(prefV, maxV));
                }

                return double.NaN;
            }
        }
    }

    readonly record struct ExplicitMaskSize(LengthExpression? Width, LengthExpression? Height);
    readonly struct CoverMaskSize;
    readonly struct ContainMaskSize;

    [System.Runtime.CompilerServices.Union]
    readonly struct MaskSize
    {
        const byte TagExplicit = 0, TagCover = 1, TagContain = 2;
        readonly byte _tag;
        readonly LengthExpression? _width;
        readonly LengthExpression? _height;

        public MaskSize(ExplicitMaskSize e) { _tag = TagExplicit; _width = e.Width; _height = e.Height; }
        public MaskSize(CoverMaskSize _) { _tag = TagCover; _width = null; _height = null; }
        public MaskSize(ContainMaskSize _) { _tag = TagContain; _width = null; _height = null; }

        public static readonly MaskSize Auto = default;
        public static readonly MaskSize Cover = new(default(CoverMaskSize));
        public static readonly MaskSize Contain = new(default(ContainMaskSize));

        public bool HasValue => true;

        public object? Value => _tag switch
        {
            TagCover => default(CoverMaskSize),
            TagContain => default(ContainMaskSize),
            _ => new ExplicitMaskSize(_width, _height),
        };

        public bool TryGetValue(out ExplicitMaskSize value)
        {
            if (_tag == TagExplicit) { value = new ExplicitMaskSize(_width, _height); return true; }
            value = default;
            return false;
        }

        public bool TryGetValue(out CoverMaskSize value) { value = default; return _tag == TagCover; }
        public bool TryGetValue(out ContainMaskSize value) { value = default; return _tag == TagContain; }
    }
}
