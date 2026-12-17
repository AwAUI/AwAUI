using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AwAUI.Cli;

/// <summary><c>awaui mobile new</c> 的选项。</summary>
public sealed class MobileNewOptions
{
    public MobileNewOptions(
        string name,
        string platform,
        string outputDirectory,
        string? bundleId,
        string? templateRoot,
        bool force)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Platform = platform ?? throw new ArgumentNullException(nameof(platform));
        OutputDirectory = outputDirectory ?? throw new ArgumentNullException(nameof(outputDirectory));
        BundleId = bundleId;
        TemplateRoot = templateRoot;
        Force = force;
    }

    public string Name { get; }
    public string Platform { get; }
    public string OutputDirectory { get; }
    public string? BundleId { get; }
    public string? TemplateRoot { get; }
    public bool Force { get; }
}

/// <summary><c>awaui mobile build</c> 的选项。</summary>
public sealed class MobileBuildOptions
{
    public MobileBuildOptions(
        string targetPath,
        string? platform,
        string configuration,
        string? rid,
        bool simulator,
        bool publish,
        bool dryRun)
    {
        TargetPath = targetPath ?? throw new ArgumentNullException(nameof(targetPath));
        Platform = platform;
        Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        Rid = rid;
        Simulator = simulator;
        Publish = publish;
        DryRun = dryRun;
    }

    public string TargetPath { get; }
    public string? Platform { get; }
    public string Configuration { get; }
    public string? Rid { get; }
    public bool Simulator { get; }
    public bool Publish { get; }
    public bool DryRun { get; }
}

/// <summary>
/// <c>awaui mobile</c>：iOS / Android 移动端脚手架、构建发布与工具链诊断。
/// </summary>
public sealed class MobileCommand
{
    const string IosTemplateShortName = "awaui-ios-app";
    const string AndroidTemplateShortName = "awaui-android-app";
    const string DefaultIosBundleIdToken = "com.example.awauiiosapp";
    const string DefaultAndroidBundleIdToken = "com.example.awauiandroidapp";
    const string DefaultIosTfm = "net10.0-ios26.0";
    const string DefaultAndroidTfm = "net10.0-android";
    const string DefaultIosDeviceRid = "ios-arm64";
    const string DefaultIosSimulatorRid = "iossimulator-arm64";
    const string DefaultAndroidRid = "android-arm64";
    const string DefaultConfiguration = "Release";
    const string DefaultNewPlatform = "all";

    static readonly string[] s_inheritedBuildVariables =
    {
        "MSBUILDENSURESTDOUTFORTASKPROCESSES",
        "MSBUILDUSESERVER",
        "MSBuildExtensionsPath",
        "MSBuildSDKsPath",
        "MSBUILD_EXE_PATH",
        "MSBuildLoadMicrosoftTargetsReadOnly",
        "MSBUILD_NOLOGO",
    };

    static readonly Regex s_applicationIdRegex = new(
        "<ApplicationId>[^<]*</ApplicationId>",
        RegexOptions.CultureInvariant);

    static readonly Regex s_plistBundleIdRegex = new(
        "(<key>CFBundleIdentifier</key>\\s*<string>)[^<]*(</string>)",
        RegexOptions.CultureInvariant);

    static readonly Regex s_manifestPackageRegex = new(
        "(\\bpackage\\s*=\\s*\")[^\"]*(\")",
        RegexOptions.CultureInvariant);

    readonly record struct BuildTarget(string Platform, string CsprojPath, string Framework, string Rid);

    // ================================================================ 入口分派

    public int Execute(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args is null) throw new ArgumentNullException(nameof(args));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        if (args.Count == 0)
        {
            output.Write(HelpText);
            return CliApplication.ExitSuccess;
        }

        var subArgs = new List<string>(Math.Max(0, args.Count - 1));
        for (int i = 1; i < args.Count; i++)
            subArgs.Add(args[i]);

        switch (args[0])
        {
            case "-h":
            case "--help":
            case "help":
                output.Write(HelpText);
                return CliApplication.ExitSuccess;
            case "new":
                return RunNew(subArgs, output, error);
            case "build":
                return RunBuild(subArgs, output, error);
            case "doctor":
                return RunDoctor(subArgs, output, error);
            default:
                error.WriteLine("awaui mobile: 未知子命令 '" + args[0] + "'。");
                error.Write(HelpText);
                return CliApplication.ExitFailure;
        }
    }

    // ================================================================ mobile new

    int RunNew(List<string> args, TextWriter output, TextWriter error)
    {
        string? name = null;
        string platform = DefaultNewPlatform;
        string? outputDirectory = null;
        string? bundleId = null;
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
                        return CliApplication.ExitSuccess;
                    case "-p":
                    case "--platform":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui mobile new: 选项 " + arg + " 缺少平台名（ios | android | all）。");
                            return CliApplication.ExitFailure;
                        }
                        platform = args[i];
                        break;
                    case "--bundle-id":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui mobile new: 选项 --bundle-id 缺少包名。");
                            return CliApplication.ExitFailure;
                        }
                        bundleId = args[i];
                        break;
                    case "-o":
                    case "--output":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui mobile new: 选项 " + arg + " 缺少目录。");
                            return CliApplication.ExitFailure;
                        }
                        outputDirectory = args[i];
                        break;
                    case "--templates":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui mobile new: 选项 --templates 缺少模板目录。");
                            return CliApplication.ExitFailure;
                        }
                        templateRoot = args[i];
                        break;
                    case "-f":
                    case "--force":
                        force = true;
                        break;
                    default:
                        error.WriteLine("awaui mobile new: 未知选项 '" + arg + "'。");
                        error.Write(NewHelp);
                        return CliApplication.ExitFailure;
                }
                continue;
            }

            if (name is not null)
            {
                error.WriteLine("awaui mobile new: 只接受一个项目名，多余参数 '" + arg + "'。");
                error.Write(NewHelp);
                return CliApplication.ExitFailure;
            }
            name = arg;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            error.WriteLine("awaui mobile new: 需要项目名。");
            error.Write(NewHelp);
            return CliApplication.ExitFailure;
        }

        return ExecuteNew(
            new MobileNewOptions(
                name!,
                platform,
                outputDirectory ?? Environment.CurrentDirectory,
                bundleId,
                templateRoot,
                force),
            output,
            error);
    }

    public int ExecuteNew(MobileNewOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        if (!TryNormalizePlatform(options.Platform, out string platform))
        {
            error.WriteLine("awaui mobile new: 不支持的 --platform '" + options.Platform + "'，仅支持 ios | android | all。");
            return CliApplication.ExitFailure;
        }

        if (!NewProjectCommand.IsValidProjectName(options.Name))
        {
            error.WriteLine("awaui mobile new: 项目名 '" + options.Name +
                "' 不是合法的 C# 标识符（字母或下划线开头，之后只能是字母、数字、下划线，且不能是 C# 关键字）。");
            return CliApplication.ExitFailure;
        }

        string effectiveBundleId = string.IsNullOrWhiteSpace(options.BundleId)
            ? "com.example." + options.Name.ToLowerInvariant()
            : options.BundleId!.Trim();

        bool allowHyphen = platform == "ios";
        if (!IsValidBundleId(effectiveBundleId, allowHyphen))
        {
            error.WriteLine("awaui mobile new: 无效的 --bundle-id '" + effectiveBundleId + "'（示例: com.example.myapp）。");
            return CliApplication.ExitFailure;
        }

        string? root = options.TemplateRoot;
        if (root is null)
        {
            root = TemplateCatalog.FindDefaultRoot(AppContext.BaseDirectory, Environment.CurrentDirectory);
            if (root is null)
            {
                error.WriteLine("awaui mobile new: 找不到模板目录；请用 --templates 指定。");
                return CliApplication.ExitFailure;
            }
        }

        IReadOnlyList<ProjectTemplate> templates;
        try
        {
            templates = TemplateCatalog.Load(root);
        }
        catch (Exception ex) when (ex is TemplateException || ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui mobile new: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        string projectDir = Path.GetFullPath(Path.Combine(options.OutputDirectory, options.Name));

        if (platform == "ios")
        {
            int exit = ScaffoldSinglePlatform(
                templates, IosTemplateShortName, options.Name, projectDir, options.Force, output, error);
            if (exit != CliApplication.ExitSuccess)
                return exit;

            if (!TryPatchIosProject(projectDir, options.Name, effectiveBundleId, error))
                return CliApplication.ExitFailure;
        }
        else if (platform == "android")
        {
            int exit = ScaffoldSinglePlatform(
                templates, AndroidTemplateShortName, options.Name, projectDir, options.Force, output, error);
            if (exit != CliApplication.ExitSuccess)
                return exit;

            if (!TryPatchAndroidProject(projectDir, options.Name, effectiveBundleId, error))
                return CliApplication.ExitFailure;
        }
        else
        {
            ProjectTemplate? iosTemplate = TemplateCatalog.Find(templates, IosTemplateShortName);
            ProjectTemplate? androidTemplate = TemplateCatalog.Find(templates, AndroidTemplateShortName);
            if (iosTemplate is null || androidTemplate is null)
            {
                error.WriteLine("awaui mobile new: 模板目录缺少 awaui-ios-app 或 awaui-android-app。");
                return CliApplication.ExitFailure;
            }

            if (Directory.Exists(projectDir) && NewProjectCommand.HasEntries(projectDir) && !options.Force)
            {
                error.WriteLine("awaui mobile new: 目标目录非空 '" + projectDir + "'；使用 --force 覆盖同名文件。");
                return CliApplication.ExitFailure;
            }

            string iosDir = Path.Combine(projectDir, "iOS");
            string androidDir = Path.Combine(projectDir, "Android");

            try
            {
                NewProjectCommand.CopyTemplate(iosTemplate, options.Name, iosDir);
                NewProjectCommand.CopyTemplate(androidTemplate, options.Name, androidDir);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
            {
                error.WriteLine("awaui mobile new: 生成项目失败: " + ex.Message);
                return CliApplication.ExitFailure;
            }

            if (!TryPatchIosProject(iosDir, options.Name, effectiveBundleId, error) ||
                !TryPatchAndroidProject(androidDir, options.Name, effectiveBundleId, error))
            {
                return CliApplication.ExitFailure;
            }

            output.WriteLine("已创建移动项目: " + projectDir);
            output.WriteLine("  iOS:     " + iosDir);
            output.WriteLine("  Android: " + androidDir);
        }

        output.WriteLine("  Platform: " + platform);
        output.WriteLine("  BundleId: " + effectiveBundleId);
        output.WriteLine();
        output.WriteLine("下一步:");
        output.WriteLine("  cd " + projectDir);
        output.WriteLine("  awaui mobile doctor");
        if (platform == "ios")
            output.WriteLine("  awaui mobile build --platform ios --simulator");
        else if (platform == "android")
            output.WriteLine("  awaui mobile build --platform android");
        else
            output.WriteLine("  awaui mobile build --platform all --simulator");

        return CliApplication.ExitSuccess;
    }

    static int ScaffoldSinglePlatform(
        IReadOnlyList<ProjectTemplate> templates,
        string templateShortName,
        string name,
        string destination,
        bool force,
        TextWriter output,
        TextWriter error)
    {
        ProjectTemplate? template = TemplateCatalog.Find(templates, templateShortName);
        if (template is null)
        {
            error.WriteLine("awaui mobile new: 找不到模板 '" + templateShortName + "'。");
            return CliApplication.ExitFailure;
        }

        if (Directory.Exists(destination) && NewProjectCommand.HasEntries(destination) && !force)
        {
            error.WriteLine("awaui mobile new: 目标目录非空 '" + destination + "'；使用 --force 覆盖同名文件。");
            return CliApplication.ExitFailure;
        }

        try
        {
            NewProjectCommand.CopyTemplate(template, name, destination);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
        {
            error.WriteLine("awaui mobile new: 生成项目失败: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        output.WriteLine("已创建项目: " + destination);
        return CliApplication.ExitSuccess;
    }

    static bool TryPatchIosProject(string iosDir, string name, string bundleId, TextWriter error)
    {
        string csprojPath = Path.Combine(iosDir, name + ".csproj");
        string plistPath = Path.Combine(iosDir, "Info.plist");
        string readmePath = Path.Combine(iosDir, "README.md");

        try
        {
            if (File.Exists(csprojPath))
            {
                string csproj = File.ReadAllText(csprojPath);
                File.WriteAllText(csprojPath, PatchApplicationId(csproj, bundleId));
            }
            if (File.Exists(plistPath))
            {
                string plist = File.ReadAllText(plistPath);
                File.WriteAllText(plistPath, PatchInfoPlistBundleId(plist, bundleId));
            }
            if (File.Exists(readmePath))
            {
                string readme = File.ReadAllText(readmePath);
                File.WriteAllText(readmePath, readme.Replace(DefaultIosBundleIdToken, bundleId, StringComparison.Ordinal));
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui mobile new: 更新 iOS 项目配置失败: " + ex.Message);
            return false;
        }
    }

    static bool TryPatchAndroidProject(string androidDir, string name, string bundleId, TextWriter error)
    {
        string csprojPath = Path.Combine(androidDir, name + ".csproj");
        string manifestPath = Path.Combine(androidDir, "AndroidManifest.xml");
        string readmePath = Path.Combine(androidDir, "README.md");

        try
        {
            if (File.Exists(csprojPath))
            {
                string csproj = File.ReadAllText(csprojPath);
                File.WriteAllText(csprojPath, PatchApplicationId(csproj, bundleId));
            }
            if (File.Exists(manifestPath))
            {
                string manifest = File.ReadAllText(manifestPath);
                File.WriteAllText(manifestPath, PatchAndroidManifestPackage(manifest, bundleId));
            }
            if (File.Exists(readmePath))
            {
                string readme = File.ReadAllText(readmePath);
                File.WriteAllText(readmePath, readme.Replace(DefaultAndroidBundleIdToken, bundleId, StringComparison.Ordinal));
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui mobile new: 更新 Android 项目配置失败: " + ex.Message);
            return false;
        }
    }

    // ================================================================ mobile build

    int RunBuild(List<string> args, TextWriter output, TextWriter error)
    {
        string? targetPath = null;
        string? platform = null;
        string configuration = DefaultConfiguration;
        string? rid = null;
        bool simulator = false;
        bool publish = false;
        bool dryRun = false;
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
                        return CliApplication.ExitSuccess;
                    case "-p":
                    case "--platform":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui mobile build: 选项 " + arg + " 缺少平台名（ios | android | all）。");
                            return CliApplication.ExitFailure;
                        }
                        platform = args[i];
                        break;
                    case "-c":
                    case "--configuration":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui mobile build: 选项 " + arg + " 缺少配置名（Release | Debug）。");
                            return CliApplication.ExitFailure;
                        }
                        configuration = args[i];
                        break;
                    case "-r":
                    case "--rid":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui mobile build: 选项 " + arg + " 缺少 RuntimeIdentifier。");
                            return CliApplication.ExitFailure;
                        }
                        rid = args[i];
                        break;
                    case "--simulator":
                        simulator = true;
                        break;
                    case "--publish":
                        publish = true;
                        break;
                    case "--dry-run":
                        dryRun = true;
                        break;
                    default:
                        error.WriteLine("awaui mobile build: 未知选项 '" + arg + "'。");
                        error.Write(BuildHelp);
                        return CliApplication.ExitFailure;
                }
                continue;
            }

            if (targetPath is not null)
            {
                error.WriteLine("awaui mobile build: 只接受一个项目文件或目录，多余参数 '" + arg + "'。");
                error.Write(BuildHelp);
                return CliApplication.ExitFailure;
            }
            targetPath = arg;
        }

        return ExecuteBuild(
            new MobileBuildOptions(
                targetPath ?? Environment.CurrentDirectory,
                platform,
                configuration,
                rid,
                simulator,
                publish,
                dryRun),
            output,
            error);
    }

    public int ExecuteBuild(MobileBuildOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        string fullTarget;
        try
        {
            fullTarget = Path.GetFullPath(options.TargetPath);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error.WriteLine("awaui mobile build: 无效的路径 '" + options.TargetPath + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        bool isFile = File.Exists(fullTarget);
        bool isDirectory = Directory.Exists(fullTarget);
        if (!isFile && !isDirectory)
        {
            error.WriteLine("awaui mobile build: 路径不存在 '" + fullTarget + "'。");
            return CliApplication.ExitFailure;
        }

        if (!TryNormalizeConfiguration(options.Configuration, out string configuration))
        {
            error.WriteLine("awaui mobile build: 不支持的 --configuration '" + options.Configuration + "'，仅支持 Release | Debug。");
            return CliApplication.ExitFailure;
        }

        string effectivePlatform;
        if (!string.IsNullOrWhiteSpace(options.Platform))
        {
            if (!TryNormalizePlatform(options.Platform!, out effectivePlatform))
            {
                error.WriteLine("awaui mobile build: 不支持的 --platform '" + options.Platform + "'，仅支持 ios | android | all。");
                return CliApplication.ExitFailure;
            }
        }
        else if (!TryInferPlatform(fullTarget, isFile, out effectivePlatform))
        {
            error.WriteLine("awaui mobile build: 无法从 '" + fullTarget + "' 自动识别目标平台；请指定 --platform ios|android|all。");
            return CliApplication.ExitFailure;
        }

        if (effectivePlatform == "all" && !string.IsNullOrWhiteSpace(options.Rid))
        {
            error.WriteLine("awaui mobile build: --platform all 不能同时指定单个 --rid；请分别指定 --platform ios 或 --platform android。");
            return CliApplication.ExitFailure;
        }

        var targets = new List<BuildTarget>(2);
        if (effectivePlatform == "ios" || effectivePlatform == "all")
        {
            string? iosCsproj = ResolvePlatformProject(fullTarget, isFile, isIos: true);
            if (iosCsproj is null)
            {
                error.WriteLine("awaui mobile build: 在 '" + fullTarget + "' 下找不到 iOS .csproj 文件（期望路径或 iOS/ 子目录）。");
                return CliApplication.ExitFailure;
            }

            string tfm = DetectTargetFramework(iosCsproj, isIos: true);
            string rid = !string.IsNullOrWhiteSpace(options.Rid)
                ? options.Rid!.Trim()
                : (options.Simulator ? DefaultIosSimulatorRid : DefaultIosDeviceRid);
            targets.Add(new BuildTarget("ios", iosCsproj, tfm, rid));
        }

        if (effectivePlatform == "android" || effectivePlatform == "all")
        {
            string? androidCsproj = ResolvePlatformProject(fullTarget, isFile, isIos: false);
            if (androidCsproj is null)
            {
                error.WriteLine("awaui mobile build: 在 '" + fullTarget + "' 下找不到 Android .csproj 文件（期望路径或 Android/ 子目录）。");
                return CliApplication.ExitFailure;
            }

            string tfm = DetectTargetFramework(androidCsproj, isIos: false);
            string rid = !string.IsNullOrWhiteSpace(options.Rid)
                ? options.Rid!.Trim()
                : DefaultAndroidRid;
            targets.Add(new BuildTarget("android", androidCsproj, tfm, rid));
        }

        string verb = options.Publish ? "publish" : "build";

        if (options.DryRun)
        {
            output.WriteLine("[dry-run] Mobile 构建计划（路径: " + fullTarget + ", 平台: " + effectivePlatform + ", 配置: " + configuration + "）");
        }

        foreach (BuildTarget target in targets)
        {
            List<string> dotnetArgs = BuildDotnetArgs(verb, target.CsprojPath, configuration, target.Framework, target.Rid);
            if (options.DryRun)
            {
                output.WriteLine("  [" + target.Platform + ":" + verb + "] dotnet " + FormatArguments(dotnetArgs));
                continue;
            }

            output.WriteLine("正在执行 " + target.Platform + " " + verb + " (" + target.Framework + " / " + target.Rid + ")...");
            string workingDir = Path.GetDirectoryName(target.CsprojPath) ?? Environment.CurrentDirectory;
            int exitCode = RunExternalProcess("dotnet", dotnetArgs, workingDir, output, error);
            if (exitCode != CliApplication.ExitSuccess)
                return exitCode;
        }

        if (!options.DryRun)
            output.WriteLine("Mobile 构建完成。");

        return CliApplication.ExitSuccess;
    }

    // ================================================================ mobile doctor

    int RunDoctor(List<string> args, TextWriter output, TextWriter error)
    {
        foreach (string arg in args)
        {
            if (arg == "-h" || arg == "--help")
            {
                output.Write(DoctorHelp);
                return CliApplication.ExitSuccess;
            }
            error.WriteLine("awaui mobile doctor: 未知参数 '" + arg + "'。");
            error.Write(DoctorHelp);
            return CliApplication.ExitFailure;
        }

        return ExecuteDoctor(output);
    }

    public int ExecuteDoctor(TextWriter output)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));

        string? dotnetPath = FindExecutableOnPath("dotnet");
        HashSet<string> workloads = dotnetPath is not null ? QueryInstalledWorkloads(dotnetPath) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasIosWorkload = workloads.Contains("ios") || workloads.Contains("maui-ios") || workloads.Contains("maui");
        bool hasAndroidWorkload = workloads.Contains("android") || workloads.Contains("maui-android") || workloads.Contains("maui");

        bool isMac = OperatingSystem.IsMacOS();
        string? xcodePath = isMac ? DiscoverXcodePath() : null;
        string? xcrunPath = isMac ? FindExecutableOnPath("xcrun") : null;
        string? simctlPath = isMac && xcrunPath is not null ? DiscoverSimctlPath(xcrunPath) : null;

        string? javaHome = DiscoverJavaHome();
        string? androidHome = DiscoverAndroidHome();
        string? adbPath = FindAdb(androidHome);
        string? keytoolPath = FindKeytool(javaHome);

        output.WriteLine("AwAUI Mobile 环境诊断 (awaui mobile doctor)");
        output.WriteLine("----------------------------------------------------------------");

        int missing = 0;
        missing += WriteDoctorRow(output, "dotnet SDK", dotnetPath, "安装 .NET 10 SDK 并确保 dotnet 在 PATH 中。");
        missing += WriteDoctorRow(output, "workload ios", hasIosWorkload ? "已安装" : null, "运行 `dotnet workload install ios`。");
        missing += WriteDoctorRow(output, "workload android", hasAndroidWorkload ? "已安装" : null, "运行 `dotnet workload install android`。");

        if (isMac)
        {
            missing += WriteDoctorRow(output, "Xcode", xcodePath, "安装 Xcode 并运行 `sudo xcode-select -s /Applications/Xcode.app/Contents/Developer`。");
            missing += WriteDoctorRow(output, "xcrun", xcrunPath, "安装 Xcode Command Line Tools（`xcode-select --install`）。");
            missing += WriteDoctorRow(output, "simctl", simctlPath, "在 Xcode 中安装 iOS Simulator Runtime。");
        }
        else
        {
            WriteDoctorSkippedRow(output, "Xcode", "仅 macOS 构建 iOS 时需要。");
            WriteDoctorSkippedRow(output, "xcrun", "仅 macOS 构建 iOS 时需要。");
            WriteDoctorSkippedRow(output, "simctl", "仅 macOS 运行 iOS 模拟器时需要。");
        }

        missing += WriteDoctorRow(output, "JAVA_HOME", javaHome, "安装 JDK 17/21 并设置 JAVA_HOME（Android 构建与签名需要）。");
        missing += WriteDoctorRow(output, "ANDROID_HOME", androidHome, "安装 Android SDK 并设置 ANDROID_HOME 或 ANDROID_SDK_ROOT。");
        missing += WriteDoctorRow(output, "adb", adbPath, "安装 Android SDK Platform-Tools 并加入 PATH。");
        missing += WriteDoctorRow(output, "keytool", keytoolPath, "确保 JDK bin 目录在 PATH 中（用于生成发布签名密钥库）。");

        output.WriteLine("----------------------------------------------------------------");
        output.WriteLine(missing == 0
            ? "全部检查项均已就绪。"
            : "发现 " + missing + " 项未就绪；可按上述提示配置后重试。");
        return CliApplication.ExitSuccess;
    }

    // ================================================================ 辅助方法

    static int WriteDoctorRow(TextWriter output, string label, string? value, string hint)
    {
        if (!string.IsNullOrEmpty(value))
        {
            output.WriteLine("  [OK]   " + label.PadRight(20) + " " + value);
            return 0;
        }
        output.WriteLine("  [缺失] " + label.PadRight(20) + " 未找到 — " + hint);
        return 1;
    }

    static void WriteDoctorSkippedRow(TextWriter output, string label, string note)
    {
        output.WriteLine("  [跳过] " + label.PadRight(20) + " " + note);
    }

    static bool TryNormalizePlatform(string raw, out string normalized)
    {
        if (string.Equals(raw, "ios", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "ios";
            return true;
        }
        if (string.Equals(raw, "android", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "android";
            return true;
        }
        if (string.Equals(raw, "all", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "all";
            return true;
        }
        normalized = string.Empty;
        return false;
    }

    static bool TryNormalizeConfiguration(string raw, out string normalized)
    {
        if (string.Equals(raw, "Release", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "Release";
            return true;
        }
        if (string.Equals(raw, "Debug", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "Debug";
            return true;
        }
        normalized = string.Empty;
        return false;
    }

    static bool IsValidBundleId(string bundleId, bool allowHyphen)
    {
        if (string.IsNullOrWhiteSpace(bundleId)) return false;
        string[] parts = bundleId.Split('.');
        if (parts.Length < 2) return false;
        foreach (string part in parts)
        {
            if (part.Length == 0) return false;
            if (!char.IsLetter(part[0])) return false;
            if (allowHyphen && part[part.Length - 1] == '-') return false;
            for (int i = 1; i < part.Length; i++)
            {
                char c = part[i];
                if (char.IsLetterOrDigit(c) || c == '_') continue;
                if (allowHyphen && c == '-') continue;
                return false;
            }
        }
        return true;
    }

    static string PatchApplicationId(string csproj, string bundleId)
    {
        string tag = "<ApplicationId>" + bundleId + "</ApplicationId>";
        if (s_applicationIdRegex.IsMatch(csproj))
            return s_applicationIdRegex.Replace(csproj, tag, 1);
        return csproj.Replace("</PropertyGroup>", "    " + tag + "\n  </PropertyGroup>", StringComparison.Ordinal);
    }

    static string PatchInfoPlistBundleId(string plist, string bundleId)
    {
        if (s_plistBundleIdRegex.IsMatch(plist))
            return s_plistBundleIdRegex.Replace(plist, "$1" + bundleId + "$2", 1);
        return plist;
    }

    static string PatchAndroidManifestPackage(string manifest, string bundleId)
    {
        if (s_manifestPackageRegex.IsMatch(manifest))
            return s_manifestPackageRegex.Replace(manifest, "$1" + bundleId + "$2", 1);
        return manifest;
    }

    static bool TryInferPlatform(string fullTarget, bool isFile, out string platform)
    {
        if (isFile)
        {
            if (fullTarget.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                string text = File.ReadAllText(fullTarget);
                if (ContainsTfmToken(text, "-ios"))
                {
                    platform = "ios";
                    return true;
                }
                if (ContainsTfmToken(text, "-android"))
                {
                    platform = "android";
                    return true;
                }
            }
            platform = string.Empty;
            return false;
        }

        bool hasIos = ResolvePlatformProject(fullTarget, isFile: false, isIos: true) is not null;
        bool hasAndroid = ResolvePlatformProject(fullTarget, isFile: false, isIos: false) is not null;
        if (hasIos && hasAndroid)
        {
            platform = "all";
            return true;
        }
        if (hasIos)
        {
            platform = "ios";
            return true;
        }
        if (hasAndroid)
        {
            platform = "android";
            return true;
        }

        platform = string.Empty;
        return false;
    }

    static string? ResolvePlatformProject(string fullTarget, bool isFile, bool isIos)
    {
        string suffix = isIos ? "-ios" : "-android";
        if (isFile)
            return fullTarget.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? fullTarget : null;

        string subDirName = isIos ? "iOS" : "Android";
        string subDir = Path.Combine(fullTarget, subDirName);
        if (Directory.Exists(subDir))
        {
            string? fromSubDir = FindMatchingCsproj(subDir, suffix, fallbackToAny: true);
            if (fromSubDir is not null)
                return fromSubDir;
        }

        return FindMatchingCsproj(fullTarget, suffix, fallbackToAny: false);
    }

    static string? FindMatchingCsproj(string directory, string tfmSuffix, bool fallbackToAny)
    {
        string[] files = Directory.GetFiles(directory, "*.csproj", SearchOption.TopDirectoryOnly);
        if (files.Length == 0) return null;
        Array.Sort(files, StringComparer.Ordinal);

        foreach (string file in files)
        {
            try
            {
                if (ContainsTfmToken(File.ReadAllText(file), tfmSuffix))
                    return file;
            }
            catch (IOException)
            {
            }
        }

        return fallbackToAny ? files[0] : null;
    }

    static bool ContainsTfmToken(string csprojText, string tfmSuffix)
    {
        string? tfm = TryReadMsBuildProperty(csprojText, "TargetFramework");
        if (tfm is not null && tfm.Contains(tfmSuffix, StringComparison.OrdinalIgnoreCase))
            return true;

        string? tfms = TryReadMsBuildProperty(csprojText, "TargetFrameworks");
        if (tfms is not null)
        {
            foreach (string part in tfms.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Trim().Contains(tfmSuffix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    static string DetectTargetFramework(string csprojPath, bool isIos)
    {
        string suffix = isIos ? "-ios" : "-android";
        string fallback = isIos ? DefaultIosTfm : DefaultAndroidTfm;
        try
        {
            string text = File.ReadAllText(csprojPath);
            string? single = TryReadMsBuildProperty(text, "TargetFramework");
            if (single is not null && single.Contains(suffix, StringComparison.OrdinalIgnoreCase))
                return single;

            string? multi = TryReadMsBuildProperty(text, "TargetFrameworks");
            if (multi is not null)
            {
                foreach (string part in multi.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = part.Trim();
                    if (trimmed.Contains(suffix, StringComparison.OrdinalIgnoreCase))
                        return trimmed;
                }
            }
        }
        catch (IOException)
        {
        }
        return fallback;
    }

    static string? TryReadMsBuildProperty(string csprojText, string propertyName)
    {
        Match match = Regex.Match(
            csprojText,
            "<" + Regex.Escape(propertyName) + ">\\s*([^<]+?)\\s*</" + Regex.Escape(propertyName) + ">",
            RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    static List<string> BuildDotnetArgs(string verb, string csprojPath, string configuration, string framework, string rid) =>
        new()
        {
            verb,
            csprojPath,
            "-c", configuration,
            "-f", framework,
            "-r", rid,
        };

    static string FormatArguments(IEnumerable<string> args)
    {
        var sb = new StringBuilder();
        bool first = true;
        foreach (string arg in args)
        {
            if (!first) sb.Append(' ');
            first = false;
            if (arg.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0)
                sb.Append('"').Append(arg.Replace("\"", "\\\"")).Append('"');
            else
                sb.Append(arg);
        }
        return sb.ToString();
    }

    static int RunExternalProcess(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TextWriter output,
        TextWriter error)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (string arg in arguments)
            startInfo.ArgumentList.Add(arg);

        var env = startInfo.Environment;
        env["DOTNET_NOLOGO"] = "1";
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        env["UseSharedCompilation"] = "false";
        foreach (string name in s_inheritedBuildVariables)
            env.Remove(name);

        var writerGate = new object();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (writerGate) output.WriteLine(e.Data);
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                lock (writerGate) error.WriteLine(e.Data);
            }
        };

        try
        {
            if (!process.Start())
            {
                error.WriteLine("awaui mobile: 无法启动 '" + fileName + "'。");
                return CliApplication.ExitFailure;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui mobile: 无法启动 '" + fileName + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        return process.ExitCode == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
    }

    // ================================================================ 环境探测（doctor）

    internal static HashSet<string> ParseInstalledWorkloads(string workloadListOutput)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(workloadListOutput))
            return result;

        bool inTable = false;
        using var reader = new StringReader(workloadListOutput);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (!inTable)
            {
                if (trimmed.Length >= 4 && IsAllDashes(trimmed))
                    inTable = true;
                continue;
            }

            if (trimmed.Length == 0)
                break;

            int sep = trimmed.IndexOfAny(new[] { ' ', '\t' });
            string id = sep > 0 ? trimmed.Substring(0, sep) : trimmed;
            if (id.Length > 0)
                result.Add(id);
        }

        return result;
    }

    static bool IsAllDashes(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '-') return false;
        }
        return true;
    }

    static HashSet<string> QueryInstalledWorkloads(string dotnetPath)
    {
        string? output = TryCaptureProcessOutput(dotnetPath, new[] { "workload", "list" }, timeoutMs: 10000);
        return output is not null ? ParseInstalledWorkloads(output) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    static string? TryCaptureProcessOutput(string fileName, IReadOnlyList<string> args, int timeoutMs)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            process.StandardInput.Close();
            string stdout = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return null;
            }
            return process.ExitCode == 0 ? stdout : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is IOException)
        {
            return null;
        }
    }

    static string ExecutableName(string baseName) => OperatingSystem.IsWindows() ? baseName + ".exe" : baseName;

    static string? FindExecutableOnPath(string name)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv)) return null;

        string[] candidates = OperatingSystem.IsWindows()
            ? new[] { name + ".exe", name + ".cmd", name + ".bat", name }
            : new[] { name };

        foreach (string dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string candidate in candidates)
            {
                try
                {
                    string full = Path.Combine(dir.Trim(), candidate);
                    if (File.Exists(full)) return full;
                }
                catch (ArgumentException)
                {
                }
            }
        }
        return null;
    }

    static string? DiscoverXcodePath()
    {
        string? xcodeSelect = FindExecutableOnPath("xcode-select");
        if (xcodeSelect is not null)
        {
            string? devDir = TryCaptureProcessOutput(xcodeSelect, new[] { "-p" }, timeoutMs: 5000)?.Trim();
            if (!string.IsNullOrWhiteSpace(devDir) && Directory.Exists(devDir))
                return devDir;
        }
        if (Directory.Exists("/Applications/Xcode.app/Contents/Developer"))
            return "/Applications/Xcode.app/Contents/Developer";
        return null;
    }

    static string? DiscoverSimctlPath(string xcrunPath)
    {
        string? simctl = TryCaptureProcessOutput(xcrunPath, new[] { "--find", "simctl" }, timeoutMs: 5000)?.Trim();
        return !string.IsNullOrWhiteSpace(simctl) && File.Exists(simctl) ? simctl : null;
    }

    static string? DiscoverJavaHome()
    {
        string? javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome) && Directory.Exists(javaHome))
            return javaHome;

        if (OperatingSystem.IsMacOS())
        {
            string? detected = TryCaptureProcessOutput("/usr/libexec/java_home", Array.Empty<string>(), timeoutMs: 5000)?.Trim();
            if (!string.IsNullOrWhiteSpace(detected) && Directory.Exists(detected))
                return detected;

            string androidStudioJbr = "/Applications/Android Studio.app/Contents/jbr/Contents/Home";
            if (Directory.Exists(androidStudioJbr))
                return androidStudioJbr;
        }

        return FindExecutableOnPath("java");
    }

    static string? DiscoverAndroidHome()
    {
        string? androidHome = Environment.GetEnvironmentVariable("ANDROID_HOME");
        if (!string.IsNullOrWhiteSpace(androidHome) && Directory.Exists(androidHome))
            return androidHome;

        string? androidSdkRoot = Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT");
        if (!string.IsNullOrWhiteSpace(androidSdkRoot) && Directory.Exists(androidSdkRoot))
            return androidSdkRoot;

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            if (OperatingSystem.IsMacOS())
            {
                string macSdk = Path.Combine(home, "Library", "Android", "sdk");
                if (Directory.Exists(macSdk)) return macSdk;
            }
            else if (OperatingSystem.IsLinux())
            {
                string linuxSdk = Path.Combine(home, "Android", "Sdk");
                if (Directory.Exists(linuxSdk)) return linuxSdk;
            }
            else if (OperatingSystem.IsWindows())
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (!string.IsNullOrWhiteSpace(localAppData))
                {
                    string winSdk = Path.Combine(localAppData, "Android", "Sdk");
                    if (Directory.Exists(winSdk)) return winSdk;
                }
            }
        }

        return null;
    }

    static string? FindAdb(string? androidHome)
    {
        string? onPath = FindExecutableOnPath("adb");
        if (onPath is not null) return onPath;

        if (!string.IsNullOrWhiteSpace(androidHome))
        {
            string candidate = Path.Combine(androidHome, "platform-tools", ExecutableName("adb"));
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    static string? FindKeytool(string? javaHome)
    {
        string? onPath = FindExecutableOnPath("keytool");
        if (onPath is not null) return onPath;

        if (!string.IsNullOrWhiteSpace(javaHome) && Directory.Exists(javaHome))
        {
            string candidate = Path.Combine(javaHome, "bin", ExecutableName("keytool"));
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    // ================================================================ 帮助文本

    public const string HelpText =
        "用法: awaui mobile <子命令> [选项]\n" +
        "\n" +
        "iOS / Android 移动端项目脚手架、构建发布与环境诊断工具。\n" +
        "\n" +
        "子命令:\n" +
        "  new       从 awaui-ios-app / awaui-android-app 模板创建移动端项目\n" +
        "  build     构建或发布 iOS / Android 项目（支持 --simulator / --publish / --dry-run）\n" +
        "  doctor    检查本机 dotnet workloads、Xcode/simctl、JDK、Android SDK、adb 与 keytool\n" +
        "\n" +
        "运行 awaui mobile <子命令> --help 查看该子命令的选项。\n";

    const string NewHelp =
        "用法: awaui mobile new <项目名> --platform ios|android|all [选项]\n" +
        "\n" +
        "从模板创建 iOS、Android 或双端（<项目名>/iOS + <项目名>/Android）移动应用并写入 BundleId。\n" +
        "\n" +
        "选项:\n" +
        "  -p, --platform <平台>      目标平台：ios | android | all（默认 all）\n" +
        "      --bundle-id <包名>     应用 BundleId / ApplicationId（默认 com.example.<项目名小写>）\n" +
        "  -o, --output <目录>        输出根目录（默认当前目录）\n" +
        "      --templates <目录>     模板根目录（默认自动从仓库结构查找）\n" +
        "  -f, --force                目标目录非空时覆盖同名文件\n" +
        "  -h, --help                 显示帮助\n";

    const string BuildHelp =
        "用法: awaui mobile build [目录或csproj] --platform ios|android|all [选项]\n" +
        "\n" +
        "解析单端或双端（iOS/ + Android/）项目并调用 dotnet build / publish。\n" +
        "\n" +
        "选项:\n" +
        "  -p, --platform <平台>         目标平台：ios | android | all（省略时尝试自动识别）\n" +
        "  -c, --configuration <配置>    生成配置：Release | Debug（默认 Release）\n" +
        "  -r, --rid <RID>               覆盖 RuntimeIdentifier（单平台时有效）\n" +
        "      --simulator               iOS 目标使用模拟器 RID（iossimulator-arm64）\n" +
        "      --publish                 执行 dotnet publish 而非 dotnet build\n" +
        "      --dry-run                 仅打印构建/发布计划，不执行外部命令\n" +
        "  -h, --help                    显示帮助\n";

    const string DoctorHelp =
        "用法: awaui mobile doctor\n" +
        "\n" +
        "探测本机 iOS 与 Android 构建、模拟器及签名所需工具链。\n" +
        "\n" +
        "选项:\n" +
        "  -h, --help  显示帮助\n";
}
