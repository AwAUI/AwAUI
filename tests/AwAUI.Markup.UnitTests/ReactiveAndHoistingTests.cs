using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;

namespace AwAUI.Markup.UnitTests;

public class ReactiveAndHoistingTests
{
    static string Emit(string markup, bool hoistStatic = true, bool directBindings = true)
    {
        var a = MarkupCompiler.Analyze(markup, "Perf.awaui");
        Assert.False(a.HasErrors, string.Join("\n", a.Diagnostics));
        return CSharpEmitter.Emit(a, new CSharpEmitOptions
        {
            LineDirectiveMode = LineDirectiveMode.None,
            DirectBindings = directBindings,
            HoistStaticSubtrees = hoistStatic,
        });
    }

    [Fact]
    public void Static_subtrees_are_hoisted_to_static_readonly_fields_while_dynamic_subtrees_stay_inline()
    {
        string cs = Emit("""
            <div class="card">
                <div class="header">
                    <text class="title">Static Title</text>
                    <text class="sub">Subtitle</text>
                </div>
                <text class="val">@count</text>
            </div>
            @code {
                [State] int _count;
            }
            """, hoistStatic: true);

        // The pure static <div class="header"> subtree is hoisted into a static readonly field!
        Assert.Contains("private static readonly global::AwAUI.UI.Div __aw_s0 = __AwBuildStatic0();", cs);
        Assert.Contains("Static Title", cs);
        Assert.Contains("Subtitle", cs);
        // The dynamic root <div> references __aw_s0 instead of allocating header children every Build()
        Assert.Contains("__aw_s0", cs);
    }

    [Fact]
    public void Static_hoisting_skips_elements_with_events_refs_or_components()
    {
        string cs = Emit("""
            <div>
                <div @onclick="HandleClick">Click</div>
                <div @ref="boxRef">Refd</div>
                <span class="pure">Pure</span>
            </div>
            @code {
                readonly Ref<Element> boxRef = new();
                void HandleClick() { }
            }
            """, hoistStatic: true);

        // Only <span class="pure"> should be hoisted (not div with @onclick or div with @ref)
        Assert.Contains("private static readonly global::AwAUI.UI.Span __aw_s0 = __AwBuildStatic0();", cs);
        Assert.DoesNotContain("__aw_s1", cs);
    }

    [Fact]
    public void Code_block_State_Motion_Computed_emit_reactive_members_exclude_props_and_enable_direct_bindings()
    {
        string cs = Emit("""
            <div class="@(Active ? "on" : "off")">
                <text>@Count</text>
                <text>@Doubled</text>
            </div>
            @code {
                public string Title { get; set; } = "";
                [State] public partial int Count { get; set; }
                [State] bool _active = true;
                [Motion] public partial float DragX { get; set; }
                [Computed] public int ComputeDoubled() => Count * 2;
            }
            """, hoistStatic: false, directBindings: true);

        // Generated reactive slots + MotionHandle + Computed
        Assert.Contains("__TrackStateSlot(", cs);
        Assert.Contains("__NotifyStateSlot(", cs);
        Assert.Contains("public global::AwAUI.UI.MotionHandle DragXMotion =>", cs);
        Assert.Contains("__GetComputedSlot(", cs);

        // Direct bindings recognize [State] / [Computed] identifiers!
        Assert.Contains(".BindClass = () =>", cs);
        Assert.Contains("global::AwAUI.UI.DirectBinding.Text(", cs);

        // PropsEqual only includes Title, NOT Count/Active/DragX/Doubled!
        int propsStart = cs.IndexOf("PropsEqual(", StringComparison.Ordinal);
        Assert.True(propsStart > 0);
        string propsSection = cs.Substring(propsStart);
        Assert.Contains("this.Title", propsSection);
        Assert.DoesNotContain("this.Count", propsSection);
        Assert.DoesNotContain("this.DragX", propsSection);
        Assert.DoesNotContain("this.Doubled", propsSection);
    }
}
