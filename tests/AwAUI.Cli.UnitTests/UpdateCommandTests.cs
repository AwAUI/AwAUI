using System.Collections.Generic;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class UpdateCommandTests
{
    [Fact]
    public void Update_help_succeeds()
    {
        CliRun run = CliHarness.Run("update", "--help");
        Assert.Equal(0, run.ExitCode);
        Assert.Contains("awaui update", run.Output);
        Assert.Contains("--global", run.Output);
        Assert.Contains("--local", run.Output);
        Assert.Contains("--tool-path", run.Output);
        Assert.Contains("--version", run.Output);
        Assert.Contains("--prerelease", run.Output);
    }

    [Fact]
    public void Update_rejects_positional_arguments_before_starting_dotnet()
    {
        CliRun run = CliHarness.Run("update", "Some.Other.Tool");
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("固定更新 AwAUI.Cli", run.Error);
    }

    [Fact]
    public void Update_rejects_conflicting_scopes_before_starting_dotnet()
    {
        CliRun run = CliHarness.Run("update", "--global", "--local");
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("只能选择其一", run.Error);
    }

    [Fact]
    public void Update_rejects_missing_option_values_before_starting_dotnet()
    {
        CliRun run = CliHarness.Run("update", "--version");
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("缺少版本", run.Error);
    }

    [Fact]
    public void Update_rejects_prerelease_with_an_explicit_version()
    {
        CliRun run = CliHarness.Run("update", "--version", "0.2.19", "--prerelease");
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("不能", run.Error);
    }

    [Fact]
    public void Default_update_arguments_target_the_global_awaui_tool()
    {
        IReadOnlyList<string> arguments = UpdateCommand.CreateDotnetArguments(CreateOptions());
        Assert.Equal(new[] { "tool", "update", "AwAUI.Cli", "--global" }, arguments);
    }

    [Fact]
    public void Update_arguments_forward_versions_sources_and_nuget_options()
    {
        UpdateOptions options = new(
            ToolUpdateScope.Local,
            toolPath: null,
            toolManifest: "dotnet-tools.json",
            version: "0.2.19",
            configFile: "nuget.config",
            framework: "net11.0",
            verbosity: "minimal",
            prerelease: false,
            disableParallel: true,
            ignoreFailedSources: true,
            noHttpCache: true,
            interactive: true,
            allowDowngrade: true,
            sources: new[] { "https://feed.example.invalid/v3/index.json" },
            additionalSources: new[] { "https://extra.example.invalid/v3/index.json" });
        IReadOnlyList<string> arguments = UpdateCommand.CreateDotnetArguments(options);

        Assert.Equal(
            new[]
            {
                "tool", "update", "AwAUI.Cli", "--local",
                "--tool-manifest", "dotnet-tools.json",
                "--version", "0.2.19",
                "--configfile", "nuget.config",
                "--framework", "net11.0",
                "--verbosity", "minimal",
                "--source", "https://feed.example.invalid/v3/index.json",
                "--add-source", "https://extra.example.invalid/v3/index.json",
                "--disable-parallel",
                "--ignore-failed-sources",
                "--no-http-cache",
                "--interactive",
                "--allow-downgrade",
            },
            arguments);
    }

    [Fact]
    public void Prerelease_update_arguments_are_forwarded_when_no_explicit_version_is_set()
    {
        UpdateOptions options = new(
            ToolUpdateScope.Global,
            toolPath: null,
            toolManifest: null,
            version: null,
            configFile: null,
            framework: null,
            verbosity: null,
            prerelease: true,
            disableParallel: false,
            ignoreFailedSources: false,
            noHttpCache: false,
            interactive: false,
            allowDowngrade: false,
            sources: null,
            additionalSources: null);

        Assert.Contains("--prerelease", UpdateCommand.CreateDotnetArguments(options));
    }

    [Fact]
    public void Windows_update_script_waits_for_the_current_process_and_quotes_arguments()
    {
        string script = UpdateCommand.CreatePowerShellUpdateScript(
            1234,
            new[] { "tool", "update", "AwAUI.Cli", "--global", "--source", "https://feed.example.invalid/'quote'" });
        Assert.Contains("Wait-Process -Id 1234", script);
        Assert.Contains("dotnet 'tool' 'update' 'AwAUI.Cli' '--global'", script);
        Assert.Contains("'https://feed.example.invalid/''quote'''", script);
    }

    static UpdateOptions CreateOptions() => new(
        ToolUpdateScope.Global,
        toolPath: null,
        toolManifest: null,
        version: null,
        configFile: null,
        framework: null,
        verbosity: null,
        prerelease: false,
        disableParallel: false,
        ignoreFailedSources: false,
        noHttpCache: false,
        interactive: false,
        allowDowngrade: false,
        sources: null,
        additionalSources: null);
}
