using System.IO;
using System.Text.Json;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class InitCommandTests
{
    [Fact]
    public void Init_help_succeeds()
    {
        CliRun run = CliHarness.Run("init", "--help");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("awaui init", run.Output);
        Assert.Contains("--force", run.Output);
        Assert.Contains("--yes", run.Output);
    }

    [Fact]
    public void Init_creates_awaui_json_and_scaffolding()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run("init", "--dir", temp.Path, "--yes");

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(string.Empty, run.Error);

        string configPath = Path.Combine(temp.Path, "awaui.json");
        Assert.True(File.Exists(configPath), "missing awaui.json");
        Assert.True(Directory.Exists(Path.Combine(temp.Path, "Components", "Ui")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "Styles", "app.css")));

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(configPath));
        JsonElement root = doc.RootElement;
        Assert.Equal("new-york", root.GetProperty("style").GetString());
        Assert.Equal("Styles/app.css", root.GetProperty("tailwind").GetProperty("css").GetString());
        Assert.Equal("Components/Ui", root.GetProperty("aliases").GetProperty("ui").GetString());
        Assert.Equal("builtin", root.GetProperty("registry").GetString());
    }

    [Fact]
    public void Init_refuses_existing_config_without_force_and_overwrites_with_force()
    {
        using var temp = new TempDirectory();
        CliRun first = CliHarness.Run("init", "--dir", temp.Path, "--style", "default");
        Assert.Equal(0, first.ExitCode);

        CliRun second = CliHarness.Run("init", "--dir", temp.Path, "--style", "new-york");
        Assert.Equal(CliApplication.ExitFailure, second.ExitCode);
        Assert.Contains("已存在", second.Error);

        AwAuiConfig? loaded = AwAuiConfig.TryLoadFromDirectory(temp.Path);
        Assert.NotNull(loaded);
        Assert.Equal("default", loaded!.Style);

        CliRun forced = CliHarness.Run("init", "--dir", temp.Path, "--style", "new-york", "--force");
        Assert.Equal(0, forced.ExitCode);

        AwAuiConfig? reloaded = AwAuiConfig.TryLoadFromDirectory(temp.Path);
        Assert.NotNull(reloaded);
        Assert.Equal("new-york", reloaded!.Style);
    }

    [Fact]
    public void Init_fails_when_target_is_an_existing_file()
    {
        using var temp = new TempDirectory();
        string file = temp.WriteFile("not-a-dir.txt", "hello");

        CliRun run = CliHarness.Run("init", "--dir", file);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("文件", run.Error);
    }
}
