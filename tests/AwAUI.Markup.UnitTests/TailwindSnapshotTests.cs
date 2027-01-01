using Microsoft.CodeAnalysis;

namespace AwAUI.Markup.UnitTests;

public class TailwindSnapshotTests
{
    const string Sheet = """
        @import "tailwindcss";
        @source inline("underline");
        @theme { --color-only: #abc; --color-other: #123; }
        .keep { @apply p-3; }
        @custom-variant fancy (&:hover);
        @utility custom { background: var(--color-other); }
        """;

    static GeneratorHarness Project(string markup) => new GeneratorHarness { AssemblyName = "Snapshot" }
        .Property("AwAUITailwindRegister", "false")
        .TailwindStylesheet("one.css", Sheet, "First")
        .TailwindStylesheet("two.css", Sheet.Replace("#abc", "#888"), "Second")
        .Awaui("Example.awaui", markup);

    static string[] Output(GeneratorDriver driver)
    {
        var run = driver.GetRunResult();
        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var files = run.GeneratedTrees.Where(t => t.FilePath.Contains("TailwindStyles.", StringComparison.Ordinal))
            .OrderBy(t => t.FilePath, StringComparer.Ordinal).Select(t => t.GetText().ToString()).ToArray();
        Assert.Equal(2, files.Length);
        return files;
    }

    [Fact]
    public void Deletion_readdition_and_parallel_driver_branches_equal_clean_builds()
    {
        const string initial = "<div class=\"text-only fancy:p-4 animate-spin shadow-md\"/>";
        var project = Project(initial);
        var compilation = project.CreateCompilation();
        var original = project.AdditionalTexts.Single(t => t.Path.EndsWith(".awaui", StringComparison.Ordinal));
        var initialDriver = project.CreateDriver().RunGenerators(compilation);
        string[] variants = ["<div/>", "<div class=\"custom md:mt-2 hover:text-other\"/>",
            "<div class=\"data-[x=1]:w-4 [@media(print)]:flex\"/>", "<div class=\"text-only animate-pulse\"/>", initial];
        var expected = variants.Select(text => Output(Project(text).CreateDriver().RunGenerators(compilation))).ToArray();
        Assert.Contains("#abc", expected[4][0]);
        Assert.Contains("#888", expected[4][1]);
        Assert.All(expected[0], code =>
        {
            Assert.DoesNotContain("--color-only:", code);
            Assert.DoesNotContain("@keyframes spin", code);
            Assert.Contains(".underline{", code);
            Assert.Contains(".keep{", code);
        });
        Parallel.For(0, 3, branch =>
        {
            var driver = initialDriver;
            AdditionalText old = original;
            for (int i = 0; i < variants.Length; i++)
            {
                int which = (i + branch) % variants.Length;
                var next = new GeneratorHarness.InMemoryAdditionalText(old.Path, variants[which]);
                driver = driver.ReplaceAdditionalText(old, next).RunGenerators(compilation);
                Assert.Equal(expected[which], Output(driver));
                old = next;
            }
        });
    }
}
