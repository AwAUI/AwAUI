using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace AwAUI.Cli;

/// <summary><c>awaui package</c> 的选项（字符串原样保存，校验在 <see cref="PackageCommand.Execute(PackageOptions, TextWriter, TextWriter)"/> 中统一进行）。</summary>
public sealed class PackageOptions
{
    public PackageOptions(string targetPath)
    {
        TargetPath = targetPath ?? throw new ArgumentNullException(nameof(targetPath));
    }

    /// <summary>项目文件或所在目录。</summary>
    public string TargetPath { get; }

    /// <summary>目标平台（macos | linux | windows），null 表示当前系统。</summary>
    public string? Target { get; init; }
    public string? Configuration { get; init; }
    public string? RuntimeIdentifier { get; init; }
    public string? Framework { get; init; }
    public bool SelfContained { get; init; } = true;
    public bool NativeAot { get; init; }
    public bool SizeOptimized { get; init; }
    public string? OutputDirectory { get; init; }

    /// <summary>已有的发布目录；设置后跳过 dotnet publish。</summary>
    public string? PublishDirectory { get; init; }

    public string? AppId { get; init; }
    public string? Name { get; init; }
    public string? Version { get; init; }
    public string? Executable { get; init; }
    public string? Publisher { get; init; }
    public string? Icon { get; init; }
    public IReadOnlyList<string> UrlSchemes { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> FileExtensions { get; init; } = Array.Empty<string>();
    public string? Categories { get; init; }
    public string? MinimumMacOSVersion { get; init; }
    public string? SignIdentity { get; init; }
    public string? Entitlements { get; init; }
    public bool Dmg { get; init; }
    public bool AppImage { get; init; }
    public bool Installer { get; init; }
}

/// <summary>
/// <c>awaui package</c>：<c>dotnet publish</c> 到中间目录，再按目标平台生成 macOS <c>.app</c>、Linux AppDir
/// 或 Windows 发布目录 + 应用清单 + Inno Setup 脚本（design/59 §4.3）。
/// <para>
/// 元数据文件全部由 <c>PackageGenerators.cs</c> 中的纯函数生成；发布与外部工具经 <see cref="IPackagePublisher"/> /
/// <see cref="IPackageToolRunner"/> 抽象，测试可以用伪造的发布目录验证完整布局。
/// codesign / hdiutil / appimagetool / iscc 只在显式请求且工具存在时调用，否则打印需要执行的命令。
/// </para>
/// </summary>
public sealed class PackageCommand
{
    const string DefaultConfiguration = "Release";

    readonly IPackagePublisher _publisher;
    readonly IPackageToolRunner _runner;

    public PackageCommand()
        : this(new DotnetPackagePublisher(ProcessPackageToolRunner.Instance), ProcessPackageToolRunner.Instance)
    {
    }

    internal PackageCommand(IPackagePublisher publisher, IPackageToolRunner runner)
    {
        _publisher = publisher ?? throw new ArgumentNullException(nameof(publisher));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
    }

    // ================================================================ 参数解析

    /// <summary>解析命令行并执行。</summary>
    public int Execute(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        if (args is null) throw new ArgumentNullException(nameof(args));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        PackageOptions? options = ParseArguments(args, output, error, out int exitCode);
        return options is null ? exitCode : Execute(options, output, error);
    }

    /// <summary>解析参数；返回 null 表示应直接以 <paramref name="exitCode"/> 退出（帮助或用法错误）。</summary>
    internal static PackageOptions? ParseArguments(IReadOnlyList<string> args, TextWriter output, TextWriter error, out int exitCode)
    {
        exitCode = CliApplication.ExitSuccess;
        string? targetPath = null;
        string? target = null, configuration = null, rid = null, framework = null, outputDirectory = null, publishDirectory = null;
        string? appId = null, name = null, version = null, executable = null, publisher = null, icon = null;
        string? categories = null, minMacOS = null, sign = null, entitlements = null;
        bool selfContained = true, aot = false, sizeOptimized = false, dmg = false, appImage = false, installer = false;
        var schemes = new List<string>();
        var extensions = new List<string>();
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
                string? value = null;
                int equals = arg.IndexOf('=');
                if (arg.StartsWith("--", StringComparison.Ordinal) && equals > 2)
                {
                    value = arg[(equals + 1)..];
                    arg = arg[..equals];
                }

                bool TakeValue(string description, out string result)
                {
                    if (value is not null)
                    {
                        result = value;
                        value = null;
                        return true;
                    }
                    if (++i >= args.Count)
                    {
                        error.WriteLine("awaui: 选项 " + arg + " 缺少" + description + "。");
                        result = string.Empty;
                        return false;
                    }
                    result = args[i];
                    return true;
                }

                string taken;
                switch (arg)
                {
                    case "-h":
                    case "--help":
                        output.Write(HelpText);
                        return null;
                    case "-t":
                    case "--target":
                        if (!TakeValue("目标平台（macos | linux | windows）", out taken)) return Fail(out exitCode);
                        target = taken;
                        break;
                    case "-c":
                    case "--configuration":
                        if (!TakeValue("配置名", out taken)) return Fail(out exitCode);
                        configuration = taken;
                        break;
                    case "-r":
                    case "--runtime":
                    case "--rid":
                        if (!TakeValue("运行时标识（RID）", out taken)) return Fail(out exitCode);
                        rid = taken;
                        break;
                    case "-f":
                    case "--framework":
                        if (!TakeValue("目标框架", out taken)) return Fail(out exitCode);
                        framework = taken;
                        break;
                    case "-o":
                    case "--output":
                        if (!TakeValue("目录", out taken)) return Fail(out exitCode);
                        outputDirectory = taken;
                        break;
                    case "--publish-dir":
                        if (!TakeValue("目录", out taken)) return Fail(out exitCode);
                        publishDirectory = taken;
                        break;
                    case "--self-contained":
                        selfContained = true;
                        break;
                    case "--no-self-contained":
                        selfContained = false;
                        break;
                    case "--aot":
                        aot = true;
                        break;
                    case "--size-optimized":
                        sizeOptimized = true;
                        break;
                    case "--app-id":
                        if (!TakeValue("应用标识", out taken)) return Fail(out exitCode);
                        appId = taken;
                        break;
                    case "--name":
                        if (!TakeValue("显示名称", out taken)) return Fail(out exitCode);
                        name = taken;
                        break;
                    case "--version":
                        if (!TakeValue("版本号", out taken)) return Fail(out exitCode);
                        version = taken;
                        break;
                    case "--exe":
                        if (!TakeValue("可执行文件名", out taken)) return Fail(out exitCode);
                        executable = taken;
                        break;
                    case "--publisher":
                        if (!TakeValue("发布者", out taken)) return Fail(out exitCode);
                        publisher = taken;
                        break;
                    case "--icon":
                        if (!TakeValue("图标文件", out taken)) return Fail(out exitCode);
                        icon = taken;
                        break;
                    case "--url-scheme":
                        if (!TakeValue("URL 协议名", out taken)) return Fail(out exitCode);
                        AddList(schemes, taken);
                        break;
                    case "--file-ext":
                        if (!TakeValue("文件扩展名", out taken)) return Fail(out exitCode);
                        AddList(extensions, taken);
                        break;
                    case "--category":
                        if (!TakeValue("分类", out taken)) return Fail(out exitCode);
                        categories = taken;
                        break;
                    case "--min-macos":
                        if (!TakeValue("macOS 版本", out taken)) return Fail(out exitCode);
                        minMacOS = taken;
                        break;
                    case "--sign":
                        if (!TakeValue("签名身份", out taken)) return Fail(out exitCode);
                        sign = taken;
                        break;
                    case "--entitlements":
                        if (!TakeValue("entitlements 文件", out taken)) return Fail(out exitCode);
                        entitlements = taken;
                        break;
                    case "--dmg":
                        dmg = true;
                        break;
                    case "--appimage":
                        appImage = true;
                        break;
                    case "--installer":
                        installer = true;
                        break;
                    default:
                        error.WriteLine("awaui: 未知选项 '" + arg + "'。");
                        error.Write(HelpText);
                        return Fail(out exitCode);
                }
                if (value is not null)
                {
                    error.WriteLine("awaui: 选项 " + arg + " 不接受值。");
                    return Fail(out exitCode);
                }
                continue;
            }

            if (targetPath is not null)
            {
                error.WriteLine("awaui: package 只接受一个项目文件或目录，多余参数 '" + arg + "'。");
                error.Write(HelpText);
                return Fail(out exitCode);
            }
            targetPath = arg;
        }

        return new PackageOptions(targetPath ?? Environment.CurrentDirectory)
        {
            Target = target,
            Configuration = configuration,
            RuntimeIdentifier = rid,
            Framework = framework,
            SelfContained = selfContained,
            NativeAot = aot,
            SizeOptimized = sizeOptimized,
            OutputDirectory = outputDirectory,
            PublishDirectory = publishDirectory,
            AppId = appId,
            Name = name,
            Version = version,
            Executable = executable,
            Publisher = publisher,
            Icon = icon,
            UrlSchemes = schemes,
            FileExtensions = extensions,
            Categories = categories,
            MinimumMacOSVersion = minMacOS,
            SignIdentity = sign,
            Entitlements = entitlements,
            Dmg = dmg,
            AppImage = appImage,
            Installer = installer,
        };

        static PackageOptions? Fail(out int code)
        {
            code = CliApplication.ExitFailure;
            return null;
        }

        static void AddList(List<string> list, string value)
        {
            foreach (string item in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                list.Add(item);
        }
    }

    // ================================================================ 执行

    public int Execute(PackageOptions options, TextWriter output, TextWriter error)
    {
        if (options is null) throw new ArgumentNullException(nameof(options));
        if (output is null) throw new ArgumentNullException(nameof(output));
        if (error is null) throw new ArgumentNullException(nameof(error));

        PackageTarget target;
        if (options.Target is null)
        {
            target = HostTarget();
        }
        else if (!TryParseTarget(options.Target, out target))
        {
            error.WriteLine("awaui: 不支持的 --target '" + options.Target + "'，仅支持 macos | linux | windows。");
            return CliApplication.ExitFailure;
        }

        string configuration = string.IsNullOrWhiteSpace(options.Configuration) ? DefaultConfiguration : options.Configuration.Trim();
        string rid = string.IsNullOrWhiteSpace(options.RuntimeIdentifier)
            ? DefaultRuntimeIdentifier(target, RuntimeInformation.OSArchitecture)
            : options.RuntimeIdentifier.Trim();
        if (!rid.StartsWith(RidPrefix(target) + "-", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("awaui: RID '" + rid + "' 与目标平台 " + TargetName(target) + " 不一致（应以 " + RidPrefix(target) + "- 开头）。");
            return CliApplication.ExitFailure;
        }

        if (!DevCommand.TryResolveProject(options.TargetPath, out string projectPath, out string projectDirectory, out string? resolveError))
        {
            error.WriteLine("awaui: " + resolveError);
            return CliApplication.ExitFailure;
        }

        WarnIgnoredOptions(options, target, error);
        if (options.NativeAot && target != HostTarget())
            error.WriteLine("awaui: 警告: NativeAOT 不支持跨操作系统发布；请在 " + TargetName(target) + " 上执行，或去掉 --aot。");
        if (options.SizeOptimized && !options.NativeAot)
            error.WriteLine("awaui: 警告: --size-optimized 仅在 NativeAOT 发布时生效；建议同时使用 --aot。");

        // 元数据：先静态读取 .csproj，再用 MSBuild 求值结果覆盖（可拿到 Directory.Build.props 中的 Version 等）。
        ProjectMetadata metadata;
        try
        {
            metadata = ProjectMetadata.ParseProjectXml(File.ReadAllText(projectPath), projectPath);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui: 无法读取项目文件 '" + projectPath + "': " + ex.Message);
            return CliApplication.ExitFailure;
        }

        string outputDirectory = Path.GetFullPath(options.OutputDirectory ?? Path.Combine(projectDirectory, "bin", configuration, "package", rid));
        string intermediateDirectory = Path.Combine(projectDirectory, "obj", "awaui-package", configuration, rid);
        var publishRequestTemplate = new PackagePublishRequest(projectPath, configuration, rid, Path.Combine(intermediateDirectory, "publish"))
        {
            Framework = string.IsNullOrWhiteSpace(options.Framework) ? null : options.Framework.Trim(),
            SelfContained = options.SelfContained,
            NativeAot = options.NativeAot,
            SizeOptimized = options.SizeOptimized,
        };

        ProjectMetadata? evaluated = _publisher.Evaluate(publishRequestTemplate, error);
        if (evaluated is not null) metadata = metadata.MergeWith(evaluated);

        if (!TryCreateAppInfo(options, metadata, out PackageAppInfo? app, out string? appError))
        {
            error.WriteLine("awaui: " + appError);
            return CliApplication.ExitFailure;
        }

        string? iconPath = null;
        if (options.Icon is not null)
        {
            iconPath = Path.GetFullPath(options.Icon);
            if (!File.Exists(iconPath))
            {
                error.WriteLine("awaui: 找不到图标文件 '" + options.Icon + "'。");
                return CliApplication.ExitFailure;
            }
        }
        else if (target == PackageTarget.Windows && metadata.ApplicationIcon is not null)
        {
            string projectIcon = Path.GetFullPath(Path.Combine(projectDirectory, metadata.ApplicationIcon));
            if (File.Exists(projectIcon)) iconPath = projectIcon;
        }

        string? entitlements = null;
        if (options.Entitlements is not null)
        {
            entitlements = Path.GetFullPath(options.Entitlements);
            if (!File.Exists(entitlements))
            {
                error.WriteLine("awaui: 找不到 entitlements 文件 '" + options.Entitlements + "'。");
                return CliApplication.ExitFailure;
            }
        }

        string publishDirectory;
        try
        {
            Directory.CreateDirectory(outputDirectory);
            if (options.PublishDirectory is not null)
            {
                publishDirectory = Path.GetFullPath(options.PublishDirectory);
                if (!Directory.Exists(publishDirectory))
                {
                    error.WriteLine("awaui: 找不到发布目录 '" + options.PublishDirectory + "'。");
                    return CliApplication.ExitFailure;
                }
                output.WriteLine("[awaui] 使用已有发布目录: " + publishDirectory);
            }
            else
            {
                publishDirectory = publishRequestTemplate.OutputDirectory;
                // 中间目录归本命令所有：清空以免上一次发布（如切换 AOT）残留文件混入包中。
                PackageFiles.ResetDirectory(publishDirectory);

                string? manifest = null;
                if (target == PackageTarget.Windows && metadata.ApplicationManifest is null)
                {
                    // 项目未自带清单时，把生成的清单嵌入 apphost / NativeAOT 可执行文件。
                    manifest = Path.Combine(intermediateDirectory, app!.ExecutableName + ".manifest");
                    PackageFiles.WriteText(manifest, WindowsManifestGenerator.Generate(app));
                }

                var request = new PackagePublishRequest(projectPath, configuration, rid, publishDirectory)
                {
                    Framework = publishRequestTemplate.Framework,
                    SelfContained = options.SelfContained,
                    NativeAot = options.NativeAot,
                    SizeOptimized = options.SizeOptimized,
                    ApplicationManifest = manifest,
                };
                output.WriteLine("[awaui] 发布 " + projectPath + "（" + configuration + " / " + rid +
                                  (options.NativeAot ? " / NativeAOT" : "") +
                                  (options.SizeOptimized ? " / SizeOptimized" : "") + "）…");
                int publishExit = _publisher.Publish(request, output, error);
                if (publishExit != CliApplication.ExitSuccess)
                {
                    error.WriteLine("awaui: dotnet publish 失败，未生成包。");
                    return CliApplication.ExitFailure;
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui: " + ex.Message);
            return CliApplication.ExitFailure;
        }

        string executableFile = app!.ExecutableName + (target == PackageTarget.Windows ? ".exe" : "");
        if (!File.Exists(Path.Combine(publishDirectory, executableFile)))
        {
            error.WriteLine("awaui: 发布目录中没有可执行文件 '" + executableFile + "'（" + publishDirectory + "）。" +
                            "确认项目是可执行项目且使用了 apphost，或用 --exe 指定可执行文件名。");
            return CliApplication.ExitFailure;
        }

        var context = new PackageLayoutContext(app, publishDirectory, outputDirectory, rid, _runner, output, error)
        {
            IconPath = iconPath,
            NativeAot = options.NativeAot,
            SignIdentity = options.SignIdentity,
            EntitlementsPath = entitlements,
            CreateDmg = options.Dmg,
            CreateAppImage = options.AppImage,
            CreateInstaller = options.Installer,
        };

        output.WriteLine("[awaui] 打包 " + app.DisplayName + " " + app.Version + "（" + app.AppId + "）→ " + TargetName(target));
        try
        {
            return target switch
            {
                PackageTarget.MacOS => MacAppBundleBuilder.Build(context),
                PackageTarget.Linux => LinuxAppDirBuilder.Build(context),
                _ => WindowsPackageBuilder.Build(context),
            };
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error.WriteLine("awaui: 生成包失败: " + ex.Message);
            return CliApplication.ExitFailure;
        }
    }

    /// <summary>由选项与项目元数据组装并校验 <see cref="PackageAppInfo"/>。</summary>
    internal static bool TryCreateAppInfo(PackageOptions options, ProjectMetadata metadata, out PackageAppInfo? app, out string? error)
    {
        app = null;
        error = null;

        string executable = (options.Executable ?? metadata.AssemblyName ?? string.Empty).Trim();
        if (executable.Length == 0 || executable.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || executable.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            error = "无效的可执行文件名 '" + executable + "'。";
            return false;
        }
        if (executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) executable = executable[..^4];

        string appId = (options.AppId ?? metadata.ApplicationId ?? PackageNames.DefaultAppId(executable)).Trim();
        if (!PackageNames.IsValidAppId(appId))
        {
            error = "无效的应用标识 '" + appId + "'" + (options.AppId is null ? "（来自项目 ApplicationId）" : "") +
                    "：应为反向域名形式，只含字母、数字、连字符与点（如 com.example.myapp）。";
            return false;
        }

        string displayName = (options.Name ?? metadata.Title ?? executable).Trim();
        if (displayName.Length == 0) displayName = executable;
        string version = (options.Version ?? metadata.Version ?? "1.0.0").Trim();
        if (version.Length == 0 || !char.IsAsciiDigit(version[0]))
        {
            error = "无效的版本号 '" + version + "'：应以数字开头（如 1.2.3 或 1.2.3-beta.1）。";
            return false;
        }

        var schemes = new List<string>();
        foreach (string raw in options.UrlSchemes)
        {
            if (!PackageNames.TryNormalizeUrlScheme(raw, out string scheme))
            {
                error = "无效的 URL 协议名 '" + raw + "'：应以字母开头，只含字母、数字与 + - .。";
                return false;
            }
            if (!schemes.Contains(scheme)) schemes.Add(scheme);
        }

        var associations = new List<PackageFileAssociation>();
        foreach (string raw in options.FileExtensions)
        {
            if (!PackageNames.TryParseFileAssociation(raw, displayName, out PackageFileAssociation? association, out string? associationError))
            {
                error = associationError;
                return false;
            }
            if (!associations.Exists(a => a.Extension == association!.Extension)) associations.Add(association!);
        }

        string minMacOS = (options.MinimumMacOSVersion ?? "12.0").Trim();
        if (PackageNames.NumericVersion(minMacOS, 1, 3) != minMacOS)
        {
            error = "无效的 --min-macos '" + minMacOS + "'（应形如 12.0）。";
            return false;
        }

        app = new PackageAppInfo(appId, displayName, executable, version, schemes, associations)
        {
            Publisher = string.IsNullOrWhiteSpace(options.Publisher) ? metadata.Publisher : options.Publisher.Trim(),
            Description = metadata.Description,
            Copyright = metadata.Copyright,
            Categories = LinuxDesktopEntryGenerator.NormalizeCategories(options.Categories ?? "Utility;"),
            MinimumMacOSVersion = minMacOS,
        };
        return true;
    }

    static void WarnIgnoredOptions(PackageOptions options, PackageTarget target, TextWriter error)
    {
        void Warn(bool present, string option, PackageTarget applies)
        {
            if (present && target != applies)
                error.WriteLine("awaui: 警告: " + option + " 仅对 --target " + TargetName(applies) + " 生效，已忽略。");
        }

        Warn(options.SignIdentity is not null, "--sign", PackageTarget.MacOS);
        Warn(options.Entitlements is not null, "--entitlements", PackageTarget.MacOS);
        Warn(options.Dmg, "--dmg", PackageTarget.MacOS);
        Warn(options.MinimumMacOSVersion is not null, "--min-macos", PackageTarget.MacOS);
        Warn(options.AppImage, "--appimage", PackageTarget.Linux);
        Warn(options.Categories is not null, "--category", PackageTarget.Linux);
        Warn(options.Installer, "--installer", PackageTarget.Windows);
    }

    internal static bool TryParseTarget(string value, out PackageTarget target)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "macos":
            case "mac":
            case "osx":
                target = PackageTarget.MacOS;
                return true;
            case "linux":
                target = PackageTarget.Linux;
                return true;
            case "windows":
            case "win":
                target = PackageTarget.Windows;
                return true;
            default:
                target = default;
                return false;
        }
    }

    internal static PackageTarget HostTarget() =>
        OperatingSystem.IsWindows() ? PackageTarget.Windows
        : OperatingSystem.IsMacOS() ? PackageTarget.MacOS
        : PackageTarget.Linux;

    internal static string TargetName(PackageTarget target) => target switch
    {
        PackageTarget.MacOS => "macos",
        PackageTarget.Linux => "linux",
        _ => "windows",
    };

    static string RidPrefix(PackageTarget target) => target switch
    {
        PackageTarget.MacOS => "osx",
        PackageTarget.Linux => "linux",
        _ => "win",
    };

    /// <summary>按目标平台与本机架构推导默认 RID（如 osx-arm64、linux-x64、win-x64）。</summary>
    internal static string DefaultRuntimeIdentifier(PackageTarget target, Architecture architecture)
    {
        string arch = architecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64",
        };
        return RidPrefix(target) + "-" + arch;
    }

    // ================================================================ 帮助

    internal const string HelpText =
        "用法: awaui package [选项] [项目或目录]\n" +
        "\n" +
        "用 dotnet publish 发布桌面应用，再按目标平台生成分发布局:\n" +
        "  macos    <名称>.app（Info.plist、图标、URL 协议 / 文件关联），可选 codesign 签名与 .dmg\n" +
        "  linux    <名称>.AppDir（AppRun、.desktop、hicolor 图标、MIME 定义），可选 AppImage\n" +
        "  windows  app/ 发布目录 + 应用清单 .manifest + Inno Setup .iss 脚本，可选编译安装包\n" +
        "\n" +
        "选项:\n" +
        "  -t, --target <平台>            macos | linux | windows（默认当前系统）\n" +
        "  -c, --configuration <配置>     生成配置（默认 Release）\n" +
        "  -r, --runtime <RID>            运行时标识（默认按目标平台与本机架构，如 osx-arm64）\n" +
        "  -f, --framework <框架>         目标框架（多目标项目必填其一）\n" +
        "      --self-contained           独立发布，包含 .NET 运行时（默认）\n" +
        "      --no-self-contained        依赖框架发布\n" +
        "      --aot                      NativeAOT 发布（使用项目级 NativeAot 开关，需在目标系统上执行）\n" +
        "      --size-optimized           NativeAOT 体积预设（建议与 --aot 一起使用）\n" +
        "  -o, --output <目录>            包输出目录（默认 <项目>/bin/<配置>/package/<RID>）\n" +
        "      --publish-dir <目录>       使用已有的发布目录，跳过 dotnet publish\n" +
        "      --app-id <标识>            应用标识（默认项目 ApplicationId，否则 com.example.<程序集名>）\n" +
        "      --name <名称>              显示名称（默认 ApplicationTitle / Product / 程序集名）\n" +
        "      --version <版本>           版本号（默认项目 ApplicationDisplayVersion / Version，否则 1.0.0）\n" +
        "      --exe <名称>               可执行文件名（默认程序集名）\n" +
        "      --publisher <名称>         发布者（默认项目 Company / Authors）\n" +
        "      --icon <文件>              图标: macOS .icns（.png 在有 sips/iconutil 时自动转换）、Linux .png/.svg、Windows .ico\n" +
        "      --url-scheme <协议>        注册 URL 协议，如 myapp（可重复或用逗号分隔）\n" +
        "      --file-ext <扩展名[=MIME]> 注册文件关联（可重复或用逗号分隔）；未给 MIME 时使用 application/x-<扩展名>\n" +
        "                                 并视为本应用自定义类型（Linux 写入 shared-mime-info 定义）\n" +
        "      --category <分类>          Linux .desktop 的 Categories（默认 Utility;）\n" +
        "      --min-macos <版本>         Info.plist 的 LSMinimumSystemVersion（默认 12.0）\n" +
        "      --sign <身份>              macOS: codesign --deep --force --options runtime 签名\n" +
        "      --entitlements <文件>      macOS: 签名使用的 entitlements（默认按 CoreCLR JIT 需要生成）\n" +
        "      --dmg                      macOS: 用 hdiutil 生成 .dmg\n" +
        "      --appimage                 Linux: 用 appimagetool 生成 .AppImage\n" +
        "      --installer                Windows: 用 iscc 编译 Inno Setup 安装包\n" +
        "  -h, --help                     显示帮助\n" +
        "\n" +
        "默认不把托管 PDB 与原生调试符号复制进分发目录。\n" +
        "未找到 codesign / hdiutil / appimagetool / iscc 时只生成布局并打印需要执行的命令。\n" +
        "\n" +
        "示例:\n" +
        "  awaui package --target macos --url-scheme myapp --file-ext mydoc --icon App.icns --dmg\n" +
        "  awaui package -t linux -r linux-x64 --icon icon.png --appimage\n" +
        "  awaui package -t windows --icon App.ico --installer samples/TodoApp\n";
}
