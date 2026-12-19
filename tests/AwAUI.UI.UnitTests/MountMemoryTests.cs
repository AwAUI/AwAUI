using System.Reflection;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Layout;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.Text.Testing;
using Xunit.Abstractions;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 长列表首次挂载的分配与常驻内存：段落共享（相同原文 + 相同段落样式共享分析结果）、布局样式 / 段落样式 / 文本样式按计算样式共享、
/// 段落构建器逐段复用、布局节点与盒的按需附加对象。共享只改变对象的复用方式，输出与不共享时逐字节相同（由随机差分测试与黄金图覆盖）。
/// </summary>
public partial class MountMemoryTests
{
    readonly ITestOutputHelper _output;

    public MountMemoryTests(ITestOutputHelper output) => _output = output;

    const string Css = """
        :root { font-size: 13px; background-color: #f1f5f9; }
        .list { display: flex; flex-direction: column; gap: 4px; padding: 8px; }
        .row { display: flex; align-items: center; gap: 8px; padding: 6px 10px; border-radius: 6px;
               background-color: #ffffff; border: 1px solid #e2e8f0; }
        .idx { width: 56px; color: #64748b; }
        .name { flex: 1; }
        .btn { padding: 2px 10px; border-radius: 4px; }
        """;

    /// <summary>与 IncrementalHostTests.StressList 相同结构的列表（每行：序号、名字、按钮）。</summary>
    sealed partial class Rows : Component
    {
        public int Count { get; set; }

        public readonly State<string?> Label = new((string?)null);

        protected override Node Build()
        {
            var rows = new NodeList();
            for (int i = 0; i < Count; i++)
            {
                rows.Add(new Div
                {
                    Key = i,
                    Id = "row-" + i,
                    Class = "row",
                    Children =
                    [
                        new Text("#" + i) { Class = "idx" },
                        new Text("Item number " + i + " — the quick brown fox") { Class = "name" },
                        new Button { Class = "btn", Children = [Label.Value ?? "Select"] },
                    ],
                });
            }
            return new Div { Class = "list", Children = rows };
        }
    }

    static UIHost Mount(int count, TextEngine engine, out HeadlessPlatform platform, out Rows rows)
    {
        platform = new HeadlessPlatform { DefaultScale = 2 };
        rows = new Rows { Count = count };
        var host = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(800, 600) }, new SoftwareRenderBackend(), engine, rows,
            AwAUI.Css.StyleSheet.Parse(Css));
        platform.RunFrame();
        return host;
    }

    static TextLayout ParagraphOf(Element e) => e.Render!.Paragraph!.Layout;

    /// <summary>按钮里的裸文字（匿名文本段落）。</summary>
    static TextLayout ButtonText(UIHost host, int row) => ParagraphOf(host.Root.RootElement.ById("row-" + row).Children[2].Children[0]);

    static TextLayout NameText(UIHost host, int row) => ParagraphOf(host.Root.RootElement.ById("row-" + row).Children[1]);

    static object? Field(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target);

    /// <summary>
    /// 按钮文字登记为共享模板的那一行：正常是第二次出现（第 1 行）。「见过」表是直接映射的哈希表，两次出现之间本行的序号或名字
    /// 偶尔落进同一个槽位（进程内重复约 0.1%），登记就推迟一行 —— 多构建一次，结果不变；之后各行都共享这个模板。
    /// </summary>
    static int TemplateRow(UIHost host)
    {
        for (int r = 1; r <= 3; r++)
            if (SharesAnalysis(ButtonText(host, r), ButtonText(host, r + 1))) return r;
        Assert.Fail("button labels in rows 1–4 never started sharing a template");
        return -1;
    }

    /// <summary>整形结果（单元数组）是否与 <paramref name="b"/> 共享。</summary>
    static bool SharesAnalysis(TextLayout a, TextLayout b) => ReferenceEquals(Field(a, "_units"), Field(b, "_units"));

    [Fact]
    public void Repeated_button_labels_share_paragraph_analysis_and_unique_texts_do_not()
    {
        var host = Mount(40, new TestTextEngine(), out _, out _);
        // 第一次出现只记下哈希，第二次登记为模板，之后的段落共享模板的分析结果（每个段落仍是独立的布局对象，各自断行）
        int t = TemplateRow(host);
        var template = ButtonText(host, t);
        for (int i = t + 1; i < 40; i++)
        {
            var tl = ButtonText(host, i);
            Assert.NotSame(template, tl);
            Assert.True(SharesAnalysis(template, tl), "row " + i);
        }
        Assert.False(SharesAnalysis(ButtonText(host, 0), template));
        // 各行不同的名字不共享，也不占共享表
        Assert.False(SharesAnalysis(NameText(host, 1), NameText(host, 2)));
        var table = (System.Collections.IEnumerable)Field(host.Pipeline, "_sharedParagraphs")!;
        Assert.Single(table.Cast<object>());
    }

    [Fact]
    public void Shared_paragraphs_paint_exactly_like_unshared_ones()
    {
        // 同一个列表：一次全部挂载（按钮文字共享），一次逐行换掉标签再换回（按钮文字各自完整构建）
        var engine = new TestTextEngine();
        var shared = Mount(30, engine, out var p1, out _);
        var reference = Mount(30, engine, out var p2, out var rows2);
        rows2.Label.Value = "Other";
        p2.RunFrame();
        // 换回原文：段落以「Other」的布局为上一次布局重建（原文不同，完整构建），不经过共享表
        rows2.Label.Value = null;
        p2.RunFrame();
        Assert.False(SharesAnalysis(ButtonText(reference, 5), ButtonText(shared, 5)));
        var a = ((HeadlessWindow)shared.Window).Framebuffer!.ToRgbaUnpremultiplied();
        var b = ((HeadlessWindow)reference.Window).Framebuffer!.ToRgbaUnpremultiplied();
        Assert.True(a.AsSpan().SequenceEqual(b));
    }

    [Fact]
    public void Text_layout_invalidation_drops_shared_paragraph_templates()
    {
        var host = Mount(10, new TestTextEngine(), out var platform, out var rows);
        var before = ButtonText(host, 5);
        host.Pipeline.InvalidateTextLayout();
        platform.RunFrame();
        var after = ButtonText(host, 5);
        // 强制重建（字体集合变化）之后不再沿用旧的分析结果，重新登记的模板照常共享
        Assert.False(SharesAnalysis(before, after));
        Assert.True(SharesAnalysis(ButtonText(host, TemplateRow(host)), after));
    }

    [Fact]
    public void Equal_computed_styles_share_layout_paragraph_and_text_styles()
    {
        var host = Mount(20, new TestTextEngine(), out _, out _);
        var root = host.Root.RootElement;
        var r1 = root.ById("row-1");
        var r2 = root.ById("row-2");
        // 布局样式（不可变记录）按计算样式共享
        Assert.Same(r1.Render!.Layout!.Style, r2.Render!.Layout!.Style);
        Assert.Same(r1.Children[1].Render!.Layout!.Style, r2.Children[1].Render!.Layout!.Style);
        // 段落样式与文本样式按计算样式共享
        var n1 = NameText(host, 1);
        var n2 = NameText(host, 2);
        Assert.Same(n1.Style, n2.Style);
        Assert.Same(n1.Style.TextStyle, n2.Style.TextStyle);
    }

    [Fact]
    public void Rarely_used_box_and_node_state_is_allocated_on_demand()
    {
        var host = Mount(5, new TestTextEngine(), out _, out _);
        var name = host.Root.RootElement.ById("row-1").Children[1];
        // 没有变换 / 滤镜 / 裁剪路径的盒不分配效果对象；普通的布局叶子不分配附加对象
        Assert.Null(Field(name.Render!, "_effects"));
        Assert.Null(Field(name.Render!.Layout!, "_extra"));
        var cache = (Array?)Field(name.Render!.Layout!, "_cache");
        // 测量缓存按需增长（LayoutNode.InitialCacheSize = 4 个槽起步），不再一开始就占满 6 个
        Assert.True(cache is null || cache.Length <= 4, "cache slots " + cache?.Length);
    }

    [Fact]
    public void Transformed_boxes_keep_their_effects()
    {
        var platform = new HeadlessPlatform { DefaultScale = 1 };
        var host = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(200, 100) }, new SoftwareRenderBackend(), new TestTextEngine(),
            new Div { Children = [new Div { Id = "t", Style = "width: 20px; height: 20px; background: red; transform: translateX(10px)" }] });
        platform.RunFrame();
        var box = host.Root.RootElement.ById("t").Render!;
        Assert.True(box.HasTransform);
        Assert.True(box.HasEffects);
        Assert.Equal(10, box.Transform.M31);
        Assert.Equal(-10, box.InverseTransform.M31);
        Assert.NotNull(Field(box, "_effects"));
    }

    [Fact]
    public void Mounting_a_thousand_rows_stays_within_the_allocation_budget()
    {
        var engine = new TestTextEngine();
        // 预热（JIT、整形缓存、样式表解析的一次性分配）
        Mount(1000, engine, out _, out _);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var host = Mount(1000, engine, out _, out _);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        _output.WriteLine($"mount 1000 rows: {bytes / 1024.0 / 1024.0:F2} MB");
        GC.KeepAlive(host);
        // 优化前约 30 MB（每行约 30 KB）；现在约 16 MB。上限留出余量，避免机器与运行时版本带来的波动
        Assert.True(bytes < 21L * 1024 * 1024, $"{bytes / 1024.0 / 1024.0:F2} MB");
    }

    [Fact]
    public void Id_and_style_survive_expansion_clearing_and_override_removal()
    {
        var element = new Element("div");
        element.SetId("first");
        Assert.Equal("first", element.GetAttribute("ID"));
        Assert.False(element.CanPreMatchShare);
        element.SetId(null);
        Assert.True(element.IsPlainForStyleSharing);
        element.SetInlineStyle("color: red");
        Assert.Equal("color: red", element.GetAttribute("style"));
        Assert.False(element.CanPreMatchShare);
        element.SetInlineStyle(null);
        Assert.True(element.CanPreMatchShare);
        element.SetInlineStyle("color: blue");
        element.SetId("second");
        element.SetStyleOverride("color", "green");
        Assert.Contains("green", element.InlineStyle);
        Assert.Equal("color: blue", element.GetAttribute("style"));
        element.ClearStyleOverrides();
        Assert.Equal("color: blue", element.InlineStyle);
        Assert.Equal("second", element.Id);
        element.SetId(null);
        element.SetInlineStyle(null);
        Assert.True(element.IsPlainForStyleSharing);
    }

    [Fact]
    public void Id_only_nodes_reconcile_against_nodes_with_attributes_and_refs()
    {
        var element = new Element("div");
        var a = new Div { Id = "a" };
        var b = new Div { Id = "a", Ref = new Ref<Element>() };
        b.Attributes["data-x"] = "value";
        var c = new Div { Id = "c" };
        Assert.NotEqual(new NodeList { a }, new NodeList { c });
        a.Diff(null, element);
        Assert.Equal("a", element.Id);
        b.Diff(a, element);
        Assert.Equal("a", element.Id);
        Assert.Same(element, b.Ref.Current);
        Assert.Equal("value", element.GetAttribute("data-x"));
        c.Diff(b, element);
        Assert.Null(b.Ref.Current);
        Assert.Null(element.GetAttribute("data-x"));
        Assert.Equal("c", element.Id);
        new Div().Diff(c, element);
        Assert.Null(element.Id);
    }
}
