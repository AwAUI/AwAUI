using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class CliBasicsTests
{
    [Fact]
    public void No_arguments_shows_help_and_succeeds()
    {
        CliRun run = CliHarness.Run();
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("init", run.Output);
        Assert.Contains("add", run.Output);
        Assert.Contains("diff", run.Output);
        Assert.Contains("build", run.Output);
        Assert.Contains("dev", run.Output);
        Assert.Contains("update", run.Output);
        Assert.Contains("watch", run.Output);
        Assert.Contains("compile", run.Output);
        Assert.Contains("format", run.Output);
        Assert.Contains("check", run.Output);
        Assert.Contains("new", run.Output);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Help_options_succeed(string option)
    {
        CliRun run = CliHarness.Run(option);
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("用法", run.Output);
    }

    [Theory]
    [InlineData("--version")]
    [InlineData("-v")]
    [InlineData("version")]
    public void Version_options_print_the_version(string option)
    {
        CliRun run = CliHarness.Run(option);
        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("awaui ", run.Output);
        Assert.Matches(new System.Text.RegularExpressions.Regex(@"^awaui \d+\.\d+\.\d+\s*$"), run.Output);
    }

    [Fact]
    public void Unknown_command_fails_with_usage()
    {
        CliRun run = CliHarness.Run("frobnicate");
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("未知命令", run.Error);
        Assert.Contains("用法", run.Error);
    }
}
