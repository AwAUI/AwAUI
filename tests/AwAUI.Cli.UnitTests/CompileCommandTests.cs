using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class CompileCommandTests
{
    const string SimplePage = "<div class=\"page\">\n    <text>Hello</text>\n</div>\n";

    [Fact]
    public void Compile_writes_generated_csharp_to_stdout()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Hello.awaui", SimplePage);

        CliRun run = CliHarness.Run("compile", file);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("partial class Hello", run.Output);
        Assert.Contains("build", run.Output, System.StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, run.Error);
    }

    [Fact]
    public void Compile_writes_output_files_to_the_output_directory()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Hello.awaui", SimplePage);
        string outputDirectory = Path.Combine(temp.Path, "gen");

        CliRun run = CliHarness.Run("compile", "--output", outputDirectory, file);

        Assert.Equal(0, run.ExitCode);
        string generated = Path.Combine(outputDirectory, "Hello.awaui.g.cs");
        Assert.True(File.Exists(generated), "missing " + generated);
        Assert.Contains("partial class Hello", File.ReadAllText(generated));
    }

    [Fact]
    public void Compile_recurses_directories_and_compiles_every_file()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Pages/Alpha.awaui", "<div><text>a</text></div>\n");
        temp.WriteFile("Pages/Sub/Beta.awaui", "<div><text>b</text></div>\n");

        CliRun run = CliHarness.Run("compile", Path.Combine(temp.Path, "Pages"));

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("partial class Alpha", run.Output);
        Assert.Contains("partial class Beta", run.Output);
    }

    [Fact]
    public void Compile_reports_syntax_errors_and_fails()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Broken.awaui", "<div>\n");

        CliRun run = CliHarness.Run("compile", file);

        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("AW4001", run.Error);
    }

    [Fact]
    public void Compile_with_output_fails_when_two_inputs_share_a_base_name()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Pages/A/Index.awaui", "<div><text>a</text></div>\n");
        temp.WriteFile("Pages/B/Index.awaui", "<div><text>b</text></div>\n");
        string outputDirectory = Path.Combine(temp.Path, "gen");

        CliRun run = CliHarness.Run("compile", "--output", outputDirectory, Path.Combine(temp.Path, "Pages"));

        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("冲突", run.Error);
        Assert.Contains("A" + Path.DirectorySeparatorChar + "Index.awaui", run.Error);
        Assert.Contains("B" + Path.DirectorySeparatorChar + "Index.awaui", run.Error);
        // 检测发生在写文件之前：不会只留下后一个组件的输出。
        Assert.False(File.Exists(Path.Combine(outputDirectory, "Index.awaui.g.cs")));
    }

    [Fact]
    public void Compile_reports_missing_input_and_fails()
    {
        using var temp = new TempDirectory();
        string missing = Path.Combine(temp.Path, "Nope.awaui");

        CliRun run = CliHarness.Run("compile", missing);

        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("找不到", run.Error);
    }

    [Fact]
    public void Compile_without_paths_fails_with_usage()
    {
        CliRun run = CliHarness.Run("compile");
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("至少一个", run.Error);
    }
}
