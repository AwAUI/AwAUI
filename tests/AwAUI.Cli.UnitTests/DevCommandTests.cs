using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class DevCommandTests
{
    [Fact]
    public void Dev_help_succeeds_for_dev_and_watch_alias()
    {
        foreach (string command in new[] { "dev", "watch" })
        {
            CliRun run = CliHarness.Run(command, "--help");
            Assert.Equal(0, run.ExitCode);
            Assert.Contains("awaui dev", run.Output);
            Assert.Contains("awaui watch", run.Output);
            Assert.Contains("--no-hot-reload", run.Output);
            Assert.Contains("--no-check", run.Output);
            Assert.Contains("--headless", run.Output);
            Assert.Contains("-- 应用参数", run.Output);
        }
    }

    [Fact]
    public void Dev_rejects_unknown_option_and_extra_target()
    {
        CliRun unknown = CliHarness.Run("dev", "--wat");
        Assert.Equal(CliApplication.ExitFailure, unknown.ExitCode);
        Assert.Contains("未知选项", unknown.Error);

        CliRun extra = CliHarness.Run("dev", "one.csproj", "two.csproj");
        Assert.Equal(CliApplication.ExitFailure, extra.ExitCode);
        Assert.Contains("只接受一个项目", extra.Error);
    }

    [Fact]
    public void Dev_fails_for_missing_project_before_starting_watch()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("dev", "--no-check", Path.Combine(temp.Path, "Missing"));
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("找不到项目文件或目录", run.Error);
    }

    [Theory]
    [InlineData("App.awaui", DevSourceChangeKind.Markup)]
    [InlineData("Styles/app.css", DevSourceChangeKind.Style)]
    [InlineData("App.awaui.css", DevSourceChangeKind.Style)]
    [InlineData("Program.cs", DevSourceChangeKind.CSharp)]
    [InlineData("App.csproj", DevSourceChangeKind.Project)]
    [InlineData("Directory.Build.props", DevSourceChangeKind.Project)]
    [InlineData("AwAUI.Markup.targets", DevSourceChangeKind.Project)]
    public void Change_classifier_recognizes_awaui_source_types(string path, DevSourceChangeKind expected)
    {
        Assert.Equal(expected, DevChangeWatcher.Classify(path));
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("image.png")]
    [InlineData("awaui.json")]
    public void Change_classifier_ignores_unrelated_files(string path)
    {
        Assert.Null(DevChangeWatcher.Classify(path));
    }

    [Fact]
    public void Resolve_project_accepts_directory_with_exactly_one_project()
    {
        using var temp = new TempDirectory();
        string project = temp.WriteFile("App.csproj", "<Project />");

        Assert.True(DevCommand.TryResolveProject(temp.Path, out string projectPath, out string projectDirectory, out string? error));
        Assert.Null(error);
        Assert.Equal(project, projectPath);
        Assert.Equal(temp.Path, projectDirectory);
    }

    [Fact]
    public void Resolve_project_rejects_empty_and_ambiguous_directories()
    {
        using var temp = new TempDirectory();
        Assert.False(DevCommand.TryResolveProject(temp.Path, out _, out _, out string? emptyError));
        Assert.Contains("没有 .csproj", emptyError);

        temp.WriteFile("One.csproj", "<Project />");
        temp.WriteFile("Two.csproj", "<Project />");
        Assert.False(DevCommand.TryResolveProject(temp.Path, out _, out _, out string? ambiguousError));
        Assert.Contains("多个 .csproj", ambiguousError);
    }

    [Fact]
    public void Dotnet_watch_launch_contains_watch_options_and_application_arguments()
    {
        var options = new DevOptions(
            "App.csproj",
            configuration: "Release",
            framework: "net10.0",
            noRestore: true,
            noHotReload: true,
            noCheck: true,
            nonInteractive: true,
            verbose: true,
            applicationArguments: new[] { "--software", "value with space" });

        DevProcessLaunch launch = DevCommand.CreateDotnetWatchLaunch(
            Path.Combine("root", "App.csproj"), "root", options);

        Assert.Equal("dotnet", launch.FileName);
        Assert.Equal("root", launch.WorkingDirectory);
        Assert.Equal(new[]
        {
            "watch", "--project", Path.Combine("root", "App.csproj"),
            "--configuration", "Release",
            "--framework", "net10.0",
            "--no-restore", "--no-hot-reload", "--non-interactive", "--verbose",
            "--", "--software", "value with space",
        }, launch.Arguments);
        Assert.False(launch.Environment.ContainsKey("AWAUI_DEV"));
        Assert.False(launch.Environment.ContainsKey("AwAUIDiagnostics"));
        Assert.Null(launch.Environment["MSBUILDENSURESTDOUTFORTASKPROCESSES"]);
    }

    [Fact]
    public void Headless_option_configures_headless_platform_and_software_renderer()
    {
        var options = new DevOptions(
            "App.csproj",
            configuration: null,
            framework: null,
            noRestore: false,
            noHotReload: false,
            noCheck: true,
            nonInteractive: true,
            verbose: false,
            applicationArguments: Array.Empty<string>()) { Headless = true };

        DevProcessLaunch launch = DevCommand.CreateDotnetWatchLaunch(
            Path.Combine("root", "App.csproj"), "root", options);

        Assert.Equal("headless", launch.Environment["AWAUI_PLATFORM"]);
        Assert.Equal("software", launch.Environment["AWAUI_RENDERER"]);
    }

    [Fact]
    public void Change_messages_describe_type_specific_hot_reload_handling()
    {
        string message = DevCommand.FormatChange("root", new DevSourceChange(Path.Combine("root", "Styles/app.css"), DevSourceChangeKind.Style, deleted: false));
        Assert.Contains("检测到变更", message);
        Assert.Contains("样式表", message);
        Assert.Contains("热替换", message);

        string markup = DevCommand.FormatChange("root", new DevSourceChange(Path.Combine("root", "App.awaui"), DevSourceChangeKind.Markup, deleted: false));
        Assert.Contains("markup", markup);
        Assert.Contains("热重建 UI", markup);

        string csharp = DevCommand.FormatChange("root", new DevSourceChange(Path.Combine("root", "Program.cs"), DevSourceChangeKind.CSharp, deleted: true));
        Assert.Contains("删除", csharp);
        Assert.Contains("否则由 dotnet watch 重启", csharp);
    }

    [Fact]
    public void Execute_launches_dotnet_watch_and_summarizes_diagnostics_and_hot_reload()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("App.csproj",
            "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        var factory = new FakeDevProcessFactory(
            "C:\\App\\Program.cs(10,5): error CS1002: ; expected",
            "Build FAILED",
            "dotnet watch Hot reload C# and Razor changes applied in 42ms.");

        var command = new DevCommand(factory);
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = command.Execute(new DevOptions(temp.Path, null, null, false, false, false, true, false, Array.Empty<string>()), output, error);

        Assert.Equal(0, exit);
        Assert.Equal(string.Empty, error.ToString());
        Assert.NotNull(factory.Launch);
        Assert.Equal("watch", factory.Launch!.Arguments[0]);
        Assert.Contains("--non-interactive", factory.Launch.Arguments);
        string text = output.ToString();
        Assert.Contains("预检查", text);
        Assert.Contains("启动开发循环", text);
        Assert.Contains("错误诊断", text);
        Assert.Contains("构建失败：检测到 1 个错误", text);
        Assert.Contains("热更新已应用", text);
    }

    [Fact]
    public void Execute_returns_failure_when_watch_process_fails()
    {
        using var temp = new TempDirectory();
        temp.WriteFile("App.csproj", "<Project />");
        var factory = new FakeDevProcessFactory(exitCode: 3);
        var command = new DevCommand(factory);

        using var output = new StringWriter();
        using var error = new StringWriter();
        int exit = command.Execute(new DevOptions(temp.Path, null, null, false, false, true, true, false, Array.Empty<string>()), output, error);

        Assert.Equal(CliApplication.ExitFailure, exit);
    }

    [Fact]
    public void Source_watcher_debounces_and_classifies_real_file_changes()
    {
        using var temp = new TempDirectory();
        string css = temp.WriteFile("Styles/app.css", ".a { color: red; }");
        using var detected = new ManualResetEventSlim(false);
        DevSourceChange? change = null;
        using var watcher = new DevChangeWatcher(temp.Path, debounceMs: 20);
        watcher.ChangeDetected += c =>
        {
            if (c.Path == css)
            {
                change = c;
                detected.Set();
            }
        };
        watcher.Start();

        File.AppendAllText(css, "\n.b { color: blue; }");
        File.AppendAllText(css, "\n.c { color: green; }");

        Assert.True(detected.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotNull(change);
        Assert.Equal(DevSourceChangeKind.Style, change!.Kind);
        Assert.False(change.Deleted);
    }

    [Fact]
    public void Dev_remote_validates_url_and_incompatible_flags()
    {
        using var temp = new TempDirectory();
        string proj = temp.WriteFile("App.csproj", "<Project />");

        CliRun badUrl = CliHarness.Run("dev", "--no-check", "--remote", "http://127.0.0.1:9230/devtools", proj);
        Assert.Equal(CliApplication.ExitFailure, badUrl.ExitCode);
        Assert.Contains("ws:// or wss://", badUrl.Error);

        CliRun conflictHeadless = CliHarness.Run("dev", "--no-check", "--remote", "ws://127.0.0.1:9230/devtools", "--headless", proj);
        Assert.Equal(CliApplication.ExitFailure, conflictHeadless.ExitCode);
        Assert.Contains("--headless", conflictHeadless.Error);

        CliRun conflictNoHr = CliHarness.Run("dev", "--no-check", "--remote", "ws://127.0.0.1:9230/devtools", "--no-hot-reload", proj);
        Assert.Equal(CliApplication.ExitFailure, conflictNoHr.ExitCode);
        Assert.Contains("--no-hot-reload", conflictNoHr.Error);
    }

    [Fact]
    public void Dev_remote_launches_lsp_hot_reload_watcher_when_lsp_path_is_set()
    {
        using var temp = new TempDirectory();
        string proj = temp.WriteFile("AndroidApp.csproj", "<Project><PropertyGroup><TargetFramework>net11.0-android</TargetFramework></PropertyGroup></Project>");
        string fakeLsp = temp.WriteFile("awaui-lsp.dll", "");
        string? prev = Environment.GetEnvironmentVariable("AWAUI_LSP_PATH");
        Environment.SetEnvironmentVariable("AWAUI_LSP_PATH", fakeLsp);
        try
        {
            var factory = new FakeDevProcessFactory("[awaui-hotreload] Connected");
            var output = new StringWriter();
            var error = new StringWriter();
            var options = new DevOptions(proj, null, null, false, false, true, false, false, Array.Empty<string>())
            {
                RemoteEndpoint = "ws://127.0.0.1:9230/devtools",
                PairingToken = "tok123",
            };

            int exit = new DevCommand(factory).Execute(options, output, error);
            Assert.Equal(CliApplication.ExitSuccess, exit);
            Assert.NotNull(factory.Launch);
            Assert.Equal("dotnet", factory.Launch!.FileName);
            Assert.Equal(new[]
            {
                fakeLsp,
                "--hot-reload",
                "--project", proj,
                "--remote", "ws://127.0.0.1:9230/devtools",
                "--pairing-token", "tok123",
            }, factory.Launch.Arguments);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AWAUI_LSP_PATH", prev);
        }
    }

    [Fact]
    public void Dev_prints_android_remote_hot_reload_hint_for_android_csproj()
    {
        using var temp = new TempDirectory();
        string proj = temp.WriteFile("AndroidApp.csproj", "<Project><PropertyGroup><TargetFramework>net11.0-android</TargetFramework></PropertyGroup></Project>");
        Assert.True(DevCommand.IsAndroidTarget(proj, null));

        var factory = new FakeDevProcessFactory();
        var output = new StringWriter();
        var error = new StringWriter();
        var options = new DevOptions(proj, null, null, false, false, true, false, false, Array.Empty<string>());

        int exit = new DevCommand(factory).Execute(options, output, error);
        Assert.Equal(CliApplication.ExitSuccess, exit);
        Assert.Contains("adb forward tcp:9230 tcp:9230", output.ToString());
        Assert.Contains("awaui dev --remote", output.ToString());
    }

    sealed class FakeDevProcessFactory : IDevProcessFactory
    {
        readonly string[] _lines;
        readonly int _exitCode;

        public FakeDevProcessFactory(params string[] lines) : this(0, lines)
        {
        }

        public FakeDevProcessFactory(int exitCode, params string[] lines)
        {
            _exitCode = exitCode;
            _lines = lines;
        }

        public DevProcessLaunch? Launch { get; private set; }

        public IDevProcess Create(DevProcessLaunch launch)
        {
            Launch = launch;
            return new FakeDevProcess(_exitCode, _lines);
        }
    }

    sealed class FakeDevProcess : IDevProcess
    {
        readonly string[] _lines;
        readonly int _exitCode;

        public FakeDevProcess(int exitCode, string[] lines)
        {
            _exitCode = exitCode;
            _lines = lines;
        }

        public event Action<string>? OutputDataReceived;
#pragma warning disable CS0067 // fake 目前只产生 stdout；接口要求保留 stderr 事件
        public event Action<string>? ErrorDataReceived;
#pragma warning restore CS0067

        public bool Start()
        {
            foreach (string line in _lines) OutputDataReceived?.Invoke(line);
            return true;
        }

        public void WaitForExit()
        {
        }

        public int ExitCode => _exitCode;

        public void Dispose()
        {
        }
    }
}
