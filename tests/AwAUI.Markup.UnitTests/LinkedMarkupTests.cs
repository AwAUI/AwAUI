using AwAUI.UI;

namespace AwAUI.Markup.UnitTests;

/// <summary>
/// Issue #307：跨项目链接 <c>.awaui</c> 文件的路径规范化（含 <c>..</c> 与混合分隔符）、
/// <c>_Imports.awaui</c> 与伴生样式匹配，以及 <c>AwAUIMarkupSourceDir</c> / <c>AwAUIMarkupRootNamespace</c> 元数据推导。
/// 真实 MSBuild 自动发现（<c>Compile</c> 链接 <c>*.awaui.cs</c>、<c>AwAUIMarkupSourceDir</c> 与磁盘祖先 <c>_Imports.awaui</c>）见
/// <c>AwAUI.Markup.IntegrationTests/MarkupBuildTests.cs</c>。
/// </summary>
public class LinkedMarkupTests
{
    [Fact]
    public void Linked_files_with_dotdot_segments_match_home_imports_and_scoped_css()
    {
        var result = new GeneratorHarness()
            .CSharp("SharedChip.cs", """
                using AwAUI.UI;
                namespace SharedHost.Controls;
                public sealed partial class Chip : Component
                {
                    public string Text { get; set; } = "";
                    protected override Node Build() => new Span { Class = "chip", Children = { Text } };
                }
                """)
            .AwauiAt("/repo/tests/App.Tests/../../src/AppHost/_Imports.awaui", "@using SharedHost.Controls")
            .AwauiAt("/repo/src/Browser/../AppHost/Screens/TopicSearchScreen.awaui", """
                @namespace SharedHost.Screens
                <div class="topic"><Chip Text="Found" /></div>
                """)
            .AwauiAt("/repo/src/AppHost/Screens/TopicSearchScreen.awaui.css", ".topic { color: #123456; }")
            .Run();

        result.AssertNoErrors();
        string generated = result.Generated("TopicSearchScreen.");
        Assert.Contains("using SharedHost.Controls;", generated);
        Assert.Contains("global::SharedHost.Controls.Chip()", generated);
        Assert.Contains("StyleSheetSource", generated);

        using var asm = result.Load();
        var root = new UIRoot();
        root.Mount(asm.Create("SharedHost.Screens.TopicSearchScreen"));
        root.RunFrame();
        Assert.Equal("Found", root.RootElement.ByClass("chip").TextContent);
    }

    [Fact]
    public void AwAUIMarkupSourceDir_metadata_derives_relative_path_and_sub_namespace()
    {
        var result = new GeneratorHarness()
            .AdditionalFileAt(
                "/repo/src/AppHost/Screens/Books/BooksScreen.awaui",
                "<div class=\"books\">Books</div>",
                ("AwAUIMarkupSourceDir", "/repo/src/AppHost"),
                ("AwAUIMarkupRootNamespace", "StudyBible.AppHost"))
            .AdditionalFileAt(
                "/repo/src/OtherHost/Pages/HomeScreen.awaui",
                "<div class=\"home\">Home</div>",
                ("AwAUIMarkupSourceDir", "/repo/src/OtherHost"))
            .Run();

        result.AssertNoErrors();
        string books = result.Generated("BooksScreen.");
        Assert.Contains("namespace StudyBible.AppHost.Screens.Books", books);
        Assert.Contains("ComponentSource(\"Screens/Books/BooksScreen.awaui\")", books);

        string home = result.Generated("HomeScreen.");
        Assert.Contains("namespace TestApp.Pages", home);
        Assert.Contains("ComponentSource(\"Pages/HomeScreen.awaui\")", home);
    }
}
