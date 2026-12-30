using AwAUI.Css;
using AwAUI.UI;

namespace AwAUI.DevTools.Tests;

/// <summary>编辑的往返细节：!important 不能在编辑值时被悄悄丢掉；没有改动的提交不发请求。</summary>
public class EditRoundTripTests
{
    static StyleSheet[] SheetsWithImportant() =>
        Harness.CounterSheets().Append(StyleSheet.Parse("#count { color: #00ff00 !important; }", "important.css")).ToArray();

    static StyleBlock CountIdRule(Harness h) => h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == "#count");

    [Fact]
    public void Editing_the_value_of_an_important_declaration_keeps_it_important()
    {
        using var h = new Harness(sheets: SheetsWithImportant());
        h.Open();
        var count = h.AppById("count");
        h.ClickPanel(h.PanelRow(count.UniqueId)!);
        var rule = CountIdRule(h);
        var decl = rule.Decls.Single(d => d.Name == "color");
        Assert.True(decl.Important);

        // 编辑框里的初始文本就是显示的值（含 !important，同浏览器）；用户只改颜色部分
        h.Model.BeginEdit(rule, rule.Decls.IndexOf(decl));
        Assert.Equal("#00ff00 !important", h.Model.EditDraft);
        h.Model.CommitEdit(h.Model.EditDraft.Replace("#00ff00", "#ff0000"));
        h.Settle();

        var after = CountIdRule(h).Decls.Single(d => d.Name == "color");
        Assert.Equal("#ff0000", after.Value);
        Assert.True(after.Important, "!important was dropped by the edit");
        Assert.True(h.CountAppPixels(count.BoundingRect, Harness.IsRed) > 20);
    }

    [Fact]
    public void Committing_an_unchanged_value_sends_no_request()
    {
        using var h = new Harness(sheets: SheetsWithImportant());
        h.Open();
        h.ClickPanel(h.PanelRow(h.AppById("count").UniqueId)!);
        var rule = CountIdRule(h);
        int requests = h.Model.RequestCount;
        h.Model.BeginEdit(rule, rule.Decls.FindIndex(d => d.Name == "color"));
        h.Model.CommitEdit(h.Model.EditDraft);
        h.Settle();
        Assert.Equal(requests, h.Model.RequestCount);
        Assert.Null(h.Model.Editing);
    }
}

public class EditDeferredRefreshTests
{
    [Fact]
    public void A_refresh_deferred_during_an_edit_still_happens_when_the_edit_changes_nothing()
    {
        using var h = new Harness();
        h.Open();
        var count = h.AppById("count");
        h.ClickPanel(h.PanelRow(count.UniqueId)!);
        var rule = h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == ".count");
        h.Model.BeginEdit(rule, rule.Decls.FindIndex(d => d.Name == "color"));
        h.Settle();
        // 编辑期间应用变化（文本变了 → textChanged → 刷新被推迟）
        int requests = h.Model.RequestCount;
        h.ClickApp(h.AppById("increment"));
        Assert.Equal(requests, h.Model.RequestCount);
        // 原样提交：没有修改要发，但推迟的刷新要补上（getMatchedRules + getComputedStyle + getBoxModel）
        h.Model.CommitEdit(h.Model.EditDraft);
        h.Settle();
        Assert.Equal(requests + 3, h.Model.RequestCount);
    }
}

/// <summary>Issue #336：禁用单声明规则、禁用规则全部声明与禁用内联样式时保留未勾选声明，并可重新启用恢复实际样式。</summary>
public class StyleDisableRestoreTests
{
    static StyleSheet[] SheetsWithSingleDeclRule() =>
        Harness.CounterSheets().Append(StyleSheet.Parse("@layer utilities { #count { border: 4px solid #ff0000; } }", "utilities.css")).ToArray();

    static Element DeclElement(Harness h, string ruleKey, string prop)
    {
        var block = Harness.Descendants(h.PanelRoot).First(e => e.GetAttribute("data-rule") == ruleKey);
        return Harness.Descendants(block).First(e => e.GetAttribute("data-decl") == prop);
    }

    static Element ScrollDeclIntoView(Harness h, string ruleKey, string prop)
    {
        var side = h.PanelById("dt-side")!;
        var decl = DeclElement(h, ruleKey, prop);
        float overflow = decl.BoundingRect.Bottom - side.BoundingRect.Bottom + 16;
        if (overflow > 0)
        {
            h.Model.ScrollSideBy(overflow);
            h.Settle();
            decl = DeclElement(h, ruleKey, prop);
        }
        return decl;
    }

    [Fact]
    public void Disabling_single_declaration_rule_keeps_unchecked_declaration_and_reenabling_restores_style()
    {
        using var h = new Harness(sheets: SheetsWithSingleDeclRule());
        h.Open();
        var count = h.AppById("count");
        h.ClickPanel(h.PanelRow(count.UniqueId)!);

        var rule = h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == "#count");
        string ruleId = rule.RuleId!;
        Assert.Single(rule.Decls);
        Assert.Equal("4px", h.Model.Computed!.Single(c => c.Name == "border-top-width").Value);
        Assert.True(h.CountAppPixels(count.BoundingRect, Harness.IsRed) > 50);

        // 禁用唯一声明（@layer utilities 排在未分层规则 .count 之后，先滚入右侧可视区再点击）
        h.ClickPanel(ScrollDeclIntoView(h, ruleId, "border").Children.First(c => c.HasClass("dt-check")));
        Assert.Null(h.Model.StylesError);

        // 规则与未勾选声明必须保留在面板中
        var afterDisableRule = h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == "#count");
        var disabledDecl = Assert.Single(afterDisableRule.Decls);
        Assert.Equal("border", disabledDecl.Name);
        Assert.Equal("4px solid #ff0000", disabledDecl.Value);
        Assert.True(disabledDecl.Disabled);

        // 面板 DOM 呈现未勾选复选框与删除线
        var declEl = DeclElement(h, ruleId, "border");
        Assert.True(declEl.HasClass("off"));
        Assert.Equal("true", declEl.GetAttribute("data-disabled"));
        var checkEl = declEl.Children.First(c => c.HasClass("dt-check"));
        Assert.False(checkEl.HasClass("on"));
        Assert.Equal("false", checkEl.GetAttribute("aria-checked"));
        Assert.Contains(Harness.Descendants(declEl), e => e.HasClass("dt-strike"));

        // 实际样式生效：红色边框消失，计算值回退为 0px
        Assert.Equal(0, h.CountAppPixels(count.BoundingRect, Harness.IsRed));
        Assert.Equal("0px", h.Model.Computed!.Single(c => c.Name == "border-top-width").Value);

        // 再次点击复选框重新启用：样式与渲染像素恢复
        h.ClickPanel(checkEl);
        var restoredRule = h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == "#count");
        var restoredDecl = Assert.Single(restoredRule.Decls);
        Assert.False(restoredDecl.Disabled);
        Assert.Equal("active", restoredDecl.Status);
        var restoredEl = DeclElement(h, ruleId, "border");
        Assert.False(restoredEl.HasClass("off"));
        Assert.Null(restoredEl.GetAttribute("data-disabled"));
        var restoredCheck = restoredEl.Children.First(c => c.HasClass("dt-check"));
        Assert.True(restoredCheck.HasClass("on"));
        Assert.Equal("true", restoredCheck.GetAttribute("aria-checked"));
        Assert.DoesNotContain(Harness.Descendants(restoredEl), e => e.HasClass("dt-strike"));
        Assert.Equal("4px", h.Model.Computed!.Single(c => c.Name == "border-top-width").Value);
        Assert.True(h.CountAppPixels(count.BoundingRect, Harness.IsRed) > 50);
    }

    [Fact]
    public void Disabling_all_declarations_in_multi_declaration_rule_keeps_all_and_allows_selective_restore()
    {
        using var h = new Harness(sheets: Harness.CounterSheets().Append(
            StyleSheet.Parse("#count { color: #ff0000; font-size: 32px; }", "multi.css")).ToArray());
        h.Open();
        var count = h.AppById("count");
        h.ClickPanel(h.PanelRow(count.UniqueId)!);

        string ruleId = h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == "#count").RuleId!;
        Assert.True(h.CountAppPixels(count.BoundingRect, Harness.IsRed) > 20);
        Assert.Equal("32px", h.Model.Computed!.Single(c => c.Name == "font-size").Value);

        // 依次禁用全部声明
        h.ClickPanel(DeclElement(h, ruleId, "color").Children.First(c => c.HasClass("dt-check")));
        h.ClickPanel(DeclElement(h, ruleId, "font-size").Children.First(c => c.HasClass("dt-check")));

        var disabledRule = h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == "#count");
        Assert.Equal(2, disabledRule.Decls.Count);
        Assert.All(disabledRule.Decls, d => Assert.True(d.Disabled));
        Assert.Equal(0, h.CountAppPixels(count.BoundingRect, Harness.IsRed));
        Assert.Equal("26px", h.Model.Computed!.Single(c => c.Name == "font-size").Value);

        // 单独恢复 color：font-size 保持禁用，color 生效
        h.ClickPanel(DeclElement(h, ruleId, "color").Children.First(c => c.HasClass("dt-check")));
        var partialRule = h.Model.Styles!.Sections[0].Blocks.Single(b => b.Selector == "#count");
        Assert.False(partialRule.Decls.Single(d => d.Name == "color").Disabled);
        Assert.True(partialRule.Decls.Single(d => d.Name == "font-size").Disabled);
        Assert.True(h.CountAppPixels(count.BoundingRect, Harness.IsRed) > 20);
        Assert.Equal("26px", h.Model.Computed!.Single(c => c.Name == "font-size").Value);

        // 恢复 font-size：全部恢复
        h.ClickPanel(DeclElement(h, ruleId, "font-size").Children.First(c => c.HasClass("dt-check")));
        Assert.Equal("32px", h.Model.Computed!.Single(c => c.Name == "font-size").Value);
    }

    [Fact]
    public void Disabling_and_reenabling_single_inline_declaration_preserves_checkbox_and_updates_pixels()
    {
        using var h = new Harness();
        h.Open();
        var count = h.AppById("count");
        h.ClickPanel(h.PanelRow(count.UniqueId)!);

        var inline = h.Model.Styles!.Sections[0].Blocks.Single(b => b.IsInline);
        h.Model.BeginEdit(inline, -1);
        h.Model.CommitEdit("color: #ff0000");
        h.Settle();
        Assert.True(h.CountAppPixels(count.BoundingRect, Harness.IsRed) > 20);

        // 禁用唯一内联声明
        h.ClickPanel(DeclElement(h, "inline", "color").Children.First(c => c.HasClass("dt-check")));
        var disabled = Assert.Single(h.Model.Styles!.Sections[0].Blocks.Single(b => b.IsInline).Decls);
        Assert.True(disabled.Disabled);
        Assert.Equal(0, h.CountAppPixels(count.BoundingRect, Harness.IsRed));
        Assert.Contains(Harness.Descendants(DeclElement(h, "inline", "color")), e => e.HasClass("dt-strike"));

        // 重新启用内联声明
        h.ClickPanel(DeclElement(h, "inline", "color").Children.First(c => c.HasClass("dt-check")));
        var restored = Assert.Single(h.Model.Styles!.Sections[0].Blocks.Single(b => b.IsInline).Decls);
        Assert.False(restored.Disabled);
        Assert.True(h.CountAppPixels(count.BoundingRect, Harness.IsRed) > 20);
    }
}
