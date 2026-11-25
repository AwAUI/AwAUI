using AwAUI.Controls.UnitTests.Integration;
using AwAUI.TestSupport;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI.Controls.DataGrid.UnitTests;

/// <summary>
/// 新布局（行内格式化 + 表格布局两个开关，design/27）的 DataGrid 验收：一万行、六列（文本、复选框、模板列）的大表在 Fluent 主题下，
/// 关闭与开启两种模式的元素几何与像素相同（DataGrid 用 flex / 绝对定位与显式 display 写成，不使用 CSS 表格布局）。
/// 两种模式都显式指定，默认与 <c>AWAUI_NEW_LAYOUT=1</c> 的测试运行都覆盖。开销测量见 <see cref="Frame_cost_in_both_layout_modes"/>。
/// </summary>
public class NewLayoutParityTests
{
    sealed class Row
    {
        public string Name { get; set; } = "";
        public string Owner { get; set; } = "";
        public int Count { get; set; }
        public bool Done { get; set; }
    }

    static DataGrid Grid()
    {
        var items = Enumerable.Range(0, 10_000)
            .Select(i => new Row { Name = "Item " + i, Owner = i % 3 == 0 ? "Ada" : "Grace", Count = i * 7 % 100, Done = i % 2 == 0 })
            .ToList();
        var grid = new DataGrid { Style = "height:560px;width:880px;", ItemsSource = items };
        grid.Columns.Add(new DataGridTextColumn { Header = "Name", Binding = nameof(Row.Name), Width = DataGridLength.Pixel(180) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Owner", Binding = nameof(Row.Owner), Width = DataGridLength.Pixel(140) });
        grid.Columns.Add(new DataGridTextColumn { Header = "Count", Binding = nameof(Row.Count), Width = DataGridLength.Pixel(100) });
        grid.Columns.Add(new DataGridCheckBoxColumn { Header = "Done", Binding = nameof(Row.Done), Width = DataGridLength.Pixel(80) });
        grid.Columns.Add(new DataGridTemplateColumn
        {
            Header = "Status",
            Width = DataGridLength.Pixel(160),
            CellTemplate = item => new Span(item is Row { Done: true } ? "complete" : "open") { Class = "status" },
        });
        grid.Columns.Add(new DataGridTextColumn { Header = "Notes", Binding = nameof(Row.Owner), Width = DataGridLength.Star(1) });
        return grid;
    }

    internal static UIHarness Harness(bool on) => new(Grid, ".status { padding: 2px 6px; border-radius: 4px; background-color: #e8f0fe; }",
        900, 600, newLayout: on, beforeMount: root =>
        {
            ((RenderPipeline)root.Pipeline!).AddStyleSheet(FluentTheme.StyleSheet);
            root.RootElement.SetAttributeOverride("data-aw-fluent", "");
            FluentTheme.SetVariant(root, FluentThemeVariant.Light);
        });

    [Fact]
    public void Large_grid_renders_the_same_in_both_layout_modes()
    {
        var off = Harness(false);
        var on = Harness(true);
        Assert.InRange(GridTest.Rows(on).Count, 10, 60);
        using var a = off.Render();
        using var b = on.Render();
        var diff = LayoutModeParity.Compare(off.Root.RootElement, on.Root.RootElement, a, b);
        Assert.True(diff.Rects == 0 && diff.Pixels == 0, "the data grid changed with the new layout:\n" + diff);
    }

    [Fact]
    public void Frame_cost_in_both_layout_modes()
    {
        if (!LayoutModeParity.PerfEnabled) return;
        foreach (var on in new[] { false, true })
        {
            string mode = on ? "on" : "off";
            var h = Harness(on);
            var rows = GridTest.Rows(h);
            var pa = rows[2].GetBoundingClientRect().Center;
            var pb = rows[3].GetBoundingClientRect().Center;
            LayoutModeParity.Report("datagrid-10k hover", mode, LayoutModeParity.Measure(h.Root, i => h.MoveTo(i % 2 == 0 ? pa : pb)));
            var scroller = GridTest.GridRoot(h).ScrollController!;
            LayoutModeParity.Report("datagrid-10k scroll", mode,
                LayoutModeParity.Measure(h.Root, i => scroller.JumpTo(0, (i % 40) * 37)));
            LayoutModeParity.Report("datagrid-10k relayout", mode, LayoutModeParity.MeasureRelayout(h.Root, 900, 600));
        }
    }

    /// <summary>每个实例保留的托管内存（每个进程一种模式：<c>AWAUI_LAYOUT_PERF_MODE=off|on</c>）。</summary>
    [Fact]
    public void Retained_memory_per_layout_mode()
    {
        if (LayoutModeParity.RetainedMode is not { } on) return;
        LayoutModeParity.Report($"{"datagrid-10k retained",-34} {(on ? "on" : "off"),-4} {LayoutModeParity.RetainedPerInstance(() => Harness(on))} B/instance");
    }
}
