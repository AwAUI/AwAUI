using System;
using System.Linq;
using AwAUI.Controls.UnitTests.Integration;
using AwAUI.UI;
using UIText = AwAUI.UI.Text;

namespace AwAUI.Shadcn.Integration.S2;

/// <summary>
/// S2 Table: the responsive container and native semantic tags keep the official data-slots, and the row picks up
/// the muted background when it contains an expanded control (has-aria-expanded, as in the web class list).
/// </summary>
public class TableTests
{
    static TableTests() => ShadcnTheme.Register();

    // 表格布局开关（design/27）：null 取管线默认值。grid 近似的用例显式关闭，原生表格的用例显式开启（见文件末尾）
    static UIHarness Harness(Func<Node> render, bool? newLayout = null) =>
        new(render, appStyleSheets: true, width: 500, height: 300, newLayout: newLayout);

    static string? A(Element e, string name) => e.GetAttribute(name);

    static Element Slot(UIHarness h, string slot) =>
        h.FindAll(e => A(e, "data-slot") == slot).First();

    [Fact]
    public void Table_renders_a_container_and_the_native_semantic_tags()
    {
        var h = Harness(() => new Table
        {
            Children =
            [
                new TableCaption { Children = [new UIText("Invoices")] },
                new TableHeader
                {
                    Children =
                    [
                        new TableRow { Children = [new TableHead { Children = [new UIText("Invoice")] }] },
                    ],
                },
                new TableBody
                {
                    Children =
                    [
                        new TableRow { Children = [new TableCell { Children = [new UIText("INV-001")] }] },
                    ],
                },
                new TableFooter
                {
                    Children =
                    [
                        new TableRow { Children = [new TableCell { Children = [new UIText("Total")] }] },
                    ],
                },
            ],
        });

        var container = Slot(h, "table-container");
        Assert.Contains("overflow-x-auto", container.Classes);
        var table = Slot(h, "table");
        Assert.Equal("table", table.Tag);
        Assert.Same(container, table.Parent);

        Assert.Equal("caption", Slot(h, "table-caption").Tag);
        Assert.Equal("thead", Slot(h, "table-header").Tag);
        Assert.Equal("tbody", Slot(h, "table-body").Tag);
        Assert.Equal("tfoot", Slot(h, "table-footer").Tag);
        Assert.Equal("tr", Slot(h, "table-row").Tag);
        Assert.Equal("th", Slot(h, "table-head").Tag);
        Assert.Equal("td", Slot(h, "table-cell").Tag);
    }

    [Fact]
    public void Table_row_uses_the_muted_background_when_it_contains_an_expanded_control()
    {
        var expandedControl = new Div();
        expandedControl.Attributes["aria-expanded"] = "true";

        var h = Harness(() => new Table
        {
            Children =
            [
                new TableBody
                {
                    Children =
                    [
                        new TableRow
                        {
                            Rest = new AttributeDictionary { ["id"] = "plain" },
                            Children = [new TableCell { Children = [new UIText("closed")] }],
                        },
                        new TableRow
                        {
                            Rest = new AttributeDictionary { ["id"] = "expanded" },
                            Children = [new TableCell { Children = [expandedControl] }],
                        },
                    ],
                },
            ],
        });

        var plain = h.FindAll(e => A(e, "id") == "plain").Single();
        var expanded = h.FindAll(e => A(e, "id") == "expanded").Single();

        Assert.NotEqual(plain.ComputedStyle?.BackgroundColor, expanded.ComputedStyle?.BackgroundColor);
    }

    static Table SampleTable(string? columns = null) => new()
    {
        Columns = columns,
        Children =
        [
            new TableCaption { Children = [new UIText("Invoices")] },
            new TableHeader
            {
                Children =
                [
                    new TableRow
                    {
                        Children =
                        [
                            new TableHead { Children = [new UIText("Invoice")] },
                            new TableHead { Children = [new UIText("Status")] },
                        ],
                    },
                ],
            },
            new TableBody
            {
                Children =
                [
                    new TableRow
                    {
                        Children =
                        [
                            new TableCell { Children = [new UIText("INV-001")] },
                            new TableCell { Children = [new UIText("Paid")] },
                        ],
                    },
                ],
            },
            new TableFooter
            {
                Children =
                [
                    new TableRow { Children = [new TableCell { Children = [new UIText("Total")] }] },
                ],
            },
        ],
    };

    static void AssertHasClasses(Element element, params string[] expected)
    {
        foreach (string name in expected) Assert.Contains(name, element.Classes);
    }

    [Fact]
    public void Table_container_wraps_the_native_table_with_the_official_classes()
    {
        var h = Harness(() => SampleTable(), newLayout: false);

        var container = Slot(h, "table-container");
        AssertHasClasses(container, "relative", "w-full", "overflow-x-auto");

        var table = Slot(h, "table");
        Assert.Same(container, table.Parent);
        Assert.Equal("table", table.Tag);
        AssertHasClasses(table, "w-full", "caption-bottom", "text-sm", "block");

        AssertHasClasses(Slot(h, "table-header"), "[&_tr]:border-b");
        AssertHasClasses(Slot(h, "table-body"), "[&_tr:last-child]:border-0");
        AssertHasClasses(Slot(h, "table-footer"), "border-t", "bg-muted/50", "font-medium", "[&>tr]:last:border-b-0");
        AssertHasClasses(Slot(h, "table-row"), "border-b", "transition-colors", "hover:bg-muted/50",
            "data-[state=selected]:bg-muted", "has-aria-expanded:bg-muted/50");
        AssertHasClasses(Slot(h, "table-head"), "h-10", "px-2", "text-left", "align-middle", "font-medium",
            "whitespace-nowrap", "text-foreground");
        AssertHasClasses(Slot(h, "table-cell"), "p-2", "align-middle", "whitespace-nowrap");
    }

    [Fact]
    public void Table_caption_uses_the_official_new_york_v4_classes()
    {
        var h = Harness(() => SampleTable(), newLayout: false);

        var caption = Slot(h, "table-caption");
        Assert.Equal("caption", caption.Tag);
        Assert.Equal(Slot(h, "table"), caption.Parent);
        Assert.Equal(new[] { "block", "mt-4", "text-sm", "text-muted-foreground" }.OrderBy(x => x),
            caption.Classes.OrderBy(x => x));
    }

    [Fact]
    public void Table_columns_become_the_row_grid_template()
    {
        var h = Harness(() => SampleTable("200px 1fr"), newLayout: false);

        var table = Slot(h, "table");
        Assert.Contains("--aw-table-columns: 200px 1fr", A(table, "style"));

        var row = Slot(h, "table-row");
        Assert.Equal("200px 1fr", row.ComputedStyle!.GridTemplateColumns.ToString());
    }

    [Fact]
    public void Table_columns_accepts_a_bare_count_and_sizes_rows_with_fr_tracks()
    {
        var h = Harness(() => SampleTable("2"), newLayout: false);

        var table = Slot(h, "table");
        Assert.Contains("--aw-table-columns: repeat(2, minmax(0, 1fr))", A(table, "style"));
        var row = Slot(h, "table-row");
        Assert.Contains("repeat(2", row.ComputedStyle!.GridTemplateColumns.ToString());
    }

    [Fact]
    public void Table_colspan_spans_the_grid_and_keeps_the_native_attribute()
    {
        var h = Harness(() => new Table
        {
            Columns = "3",
            Children =
            [
                new TableBody
                {
                    Children =
                    [
                        new TableRow
                        {
                            Children =
                            [
                                new TableCell { ColSpan = 2, Children = [new UIText("wide")] },
                                new TableCell
                                {
                                    Rest = new AttributeDictionary { ["colspan"] = "2" },
                                    Children = [new UIText("also wide")],
                                },
                            ],
                        },
                    ],
                },
            ],
        }, newLayout: false);

        var cells = h.FindAll(e => A(e, "data-slot") == "table-cell");
        Assert.Equal("2", A(cells[0], "colspan"));
        Assert.Contains("grid-column: span 2", cells[0].InlineStyle ?? "");
        Assert.Equal(2, cells[0].ComputedStyle!.GridColumnStart.Integer);

        // colspan supplied through Rest is translated the same way.
        Assert.Equal("2", A(cells[1], "colspan"));
        Assert.Contains("grid-column: span 2", cells[1].InlineStyle ?? "");
    }

    [Fact]
    public void Table_rowspan_is_kept_as_semantic_metadata_only()
    {
        var h = Harness(() => new Table
        {
            Children =
            [
                new TableBody
                {
                    Children =
                    [
                        new TableRow
                        {
                            Children =
                            [
                                new TableCell { RowSpan = 2, Children = [new UIText("tall")] },
                                new TableCell { Children = [new UIText("next")] },
                            ],
                        },
                    ],
                },
            ],
        }, newLayout: false);

        var cell = h.FindAll(e => A(e, "data-slot") == "table-cell").First();
        Assert.Equal("2", A(cell, "rowspan"));
        // The per-row grids cannot span rows, so no grid placement is emitted.
        Assert.DoesNotContain("grid-row", cell.InlineStyle ?? "");
    }

    [Fact]
    public void Table_renders_headless_with_stacked_rows_and_visible_text()
    {
        var h = Harness(() => SampleTable("1fr 1fr"), newLayout: false);

        var caption = Slot(h, "table-caption").GetBoundingClientRect();
        var header = Slot(h, "table-header").GetBoundingClientRect();
        var body = Slot(h, "table-body").GetBoundingClientRect();
        var footer = Slot(h, "table-footer").GetBoundingClientRect();

        Assert.True(caption.Width > 0 && caption.Height > 0, "caption has no box");
        Assert.True(caption.Top < header.Top, "caption should be laid out above the header in DOM order");
        Assert.True(header.Top < body.Top, "header row should sit above the body row");
        Assert.True(body.Top < footer.Top, "footer row should sit below the body row");

        var head = Slot(h, "table-head").GetBoundingClientRect();
        Assert.True(head.Width > 0 && head.Height >= 30, $"header cell box was {head}");

        using var bitmap = h.Render();
        var pixels = bitmap.ToRgbaUnpremultiplied();
        int dark = 0;
        for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i] < 128 && pixels[i + 1] < 128 && pixels[i + 2] < 128) dark++;
        Assert.True(dark > 100, $"expected rendered table text, found {dark} dark pixels");
    }

    // ------------------------------------------------------------ 原生表格（表格布局开启，design/27 §5）

    /// <summary>
    /// shadcn 文档中的发票表（4 列、3 行、跨 3 列的合计行、标题在下方）。文字在 <see cref="AwAUI.Text.Testing.TestTextEngine"/> 中每字 1em（14px）宽，
    /// 浏览器对照页用同宽的行内块代替文字，两边的内容宽度相同。
    /// </summary>
    static Table InvoiceTable(string? columns = null)
    {
        static TableRow Row(string id, string invoice, string status, string method, string amount) => new()
        {
            Rest = new AttributeDictionary { ["id"] = id },
            Children =
            [
                new TableCell { Children = [new UIText(invoice)] },
                new TableCell { Children = [new UIText(status)] },
                new TableCell { Children = [new UIText(method)] },
                new TableCell { Class = "text-right", Children = [new UIText(amount)] },
            ],
        };
        return new Table
        {
            Columns = columns,
            Children =
            [
                new TableCaption { Rest = new AttributeDictionary { ["id"] = "caption" }, Children = [new UIText("A list of your recent invoices.")] },
                new TableHeader
                {
                    Children =
                    [
                        new TableRow
                        {
                            Rest = new AttributeDictionary { ["id"] = "head" },
                            Children =
                            [
                                new TableHead { Children = [new UIText("Invoice")] },
                                new TableHead { Children = [new UIText("Status")] },
                                new TableHead { Children = [new UIText("Method")] },
                                new TableHead { Class = "text-right", Children = [new UIText("Amount")] },
                            ],
                        },
                    ],
                },
                new TableBody
                {
                    Children =
                    [
                        Row("r1", "INV001", "Paid", "Credit Card", "$250.00"),
                        Row("r2", "INV002", "Pending", "PayPal", "$150.00"),
                        Row("r3", "INV003", "Unpaid", "Bank Transfer", "$350.00"),
                    ],
                },
                new TableFooter
                {
                    Children =
                    [
                        new TableRow
                        {
                            Rest = new AttributeDictionary { ["id"] = "foot" },
                            Children =
                            [
                                new TableCell { ColSpan = 3, Children = [new UIText("Total")] },
                                new TableCell { Class = "text-right", Children = [new UIText("$750.00")] },
                            ],
                        },
                    ],
                },
            ],
        };
    }

    static UIHarness Native(Func<Node> render) => new(render, appStyleSheets: true, width: 700, height: 240, newLayout: true);

    [Fact]
    public void Native_table_uses_table_display_and_the_official_class_lists()
    {
        var h = Native(() => InvoiceTable());

        Assert.Equal(Css.Values.CssDisplay.Table, Slot(h, "table").ComputedStyle!.Display);
        Assert.Equal(Css.Values.CssDisplay.TableHeaderGroup, Slot(h, "table-header").ComputedStyle!.Display);
        Assert.Equal(Css.Values.CssDisplay.TableRowGroup, Slot(h, "table-body").ComputedStyle!.Display);
        Assert.Equal(Css.Values.CssDisplay.TableFooterGroup, Slot(h, "table-footer").ComputedStyle!.Display);
        Assert.Equal(Css.Values.CssDisplay.TableRow, Slot(h, "table-row").ComputedStyle!.Display);
        Assert.Equal(Css.Values.CssDisplay.TableCell, Slot(h, "table-head").ComputedStyle!.Display);
        Assert.Equal(Css.Values.CssDisplay.TableCell, Slot(h, "table-cell").ComputedStyle!.Display);
        Assert.Equal(Css.Values.CssDisplay.TableCaption, Slot(h, "table-caption").ComputedStyle!.Display);
        // preflight 的 border-collapse: collapse 让行的 border-b 成为格线（与浏览器相同）
        Assert.Equal(Css.Values.CssBorderCollapse.Collapse, Slot(h, "table").ComputedStyle!.BorderCollapse);

        // 与 shadcn new-york-v4 的类名逐字相同：没有近似用的 block / grid / flex 与 --aw-table-columns
        Assert.Equal(new[] { "caption-bottom", "text-sm", "w-full" }, Slot(h, "table").Classes.OrderBy(x => x));
        Assert.Null(A(Slot(h, "table"), "style"));
        Assert.Equal(new[] { "has-aria-expanded:bg-muted/50", "hover:bg-muted/50", "data-[state=selected]:bg-muted", "border-b", "transition-colors" }.OrderBy(x => x),
            Slot(h, "table-row").Classes.OrderBy(x => x));
        foreach (var slot in new[] { "table-header", "table-body", "table-footer", "table-row", "table-head", "table-cell", "table-caption" })
            foreach (var display in new[] { "block", "grid", "flex" })
                Assert.DoesNotContain(display, Slot(h, slot).Classes);
        AssertHasClasses(Slot(h, "table-head"), "h-10", "px-2", "text-left", "align-middle", "font-medium", "whitespace-nowrap", "text-foreground");
        AssertHasClasses(Slot(h, "table-cell"), "p-2", "align-middle", "whitespace-nowrap");
        Assert.Equal(new[] { "mt-4", "text-muted-foreground", "text-sm" }, Slot(h, "table-caption").Classes.OrderBy(x => x));
        // 跨列只有属性，不再写 grid-column
        var total = h.FindAll(e => A(e, "colspan") == "3").Single();
        Assert.Null(total.InlineStyle);
    }

    /// <summary>
    /// 与浏览器对照（Chromium 系 Edge 无头模式，同一份类名的等价 CSS + preflight，700px 宽，文字换成同宽的行内块）：
    /// 列宽按 max-content 比例分配 147.77 / 147.77 / 256.66 / 147.81，跨行对齐；表头行 40、正文行 37（含折叠后的半条格线）、
    /// 合计行 36.5，标题在表格下方 16px（y = 203.5）。AwAUI 按设备像素取整，允许 1px 的差。
    /// </summary>
    [Fact]
    public void Native_table_columns_line_up_across_rows_like_the_browser()
    {
        var h = Native(() => InvoiceTable());

        float[] browserX = [0, 147.77f, 295.53f, 552.19f, 700];
        float[] browserY = [0, 40, 77, 114, 151, 187.5f];
        string[] rows = ["head", "r1", "r2", "r3"];
        for (int r = 0; r < rows.Length; r++)
        {
            var row = h.ById(rows[r]);
            var rr = row.GetBoundingClientRect();
            Assert.InRange(rr.Top, browserY[r] - 1, browserY[r] + 1);
            Assert.InRange(rr.Bottom, browserY[r + 1] - 1, browserY[r + 1] + 1);
            for (int c = 0; c < 4; c++)
            {
                var cell = row.Children[c].GetBoundingClientRect();
                Assert.InRange(cell.Left, browserX[c] - 1, browserX[c] + 1);
                Assert.InRange(cell.Right, browserX[c + 1] - 1, browserX[c + 1] + 1);
            }
        }
        // 合计行：第一个单元格跨 3 列，最后一列与上面各行对齐
        var foot = h.ById("foot");
        Assert.InRange(foot.Children[0].GetBoundingClientRect().Right, browserX[3] - 1, browserX[3] + 1);
        Assert.InRange(foot.Children[1].GetBoundingClientRect().Left, browserX[3] - 1, browserX[3] + 1);
        Assert.InRange(foot.GetBoundingClientRect().Bottom, browserY[5] - 1, browserY[5] + 1);

        // caption-bottom：标题在表格下方，上外边距 16px，宽度等于表格
        var caption = h.ById("caption").GetBoundingClientRect();
        Assert.InRange(caption.Top, 203.5f - 1, 203.5f + 1);
        Assert.InRange(caption.Width, 699, 701);

        using var image = h.Render(Color.White);
        GoldenImage.AssertMatches("shadcn-table-native", image, newLayout: true);
    }

    [Fact]
    public void Native_table_spans_rows_and_columns()
    {
        var h = Native(() => new Table
        {
            Children =
            [
                new TableBody
                {
                    Children =
                    [
                        new TableRow
                        {
                            Children =
                            [
                                new TableCell { RowSpan = 2, Rest = new AttributeDictionary { ["id"] = "tall" }, Children = [new UIText("tall")] },
                                new TableCell { Rest = new AttributeDictionary { ["id"] = "a" }, Children = [new UIText("a")] },
                                new TableCell { Children = [new UIText("b")] },
                            ],
                        },
                        new TableRow
                        {
                            Children =
                            [
                                new TableCell { ColSpan = 2, Rest = new AttributeDictionary { ["id"] = "wide" }, Children = [new UIText("wide")] },
                            ],
                        },
                    ],
                },
            ],
        });

        var tall = h.ById("tall").GetBoundingClientRect();
        var a = h.ById("a").GetBoundingClientRect();
        var wide = h.ById("wide").GetBoundingClientRect();
        // rowspan 覆盖两行；第二行的跨列单元格从第 2 列开始、占满第 2、3 列
        Assert.Equal(tall.Top, a.Top, 0.5f);
        Assert.Equal(tall.Bottom, wide.Bottom, 0.5f);
        Assert.Equal(a.Left, wide.Left, 0.5f);
        Assert.Equal(700, wide.Right, 0.5f);
    }

    [Fact]
    public void Native_table_columns_become_a_colgroup_with_fixed_layout()
    {
        var h = Native(() => InvoiceTable("200px repeat(2, minmax(0, 1fr)) 10%"));

        var table = Slot(h, "table");
        Assert.Contains("table-fixed", table.Classes);
        Assert.Equal(Css.Values.CssTableLayout.Fixed, table.ComputedStyle!.TableLayout);
        var colgroup = table.Children.Single(e => e.Tag == "colgroup");
        // HTML 的内容模型：caption 之后、表头之前
        Assert.Equal("caption", table.Children[0].Tag);
        Assert.Same(colgroup, table.Children[1]);
        Assert.Equal(4, colgroup.Children.Count);

        // 长度轨道成为列宽，fr 轨道平分剩余宽度：200 / 210 / 210 / 70
        var head = h.ById("head");
        float[] widths = [200, 215, 215, 70];
        for (int c = 0; c < 4; c++) Assert.InRange(head.Children[c].GetBoundingClientRect().Width, widths[c] - 1, widths[c] + 1);
        Assert.Equal(head.Children[1].GetBoundingClientRect().Left, h.ById("r1").Children[1].GetBoundingClientRect().Left, 0.5f);
    }

    [Theory]
    [InlineData("3", new string?[] { null, null, null })]
    [InlineData("200px 1fr", new string?[] { "200px", null })]
    [InlineData("2.5rem minmax(0,1fr) 12%", new string?[] { "2.5rem", null, "12%" })]
    [InlineData("repeat(2, 80px auto) calc(10px + 2em)", new string?[] { "80px", null, "80px", null, "calc(10px + 2em)" })]
    public void Native_columns_map_length_tracks_to_col_widths(string columns, string?[] expected)
    {
        var h = Native(() => InvoiceTable(columns));
        var cols = h.FindAll(e => e.Tag == "col");
        Assert.Equal(expected, cols.Select(c => c.InlineStyle is { } style ? style.Substring("width: ".Length) : null));
    }
}
