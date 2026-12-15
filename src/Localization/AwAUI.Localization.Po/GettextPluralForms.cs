using System;
using System.Globalization;

namespace AwAUI.Localization.Po;

/// <summary>
/// gettext 头部 <c>Plural-Forms: nplurals=3; plural=(n%10==1 &amp;&amp; n%100!=11 ? 0 : ...);</c> 的解析与求值。
/// 表达式被编译为闭包树（不使用反射或 <c>System.Linq.Expressions</c>），支持 C 语言的
/// <c>?: || &amp;&amp; == != &lt; &lt;= &gt; &gt;= + - * / % !</c> 与括号。
/// </summary>
public sealed class GettextPluralForms
{
    readonly Func<long, long> _eval;

    GettextPluralForms(int nplurals, Func<long, long> eval, string expression)
    {
        NPlurals = nplurals;
        _eval = eval;
        Expression = expression;
    }

    /// <summary>gettext 的默认规则（未提供 Plural-Forms 时）：<c>nplurals=2; plural=(n != 1);</c>。</summary>
    public static GettextPluralForms Germanic { get; } = new(2, static n => n != 1 ? 1 : 0, "n != 1");

    /// <summary>复数形式数量。</summary>
    public int NPlurals { get; }

    /// <summary><c>plural=</c> 表达式文本。</summary>
    public string Expression { get; }

    /// <summary>计算 <paramref name="n"/> 对应的形式下标（限制在 <c>[0, NPlurals)</c>）。</summary>
    public int GetIndex(long n)
    {
        long r = _eval(n < 0 ? -n : n);
        if (r < 0) return 0;
        return r >= NPlurals ? NPlurals - 1 : (int)r;
    }

    /// <summary>
    /// 解析 Plural-Forms 头部值（<c>nplurals=2; plural=(n != 1);</c>）。格式错误时抛出 <see cref="FormatException"/>。
    /// </summary>
    public static GettextPluralForms Parse(string value)
    {
        if (TryParse(value, out var result, out var error)) return result;
        throw new FormatException("无效的 Plural-Forms：" + error);
    }

    /// <summary>尝试解析 Plural-Forms 头部值。</summary>
    public static bool TryParse(string? value, out GettextPluralForms result) => TryParse(value, out result, out _);

    static bool TryParse(string? value, out GettextPluralForms result, out string error)
    {
        result = Germanic;
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            error = "空值";
            return false;
        }
        int nplurals = -1;
        string? expr = null;
        foreach (var part in value!.Split(';'))
        {
            var p = part.Trim();
            int eq = p.IndexOf('=');
            if (eq <= 0) continue;
            var name = p.Substring(0, eq).Trim();
            var v = p.Substring(eq + 1).Trim();
            if (name.Equals("nplurals", StringComparison.OrdinalIgnoreCase))
                int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out nplurals);
            else if (name.Equals("plural", StringComparison.OrdinalIgnoreCase))
                expr = v;
        }
        if (nplurals <= 0 || expr is null)
        {
            error = "缺少 nplurals 或 plural";
            return false;
        }
        try
        {
            var parser = new ExpressionParser(expr);
            var eval = parser.ParseTernary();
            parser.SkipWs();
            if (!parser.AtEnd) throw new FormatException("表达式末尾有多余内容：" + expr);
            result = new GettextPluralForms(nplurals, eval, expr);
            return true;
        }
        catch (FormatException e)
        {
            error = e.Message;
            return false;
        }
    }

    /// <summary>递归下降解析器：直接产出求值闭包。</summary>
    sealed class ExpressionParser
    {
        readonly string _s;
        int _p;

        public ExpressionParser(string s) => _s = s;

        public bool AtEnd => _p >= _s.Length;

        public void SkipWs()
        {
            while (_p < _s.Length && char.IsWhiteSpace(_s[_p])) _p++;
        }

        bool Accept(string token)
        {
            SkipWs();
            if (string.CompareOrdinal(_s, _p, token, 0, token.Length) == 0)
            {
                // 避免把 "<=" 当成 "<"、"==" 当成 "=" 等：由调用顺序保证先尝试长记号
                _p += token.Length;
                return true;
            }
            return false;
        }

        public Func<long, long> ParseTernary()
        {
            var cond = ParseOr();
            if (!Accept("?")) return cond;
            var a = ParseTernary();
            if (!Accept(":")) throw new FormatException("三元表达式缺少 ':'");
            var b = ParseTernary();
            return n => cond(n) != 0 ? a(n) : b(n);
        }

        Func<long, long> ParseOr()
        {
            var left = ParseAnd();
            while (Accept("||"))
            {
                var l = left;
                var r = ParseAnd();
                left = n => l(n) != 0 || r(n) != 0 ? 1 : 0;
            }
            return left;
        }

        Func<long, long> ParseAnd()
        {
            var left = ParseEquality();
            while (Accept("&&"))
            {
                var l = left;
                var r = ParseEquality();
                left = n => l(n) != 0 && r(n) != 0 ? 1 : 0;
            }
            return left;
        }

        Func<long, long> ParseEquality()
        {
            var left = ParseRelational();
            while (true)
            {
                var l = left;
                if (Accept("=="))
                {
                    var r = ParseRelational();
                    left = n => l(n) == r(n) ? 1 : 0;
                }
                else if (Accept("!="))
                {
                    var r = ParseRelational();
                    left = n => l(n) != r(n) ? 1 : 0;
                }
                else
                {
                    return left;
                }
            }
        }

        Func<long, long> ParseRelational()
        {
            var left = ParseAdditive();
            while (true)
            {
                var l = left;
                if (Accept("<="))
                {
                    var r = ParseAdditive();
                    left = n => l(n) <= r(n) ? 1 : 0;
                }
                else if (Accept(">="))
                {
                    var r = ParseAdditive();
                    left = n => l(n) >= r(n) ? 1 : 0;
                }
                else if (Accept("<"))
                {
                    var r = ParseAdditive();
                    left = n => l(n) < r(n) ? 1 : 0;
                }
                else if (Accept(">"))
                {
                    var r = ParseAdditive();
                    left = n => l(n) > r(n) ? 1 : 0;
                }
                else
                {
                    return left;
                }
            }
        }

        Func<long, long> ParseAdditive()
        {
            var left = ParseMultiplicative();
            while (true)
            {
                var l = left;
                if (Accept("+"))
                {
                    var r = ParseMultiplicative();
                    left = n => l(n) + r(n);
                }
                else if (Accept("-"))
                {
                    var r = ParseMultiplicative();
                    left = n => l(n) - r(n);
                }
                else
                {
                    return left;
                }
            }
        }

        Func<long, long> ParseMultiplicative()
        {
            var left = ParseUnary();
            while (true)
            {
                var l = left;
                if (Accept("*"))
                {
                    var r = ParseUnary();
                    left = n => l(n) * r(n);
                }
                else if (Accept("/"))
                {
                    var r = ParseUnary();
                    left = n =>
                    {
                        long d = r(n);
                        return d == 0 ? 0 : l(n) / d;
                    };
                }
                else if (Accept("%"))
                {
                    var r = ParseUnary();
                    left = n =>
                    {
                        long d = r(n);
                        return d == 0 ? 0 : l(n) % d;
                    };
                }
                else
                {
                    return left;
                }
            }
        }

        Func<long, long> ParseUnary()
        {
            SkipWs();
            if (_p < _s.Length && _s[_p] == '!' && (_p + 1 >= _s.Length || _s[_p + 1] != '='))
            {
                _p++;
                var inner = ParseUnary();
                return n => inner(n) == 0 ? 1 : 0;
            }
            if (Accept("-"))
            {
                var inner = ParseUnary();
                return n => -inner(n);
            }
            return ParsePrimary();
        }

        Func<long, long> ParsePrimary()
        {
            SkipWs();
            if (_p >= _s.Length) throw new FormatException("表达式意外结束");
            char c = _s[_p];
            if (c == '(')
            {
                _p++;
                var inner = ParseTernary();
                if (!Accept(")")) throw new FormatException("缺少 ')'");
                return inner;
            }
            if (c == 'n')
            {
                _p++;
                return static n => n;
            }
            if (char.IsDigit(c))
            {
                int start = _p;
                while (_p < _s.Length && char.IsDigit(_s[_p])) _p++;
                long value = long.Parse(_s.AsSpan(start, _p - start), NumberStyles.None, CultureInfo.InvariantCulture);
                return _ => value;
            }
            throw new FormatException("无法识别的字符 '" + c + "'");
        }
    }
}
