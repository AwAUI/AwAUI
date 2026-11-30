using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class DiffCommandTests
{
    [Fact]
    public void Diff_help_succeeds()
    {
        CliRun run = CliHarness.Run("diff", "--help");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("awaui diff", run.Output);
    }

    [Fact]
    public void Diff_returns_zero_when_installed_component_matches_catalog()
    {
        using var temp = new TempDirectory();
        Assert.Equal(0, CliHarness.Run("init", "--dir", temp.Path, "--yes").ExitCode);
        Assert.Equal(0, CliHarness.Run("add", "badge", "--dir", temp.Path).ExitCode);

        CliRun run = CliHarness.Run("diff", "badge", "--dir", temp.Path);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(string.Empty, run.Error);
    }

    [Fact]
    public void Diff_reports_unified_diff_and_returns_nonzero_when_modified()
    {
        using var temp = new TempDirectory();
        Assert.Equal(0, CliHarness.Run("init", "--dir", temp.Path, "--yes").ExitCode);
        Assert.Equal(0, CliHarness.Run("add", "badge", "--dir", temp.Path).ExitCode);

        string badgePath = Path.Combine(temp.Path, "Components", "Ui", "Badge.awaui");
        File.AppendAllText(badgePath, "// local custom edit\n");

        CliRun run = CliHarness.Run("diff", "badge", "--dir", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("--- a/Badge.awaui", run.Output);
        Assert.Contains("+++ b/Badge.awaui", run.Output);
        Assert.Contains("-// local custom edit", run.Output);
    }

    [Fact]
    public void Diff_without_arguments_checks_installed_components()
    {
        using var temp = new TempDirectory();
        Assert.Equal(0, CliHarness.Run("init", "--dir", temp.Path, "--yes").ExitCode);

        CliRun emptyRun = CliHarness.Run("diff", "--dir", temp.Path);
        Assert.Equal(0, emptyRun.ExitCode);

        Assert.Equal(0, CliHarness.Run("add", "separator", "--dir", temp.Path).ExitCode);
        string sepPath = Path.Combine(temp.Path, "Components", "Ui", "Separator.awaui");
        File.WriteAllText(sepPath, "<div>changed</div>\n");

        CliRun diffRun = CliHarness.Run("diff", "--dir", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, diffRun.ExitCode);
        Assert.Contains("Separator.awaui", diffRun.Output);
    }

    [Fact]
    public void Diff_fails_for_unknown_component()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("diff", "does-not-exist", "--dir", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("未知组件", run.Error);
    }
}
