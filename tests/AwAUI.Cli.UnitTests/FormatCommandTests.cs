using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class FormatCommandTests
{
    // 未被格式化的输入：子元素没有缩进。
    const string Unformatted = "<div>\n<text>Hello</text>\n</div>\n";

    [Fact]
    public void Format_check_returns_2_and_keeps_the_file_for_unformatted_input()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Page.awaui", Unformatted);

        CliRun run = CliHarness.Run("format", "--check", file);

        Assert.Equal(CliApplication.ExitNotFormatted, run.ExitCode);
        Assert.Contains("需要格式化", run.Output);
        Assert.Equal(Unformatted, File.ReadAllText(file));
    }

    [Fact]
    public void Format_rewrites_the_file_and_is_idempotent()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Page.awaui", Unformatted);

        CliRun first = CliHarness.Run("format", file);
        Assert.Equal(0, first.ExitCode);
        Assert.Contains("已格式化", first.Output);

        string formatted = File.ReadAllText(file);
        Assert.NotEqual(Unformatted, formatted);
        Assert.Contains("    <text>Hello</text>", formatted);

        CliRun second = CliHarness.Run("format", file);
        Assert.Equal(0, second.ExitCode);
        Assert.Equal(formatted, File.ReadAllText(file));

        CliRun check = CliHarness.Run("format", "--check", file);
        Assert.Equal(0, check.ExitCode);
        Assert.Equal(string.Empty, check.Output);
    }

    [Fact]
    public void Format_refuses_syntax_errors_and_reports_them()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Broken.awaui", "<div>\n");

        CliRun run = CliHarness.Run("format", file);

        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("AW4001", run.Error);
        Assert.Equal("<div>\n", File.ReadAllText(file));
    }

    [Fact]
    public void Format_check_finds_any_unformatted_file_in_a_directory()
    {
        using var temp = new TempDirectory();
        string good = temp.WriteFile("Pages/Good.awaui", "<div>\n    <text>ok</text>\n</div>\n");
        temp.WriteFile("Pages/Bad.awaui", Unformatted);

        // 先确认 Good 已经是规范格式：如果不是，这个测试的前提就不成立。
        CliRun goodCheck = CliHarness.Run("format", "--check", good);
        Assert.Equal(0, goodCheck.ExitCode);

        CliRun run = CliHarness.Run("format", "--check", Path.Combine(temp.Path, "Pages"));
        Assert.Equal(CliApplication.ExitNotFormatted, run.ExitCode);
        Assert.Contains("Bad.awaui", run.Output);
        Assert.DoesNotContain("Good.awaui", run.Output);
    }

    [Fact]
    public void Format_without_paths_defaults_to_current_directory()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Page.awaui", Unformatted);
        string previousCwd = System.Environment.CurrentDirectory;
        System.Environment.CurrentDirectory = temp.Path;
        try
        {
            CliRun checkBefore = CliHarness.Run("format", "--check");
            Assert.Equal(CliApplication.ExitNotFormatted, checkBefore.ExitCode);
            Assert.Contains("Page.awaui", checkBefore.Output);

            CliRun format = CliHarness.Run("format");
            Assert.Equal(0, format.ExitCode);
            Assert.Contains("    <text>Hello</text>", File.ReadAllText(file));

            CliRun checkAfter = CliHarness.Run("format", "--check");
            Assert.Equal(0, checkAfter.ExitCode);
        }
        finally
        {
            System.Environment.CurrentDirectory = previousCwd;
        }
    }

    [Fact]
    public void Format_ignores_build_and_vcs_directories()
    {
        using var temp = new TempDirectory();
        string page = temp.WriteFile("Pages/Page.awaui", "<div>\n    <text>ok</text>\n</div>\n");
        string inBin = temp.WriteFile("bin/Debug/Generated.awaui", Unformatted);
        string inObj = temp.WriteFile("obj/Debug/Generated.awaui", Unformatted);
        string inGit = temp.WriteFile(".git/hooks/Sample.awaui", Unformatted);
        string inNodeModules = temp.WriteFile("node_modules/pkg/Sample.awaui", Unformatted);

        CliRun check = CliHarness.Run("format", "--check", temp.Path);
        Assert.Equal(0, check.ExitCode);
        Assert.Equal(string.Empty, check.Output);

        CliRun format = CliHarness.Run("format", temp.Path);
        Assert.Equal(0, format.ExitCode);
        Assert.Equal("<div>\n    <text>ok</text>\n</div>\n", File.ReadAllText(page));
        Assert.Equal(Unformatted, File.ReadAllText(inBin));
        Assert.Equal(Unformatted, File.ReadAllText(inObj));
        Assert.Equal(Unformatted, File.ReadAllText(inGit));
        Assert.Equal(Unformatted, File.ReadAllText(inNodeModules));
    }

    [Fact]
    public void Format_supports_indent_size_and_use_tabs_options()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("Page.awaui", Unformatted);

        CliRun twoSpaces = CliHarness.Run("format", "--indent-size", "2", file);
        Assert.Equal(0, twoSpaces.ExitCode);
        Assert.Equal("<div>\n  <text>Hello</text>\n</div>\n", File.ReadAllText(file));
        Assert.Equal(0, CliHarness.Run("format", "--check", "--indent-size", "2", file).ExitCode);

        CliRun tabs = CliHarness.Run("format", "--use-tabs", file);
        Assert.Equal(0, tabs.ExitCode);
        Assert.Equal("<div>\n\t<text>Hello</text>\n</div>\n", File.ReadAllText(file));
        Assert.Equal(0, CliHarness.Run("format", "--check", "--use-tabs", file).ExitCode);

        CliRun badIndent = CliHarness.Run("format", "--indent-size", "0", file);
        Assert.Equal(CliApplication.ExitFailure, badIndent.ExitCode);
        Assert.Contains("正整数", badIndent.Error);
    }
}
