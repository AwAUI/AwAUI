using AwAUI.Css.Media;
using AwAUI.Graphics;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 进程级 <see cref="AwAUI.UI.AppStyleSheets"/> 与 xUnit 并行测试类的隔离：其他测试类（<c>AppStyleSheetLiveTests</c>）会全局登记样式表，
/// <see cref="PipelineHarness"/> 必须能按 <see cref="RenderPipeline.IncludeAppStyleSheets"/> 排除它们。否则断言精确级联结果或首帧重算次数的
/// 测试会随并行调度偶发失败（应用样式表在帧开始时以 Author 来源加入，特异性相同时后加入者胜出）。
/// 夹具默认排除，只有显式测试全局样式表的用例才传 <c>includeAppStyleSheets: true</c>。
/// </summary>
public class AppStyleSheetIsolationTests
{
    static string UniqueName() => "test:isolation:" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Harness_with_app_sheets_excluded_ignores_process_global_registrations()
    {
        // 与 InvalidationTests 相同形状：类选择器 + 深色媒体查询；全局登记项若被加入会以更晚的出现顺序覆盖颜色。
        const string css = ".awaui-isolation-excluded { color: #000000; } "
                           + "@media (prefers-color-scheme: dark) { .awaui-isolation-excluded { color: #ffffff; } }";
        AppStyleSheets.Register(".awaui-isolation-excluded { color: #ff0000; }", UniqueName());

        var h = new PipelineHarness(new Text("x") { Id = "t", Class = "awaui-isolation-excluded" }, css,
            includeAppStyleSheets: false);
        var media = h.Pipeline.StyleEngine.Environment.Media;
        media.ColorScheme = MediaColorScheme.Dark;
        h.Pipeline.StyleEngine.EnvironmentChanged();
        h.Pipeline.InvalidateAll();
        h.Frame();

        var style = h.El("t").ComputedStyle!;
        Assert.Equal(Color.White, style.ResolveColor(style.Color));
    }

    [Fact]
    public void Harness_with_app_sheets_included_sees_process_global_registrations()
    {
        // 对照：显式选择加入（与生产默认的 RenderPipeline.IncludeAppStyleSheets=true 一致）时会看到进程级登记项，
        // 证明上一条测试排除的正是这条通路。
        AppStyleSheets.Register(".awaui-isolation-included { color: #ff0000; }", UniqueName());

        var h = new PipelineHarness(new Text("x") { Id = "t", Class = "awaui-isolation-included" },
            includeAppStyleSheets: true);
        h.Frame();

        var style = h.El("t").ComputedStyle!;
        Assert.Equal(Color.Parse("#ff0000"), style.ResolveColor(style.Color));
    }
}
