using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class AddCommandTests
{
    [Fact]
    public void Add_help_succeeds()
    {
        CliRun run = CliHarness.Run("add", "--help");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("awaui add", run.Output);
        Assert.Contains("--list", run.Output);
        Assert.Contains("--all", run.Output);
        Assert.Contains("--overwrite", run.Output);
    }

    [Fact]
    public void Add_list_prints_available_components()
    {
        CliRun run = CliHarness.Run("add", "--list");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("button", run.Output);
        Assert.Contains("badge", run.Output);
        Assert.Contains("card", run.Output);
    }

    [Fact]
    public void Add_installs_component_into_configured_directory_and_respects_overwrite()
    {
        using var temp = new TempDirectory();
        Assert.Equal(0, CliHarness.Run("init", "--dir", temp.Path, "--yes").ExitCode);

        CliRun addRun = CliHarness.Run("add", "button", "--dir", temp.Path);
        Assert.Equal(0, addRun.ExitCode);
        string buttonPath = Path.Combine(temp.Path, "Components", "Ui", "Button.awaui");
        Assert.True(File.Exists(buttonPath), "missing Button.awaui");

        File.WriteAllText(buttonPath, "/* modified */\n");

        CliRun conflictRun = CliHarness.Run("add", "button", "--dir", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, conflictRun.ExitCode);
        Assert.Contains("--overwrite", conflictRun.Error);
        Assert.Equal("/* modified */\n", File.ReadAllText(buttonPath));

        CliRun overwriteRun = CliHarness.Run("add", "button", "--dir", temp.Path, "--overwrite");
        Assert.Equal(0, overwriteRun.ExitCode);
        Assert.NotEqual("/* modified */\n", File.ReadAllText(buttonPath));
    }

    [Fact]
    public void Add_all_with_out_installs_multiple_components()
    {
        using var temp = new TempDirectory();
        string outDir = Path.Combine(temp.Path, "CustomUi");

        CliRun run = CliHarness.Run("add", "--all", "--out", outDir);
        Assert.Equal(0, run.ExitCode);
        Assert.True(File.Exists(Path.Combine(outDir, "Button.awaui")));
        Assert.True(File.Exists(Path.Combine(outDir, "Badge.awaui")));
        Assert.True(File.Exists(Path.Combine(outDir, "Card.awaui")));
    }

    [Fact]
    public void Add_supports_local_json_registry()
    {
        using var temp = new TempDirectory();
        string registryPath = temp.WriteFile("registry.json",
            "{\n" +
            "  \"components\": [\n" +
            "    {\n" +
            "      \"name\": \"pill\",\n" +
            "      \"description\": \"Custom pill\",\n" +
            "      \"files\": [\n" +
            "        { \"path\": \"Pill.awaui\", \"content\": \"<div><text>Pill</text></div>\\n\" }\n" +
            "      ]\n" +
            "    }\n" +
            "  ]\n" +
            "}\n");

        CliRun listRun = CliHarness.Run("add", "--list", "--registry", registryPath);
        Assert.Equal(0, listRun.ExitCode);
        Assert.Contains("pill", listRun.Output);

        string outDir = Path.Combine(temp.Path, "Ui");
        CliRun addRun = CliHarness.Run("add", "pill", "--registry", registryPath, "--out", outDir);
        Assert.Equal(0, addRun.ExitCode);
        Assert.Equal("<div><text>Pill</text></div>\n", File.ReadAllText(Path.Combine(outDir, "Pill.awaui")));
    }

    [Fact]
    public void Add_reports_unknown_component_and_missing_args()
    {
        CliRun missingArgs = CliHarness.Run("add");
        Assert.Equal(CliApplication.ExitFailure, missingArgs.ExitCode);
        Assert.Contains("需要至少一个组件名", missingArgs.Error);

        using var temp = new TempDirectory();
        CliRun unknown = CliHarness.Run("add", "non-existent-widget", "--dir", temp.Path);
        Assert.Equal(CliApplication.ExitFailure, unknown.ExitCode);
        Assert.Contains("未知组件", unknown.Error);
    }
}
