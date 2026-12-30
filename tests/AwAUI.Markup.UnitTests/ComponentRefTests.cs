using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.UI;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace AwAUI.Markup.UnitTests;

/// <summary>
/// Issue #330：组件实例 <c>@ref</c>（<see cref="Component.SetRef{TComponent, TRef}"/> / <see cref="Ref{T}"/>）。
/// 覆盖编译生成、类型检查、挂载/更新/切换引用/重挂载/卸载生命周期，以及与自带 <c>Ref&lt;Element&gt;</c> 属性组件的兼容。
/// </summary>
public class ComponentRefTests
{
    [Fact]
    public void Component_ref_on_third_party_component_binds_live_instance_and_lifecycle()
    {
        var result = new GeneratorHarness()
            .CSharp("Spreadsheet.cs", """
                using AwAUI.UI;

                namespace ThirdParty;

                public interface ISheetApi
                {
                    string SelectedCell { get; }
                    void SelectCell(string cell);
                }

                public sealed partial class Spreadsheet : Component, ISheetApi
                {
                    public string Workbook { get; set; } = "";
                    public string SelectedCell { get; private set; } = "A1";
                    public bool WasRefAvailableOnUnmount { get; private set; }
                    public Ref<Spreadsheet>? UnmountProbe { get; set; }

                    public void SelectCell(string cell)
                    {
                        SelectedCell = cell;
                        Invalidate();
                    }

                    protected override void OnUnmount()
                    {
                        if (UnmountProbe is not null)
                            WasRefAvailableOnUnmount = ReferenceEquals(UnmountProbe.Current, this);
                    }

                    protected override Node Build() => new Div
                    {
                        Class = "sheet",
                        Children = { Workbook + ":" + SelectedCell },
                    };
                }
                """)
            .Awaui("Host.awaui", """
                @using ThirdParty
                <div class="host">
                    @if (Show.Value)
                    {
                        <Spreadsheet @key="Key.Value" @ref="UseSecond.Value ? _sheetB : _sheetA" Workbook="@Book.Value" UnmountProbe="@_sheetA" />
                    }
                </div>
                @code {
                    readonly Ref<Spreadsheet> _sheetA = new();
                    readonly Ref<Spreadsheet> _sheetB = new();
                    public readonly State<bool> Show = new(true);
                    public readonly State<string> Book = new("Book1");
                    public readonly State<int> Key = new(1);
                    public readonly State<bool> UseSecond = new(false);
                    public bool MountedSawLiveRef { get; private set; }

                    public Spreadsheet? SheetA => _sheetA.Current;
                    public Spreadsheet? SheetB => _sheetB.Current;

                    protected override void OnMount()
                    {
                        MountedSawLiveRef = _sheetA.Current is not null;
                        _sheetA.Current?.SelectCell("B2");
                    }
                }
                """)
            .Run();

        result.AssertNoErrors();
        Assert.DoesNotContain(result.AllDiagnostics, d => d.Id == "AW4012");

        using var asm = result.Load();
        var host = asm.Create("TestApp.Host");
        var root = new UIRoot();
        root.Mount(host);
        root.RunFrame();

        // 1. 首次挂载时 OnMount 中已可拿到存活实例并调用命令式方法
        Assert.True((bool)host.GetType().GetProperty("MountedSawLiveRef")!.GetValue(host)!);
        var live1 = host.GetType().GetProperty("SheetA")!.GetValue(host)!;
        Assert.NotNull(live1);
        Assert.Null(host.GetType().GetProperty("SheetB")!.GetValue(host));
        Assert.Equal("Book1:B2", root.RootElement.ByClass("sheet").TextContent);

        // 2. Props 更新后仍指向同一存活实例（而非被丢弃的 Props 载体），且内部状态保持
        var bookState = (State<string>)host.GetType().GetField("Book")!.GetValue(host)!;
        bookState.Value = "Book2";
        root.RunFrame();
        var liveAfterUpdate = host.GetType().GetProperty("SheetA")!.GetValue(host)!;
        Assert.Same(live1, liveAfterUpdate);
        Assert.Equal("Book2:B2", root.RootElement.ByClass("sheet").TextContent);

        // 3. Props 未变化时切换 @ref 目标：旧 Ref 清空，新 Ref 指向同一存活实例
        var useSecond = (State<bool>)host.GetType().GetField("UseSecond")!.GetValue(host)!;
        useSecond.Value = true;
        root.RunFrame();
        Assert.Null(host.GetType().GetProperty("SheetA")!.GetValue(host));
        Assert.Same(live1, host.GetType().GetProperty("SheetB")!.GetValue(host));

        // 切回 _sheetA
        useSecond.Value = false;
        root.RunFrame();
        Assert.Same(live1, host.GetType().GetProperty("SheetA")!.GetValue(host));
        Assert.Null(host.GetType().GetProperty("SheetB")!.GetValue(host));

        // 4. @key 变化触发重挂载：Ref 切换到新的存活实例
        var keyState = (State<int>)host.GetType().GetField("Key")!.GetValue(host)!;
        keyState.Value = 2;
        root.RunFrame();
        var live2 = host.GetType().GetProperty("SheetA")!.GetValue(host)!;
        Assert.NotNull(live2);
        Assert.NotSame(live1, live2);
        Assert.Equal("Book2:A1", root.RootElement.ByClass("sheet").TextContent);

        // 5. 卸载：OnUnmount 期间仍可访问，卸载完成后清空为 null
        var showState = (State<bool>)host.GetType().GetField("Show")!.GetValue(host)!;
        showState.Value = false;
        root.RunFrame();
        Assert.True((bool)live2.GetType().GetProperty("WasRefAvailableOnUnmount")!.GetValue(live2)!);
        Assert.Null(host.GetType().GetProperty("SheetA")!.GetValue(host));
    }

    [Fact]
    public void Component_ref_supports_base_type_interface_and_generic_components()
    {
        var result = new GeneratorHarness()
            .CSharp("Contracts.cs", """
                using AwAUI.UI;

                namespace TestApp;

                public interface IFocusableWidget
                {
                    int Hits { get; }
                    void Ping();
                }

                public sealed partial class GridWidget<T> : Component, IFocusableWidget
                {
                    public T? Value { get; set; }
                    public int Hits { get; private set; }
                    public void Ping() => Hits++;
                    protected override Node Build() => new Div();
                }
                """)
            .Awaui("Host.awaui", """
                <div>
                    <GridWidget<int> @ref="_exact" Value="1" />
                    <GridWidget<string> @ref="_iface" Value="@("a")" />
                    <GridWidget<double> @ref="_base" Value="2.5" />
                </div>
                @code {
                    readonly Ref<GridWidget<int>> _exact = new();
                    readonly Ref<IFocusableWidget> _iface = new();
                    readonly Ref<Component> _base = new();

                    public GridWidget<int>? Exact => _exact.Current;
                    public IFocusableWidget? Iface => _iface.Current;
                    public Component? BaseComp => _base.Current;
                }
                """)
            .Run();

        result.AssertNoErrors();
        using var asm = result.Load();
        var host = asm.Create("TestApp.Host");
        var root = new UIRoot();
        root.Mount(host);
        root.RunFrame();

        Assert.NotNull(host.GetType().GetProperty("Exact")!.GetValue(host));
        var iface = host.GetType().GetProperty("Iface")!.GetValue(host)!;
        Assert.NotNull(iface);
        iface.GetType().GetMethod("Ping")!.Invoke(iface, null);
        Assert.Equal(1, (int)iface.GetType().GetProperty("Hits")!.GetValue(iface)!);
        Assert.NotNull(host.GetType().GetProperty("BaseComp")!.GetValue(host));
    }

    [Fact]
    public void Component_with_own_element_ref_prop_supports_both_element_ref_and_component_instance_ref()
    {
        var result = new GeneratorHarness()
            .CSharp("FancyControl.cs", """
                using AwAUI.UI;

                namespace TestApp;

                public sealed partial class FancyControl : Component
                {
                    public Ref<Element>? Ref { get; set; }
                    public string TagText { get; set; } = "ok";
                    public int Invoked { get; private set; }
                    public void Trigger() => Invoked++;

                    protected override Node Build() => new Div { Class = "fancy", Ref = Ref, Children = { TagText } };
                }
                """)
            .Awaui("Host.awaui", """
                <div>
                    <FancyControl @ref="_elementRef" TagText="as-element" />
                    <FancyControl @ref="_componentRef" TagText="as-component" />
                </div>
                @code {
                    readonly Ref<Element> _elementRef = new();
                    readonly Ref<FancyControl> _componentRef = new();

                    public Element? El => _elementRef.Current;
                    public FancyControl? Comp => _componentRef.Current;
                }
                """)
            .Run();

        result.AssertNoErrors();
        using var asm = result.Load();
        var host = asm.Create("TestApp.Host");
        var root = new UIRoot();
        root.Mount(host);
        root.RunFrame();

        var el = (Element?)host.GetType().GetProperty("El")!.GetValue(host);
        Assert.NotNull(el);
        Assert.True(el!.HasClass("fancy"));
        Assert.Equal("as-element", el.TextContent);

        var comp = host.GetType().GetProperty("Comp")!.GetValue(host);
        Assert.NotNull(comp);
        comp!.GetType().GetMethod("Trigger")!.Invoke(comp, null);
        Assert.Equal(1, (int)comp.GetType().GetProperty("Invoked")!.GetValue(comp)!);
    }

    [Fact]
    public void Component_ref_type_mismatch_is_caught_at_compile_time_at_awaui_location()
    {
        var result = new GeneratorHarness()
            .Awaui("Alpha.awaui", "<div/>")
            .Awaui("Beta.awaui", "<div/>")
            .Awaui("Host.awaui", """
                <div>
                    <Alpha @ref="_wrong" />
                </div>
                @code {
                    readonly Ref<Beta> _wrong = new();
                }
                """)
            .Run();

        Assert.DoesNotContain(result.AllDiagnostics, d => d.Id == "AW4012");
        var err = Assert.Single(result.Errors);
        Assert.Equal(RoslynSeverity.Error, err.Severity);
        var span = err.Location.GetMappedLineSpan();
        Assert.Equal(GeneratorHarness.ProjectDir + "Host.awaui", span.Path);
        Assert.Equal(2, span.StartLinePosition.Line + 1);
    }

    [Fact]
    public void Standalone_compiler_emits_Component_SetRef_for_component_without_Ref_prop()
    {
        var catalog = new StaticComponentCatalog(new[]
        {
            new ComponentInfo("ThirdParty.Spreadsheet", new[] { new PropInfo("Workbook", PropKind.Other) }),
        });
        var compiled = MarkupCompiler.Compile(
            "@using ThirdParty\n<Spreadsheet @ref=\"_sheet\" Workbook=\"@_book\" />",
            "Host.awaui",
            new CSharpEmitOptions { Namespace = "App", LineDirectiveMode = LineDirectiveMode.None, Catalog = catalog });

        Assert.False(compiled.HasErrors, string.Join("\n", compiled.Diagnostics));
        Assert.DoesNotContain(compiled.Diagnostics, d => d.Code == DiagnosticCodes.NotSupportedByRuntime);
        Assert.Contains("global::AwAUI.UI.Component.SetRef(__n0, _sheet);", compiled.GeneratedCode);
    }

    [Fact]
    public void Handwritten_WithRef_binds_and_clears_component_instance()
    {
        var compRef = new Ref<SimpleCounter>();
        var show = new State<bool>(true);
        var root = new UIRoot();
        root.Mount(new RefOwner(show, compRef));
        root.RunFrame();

        Assert.NotNull(compRef.Current);
        var first = compRef.Current!;
        first.Increment();
        Assert.Equal(1, first.Count);

        show.Value = false;
        root.RunFrame();
        Assert.Null(compRef.Current);
    }

    sealed class SimpleCounter : Component
    {
        public int Count { get; private set; }
        public void Increment() => Count++;
        protected override Node Build() => new Div();
    }

    sealed class RefOwner(State<bool> show, Ref<SimpleCounter> target) : Component
    {
        protected override Node Build() => show.Value
            ? new SimpleCounter().WithRef(target)
            : new Div();
    }
}
