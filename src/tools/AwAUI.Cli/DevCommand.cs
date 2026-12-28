using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace AwAUI.Cli;

/// <summary><c>dev</c>/<c>watch</c> 的选项。</summary>
public sealed class DevOptions
{
    public DevOptions(
        string targetPath,
        string? configuration,
        string? framework,
        bool noRestore,
        bool noHotReload,
        bool noCheck,
        bool nonInteractive,
        bool verbose,
        IReadOnlyList<string> applicationArguments)
    {
        TargetPath = targetPath ?? throw new ArgumentNullException(nameof(targetPath));
        Configuration = configuration;
        Framework = framework;
        NoRestore = noRestore;
        NoHotReload = noHotReload;
        NoCheck = noCheck;
        NonInteractive = nonInteractive;
        Verbose = verbose;
        ApplicationArguments = applicationArguments ?? throw new ArgumentNullException(nameof(applicationArguments));
    }

    public string TargetPath { get; }
    public string? Configuration { get; }
    public string? Framework { get; }
    public bool NoRestore { get; }
    public bool NoHotReload { get; }
    public bool NoCheck { get; }
    public bool NonInteractive { get; }
    public bool Verbose { get; }
    public bool Agent { get; init; }
    public bool AllowInput { get; init; }
    public bool Headless { get; init; }
    public string? RemoteEndpoint { get; init; }
    public string? PairingToken { get; init; }
    public IReadOnlyList<string> ApplicationArguments { get; }
}

/// <summary>
/// <c>awaui dev</c>（别名 <c>awaui watch</c>）：先做 AwAUI 预检查，再启动 dotnet watch。
/// 自己的文件监视器把变化按样式 / markup / C# / 项目文件分类输出；dotnet watch 负责增量编译、
/// .NET Hot Reload 元数据通知以及不支持热更新时的重启。
/// </summary>
public sealed class DevCommand
{
    readonly IDevProcessFactory? _processFactory;

    public DevCommand()
    {
    }

    internal DevCommand(IDevProcessFactory processFactory) => _processFactory = processFactory;

    public int Execute(DevOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        if (!TryResolveProject(options.TargetPath, out string? projectPath, out string? projectDirectory, out string? resolveError))
        {
            error.WriteLine("awaui: " + resolveError);
            return CliApplication.ExitFailure;
        }

        if (!options.NoCheck)
        {
            output.WriteLine("[awaui] 预检查 .awaui 与 CSS…");
            int checkExit = new BuildCommand().Execute(
                new BuildOptions(projectPath, options.Configuration, options.NoRestore, checkOnly: true),
                output, error);
            if (checkExit != CliApplication.ExitSuccess)
            {
                error.WriteLine("awaui: 预检查失败，开发服务器未启动。修复以上诊断后重试，或用 --no-check 跳过。");
                return CliApplication.ExitFailure;
            }
        }

        if (options.AllowInput && !options.Agent)
        {
            error.WriteLine("awaui: --allow-input requires --agent.");
            return CliApplication.ExitFailure;
        }
        if (options.Agent && options.NoHotReload)
        {
            error.WriteLine("awaui: --agent requires hot reload; remove --no-hot-reload.");
            return CliApplication.ExitFailure;
        }
        if (!string.IsNullOrWhiteSpace(options.RemoteEndpoint))
        {
            return ExecuteRemoteHotReload(projectPath, projectDirectory, options, output, error);
        }

        if (IsAndroidTarget(projectPath, options.Framework))
        {
            output.WriteLine("[awaui] 提示：检测到 Android 目标框架。dotnet watch 会走重建与 adb 安装重启；如需热重载，请在 Debug 启用 UseRemoteDevTools()，运行 adb forward tcp:9230 tcp:9230，再使用 awaui dev --remote ws://127.0.0.1:9230/devtools（或 VS Code「AwAUI: Connect Remote Hot Reload」）。");
        }
        using var session = options.Agent ? new AgentLog() : null;
        var writeGate = new object();
        var transformer = new DevOutputTransformer();
        using var watcher = new DevChangeWatcher(projectDirectory);
        watcher.ChangeDetected += change =>
        {
            lock (writeGate) output.WriteLine(FormatChange(projectDirectory, change));
        };

        DevProcessLaunch launch = CreateDotnetWatchLaunch(projectPath, projectDirectory, options);
        if (options.Headless)
        {
            launch.Environment["AWAUI_PLATFORM"] = "headless";
            launch.Environment["AWAUI_RENDERER"] = "software";
            output.WriteLine("[awaui] Headless software rendering enabled (no display server required).");
        }
        if (session != null)
        {
            launch.Environment["AWAUI_AGENT_RUN"] = session.Id;
            launch.Environment["AWAUI_AGENT_PROJECT"] = projectPath;
            // 诊断默认只在 Debug 构建开启；MSBuild 把环境变量当作属性读取，--agent 在任何配置下都保留诊断
            launch.Environment["AwAUIDiagnostics"] = "true";
            if (options.AllowInput)
            {
                launch.Environment["AWAUI_AGENT_INPUT"] = session.Id;
                output.WriteLine("[awaui] Input replay enabled for this test run.");
            }
            output.WriteLine("[awaui] Agent diagnostics enabled. In another terminal: awaui debug snapshot");
        }
        IDevProcessFactory factory = _processFactory ?? DotnetProcessFactory.Instance;
        IDevProcess process;
        try
        {
            process = factory.Create(launch);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui: 无法启动 dotnet watch: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        using (process)
        {
            void Forward(string line)
            {
                lock (writeGate)
                {
                    session?.Append(line);
                    WriteTransformed(output, transformer, line);
                }
            }
            process.OutputDataReceived += Forward;
            process.ErrorDataReceived += Forward;

            output.WriteLine("[awaui] 启动开发循环: " + projectPath);
            output.WriteLine(options.NoHotReload
                ? "[awaui] 已禁用热重载；源文件变化将触发重建与重启。"
                : "[awaui] 样式与 markup 将尽量热替换；C# 变更由 .NET Hot Reload 热更新，不支持时自动重启。按 Ctrl+C 停止。");
            watcher.Start();

            bool started;
            try
            {
                started = process.Start();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                error.WriteLine("awaui: 无法启动 dotnet watch: " + ex.Message);
                return CliApplication.ExitFailure;
            }

            if (!started)
            {
                error.WriteLine("awaui: 无法启动 dotnet watch。");
                return CliApplication.ExitFailure;
            }

            process.WaitForExit();
            return process.ExitCode == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
        }
    }

    static void WriteTransformed(TextWriter output, DevOutputTransformer transformer, string line)
    {
        foreach (string transformed in transformer.Transform(line))
            output.WriteLine(transformed);
    }

    internal static string FormatChange(string projectDirectory, DevSourceChange change)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(projectDirectory, change.Path);
        }
        catch (ArgumentException)
        {
            relative = change.Path;
        }

        string action = change.Deleted ? "删除" : "变更";
        string plan = change.Kind switch
        {
            DevSourceChangeKind.Style => "样式表：增量编译后热替换级联样式，保留组件状态",
            DevSourceChangeKind.Markup => "markup：增量编译生成组件并热重建 UI，保留可保留的组件状态",
            DevSourceChangeKind.CSharp => "C#：增量编译；支持时热更新，否则由 dotnet watch 重启",
            DevSourceChangeKind.Project => "项目文件：重新评估项目并重启应用",
            _ => "源文件：触发增量重建",
        };
        return "[awaui] 检测到" + action + " " + relative + " → " + plan;
    }

    internal static bool TryResolveProject(string targetPath, out string projectPath, out string projectDirectory, out string? error)
    {
        projectPath = string.Empty;
        projectDirectory = string.Empty;
        error = null;

        string fullTarget;
        try
        {
            fullTarget = Path.GetFullPath(targetPath);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error = "无效的路径 '" + targetPath + "': " + ex.Message;
            return false;
        }

        if (File.Exists(fullTarget))
        {
            projectPath = fullTarget;
            projectDirectory = Path.GetDirectoryName(fullTarget) ?? Environment.CurrentDirectory;
            return true;
        }

        if (!Directory.Exists(fullTarget))
        {
            error = "找不到项目文件或目录 '" + targetPath + "'。";
            return false;
        }

        string[] projects;
        try
        {
            projects = Directory.GetFiles(fullTarget, "*.csproj", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
        {
            error = "无法读取项目目录 '" + targetPath + "': " + ex.Message;
            return false;
        }

        if (projects.Length == 0)
        {
            error = "目录 '" + targetPath + "' 中没有 .csproj；请传入项目文件路径。";
            return false;
        }
        if (projects.Length > 1)
        {
            error = "目录 '" + targetPath + "' 中有多个 .csproj；请显式传入项目文件路径。";
            return false;
        }

        projectPath = Path.GetFullPath(projects[0]);
        projectDirectory = fullTarget;
        return true;
    }

    internal static DevProcessLaunch CreateDotnetWatchLaunch(string projectPath, string projectDirectory, DevOptions options)
    {
        var launch = new DevProcessLaunch("dotnet", projectDirectory);
        launch.Arguments.Add("watch");
        launch.Arguments.Add("--project");
        launch.Arguments.Add(projectPath);
        if (!string.IsNullOrWhiteSpace(options.Configuration))
        {
            launch.Arguments.Add("--configuration");
            launch.Arguments.Add(options.Configuration);
        }
        if (!string.IsNullOrWhiteSpace(options.Framework))
        {
            launch.Arguments.Add("--framework");
            launch.Arguments.Add(options.Framework);
        }
        if (options.NoRestore) launch.Arguments.Add("--no-restore");
        if (options.NoHotReload) launch.Arguments.Add("--no-hot-reload");
        if (options.NonInteractive) launch.Arguments.Add("--non-interactive");
        if (options.Verbose) launch.Arguments.Add("--verbose");
        if (options.ApplicationArguments.Count > 0)
        {
            launch.Arguments.Add("--");
            foreach (string arg in options.ApplicationArguments) launch.Arguments.Add(arg);
        }

        launch.Environment["DOTNET_NOLOGO"] = "1";
        launch.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        launch.Environment["DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER"] = "1";
        launch.Environment["AWAUI_AGENT_RUN"] = null;
        launch.Environment["AWAUI_AGENT_INPUT"] = null;
        launch.Environment["AWAUI_AGENT_PROJECT"] = null;
        if (options.Headless)
        {
            launch.Environment["AWAUI_PLATFORM"] = "headless";
            launch.Environment["AWAUI_RENDERER"] = "software";
        }
        foreach (string name in DotnetBuildEnvironment.InheritedVariables)
            launch.Environment[name] = null;
        return launch;
    }

    int ExecuteRemoteHotReload(string projectPath, string projectDirectory, DevOptions options, TextWriter output, TextWriter error)
    {
        if (options.NoHotReload)
        {
            error.WriteLine("awaui: --remote cannot be combined with --no-hot-reload.");
            return CliApplication.ExitFailure;
        }
        if (options.Headless)
        {
            error.WriteLine("awaui: --remote cannot be combined with --headless.");
            return CliApplication.ExitFailure;
        }

        string rawEndpoint = options.RemoteEndpoint!.Trim();
        if (!Uri.TryCreate(rawEndpoint, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("ws" or "wss"))
        {
            error.WriteLine("awaui: --remote requires a valid ws:// or wss:// URL (e.g. ws://127.0.0.1:9230/devtools).");
            return CliApplication.ExitFailure;
        }

        if (!TryCreateRemoteHotReloadLaunch(projectPath, projectDirectory, uri.AbsoluteUri, options.PairingToken, out DevProcessLaunch? launch, out string? resolveError))
        {
            error.WriteLine("awaui: " + resolveError);
            return CliApplication.ExitFailure;
        }

        IDevProcessFactory factory = _processFactory ?? DotnetProcessFactory.Instance;
        IDevProcess process;
        try
        {
            process = factory.Create(launch!);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui: 无法启动远程热重载监视器: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        using (process)
        {
            var writeGate = new object();
            process.OutputDataReceived += line => { lock (writeGate) output.WriteLine(line); };
            process.ErrorDataReceived += line => { lock (writeGate) error.WriteLine(line); };

            output.WriteLine("[awaui] 启动远程热重载监视: " + projectPath + " -> " + uri.AbsoluteUri);
            bool started;
            try
            {
                started = process.Start();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
            {
                error.WriteLine("awaui: 无法启动远程热重载监视器: " + ex.Message);
                return CliApplication.ExitFailure;
            }

            if (!started)
            {
                error.WriteLine("awaui: 无法启动远程热重载监视器。");
                return CliApplication.ExitFailure;
            }

            process.WaitForExit();
            return process.ExitCode == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
        }
    }

    internal static bool IsAndroidTarget(string projectPath, string? frameworkOption)
    {
        if (!string.IsNullOrWhiteSpace(frameworkOption)
            && frameworkOption.Contains("-android", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            if (File.Exists(projectPath))
            {
                string xml = File.ReadAllText(projectPath);
                return Regex.IsMatch(
                    xml,
                    @"<TargetFrameworks?>[^<]*-android[^<]*</TargetFrameworks?>",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
        }
        catch
        {
        }
        return false;
    }

    internal static bool TryCreateRemoteHotReloadLaunch(
        string projectPath,
        string projectDirectory,
        string remoteEndpoint,
        string? pairingToken,
        out DevProcessLaunch? launch,
        out string? error)
    {
        launch = null;
        error = null;

        string? lspBinary = ResolveLanguageServerBinary(projectDirectory);
        if (lspBinary is null)
        {
            error = "找不到 awaui-lsp（远程 .awaui/.cs 热重载编译器）。请设置环境变量 AWAUI_LSP_PATH 指向 awaui-lsp 可执行文件或 awaui-lsp.dll，或在 VS Code 中使用「AwAUI: Connect Remote Hot Reload (Android / Mobile)」。";
            return false;
        }

        bool isDll = lspBinary.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
        launch = new DevProcessLaunch(isDll ? "dotnet" : lspBinary, projectDirectory);
        if (isDll)
            launch.Arguments.Add(lspBinary);
        launch.Arguments.Add("--hot-reload");
        launch.Arguments.Add("--project");
        launch.Arguments.Add(projectPath);
        launch.Arguments.Add("--remote");
        launch.Arguments.Add(remoteEndpoint);
        if (!string.IsNullOrEmpty(pairingToken))
        {
            launch.Arguments.Add("--pairing-token");
            launch.Arguments.Add(pairingToken);
        }

        foreach (string name in DotnetBuildEnvironment.InheritedVariables)
            launch.Environment[name] = null;
        return true;
    }

    internal static string? ResolveLanguageServerBinary(string projectDirectory)
    {
        string? envPath = Environment.GetEnvironmentVariable("AWAUI_LSP_PATH");
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath.Trim()))
            return Path.GetFullPath(envPath.Trim());

        string exeName = OperatingSystem.IsWindows() ? "awaui-lsp.exe" : "awaui-lsp";
        string baseDir = AppContext.BaseDirectory;
        string[] localCandidates =
        {
            Path.Combine(baseDir, exeName),
            Path.Combine(baseDir, "awaui-lsp.dll"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.LanguageServer", "bin", "Release", "net11.0", "awaui-lsp.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.LanguageServer", "bin", "Debug", "net11.0", "awaui-lsp.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.LanguageServer", "bin", "Release", "net10.0", "awaui-lsp.dll")),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "AwAUI.LanguageServer", "bin", "Debug", "net10.0", "awaui-lsp.dll")),
        };
        foreach (string candidate in localCandidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        // Check workspace/repo relative build output if invoked inside AwAUI checkout
        string? dir = projectDirectory;
        for (int depth = 0; depth < 5 && !string.IsNullOrEmpty(dir); depth++)
        {
            string[] repoCandidates =
            {
                Path.Combine(dir, "src", "tools", "AwAUI.LanguageServer", "bin", "Release", "net11.0", "awaui-lsp.dll"),
                Path.Combine(dir, "src", "tools", "AwAUI.LanguageServer", "bin", "Debug", "net11.0", "awaui-lsp.dll"),
                Path.Combine(dir, "src", "tools", "AwAUI.LanguageServer", "bin", "Release", "net10.0", "awaui-lsp.dll"),
                Path.Combine(dir, "src", "tools", "AwAUI.LanguageServer", "bin", "Debug", "net10.0", "awaui-lsp.dll"),
            };
            foreach (string candidate in repoCandidates)
            {
                if (File.Exists(candidate))
                    return candidate;
            }
            dir = Path.GetDirectoryName(dir);
        }

        // Check PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string segment in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    string candidate = Path.Combine(segment.Trim(), exeName);
                    if (File.Exists(candidate))
                        return candidate;
                }
                catch { }
            }
        }

        return null;
    }
}

/// <summary>dotnet watch 输出的轻量摘要器：原始行始终保留，同时给错误与热重载结果一行 AwAUI 语义摘要。</summary>
internal sealed class DevOutputTransformer
{
    static readonly Regex s_msbuildError = new(@"(?:^|\s)error\s+[A-Za-z]+[0-9]+\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    int _errorCount;

    public IEnumerable<string> Transform(string line)
    {
        yield return line;

        if (s_msbuildError.IsMatch(line))
        {
            _errorCount++;
            yield return "[awaui] 错误诊断: " + line.Trim();
        }

        if (ContainsOrdinalIgnoreCase(line, "Build succeeded") || line.Contains("已成功生成", StringComparison.Ordinal))
        {
            _errorCount = 0;
            yield return "[awaui] 增量构建成功。";
        }
        else if (ContainsOrdinalIgnoreCase(line, "Build FAILED") || line.Contains("生成失败", StringComparison.Ordinal))
        {
            string summary = _errorCount > 0
                ? "[awaui] 构建失败：检测到 " + _errorCount + " 个错误（详见上方 MSBuild 诊断）。"
                : "[awaui] 构建失败（详见上方 MSBuild 诊断）。";
            _errorCount = 0;
            yield return summary;
        }

        if (line.Contains("Hot reload change handled", StringComparison.Ordinal) ||
            line.Contains("Hot reload of changes succeeded", StringComparison.Ordinal) ||
            line.Contains("C# and Razor changes applied", StringComparison.Ordinal) ||
            line.Contains("Static asset changes applied", StringComparison.Ordinal))
        {
            yield return "[awaui] 热更新已应用到运行中的应用。";
        }
        else if (line.Contains("No hot reload changes to apply", StringComparison.Ordinal) ||
                 line.Contains("No managed code changes to apply", StringComparison.Ordinal))
        {
            yield return "[awaui] 没有可热替换的增量变更；若界面未更新，按 Ctrl+R 重启应用。";
        }
        else if (line.Contains("Restart in progress", StringComparison.Ordinal) ||
                 line.Contains("Restarting.", StringComparison.Ordinal))
        {
            yield return "[awaui] 正在重启应用（变更不支持热更新，或项目定义发生变化）。";
        }
    }

    static bool ContainsOrdinalIgnoreCase(string text, string value) =>
        text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
}

/// <summary>要启动的 watch 子进程描述（测试可检查参数并替换实现）。</summary>
internal sealed class DevProcessLaunch
{
    public DevProcessLaunch(string fileName, string workingDirectory)
    {
        FileName = fileName;
        WorkingDirectory = workingDirectory;
    }

    public string FileName { get; }
    public string WorkingDirectory { get; }
    public List<string> Arguments { get; } = new();

    /// <summary>值为 null 表示从子进程环境中移除该变量。</summary>
    public Dictionary<string, string?> Environment { get; } = new(StringComparer.Ordinal);
}

internal interface IDevProcess : IDisposable
{
    event Action<string>? OutputDataReceived;
    event Action<string>? ErrorDataReceived;
    bool Start();
    void WaitForExit();
    int ExitCode { get; }
}

internal interface IDevProcessFactory
{
    IDevProcess Create(DevProcessLaunch launch);
}

internal sealed class DotnetProcessFactory : IDevProcessFactory
{
    public static readonly DotnetProcessFactory Instance = new();
    public IDevProcess Create(DevProcessLaunch launch) => new DotnetDevProcess(launch);
}

internal sealed class DotnetDevProcess : IDevProcess
{
    readonly Process _process;

    public DotnetDevProcess(DevProcessLaunch launch)
    {
        var startInfo = new ProcessStartInfo(launch.FileName)
        {
            WorkingDirectory = launch.WorkingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in launch.Arguments) startInfo.ArgumentList.Add(arg);
        foreach (var pair in launch.Environment)
        {
            if (pair.Value is null) startInfo.Environment.Remove(pair.Key);
            else startInfo.Environment[pair.Key] = pair.Value;
        }

        _process = new Process { StartInfo = startInfo };
        _process.OutputDataReceived += (_, e) => { if (e.Data is not null) OutputDataReceived?.Invoke(e.Data); };
        _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) ErrorDataReceived?.Invoke(e.Data); };
    }

    public event Action<string>? OutputDataReceived;
    public event Action<string>? ErrorDataReceived;

    public bool Start()
    {
        bool started = _process.Start();
        if (started)
        {
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }
        return started;
    }

    public void WaitForExit() => _process.WaitForExit();

    public int ExitCode => _process.ExitCode;

    public void Dispose() => _process.Dispose();
}

/// <summary>不应从构建环境继承到 dotnet watch 子进程的 MSBuild 变量。</summary>
internal static class DotnetBuildEnvironment
{
    public static readonly string[] InheritedVariables =
    {
        "MSBUILDENSURESTDOUTFORTASKPROCESSES",
        "MSBUILDUSESERVER",
        "MSBuildExtensionsPath",
        "MSBuildSDKsPath",
        "MSBUILD_EXE_PATH",
        "MSBuildLoadMicrosoftTargetsReadOnly",
        "MSBUILD_NOLOGO",
    };
}
