using AwAUI.UI;

namespace AwAUI.Markup.UnitTests;

/// <summary>
/// Issue #309：返回 <see cref="Node"/> 的 C# 辅助方法可直接以容器标签形式接收标记子节点（如 <c>&lt;Column&gt;…&lt;/Column&gt;</c>），
/// 支持 <c>params Node[]</c>、<c>NodeList</c>、<c>IEnumerable&lt;Node&gt;</c>、单节点 <c>Node</c>、重载、参数映射、命名插槽、
/// <c>@using static</c>（含 <c>_Imports.awaui</c>）、限定调用与 <c>@key</c>。
/// </summary>
public class NodeHelperTests
{
    [Fact]
    public void Params_node_array_helper_in_code_block_receives_markup_children()
    {
        var result = new GeneratorHarness()
            .Awaui("Screen.awaui", """
                <Column>
                    <text class="a">First</text>
                    <text class="b">Second @Count.Value</text>
                </Column>
                @code {
                    const string ColumnStyle = "display: flex; flex-direction: column; gap: 8px";
                    public readonly State<int> Count = new(42);

                    static Node Column(params Node[] children) =>
                        new Div { Class = "col", Style = ColumnStyle, Children = new NodeList(children) };
                }
                """)
            .Run();

        result.AssertNoErrors();
        using var asm = result.Load();
        var screen = asm.Create("TestApp.Screen");
        var root = new UIRoot();
        root.Mount(screen);
        root.RunFrame();

        var col = root.RootElement.ByClass("col");
        Assert.Equal("display: flex; flex-direction: column; gap: 8px", col.GetAttribute("style"));
        Assert.Equal("First", root.RootElement.ByClass("a").TextContent);
        Assert.Equal("Second 42", root.RootElement.ByClass("b").TextContent);
    }

    [Fact]
    public void Overloaded_helpers_with_params_nodelist_enumerable_single_node_and_events_work()
    {
        var result = new GeneratorHarness()
            .Awaui("Page.awaui", """
                <div class="page">
                    <Stack>
                        <text class="s0">Default</text>
                    </Stack>
                    <Stack Gap="16" Class="custom" @onclick="OnTap">
                        <text class="s1">Gap16</text>
                        <text class="s2">Two</text>
                    </Stack>
                    <Box>
                        <span class="single">Only</span>
                    </Box>
                    <ListWrap>
                        <span class="e1">E1</span>
                        <span class="e2">E2</span>
                    </ListWrap>
                    <Card Title="Hi @Name">
                        <Header><text class="hdr">Top</text></Header>
                        <text class="body">Main</text>
                    </Card>
                </div>
                @code {
                    string Name = "AwAUI";
                    public int Clicks { get; private set; }
                    void OnTap() => Clicks++;

                    static Node Stack(NodeList children) =>
                        new Div { Class = "stack-default", Children = children };

                    static Node Stack(int gap, string? @class = null, Action<PointerEvent>? onClick = null, params Node[] children) =>
                        new Div
                        {
                            Class = "stack-custom " + (@class ?? ""),
                            Style = "gap:" + gap + "px",
                            OnClick = onClick,
                            Children = new NodeList(children),
                        };

                    static Node Box(Node child) =>
                        new Div { Class = "box", Children = { child } };

                    static Node ListWrap(IReadOnlyList<Node> items) =>
                        new Div { Class = "list-wrap", Children = new NodeList(items) };

                    Node Card(string title, NodeList header, NodeList children) =>
                        new Div
                        {
                            Class = "card",
                            Children =
                            {
                                new Text { Class = "card-title", Children = { title } },
                                new Div { Class = "card-header", Children = header },
                                new Div { Class = "card-body", Children = children },
                            },
                        };
                }
                """)
            .Run();

        result.AssertNoErrors();
        using var asm = result.Load();
        var page = asm.Create("TestApp.Page");
        var root = new UIRoot();
        root.Mount(page);
        root.RunFrame();

        Assert.Equal("Default", root.RootElement.ByClass("stack-default").TextContent);
        var custom = root.RootElement.ByClass("stack-custom");
        Assert.True(custom.HasClass("custom"));
        Assert.Equal("gap:16px", custom.GetAttribute("style"));
        root.Input.Click(custom);
        Assert.Equal(1, (int)page.GetType().GetProperty("Clicks")!.GetValue(page)!);

        Assert.Equal("Only", root.RootElement.ByClass("box").TextContent);
        Assert.Equal("E1", root.RootElement.ByClass("e1").TextContent);
        Assert.Equal("E2", root.RootElement.ByClass("e2").TextContent);
        Assert.Equal("Hi AwAUI", root.RootElement.ByClass("card-title").TextContent);
        Assert.Equal("Top", root.RootElement.ByClass("hdr").TextContent);
        Assert.Equal("Main", root.RootElement.ByClass("body").TextContent);
    }

    [Fact]
    public void Helpers_from_using_static_imports_and_qualified_types_resolve_with_keys_and_generics()
    {
        var result = new GeneratorHarness()
            .CSharp("LayoutHelpers.cs", """
                using System.Collections.Generic;
                using AwAUI.UI;

                namespace TestApp.Helpers;

                public static class LayoutHelpers
                {
                    public static Node Row(int gap = 4, params Node[] children) =>
                        new Div { Class = "helper-row", Style = "gap:" + gap + "px", Children = new NodeList(children) };

                    public static Node Tagged<T>(T tag, NodeList children) =>
                        new Div { Class = "tagged", Attributes = { ["data-tag"] = tag?.ToString() ?? "" }, Children = children };
                }

                public static class ExtraHelpers
                {
                    public static Node Panel(string title, params Node[] children) =>
                        new Div
                        {
                            Class = "extra-panel",
                            Attributes = { ["data-title"] = title },
                            Children = new NodeList(children),
                        };
                }
                """)
            .Awaui("_Imports.awaui", """
                @using TestApp.Helpers
                @using static TestApp.Helpers.LayoutHelpers
                """)
            .Awaui("Home.awaui", """
                <div class="home">
                    @foreach (var item in Items.Value)
                    {
                        <Row @key="item" Gap="8">
                            <text class="item-text">@item</text>
                        </Row>
                    }
                    <Tagged<int> Tag="7">
                        <text class="t">Seven</text>
                    </Tagged>
                    <ExtraHelpers.Panel Title="Direct">
                        <text class="p">Body</text>
                    </ExtraHelpers.Panel>
                    @(Row(gap: 2, new Text("Inline")))
                </div>
                @code {
                    public readonly State<string[]> Items = new(new[] { "A", "B" });
                }
                """)
            .Run();

        result.AssertNoErrors();
        using var asm = result.Load();
        var home = asm.Create("TestApp.Home");
        var root = new UIRoot();
        root.Mount(home);
        root.RunFrame();

        var rows = root.RootElement.FindAll(e => e.HasClass("helper-row"));
        Assert.Equal(3, rows.Count);
        var firstRow = rows[0];
        var secondRow = rows[1];

        // 反转列表：带 @key 的辅助方法返回值保持元素实例身份
        var items = (State<string[]>)home.GetType().GetField("Items")!.GetValue(home)!;
        items.Value = new[] { "B", "A" };
        root.RunFrame();
        var rowsAfter = root.RootElement.FindAll(e => e.HasClass("helper-row"));
        Assert.Same(secondRow, rowsAfter[0]);
        Assert.Same(firstRow, rowsAfter[1]);

        Assert.Equal("7", root.RootElement.ByClass("tagged").GetAttribute("data-tag"));
        Assert.Equal("Direct", root.RootElement.ByClass("extra-panel").GetAttribute("data-title"));
        Assert.Equal("Body", root.RootElement.ByClass("p").TextContent);
    }

    [Fact]
    public void Component_type_takes_precedence_over_helper_method_of_same_name()
    {
        var result = new GeneratorHarness()
            .Awaui("Pill.awaui", "<span class=\"component-pill\">@Children</span>\n@code { public NodeList? Children { get; set; } }")
            .Awaui("Host.awaui", """
                <div>
                    <Pill>FromComponent</Pill>
                </div>
                @code {
                    static Node Pill(NodeList children) => new Div { Class = "helper-pill", Children = children };
                }
                """)
            .Run();

        result.AssertNoErrors();
        using var asm = result.Load();
        var host = asm.Create("TestApp.Host");
        var root = new UIRoot();
        root.Mount(host);
        root.RunFrame();

        Assert.Single(root.RootElement.FindAll(e => e.HasClass("component-pill")));
        Assert.Empty(root.RootElement.FindAll(e => e.HasClass("helper-pill")));
    }

    [Fact]
    public void Nullable_node_helper_as_root_element_compiles_without_nullability_warnings()
    {
        var result = new GeneratorHarness()
            .Awaui("NullableRoot.awaui", """
                <MaybeWrap Show="true">
                    <text class="ok">Visible</text>
                </MaybeWrap>
                @code {
                    static Node? MaybeWrap(bool show, NodeList children) =>
                        show ? new Div { Class = "wrap", Children = children } : null;
                }
                """)
            .Run();

        result.AssertNoErrors();
        Assert.DoesNotContain(result.AllDiagnostics, d => d.Id == "CS8603");
        using var asm = result.Load();
        var comp = asm.Create("TestApp.NullableRoot");
        var root = new UIRoot();
        root.Mount(comp);
        root.RunFrame();
        Assert.Equal("Visible", root.RootElement.ByClass("ok").TextContent);
    }
}
