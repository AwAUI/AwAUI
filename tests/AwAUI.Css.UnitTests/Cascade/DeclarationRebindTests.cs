using AwAUI.Css.Cascade;
using AwAUI.Css.Values;

namespace AwAUI.Css.UnitTests.Cascade;

public class DeclarationRebindTests
{
    [Fact]
    public void Rebind_preserves_order_and_maps_the_winning_selector_and_declaration_to_new_source()
    {
        var e = new StyleEngine();
        var node = new El("div", "x", "a");
        var oldSheet = e.AddStyleSheet(StyleSheet.Parse("div, #x {color:red}", "theme.css"));
        e.AddStyleSheet(StyleSheet.Parse("#x {color:green}"));
        var oldRecord = new StyleMatchRecord();
        var oldStyle = e.Resolve(node, null, oldRecord);
        int builds = e.IndexBuilds;
        int generation = e.InputGeneration;
        int compilation = e.CompileGeneration;
        var replacement = StyleSheet.Parse("\n\ndiv, #x {color:blue !important}", "theme.css");
        var changed = e.ReplaceStyleSheet(oldSheet, replacement)!;
        var record = new StyleMatchRecord();
        var style = e.Resolve(node, null, record);
        Assert.Equal(builds, e.IndexBuilds);
        Assert.Equal(generation + 1, e.InputGeneration);
        Assert.Equal(compilation + 1, e.CompileGeneration);
        Assert.Equal("rgb(0, 0, 255)", style.GetPropertyValueText("color"));
        Assert.Equal("rgb(0, 128, 0)", oldStyle.GetPropertyValueText("color"));
        var rule = Assert.IsType<CssStyleRule>(replacement.Rules[0]);
        var winner = record.GetWinner(CssPropertyId.Color)!;
        Assert.Same(changed, winner.Rule.StyleSheet);
        Assert.Same(rule, winner.Rule.Rule);
        Assert.Same(rule.Selectors.Selectors[1], winner.Rule.MatchedSelector);
        Assert.Same(rule.Declarations[0], winner.Declaration);
        Assert.Equal(3, winner.Rule.SourceRange.Start.Line);
        Assert.Same(oldSheet, oldRecord.MatchedRules.Single(r => r.SelectorText == "div, #x").StyleSheet);
        Assert.Null(e.ReplaceStyleSheet(oldSheet, replacement));
    }

    [Fact]
    public void Duplicate_sheet_registrations_are_independent_and_incremental_prefix_reuses_blocks()
    {
        var e = new StyleEngine();
        var node = new El("div", "x", "a");
        const string prefix = "div {width:12px} ";
        var original = StyleSheet.Parse(prefix + ".a {color:red}");
        var first = e.AddStyleSheet(original);
        var second = e.AddStyleSheet(original);
        Assert.Equal("rgb(255, 0, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
        var edited = StyleSheet.ParseIncremental(prefix + ".a {color:blue}", null, original, prefix.Length);
        var updated = e.ReplaceStyleSheet(first, edited)!;
        Assert.Same(first.Blocks[original.Rules[0]], updated.Blocks[edited.Rules[0]]);
        Assert.Same(second.Blocks[original.Rules[1]], first.Blocks[original.Rules[1]]);
        Assert.Equal("rgb(255, 0, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
        Assert.Equal(1, e.IndexBuilds);
        Assert.True(e.RemoveStyleSheet(second));
        Assert.Equal("rgb(0, 0, 255)", e.Resolve(node, null).GetPropertyValueText("color"));
        Assert.Equal(2, e.IndexBuilds);
    }

    [Fact]
    public void Repeated_var_edits_refresh_substitutions_even_for_reused_sheet_objects()
    {
        var e = new StyleEngine();
        var node = new El("div");
        var light = StyleSheet.Parse("div {--ink:red; color:var(--ink)}");
        var dark = StyleSheet.Parse("div {--ink:blue; color:var(--ink)}");
        var handle = e.AddStyleSheet(light);
        var old = e.Resolve(node, null);
        for (int i = 0; i < 8; i++)
        {
            bool useDark = i % 2 == 0;
            handle = e.ReplaceStyleSheet(handle, useDark ? dark : light)!;
            Assert.Equal(useDark ? "rgb(0, 0, 255)" : "rgb(255, 0, 0)", e.Resolve(node, null).GetPropertyValueText("color"));
            Assert.Equal(1, e.IndexBuilds);
        }
        Assert.Equal("rgb(255, 0, 0)", old.GetPropertyValueText("color"));
    }

    [Theory]
    [InlineData("div {color:blue} .b {height:2px}")]
    [InlineData("div {color:blue}")]
    [InlineData("div {color:blue} .a {}")]
    [InlineData("div {color:blue} @layer z { .a {height:2px} }")]
    public void Structure_changes_rebuild_the_index(string css)
    {
        var e = new StyleEngine();
        var handle = e.AddStyleSheet(StyleSheet.Parse("div {color:red} .a {height:1px}"));
        var node = new El("div");
        e.Resolve(node, null);
        e.ReplaceStyleSheet(handle, StyleSheet.Parse(css));
        Assert.Equal("rgb(0, 0, 255)", e.Resolve(node, null).GetPropertyValueText("color"));
        Assert.Equal(2, e.IndexBuilds);
    }

    [Fact]
    public void Feature_changes_do_not_reuse_attr_or_generated_content_metadata()
    {
        var e = new StyleEngine();
        var sheet = e.AddStyleSheet(StyleSheet.Parse("div {color:red}"));
        e.Resolve(new El("div"), null);
        sheet = e.ReplaceStyleSheet(sheet, StyleSheet.Parse("div {color:blue}"), out bool stable)!;
        Assert.True(stable);
        sheet = e.ReplaceStyleSheet(sheet, StyleSheet.Parse("div {--label:attr(data-caption)}"), out stable)!;
        Assert.False(stable);
        sheet = e.ReplaceStyleSheet(sheet, StyleSheet.Parse("div {color:green}"), out stable)!;
        Assert.False(stable);
        e.ReplaceStyleSheet(sheet, StyleSheet.Parse("div {content:'hello'}"), out stable);
        Assert.False(stable);
    }

    [Fact]
    public void Invalid_values_always_report_diagnostics_on_the_correct_handle()
    {
        var e = new StyleEngine();
        var invalid = StyleSheet.Parse("div {width:wrong; color:red}");
        var first = e.AddStyleSheet(invalid);
        e.Resolve(new El("div"), null);
        var second = e.ReplaceStyleSheet(first, invalid)!;
        Assert.Single(first.Diagnostics);
        Assert.Single(second.Diagnostics);
        var valid = e.ReplaceStyleSheet(second, StyleSheet.Parse("div {width:1px;color:blue}"))!;
        Assert.Empty(valid.Diagnostics);
        Assert.Equal("1px", e.Resolve(new El("div"), null).GetPropertyValueText("width"));
    }
}
