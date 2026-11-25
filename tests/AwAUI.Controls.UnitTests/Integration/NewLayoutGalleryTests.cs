using AwAUI.Graphics;
using AwAUI.Shadcn.Integration;
using AwAUI.Shadcn.Integration.S2;
using AwAUI.TestSupport;
using AwAUI.Themes.Fluent;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Controls.UnitTests.Integration;

/// <summary>
/// 新布局（行内格式化 + 表格布局两个开关，design/27）的组件库验收：标准控件画廊（Fluent 主题）与 Shadcn S1 / S2 画廊在关闭与开启两种模式下
/// 各渲染一次，与各自的黄金图比较（开启模式的黄金图在 <c>Golden/new-layout</c>，没有时与关闭模式共用同一张，见 <see cref="GoldenImage"/>），
/// 并断言两种模式的元素几何与像素相同——这些画廊全部由 flex / grid 与显式 display 写成，开启开关不应改变它们的外观。
/// 两种模式都显式指定，所以在默认（关闭）与 <c>AWAUI_NEW_LAYOUT=1</c> 的测试运行中都覆盖。
/// <para>
/// 开销测量（<c>AWAUI_LAYOUT_PERF=1</c>，结果写到 <c>AWAUI_LAYOUT_PERF_OUT</c>）：稳态帧（悬停在两个按钮之间切换）的分配、样式 / 布局 / 绘制耗时、
/// 命令数，以及整树重排（视口宽度切换）的开销与构建界面保留的托管内存。
/// </para>
/// </summary>
public class NewLayoutGalleryTests
{
    const string CatalogCss = """
        root { background-color: var(--aw-bg); color: var(--aw-text); font-family: var(--aw-font-family); font-size: var(--aw-font-size); }
        .catalog-page { padding: 16px; color: var(--aw-text); }
        .catalog-header { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 16px; margin-bottom: 14px; }
        .catalog-intro { display: flex; flex-direction: column; gap: 6px; }
        .catalog-title { font-size: 22px; font-weight: 700; }
        .catalog-summary, .catalog-muted { color: var(--aw-text-muted); }
        .catalog-grid { display: grid; grid-template-columns: repeat(3, minmax(0, 1fr)); gap: 12px; }
        .catalog-card { min-width: 0; padding: 12px; border: 1px solid var(--aw-border); border-radius: 8px; background: var(--aw-surface); }
        .catalog-card > [part="header"] { font-size: 15px; font-weight: 700; margin-bottom: 10px; }
        .catalog-tile { background: var(--aw-bg); padding: 8px; text-align: center; }
        .catalog-list { max-height: 116px; }
        .catalog-note { padding: 6px; border: 1px dashed var(--aw-border); }
        """;

    static readonly string[] s_views = ["Overview", "Activity", "Archived"];
    static readonly string[] s_channels = ["In app", "Email", "Both"];
    static readonly string[] s_languages = ["C#", "CSS", "C++"];
    static readonly TreeViewItem[] s_folders =
    [
        new("project", "Northstar", [new("drafts", "Drafts"), new("assets", "Assets", [new("icons", "Icons")])]),
        new("archive", "Archive"),
    ];
    static readonly object[] s_expanded = ["project"];
    static readonly TabItem[] s_tabs = [new("Overview", new UIText("Workspace summary.")), new("Activity", new UIText("No recent activity."))];

    static Node Card(string header, params Node[] body) =>
        new HeaderedContentControl { Class = "catalog-card", Header = header, Children = [new StackPanel { Spacing = 8, Children = [.. body] }] };

    /// <summary>标准控件画廊：按 ControlCatalog 的写法（Fluent 主题、卡片网格），覆盖按钮、选择、文本输入、列表、树、标签页、展开、进度、信息栏等。</summary>
    internal static Node ControlsGallery() => new Div
    {
        Class = "catalog-page",
        Children =
        [
            new Div
            {
                Class = "catalog-header",
                Children =
                [
                    new Div
                    {
                        Class = "catalog-intro",
                        Children = [new UIText("AwAUI Control Catalog") { Class = "catalog-title" }, new UIText("Standard desktop controls and Fluent theme.") { Class = "catalog-summary" }],
                    },
                    new WrapPanel { Spacing = 8, Children = [new Button { Id = "hover-a", Children = ["Light"] }, new ToggleButton { DefaultIsChecked = true, Children = ["Compact"] }] },
                ],
            },
            new Div
            {
                Class = "catalog-grid",
                Children =
                [
                    Card("Buttons",
                        new UIText("Standard actions work with a pointer, Enter, or Space.") { Class = "catalog-muted" },
                        new WrapPanel { Spacing = 8, Children = [new Button { IsAccent = true, Children = ["Apply"] }, new Button { Id = "hover-b", Children = ["Reset"] }, new Button { IsEnabled = false, Children = ["Off"] }] },
                        new RepeatButton { Children = ["Hold to add"] },
                        new HyperlinkButton { NavigateUri = "https://example.com/", Children = ["Preview link"] }),
                    Card("Preferences",
                        new CheckBox { IsThreeState = true, Children = ["Desktop notifications"] },
                        new ToggleSwitch { DefaultIsChecked = true, Children = ["Keyboard hints"] },
                        new RadioButton { GroupName = "d", DefaultIsChecked = true, Children = ["Daily"] },
                        new RadioButton { GroupName = "d", Children = ["Weekly"] }),
                    Card("Text editing",
                        new Label { Id = "project-label", Target = "project", Children = ["Project name"] },
                        new TextBox { Id = "project", DefaultText = "Northstar", Watermark = "Enter a name" },
                        new TextBox { AcceptsReturn = true, DefaultText = "Review the layout.\nShare the preview." },
                        new NumericUpDown { DefaultValue = 3, Minimum = 0, Maximum = 50 }),
                    Card("Layout and content",
                        new UniformGrid { Columns = 3, Spacing = 8, Children = [new Border { Class = "catalog-tile", Content = "One" }, new Border { Class = "catalog-tile", Content = "Two" }, new Border { Class = "catalog-tile", Content = "Three" }] },
                        new Separator()),
                    Card("Selection",
                        new ListBox { Class = "catalog-list", ItemsSource = s_channels, SelectedIndex = 1 },
                        new ComboBox { ItemsSource = s_views, DefaultSelectedIndex = 0 },
                        new AutoCompleteBox { ItemsSource = s_languages, Watermark = "Start typing" }),
                    Card("Tree and tabs",
                        new TreeView { Items = s_folders, DefaultExpandedKeys = s_expanded, DefaultSelectedKey = "drafts" },
                        new TabControl { Items = s_tabs }),
                    Card("Disclosure",
                        new Expander { Header = "Show more", DefaultIsExpanded = true, Children = [new UIText("Collapsing removes the contents.") { Class = "catalog-muted" }] },
                        new InfoBar { Title = "Saved", Message = "Your changes are stored.", Severity = InfoBarSeverity.Success }),
                    Card("Progress and range",
                        new Slider { Minimum = 0, Maximum = 100, DefaultValue = 40 },
                        new ProgressBar { Value = 60, ShowProgressText = true },
                        new ProgressBar { Value = 30 }),
                ],
            },
        ],
    };

    static UIHarness Controls(bool on, float scale = 1) => new(ControlsGallery, CatalogCss, 960, 1000, scale, newLayout: on, beforeMount: root =>
    {
        ((RenderPipeline)root.Pipeline!).AddStyleSheet(FluentTheme.StyleSheet);
        root.RootElement.SetAttributeOverride("data-aw-fluent", "");
        FluentTheme.SetVariant(root, FluentThemeVariant.Light);
    });

    [Fact]
    public void Controls_gallery_renders_the_same_in_both_layout_modes()
    {
        var off = Controls(false);
        var on = Controls(true);
        using var offImage = off.Render();
        using var onImage = on.Render();
        var diff = LayoutModeParity.Compare(off.Root.RootElement, on.Root.RootElement, offImage, onImage);
        Assert.True(diff.Rects == 0 && diff.Pixels == 0, "the gallery changed with the new layout:\n" + diff);
        GoldenImage.AssertMatches("controls-gallery", offImage, newLayout: false);
        GoldenImage.AssertMatches("controls-gallery", onImage, newLayout: true);
    }

    /// <summary>
    /// 块容器中的图文混排（文字、span、Kbd、Badge、按钮、Shadcn 链接样式）：这是开关要改变的写法——关闭时每个行内级子元素是独立的收缩适应盒、纵向堆叠，
    /// 开启时与文字同行（原子行内盒按基线对齐）。两种模式各有黄金图（开启模式的在 <c>Golden/new-layout</c>）。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Inline_content_in_a_block_flows_with_the_text_only_with_the_new_layout(bool on)
    {
        var h = new UIHarness(() => new Div
        {
            Class = "p-4 text-sm text-foreground bg-background",
            Children =
            [
                new Div
                {
                    Id = "para",
                    Children =
                    [
                        "Press ", new AwAUI.Shadcn.Kbd { Children = ["Ctrl"] }, " + ", new AwAUI.Shadcn.Kbd { Children = ["K"] }, " or see the ",
                        new Span("guide") { Class = "font-medium text-primary underline underline-offset-4" }, ". ",
                        new AwAUI.Shadcn.Badge { Children = ["New"] }, " ",
                        new AwAUI.Shadcn.Button { Size = AwAUI.Shadcn.ButtonSize.Sm, Children = ["Open"] },
                    ],
                },
            ],
        }, width: 720, height: 200, appStyleSheets: true, newLayout: on);
        using var image = h.Render(Color.White);
        var para = h.ById("para").GetBoundingClientRect();
        GoldenImage.AssertMatches("inline-content", image, newLayout: on);
        // 开启：一行（按钮决定行高）；关闭：各个行内级子元素纵向堆叠
        if (on) Assert.True(para.Height < 40, $"expected one line, got {para}");
        else Assert.True(para.Height > 80, $"expected stacked boxes, got {para}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shadcn_galleries_match_their_goldens_in_both_layout_modes(bool on)
    {
        var s1 = ShadcnGoldenTests.Harness(on);
        using var s1Image = s1.Render(Color.White);
        GoldenImage.AssertMatches("shadcn-s1-light", s1Image, newLayout: on);
        var s2 = ShadcnS2GoldenTests.Harness(newLayout: on);
        using var s2Image = s2.Render(Color.White);
        GoldenImage.AssertMatches("shadcn-s2-light", s2Image, newLayout: on);
    }

    [Fact]
    public void Shadcn_galleries_have_the_same_geometry_in_both_layout_modes()
    {
        var off = ShadcnGoldenTests.Harness(false);
        var on = ShadcnGoldenTests.Harness(true);
        using (var a = off.Render(Color.White))
        using (var b = on.Render(Color.White))
        {
            // S1 的 Table 在表格布局开启时改用原生表格（多一个 colgroup，行的 border-b 是折叠格线，比 grid 近似低 1px），按设计不同：
            // 只比较表格容器本身的盒（外部几何不变），不比较表格内部，像素比较排除容器区域（原生表格另见 TableTests 与 shadcn-table-native 黄金图）
            var container = on.FindAll(e => e.GetAttribute("data-slot") == "table-container").Single();
            Assert.Equal(off.FindAll(e => e.GetAttribute("data-slot") == "table-container").Single().BoundingRect, container.BoundingRect);
            var diff = LayoutModeParity.Compare(off.Root.RootElement, on.Root.RootElement, a, b,
                ignore: [container.BoundingRect], skip: e => e.GetAttribute("data-slot") == "table");
            Assert.True(diff.Rects == 0 && diff.Pixels == 0, "S1 changed with the new layout:\n" + diff);
        }
        var off2 = ShadcnS2GoldenTests.Harness(newLayout: false);
        var on2 = ShadcnS2GoldenTests.Harness(newLayout: true);
        using (var a = off2.Render(Color.White))
        using (var b = on2.Render(Color.White))
        {
            var diff = LayoutModeParity.Compare(off2.Root.RootElement, on2.Root.RootElement, a, b);
            Assert.True(diff.Rects == 0 && diff.Pixels == 0, "S2 changed with the new layout:\n" + diff);
        }
    }

    // ------------------------------------------------------------ 开销对比（AWAUI_LAYOUT_PERF=1）

    [Fact]
    public void Frame_cost_in_both_layout_modes()
    {
        if (!LayoutModeParity.PerfEnabled) return;
        foreach (var on in new[] { false, true })
        {
            string mode = on ? "on" : "off";
            Measure("controls-gallery", mode, () => Controls(on), h => (h.ById("hover-a"), h.ById("hover-b")), 960, 1000);
            Measure("shadcn-s1", mode, () => ShadcnGoldenTests.Harness(on), h => (h.ById("save"), h.ById("cancel")), 640, 480);
            Measure("shadcn-s2", mode, () => ShadcnS2GoldenTests.Harness(newLayout: on),
                h => (h.FindAll(e => e.Tag == "button" && e.IsVisible).First(), h.FindAll(e => e.Tag == "button" && e.IsVisible).Last()), 640, 560);
        }
    }

    static void Measure(string scene, string mode, Func<UIHarness> build, Func<UIHarness, (Element, Element)> targets, float width, float height)
    {
        var h = build();
        var (a, b) = targets(h);
        var pa = a.GetBoundingClientRect().Center;
        var pb = b.GetBoundingClientRect().Center;
        LayoutModeParity.Report(scene + " hover", mode, LayoutModeParity.Measure(h.Root, i => h.MoveTo(i % 2 == 0 ? pa : pb)));
        LayoutModeParity.Report(scene + " relayout", mode, LayoutModeParity.MeasureRelayout(h.Root, width, height));
        LayoutModeParity.Report(scene + " restyle (sheets)", mode, LayoutModeParity.MeasureRestyle(h.Root, sheets: true));
        LayoutModeParity.Report(scene + " restyle (env)", mode, LayoutModeParity.MeasureRestyle(h.Root, sheets: false));
    }

    /// <summary>每个实例保留的托管内存（每个进程一种模式：<c>AWAUI_LAYOUT_PERF_MODE=off|on</c>）。</summary>
    [Fact]
    public void Retained_memory_per_layout_mode()
    {
        if (LayoutModeParity.RetainedMode is not { } on) return;
        string mode = on ? "on" : "off";
        LayoutModeParity.Report($"{"controls-gallery retained",-34} {mode,-4} {LayoutModeParity.RetainedPerInstance(() => Controls(on))} B/instance");
        LayoutModeParity.Report($"{"shadcn-s1 retained",-34} {mode,-4} {LayoutModeParity.RetainedPerInstance(() => ShadcnGoldenTests.Harness(on))} B/instance");
        LayoutModeParity.Report($"{"shadcn-s2 retained",-34} {mode,-4} {LayoutModeParity.RetainedPerInstance(() => ShadcnS2GoldenTests.Harness(newLayout: on))} B/instance");
    }
}
