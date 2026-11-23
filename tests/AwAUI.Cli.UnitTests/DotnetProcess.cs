using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace AwAUI.Cli.UnitTests;

/// <summary>运行 <c>dotnet</c> 子进程并捕获输出（打包测试使用）。</summary>
internal static class DotnetProcess
{
    public static DotnetResult Run(string workingDirectory, params string[] args)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args) startInfo.ArgumentList.Add(arg);
        startInfo.Environment["DOTNET_NOLOGO"] = "1";
        startInfo.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        startInfo.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 dotnet。");
        // 先并发读完两个流，避免管道写满导致死锁。
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(600_000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            throw new TimeoutException("dotnet " + string.Join(" ", args) + " 超过 10 分钟未结束。");
        }

        return new DotnetResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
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
