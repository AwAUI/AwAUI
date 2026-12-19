using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Cli.UnitTests;

/// <summary>
/// 运行 <c>dotnet</c> 子进程并捕获输出（打包测试使用）。
/// <para>
/// 偶发挂起的原因：测试宿主由 <c>dotnet test</c> 经 MSBuild 的 VSTest 任务启动，继承了 MSBuild 为它设置的
/// <c>MSBUILDENSURESTDOUTFORTASKPROCESSES=1</c>。子进程 <c>dotnet pack</c> 带着这个变量运行时，新启动的 MSBuild 工作节点
/// 不再重定向标准输出 / 标准错误，而是继承了本类读取的管道；工作节点默认可复用（nodeReuse），构建结束后还会空闲等待十几分钟。
/// <c>dotnet pack</c> 本身很快退出，读输出的一端却要等到这些节点退出才读到 EOF，测试就卡在读取上（CPU 为 0）。
/// 只有在没有可复用的空闲节点、子进程需要新建节点时才会发生（整套测试里其他构建占着节点），所以单独重跑通常通过。
/// </para>
/// <para>
/// 对策：去掉这类从构建环境继承来的变量；不复用、不留下工作节点（<c>MSBUILDDISABLENODEREUSE=1</c>），不连接所有构建共用的
/// MSBuild 服务器与编译器服务器；标准输入重定向后立即关闭；等待「进程退出且两个输出流都读到 EOF」整体有时限，
/// 超时后结束进程树，并在异常里给出已收到的输出与卡在哪一步。
/// </para>
/// </summary>
internal static class DotnetProcess
{
    /// <summary>
    /// 单次调用的上限。打包通常几秒完成，但模板冒烟要增量检查十几个仓库项目，在 GitHub 的 Windows runner 上要两分多钟；
    /// 挂起时仍会在上限内失败并给出诊断，而不是拖到测试运行器的超时。
    /// </summary>
    static readonly TimeSpan s_timeout = TimeSpan.FromMinutes(6);

    public static DotnetResult Run(string workingDirectory, params string[] args)
    {
        using var repoLock = RepoBuildLock.Acquire();
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args) startInfo.ArgumentList.Add(arg);
        var env = startInfo.Environment;
        env["DOTNET_NOLOGO"] = "1";
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        env["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        env["UseSharedCompilation"] = "false";
        foreach (string name in s_inheritedBuildVariables) env.Remove(name);

        var output = new StringBuilder();
        var error = new StringBuilder();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => Append(output, e.Data);
        process.ErrorDataReceived += (_, e) => Append(error, e.Data);
        if (!process.Start()) throw new InvalidOperationException("无法启动 dotnet。");
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        // WaitForExitAsync 在进程退出且重定向的输出流都读到 EOF 后才完成
        using var timeout = new CancellationTokenSource(s_timeout);
        try
        {
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            bool exited = process.HasExited;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            string phase = exited
                ? "进程已退出，但输出管道仍被其后代进程持有"
                : "进程未退出";
            throw new TimeoutException("dotnet " + string.Join(" ", args) + " 超过 " + s_timeout.TotalMinutes + " 分钟未结束（" + phase + "）。"
                + Environment.NewLine + Snapshot(output) + Environment.NewLine + Snapshot(error));
        }

        return new DotnetResult(process.ExitCode, Snapshot(output), Snapshot(error));
    }

    /// <summary>
    /// 测试宿主从启动它的 MSBuild 继承、不应传给子进程的变量：让工作节点继承标准输出（挂起的原因，见类注释）、
    /// 要求使用 MSBuild 服务器，以及固定到某个 SDK 的路径（子进程按仓库的 global.json 重新解析）。
    /// </summary>
    static readonly string[] s_inheritedBuildVariables =
    {
        "MSBUILDENSURESTDOUTFORTASKPROCESSES",
        "MSBUILDUSESERVER",
        "MSBuildExtensionsPath",
        "MSBuildSDKsPath",
        "MSBUILD_EXE_PATH",
        "MSBuildLoadMicrosoftTargetsReadOnly",
    };

    static void Append(StringBuilder sb, string? line)
    {
        if (line is null) return;
        lock (sb) sb.AppendLine(line);
    }

    static string Snapshot(StringBuilder sb)
    {
        lock (sb) return sb.ToString();
    }
}

internal readonly struct DotnetResult
{
    public DotnetResult(int exitCode, string output, string error)
    {
        ExitCode = exitCode;
        Output = output;
        Error = error;
    }

    public int ExitCode { get; }
    public string Output { get; }
    public string Error { get; }

    public string Describe()
    {
        return "exit " + ExitCode + Environment.NewLine + Output + Environment.NewLine + Error;
    }
}

/// <summary>
/// 跨进程串行化对仓库项目的构建 / 打包。<see cref="RepoBuildCollection"/> 只能串行同一个测试宿主里的测试，
/// 而 <c>dotnet test</c> 会为 net10.0 与 net11.0 各起一个宿主，两边同时运行同一个打包测试：被打包项目的还原
/// 写的是仓库里的 <c>obj/project.assets.json</c>，一边写一边读时报 "project.assets.json already exists" 或
/// "Found invalid data while decoding"。用临时目录里按仓库路径命名的文件做独占锁（Unix 上 <see cref="FileShare.None"/> 由 flock 实现）。
/// </summary>
internal sealed class RepoBuildLock : IDisposable
{
    static readonly TimeSpan s_wait = TimeSpan.FromMinutes(20);

    readonly FileStream _stream;

    RepoBuildLock(FileStream stream) => _stream = stream;

    public static RepoBuildLock Acquire()
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(TestRepository.Root))).Substring(0, 16);
        string path = Path.Combine(Path.GetTempPath(), "awaui-repo-build-" + key + ".lock");
        var sw = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return new RepoBuildLock(new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
            }
            catch (IOException) when (sw.Elapsed < s_wait)
            {
                Thread.Sleep(200);
            }
        }
    }

    public void Dispose() => _stream.Dispose();
}

/// <summary>
/// 会构建 / 打包仓库项目的测试类放在同一个集合里串行执行：并行时它们同时写同一批 bin / obj，
/// 在 Windows 上会互相等文件锁（Copy 重试），单次调用被拖过超时上限。
/// </summary>
[CollectionDefinition(Name)]
public sealed class RepoBuildCollection
{
    public const string Name = "Repository builds";
}
