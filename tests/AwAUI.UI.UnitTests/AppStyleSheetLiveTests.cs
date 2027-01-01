using AwAUI.Css;
using AwAUI.Css.Cascade;
using AwAUI.Css.Values;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// 应用样式表的热更新（design/23 机制 3、6）：<see cref="AppStyleSheet.Update"/> 改变内容版本与 <see cref="AppStyleSheets.Revision"/>，
/// 渲染管线在下一帧原位替换级联表并全量重算样式；未变化的表不会重复加入。
/// </summary>
public class AppStyleSheetLiveTests
{
    static Color C(string hex) => Color.Parse(hex);

    static Color BackgroundOf(Element e) => e.ComputedStyle!.ResolveColor(e.ComputedStyle.BackgroundColor);

    static List<CascadeStyleSheet> Applied(PipelineHarness h, AppStyleSheet sheet) =>
        h.Pipeline.StyleEngine.StyleSheets.Where(s => s.Sheet.SourceName == sheet.SourceName).ToList();

    static string Name(string tag) => "test:app-sheet:" + tag + ":" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Update_replaces_the_cascade_entry_and_restyles()
    {
        long revision = AppStyleSheets.Revision;
        var sheet = AppStyleSheets.Register(
            "#awaui-live-box { background-color: #112233; }", Name("live"));
        Assert.True(AppStyleSheets.Revision > revision);
        Assert.Equal(0, sheet.Version);

        var h = new PipelineHarness(new Div { Id = "awaui-live-box" }, includeAppStyleSheets: true);
        h.Frame();
        Assert.Equal(C("#112233"), BackgroundOf(h.El("awaui-live-box")));
        var before = Assert.Single(Applied(h, sheet));

        revision = AppStyleSheets.Revision;
        sheet.Update("#awaui-live-box { background-color: #ff0000; }");
        Assert.Equal(1, sheet.Version);
        Assert.True(AppStyleSheets.Revision > revision);
        Assert.Equal("#awaui-live-box { background-color: #ff0000; }", sheet.Text);

        h.Frame();
        Assert.Equal(C("#ff0000"), BackgroundOf(h.El("awaui-live-box")));
        // 旧表已移除：级联里只有一张同名表，且是新加入的句柄
        var after = Assert.Single(Applied(h, sheet));
        Assert.NotSame(before, after);
        Assert.Contains("background-color: #ff0000", after.Sheet.Text);
    }

    [Fact]
    public void Updating_one_sheet_does_not_readd_unchanged_sheets()
    {
        var first = AppStyleSheets.Register(
            "#awaui-live-first { background-color: #010203; }", Name("first"));
        var second = AppStyleSheets.Register(
            "#awaui-live-second { background-color: #040506; }", Name("second"));

        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Div { Id = "awaui-live-first" },
                new Div { Id = "awaui-live-second" },
            ],
        }, includeAppStyleSheets: true);
        h.Frame();
        var firstBefore = Assert.Single(Applied(h, first));
        var secondBefore = Assert.Single(Applied(h, second));
        Assert.Equal(C("#010203"), BackgroundOf(h.El("awaui-live-first")));

        first.Update("#awaui-live-first { background-color: #090a0b; }");
        h.Frame();

        // 未变化的表仍是原来的级联句柄，没有重复加入；更新第一张也不把它移到级联末尾
        var firstAfter = Assert.Single(Applied(h, first));
        var secondAfter = Assert.Single(Applied(h, second));
        Assert.NotSame(firstBefore, firstAfter);
        Assert.Same(secondBefore, secondAfter);
        var cascade = h.Pipeline.StyleEngine.StyleSheets;
        int firstIndex = -1, secondIndex = -1;
        for (int i = 0; i < cascade.Count; i++)
        {
            if (ReferenceEquals(cascade[i], firstAfter)) firstIndex = i;
            if (ReferenceEquals(cascade[i], secondAfter)) secondIndex = i;
        }
        Assert.True(firstIndex >= 0 && secondIndex >= 0 && firstIndex < secondIndex);
        Assert.Equal(C("#090a0b"), BackgroundOf(h.El("awaui-live-first")));
        Assert.Equal(C("#040506"), BackgroundOf(h.El("awaui-live-second")));
    }

    [Fact]
    public void Incremental_update_reuses_the_parsed_prefix_and_only_reparses_the_tail()
    {
        const string before =
            "#awaui-inc-a { background-color: #112233; }\n#awaui-inc-b { background-color: #445566; }\n";
        var sheet = AppStyleSheets.Register(before, Name("incremental"));
        var first = sheet.StyleSheet;
        Assert.Equal(2, first.Rules.Count);

        const string after =
            "#awaui-inc-a { background-color: #112233; }\n#awaui-inc-b { background-color: #778899; }\n#awaui-inc-c { background-color: #aabbcc; }\n";
        int changedAt = after.IndexOf("#awaui-inc-b", StringComparison.Ordinal);
        long revision = AppStyleSheets.Revision;
        sheet.Update(after, changedAt);

        Assert.Equal(1, sheet.Version);
        Assert.True(AppStyleSheets.Revision > revision);
        Assert.Equal(after, sheet.Text);

        var second = sheet.StyleSheet;
        Assert.NotSame(first, second);
        // 变化点之前的规则仍是同一个对象（绝对区间继续有效），尾部规则按新文本的绝对偏移解析
        Assert.Same(first.Rules[0], second.Rules[0]);
        Assert.Equal(3, second.Rules.Count);
        Assert.Equal(after.IndexOf("#awaui-inc-c", StringComparison.Ordinal), second.Rules[2].Range.Start.Offset);
    }

    [Fact]
    public void Incremental_update_with_a_stale_offset_falls_back_to_a_full_parse()
    {
        const string before = "#awaui-inc-x { background-color: #010203; }";
        var sheet = AppStyleSheets.Register(before, Name("incremental-fallback"));
        var first = sheet.StyleSheet;

        const string after = "#awaui-inc-y { background-color: #040506; }";
        // 偏移声称前缀相同，但实际不同：退回整段解析，结果仍正确
        sheet.Update(after, before.Length - 1);
        var second = sheet.StyleSheet;

        Assert.NotSame(first.Rules[0], second.Rules[0]);
        Assert.Equal(after, second.Text);
        Assert.Equal(StyleSheet.Parse(after).Rules[0].Range, second.Rules[0].Range);
    }

    [Fact]
    public void Back_to_back_incremental_updates_parse_the_latest_text()
    {
        const string text0 = "#awaui-inc-m { color: red; }\n";
        var sheet = AppStyleSheets.Register(text0, Name("incremental-twice"));
        Assert.Single(sheet.StyleSheet.Rules);

        const string text1 = "#awaui-inc-m { color: red; }\n#awaui-inc-n { margin: 0 }\n";
        const string text2 = "#awaui-inc-m { color: red; }\n#awaui-inc-n { margin: 1px }\n#awaui-inc-o { padding: 0 }\n";
        // 第一次增量尚未被读取时又来了第二次：无法叠加偏移，应安全地退化为整段解析
        sheet.Update(text1, text1.IndexOf("#awaui-inc-n", StringComparison.Ordinal));
        sheet.Update(text2, text2.IndexOf("#awaui-inc-n", StringComparison.Ordinal));

        Assert.Equal(2, sheet.Version);
        Assert.Equal(text2, sheet.Text);
        var parsed = sheet.StyleSheet;
        Assert.Equal(3, parsed.Rules.Count);
        Assert.Equal(text2.IndexOf("#awaui-inc-m", StringComparison.Ordinal), parsed.Rules[0].Range.Start.Offset);
    }

    [Fact]
    public void Incremental_update_rejects_an_out_of_range_offset()
    {
        var sheet = AppStyleSheets.Register(".a { color: red; }", Name("incremental-invalid"));
        Assert.Throws<ArgumentOutOfRangeException>(() => sheet.Update(".a { }", -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => sheet.Update(".a { }", 7));
        Assert.Throws<ArgumentNullException>(() => sheet.Update(null!, 0));
        Assert.Equal(0, sheet.Version);
    }

    [Fact]
    public void Repeated_update_with_same_text_still_bumps_version_revision_and_replaces()
    {
        var sheet = AppStyleSheets.Register("#awaui-live-same { background-color: #102030; }", Name("same"));
        var h = new PipelineHarness(new Div { Id = "awaui-live-same" }, includeAppStyleSheets: true);
        h.Frame();
        var first = Assert.Single(Applied(h, sheet));

        long revision = AppStyleSheets.Revision;
        sheet.Update(sheet.Text);
        Assert.Equal(1, sheet.Version);
        Assert.True(AppStyleSheets.Revision > revision);
        h.Frame();
        Assert.Equal(C("#102030"), BackgroundOf(h.El("awaui-live-same")));
        Assert.NotSame(first, Assert.Single(Applied(h, sheet)));
    }

    [Fact]
    public void Multiple_tailwind_app_sheets_deduplicate_base_and_utility_duplicates_without_clobbering_responsive_or_theme_rules()
    {
        string tag = Guid.NewGuid().ToString("N");
        string cBase = "tw-base-" + tag;
        string cCustom = "tw-custom-" + tag;
        string cHide = "tw-hide-" + tag;
        string cShow = "tw-show-" + tag;
        string cP6 = "tw-p6-" + tag;
        string cP12 = "tw-p12-" + tag;
        string cNew = "tw-new-" + tag;

        var lib = AppStyleSheets.Register(
            "@layer theme, base, components, utilities;\n" +
            $"@layer base {{ .{cBase} {{ border-style: solid; border-width: 1px; border-color: #000000; }} .{cBase} {{ border-color: #123456; }} }}\n" +
            $"@layer utilities {{ .{cHide} {{ display: none; }} .sm\\:{cShow} {{ @media (width >= 40rem) {{ display: block; }} }} .{cP6} {{ padding: 24px; }} .md\\:{cP12} {{ @media (width >= 48rem) {{ padding: 48px; }} }} }}\n",
            "tailwind:TestLib/lib-" + tag + ".css");

        AppStyleSheets.Register(
            "@layer theme, base, components, utilities;\n" +
            $"@layer base {{ .{cBase} {{ border-style: solid; border-width: 1px; border-color: #000000; }} .{cCustom} {{ color: #654321; }} }}\n" +
            $"@layer utilities {{ .{cHide} {{ display: none; }} .{cP6} {{ padding: 24px; }} .{cNew} {{ background-color: #abcdef; }} }}\n",
            "tailwind:TestApp/app-" + tag + ".css");

        var h = new PipelineHarness(new Div
        {
            Children =
            [
                new Div { Id = "resp-vis", Class = $"{cHide} sm:{cShow}" },
                new Div { Id = "resp-pad", Class = $"{cP6} md:{cP12}" },
                new Div { Id = "base-box", Class = $"{cBase} {cCustom} {cNew}" },
            ],
        }, width: 1024, height: 600, includeAppStyleSheets: true);
        h.Frame();

        Assert.Equal(CssDisplay.Block, h.El("resp-vis").ComputedStyle!.Display);
        Assert.Equal(48f, h.El("resp-pad").ComputedStyle!.PaddingTop.Resolve(0), precision: 1);
        var baseStyle = h.El("base-box").ComputedStyle!;
        Assert.Equal(C("#123456"), baseStyle.ResolveColor(baseStyle.BorderTopColor));
        Assert.Equal(C("#654321"), baseStyle.ResolveColor(baseStyle.Color));
        Assert.Equal(C("#abcdef"), BackgroundOf(h.El("base-box")));

        // Updating the earlier tailwind sheet re-syncs deduplication for subsequent tailwind sheets
        lib.Update(
            "@layer theme, base, components, utilities;\n" +
            $"@layer base {{ .{cBase} {{ border-style: solid; border-width: 1px; border-color: #000000; }} .{cBase} {{ border-color: #224466; }} }}\n" +
            $"@layer utilities {{ .{cHide} {{ display: none; }} .sm\\:{cShow} {{ @media (width >= 40rem) {{ display: flex; }} }} .{cP6} {{ padding: 24px; }} .md\\:{cP12} {{ @media (width >= 48rem) {{ padding: 56px; }} }} }}\n");
        h.Frame();

        Assert.Equal(CssDisplay.Flex, h.El("resp-vis").ComputedStyle!.Display);
        Assert.Equal(56f, h.El("resp-pad").ComputedStyle!.PaddingTop.Resolve(0), precision: 1);
        Assert.Equal(C("#224466"), h.El("base-box").ComputedStyle!.ResolveColor(h.El("base-box").ComputedStyle!.BorderTopColor));
    }
}
