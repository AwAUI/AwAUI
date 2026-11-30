using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class BuildCommandTests
{
    [Fact]
    public void Build_help_succeeds()
    {
        CliRun run = CliHarness.Run("build", "--help");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("awaui build", run.Output);
        Assert.Contains("--configuration", run.Output);
        Assert.Contains("--no-restore", run.Output);
        Assert.Contains("--check-only", run.Output);
    }

    [Fact]
    public void Build_check_only_validates_awaui_and_css()
    {
        using var temp = new TempDirectory();
        Assert.Equal(0, CliHarness.Run("init", "--dir", temp.Path, "--yes").ExitCode);
        temp.WriteFile("MainPage.awaui", "<div class=\"page\"><text>Hello</text></div>\n");

        CliRun run = CliHarness.Run("build", "--check-only", temp.Path);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(string.Empty, run.Error);
        Assert.Contains("检查通过", run.Output);
    }

    [Fact]
    public void Build_check_only_fails_on_invalid_awaui()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("Bad.awaui", "<foo>Hello</foo>\n");

        CliRun run = CliHarness.Run("build", "--check-only", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("AW4002", run.Error);
    }

    [Fact]
    public void Build_check_only_fails_on_invalid_css()
    {
        using var temp = new TempDirectory();
        Assert.Equal(0, CliHarness.Run("init", "--dir", temp.Path, "--yes").ExitCode);
        temp.WriteFile("Styles/app.css", ".broken { color: red;\n");

        CliRun run = CliHarness.Run("build", "--check-only", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("CSS001", run.Error);
    }

    [Fact]
    public void Build_check_only_fails_when_configured_css_is_missing()
    {
        using var temp = new TempDirectory();
        Assert.Equal(0, CliHarness.Run("init", "--dir", temp.Path, "--yes").ExitCode);
        File.Delete(Path.Combine(temp.Path, "Styles", "app.css"));

        CliRun run = CliHarness.Run("build", "--check-only", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("样式入口文件", run.Error);
    }

    [Fact]
    public void Build_invokes_dotnet_build_on_valid_csproj()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +
            "  <PropertyGroup>\n" +
            "    <OutputType>Library</OutputType>\n" +
            "    <TargetFramework>net10.0</TargetFramework>\n" +
            "  </PropertyGroup>\n" +
            "</Project>\n");
        temp.WriteFile("Class1.cs", "namespace App; public class Class1 {}\n");

        CliRun run = CliHarness.Run("build", "-c", "Debug", temp.Path);
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public void Build_fails_for_missing_target_path()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("build", Path.Combine(temp.Path, "Missing.csproj"));
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("找不到", run.Error);
    }
}
