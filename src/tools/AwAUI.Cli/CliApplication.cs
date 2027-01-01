using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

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

    /// <summary>
    /// 命令行工具的完整包版本：保留预发布后缀（如 <c>0.3.0-preview.1</c>），去掉 <c>+commit</c> 构建元数据。
    /// <c>awaui new</c> 用它替换模板中的 <c>__AWAUI_VERSION__</c>，使生成项目引用与 CLI 同版本的 AwAUI 包。
    /// </summary>
    public static string PackageVersion
    {
        get
        {
            string? informational = typeof(CliApplication).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (string.IsNullOrWhiteSpace(informational)) return Version;
            int metadata = informational.IndexOf('+');
            return metadata >= 0 ? informational[..metadata] : informational;
        }
    }

    /// <summary>
    /// 模板中默认引用的推荐组件库 AwA.Arc（NuGet 包 <c>AwAUI.Arc</c>）版本，来自根目录 <c>Directory.Build.props</c> 的
    /// <c>AwAUIArcVersion</c>。<c>awaui new</c> 用它替换模板中的 <c>__AWAUI_ARC_VERSION__</c>。
    /// </summary>
    public static string ArcPackageVersion
    {
        get
        {
            foreach (AssemblyMetadataAttribute attr in typeof(CliApplication).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (string.Equals(attr.Key, "AwAUIArcVersion", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(attr.Value))
                    return attr.Value;
            }
            return "0.3.11";
        }
    }

    /// <summary>
    /// 模板中 <c>NetWasm.Sdk</c> 的版本，来自根目录 <c>Directory.Build.props</c> 的 <c>NetWasmSdkVersion</c>。
    /// <c>awaui new</c> 用它替换模板中的 <c>__AWAUI_NETWASM_SDK_VERSION__</c>。
    /// </summary>
    public static string NetWasmSdkVersion
    {
        get
        {
            foreach (AssemblyMetadataAttribute attr in typeof(CliApplication).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (string.Equals(attr.Key, "NetWasmSdkVersion", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(attr.Value))
                    return attr.Value;
            }
            return "0.18.1";
        }
    }

    /// <summary>运行一条命令并返回进程退出码。</summary>
    public static int Run(string[] args, TextWriter output, TextWriter error) =>
        Run(args, input: null, output, error);

    /// <summary>运行一条命令（可传入交互式输入流供 <c>awaui new --interactive</c> 向导使用）。</summary>
    public static int Run(string[] args, TextReader? input, TextWriter output, TextWriter error)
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
                output.WriteLine("awaui " + PackageVersion);
                return ExitSuccess;
            case "compile":
                return RunCompile(commandArgs, output, error);
            case "format":
                return RunFormat(commandArgs, output, error);
            case "check":
                return RunCheck(commandArgs, output, error);
            case "new":
                return RunNew(commandArgs, input, output, error);
            case "init":
                return RunInit(commandArgs, output, error);
            case "add":
                return RunAdd(commandArgs, output, error);
            case "diff":
                return RunDiff(commandArgs, output, error);
            case "build":
                return RunBuild(commandArgs, output, error);
            case "agent":
                return AgentCommand.Run(commandArgs, output, error);
            case "debug":
                return DebugCommand.Run(commandArgs, output, error);
            case "dev":
            case "watch":
                return RunDev(commandArgs, output, error);
            case "harmony":
                return new HarmonyCommand().Execute(commandArgs, output, error);
            case "mobile":
                return new MobileCommand().Execute(commandArgs, output, error);
            case "package":
                return new PackageCommand().Execute(commandArgs, output, error);
            case "update":
                return RunUpdate(commandArgs, output, error);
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
        int indentSize = 4;
        bool useTabs = false;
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
                        output.Write(FormatHelp);
                        return ExitSuccess;
                    case "--check":
                        check = true;
                        break;
                    case "--indent-size":
                        if (!TryTakeValue(args, ref i, arg, "缩进空格数", error, out string rawIndent))
                            return ExitFailure;
                        if (!int.TryParse(rawIndent, out indentSize) || indentSize < 1)
                        {
                            error.WriteLine("awaui: --indent-size 需要正整数，实际为 '" + rawIndent + "'。");
                            return ExitFailure;
                        }
                        break;
                    case "--use-tabs":
                        useTabs = true;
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
            paths.Add(Environment.CurrentDirectory);

        var formatOptions = new AwAUI.Markup.Compiler.Formatting.MarkupFormatOptions(indentSize, useTabs);
        return new FormatCommand().Execute(new FormatOptions(paths, check, formatOptions), output, error);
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

    static int RunNew(List<string> args, TextReader? input, TextWriter output, TextWriter error)
    {
        string? name = null;
        string? outputDirectory = null;
        string? template = null;
        string? templateRoot = null;
        bool force = false;
        bool list = false;
        bool interactive = false;
        bool endOfOptions = false;
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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
                    case "-l":
                    case "--list":
                        list = true;
                        break;
                    case "-i":
                    case "--interactive":
                        interactive = true;
                        break;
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
                    case "--platforms":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 --platforms 缺少平台列表（如 desktop,browser,ios,android,harmony 或 all）。");
                            return ExitFailure;
                        }
                        if (!ApplyPlatformsParameter(args[i], parameters, error))
                            return ExitFailure;
                        break;
                    case "--desktop":
                        parameters["Desktop"] = "true";
                        break;
                    case "--no-desktop":
                        parameters["Desktop"] = "false";
                        break;
                    case "--browser":
                        parameters["Browser"] = "true";
                        break;
                    case "--no-browser":
                        parameters["Browser"] = "false";
                        break;
                    case "--netwasm":
                        parameters["NetWasm"] = "true";
                        break;
                    case "--no-netwasm":
                        parameters["NetWasm"] = "false";
                        break;
                    case "--ios":
                        parameters["Ios"] = "true";
                        break;
                    case "--no-ios":
                        parameters["Ios"] = "false";
                        break;
                    case "--android":
                        parameters["Android"] = "true";
                        break;
                    case "--no-android":
                        parameters["Android"] = "false";
                        break;
                    case "--android-tv":
                        parameters["AndroidTv"] = "true";
                        break;
                    case "--no-android-tv":
                        parameters["AndroidTv"] = "false";
                        break;
                    case "--harmony":
                        parameters["Harmony"] = "true";
                        break;
                    case "--no-harmony":
                        parameters["Harmony"] = "false";
                        break;
                    case "--ui":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 --ui 缺少组件栈名称（arc | shadcn | fluent）。");
                            return ExitFailure;
                        }
                        string ui = args[i].Trim().ToLowerInvariant();
                        if (ui is not ("arc" or "shadcn" or "fluent"))
                        {
                            error.WriteLine("awaui: --ui 只支持 arc、shadcn 或 fluent，实际为 '" + args[i] + "'。");
                            return ExitFailure;
                        }
                        parameters["UiStack"] = ui;
                        break;
                    case "--mvvm":
                        parameters["IncludeMvvm"] = "true";
                        break;
                    case "--no-mvvm":
                        parameters["IncludeMvvm"] = "false";
                        break;
                    case "--tests":
                        parameters["IncludeTests"] = "true";
                        break;
                    case "--no-tests":
                        parameters["IncludeTests"] = "false";
                        break;
                    case "--devtools":
                        parameters["IncludeDevTools"] = "true";
                        break;
                    case "--no-devtools":
                        parameters["IncludeDevTools"] = "false";
                        break;
                    case "--framework":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 --framework 缺少目标框架（net10.0 | net11.0）。");
                            return ExitFailure;
                        }
                        string fw = args[i].Trim();
                        if (fw is not ("net10.0" or "net11.0"))
                        {
                            error.WriteLine("awaui: --framework 只支持 net10.0 或 net11.0，实际为 '" + args[i] + "'。");
                            return ExitFailure;
                        }
                        parameters["Framework"] = fw;
                        break;
                    case "--ios-version":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 --ios-version 缺少 iOS 平台版本号（如 26.0 或 27.2）。");
                            return ExitFailure;
                        }
                        parameters["IosTargetVersion"] = args[i].Trim();
                        break;
                    case "--bundle-id":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 --bundle-id 缺少包标识。");
                            return ExitFailure;
                        }
                        parameters["BundleId"] = args[i].Trim();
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

        if (list)
            return new NewProjectCommand().ListTemplates(templateRoot, output, error);

        if (interactive || (string.IsNullOrWhiteSpace(name) && input is not null))
        {
            if (input is null)
            {
                error.WriteLine("awaui: --interactive 需要交互式标准输入流。");
                return ExitFailure;
            }
            return NewProjectWizard.Run(name, template, outputDirectory, templateRoot, force, parameters, input, output, error);
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            error.WriteLine("awaui: new 需要项目名（或使用 awaui new -i 启动交互式创建向导）。");
            error.Write(NewHelp);
            return ExitFailure;
        }

        return new NewProjectCommand().Execute(
            new NewProjectOptions(
                name!,
                outputDirectory ?? Environment.CurrentDirectory,
                template ?? "awaui-app",
                templateRoot,
                force,
                parameters.Count > 0 ? parameters : null),
            output, error);
    }

    internal static bool ApplyPlatformsParameter(string raw, Dictionary<string, string> parameters, TextWriter error)
    {
        parameters["Desktop"] = "false";
        parameters["Browser"] = "false";
        parameters["NetWasm"] = "false";
        parameters["Ios"] = "false";
        parameters["Android"] = "false";
        parameters["Harmony"] = "false";

        int selected = 0;
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (part.ToLowerInvariant())
            {
                case "all":
                    parameters["Desktop"] = "true";
                    parameters["Browser"] = "true";
                    parameters["NetWasm"] = "true";
                    parameters["Ios"] = "true";
                    parameters["Android"] = "true";
                    parameters["Harmony"] = "true";
                    selected = 6;
                    break;
                case "desktop":
                    parameters["Desktop"] = "true";
                    selected++;
                    break;
                case "browser":
                case "web":
                case "wasm":
                    parameters["Browser"] = "true";
                    selected++;
                    break;
                case "netwasm":
                    parameters["NetWasm"] = "true";
                    selected++;
                    break;
                case "ios":
                    parameters["Ios"] = "true";
                    selected++;
                    break;
                case "android":
                    parameters["Android"] = "true";
                    selected++;
                    break;
                case "harmony":
                case "harmonyos":
                case "ohos":
                    parameters["Harmony"] = "true";
                    selected++;
                    break;
                default:
                    error.WriteLine("awaui: 未知平台 '" + part + "'。支持: desktop, browser, netwasm, ios, android, harmony, all。");
                    return false;
            }
        }

        if (selected == 0)
        {
            error.WriteLine("awaui: --platforms 至少需要选择一个平台（desktop, browser, netwasm, ios, android, harmony 或 all）。");
            return false;
        }
        return true;
    }

    static int RunInit(List<string> args, TextWriter output, TextWriter error)
    {
        string? directory = null;
        string? style = null;
        string? cssPath = null;
        string? componentsDirectory = null;
        string? registry = null;
        bool force = false;
        bool yes = false;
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
                        output.Write(InitHelp);
                        return ExitSuccess;
                    case "-d":
                    case "--dir":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目录。");
                            return ExitFailure;
                        }
                        directory = args[i];
                        break;
                    case "--style":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少样式名。");
                            return ExitFailure;
                        }
                        style = args[i];
                        break;
                    case "--css":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少样式路径。");
                            return ExitFailure;
                        }
                        cssPath = args[i];
                        break;
                    case "--components":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少组件目录。");
                            return ExitFailure;
                        }
                        componentsDirectory = args[i];
                        break;
                    case "--registry":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少注册表路径或 URL。");
                            return ExitFailure;
                        }
                        registry = args[i];
                        break;
                    case "-f":
                    case "--force":
                        force = true;
                        break;
                    case "-y":
                    case "--yes":
                        yes = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(InitHelp);
                        return ExitFailure;
                }
                continue;
            }

            if (directory is not null)
            {
                error.WriteLine("awaui: init 只接受一个目标目录，多余参数 '" + arg + "'。");
                error.Write(InitHelp);
                return ExitFailure;
            }
            directory = arg;
        }

        return new InitCommand().Execute(
            new InitOptions(
                directory ?? Environment.CurrentDirectory,
                style ?? AwAuiConfig.DefaultStyle,
                cssPath ?? AwAuiConfig.DefaultCssPath,
                componentsDirectory ?? AwAuiConfig.DefaultComponentsDirectory,
                registry ?? AwAuiConfig.DefaultRegistry,
                force,
                yes),
            output, error);
    }

    static int RunAdd(List<string> args, TextWriter output, TextWriter error)
    {
        var components = new List<string>();
        string? directory = null;
        string? outputDirectory = null;
        string? registry = null;
        bool list = false;
        bool all = false;
        bool overwrite = false;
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
                        output.Write(AddHelp);
                        return ExitSuccess;
                    case "-d":
                    case "--dir":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目录。");
                            return ExitFailure;
                        }
                        directory = args[i];
                        break;
                    case "-o":
                    case "--out":
                    case "--output":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目录。");
                            return ExitFailure;
                        }
                        outputDirectory = args[i];
                        break;
                    case "--registry":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少注册表路径或 URL。");
                            return ExitFailure;
                        }
                        registry = args[i];
                        break;
                    case "-l":
                    case "--list":
                        list = true;
                        break;
                    case "-a":
                    case "--all":
                        all = true;
                        break;
                    case "--overwrite":
                    case "-f":
                    case "--force":
                        overwrite = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(AddHelp);
                        return ExitFailure;
                }
                continue;
            }
            components.Add(arg);
        }

        if (!list && !all && components.Count == 0)
        {
            error.WriteLine("awaui: add 需要至少一个组件名，或使用 --all / --list。");
            error.Write(AddHelp);
            return ExitFailure;
        }

        return new AddCommand().Execute(
            new AddOptions(components, directory ?? Environment.CurrentDirectory, outputDirectory, registry, list, all, overwrite),
            output, error);
    }

    static int RunDiff(List<string> args, TextWriter output, TextWriter error)
    {
        var components = new List<string>();
        string? directory = null;
        string? outputDirectory = null;
        string? registry = null;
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
                        output.Write(DiffHelp);
                        return ExitSuccess;
                    case "-d":
                    case "--dir":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目录。");
                            return ExitFailure;
                        }
                        directory = args[i];
                        break;
                    case "-o":
                    case "--out":
                    case "--components":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目录。");
                            return ExitFailure;
                        }
                        outputDirectory = args[i];
                        break;
                    case "--registry":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少注册表路径或 URL。");
                            return ExitFailure;
                        }
                        registry = args[i];
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(DiffHelp);
                        return ExitFailure;
                }
                continue;
            }
            components.Add(arg);
        }

        return new DiffCommand().Execute(
            new DiffOptions(components, directory ?? Environment.CurrentDirectory, outputDirectory, registry),
            output, error);
    }

    static int RunBuild(List<string> args, TextWriter output, TextWriter error)
    {
        string? targetPath = null;
        string? configuration = null;
        bool noRestore = false;
        bool checkOnly = false;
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
                        output.Write(BuildHelp);
                        return ExitSuccess;
                    case "-c":
                    case "--configuration":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少配置名。");
                            return ExitFailure;
                        }
                        configuration = args[i];
                        break;
                    case "--no-restore":
                        noRestore = true;
                        break;
                    case "--check-only":
                        checkOnly = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(BuildHelp);
                        return ExitFailure;
                }
                continue;
            }

            if (targetPath is not null)
            {
                error.WriteLine("awaui: build 只接受一个项目文件或目录，多余参数 '" + arg + "'。");
                error.Write(BuildHelp);
                return ExitFailure;
            }
            targetPath = arg;
        }

        return new BuildCommand().Execute(
            new BuildOptions(targetPath ?? Environment.CurrentDirectory, configuration, noRestore, checkOnly),
            output, error);
    }

    static int RunUpdate(List<string> args, TextWriter output, TextWriter error)
    {
        bool globalScope = false;
        bool localScope = false;
        string? toolPath = null;
        string? toolManifest = null;
        string? version = null;
        string? configFile = null;
        string? framework = null;
        string? verbosity = null;
        bool prerelease = false;
        bool disableParallel = false;
        bool ignoreFailedSources = false;
        bool noHttpCache = false;
        bool interactive = false;
        bool allowDowngrade = false;
        bool endOfOptions = false;
        var sources = new List<string>();
        var additionalSources = new List<string>();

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
                        output.Write(UpdateHelp);
                        return ExitSuccess;
                    case "-g":
                    case "--global":
                        globalScope = true;
                        break;
                    case "--local":
                        localScope = true;
                        break;
                    case "--tool-path":
                        if (!TryTakeValue(args, ref i, arg, "目录", error, out toolPath)) return ExitFailure;
                        break;
                    case "--tool-manifest":
                        if (!TryTakeValue(args, ref i, arg, "清单文件", error, out toolManifest)) return ExitFailure;
                        break;
                    case "--version":
                        if (!TryTakeValue(args, ref i, arg, "版本", error, out version)) return ExitFailure;
                        break;
                    case "--configfile":
                        if (!TryTakeValue(args, ref i, arg, "NuGet 配置文件", error, out configFile)) return ExitFailure;
                        break;
                    case "--framework":
                        if (!TryTakeValue(args, ref i, arg, "目标框架", error, out framework)) return ExitFailure;
                        break;
                    case "-v":
                    case "--verbosity":
                        if (!TryTakeValue(args, ref i, arg, "详细级别", error, out verbosity)) return ExitFailure;
                        break;
                    case "--source":
                        string source;
                        if (!TryTakeValue(args, ref i, arg, "NuGet 源", error, out source)) return ExitFailure;
                        sources.Add(source);
                        break;
                    case "--add-source":
                        string additionalSource;
                        if (!TryTakeValue(args, ref i, arg, "NuGet 源", error, out additionalSource)) return ExitFailure;
                        additionalSources.Add(additionalSource);
                        break;
                    case "--prerelease":
                        prerelease = true;
                        break;
                    case "--disable-parallel":
                        disableParallel = true;
                        break;
                    case "--ignore-failed-sources":
                        ignoreFailedSources = true;
                        break;
                    case "--no-http-cache":
                        noHttpCache = true;
                        break;
                    case "--interactive":
                        interactive = true;
                        break;
                    case "--allow-downgrade":
                        allowDowngrade = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(UpdateHelp);
                        return ExitFailure;
                }
                continue;
            }

            error.WriteLine("awaui: update 固定更新 AwAUI.Cli，不接受位置参数 '" + arg + "'。");
            error.Write(UpdateHelp);
            return ExitFailure;
        }

        if (prerelease && !string.IsNullOrWhiteSpace(version))
        {
            error.WriteLine("awaui: --prerelease 不能与显式 --version 同时使用；请直接在 --version 中写完整预发布版本号。");
            return ExitFailure;
        }

        int explicitScopes = (globalScope ? 1 : 0) + (localScope ? 1 : 0) + (toolPath is not null ? 1 : 0);
        if (explicitScopes > 1)
        {
            error.WriteLine("awaui: --global、--local 与 --tool-path 只能选择其一。");
            return ExitFailure;
        }
        if (toolManifest is not null && (globalScope || toolPath is not null))
        {
            error.WriteLine("awaui: --tool-manifest 只能与默认本地范围或显式 --local 一起使用。");
            return ExitFailure;
        }

        ToolUpdateScope scope = toolPath is not null
            ? ToolUpdateScope.ToolPath
            : localScope || toolManifest is not null
                ? ToolUpdateScope.Local
                : ToolUpdateScope.Global;

        return new UpdateCommand().Execute(
            new UpdateOptions(
                scope,
                toolPath,
                toolManifest,
                version,
                configFile,
                framework,
                verbosity,
                prerelease,
                disableParallel,
                ignoreFailedSources,
                noHttpCache,
                interactive,
                allowDowngrade,
                sources,
                additionalSources),
            output, error);
    }

    static bool TryTakeValue(
        List<string> args,
        ref int index,
        string option,
        string description,
        TextWriter error,
        out string value)
    {
        if (++index >= args.Count)
        {
            error.WriteLine("awaui: 选项 " + option + " 缺少" + description + "。");
            value = string.Empty;
            return false;
        }
        value = args[index];
        if (string.IsNullOrWhiteSpace(value))
        {
            error.WriteLine("awaui: 选项 " + option + " 缺少" + description + "。");
            return false;
        }
        return true;
    }

    static int RunDev(List<string> args, TextWriter output, TextWriter error)
    {
        string? targetPath = null;
        string? configuration = null;
        string? framework = null;
        string? remoteEndpoint = null;
        string? pairingToken = null;
        bool noRestore = false;
        bool noHotReload = false;
        bool agent = false, agentInput = false, headless = false;
        bool noCheck = false;
        bool nonInteractive = false;
        bool verbose = false;
        bool endOfOptions = false;
        var applicationArguments = new List<string>();

        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (!endOfOptions && arg == "--")
            {
                endOfOptions = true;
                continue;
            }
            if (endOfOptions)
            {
                applicationArguments.Add(arg);
                continue;
            }
            if (arg.Length > 1 && arg[0] == '-')
            {
                switch (arg)
                {
                    case "-h":
                    case "--help":
                        output.Write(DevHelp);
                        return ExitSuccess;
                    case "-c":
                    case "--configuration":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少配置名。");
                            return ExitFailure;
                        }
                        configuration = args[i];
                        break;
                    case "-f":
                    case "--framework":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 " + arg + " 缺少目标框架。");
                            return ExitFailure;
                        }
                        framework = args[i];
                        break;
                    case "--no-restore":
                        noRestore = true;
                        break;
                    case "--no-hot-reload":
                        noHotReload = true;
                        break;
                    case "--no-check":
                        noCheck = true;
                        break;
                    case "--allow-input":
                        agentInput = true;
                        break;
                    case "--agent":
                        agent = true;
                        break;
                    case "--headless":
                        headless = true;
                        break;
                    case "--remote":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 --remote 缺少 WebSocket 地址（如 ws://127.0.0.1:9230/devtools）。");
                            return ExitFailure;
                        }
                        remoteEndpoint = args[i];
                        break;
                    case "--pairing-token":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui: 选项 --pairing-token 缺少令牌值。");
                            return ExitFailure;
                        }
                        pairingToken = args[i];
                        break;
                    case "--non-interactive":
                        nonInteractive = true;
                        break;
                    case "--verbose":
                        verbose = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(DevHelp);
                        return ExitFailure;
                }
                continue;
            }

            if (targetPath is not null)
            {
                error.WriteLine("awaui: dev 只接受一个项目文件或目录，多余参数 '" + arg + "'。");
                error.Write(DevHelp);
                return ExitFailure;
            }
            targetPath = arg;
        }

        return new DevCommand().Execute(
            new DevOptions(
                targetPath ?? Environment.CurrentDirectory,
                configuration,
                framework,
                noRestore,
                noHotReload,
                noCheck,
                nonInteractive,
                verbose,
                applicationArguments)
                {
                    Agent = agent,
                    AllowInput = agentInput,
                    Headless = headless,
                    RemoteEndpoint = remoteEndpoint,
                    PairingToken = pairingToken,
                },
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
        "  init      初始化 AwAUI 项目配置（awaui.json）与默认样式\n" +
        "  add       安装 Shadcn/AwAUI 组件到项目目录\n" +
        "  diff      对比本地组件与目录/注册表版本的差异\n" +
        "  build     执行 .awaui + CSS 检查并运行 dotnet build\n" +
        "  dev       启动热重载开发循环（别名 watch）\n" +
        "  package   发布并打包桌面应用（macOS .app / Linux AppDir / Windows 安装脚本）\n" +
        "  update    更新 awaui 命令行工具本身\n" +
        "  debug     检查本地应用并验证热更新（dev --agent）\n" +
        "  agent     为 Codex 或 Claude Code 安装项目调试 Skill\n" +
        "  compile   把 .awaui 编译为 C#（默认写到标准输出）\n" +
        "  format    格式化 .awaui（--check 只检查）\n" +
        "  check     检查 .awaui 的诊断\n" +
        "  new       从模板创建新项目\n" +
        "  mobile    iOS / Android 移动端脚手架、构建发布与环境诊断\n" +
        "  harmony   HarmonyOS NEXT 脚手架、HAP 签名、NativeAOT 构建与环境诊断\n" +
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
        "用法: awaui format [选项] [文件或目录...]\n" +
        "\n" +
        "按规范格式化 .awaui（不传路径时默认格式化当前目录，自动跳过 bin / obj / .git / node_modules）。语法错误时不改写文件。\n" +
        "\n" +
        "选项:\n" +
        "  --check             只检查：有文件未格式化时退出码为 2\n" +
        "  --indent-size <数>  每级缩进空格数（默认 4）\n" +
        "  --use-tabs          使用制表符 \\t 缩进\n" +
        "  -h, --help          显示帮助\n";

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
        "从模板创建项目。默认模板为 awaui-app（桌面，默认使用推荐组件库 AwA.Arc）；跨端多端模板为 awaui-cross。\n" +
        "\n" +
        "选项:\n" +
        "  -i, --interactive          启动交互式项目创建向导\n" +
        "  -l, --list                 列出所有可用模板\n" +
        "  -o, --output <目录>        输出目录（默认当前目录）\n" +
        "  -t, --template <名称>      模板的 shortName（默认 awaui-app；也可用 awaui-arc / awaui-cross / awaui-netwasm-app 等）\n" +
        "      --templates <目录>     模板根目录（默认从仓库结构自动查找）\n" +
        "      --platforms <列表>     多端模板目标平台，逗号分隔：desktop,browser,netwasm,ios,android,harmony 或 all\n" +
        "      --desktop/--no-desktop 开关桌面端头项目\n" +
        "      --browser/--no-browser 开关 WebAssembly 浏览器端头项目（Mono WASM）\n" +
        "      --netwasm/--no-netwasm 开关 NetWasm 独立 AOT 浏览器端头项目（net10.0-netwasm）\n" +
        "      --ios/--no-ios         开关 iOS 端头项目\n" +
        "      --android/--no-android 开关 Android 端头项目\n" +
        "      --android-tv/--no-android-tv 启用 Android TV Leanback 启动器与 TV Banner 配置\n" +
        "      --harmony/--no-harmony 开关 HarmonyOS NEXT 端头项目\n" +
        "      --ui <arc|shadcn|fluent> 选择 UI 组件栈（默认 arc，即推荐的 AwA.Arc）\n" +
        "      --mvvm/--no-mvvm       开关 AwAUI.Mvvm 视图模型脚手架\n" +
        "      --tests/--no-tests     开关 AwAUI.Headless 单元测试项目\n" +
        "      --devtools/--no-devtools 开关 DevTools（Debug 构建：桌面面板窗口，浏览器 / 移动端内嵌面板与远程检查）\n" +
        "      --framework <TFM>      目标框架（net10.0 | net11.0）\n" +
        "      --ios-version <版本>   显式指定 iOS 平台版本号（留空默认随框架：net10.0→26.0，net11.0→27.2）\n" +
        "      --bundle-id <标识>     移动端 / 鸿蒙应用包标识（如 com.example.myapp）\n" +
        "  -f, --force                目标目录非空时覆盖同名文件\n" +
        "  -h, --help                 显示帮助\n";

    const string InitHelp =
        "用法: awaui init [选项] [目录]\n" +
        "\n" +
        "初始化 AwAUI 项目配置（awaui.json）与默认样式、组件目录。\n" +
        "\n" +
        "选项:\n" +
        "  -d, --dir <目录>        目标项目目录（默认当前目录）\n" +
        "      --style <样式>      主题样式（默认 new-york）\n" +
        "      --css <文件>        Tailwind CSS 入口路径（默认 Styles/app.css）\n" +
        "      --components <目录> 组件输出目录（默认 Components/Ui）\n" +
        "      --registry <来源>   默认组件注册表（默认 builtin）\n" +
        "  -f, --force             覆盖已存在的 awaui.json 与样式入口\n" +
        "  -y, --yes               使用默认配置，不交互确认\n" +
        "  -h, --help              显示帮助\n";

    const string AddHelp =
        "用法: awaui add [选项] [组件...]\n" +
        "\n" +
        "安装 Shadcn/AwAUI 组件到项目的组件目录。\n" +
        "\n" +
        "选项:\n" +
        "  -d, --dir <目录>        项目目录（默认当前目录，用于读取 awaui.json）\n" +
        "  -o, --out <目录>        覆盖组件输出目录\n" +
        "      --registry <路径>   本地注册表 JSON 文件或 URL\n" +
        "  -l, --list              列出目录中的所有可用组件\n" +
        "  -a, --all               安装全部可用组件\n" +
        "      --overwrite         覆盖已存在的组件文件\n" +
        "  -h, --help              显示帮助\n";

    const string DiffHelp =
        "用法: awaui diff [选项] [组件...]\n" +
        "\n" +
        "比较本地组件文件与目录/注册表版本；存在差异时返回 1，一致时返回 0。\n" +
        "\n" +
        "选项:\n" +
        "  -d, --dir <目录>        项目目录（默认当前目录）\n" +
        "  -o, --out <目录>        覆盖组件目录\n" +
        "      --registry <路径>   本地注册表 JSON 文件或 URL\n" +
        "  -h, --help              显示帮助\n";

    const string UpdateHelp =
        "用法: awaui update [选项]\n" +
        "\n" +
        "更新 awaui 命令行工具本身（NuGet 包 AwAUI.Cli）。默认更新当前用户的全局工具。\n" +
        "Windows 上从已安装的全局工具执行全局更新时，会先在后台调度更新，当前进程退出后才开始替换文件。\n" +
        "\n" +
        "选项:\n" +
        "  -g, --global                 更新当前用户的全局工具（默认）\n" +
        "      --local                  更新本地工具清单中的工具\n" +
        "      --tool-path <目录>       更新指定工具目录中的工具\n" +
        "      --tool-manifest <文件>   使用指定本地工具清单（隐含本地范围）\n" +
        "      --version <版本>         更新到指定版本\n" +
        "      --prerelease             允许预发布版本\n" +
        "      --allow-downgrade        允许降级到较低版本\n" +
        "      --framework <TFM>        指定工具目标框架\n" +
        "      --source <源>            替换全部 NuGet 源（可重复）\n" +
        "      --add-source <源>        添加 NuGet 源（可重复）\n" +
        "      --configfile <文件>      使用指定 NuGet 配置文件\n" +
        "      --disable-parallel       禁用并行还原\n" +
        "      --ignore-failed-sources  把失败的 NuGet 源视为警告\n" +
        "      --no-http-cache          禁用包与 HTTP 请求缓存\n" +
        "      --interactive            允许认证等交互式输入\n" +
        "  -v, --verbosity <级别>       dotnet 输出详细级别（q/m/n/d/diag）\n" +
        "  -h, --help                   显示帮助\n" +
        "\n" +
        "示例:\n" +
        "  awaui update\n" +
        "  awaui update --version 0.2.19\n" +
        "  awaui update --prerelease --no-http-cache\n";

    const string BuildHelp =
        "用法: awaui build [选项] [项目或目录]\n" +
        "\n" +
        "先执行 .awaui 与 CSS 检查，再调用 dotnet build。\n" +
        "\n" +
        "选项:\n" +
        "  -c, --configuration <配置>  传递给 dotnet build 的生成配置（如 Debug/Release）\n" +
        "      --no-restore            传递给 dotnet build，跳过还原\n" +
        "      --check-only            只执行 .awaui 与 CSS 检查，不运行 dotnet build\n" +
        "  -h, --help                  显示帮助\n";

    const string DevHelp =
        "用法: awaui dev [选项] [项目或目录] [-- 应用参数...]\n" +
        "     awaui watch [选项] [项目或目录] [-- 应用参数...]\n" +
        "\n" +
        "启动热重载开发循环：先检查 .awaui 与 CSS，然后用 dotnet watch 运行应用。\n" +
        ".awaui/.css/.cs 变化会触发增量编译；支持的变更热替换到运行中的应用，不支持的变更自动重启。\n" +
        "\n" +
        "选项:\n" +
        "  -c, --configuration <配置>  生成配置（如 Debug/Release）\n" +
        "  -f, --framework <框架>      目标框架（多目标项目必填其一）\n" +
        "      --no-restore            跳过 NuGet 还原\n" +
        "      --no-hot-reload         禁用 .NET Hot Reload（变化时重建并重启）\n" +
        "      --no-check              跳过启动前 .awaui 与 CSS 预检查\n" +
        "      --non-interactive       以非交互模式运行 dotnet watch\n" +
        "      --agent                 允许本机当前用户通过 awaui debug 只读调试\n" +
        "      --allow-input           与 --agent 一起显式允许本地测试操作回放与交互\n" +
        "      --headless              以无窗口离屏 + 软件渲染运行（无需 X11/Wayland/桌面环境）\n" +
        "      --remote <WS_URL>       连接远程 UseRemoteDevTools() 端点推送热重载补丁（如 Android + adb forward）\n" +
        "      --pairing-token <令牌>  与 --remote 一起传入远程 DevTools 配对令牌\n" +
        "      --verbose               打开 dotnet watch 详细输出\n" +
        "  -h, --help                  显示帮助\n" +
        "\n" +
        "示例:\n" +
        "  awaui dev samples/TodoApp\n" +
        "  awaui watch samples/HelloWorld -- --software\n" +
        "  awaui dev MyAndroidApp --remote ws://127.0.0.1:9230/devtools\n";

}
