using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using RoslynSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace AwAUI.UI.UnitTests;

public partial class MissingPropsGlueDetectorTests
{
    static readonly Lazy<Assembly> UngeneratedAssembly = new(() =>
    {
        const string source = """
            using System;
            using AwAUI.UI;

            namespace UngeneratedTestComponents
            {
                public partial class NoGlueWithProp : Component
                {
                    public string Label { get; set; } = "";
                    protected override Node Build() => new Div { Children = { Label } };
                }

                public sealed class OnlyPropsEqualOverride : Component
                {
                    public string Label { get; set; } = "";
                    protected override bool PropsEqual(Component other) => Label == ((OnlyPropsEqualOverride)other).Label;
                    protected override Node Build() => new Div { Children = { Label } };
                }

                public sealed class OnlyAdoptPropsOverride : Component
                {
                    public string Label { get; set; } = "";
                    protected override void AdoptProps(Component other) => Label = ((OnlyAdoptPropsOverride)other).Label;
                    protected override Node Build() => new Div { Children = { Label } };
                }

                public sealed partial class DerivedMissingGlue : AwAUI.UI.UnitTests.MissingPropsGlueDetectorTests.HealthyPartialBase
                {
                    public string Subtitle { get; set; } = "";
                    protected override Node Build() => new Div { Children = { Title, Subtitle } };
                }

                [AlwaysRebuild]
                public sealed partial class AlwaysRebuildMissingGlue : Component
                {
                    protected override Node Build() => new Div();
                }

                public sealed class NoGlueNoProps : Component
                {
                    readonly string _label;
                    public NoGlueNoProps(string label) => _label = label;
                    public string ReadOnly => _label;
                    public int PrivateSetter { get; private set; }
                    protected override Node Build() => new Div { Children = { _label, PrivateSetter.ToString() } };
                }

                public sealed class InitOnlyWithCanAdoptProps : Component
                {
                    public int Mode { get; init; }
                    protected override bool CanAdoptProps(Component other) => Mode == ((InitOnlyWithCanAdoptProps)other).Mode;
                    protected override Node Build() => new Div { Children = { Mode.ToString() } };
                }

                public sealed class InitOnlyWithOnlyPropsEqual : Component
                {
                    public int Mode { get; init; }
                    protected override bool PropsEqual(Component other) => Mode == ((InitOnlyWithOnlyPropsEqual)other).Mode;
                    protected override Node Build() => new Div { Children = { Mode.ToString() } };
                }

                public sealed class NewHidingMethodNotOverride : Component
                {
                    public string Label { get; set; } = "";
                    new bool PropsEqual(Component other) => true;
                    new void AdoptProps(Component other) { }
                    protected override Node Build() => new Div { Children = { Label } };
                }

                public sealed class PropIgnoreWithAdoptProps : Component
                {
                    [PropIgnore] public Action? OnTap { get; set; }
                    protected override void AdoptProps(Component other) => OnTap = ((PropIgnoreWithAdoptProps)other).OnTap;
                    protected override Node Build() => new Div();
                }

                public class VirtualPropBase : Component
                {
                    public virtual string Label { get; set; } = "";
                    protected override bool PropsEqual(Component other) => Label == ((VirtualPropBase)other).Label;
                    protected override void AdoptProps(Component other) => Label = ((VirtualPropBase)other).Label;
                    protected override Node Build() => new Div { Children = { Label } };
                }

                public sealed class VirtualPropDerived : VirtualPropBase
                {
                    public override string Label { get; set; } = "";
                }
            }
            """;

        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path)
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && seen.Add(Path.GetFileName(path)))
                refs.Add(MetadataReference.CreateFromFile(path));
        }
        Add(typeof(Component).Assembly.Location);
        Add(typeof(Point).Assembly.Location);
        Add(typeof(AwAUI.Platform.PhysicalKey).Assembly.Location);
        Add(typeof(MissingPropsGlueDetectorTests).Assembly.Location);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var p in tpa.Split(Path.PathSeparator)) Add(p);
        }

        // 故意不挂载 AwAUI.Generators，真实复现 Issue #275 未运行源生成器的编译产物
        var compilation = CSharpCompilation.Create(
            "AwAUI.UngeneratedComponents.TestAsm",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest))],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        using var ms = new MemoryStream();
        var emit = compilation.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == RoslynSeverity.Error)));
        return Assembly.Load(ms.ToArray());
    });

    static Component CreateUngenerated(string shortName, Action<object>? configure = null, params object[] ctorArgs)
    {
        var type = UngeneratedAssembly.Value.GetType("UngeneratedTestComponents." + shortName, throwOnError: true)!;
        var instance = (Component)Activator.CreateInstance(type, ctorArgs)!;
        configure?.Invoke(instance);
        return instance;
    }

    static void SetProp(object target, string name, object? value) =>
        target.GetType().GetProperty(name)!.SetValue(target, value);

    public partial class HealthyPartialBase : Component
    {
        public string Title { get; set; } = "";
        protected override Node Build() => new Div { Children = { Title } };
    }

    sealed partial class HealthyPartialWithReactive : Component
    {
        [State] int _count;
        public string Title { get; set; } = "";
        protected override Node Build() => new Div { Children = { Title, Count.ToString() } };
    }

    [Fact]
    public void Missing_glue_on_partial_component_without_generator_reports_AW1016_once_per_root()
    {
        var tick = new State<int>(0);
        var diags = new List<UIDiagnostic>();
        var root = new UIRoot();
        root.Diagnostic += d => diags.Add(d);

        root.Mount(new Lambda
        {
            Render = () => new Div
            {
                Children = [CreateUngenerated("NoGlueWithProp", o => SetProp(o, "Label", "v" + tick.Value))],
            },
        });
        Assert.Empty(diags);

        // 父重建传入新载体：触发 AW1016 诊断
        tick.Value = 1;
        root.RunFrame();
        var diag = Assert.Single(diags, d => d.Code == "AW1016");
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("NoGlueWithProp", diag.Message);
        Assert.Contains("Label", diag.Message);
        Assert.Equal("NoGlueWithProp", diag.Component?.GetType().Name);

        // 后续重建不再重复刷屏
        tick.Value = 2;
        root.RunFrame();
        Assert.Single(diags, d => d.Code == "AW1016");
    }

    [Fact]
    public void Partial_hand_written_glue_missing_AdoptProps_or_PropsEqual_reports_AW1016()
    {
        var tick = new State<int>(0);
        var diags = new List<UIDiagnostic>();
        var root = new UIRoot();
        root.Diagnostic += d => diags.Add(d);

        root.Mount(new Lambda
        {
            Render = () => new Div
            {
                Children =
                [
                    CreateUngenerated("OnlyPropsEqualOverride", o => SetProp(o, "Label", "a" + tick.Value)),
                    CreateUngenerated("OnlyAdoptPropsOverride", o => SetProp(o, "Label", "b" + tick.Value)),
                    CreateUngenerated("DerivedMissingGlue", o => { SetProp(o, "Title", "t"); SetProp(o, "Subtitle", "s" + tick.Value); }),
                    CreateUngenerated("AlwaysRebuildMissingGlue"),
                    CreateUngenerated("InitOnlyWithOnlyPropsEqual", o => SetProp(o, "Mode", tick.Value)),
                    CreateUngenerated("NewHidingMethodNotOverride", o => SetProp(o, "Label", "n" + tick.Value)),
                ],
            },
        });

        tick.Value = 1;
        root.RunFrame();

        var aw1016 = diags.Where(d => d.Code == "AW1016").ToArray();
        Assert.Equal(6, aw1016.Length);
        Assert.Contains(aw1016, d => d.Component?.GetType().Name == "OnlyPropsEqualOverride" && d.Message.Contains("AdoptProps"));
        Assert.Contains(aw1016, d => d.Component?.GetType().Name == "OnlyAdoptPropsOverride" && d.Message.Contains("PropsEqual"));
        Assert.Contains(aw1016, d => d.Component?.GetType().Name == "DerivedMissingGlue" && d.Message.Contains("Subtitle"));
        Assert.Contains(aw1016, d => d.Component?.GetType().Name == "AlwaysRebuildMissingGlue" && d.Message.Contains("[AlwaysRebuild]"));
        Assert.Contains(aw1016, d => d.Component?.GetType().Name == "InitOnlyWithOnlyPropsEqual" && d.Message.Contains("CanAdoptProps"));
        Assert.Contains(aw1016, d => d.Component?.GetType().Name == "NewHidingMethodNotOverride" && d.Message.Contains("PropsEqual/AdoptProps"));
    }

    [Fact]
    public void Healthy_components_and_prop_free_components_do_not_report_AW1016()
    {
        var tick = new State<int>(0);
        var diags = new List<UIDiagnostic>();
        var root = new UIRoot();
        root.Diagnostic += d => diags.Add(d);

        root.Mount(new Lambda
        {
            Render = () =>
            {
                int v = tick.Value;
                return new Div
                {
                    Children =
                    [
                        new HealthyPartialBase { Title = "t" + v },
                        new HealthyPartialWithReactive { Title = "r" + v },
                        CreateUngenerated("NoGlueNoProps", null, "const" + v),
                        CreateUngenerated("InitOnlyWithCanAdoptProps", o => SetProp(o, "Mode", 1)),
                        CreateUngenerated("PropIgnoreWithAdoptProps", o => SetProp(o, "OnTap", (Action)(() => { }))),
                        CreateUngenerated("VirtualPropDerived", o => SetProp(o, "Label", "v" + v)),
                    ],
                };
            },
        });

        tick.Value = 1;
        root.RunFrame();
        Assert.DoesNotContain(diags, d => d.Code == "AW1016");
    }
}
