using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.UI;

namespace AwAUI.Markup.UnitTests;

/// <summary>
/// 编译器细粒度直绑：只读取 State / Computed 的 class、style 与 <c>&lt;text&gt;@expr&lt;/text&gt;</c> 生成为直绑，
/// 状态变化时只改写对应元素，组件不重建；捕获不安全的位置（for / while 循环、@attributes 展开）保持普通赋值。
/// </summary>
public class DirectBindingTests
{
    static string Emit(string markup, bool directBindings = true)
    {
        var a = MarkupCompiler.Analyze(markup, "Live.awaui");
        Assert.False(a.HasErrors, string.Join("\n", a.Diagnostics));
        return CSharpEmitter.Emit(a, new CSharpEmitOptions { LineDirectiveMode = LineDirectiveMode.None, DirectBindings = directBindings });
    }

    const string Code = """
        @code {
            readonly State<int> count = new(0);
            readonly Computed<bool> big = null!;
            readonly State<string> theme = new("a");
            int plain = 3;
        }
        """;

    [Fact]
    public void Class_style_and_text_reading_state_become_direct_bindings()
    {
        string cs = Emit("""
            <div class="box @(theme.Value)" style="width: @(count.Value)px">
                <text class="n">@count.Value</text>
                <span class="@(this.big.Value ? "b" : "s")">x</span>
            </div>
            """ + Code);
        Assert.Contains(".BindClass = () => ((global::AwAUI.UI.ClassValue)(\"box \" + (theme.Value))).Text;", cs);
        Assert.Contains(".BindStyle = () => ((global::AwAUI.UI.StyleValue)(\"width: \" + (count.Value) + \"px\")).Text;", cs);
        Assert.Contains("global::AwAUI.UI.DirectBinding.Text(", cs);
        Assert.Contains("() => (count.Value));", cs);
        Assert.Contains(".BindClass = () => ((global::AwAUI.UI.ClassValue)(this.big.Value ? \"b\" : \"s\")).Text;", cs);
        Assert.DoesNotContain("Node.From(count.Value)", cs);
    }

    [Fact]
    public void Expressions_without_state_reads_stay_plain_assignments()
    {
        string cs = Emit("""
            <div class="@(plain > 1 ? "a" : "b")" style="@other.Value">
                <text>@plain</text>
                <text>计数：@count.Value</text>
            </div>
            @code {
                readonly State<int> count = new(0);
                int plain = 3;
                Holder other = new();
                sealed class Holder { public string Value = ""; }
            }
            """);
        Assert.DoesNotContain("BindClass", cs);
        Assert.DoesNotContain("BindStyle", cs);
        Assert.DoesNotContain("DirectBinding.Text", cs); // 单个非状态表达式；混合文字的 text 也不直绑
    }

    [Fact]
    public void For_and_while_bodies_and_splats_are_never_bound()
    {
        string cs = Emit("""
            <div>
                @for (var i = 0; i < 3; i++)
                {
                    <text class="@(count.Value > i ? "on" : "")">@count.Value</text>
                }
                @foreach (var x in items)
                {
                    <text>@count.Value</text>
                }
                <div class="@(theme.Value)" @attributes="extra"></div>
            </div>
            @code {
                readonly State<int> count = new(0);
                readonly State<string> theme = new("a");
                int[] items = { 1 };
                Dictionary<string, object> extra = new();
            }
            """);
        int forIdx = cs.IndexOf("for (", StringComparison.Ordinal);
        int foreachIdx = cs.IndexOf("foreach (", StringComparison.Ordinal);
        Assert.True(forIdx > 0 && foreachIdx > forIdx);
        string forBody = cs.Substring(forIdx, foreachIdx - forIdx);
        Assert.DoesNotContain("Bind", forBody);
        Assert.DoesNotContain("DirectBinding", forBody);
        // foreach 的迭代变量每次迭代都是新的：可以直绑
        Assert.Contains("DirectBinding.Text(", cs.Substring(foreachIdx));
        // 带 @attributes 展开的元素：class 合并语义不能与直绑并存
        Assert.Contains(".Class = theme.Value;", cs);
    }

    [Fact]
    public void Option_can_disable_direct_bindings()
    {
        string cs = Emit("""<text class="@(theme.Value)">@count.Value</text>""" + Code, directBindings: false);
        Assert.DoesNotContain("Bind", cs);
        Assert.Contains(".Class = theme.Value;", cs);
    }

    // ------------------------------------------------------------ 端到端：生成器 + 运行时

    const string LiveAwaui = """
        <div class="root" data-b="@Tick()">
            <text class="label">@count.Value</text>
            <div class="box @(on.Value ? "on" : "off")"></div>
        </div>

        @code {
            readonly State<int> count = new(0);
            readonly State<bool> on = new(false);
            public int Builds;

            string Tick() { Builds++; return "b"; }

            public void Bump()
            {
                count.Value++;
                on.Value = !on.Value;
            }
        }
        """;

    [Fact]
    public void State_changes_update_bound_elements_without_rebuilding_the_component()
    {
        var result = new GeneratorHarness().Property("AwAUIDirectBindings", "true").Awaui("Live.awaui", LiveAwaui).Run();
        result.AssertNoErrors();
        using var asm = result.Load();
        var comp = asm.Create("TestApp.Live");
        var root = new UIRoot();
        root.Mount(comp);
        root.RunUntilIdle();

        var type = comp.GetType();
        int Builds() => (int)type.GetField("Builds")!.GetValue(comp)!;
        Element Label() => root.RootElement.ByClass("label");
        Element Box() => root.RootElement.FindAll(e => e.HasClass("box"))[0];

        Assert.Equal(1, Builds());
        Assert.Equal("0", Label().TextContent);
        Assert.True(Box().HasClass("off"));

        type.GetMethod("Bump")!.Invoke(comp, null);
        root.RunUntilIdle();

        Assert.Equal("1", Label().TextContent);
        Assert.True(Box().HasClass("on"));
        Assert.False(Box().HasClass("off"));
        Assert.Equal(1, Builds()); // 只读状态的 class 与文本都是直绑：组件没有重建
    }

    [Fact]
    public void Generator_keeps_plain_rebuild_semantics_unless_the_project_opts_in()
    {
        var result = new GeneratorHarness().Awaui("Live.awaui", LiveAwaui).Run();
        result.AssertNoErrors();
        string cs = result.Generated("Live");
        Assert.DoesNotContain("BindClass", cs);
        Assert.DoesNotContain("DirectBinding.Text", cs);
    }

    [Fact]
    public void Text_helper_binds_textual_values_and_falls_back_for_nodes()
    {
        var bound = new global::AwAUI.UI.Text();
        DirectBinding.Text(bound, () => 5);
        Assert.NotNull(bound.BindContent);
        Assert.Equal(5.ToString(System.Globalization.CultureInfo.CurrentCulture), bound.BindContent!.Invoke());

        var str = new global::AwAUI.UI.Text();
        DirectBinding.Text(str, () => (string?)null);
        Assert.Null(str.BindContent!.Invoke());

        var node = new global::AwAUI.UI.Text();
        DirectBinding.Text(node, () => (Node)new Span("x"));
        Assert.Null(node.BindContent);
        Assert.Single(node.Children);

        var obj = new global::AwAUI.UI.Text();
        DirectBinding.Text(obj, () => (object)"y");
        Assert.Null(obj.BindContent); // object 可能是节点：退回普通子节点
        Assert.Single(obj.Children);
    }
}
