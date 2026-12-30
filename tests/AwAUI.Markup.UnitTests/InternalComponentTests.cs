using System.Reflection;
using AwAUI.UI;

namespace AwAUI.Markup.UnitTests;

/// <summary>
/// Issue #308：存在代码后置 partial 声明时，生成的组件类省略 <c>public</c>（仅输出 <c>partial class</c>），
/// 尊重代码后置声明的访问级别与修饰符（<c>internal sealed partial class</c> 等），同时保持独立 <c>.awaui</c> 默认为 <c>public</c>。
/// </summary>
public class InternalComponentTests
{
    [Fact]
    public void Internal_sealed_code_behind_with_Component_base_compiles_and_stays_internal()
    {
        var result = new GeneratorHarness()
            .CSharp("ChaptersScreen.awaui.cs", """
                using AwAUI.UI;

                namespace TestApp;

                internal sealed record ChapterModel(int Number, string Title);

                internal sealed partial class ChaptersScreen : Component
                {
                    public ChapterModel Chapter { get; set; } = new(1, "Genesis");
                }
                """)
            .Awaui("ChaptersScreen.awaui", """
                @inject IServiceProvider? Services
                <div class="chapter">
                    <text class="title">@Chapter.Number: @Chapter.Title</text>
                </div>
                <style>.chapter { color: #333; }</style>
                """)
            .Awaui("Host.awaui", """
                <div class="host">
                    <ChaptersScreen @ref="_screen" Chapter="@_chapter" />
                </div>
                @code {
                    readonly ChapterModel _chapter = new(3, "Exodus");
                    readonly Ref<ChaptersScreen> _screen = new();
                    public bool HasRef => _screen.Current is not null;
                }
                """)
            .Run();

        result.AssertNoErrors();
        string generated = result.Generated("ChaptersScreen.");
        Assert.DoesNotContain("public partial class ChaptersScreen", generated);
        Assert.Contains("partial class ChaptersScreen", generated);

        using var asm = result.Load();
        var screenType = asm.Type("TestApp.ChaptersScreen");
        Assert.True(screenType.IsNotPublic);
        Assert.True(screenType.IsSealed);

        // 独立 .awaui（无代码后置）仍保持 public
        var hostType = asm.Type("TestApp.Host");
        Assert.True(hostType.IsPublic);

        var root = new UIRoot();
        var host = (Component)Activator.CreateInstance(hostType)!;
        root.Mount(host);
        root.RunFrame();
        Assert.Equal("3: Exodus", root.RootElement.ByClass("title").TextContent);
        Assert.True((bool)hostType.GetProperty("HasRef")!.GetValue(host)!);
    }

    [Fact]
    public void Internal_partial_code_behind_without_base_and_with_custom_base_both_compile()
    {
        var result = new GeneratorHarness()
            .CSharp("BaseAndScreens.awaui.cs", """
                using AwAUI.UI;

                namespace TestApp;

                internal abstract partial class BaseScreen : Component
                {
                    public string Header { get; set; } = "Base";
                }

                internal sealed partial class PlainInternal
                {
                    public string Label { get; set; } = "Plain";
                }

                internal sealed partial class DerivedInternal : BaseScreen
                {
                    public string Body { get; set; } = "Body";
                }

                partial class DefaultInternal
                {
                    public string Note { get; set; } = "Default";
                }
                """)
            .Awaui("PlainInternal.awaui", "<div class=\"plain\">@Label</div>")
            .Awaui("DerivedInternal.awaui", "<div class=\"derived\">@Header:@Body</div>")
            .Awaui("DefaultInternal.awaui", "<div class=\"def\">@Note</div>")
            .Run();

        result.AssertNoErrors();
        using var asm = result.Load();

        var plainType = asm.Type("TestApp.PlainInternal");
        Assert.True(plainType.IsNotPublic);
        Assert.True(plainType.IsSealed);

        var derivedType = asm.Type("TestApp.DerivedInternal");
        Assert.True(derivedType.IsNotPublic);
        Assert.True(derivedType.IsSealed);
        Assert.Equal(asm.Type("TestApp.BaseScreen"), derivedType.BaseType);

        var defaultType = asm.Type("TestApp.DefaultInternal");
        Assert.True(defaultType.IsNotPublic);

        var root = new UIRoot();
        var derived = (Component)Activator.CreateInstance(derivedType)!;
        derivedType.GetProperty("Header")!.SetValue(derived, "Top");
        derivedType.GetProperty("Body")!.SetValue(derived, "Main");
        root.Mount(derived);
        root.RunFrame();
        Assert.Equal("Top:Main", root.RootElement.ByClass("derived").TextContent);
    }

    [Fact]
    public void Public_code_behind_remains_public_and_standalone_awaui_remains_public()
    {
        var result = new GeneratorHarness()
            .CSharp("PublicScreen.awaui.cs", """
                namespace TestApp;

                public sealed partial class PublicScreen
                {
                    public string Text { get; set; } = "Public";
                }
                """)
            .Awaui("PublicScreen.awaui", "<div>@Text</div>")
            .Awaui("Standalone.awaui", "<div>Solo</div>")
            .Run();

        result.AssertNoErrors();
        Assert.Contains("public partial class Standalone", result.Generated("Standalone."));
        Assert.DoesNotContain("public partial class PublicScreen", result.Generated("PublicScreen."));

        using var asm = result.Load();
        Assert.True(asm.Type("TestApp.PublicScreen").IsPublic);
        Assert.True(asm.Type("TestApp.PublicScreen").IsSealed);
        Assert.True(asm.Type("TestApp.Standalone").IsPublic);
    }
}
