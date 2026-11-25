using AwAUI.TestSupport;
using AwAUI.UI;

namespace AwAUI.DevTools.Tests;

/// <summary>
/// 新布局（行内格式化 + 表格布局两个开关，design/27）的 DevTools 验收：面板（元素树、样式页、计算值页、事件页）与应用中的检查叠加层
/// 在关闭与开启两种模式下的元素几何与像素相同。两个窗口的管线都显式设置（运行中切换会整树重建），默认与 <c>AWAUI_NEW_LAYOUT=1</c> 的测试运行都覆盖。
/// </summary>
public class NewLayoutParityTests
{
    static Harness Open(bool on)
    {
        var h = new Harness();
        h.Open();
        LayoutModeParity.Apply(h.App.Pipeline, on);
        LayoutModeParity.Apply(h.P.Host!.Pipeline, on);
        h.Settle();
        // 选中一个元素：样式页有内容，应用中画出检查叠加层
        h.ClickPanel(h.PanelRow(h.AppById("count").UniqueId)!);
        h.Settle();
        return h;
    }

    static void AssertSame(Harness off, Harness on, string what)
    {
        // 工具栏右侧的连接状态显示目标窗口的序号（「w1」「w12」，UIDevTools 的进程内计数）：两个装配的文字必然不同、宽度可能不同，
        // 这一段（状态与把它推到右侧的弹性空白）不比较几何，像素比较排除它在两边的范围
        static bool Connection(Element e) => e.ClassName is "dt-conn" or "dt-spacer";
        float scale = (float)off.PanelWindow.RenderScale;
        var ignore = new[] { off, on }
            .SelectMany(h => Harness.Descendants(h.PanelRoot).Where(Connection))
            .Select(e => e.GetBoundingClientRect())
            .Select(r => new Rect(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale))
            .ToList();
        var panel = LayoutModeParity.Compare(off.PanelRoot, on.PanelRoot, off.PanelWindow.Framebuffer, on.PanelWindow.Framebuffer, ignore: ignore, skip: Connection);
        Assert.True(panel.Rects == 0 && panel.Pixels == 0, $"DevTools panel ({what}) changed with the new layout:\n{panel}");
        var app = LayoutModeParity.Compare(off.App.Root.RootElement, on.App.Root.RootElement, off.AppWindow.Framebuffer, on.AppWindow.Framebuffer);
        Assert.True(app.Rects == 0 && app.Pixels == 0, $"application with the inspector overlay ({what}) changed with the new layout:\n{app}");
    }

    [Fact]
    public void Panel_and_overlay_render_the_same_in_both_layout_modes()
    {
        using var off = Open(false);
        using var on = Open(true);
        AssertSame(off, on, "styles");
        off.ClickPanel(off.PanelById("dt-tab-computed")!);
        on.ClickPanel(on.PanelById("dt-tab-computed")!);
        AssertSame(off, on, "computed");

        // 事件页：日志条目数取决于两次装配各自收到的协议事件（切换开关会多一次整树重建），只比较条目的几何。先在应用中点一次，保证两边都有条目
        off.ClickApp(off.AppById("increment"));
        on.ClickApp(on.AppById("increment"));
        off.ClickPanel(off.PanelById("dt-tab-events")!);
        on.ClickPanel(on.PanelById("dt-tab-events")!);
        var offRow = Harness.Descendants(off.PanelRoot).First(e => e.ClassName == "dt-log-row");
        var onRow = Harness.Descendants(on.PanelRoot).First(e => e.ClassName == "dt-log-row");
        // 详情文字含各自的节点序号，宽度可能不同：只比较行与方法列
        Assert.Equal(offRow.BoundingRect, onRow.BoundingRect);
        Assert.Equal(offRow.Children[0].BoundingRect, onRow.Children[0].BoundingRect);
        Assert.Equal(offRow.Children[1].BoundingRect.Y, onRow.Children[1].BoundingRect.Y);
    }

    [Fact]
    public void Frame_cost_in_both_layout_modes()
    {
        if (!LayoutModeParity.PerfEnabled) return;
        foreach (var on in new[] { false, true })
        {
            using var h = Open(on);
            var root = h.P.Host!.Root;
            var rows = h.PanelRows();
            var pa = rows[1].GetBoundingClientRect().Center;
            var pb = rows[2].GetBoundingClientRect().Center;
            // 面板中的悬停（行高亮 + 应用中的叠加层经协议更新；这里只计面板这一侧的帧）
            var cost = LayoutModeParity.Measure(root, i => h.MovePanelNoFrame(i % 2 == 0 ? pa : pb));
            LayoutModeParity.Report("devtools-panel hover", on ? "on" : "off", cost);
            var size = h.P.Host!.Pipeline.Viewport;
            LayoutModeParity.Report("devtools-panel relayout", on ? "on" : "off", LayoutModeParity.MeasureRelayout(root, size.Width, size.Height));
        }
    }

    /// <summary>面板 + 应用每个实例保留的托管内存（每个进程一种模式：<c>AWAUI_LAYOUT_PERF_MODE=off|on</c>）。</summary>
    [Fact]
    public void Retained_memory_per_layout_mode()
    {
        if (LayoutModeParity.RetainedMode is not { } on) return;
        LayoutModeParity.Report($"{"devtools-panel+app retained",-34} {(on ? "on" : "off"),-4} {LayoutModeParity.RetainedPerInstance(() => Open(on), count: 4)} B/instance");
    }
}
