using System;

namespace AwAUI.Cli;

/// <summary>进程入口：只把标准输出 / 标准错误交给 <see cref="CliApplication"/>。</summary>
internal static class Program
{
    static int Main(string[] args) =>
        CliApplication.Run(args, Console.IsInputRedirected ? null : Console.In, Console.Out, Console.Error);
}
