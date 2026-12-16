using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace AwAUI.Cli;

/// <summary><c>update</c> 的安装范围。</summary>
public enum ToolUpdateScope
{
    /// <summary>更新当前用户的全局工具。</summary>
    Global,

    /// <summary>更新本地工具清单中的工具。</summary>
    Local,

    /// <summary>更新指定工具目录中的工具。</summary>
    ToolPath,
}

/// <summary><c>awaui update</c> 的选项。</summary>
public sealed class UpdateOptions
{
    public UpdateOptions(
        ToolUpdateScope scope,
        string? toolPath,
        string? toolManifest,
        string? version,
        string? configFile,
        string? framework,
        string? verbosity,
        bool prerelease,
        bool disableParallel,
        bool ignoreFailedSources,
        bool noHttpCache,
        bool interactive,
        bool allowDowngrade,
        IReadOnlyList<string>? sources,
        IReadOnlyList<string>? additionalSources)
    {
        Scope = scope;
        ToolPath = toolPath;
        ToolManifest = toolManifest;
        Version = version;
        ConfigFile = configFile;
        Framework = framework;
        Verbosity = verbosity;
        Prerelease = prerelease;
        DisableParallel = disableParallel;
        IgnoreFailedSources = ignoreFailedSources;
        NoHttpCache = noHttpCache;
        Interactive = interactive;
        AllowDowngrade = allowDowngrade;
        Sources = Copy(sources);
        AdditionalSources = Copy(additionalSources);
    }

    public ToolUpdateScope Scope { get; }
    public string? ToolPath { get; }
    public string? ToolManifest { get; }
    public string? Version { get; }
    public string? ConfigFile { get; }
    public string? Framework { get; }
    public string? Verbosity { get; }
    public bool Prerelease { get; }
    public bool DisableParallel { get; }
    public bool IgnoreFailedSources { get; }
    public bool NoHttpCache { get; }
    public bool Interactive { get; }
    public bool AllowDowngrade { get; }
    public IReadOnlyList<string> Sources { get; }
    public IReadOnlyList<string> AdditionalSources { get; }

    static string[] Copy(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0) return Array.Empty<string>();
        var copy = new string[values.Count];
        for (int i = 0; i < values.Count; i++) copy[i] = values[i];
        return copy;
    }
}

/// <summary>
/// <c>awaui update</c>：通过 <c>dotnet tool update</c> 更新 AwAUI.Cli 全局 / 本地工具。
/// Windows 的全局工具会锁定正在运行的程序集；从已安装的全局工具发起全局更新时，
/// 改为启动一个等待当前进程退出的后台 PowerShell 命令，避免更新进程与自身文件锁冲突。
/// </summary>
public sealed class UpdateCommand
{
    internal const string PackageId = "AwAUI.Cli";

    public int Execute(UpdateOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        IReadOnlyList<string> arguments = CreateDotnetArguments(options);
        if (OperatingSystem.IsWindows() && options.Scope == ToolUpdateScope.Global && IsRunningAsInstalledTool())
            return StartDeferredWindowsUpdate(arguments, output, error);

        return RunDotnetToolUpdate(arguments, options.Interactive, output, error);
    }

    internal static IReadOnlyList<string> CreateDotnetArguments(UpdateOptions options)
    {
        var arguments = new List<string> { "tool", "update", PackageId };
        switch (options.Scope)
        {
            case ToolUpdateScope.Global:
                arguments.Add("--global");
                break;
            case ToolUpdateScope.Local:
                arguments.Add("--local");
                break;
            case ToolUpdateScope.ToolPath:
                arguments.Add("--tool-path");
                arguments.Add(options.ToolPath ?? string.Empty);
                break;
        }

        if (!string.IsNullOrWhiteSpace(options.ToolManifest))
        {
            arguments.Add("--tool-manifest");
            arguments.Add(options.ToolManifest);
        }
        if (!string.IsNullOrWhiteSpace(options.Version))
        {
            arguments.Add("--version");
            arguments.Add(options.Version);
        }
        if (!string.IsNullOrWhiteSpace(options.ConfigFile))
        {
            arguments.Add("--configfile");
            arguments.Add(options.ConfigFile);
        }
        if (!string.IsNullOrWhiteSpace(options.Framework))
        {
            arguments.Add("--framework");
            arguments.Add(options.Framework);
        }
        if (!string.IsNullOrWhiteSpace(options.Verbosity))
        {
            arguments.Add("--verbosity");
            arguments.Add(options.Verbosity);
        }

        foreach (string source in options.Sources)
        {
            arguments.Add("--source");
            arguments.Add(source);
        }
        foreach (string source in options.AdditionalSources)
        {
            arguments.Add("--add-source");
            arguments.Add(source);
        }

        if (options.Prerelease) arguments.Add("--prerelease");
        if (options.DisableParallel) arguments.Add("--disable-parallel");
        if (options.IgnoreFailedSources) arguments.Add("--ignore-failed-sources");
        if (options.NoHttpCache) arguments.Add("--no-http-cache");
        if (options.Interactive) arguments.Add("--interactive");
        if (options.AllowDowngrade) arguments.Add("--allow-downgrade");
        return arguments;
    }

    static bool IsRunningAsInstalledTool()
    {
        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(processPath)) return false;
        string name = Path.GetFileNameWithoutExtension(processPath);
        return string.Equals(name, "awaui", StringComparison.OrdinalIgnoreCase);
    }

    static int StartDeferredWindowsUpdate(IReadOnlyList<string> arguments, TextWriter output, TextWriter error)
    {
        string script = CreatePowerShellUpdateScript(Environment.ProcessId, arguments);
        string encodedScript = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encodedScript);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                error.WriteLine("awaui: 无法启动后台更新进程。");
                return CliApplication.ExitFailure;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui: 无法启动后台更新进程: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        output.WriteLine("已调度 awaui 更新；当前进程退出后执行: dotnet " + string.Join(" ", arguments));
        output.WriteLine("更新输出会继续写到此终端。");
        return CliApplication.ExitSuccess;
    }

    internal static string CreatePowerShellUpdateScript(int processId, IReadOnlyList<string> arguments)
    {
        var dotnetCommand = new StringBuilder("dotnet");
        foreach (string argument in arguments)
        {
            dotnetCommand.Append(' ');
            dotnetCommand.Append(QuotePowerShell(argument));
        }

        return "Wait-Process -Id " + processId.ToString(System.Globalization.CultureInfo.InvariantCulture) +
            " -Timeout 60 -ErrorAction SilentlyContinue; " + dotnetCommand;
    }

    static string QuotePowerShell(string value) => "'" + value.Replace("'", "''") + "'";

    static int RunDotnetToolUpdate(IReadOnlyList<string> arguments, bool interactive, TextWriter output, TextWriter error)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = !interactive,
            RedirectStandardError = !interactive,
            UseShellExecute = false,
        };
        foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";

        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        using var process = new Process { StartInfo = startInfo };
        if (!interactive)
        {
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (stdout) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (stderr) stderr.AppendLine(e.Data); };
        }

        try
        {
            if (!process.Start())
            {
                error.WriteLine("awaui: 无法启动 dotnet tool update。");
                return CliApplication.ExitFailure;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui: 无法启动 dotnet tool update: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        if (!interactive)
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        process.WaitForExit();

        if (stdout.Length > 0) output.Write(stdout.ToString());
        if (stderr.Length > 0) error.Write(stderr.ToString());
        return process.ExitCode == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
    }
}
