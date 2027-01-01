using AwAUI.Css;
using AwAUI.UI;

namespace AwAUI.UI.UnitTests;

public class TailwindSheetUpdateTests
{
    [Fact]
    public void Dedup_prefix_tracks_three_tailwind_sheets_and_never_filters_a_sheet_against_itself()
    {
        string id = Guid.NewGuid().ToString("N");
        string x = ".x" + id;
        string y = ".y" + id;
        string z = ".z" + id;
        string Sheet(string body) => "@layer utilities{" + body + "}";
        string Rule(string selector, string color = "red") => selector + "{color:" + color + "}";
        var a = AppStyleSheets.Register(Sheet(Rule(x)), "tailwind:a/" + id);
        var b = AppStyleSheets.Register(Sheet(Rule(y) + Rule(x)), "tailwind:b/" + id);
        var other = AppStyleSheets.Register(Sheet(Rule(z)), "plain:" + id);
        var c = AppStyleSheets.Register(Sheet(Rule(x) + Rule(y) + Rule(z)), "tailwind:c/" + id);
        var h = new PipelineHarness(new Div(), includeAppStyleSheets: true);
        string[] Effective(AppStyleSheet sheet)
        {
            h.Frame();
            var rules = h.Pipeline.StyleEngine.StyleSheets.Single(s => s.Sheet.SourceName == sheet.SourceName).Sheet;
            return rules.EnumerateRules().OfType<CssStyleRule>().Select(r => r.SelectorText).ToArray();
        }
        Assert.Equal(new[] { z }, Effective(c));
        c.Update(Sheet(Rule(x) + Rule(y) + Rule(z) + Rule(z)));
        Assert.Equal(new[] { z, z }, Effective(c));
        a.Update(Sheet(Rule(x, "blue")));
        Assert.Equal(new[] { y, x }, Effective(b));
        Assert.Equal(new[] { z, z }, Effective(c));
        b.Update(Sheet(Rule(y, "red!important")));
        Assert.Equal(new[] { x, y, z, z }, Effective(c));
        other.Update(Sheet(Rule(x)));
        Assert.Equal(new[] { x, y, z, z }, Effective(c));
        a.Update(Sheet(Rule(x)));
        Assert.Equal(new[] { y, z, z }, Effective(c));
    }

    [Fact]
    public void Unread_edits_use_earliest_boundary_and_full_updates_invalidate_it()
    {
        const string head = "@layer base{.a{display:flex}}";
        const string utilities = "@layer utilities{.b{padding:2px}}";
        const string changed = "@layer utilities{.b{padding:4px}}";
        const string tail = "@layer theme{:root{--x:1}}";
        var sheet = new AppStyleSheet(head + utilities, "tailwind:example");
        var first = sheet.StyleSheet;
        sheet.Update(head + utilities + tail, head.Length + utilities.Length);
        sheet.Update(head + changed + tail, head.Length);
        var next = sheet.StyleSheet;
        Assert.Same(first.Rules[0], next.Rules[0]);
        Assert.Equal(3, next.Rules.Count);
        Assert.Equal("4px", Assert.IsType<CssStyleRule>(next.Rules[1].ChildRules[0]).Declarations[0].ValueText);
        sheet.Update(head + utilities);
        sheet.Update(head + utilities + tail, head.Length + utilities.Length);
        Assert.NotSame(next.Rules[0], sheet.StyleSheet.Rules[0]);
        Assert.Equal(4, sheet.Version);
    }
}
