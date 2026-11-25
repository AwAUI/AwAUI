using AwAUI.Css.Cascade;
using AwAUI.Css.Media;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Values;

/// <summary><c>@counter-style</c> 与预定义计数器样式（CSS Counter Styles 3）。</summary>
public class CounterStyleRuleTests
{
    static CssCounterStyleRegistry Styles(string css, out List<CssDiagnostic> diagnostics, CssEnvironment? env = null)
    {
        var sheet = StyleSheet.Parse(css);
        diagnostics = sheet.Diagnostics.ToList();
        var engine = new StyleEngine(env);
        engine.AddStyleSheet(sheet);
        return engine.CounterStyles;
    }

    static CssCounterStyleRegistry Styles(string css) => Styles(css, out _);

    // ---------------- 预定义样式 ----------------

    [Theory]
    [InlineData(1, "armenian", "Ա")]
    [InlineData(11, "upper-armenian", "ԺԱ")]
    [InlineData(2, "lower-armenian", "բ")]
    [InlineData(10000, "armenian", "10000")]                       // 超出 1–9999：回退 decimal
    [InlineData(1, "georgian", "ა")]
    [InlineData(8, "georgian", "ჱ")]
    [InlineData(10000, "georgian", "ჵ")]
    [InlineData(20000, "georgian", "20000")]
    [InlineData(1, "hebrew", "א")]
    [InlineData(15, "hebrew", "טו")]                    // 15、16 的特殊写法
    [InlineData(16, "hebrew", "טז")]
    [InlineData(11000, "hebrew", "11000")]
    [InlineData(7, "bengali", "৭")]
    [InlineData(10, "khmer", "១០")]
    [InlineData(3, "tibetan", "༣")]
    [InlineData(0, "japanese-informal", "〇")]
    [InlineData(10, "japanese-informal", "十")]
    [InlineData(11, "japanese-informal", "十一")]
    [InlineData(21, "japanese-informal", "二十一")]
    [InlineData(1001, "japanese-informal", "一千一")]                // 日文丢弃所有零
    [InlineData(-5, "japanese-informal", "マイナス五")]
    [InlineData(10, "japanese-formal", "壱拾")]                      // 正式写法不省略十位的一
    [InlineData(1001, "simp-chinese-informal", "一千零一")]          // 中文：中间的零合并为一个
    [InlineData(1010, "simp-chinese-informal", "一千零一十")]
    [InlineData(110, "simp-chinese-informal", "一百一十")]
    [InlineData(1100, "simp-chinese-informal", "一千一百")]          // 末尾的零丢弃
    [InlineData(-12, "simp-chinese-formal", "负壹拾贰")]
    [InlineData(12, "trad-chinese-formal", "壹拾貳")]
    [InlineData(12, "cjk-ideographic", "十二")]
    [InlineData(10000, "trad-chinese-informal", "一〇〇〇〇")]         // 超出 ±9999：回退 cjk-decimal
    [InlineData(23, "korean-hangul-formal", "이십삼")]
    [InlineData(1, "ethiopic-numeric", "፩")]
    [InlineData(10, "ethiopic-numeric", "፲")]
    [InlineData(100, "ethiopic-numeric", "፻")]
    [InlineData(101, "ethiopic-numeric", "፻፩")]
    [InlineData(10000, "ethiopic-numeric", "፼")]
    [InlineData(12345, "ethiopic-numeric", "፼፳፫፻፵፭")]
    [InlineData(0, "ethiopic-numeric", "0")]
    [InlineData(1, "cjk-earthly-branch", "子")]
    [InlineData(13, "cjk-earthly-branch", "一三")]                   // fixed 越界：fallback 为 cjk-decimal
    [InlineData(10, "cjk-heavenly-stem", "癸")]
    [InlineData(3, "hiragana-iroha", "は")]
    [InlineData(2, "katakana-iroha", "ロ")]
    [InlineData(-3, "cjk-decimal", "-3")]                            // range 0 起：负数回退 decimal
    [InlineData(5, "Lower-Roman", "v")]                              // 预定义名称不区分 ASCII 大小写
    public void Predefined_styles(int value, string style, string expected) => Assert.Equal(expected, CssCounterStyles.Format(value, style));

    [Fact]
    public void Predefined_marker_suffixes()
    {
        var p = CssCounterStyleRegistry.Predefined;
        Assert.Equal("一、", p.MarkerText(new CssListStyleType("japanese-informal", null), 1));
        Assert.Equal("일, ", p.MarkerText(new CssListStyleType("korean-hangul-formal", null), 1));
        Assert.Equal("፩/ ", p.MarkerText(new CssListStyleType("ethiopic-numeric", null), 1));
        Assert.Equal("א. ", p.MarkerText(new CssListStyleType("hebrew", null), 1));
        Assert.True(CssCounterStyles.IsSupported("GEORGIAN"));
        Assert.False(CssCounterStyles.IsSupported("my-style"));
    }

    // ---------------- 自定义样式：各系统 ----------------

    const string Systems = """
        @counter-style thumbs { system: cyclic; symbols: "👍" "👎"; suffix: " "; }
        @counter-style fx { system: fixed 3; symbols: a b c; }
        @counter-style stars { system: symbolic; symbols: "*" "†"; }
        @counter-style xy { system: alphabetic; symbols: x y; }
        @counter-style bin { system: numeric; symbols: "0" "1"; }
        @counter-style rom { system: additive; additive-symbols: 5 V, 1 I; }
        @counter-style zero { system: additive; additive-symbols: 10 X, 0 "—"; }
        """;

    [Theory]
    [InlineData(1, "thumbs", "👍")]
    [InlineData(4, "thumbs", "👎")]
    [InlineData(0, "thumbs", "👎")]          // cyclic 对任意整数有效
    [InlineData(3, "fx", "a")]
    [InlineData(5, "fx", "c")]
    [InlineData(6, "fx", "6")]               // fixed 越界：fallback decimal
    [InlineData(2, "fx", "2")]
    [InlineData(1, "stars", "*")]
    [InlineData(3, "stars", "**")]
    [InlineData(4, "stars", "††")]
    [InlineData(0, "stars", "0")]            // symbolic 的 auto 范围从 1 起
    [InlineData(-2, "stars", "-2")]
    [InlineData(3, "xy", "xx")]
    [InlineData(7, "xy", "xxx")]
    [InlineData(5, "bin", "101")]
    [InlineData(0, "bin", "0")]
    [InlineData(-5, "bin", "-101")]
    [InlineData(7, "rom", "VII")]
    [InlineData(0, "rom", "0")]              // 没有权重 0 的符号：fallback
    [InlineData(0, "zero", "—")]
    [InlineData(25, "zero", "25")]           // 加法无法表示：fallback
    [InlineData(3, "unknown-style", "3")]    // 未定义：decimal
    public void Custom_systems(int value, string style, string expected) => Assert.Equal(expected, Styles(Systems).Format(value, style));

    [Fact]
    public void Symbolic_repetition_is_limited()
    {
        var s = Styles("@counter-style st { system: symbolic; symbols: '*'; }");
        Assert.Equal(new string('*', 60), s.Format(60, "st"));
        Assert.Equal("61", s.Format(61, "st"));
    }

    [Fact]
    public void Extends_overrides_descriptors_and_keeps_the_algorithm()
    {
        var s = Styles("""
            @counter-style paren { system: extends decimal; negative: "(" ")"; prefix: "["; suffix: "] "; }
            @counter-style small-roman { system: extends lower-roman; range: 1 5; fallback: upper-alpha; }
            @counter-style padded { system: extends decimal; pad: 3 "0"; }
            @counter-style jp { system: extends japanese-informal; suffix: "："; }
            """);
        Assert.Equal("(3)", s.Format(-3, "paren"));
        Assert.Equal("[2] ", s.MarkerText(new CssListStyleType("paren", null), 2));
        Assert.Equal("iv", s.Format(4, "small-roman"));
        Assert.Equal("F", s.Format(6, "small-roman"));
        Assert.Equal("007", s.Format(7, "padded"));
        Assert.Equal("-07", s.Format(-7, "padded"));        // 负号计入补齐长度
        Assert.Equal("1234", s.Format(1234, "padded"));
        Assert.Equal("十二：", s.MarkerText(new CssListStyleType("jp", null), 12));
        var paren = s.Get("paren")!;
        Assert.Equal(CssCounterSystem.Numeric, paren.System);
        Assert.Equal("[", paren.Prefix);
    }

    [Fact]
    public void Extends_cycles_and_unknown_targets_extend_decimal()
    {
        var s = Styles("""
            @counter-style a { system: extends b; suffix: "a"; }
            @counter-style b { system: extends a; prefix: "b"; }
            @counter-style c { system: extends a; }
            @counter-style d { system: extends nothing-here; negative: "~"; }
            """);
        Assert.Equal("5", s.Format(5, "a"));
        Assert.Equal("5a", s.MarkerText(new CssListStyleType("a", null), 5));
        Assert.Equal("b5. ", s.MarkerText(new CssListStyleType("b", null), 5));
        Assert.Equal("5a", s.MarkerText(new CssListStyleType("c", null), 5));   // 环外的样式照常扩展环上的样式
        Assert.Equal("~5", s.Format(-5, "d"));
        Assert.Equal(CssCounterSystem.Numeric, s.Get("a")!.System);
    }

    [Fact]
    public void Fallback_chains_terminate()
    {
        var s = Styles("""
            @counter-style p { system: cyclic; symbols: x; range: 1 1; fallback: q; }
            @counter-style q { system: cyclic; symbols: y; range: 2 2; fallback: p; }
            """);
        Assert.Equal("x", s.Format(1, "p"));
        Assert.Equal("y", s.Format(2, "p"));
        Assert.Equal("3", s.Format(3, "p"));
    }

    [Fact]
    public void Range_accepts_multiple_intervals_and_infinite()
    {
        var s = Styles("@counter-style r { system: cyclic; symbols: '#'; range: infinite -10, 0 0, 5 infinite; }");
        var r = s.Get("r")!;
        Assert.Equal(3, r.Range!.Count);
        Assert.Equal("infinite -10", r.Range[0].ToString());
        Assert.Equal("#", s.Format(-20, "r"));
        Assert.Equal("#", s.Format(0, "r"));
        Assert.Equal("3", s.Format(3, "r"));
        Assert.Equal("#", s.Format(100, "r"));
    }

    [Fact]
    public void Descriptors_are_exposed_and_serialized()
    {
        var s = Styles("@counter-style z { system: additive; additive-symbols: 10 X, 5 V; speak-as: numbers; pad: 2 '0'; }").Get("z")!;
        Assert.Equal(CssCounterSystem.Additive, s.System);
        Assert.Equal(new[] { "10 \"X\"", "5 \"V\"" }, s.AdditiveSymbols.Select(a => a.ToString()));
        Assert.Equal("numbers", s.SpeakAs);
        Assert.Equal(2, s.PadLength);
        Assert.Equal("decimal", s.Fallback);
        Assert.Equal(". ", s.Suffix);
    }

    // ---------------- 解析与诊断 ----------------

    [Theory]
    [InlineData("@counter-style none { system: cyclic; symbols: x; }")]
    [InlineData("@counter-style inherit { system: cyclic; symbols: x; }")]
    [InlineData("@counter-style decimal { system: cyclic; symbols: x; }")]          // 不能重新定义
    [InlineData("@counter-style DISC { system: cyclic; symbols: x; }")]
    [InlineData("@counter-style a b { system: cyclic; symbols: x; }")]
    [InlineData("@counter-style { system: cyclic; symbols: x; }")]
    public void Invalid_preludes_drop_the_rule(string css)
    {
        var sheet = StyleSheet.Parse(css);
        Assert.Empty(sheet.Rules);
        Assert.Contains(sheet.Diagnostics, d => d.Code == CssDiagnosticCodes.InvalidAtRule && d.Severity == CssDiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("system: cyclic")]                                      // 缺少 symbols
    [InlineData("system: alphabetic; symbols: a")]                      // 字母系统至少两个符号
    [InlineData("system: additive; additive-symbols: 1 a, 5 b")]        // 权重不递减：描述符无效 → 缺少 additive-symbols
    [InlineData("system: extends decimal; symbols: a")]                 // extends 不能给 symbols
    [InlineData("symbols: url(a.png)")]                                 // 图像符号不支持
    public void Invalid_definitions_do_not_define_a_style(string body)
    {
        var sheet = StyleSheet.Parse($"@counter-style s {{ {body} }}");
        var rule = Assert.IsType<CssCounterStyleRule>(Assert.Single(sheet.Rules));
        Assert.Null(rule.Style);
        Assert.Contains(sheet.Diagnostics, d => d.Message.Contains("@counter-style s"));
        var engine = new StyleEngine();
        engine.AddStyleSheet(sheet);
        Assert.Null(engine.CounterStyles.Get("s"));
        Assert.Equal("4", engine.CounterStyles.Format(4, "s"));
    }

    [Fact]
    public void Invalid_descriptors_are_ignored_with_a_warning()
    {
        var sheet = StyleSheet.Parse("@counter-style s { system: cyclic; symbols: x; suffix: 1 2; pad: -1 '0'; bogus: 1; }");
        var rule = Assert.IsType<CssCounterStyleRule>(Assert.Single(sheet.Rules));
        Assert.NotNull(rule.Style);
        Assert.Equal(". ", rule.Style!.Suffix);
        Assert.Equal(3, sheet.Diagnostics.Count(d => d.Severity == CssDiagnosticSeverity.Warning));
        Assert.Equal(CssRuleKind.CounterStyle, rule.Kind);
    }

    [Fact]
    public void Counter_style_rules_are_not_reported_as_unsupported()
    {
        var sheet = StyleSheet.Parse("@counter-style s { system: cyclic; symbols: x; } ol { list-style: s; }");
        Assert.DoesNotContain(sheet.Diagnostics, d => d.Code == CssDiagnosticCodes.UnsupportedAtRule);
        var engine = new StyleEngine();
        var cs = engine.AddStyleSheet(sheet);
        engine.Resolve(new El("ol"), null);
        Assert.Empty(cs.Diagnostics);
    }

    [Fact]
    public void Names_other_than_predefined_are_case_sensitive()
    {
        var s = Styles("@counter-style Foo { system: cyclic; symbols: F; } @counter-style foo { system: cyclic; symbols: f; }");
        Assert.Equal("F", s.Format(1, "Foo"));
        Assert.Equal("f", s.Format(1, "foo"));
        Assert.Equal("1", s.Format(1, "FOO"));
    }

    // ---------------- 级联 ----------------

    [Fact]
    public void Later_rules_layers_and_origins_decide_the_winner()
    {
        var engine = new StyleEngine();
        engine.AddStyleSheet(StyleSheet.Parse("@counter-style s { system: cyclic; symbols: ua; }"), CascadeOrigin.UserAgent);
        engine.AddStyleSheet(StyleSheet.Parse("""
            @counter-style s { system: cyclic; symbols: one; }
            @layer base { @counter-style s { system: cyclic; symbols: layered; } }
            @counter-style s { system: cyclic; symbols: two; }
            @counter-style lower-roman { system: cyclic; symbols: R; }
            """));
        Assert.Equal("two", engine.CounterStyles.Format(1, "s"));       // 未分层的高于分层的，作者来源高于 UA
        Assert.Equal("R", engine.CounterStyles.Format(4, "lower-roman")); // 可以覆盖（可重定义的）预定义样式
    }

    [Fact]
    public void Media_conditions_are_evaluated_against_the_environment()
    {
        var env = new CssEnvironment(new MediaEnvironment { Width = 400, Height = 300 });
        var engine = new StyleEngine(env);
        engine.AddStyleSheet(StyleSheet.Parse("""
            @counter-style s { system: cyclic; symbols: narrow; }
            @media (min-width: 600px) { @counter-style s { system: cyclic; symbols: wide; } }
            """));
        var styles = engine.CounterStyles;
        Assert.Equal("narrow", styles.Format(1, "s"));
        env.Media.Width = 800;
        engine.EnvironmentChanged();
        Assert.Same(styles, engine.CounterStyles);
        Assert.Equal("wide", styles.Format(1, "s"));
    }

    [Fact]
    public void Registry_is_replaced_when_style_sheets_change()
    {
        var engine = new StyleEngine();
        Assert.Same(CssCounterStyleRegistry.Predefined, engine.CounterStyles);   // 没有 @counter-style：零开销
        var cs = engine.AddStyleSheet(StyleSheet.Parse("@counter-style s { system: cyclic; symbols: a; }"));
        var first = engine.CounterStyles;
        Assert.NotSame(CssCounterStyleRegistry.Predefined, first);
        Assert.True(first.HasDefinedStyles);
        Assert.Equal("a", first.Format(1, "s"));
        engine.ReplaceStyleSheet(cs, StyleSheet.Parse("@counter-style s { system: cyclic; symbols: b; }"));
        Assert.NotSame(first, engine.CounterStyles);
        Assert.Equal("b", engine.CounterStyles.Format(1, "s"));
    }
}
