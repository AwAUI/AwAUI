using System.Collections.Generic;

namespace AwAUI.Tailwind.UnitTests;

/// <summary>
/// <see cref="TailwindIntrospection"/> 的不足测试：补全、解释、冲突、排序与空输入。
/// 这些能力供 IDE 语言服务使用，必须只依赖编译器已加载的样式表（含用户 <c>@theme</c>）。
/// </summary>
public class IntrospectionTests
{
    static TailwindIntrospection Create() => TailwindCompiler.CreateDefault().Introspection;

    static IReadOnlyList<string> Texts(IReadOnlyList<TailwindCompletion> completions)
    {
        var texts = new List<string>(completions.Count);
        foreach (var c in completions) texts.Add(c.Text);
        return texts;
    }

    [Theory]
    [InlineData("flex", "flex")]
    [InlineData("bg-", "bg-red-500")]
    [InlineData("text-", "text-red-500")]
    [InlineData("text-", "text-sm")]
    [InlineData("grid-cols-", "grid-cols-3")]
    public void Completion_contains_expected_candidates(string prefix, string expected)
    {
        var texts = Texts(Create().CompleteCandidate(prefix));
        Assert.Contains(expected, texts);
    }

    [Fact]
    public void Completion_of_variant_stack_keeps_the_stack()
    {
        var texts = Texts(Create().CompleteCandidate("dark:hover:"));
        Assert.NotEmpty(texts);
        Assert.Contains("dark:hover:flex", texts);
        Assert.All(texts, t => Assert.StartsWith("dark:hover:", t, StringComparison.Ordinal));
    }

    [Fact]
    public void Completion_lists_registered_variant_names()
    {
        var texts = Texts(Create().CompleteCandidate("hov"));
        Assert.Contains("hover:", texts);
    }

    [Fact]
    public void Custom_theme_color_appears_in_completion_and_explanation()
    {
        var compiler = TailwindCompiler.Create("@import \"tailwindcss\";\n@theme { --color-brand: #ff0000; }");
        var introspection = compiler.Introspection;

        var texts = Texts(introspection.CompleteCandidate("bg-"));
        Assert.Contains("bg-brand", texts);

        var explanation = introspection.ExplainCandidate("bg-brand");
        Assert.True(explanation.IsKnown);
        Assert.NotNull(explanation.Css);
        Assert.Contains(explanation.Declarations, d => d.Property == "background-color" && d.Value.Contains("--color-brand"));
        Assert.Single(explanation.Colors);
        Assert.Equal("#FF0000", explanation.Colors[0].Hex);
    }

    [Fact]
    public void Explain_known_candidate_returns_declarations_and_color()
    {
        var explanation = Create().ExplainCandidate("bg-red-500");
        Assert.True(explanation.IsKnown);
        Assert.Contains(explanation.Declarations, d => d.Property == "background-color" && d.Value.Contains("--color-red-500"));
        Assert.NotEmpty(explanation.Colors);
        Assert.StartsWith("rgb(", explanation.Colors[0].Css, StringComparison.Ordinal);
        Assert.Contains("背景颜色", explanation.Description);
    }

    [Fact]
    public void Explain_unknown_candidate_returns_suggestions_and_does_not_throw()
    {
        var explanation = Create().ExplainCandidate("flexx");
        Assert.False(explanation.IsKnown);
        Assert.Null(explanation.Css);
        Assert.Contains("flex", explanation.Suggestions);
    }

    [Fact]
    public void Find_conflicts_reports_group_and_survivor()
    {
        var conflicts = Create().FindConflicts(new[] { "px-2", "p-4" });
        Assert.Single(conflicts);
        Assert.Contains("px-2", conflicts[0].Classes);
        Assert.Contains("p-4", conflicts[0].Classes);
        Assert.Equal("p-4", conflicts[0].SurvivingClass);
    }

    [Fact]
    public void Find_conflicts_respects_variants()
    {
        var conflicts = Create().FindConflicts(new[] { "px-2", "hover:p-4" });
        Assert.Empty(conflicts);
    }

    [Fact]
    public void Sort_classes_is_idempotent_and_puts_variants_after_base()
    {
        var introspection = Create();
        var input = new[] { "hover:bg-red-500", "p-4", "flex", "dark:flex" };
        var sorted = introspection.SortClasses(input);
        var again = introspection.SortClasses(sorted);
        Assert.Equal(sorted, again);
        // v4 属性排序：display 在 padding 之前；所有基础工具类都在变体类之前。
        Assert.True(Index(sorted, "flex") < Index(sorted, "p-4"));
        Assert.True(Index(sorted, "p-4") < Index(sorted, "hover:bg-red-500"));
        Assert.True(Index(sorted, "hover:bg-red-500") < Index(sorted, "dark:flex"));
    }

    [Fact]
    public void Null_and_empty_inputs_are_handled()
    {
        var introspection = Create();
        Assert.Empty(introspection.CompleteCandidate(null));
        Assert.Empty(introspection.CompleteCandidate(""));
        Assert.Empty(introspection.CompleteCandidate("   "));
        Assert.False(introspection.ExplainCandidate(null).IsKnown);
        Assert.False(introspection.ExplainCandidate("").IsKnown);
        Assert.Empty(introspection.FindConflicts(null));
        Assert.Empty(introspection.FindConflicts(new[] { "  " }));
        Assert.Empty(introspection.SortClasses(null));
    }

    static int Index(IReadOnlyList<string> list, string value)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i] == value) return i;
        }
        return -1;
    }
}
