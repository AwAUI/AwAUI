using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AwAUI.Cli;

/// <summary><c>awaui harmony new</c> 的选项。</summary>
public sealed class HarmonyNewOptions
{
    public HarmonyNewOptions(
        string name,
        string outputDirectory,
        string? bundleId,
        string icuMode,
        string? locales,
        string? templateRoot,
        bool force)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        OutputDirectory = outputDirectory ?? throw new ArgumentNullException(nameof(outputDirectory));
        BundleId = bundleId;
        IcuMode = icuMode ?? throw new ArgumentNullException(nameof(icuMode));
        Locales = locales;
        TemplateRoot = templateRoot;
        Force = force;
    }

    public string Name { get; }
    public string OutputDirectory { get; }
    public string? BundleId { get; }
    public string IcuMode { get; }
    public string? Locales { get; }
    public string? TemplateRoot { get; }
    public bool Force { get; }
}

/// <summary><c>awaui harmony sign-init</c> 的选项。</summary>
public sealed class HarmonySignInitOptions
{
    public HarmonySignInitOptions(
        string projectDirectory,
        string? bundleId,
        string profileName,
        string keyAlias,
        bool patchBuildProfile,
        bool force)
    {
        ProjectDirectory = projectDirectory ?? throw new ArgumentNullException(nameof(projectDirectory));
        BundleId = bundleId;
        ProfileName = profileName ?? throw new ArgumentNullException(nameof(profileName));
        KeyAlias = keyAlias ?? throw new ArgumentNullException(nameof(keyAlias));
        PatchBuildProfile = patchBuildProfile;
        Force = force;
    }

    public string ProjectDirectory { get; }
    public string? BundleId { get; }
    public string ProfileName { get; }
    public string KeyAlias { get; }
    public bool PatchBuildProfile { get; }
    public bool Force { get; }
}

/// <summary><c>awaui harmony build</c> 的选项。</summary>
public sealed class HarmonyBuildOptions
{
    public HarmonyBuildOptions(
        string projectDirectory,
        string abi,
        string? icuMode,
        string configuration,
        bool buildHap,
        bool dryRun)
    {
        ProjectDirectory = projectDirectory ?? throw new ArgumentNullException(nameof(projectDirectory));
        Abi = abi ?? throw new ArgumentNullException(nameof(abi));
        IcuMode = icuMode;
        Configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        BuildHap = buildHap;
        DryRun = dryRun;
    }

    public string ProjectDirectory { get; }
    public string Abi { get; }
    public string? IcuMode { get; }
    public string Configuration { get; }
    public bool BuildHap { get; }
    public bool DryRun { get; }
}

/// <summary>
/// <c>awaui harmony</c>：HarmonyOS NEXT 一键脚手架、HAP 签名初始化、NativeAOT/HAP 构建与环境诊断。
/// </summary>
public sealed class HarmonyCommand
{
    const string DefaultTemplateShortName = "awaui-harmony-app";
    const string DefaultBundleIdFallback = "com.example.awauiharmonyapp";
    const string DefaultProfileName = "default";
    const string DefaultKeyAlias = "debugKey";
    const string DefaultConfiguration = "Release";
    const string DefaultAbi = "arm64";
    const string DefaultIcuMode = "invariant";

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

    static readonly string[] s_signingGitIgnoreEntries =
    {
        "signing/*.p12",
        "signing/*.cer",
        "signing/*.csr",
        "signing/*.p7b",
        "signing/signing-config.local.json5",
    };

    static readonly Regex s_bundleNameRegex = new("\"bundleName\"\\s*:\\s*\"[^\"]*\"", RegexOptions.CultureInvariant);
    static readonly Regex s_readBundleNameRegex = new("\"bundleName\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.CultureInvariant);
    static readonly Regex s_icuModeTagRegex = new("<AwAUIHarmonyOSIcuMode>[^<]*</AwAUIHarmonyOSIcuMode>", RegexOptions.CultureInvariant);
    static readonly Regex s_invariantTagRegex = new("<InvariantGlobalization>[^<]*</InvariantGlobalization>", RegexOptions.CultureInvariant);
    static readonly Regex s_localesTagRegex = new("<AwAUIHarmonyOSLocales>[^<]*</AwAUIHarmonyOSLocales>", RegexOptions.CultureInvariant);

    readonly record struct AbiTarget(string Name, string Rid, string OhosAbi);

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
            case "sign-init":
                return RunSignInit(subArgs, output, error);
            case "build":
                return RunBuild(subArgs, output, error);
            case "doctor":
                return RunDoctor(subArgs, output, error);
            default:
                error.WriteLine("awaui harmony: 未知子命令 '" + args[0] + "'。");
                error.Write(HelpText);
                return CliApplication.ExitFailure;
        }
    }

    // ================================================================ harmony new

    int RunNew(List<string> args, TextWriter output, TextWriter error)
    {
        string? name = null;
        string? outputDirectory = null;
        string? bundleId = null;
        string icuMode = DefaultIcuMode;
        string? locales = null;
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
                    case "-o":
                    case "--output":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony new: 选项 " + arg + " 缺少目录。");
                            return CliApplication.ExitFailure;
                        }
                        outputDirectory = args[i];
                        break;
                    case "--bundle-id":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony new: 选项 --bundle-id 缺少包名。");
                            return CliApplication.ExitFailure;
                        }
                        bundleId = args[i];
                        break;
                    case "--icu":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony new: 选项 --icu 缺少模式（invariant | system | trimmed）。");
                            return CliApplication.ExitFailure;
                        }
                        icuMode = args[i];
                        break;
                    case "--locales":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony new: 选项 --locales 缺少区域列表（例如 zh-CN,en-US）。");
                            return CliApplication.ExitFailure;
                        }
                        locales = args[i];
                        break;
                    case "--templates":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony new: 选项 --templates 缺少模板目录。");
                            return CliApplication.ExitFailure;
                        }
                        templateRoot = args[i];
                        break;
                    case "-f":
                    case "--force":
                        force = true;
                        break;
                    default:
                        error.WriteLine("awaui harmony new: 未知选项 '" + arg + "'。");
                        error.Write(NewHelp);
                        return CliApplication.ExitFailure;
                }
                continue;
            }

            if (name is not null)
            {
                error.WriteLine("awaui harmony new: 只接受一个项目名，多余参数 '" + arg + "'。");
                error.Write(NewHelp);
                return CliApplication.ExitFailure;
            }
            name = arg;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            error.WriteLine("awaui harmony new: 需要项目名。");
            error.Write(NewHelp);
            return CliApplication.ExitFailure;
        }

        return ExecuteNew(
            new HarmonyNewOptions(
                name!,
                outputDirectory ?? Environment.CurrentDirectory,
                bundleId,
                icuMode,
                locales,
                templateRoot,
                force),
            output,
            error);
    }

    public int ExecuteNew(HarmonyNewOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        if (!TryNormalizeIcuMode(options.IcuMode, out string normalizedIcu))
        {
            error.WriteLine("awaui harmony new: 不支持的 --icu 模式 '" + options.IcuMode + "'，仅支持 invariant | system | trimmed。");
            return CliApplication.ExitFailure;
        }

        string effectiveBundleId = string.IsNullOrWhiteSpace(options.BundleId)
            ? "com.example." + options.Name.ToLowerInvariant()
            : options.BundleId!.Trim();

        if (!IsValidBundleId(effectiveBundleId))
        {
            error.WriteLine("awaui harmony new: 无效的 bundleName '" + effectiveBundleId + "'（示例: com.example.myapp）。");
            return CliApplication.ExitFailure;
        }

        int scaffoldExit = new NewProjectCommand().Execute(
            new NewProjectOptions(options.Name, options.OutputDirectory, DefaultTemplateShortName, options.TemplateRoot, options.Force),
            output,
            error);
        if (scaffoldExit != CliApplication.ExitSuccess)
            return scaffoldExit;

        string projectDir = Path.GetFullPath(Path.Combine(options.OutputDirectory, options.Name));
        string appJson5Path = Path.Combine(projectDir, "App", "AppScope", "app.json5");
        string nativeCsprojPath = Path.Combine(projectDir, "Native", options.Name + ".csproj");

        try
        {
            if (File.Exists(appJson5Path))
            {
                string appJson5 = File.ReadAllText(appJson5Path);
                string patchedAppJson5 = PatchBundleName(appJson5, effectiveBundleId);
                File.WriteAllText(appJson5Path, patchedAppJson5);
            }

            if (File.Exists(nativeCsprojPath))
            {
                string csproj = File.ReadAllText(nativeCsprojPath);
                string patchedCsproj = PatchNativeCsprojIcu(csproj, normalizedIcu, options.Locales);
                File.WriteAllText(nativeCsprojPath, patchedCsproj);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui harmony new: 更新项目配置失败: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        output.WriteLine("  BundleId: " + effectiveBundleId);
        output.WriteLine("  ICU 模式: " + normalizedIcu);
        if (!string.IsNullOrWhiteSpace(options.Locales))
            output.WriteLine("  Locales:  " + options.Locales!.Trim());
        output.WriteLine();
        output.WriteLine("下一步:");
        output.WriteLine("  cd " + projectDir);
        output.WriteLine("  awaui harmony sign-init");
        output.WriteLine("  awaui harmony build --hap");
        return CliApplication.ExitSuccess;
    }

    // ================================================================ harmony sign-init

    int RunSignInit(List<string> args, TextWriter output, TextWriter error)
    {
        string? projectDir = null;
        string? bundleId = null;
        string profileName = DefaultProfileName;
        string keyAlias = DefaultKeyAlias;
        bool patchBuildProfile = true;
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
                        output.Write(SignInitHelp);
                        return CliApplication.ExitSuccess;
                    case "--bundle-id":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony sign-init: 选项 --bundle-id 缺少包名。");
                            return CliApplication.ExitFailure;
                        }
                        bundleId = args[i];
                        break;
                    case "--profile":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony sign-init: 选项 --profile 缺少配置名。");
                            return CliApplication.ExitFailure;
                        }
                        profileName = args[i];
                        break;
                    case "--alias":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony sign-init: 选项 --alias 缺少密钥别名。");
                            return CliApplication.ExitFailure;
                        }
                        keyAlias = args[i];
                        break;
                    case "--patch-build-profile":
                        patchBuildProfile = true;
                        break;
                    case "--no-patch-build-profile":
                        patchBuildProfile = false;
                        break;
                    case "-f":
                    case "--force":
                        force = true;
                        break;
                    default:
                        error.WriteLine("awaui harmony sign-init: 未知选项 '" + arg + "'。");
                        error.Write(SignInitHelp);
                        return CliApplication.ExitFailure;
                }
                continue;
            }

            if (projectDir is not null)
            {
                error.WriteLine("awaui harmony sign-init: 只接受一个项目目录，多余参数 '" + arg + "'。");
                error.Write(SignInitHelp);
                return CliApplication.ExitFailure;
            }
            projectDir = arg;
        }

        return ExecuteSignInit(
            new HarmonySignInitOptions(
                projectDir ?? Environment.CurrentDirectory,
                bundleId,
                profileName,
                keyAlias,
                patchBuildProfile,
                force),
            output,
            error);
    }

    public int ExecuteSignInit(HarmonySignInitOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        string projectDir;
        try
        {
            projectDir = Path.GetFullPath(options.ProjectDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error.WriteLine("awaui harmony sign-init: 无效的目录 '" + options.ProjectDirectory + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        if (!Directory.Exists(projectDir))
        {
            error.WriteLine("awaui harmony sign-init: 项目目录不存在 '" + projectDir + "'。");
            return CliApplication.ExitFailure;
        }

        string effectiveBundleId = !string.IsNullOrWhiteSpace(options.BundleId)
            ? options.BundleId!.Trim()
            : TryReadBundleName(Path.Combine(projectDir, "App", "AppScope", "app.json5")) ?? DefaultBundleIdFallback;

        if (!IsValidBundleId(effectiveBundleId))
        {
            error.WriteLine("awaui harmony sign-init: 无效的 bundleName '" + effectiveBundleId + "'。");
            return CliApplication.ExitFailure;
        }

        string profileName = string.IsNullOrWhiteSpace(options.ProfileName) ? DefaultProfileName : options.ProfileName.Trim();
        string keyAlias = string.IsNullOrWhiteSpace(options.KeyAlias) ? DefaultKeyAlias : options.KeyAlias.Trim();

        if (!IsValidIdentifierToken(profileName))
        {
            error.WriteLine("awaui harmony sign-init: 无效的 --profile 名称 '" + profileName + "'（仅允许字母、数字、下划线与连字符）。");
            return CliApplication.ExitFailure;
        }
        if (!IsValidIdentifierToken(keyAlias))
        {
            error.WriteLine("awaui harmony sign-init: 无效的 --alias 名称 '" + keyAlias + "'（仅允许字母、数字、下划线与连字符）。");
            return CliApplication.ExitFailure;
        }

        string signingDir = Path.Combine(projectDir, "signing");
        string templatePath = Path.Combine(signingDir, "signing-config.template.json5");
        string scriptPath = Path.Combine(signingDir, "generate-dev-cert.sh");
        string readmePath = Path.Combine(signingDir, "README.md");
        string gitignorePath = Path.Combine(projectDir, ".gitignore");
        string buildProfilePath = Path.Combine(projectDir, "App", "build-profile.json5");

        try
        {
            Directory.CreateDirectory(signingDir);

            WriteFileWithForce(templatePath, BuildSigningConfigTemplate(profileName, keyAlias), options.Force, output);
            bool wroteScript = WriteFileWithForce(scriptPath, BuildGenerateDevCertScript(effectiveBundleId, keyAlias), options.Force, output);
            if (wroteScript || options.Force)
                TrySetExecutablePermission(scriptPath);
            WriteFileWithForce(readmePath, BuildSigningReadme(effectiveBundleId, profileName, keyAlias), options.Force, output);

            bool gitignoreUpdated = EnsureGitIgnoreRules(gitignorePath);
            output.WriteLine(gitignoreUpdated
                ? "已更新 .gitignore（保护签名私钥与证书）: " + gitignorePath
                : ".gitignore 已包含签名保护规则（跳过）: " + gitignorePath);

            if (options.PatchBuildProfile && File.Exists(buildProfilePath))
            {
                string original = File.ReadAllText(buildProfilePath);
                if (TryPatchBuildProfileSigningConfigs(original, profileName, keyAlias, options.Force, out string patched, out bool alreadyPopulated))
                {
                    File.WriteAllText(buildProfilePath, patched);
                    output.WriteLine("已写入 signingConfigs 到: " + buildProfilePath);
                }
                else if (alreadyPopulated)
                {
                    output.WriteLine("build-profile.json5 已存在 signingConfigs（跳过，使用 --force 覆盖）: " + buildProfilePath);
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui harmony sign-init: 初始化签名目录失败: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        output.WriteLine();
        output.WriteLine("签名脚手架已就绪（BundleId=" + effectiveBundleId + ", Profile=" + profileName + ", Alias=" + keyAlias + "）。");
        output.WriteLine("运行 `./signing/generate-dev-cert.sh` 生成本地调试证书，或在 DevEco Studio 中启用自动签名。");
        return CliApplication.ExitSuccess;
    }

    // ================================================================ harmony build

    int RunBuild(List<string> args, TextWriter output, TextWriter error)
    {
        string? projectDir = null;
        string abi = DefaultAbi;
        string? icuMode = null;
        string configuration = DefaultConfiguration;
        bool buildHap = false;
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
                    case "--abi":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony build: 选项 --abi 缺少目标架构（arm64 | x64 | all）。");
                            return CliApplication.ExitFailure;
                        }
                        abi = args[i];
                        break;
                    case "--icu":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony build: 选项 --icu 缺少模式（invariant | system | trimmed）。");
                            return CliApplication.ExitFailure;
                        }
                        icuMode = args[i];
                        break;
                    case "-c":
                    case "--configuration":
                        if (++i >= args.Count)
                        {
                            error.WriteLine("awaui harmony build: 选项 " + arg + " 缺少配置名（Release | Debug）。");
                            return CliApplication.ExitFailure;
                        }
                        configuration = args[i];
                        break;
                    case "--hap":
                        buildHap = true;
                        break;
                    case "--dry-run":
                        dryRun = true;
                        break;
                    default:
                        error.WriteLine("awaui harmony build: 未知选项 '" + arg + "'。");
                        error.Write(BuildHelp);
                        return CliApplication.ExitFailure;
                }
                continue;
            }

            if (projectDir is not null)
            {
                error.WriteLine("awaui harmony build: 只接受一个项目目录，多余参数 '" + arg + "'。");
                error.Write(BuildHelp);
                return CliApplication.ExitFailure;
            }
            projectDir = arg;
        }

        return ExecuteBuild(
            new HarmonyBuildOptions(
                projectDir ?? Environment.CurrentDirectory,
                abi,
                icuMode,
                configuration,
                buildHap,
                dryRun),
            output,
            error);
    }

    public int ExecuteBuild(HarmonyBuildOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        string projectDir;
        try
        {
            projectDir = Path.GetFullPath(options.ProjectDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            error.WriteLine("awaui harmony build: 无效的目录 '" + options.ProjectDirectory + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        if (!Directory.Exists(projectDir))
        {
            error.WriteLine("awaui harmony build: 项目目录不存在 '" + projectDir + "'。");
            return CliApplication.ExitFailure;
        }

        if (!TryResolveAbiTargets(options.Abi, out List<AbiTarget> targets))
        {
            error.WriteLine("awaui harmony build: 不支持的 --abi '" + options.Abi + "'，仅支持 arm64 | x64 | all。");
            return CliApplication.ExitFailure;
        }

        if (!TryNormalizeConfiguration(options.Configuration, out string configuration))
        {
            error.WriteLine("awaui harmony build: 不支持的 --configuration '" + options.Configuration + "'，仅支持 Release | Debug。");
            return CliApplication.ExitFailure;
        }

        string nativeDir = Path.Combine(projectDir, "Native");
        string appDir = Path.Combine(projectDir, "App");
        if (!Directory.Exists(nativeDir))
        {
            error.WriteLine("awaui harmony build: 找不到 Native/ 目录（期望路径: " + nativeDir + "）。");
            return CliApplication.ExitFailure;
        }
        if (!Directory.Exists(appDir))
        {
            error.WriteLine("awaui harmony build: 找不到 App/ 鸿蒙宿主目录（期望路径: " + appDir + "）。");
            return CliApplication.ExitFailure;
        }

        string[] csprojFiles = Directory.GetFiles(nativeDir, "*.csproj", SearchOption.TopDirectoryOnly);
        if (csprojFiles.Length == 0)
        {
            error.WriteLine("awaui harmony build: 在 '" + nativeDir + "' 下找不到 .csproj 文件。");
            return CliApplication.ExitFailure;
        }
        Array.Sort(csprojFiles, StringComparer.Ordinal);
        string csprojPath = csprojFiles[0];
        string csprojText = File.ReadAllText(csprojPath);

        string effectiveIcuRaw = options.IcuMode ?? TryReadMsBuildProperty(csprojText, "AwAUIHarmonyOSIcuMode") ?? DefaultIcuMode;
        if (!TryNormalizeIcuMode(effectiveIcuRaw, out string icuMode))
        {
            error.WriteLine("awaui harmony build: 不支持的 --icu 模式 '" + effectiveIcuRaw + "'，仅支持 invariant | system | trimmed。");
            return CliApplication.ExitFailure;
        }

        string assemblyName = TryReadMsBuildProperty(csprojText, "AssemblyName") ?? "AwAUIApp";
        string tfm = TryReadMsBuildProperty(csprojText, "TargetFramework") ?? "net10.0";

        if (options.DryRun)
            output.WriteLine("[dry-run] HarmonyOS 构建计划（项目: " + projectDir + ", 配置: " + configuration + ", ICU: " + icuMode + "）");

        foreach (AbiTarget target in targets)
        {
            var publishArgs = BuildDotnetPublishArgs(csprojPath, configuration, target.Rid, icuMode);
            string publishDir = Path.Combine(nativeDir, "bin", configuration, tfm, target.Rid, "publish");
            string libsDir = Path.Combine(appDir, "entry", "libs", target.OhosAbi);
            string sourceSo = Path.Combine(publishDir, assemblyName + ".so");
            string destSo = Path.Combine(libsDir, "lib" + assemblyName + ".so");

            if (options.DryRun)
            {
                output.WriteLine("  [publish:" + target.OhosAbi + "] dotnet " + FormatArguments(publishArgs));
                output.WriteLine("  [copy:" + target.OhosAbi + "] " + sourceSo + " -> " + destSo);
                if (icuMode == "system")
                {
                    output.WriteLine("  [copy:" + target.OhosAbi + "] " + Path.Combine(publishDir, "libicuuc.so") + " -> " + Path.Combine(libsDir, "libicuuc.so"));
                    output.WriteLine("  [copy:" + target.OhosAbi + "] " + Path.Combine(publishDir, "libicui18n.so") + " -> " + Path.Combine(libsDir, "libicui18n.so"));
                }
                else if (icuMode == "trimmed")
                {
                    string rawfileDest = Path.Combine(appDir, "entry", "src", "main", "resources", "rawfile", "icudt_trimmed.dat");
                    output.WriteLine("  [copy:" + target.OhosAbi + "] " + Path.Combine(publishDir, "icudt_trimmed.dat") + " -> " + rawfileDest);
                }
                continue;
            }

            output.WriteLine("正在编译 NativeAOT (" + target.OhosAbi + " / " + target.Rid + ")...");
            int publishExit = RunExternalProcess("dotnet", publishArgs, nativeDir, sanitizeMsBuildEnv: true, output, error);
            if (publishExit != CliApplication.ExitSuccess)
                return publishExit;

            string? actualSo = File.Exists(sourceSo)
                ? sourceSo
                : File.Exists(Path.Combine(publishDir, "lib" + assemblyName + ".so"))
                    ? Path.Combine(publishDir, "lib" + assemblyName + ".so")
                    : null;

            if (actualSo is null)
            {
                error.WriteLine("awaui harmony build: 未找到编译产物 '" + sourceSo + "'。");
                return CliApplication.ExitFailure;
            }

            Directory.CreateDirectory(libsDir);
            File.Copy(actualSo, destSo, overwrite: true);
            output.WriteLine("已复制共享库: " + destSo);

            if (icuMode == "system")
            {
                CopyIfExists(Path.Combine(publishDir, "libicuuc.so"), Path.Combine(libsDir, "libicuuc.so"), output);
                CopyIfExists(Path.Combine(publishDir, "libicui18n.so"), Path.Combine(libsDir, "libicui18n.so"), output);
            }
            else if (icuMode == "trimmed")
            {
                string rawfileDir = Path.Combine(appDir, "entry", "src", "main", "resources", "rawfile");
                if (Directory.Exists(publishDir))
                {
                    string[] datFiles = Directory.GetFiles(publishDir, "icudt*.dat", SearchOption.TopDirectoryOnly);
                    Array.Sort(datFiles, StringComparer.Ordinal);
                    foreach (string datSrc in datFiles)
                    {
                        Directory.CreateDirectory(rawfileDir);
                        string datDest = Path.Combine(rawfileDir, Path.GetFileName(datSrc));
                        File.Copy(datSrc, datDest, overwrite: true);
                        output.WriteLine("已复制裁剪 ICU 数据: " + datDest);
                    }
                }
            }
        }

        if (options.BuildHap)
        {
            string[] hapArgs = { "assembleHap", "--mode", "module", "-p", "product=default", "--no-daemon" };
            if (options.DryRun)
            {
                output.WriteLine("  [hap] (cwd=" + appDir + ") hvigorw " + FormatArguments(hapArgs));
            }
            else
            {
                string hvigorw = FindHvigorw() ?? "hvigorw";
                output.WriteLine("正在打包 HAP (" + hvigorw + ")...");
                int hapExit = RunExternalProcess(hvigorw, hapArgs, appDir, sanitizeMsBuildEnv: false, output, error);
                if (hapExit != CliApplication.ExitSuccess)
                    return hapExit;
            }
        }

        if (!options.DryRun)
            output.WriteLine("HarmonyOS 构建完成。");

        return CliApplication.ExitSuccess;
    }

    // ================================================================ harmony doctor

    int RunDoctor(List<string> args, TextWriter output, TextWriter error)
    {
        foreach (string arg in args)
        {
            if (arg == "-h" || arg == "--help")
            {
                output.Write(DoctorHelp);
                return CliApplication.ExitSuccess;
            }
            error.WriteLine("awaui harmony doctor: 未知参数 '" + arg + "'。");
            error.Write(DoctorHelp);
            return CliApplication.ExitFailure;
        }

        return ExecuteDoctor(output);
    }

    public int ExecuteDoctor(TextWriter output)
    {
        if (output is null) throw new ArgumentNullException(nameof(output));

        string? dotnetPath = FindExecutableOnPath("dotnet");
        string? ndkHome = DiscoverOhosNdkHome();
        string? clangPath = ndkHome is not null ? ExistingFile(Path.Combine(ndkHome, "llvm", "bin", ExecutableName("clang"))) : null;
        string? objcopyPath = ndkHome is not null ? ExistingFile(Path.Combine(ndkHome, "llvm", "bin", ExecutableName("llvm-objcopy"))) : null;
        string? libIcuPath = ndkHome is not null ? DiscoverNdkLibIcu(ndkHome) : null;
        string? javaHome = DiscoverJavaHome();
        string? hvigorwPath = FindHvigorw();
        string? hdcPath = FindHdc();
        string? signToolPath = FindHapSignToolJar();

        output.WriteLine("AwAUI HarmonyOS 环境诊断 (awaui harmony doctor)");
        output.WriteLine("----------------------------------------------------------------");

        int missing = 0;
        missing += WriteDoctorRow(output, "dotnet SDK", dotnetPath, "安装 .NET 10 SDK 并确保 dotnet 在 PATH 中。");
        missing += WriteDoctorRow(output, "OHOS NDK", ndkHome, "安装 DevEco Studio 或设置环境变量 OHOS_NDK_HOME / DEVECO_SDK_HOME。");
        missing += WriteDoctorRow(output, "  clang", clangPath, "确保 <OHOS_NDK_HOME>/llvm/bin/clang 存在。");
        missing += WriteDoctorRow(output, "  llvm-objcopy", objcopyPath, "确保 <OHOS_NDK_HOME>/llvm/bin/llvm-objcopy 存在。");
        missing += WriteDoctorRow(output, "  libicu.so", libIcuPath, "检查 OpenHarmony NDK sysroot（系统 ICU 模式需要 libicu.so）。");
        missing += WriteDoctorRow(output, "JAVA_HOME", javaHome, "设置 JAVA_HOME 或安装 DevEco Studio（用于运行 hap-sign-tool.jar）。");
        missing += WriteDoctorRow(output, "hvigorw", hvigorwPath, "将 DevEco Studio tools/hvigor/bin 加入 PATH 以支持 --hap 打包。");
        missing += WriteDoctorRow(output, "hdc", hdcPath, "将 OpenHarmony toolchains 加入 PATH 以部署和调试真机/模拟器。");
        missing += WriteDoctorRow(output, "hap-sign-tool.jar", signToolPath, "设置 HAP_SIGN_TOOL_JAR 或安装 OpenHarmony toolchains。");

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

    static bool TryNormalizeIcuMode(string raw, out string normalized)
    {
        if (string.Equals(raw, "invariant", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "invariant";
            return true;
        }
        if (string.Equals(raw, "system", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "system";
            return true;
        }
        if (string.Equals(raw, "trimmed", StringComparison.OrdinalIgnoreCase))
        {
            normalized = "trimmed";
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

    static bool TryResolveAbiTargets(string abi, out List<AbiTarget> targets)
    {
        targets = new List<AbiTarget>(2);
        if (string.Equals(abi, "arm64", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(abi, "arm64-v8a", StringComparison.OrdinalIgnoreCase))
        {
            targets.Add(new AbiTarget("arm64", "linux-musl-arm64", "arm64-v8a"));
            return true;
        }
        if (string.Equals(abi, "x64", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(abi, "x86_64", StringComparison.OrdinalIgnoreCase))
        {
            targets.Add(new AbiTarget("x64", "linux-musl-x64", "x86_64"));
            return true;
        }
        if (string.Equals(abi, "all", StringComparison.OrdinalIgnoreCase))
        {
            targets.Add(new AbiTarget("arm64", "linux-musl-arm64", "arm64-v8a"));
            targets.Add(new AbiTarget("x64", "linux-musl-x64", "x86_64"));
            return true;
        }
        return false;
    }

    static bool IsValidBundleId(string bundleId)
    {
        if (string.IsNullOrWhiteSpace(bundleId)) return false;
        string[] parts = bundleId.Split('.');
        if (parts.Length < 2) return false;
        foreach (string part in parts)
        {
            if (part.Length == 0) return false;
            if (!char.IsLetter(part[0])) return false;
            for (int i = 1; i < part.Length; i++)
            {
                char c = part[i];
                if (!char.IsLetterOrDigit(c) && c != '_')
                    return false;
            }
        }
        return true;
    }

    static bool IsValidIdentifierToken(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.'))
                return false;
        }
        return true;
    }

    static string PatchBundleName(string appJson5, string bundleId)
    {
        if (s_bundleNameRegex.IsMatch(appJson5))
            return s_bundleNameRegex.Replace(appJson5, "\"bundleName\": \"" + bundleId + "\"", 1);
        return appJson5;
    }

    static string? TryReadBundleName(string appJson5Path)
    {
        if (!File.Exists(appJson5Path)) return null;
        string text = File.ReadAllText(appJson5Path);
        Match match = s_readBundleNameRegex.Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    static string PatchNativeCsprojIcu(string csproj, string icuMode, string? locales)
    {
        string result = csproj;

        string icuTag = "<AwAUIHarmonyOSIcuMode>" + icuMode + "</AwAUIHarmonyOSIcuMode>";
        if (s_icuModeTagRegex.IsMatch(result))
            result = s_icuModeTagRegex.Replace(result, icuTag, 1);
        else
            result = result.Replace("</PropertyGroup>", "    " + icuTag + "\n  </PropertyGroup>", StringComparison.Ordinal);

        string invariantValue = icuMode == "invariant" ? "true" : "false";
        string invTag = "<InvariantGlobalization>" + invariantValue + "</InvariantGlobalization>";
        if (s_invariantTagRegex.IsMatch(result))
            result = s_invariantTagRegex.Replace(result, invTag, 1);
        else
            result = result.Replace(icuTag, icuTag + "\n    " + invTag, StringComparison.Ordinal);

        if (!string.IsNullOrWhiteSpace(locales))
        {
            string trimmedLocales = locales!.Trim();
            string localesTag = "<AwAUIHarmonyOSLocales>" + trimmedLocales + "</AwAUIHarmonyOSLocales>";
            if (s_localesTagRegex.IsMatch(result))
                result = s_localesTagRegex.Replace(result, localesTag, 1);
            else
                result = result.Replace(icuTag, icuTag + "\n    " + localesTag, StringComparison.Ordinal);
        }

        return result;
    }

    static string? TryReadMsBuildProperty(string csprojText, string propertyName)
    {
        Match match = Regex.Match(
            csprojText,
            "<" + Regex.Escape(propertyName) + ">\\s*([^<]+?)\\s*</" + Regex.Escape(propertyName) + ">",
            RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }

    static bool WriteFileWithForce(string path, string content, bool force, TextWriter output)
    {
        if (File.Exists(path) && !force)
        {
            output.WriteLine("已存在（跳过，使用 --force 覆盖）: " + path);
            return false;
        }

        File.WriteAllText(path, content);
        output.WriteLine("已生成: " + path);
        return true;
    }

    static void TrySetExecutablePermission(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is PlatformNotSupportedException)
        {
        }
    }

    static bool EnsureGitIgnoreRules(string gitignorePath)
    {
        string existing = File.Exists(gitignorePath) ? File.ReadAllText(gitignorePath) : string.Empty;
        var existingLines = new HashSet<string>(StringComparer.Ordinal);
        using (var reader = new StringReader(existing))
        {
            string? line;
            while ((line = reader.ReadLine()) is not null)
                existingLines.Add(line.Trim());
        }

        var missing = new List<string>();
        foreach (string rule in s_signingGitIgnoreEntries)
        {
            if (!existingLines.Contains(rule))
                missing.Add(rule);
        }

        if (missing.Count == 0)
            return false;

        var sb = new StringBuilder(existing);
        if (sb.Length > 0 && sb[sb.Length - 1] != '\n')
            sb.Append('\n');
        if (sb.Length > 0)
            sb.Append('\n');
        sb.Append("# HarmonyOS signing secrets (generated by awaui harmony sign-init)\n");
        foreach (string rule in missing)
            sb.Append(rule).Append('\n');

        File.WriteAllText(gitignorePath, sb.ToString());
        return true;
    }

    /// <summary>
    /// 在 JSON5 <c>build-profile.json5</c> 中查找未注释的 <c>"signingConfigs": [...]</c> 并安全注入签名配置。
    /// </summary>
    internal static bool TryPatchBuildProfileSigningConfigs(
        string content,
        string profileName,
        string keyAlias,
        bool force,
        out string patched,
        out bool alreadyPopulated)
    {
        patched = content;
        alreadyPopulated = false;

        if (!TryFindSigningConfigsArraySpan(content, out int openBracket, out int closeBracket))
            return false;

        string inner = content.Substring(openBracket + 1, closeBracket - openBracket - 1);
        bool isEmpty = IsJson5WhitespaceOrCommentsOnly(inner);
        if (!isEmpty && !force)
        {
            alreadyPopulated = true;
            return false;
        }

        string replacement = BuildSigningConfigsArrayBlock(profileName, keyAlias);
        patched = content.Substring(0, openBracket) + replacement + content.Substring(closeBracket + 1);
        return true;
    }

    static bool TryFindSigningConfigsArraySpan(string text, out int openBracket, out int closeBracket)
    {
        openBracket = -1;
        closeBracket = -1;

        int i = 0;
        int len = text.Length;
        while (i < len)
        {
            char c = text[i];

            // 跳过单行注释
            if (c == '/' && i + 1 < len && text[i + 1] == '/')
            {
                i += 2;
                while (i < len && text[i] != '\n') i++;
                continue;
            }
            // 跳过块注释
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            // 读取字符串字面量
            if (c == '"' || c == '\'')
            {
                char quote = c;
                int start = i + 1;
                i++;
                while (i < len)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == quote) break;
                    i++;
                }
                string key = i < len ? text.Substring(start, i - start) : string.Empty;
                i++; // 越过闭合引号

                if (string.Equals(key, "signingConfigs", StringComparison.Ordinal))
                {
                    int j = SkipJson5Trivia(text, i);
                    if (j < len && text[j] == ':')
                    {
                        j = SkipJson5Trivia(text, j + 1);
                        if (j < len && text[j] == '[')
                        {
                            int end = FindMatchingBracket(text, j);
                            if (end > j)
                            {
                                openBracket = j;
                                closeBracket = end;
                                return true;
                            }
                        }
                    }
                }
                continue;
            }

            i++;
        }

        return false;
    }

    static int SkipJson5Trivia(string text, int index)
    {
        int i = index;
        int len = text.Length;
        while (i < len)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < len && text[i + 1] == '/')
            {
                i += 2;
                while (i < len && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i = Math.Min(len, i + 2);
                continue;
            }
            break;
        }
        return i;
    }

    static bool IsJson5WhitespaceOrCommentsOnly(string text) => SkipJson5Trivia(text, 0) >= text.Length;

    static int FindMatchingBracket(string text, int openIndex)
    {
        int depth = 0;
        int len = text.Length;
        for (int i = openIndex; i < len; i++)
        {
            char c = text[i];
            if (c == '/' && i + 1 < len && text[i + 1] == '/')
            {
                i += 2;
                while (i < len && text[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < len && text[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < len && !(text[i] == '*' && text[i + 1] == '/')) i++;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                char quote = c;
                i++;
                while (i < len)
                {
                    if (text[i] == '\\') { i += 2; continue; }
                    if (text[i] == quote) break;
                    i++;
                }
                continue;
            }
            if (c == '[') depth++;
            else if (c == ']')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    static string BuildSigningConfigsArrayBlock(string profileName, string keyAlias) =>
        "[\n" +
        "      {\n" +
        "        \"name\": \"" + profileName + "\",\n" +
        "        \"type\": \"HarmonyOS\",\n" +
        "        \"material\": {\n" +
        "          \"certpath\": \"../signing/debug.cer\",\n" +
        "          \"storePassword\": \"${OHOS_SIGN_STORE_PASSWORD}\",\n" +
        "          \"keyAlias\": \"" + keyAlias + "\",\n" +
        "          \"keyPassword\": \"${OHOS_SIGN_KEY_PASSWORD}\",\n" +
        "          \"profile\": \"../signing/debug.p7b\",\n" +
        "          \"signAlg\": \"SHA256withECDSA\",\n" +
        "          \"storeFile\": \"../signing/debug.p12\"\n" +
        "        }\n" +
        "      }\n" +
        "    ]";

    static string BuildSigningConfigTemplate(string profileName, string keyAlias) =>
        "{\n" +
        "  // 复制为 signing/signing-config.local.json5 并填入本地密文，或在 CI 中注入环境变量。\n" +
        "  // 请勿把真实密码或 .p12/.cer/.p7b 文件提交到版本库。\n" +
        "  \"name\": \"" + profileName + "\",\n" +
        "  \"type\": \"HarmonyOS\",\n" +
        "  \"material\": {\n" +
        "    \"storeFile\": \"../signing/debug.p12\",\n" +
        "    \"certpath\": \"../signing/debug.cer\",\n" +
        "    \"profile\": \"../signing/debug.p7b\",\n" +
        "    \"keyAlias\": \"" + keyAlias + "\",\n" +
        "    \"signAlg\": \"SHA256withECDSA\",\n" +
        "    \"storePassword\": \"${OHOS_SIGN_STORE_PASSWORD}\",\n" +
        "    \"keyPassword\": \"${OHOS_SIGN_KEY_PASSWORD}\"\n" +
        "  }\n" +
        "}\n";

    static string BuildGenerateDevCertScript(string bundleId, string keyAlias) =>
        "#!/usr/bin/env bash\n" +
        "set -euo pipefail\n" +
        "\n" +
        "# 由 `awaui harmony sign-init` 生成：调用 OpenHarmony hap-sign-tool.jar 生成本地调试证书与 Profile\n" +
        "SCRIPT_DIR=\"$(cd \"$(dirname \"${BASH_SOURCE[0]}\")\" && pwd)\"\n" +
        "BUNDLE_ID=\"${OHOS_BUNDLE_ID:-" + bundleId + "}\"\n" +
        "KEY_ALIAS=\"${OHOS_KEY_ALIAS:-" + keyAlias + "}\"\n" +
        "STORE_PWD=\"${OHOS_SIGN_STORE_PASSWORD:-123456Abc}\"\n" +
        "KEY_PWD=\"${OHOS_SIGN_KEY_PASSWORD:-$STORE_PWD}\"\n" +
        "\n" +
        "# 自动探测 JAVA_HOME\n" +
        "if [[ -z \"${JAVA_HOME:-}\" ]]; then\n" +
        "  if [[ -d \"/Applications/DevEco-Studio.app/Contents/jbr/Contents/Home\" ]]; then\n" +
        "    export JAVA_HOME=\"/Applications/DevEco-Studio.app/Contents/jbr/Contents/Home\"\n" +
        "  elif [[ -d \"/Applications/DevEco-Studio.app/Contents/jbr\" ]]; then\n" +
        "    export JAVA_HOME=\"/Applications/DevEco-Studio.app/Contents/jbr\"\n" +
        "  fi\n" +
        "fi\n" +
        "JAVA_BIN=\"${JAVA_HOME:+$JAVA_HOME/bin/}java\"\n" +
        "if ! command -v \"$JAVA_BIN\" >/dev/null 2>&1; then\n" +
        "  echo \"错误: 未找到 java，请设置 JAVA_HOME 或安装 DevEco Studio。\" >&2\n" +
        "  exit 1\n" +
        "fi\n" +
        "\n" +
        "# 自动探测 hap-sign-tool.jar\n" +
        "SIGN_TOOL=\"${HAP_SIGN_TOOL_JAR:-}\"\n" +
        "for candidate in \\\n" +
        "  \"${DEVECO_SDK_HOME:-}/default/openharmony/toolchains/lib/hap-sign-tool.jar\" \\\n" +
        "  \"${OHOS_SDK_HOME:-}/default/openharmony/toolchains/lib/hap-sign-tool.jar\" \\\n" +
        "  \"/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/toolchains/lib/hap-sign-tool.jar\"; do\n" +
        "  if [[ -z \"$SIGN_TOOL\" && -f \"$candidate\" ]]; then\n" +
        "    SIGN_TOOL=\"$candidate\"\n" +
        "  fi\n" +
        "done\n" +
        "if [[ -z \"$SIGN_TOOL\" || ! -f \"$SIGN_TOOL\" ]]; then\n" +
        "  echo \"错误: 未找到 hap-sign-tool.jar，请设置 DEVECO_SDK_HOME 或 HAP_SIGN_TOOL_JAR。\" >&2\n" +
        "  exit 1\n" +
        "fi\n" +
        "\n" +
        "P12_FILE=\"$SCRIPT_DIR/debug.p12\"\n" +
        "CER_FILE=\"$SCRIPT_DIR/debug.cer\"\n" +
        "P7B_FILE=\"$SCRIPT_DIR/debug.p7b\"\n" +
        "PROFILE_JSON=\"$SCRIPT_DIR/debug-profile.json\"\n" +
        "\n" +
        "echo \"[1/3] 生成本地密钥对 (generate-keypair)...\"\n" +
        "\"$JAVA_BIN\" -jar \"$SIGN_TOOL\" generate-keypair \\\n" +
        "  -keyAlias \"$KEY_ALIAS\" \\\n" +
        "  -keyAlg ECC -keySize NIST-P-256 \\\n" +
        "  -keystoreFile \"$P12_FILE\" \\\n" +
        "  -keystorePwd \"$STORE_PWD\" \\\n" +
        "  -keyPwd \"$KEY_PWD\"\n" +
        "\n" +
        "echo \"[2/3] 生成调试应用证书 (generate-app-cert)...\"\n" +
        "\"$JAVA_BIN\" -jar \"$SIGN_TOOL\" generate-app-cert \\\n" +
        "  -keyAlias \"$KEY_ALIAS\" \\\n" +
        "  -keyPwd \"$KEY_PWD\" \\\n" +
        "  -issuer \"C=CN,O=AwAUI,OU=Dev,CN=AwAUI Debug CA\" \\\n" +
        "  -issuerKeyAlias \"$KEY_ALIAS\" \\\n" +
        "  -issuerKeyPwd \"$KEY_PWD\" \\\n" +
        "  -subject \"C=CN,O=AwAUI,OU=Dev,CN=$BUNDLE_ID\" \\\n" +
        "  -validity 365 \\\n" +
        "  -signAlg SHA256withECDSA \\\n" +
        "  -keystoreFile \"$P12_FILE\" \\\n" +
        "  -keystorePwd \"$STORE_PWD\" \\\n" +
        "  -outForm certChain \\\n" +
        "  -outFile \"$CER_FILE\"\n" +
        "\n" +
        "cat > \"$PROFILE_JSON\" <<EOF\n" +
        "{\n" +
        "  \"version-name\": \"1.0.0\",\n" +
        "  \"version-code\": 1,\n" +
        "  \"uuid\": \"00000000-0000-0000-0000-000000000001\",\n" +
        "  \"type\": \"debug\",\n" +
        "  \"issuer\": \"AwAUI Local Dev\",\n" +
        "  \"validity\": { \"not-before\": 1700000000, \"not-after\": 1900000000 },\n" +
        "  \"bundle-info\": {\n" +
        "    \"developer-id\": \"awaui-dev\",\n" +
        "    \"bundle-name\": \"$BUNDLE_ID\",\n" +
        "    \"apl\": \"normal\",\n" +
        "    \"app-feature\": \"hos_normal_app\"\n" +
        "  },\n" +
        "  \"acls\": { \"allowed-acls\": [] },\n" +
        "  \"permissions\": { \"restricted-permissions\": [] },\n" +
        "  \"debug-info\": { \"device-id-type\": \"udid\", \"device-ids\": [] }\n" +
        "}\n" +
        "EOF\n" +
        "\n" +
        "echo \"[3/3] 签名调试 Profile (generate-profile)...\"\n" +
        "\"$JAVA_BIN\" -jar \"$SIGN_TOOL\" sign-profile \\\n" +
        "  -mode localSign \\\n" +
        "  -keyAlias \"$KEY_ALIAS\" \\\n" +
        "  -keyPwd \"$KEY_PWD\" \\\n" +
        "  -profileCertFile \"$CER_FILE\" \\\n" +
        "  -inFile \"$PROFILE_JSON\" \\\n" +
        "  -signAlg SHA256withECDSA \\\n" +
        "  -keystoreFile \"$P12_FILE\" \\\n" +
        "  -keystorePwd \"$STORE_PWD\" \\\n" +
        "  -outFile \"$P7B_FILE\"\n" +
        "\n" +
        "echo \"完成! 已生成:\"\n" +
        "echo \"  $P12_FILE\"\n" +
        "echo \"  $CER_FILE\"\n" +
        "echo \"  $P7B_FILE\"\n";

    static string BuildSigningReadme(string bundleId, string profileName, string keyAlias) =>
        "# HarmonyOS NEXT HAP 签名指南\n\n" +
        "本目录由 `awaui harmony sign-init` 生成，用于管理 `" + bundleId + "` 的本地调试与发布签名配置。\n\n" +
        "> **安全提示**：`.gitignore` 已自动排除 `signing/*.p12`、`signing/*.cer`、`signing/*.csr`、`signing/*.p7b` 与 `signing/signing-config.local.json5`，切勿将私钥或明文密码提交到仓库。\n\n" +
        "## 方式一：DevEco Studio 自动签名（推荐快速真机调试）\n\n" +
        "1. 用 DevEco Studio 打开 `App/` 目录并连接真机或模拟器。\n" +
        "2. 进入 `File -> Project Structure -> Project -> Signing Configs`。\n" +
        "3. 勾选 `Automatically generate signature` 并登录华为开发者账号，DevEco Studio 会自动生成并写入签名信息。\n\n" +
        "## 方式二：CLI 本地调试签名（`hap-sign-tool.jar`）\n\n" +
        "运行随本目录生成的脚本（需配置 `DEVECO_SDK_HOME` 与 `JAVA_HOME`）：\n\n" +
        "```bash\n" +
        "export OHOS_SIGN_STORE_PASSWORD=\"你的密钥库密码\"\n" +
        "export OHOS_SIGN_KEY_PASSWORD=\"你的密钥密码\"\n" +
        "./signing/generate-dev-cert.sh\n" +
        "```\n\n" +
        "脚本会在 `signing/` 下生成 `debug.p12`、`debug.cer` 与 `debug.p7b`（`keyAlias=" + keyAlias + "`，`profile=" + profileName + "`），对应 `App/build-profile.json5` 中的 `signingConfigs`。\n\n" +
        "## 方式三：AppGallery Connect 发布签名（Release）\n\n" +
        "1. 在华为 AppGallery Connect (AGC) 控制台为 `" + bundleId + "` 申请发布证书（`.cer`）与发布 Profile（`.p7b`）。\n" +
        "2. 将 `.p12`、`.cer`、`.p7b` 放入 `signing/` 目录（或 CI 安全文件挂载目录）。\n" +
        "3. 参考 `signing/signing-config.template.json5` 在 `App/build-profile.json5` 中配置 `release` 签名项，并在 CI 环境中通过密钥变量注入 `storePassword` 与 `keyPassword`。\n";

    static List<string> BuildDotnetPublishArgs(string csprojPath, string configuration, string rid, string icuMode)
    {
        // Note: Do NOT pass -p:PublishAot=true as a global MSBuild property — global properties
        // propagate to referenced netstandard2.0 libraries & Roslyn source generators and trigger NETSDK1207.
        // The HarmonyOS Native .csproj defines <PublishAot>true</PublishAot> locally instead.
        var args = new List<string>
        {
            "publish",
            csprojPath,
            "-c", configuration,
            "-r", rid,
            "-p:AwAUIHarmonyOS=true",
            "-p:AwAUIHarmonyOSIcuMode=" + icuMode,
        };
        if (icuMode != "invariant")
            args.Add("-p:InvariantGlobalization=false");
        return args;
    }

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

    static void CopyIfExists(string source, string destination, TextWriter output)
    {
        if (!File.Exists(source)) return;
        File.Copy(source, destination, overwrite: true);
        output.WriteLine("已复制 ICU 依赖: " + destination);
    }

    static int RunExternalProcess(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        bool sanitizeMsBuildEnv,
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

        if (sanitizeMsBuildEnv)
        {
            var env = startInfo.Environment;
            env["DOTNET_NOLOGO"] = "1";
            env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            env["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
            env["MSBUILDDISABLENODEREUSE"] = "1";
            env["UseSharedCompilation"] = "false";
            foreach (string name in s_inheritedBuildVariables)
                env.Remove(name);
        }
        else
        {
            // Auto-wire DEVECO_SDK_HOME & JAVA_HOME for hvigorw when not already exported in the caller shell.
            var env = startInfo.Environment;
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEVECO_SDK_HOME")) &&
                OperatingSystem.IsMacOS() &&
                Directory.Exists("/Applications/DevEco-Studio.app/Contents/sdk"))
            {
                env["DEVECO_SDK_HOME"] = "/Applications/DevEco-Studio.app/Contents/sdk";
            }
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("JAVA_HOME")))
            {
                string? javaHome = DiscoverJavaHome();
                if (javaHome is not null && Directory.Exists(javaHome))
                    env["JAVA_HOME"] = javaHome;
            }
        }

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
                error.WriteLine("awaui harmony: 无法启动 '" + fileName + "'。");
                return CliApplication.ExitFailure;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui harmony: 无法启动 '" + fileName + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();

        return process.ExitCode == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
    }

    // ================================================================ 环境探测（doctor / build）

    static string ExecutableName(string baseName) => OperatingSystem.IsWindows() ? baseName + ".exe" : baseName;

    static string? ExistingFile(string path) => File.Exists(path) ? path : null;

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

    static string? DiscoverOhosNdkHome()
    {
        var candidates = new List<string>();
        string? envNdk = Environment.GetEnvironmentVariable("OHOS_NDK_HOME");
        if (!string.IsNullOrWhiteSpace(envNdk))
        {
            candidates.Add(envNdk);
            candidates.Add(Path.Combine(envNdk, "native"));
        }
        string? deveco = Environment.GetEnvironmentVariable("DEVECO_SDK_HOME");
        if (!string.IsNullOrWhiteSpace(deveco))
            candidates.Add(Path.Combine(deveco, "default", "openharmony", "native"));
        string? ohosSdk = Environment.GetEnvironmentVariable("OHOS_SDK_HOME");
        if (!string.IsNullOrWhiteSpace(ohosSdk))
            candidates.Add(Path.Combine(ohosSdk, "default", "openharmony", "native"));

        if (OperatingSystem.IsMacOS())
            candidates.Add("/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/native");

        foreach (string dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "llvm", "bin", ExecutableName("clang"))))
                return dir;
        }
        return null;
    }

    static string? DiscoverNdkLibIcu(string ndkHome)
    {
        string[] candidates =
        {
            Path.Combine(ndkHome, "sysroot", "usr", "lib", "aarch64-linux-ohos", "libicu.so"),
            Path.Combine(ndkHome, "sysroot", "usr", "lib", "x86_64-linux-ohos", "libicu.so"),
            Path.Combine(ndkHome, "sysroot", "usr", "lib", "libicu.so"),
        };
        foreach (string path in candidates)
            if (File.Exists(path)) return path;
        return null;
    }

    static string? DiscoverJavaHome()
    {
        string? javaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        if (!string.IsNullOrWhiteSpace(javaHome) && Directory.Exists(javaHome))
            return javaHome;
        if (OperatingSystem.IsMacOS())
        {
            string macJbrHome = "/Applications/DevEco-Studio.app/Contents/jbr/Contents/Home";
            if (Directory.Exists(macJbrHome)) return macJbrHome;
            string macJbr = "/Applications/DevEco-Studio.app/Contents/jbr";
            if (Directory.Exists(macJbr)) return macJbr;
        }
        return FindExecutableOnPath("java");
    }

    static string? FindHvigorw()
    {
        string? onPath = FindExecutableOnPath("hvigorw");
        if (onPath is not null) return onPath;
        if (OperatingSystem.IsMacOS())
        {
            string macHvigorw = "/Applications/DevEco-Studio.app/Contents/tools/hvigor/bin/hvigorw";
            if (File.Exists(macHvigorw)) return macHvigorw;
        }
        return null;
    }

    static string? FindHdc()
    {
        string? onPath = FindExecutableOnPath("hdc");
        if (onPath is not null) return onPath;
        string? deveco = Environment.GetEnvironmentVariable("DEVECO_SDK_HOME");
        if (!string.IsNullOrWhiteSpace(deveco))
        {
            string p = Path.Combine(deveco, "default", "openharmony", "toolchains", ExecutableName("hdc"));
            if (File.Exists(p)) return p;
        }
        if (OperatingSystem.IsMacOS())
        {
            string macHdc = "/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/toolchains/hdc";
            if (File.Exists(macHdc)) return macHdc;
        }
        return null;
    }

    static string? FindHapSignToolJar()
    {
        string? envJar = Environment.GetEnvironmentVariable("HAP_SIGN_TOOL_JAR");
        if (!string.IsNullOrWhiteSpace(envJar) && File.Exists(envJar))
            return envJar;
        string? deveco = Environment.GetEnvironmentVariable("DEVECO_SDK_HOME");
        if (!string.IsNullOrWhiteSpace(deveco))
        {
            string p = Path.Combine(deveco, "default", "openharmony", "toolchains", "lib", "hap-sign-tool.jar");
            if (File.Exists(p)) return p;
        }
        string? ohosSdk = Environment.GetEnvironmentVariable("OHOS_SDK_HOME");
        if (!string.IsNullOrWhiteSpace(ohosSdk))
        {
            string p = Path.Combine(ohosSdk, "default", "openharmony", "toolchains", "lib", "hap-sign-tool.jar");
            if (File.Exists(p)) return p;
        }
        if (OperatingSystem.IsMacOS())
        {
            string macJar = "/Applications/DevEco-Studio.app/Contents/sdk/default/openharmony/toolchains/lib/hap-sign-tool.jar";
            if (File.Exists(macJar)) return macJar;
        }
        return null;
    }

    // ================================================================ 帮助文本

    public const string HelpText =
        "用法: awaui harmony <子命令> [选项]\n" +
        "\n" +
        "HarmonyOS NEXT 一键脚手架、HAP 签名、NativeAOT 构建与环境诊断工具。\n" +
        "\n" +
        "子命令:\n" +
        "  new         基于 awaui-harmony-app 模板创建 HarmonyOS NEXT 工程\n" +
        "  sign-init   生成签名配置模板、本地证书脚本、.gitignore 保护与 build-profile.json5 签名段\n" +
        "  build       编译 NativeAOT 共享库（arm64/x64）、复制 ICU 依赖并可选打包 HAP\n" +
        "  doctor      检查本机 dotnet / OHOS NDK / Java / hvigorw / hdc / hap-sign-tool 环境\n" +
        "\n" +
        "运行 awaui harmony <子命令> --help 查看该子命令的选项。\n";

    const string NewHelp =
        "用法: awaui harmony new <项目名> [选项]\n" +
        "\n" +
        "从 awaui-harmony-app 模板创建 HarmonyOS NEXT 项目并配置 BundleId 与 ICU 模式。\n" +
        "\n" +
        "选项:\n" +
        "  -o, --output <目录>        输出根目录（默认当前目录）\n" +
        "      --bundle-id <包名>     应用 bundleName（默认 com.example.<项目名小写>）\n" +
        "      --icu <模式>           ICU 模式：invariant | system | trimmed（默认 invariant）\n" +
        "      --locales <列表>       裁剪或预设区域列表（如 zh-CN,en-US）\n" +
        "      --templates <目录>     模板根目录（默认自动从仓库结构查找）\n" +
        "  -f, --force                目标目录非空时覆盖同名文件\n" +
        "  -h, --help                 显示帮助\n";

    const string SignInitHelp =
        "用法: awaui harmony sign-init [项目目录] [选项]\n" +
        "\n" +
        "初始化 HarmonyOS HAP 签名目录（signing/）、保护 .gitignore 并注入 App/build-profile.json5。\n" +
        "\n" +
        "选项:\n" +
        "      --bundle-id <包名>         覆盖证书与 Profile 使用的 bundleName\n" +
        "      --profile <名称>           signingConfigs 名称（默认 default）\n" +
        "      --alias <别名>             密钥别名 keyAlias（默认 debugKey）\n" +
        "      --patch-build-profile      自动更新 App/build-profile.json5（默认启用）\n" +
        "      --no-patch-build-profile   跳过修改 App/build-profile.json5\n" +
        "  -f, --force                    覆盖已存在的签名脚手架文件与 signingConfigs\n" +
        "  -h, --help                     显示帮助\n";

    const string BuildHelp =
        "用法: awaui harmony build [项目目录] [选项]\n" +
        "\n" +
        "编译 HarmonyOS NativeAOT .so（arm64-v8a / x86_64），复制产物与 ICU 依赖，并可选运行 hvigorw assembleHap。\n" +
        "\n" +
        "选项:\n" +
        "      --abi <架构>              目标架构：arm64 | x64 | all（默认 arm64）\n" +
        "      --icu <模式>              覆盖 ICU 模式：invariant | system | trimmed\n" +
        "  -c, --configuration <配置>    生成配置：Release | Debug（默认 Release）\n" +
        "      --hap                     编译完成后执行 hvigorw assembleHap 打包 HAP\n" +
        "      --dry-run                 仅打印构建与复制计划，不执行外部命令\n" +
        "  -h, --help                    显示帮助\n";

    const string DoctorHelp =
        "用法: awaui harmony doctor\n" +
        "\n" +
        "探测本机 HarmonyOS NEXT NativeAOT 编译与签名所需工具链。\n" +
        "\n" +
        "选项:\n" +
        "  -h, --help  显示帮助\n";
}
