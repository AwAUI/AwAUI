using AwAUI.Css.Media;
using AwAUI.Css.Values;
using static AwAUI.Css.UnitTests.Values.ValueTestHelper;

namespace AwAUI.Css.UnitTests.Values;

/// <summary>CSS Values 4 §10 的数学函数：round/mod/rem/abs/sign、三角函数与 pow/sqrt/hypot/log/exp。</summary>
public class MathFunctionTests
{
    static string Margin(string value) => Text("margin-left", value, null, "font-size: 20px;");

    /// <summary>顶层的 ±∞ 钳制到有限上限（CalcMath.MaxFinite，单精度存储）后的计算值文本。</summary>
    static string Clamped(string text) => text.Replace("E+", "e+").Replace("1.0000000150474662e+30px", "1e+30px");

    // ================= 阶梯函数 =================

    [Theory]
    [InlineData("round(17px, 5px)", "15px")]
    [InlineData("round(18px, 5px)", "20px")]
    [InlineData("round(17.5px, 5px)", "20px")]          // 距离相等取较大的倍数
    [InlineData("round(-17.5px, 5px)", "-15px")]        // 距离相等向 +∞
    [InlineData("round(nearest, 12px, 5px)", "10px")]
    [InlineData("round(up, 11px, 5px)", "15px")]
    [InlineData("round(down, 14px, 5px)", "10px")]
    [InlineData("round(to-zero, -14px, 5px)", "-10px")]
    [InlineData("round(to-zero, 14px, 5px)", "10px")]
    [InlineData("round(down, -11px, 5px)", "-15px")]
    [InlineData("round(17px, -5px)", "15px")]           // 步长的符号无关
    [InlineData("round(1em, 3px)", "21px")]             // em 在计算值阶段换算后再取整
    [InlineData("calc(round(2.5) * 1px)", "3px")]       // 数可以省略步长（默认 1）
    [InlineData("calc(round(down, 2.7) * 1px)", "2px")]
    [InlineData("calc(1px * round(e))", "3px")]
    [InlineData("ROUND(UP, 11px, 5px)", "15px")]
    public void Round(string value, string expected) => Assert.Equal(expected, Margin(value));

    [Theory]
    [InlineData("mod(18px, 5px)", "3px")]
    [InlineData("mod(-18px, 5px)", "2px")]              // 与 B 同号
    [InlineData("mod(18px, -5px)", "-2px")]
    [InlineData("rem(18px, 5px)", "3px")]
    [InlineData("rem(-18px, 5px)", "-3px")]             // 与 A 同号
    [InlineData("rem(18px, -5px)", "3px")]
    [InlineData("mod(1em, 6px)", "2px")]
    [InlineData("calc(mod(7, 3) * 1px)", "1px")]
    [InlineData("calc(1px * rem(-7, 3))", "-1px")]
    public void Mod_and_rem(string value, string expected) => Assert.Equal(expected, Margin(value));

    [Theory]
    [InlineData("abs(-12px)", "12px")]
    [InlineData("abs(calc(5px - 1em))", "15px")]
    [InlineData("calc(10px * sign(-3px))", "-10px")]
    [InlineData("calc(10px * sign(3em))", "10px")]
    [InlineData("calc(10px * sign(0px))", "0px")]
    [InlineData("calc(10px * sign(-2))", "-10px")]
    public void Abs_and_sign(string value, string expected) => Assert.Equal(expected, Margin(value));

    // ================= 三角函数 =================

    [Theory]
    [InlineData("calc(100px * sin(30deg))", "50px")]
    [InlineData("calc(100px * sin(90deg))", "100px")]
    [InlineData("calc(100px * cos(60deg))", "50px")]
    [InlineData("calc(100px * cos(0.25turn))", "0px")]       // 90° 的整数倍精确求值
    [InlineData("calc(100px * sin(180deg))", "0px")]
    [InlineData("calc(100px * tan(45deg))", "100px")]
    [InlineData("calc(100px * sin(pi / 2))", "100px")]       // 数按弧度
    [InlineData("calc(100px * cos(pi))", "-100px")]
    [InlineData("calc(1px * tan(90deg))", "1e+30px")]        // 渐近线：+∞，钳制到有限上限
    public void Trigonometric(string value, string expected)
        => Assert.Equal(expected, Clamped(Margin(value)));

    [Theory]
    [InlineData("asin(1)", "90deg")]
    [InlineData("acos(-1)", "180deg")]
    [InlineData("atan(1)", "45deg")]
    [InlineData("atan2(1, 1)", "45deg")]
    [InlineData("atan2(1px, -1px)", "135deg")]
    [InlineData("atan2(-1em, 0px)", "-90deg")]
    [InlineData("atan2(0, -1)", "180deg")]
    [InlineData("calc(atan(infinity) / 2)", "45deg")]
    [InlineData("calc(asin(0.5) + 60deg)", "90deg")]
    public void Inverse_trigonometric_functions_return_angles(string value, string expected)
        => Assert.Equal(expected, Text("rotate", value));

    [Fact]
    public void Angle_results_feed_angle_contexts()
    {
        Assert.Equal("hue-rotate(90deg)", Text("filter", "hue-rotate(acos(0))"));
        Assert.Equal("rotate(30deg)", Text("transform", "rotate(round(32deg, 15deg))"));
    }

    // ================= 指数函数 =================

    [Theory]
    [InlineData("calc(1px * pow(2, 10))", "1024px")]
    [InlineData("calc(1px * sqrt(16))", "4px")]
    [InlineData("calc(1px * hypot(3, 4))", "5px")]
    [InlineData("hypot(3px, 4px)", "5px")]
    [InlineData("hypot(-7px)", "7px")]
    [InlineData("hypot(0.15em, 4px)", "5px")]
    [InlineData("calc(1px * log(e))", "1px")]
    [InlineData("calc(1px * log(8, 2))", "3px")]
    [InlineData("calc(1px * exp(0))", "1px")]
    [InlineData("calc(1px * pow(sqrt(2), 2))", "2px")]
    public void Exponential(string value, string expected) => Assert.Equal(expected, Margin(value));

    [Fact]
    public void Number_contexts()
    {
        Assert.Equal("0.5", Text("opacity", "round(0.46, 0.1)"));
        Assert.Equal("0.6", Text("opacity", "round(55%, 10%)"));      // opacity 中百分比即数
        Assert.Equal("3", Text("z-index", "round(up, 2.1)"));
        Assert.Equal("2", Text("flex-grow", "abs(-2)"));
        Assert.Equal("4", Text("flex-grow", "hypot(pow(2, 2))"));
        Assert.Equal("1", Text("flex-grow", "sign(5)"));
    }

    // ================= NaN 与无穷 =================

    [Theory]
    [InlineData("round(5px, 0px)", "0px")]                   // B = 0 → NaN → 0
    [InlineData("mod(5px, 0px)", "0px")]
    [InlineData("rem(5px, 0px)", "0px")]
    [InlineData("calc(1px * mod(infinity, 2))", "0px")]      // A 无穷 → NaN
    [InlineData("calc(1px * rem(5, infinity))", "5px")]      // rem：B 无穷 → A
    [InlineData("calc(1px * mod(5, infinity))", "5px")]      // mod：同号 → A
    [InlineData("calc(1px * mod(-5, infinity))", "0px")]     // mod：异号 → NaN
    [InlineData("calc(1px * round(5, infinity))", "0px")]
    [InlineData("calc(1px * round(up, 5, infinity))", "1e+30px")]
    [InlineData("calc(1px * round(down, -5, infinity))", "-1e+30px")]
    [InlineData("calc(1px * round(infinity, 5))", "1e+30px")]
    [InlineData("calc(1px * round(infinity, infinity))", "0px")]
    [InlineData("calc(1px * sqrt(-1))", "0px")]
    [InlineData("calc(1px * asin(2) / 1deg)", "0px")]
    [InlineData("calc(1px * log(0))", "-1e+30px")]
    [InlineData("calc(1px * pow(10, 400))", "1e+30px")]
    [InlineData("calc(1px * hypot(infinity, NaN))", "1e+30px")]
    [InlineData("calc(1px * sign(NaN))", "0px")]
    [InlineData("calc(1px * tan(-90deg))", "-1e+30px")]
    public void NaN_and_infinity(string value, string expected)
        => Assert.Equal(expected, Clamped(Margin(value)));

    [Fact]
    public void Signed_zero_is_preserved_inside_the_expression()
    {
        // round(-0.4) = -0 → 1 / -0 = -∞（若丢了符号会得到 +∞）
        Assert.Equal("-1e+30px", Clamped(Margin("calc(1px / round(-0.4))")));
        Assert.Equal("-1e+30px", Clamped(Margin("calc(1px / sign(-0))")));
        Assert.Equal("-1e+30px", Clamped(Margin("calc(1px / sin(-0deg))")));
    }

    [Fact]
    public void Evaluation_helpers_follow_the_spec_tables()
    {
        Assert.True(double.IsNaN(CalcFunctions.Round(CalcFunctionKind.RoundNearest, 1, 0)));
        Assert.Equal(double.NegativeInfinity, CalcFunctions.Round(CalcFunctionKind.RoundUp, double.NegativeInfinity, 2));
        Assert.True(IsNegativeZero(CalcFunctions.Round(CalcFunctionKind.RoundUp, -3, double.PositiveInfinity)));
        Assert.Equal(0.0, CalcFunctions.Round(CalcFunctionKind.RoundDown, 3, double.PositiveInfinity));
        Assert.True(IsNegativeZero(CalcFunctions.Round(CalcFunctionKind.RoundToZero, -3, 5)));
        Assert.True(double.IsNaN(CalcFunctions.Mod(0.0, double.NegativeInfinity)));   // 异号的 0
        Assert.True(IsNegativeZero(CalcFunctions.Mod(-0.0, double.NegativeInfinity)));
        Assert.Equal(-2, CalcFunctions.Rem(-2, double.NegativeInfinity));
        Assert.True(IsNegativeZero(CalcFunctions.Sign(-0.0)));
        Assert.True(double.IsNaN(CalcFunctions.Sign(double.NaN)));
    }

    static bool IsNegativeZero(double v) => v == 0 && BitConverter.DoubleToInt64Bits(v) < 0;

    // ================= 百分比：保留为表达式树 =================

    [Fact]
    public void Percentages_are_kept_as_a_tree_until_layout()
    {
        var w = Compute("width", "round(50%, 10px)").Width.Value;
        Assert.NotNull(w.Calc);
        Assert.Equal("round(50%, 10px)", w.ToString());
        Assert.Equal(60f, w.Resolve(115));     // 57.5 → 60
        Assert.Equal(50f, w.Resolve(104));

        var m = Compute("margin-left", "mod(100%, 30px)").MarginLeft.Value;
        Assert.Equal("mod(100%, 30px)", m.ToString());
        Assert.Equal(10f, m.Resolve(100));

        var up = Compute("width", "round(up, calc(50% + 1em), 8px)", extra: "font-size: 10px;").Width.Value;
        Assert.Equal("round(up, calc(50% + 10px), 8px)", up.ToString());
        Assert.Equal(64f, up.Resolve(100));

        var h = Compute("width", "hypot(30%, 40px)").Width.Value;
        Assert.Equal(50f, h.Resolve(100));
        var a = Compute("margin-left", "abs(50% - 100px)").MarginLeft.Value;
        Assert.Equal(50f, a.Resolve(100));
        Assert.Equal(0f, a.Resolve(200));
    }

    [Fact]
    public void Number_results_that_depend_on_percentages_multiply_into_lengths()
    {
        var w = Compute("margin-left", "calc(10px * sign(50% - 20px))").MarginLeft.Value;
        Assert.NotNull(w.Calc);
        Assert.Equal("calc(10px * sign(calc(50% - 20px)))", w.ToString());
        Assert.Equal(10f, w.Resolve(100));
        Assert.Equal(-10f, w.Resolve(20));
        Assert.Equal(0f, w.Resolve(40));

        var p = Compute("margin-left", "calc(1px * pow(sign(50% - 10px) + 1, 3))").MarginLeft.Value;
        Assert.Equal(8f, p.Resolve(100));
        Assert.Equal(0f, p.Resolve(0));

        var t = Compute("margin-left", "calc(100px * cos(atan2(50%, 50px)))").MarginLeft.Value;
        Assert.Equal(70.7107f, t.Resolve(100), 3);
    }

    [Fact]
    public void Pure_percentages_are_computed_in_percent_space()
    {
        Assert.Equal("30%", Text("width", "round(33%, 10%)"));
        Assert.Equal("10%", Text("width", "mod(-50%, 30%)"));
        Assert.Equal("150%", Text("font-stretch", "abs(-150%)"));
    }

    [Fact]
    public void Number_results_with_percentages_are_rejected_in_number_contexts()
    {
        Assert.False(IsValid("opacity", "calc(sign(50% - 1px))"));
        Assert.False(IsValid("line-height", "sign(50% - 1px)"));
        Assert.False(IsValid("rotate", "atan2(50%, 1px)"));
        Assert.True(IsValid("line-height", "abs(50% - 1px)"));
    }

    // ================= 类型检查 =================

    [Theory]
    [InlineData("round(10px, 3)")]                // 两参数类型不一致
    [InlineData("round(10px)")]                   // 只有数可以省略步长
    [InlineData("round(sideways, 10px, 3px)")]
    [InlineData("round(up)")]
    [InlineData("round(up, down, 10px, 3px)")]
    [InlineData("round(1px, 2px, 3px)")]
    [InlineData("round()")]
    [InlineData("mod(10px, 3)")]
    [InlineData("mod(10px)")]
    [InlineData("rem(10px, 1s)")]
    [InlineData("abs()")]
    [InlineData("abs(1px, 2px)")]
    [InlineData("calc(1px * sign(1px, 2px))")]
    [InlineData("calc(1px * sin(1px))")]          // 三角函数只接受数或角度
    [InlineData("calc(1px * cos(10%))")]
    [InlineData("calc(1px * asin(1deg))")]        // 反三角只接受数
    [InlineData("calc(1px * atan2(1px, 1))")]
    [InlineData("calc(1px * atan2(1))")]
    [InlineData("calc(1px * pow(2px, 2))")]       // 指数函数只接受数
    [InlineData("calc(1px * pow(2))")]
    [InlineData("calc(1px * sqrt(4px))")]
    [InlineData("calc(1px * log(1, 2, 3))")]
    [InlineData("calc(1px * exp(1deg))")]
    [InlineData("hypot(1px, 2)")]                 // hypot 参数同类型
    [InlineData("hypot()")]
    [InlineData("sin(30deg)")]                    // 结果是数，不是长度
    [InlineData("atan(1)")]                       // 结果是角度，不是长度
    [InlineData("sign(1px)")]
    public void Type_errors_are_rejected(string value) => Assert.False(IsValid("margin-left", value), value);

    [Theory]
    [InlineData("rotate", "sin(30deg)")]          // 数不是角度
    [InlineData("rotate", "round(30deg, 1)")]
    [InlineData("opacity", "asin(1)")]
    [InlineData("opacity", "abs(1px)")]
    [InlineData("z-index", "sqrt(4px)")]
    public void Result_type_must_match_the_property(string property, string value) => Assert.False(IsValid(property, value), property + ": " + value);

    // ================= 上限 =================

    [Fact]
    public void Nesting_and_node_limits_apply()
    {
        var deep = string.Concat(Enumerable.Repeat("abs(", 200)) + "1px" + new string(')', 200);
        Assert.False(IsValid("width", deep));
        var ok = string.Concat(Enumerable.Repeat("abs(", 10)) + "1px" + new string(')', 10);
        Assert.True(IsValid("width", ok));
        var wide = "hypot(" + string.Join(", ", Enumerable.Repeat("1px", 2000)) + ")";
        Assert.False(IsValid("width", wide));
        var small = "hypot(" + string.Join(", ", Enumerable.Repeat("3px", 100)) + ")";
        Assert.Equal("30px", Text("margin-left", small));
    }

    // ================= 指定值序列化 =================

    [Theory]
    [InlineData("round(up, 11px, 5px)", "round(up, 11px, 5px)")]
    [InlineData("round(2.5)", "round(2.5)")]
    [InlineData("mod(18px, 5px)", "mod(18px, 5px)")]
    [InlineData("atan2(1px, 1em)", "atan2(1px, 1em)")]
    [InlineData("calc(1px * sin(30deg))", "calc((1px * sin(30deg)))")]
    public void Specified_value_serialization(string value, string expected)
    {
        var tokens = Syntax.CssComponentValue.ParseList(value);
        var node = CalcParser.ParseComponent(tokens[0], PercentMode.Length, allowUnitlessZero: false);
        Assert.NotNull(node);
        Assert.Equal(expected, node!.ToString());
    }

    [Fact]
    public void Viewport_units_inside_functions_mark_the_style()
    {
        var s = Compute("width", "round(10vw, 7px)", new CssEnvironment(new MediaEnvironment { Width = 1000, Height = 500 }));
        Assert.Equal("98px", s.GetPropertyValueText("width"));
        Assert.True(s.Flags.HasFlag(ComputedStyleFlags.DependsOnViewport));
    }
}
