using System;
using System.Collections.Generic;
using System.IO;

namespace AwAUI.Cli;

/// <summary>
/// <c>awaui</c> 命令行的分派入口：解析全局参数、把剩余参数交给具体命令。
/// <para>
/// 不直接读写 <see cref="Console"/>：输出与错误由调用方传入，因此测试可以捕获文本并断言退出码。
/// </para>
/// </summary>
public static class CliApplication
{
    /// <summary>命令成功。</summary>
    public const int ExitSuccess = 0;

    /// <summary>编译错误、诊断错误、IO 错误或用法错误。</summary>
    public const int ExitFailure = 1;

    /// <summary><c>format --check</c> 发现未格式化的文件（仅此一种情况使用）。</summary>
    public const int ExitNotFormatted = 2;

    /// <summary>命令行工具的版本（取程序集版本的前三段）。</summary>
    public static string Version
    {
        get
        {
            var version = typeof(CliApplication).Assembly.GetName().Version;
            return version is null ? "0.0.0" : version.Major + "." + version.Minor + "." + version.Build;
        }
    }

    /// <summary>运行一条命令并返回进程退出码。</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args is null) throw new ArgumentNullException(nameof(args));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        if (args.Length == 0)
        {
            output.Write(HelpText);
            return ExitSuccess;
        }

        var commandArgs = new List<string>(args.Length - 1);
        for (int i = 1; i < args.Length; i++)
            commandArgs.Add(args[i]);

        switch (args[0])
        {
            case "-h":
            case "--help":
            case "help":
                output.Write(HelpText);
                return ExitSuccess;
            case "-v":
            case "--version":
            case "version":
                output.WriteLine("awaui " + Version);
                return ExitSuccess;
            case "compile":
                return RunCompile(commandArgs, output, error);
            case "format":
                return RunFormat(commandArgs, output, error);
            case "check":
                return RunCheck(commandArgs, output, error);
            case "new":
                return RunNew(commandArgs, output, error);
            default:
                error.WriteLine("awaui: 未知命令 '" + args[0] + "'。");
                error.Write(HelpText);
                return ExitFailure;
        }
    }

    // ================================================================ 命令分派

    static int RunCompile(List<string> args, TextWriter output, TextWriter error)
    {
        var paths = new List<string>();
        string? outputDirectory = null;
        bool endOfOptions = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (!endOfOptions && arg == "--")
            {
                endOfOptions = true;
                continue;
            }
            if (!endOfOptions && arg.Length > 1 && arg[0] == '-')
            {
                switch (arg)
                {
                    case "-h":
                    case "--help":
                        output.Write(CompileHelp);
                        return ExitSuccess;
                    case "-o":
                    case "--output":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目录。");
                            return ExitFailure;
                        }
                        outputDirectory = args[i];
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(CompileHelp);
                        return ExitFailure;
                }
                continue;
            }
            paths.Add(arg);
        }

        if (paths.Count == 0)
        {
            error.WriteLine("awaui: compile 需要至少一个 .awaui 文件或目录。");
            error.Write(CompileHelp);
            return ExitFailure;
        }

        return new CompileCommand().Execute(new CompileOptions(paths, outputDirectory), output, error);
    }

    static int RunFormat(List<string> args, TextWriter output, TextWriter error)
    {
        var paths = new List<string>();
        bool check = false;
        bool endOfOptions = false;

        foreach (string arg in args)
        {
            if (!endOfOptions && arg == "--")
            {
                endOfOptions = true;
                continue;
            }
            if (!endOfOptions && arg.Length > 1 && arg[0] == '-')
            {
                switch (arg)
                {
                    case "-h":
                    case "--help":
                        output.Write(FormatHelp);
                        return ExitSuccess;
                    case "--check":
                        check = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(FormatHelp);
                        return ExitFailure;
                }
                continue;
            }
            paths.Add(arg);
        }

        if (paths.Count == 0)
        {
            error.WriteLine("awaui: format 需要至少一个 .awaui 文件或目录。");
            error.Write(FormatHelp);
            return ExitFailure;
        }

        return new FormatCommand().Execute(new FormatOptions(paths, check), output, error);
    }

    static int RunCheck(List<string> args, TextWriter output, TextWriter error)
    {
        var paths = new List<string>();
        bool endOfOptions = false;

        foreach (string arg in args)
        {
            if (!endOfOptions && arg == "--")
            {
                endOfOptions = true;
                continue;
            }
            if (!endOfOptions && arg.Length > 1 && arg[0] == '-')
            {
                switch (arg)
                {
                    case "-h":
                    case "--help":
                        output.Write(CheckHelp);
                        return ExitSuccess;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(CheckHelp);
                        return ExitFailure;
                }
            }
            paths.Add(arg);
        }

        if (paths.Count == 0)
        {
            error.WriteLine("awaui: check 需要至少一个 .awaui 文件或目录。");
            error.Write(CheckHelp);
            return ExitFailure;
        }

        return new CheckCommand().Execute(new CheckOptions(paths), output, error);
    }

    static int RunNew(List<string> args, TextWriter output, TextWriter error)
    {
        string? name = null;
        string? outputDirectory = null;
        string? template = null;
        string? templateRoot = null;
        bool force = false;
        bool endOfOptions = false;

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (!endOfOptions && arg == "--")
            {
                endOfOptions = true;
                continue;
            }
            if (!endOfOptions && arg.Length > 1 && arg[0] == '-')
            {
                switch (arg)
                {
                    case "-h":
                    case "--help":
                        output.Write(NewHelp);
                        return ExitSuccess;
                    case "-o":
                    case "--output":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目录。");
                            return ExitFailure;
                        }
                        outputDirectory = args[i];
                        break;
                    case "-t":
                    case "--template":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少模板名。");
                            return ExitFailure;
                        }
                        template = args[i];
                        break;
                    case "--templates":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少模板目录。");
                            return ExitFailure;
                        }
                        templateRoot = args[i];
                        break;
                    case "-f":
                    case "--force":
                        force = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(NewHelp);
                        return ExitFailure;
                }
                continue;
            }
            if (name is not null)
            {
                error.WriteLine("awaui: new 只接受一个项目名，多余参数 '" + arg + "'。");
                error.Write(NewHelp);
                return ExitFailure;
            }
            name = arg;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            error.WriteLine("awaui: new 需要项目名。");
            error.Write(NewHelp);
            return ExitFailure;
        }

        return new NewProjectCommand().Execute(
            new NewProjectOptions(name!, outputDirectory ?? Environment.CurrentDirectory, template ?? "awaui-app", templateRoot, force),
            output, error);
    }

    // ================================================================ 帮助

    /// <summary>顶层帮助文本。</summary>
    public const string HelpText =
        "awaui — AwAUI 命令行工具\n" +
        "\n" +
        "用法:\n" +
        "  awaui <命令> [选项] [文件或目录...]\n" +
        "\n" +
        "命令:\n" +
        "  compile   把 .awaui 编译为 C#（默认写到标准输出）\n" +
        "  format    格式化 .awaui（--check 只检查）\n" +
        "  check     检查 .awaui 的诊断\n" +
        "  new       从模板创建新项目\n" +
        "\n" +
        "全局选项:\n" +
        "  -h, --help       显示帮助\n" +
        "  -v, --version    显示版本\n" +
        "\n" +
        "运行 awaui <命令> --help 查看该命令的选项。\n";

    const string CompileHelp =
        "用法: awaui compile [选项] <文件或目录...>\n" +
        "\n" +
        "把 .awaui 编译为 C#。目录会递归查找 *.awaui。\n" +
        "\n" +
        "选项:\n" +
        "  -o, --output <目录>   把生成的文件写到该目录（默认写到标准输出）\n" +
        "  -h, --help            显示帮助\n";

    const string FormatHelp =
        "用法: awaui format [--check] <文件或目录...>\n" +
        "\n" +
        "按仓库的规范格式化 .awaui。语法错误时不改写文件。\n" +
        "\n" +
        "选项:\n" +
        "  --check   只检查：有文件未格式化时退出码为 2\n" +
        "  -h, --help 显示帮助\n";

    const string CheckHelp =
        "用法: awaui check <文件或目录...>\n" +
        "\n" +
        "编译 .awaui 并输出全部诊断；有错误时退出码为 1。\n" +
        "\n" +
        "选项:\n" +
        "  -h, --help 显示帮助\n";

    const string NewHelp =
        "用法: awaui new [选项] <项目名>\n" +
        "\n" +
        "从模板创建项目。默认模板为 awaui-app（桌面）。\n" +
        "\n" +
        "选项:\n" +
        "  -o, --output <目录>     输出目录（默认当前目录）\n" +
        "  -t, --template <名称>   模板的 shortName（默认 awaui-app）\n" +
        "      --templates <目录>  模板根目录（默认从仓库结构自动查找）\n" +
        "  -f, --force             目标目录非空时覆盖同名文件\n" +
        "  -h, --help              显示帮助\n";
}
