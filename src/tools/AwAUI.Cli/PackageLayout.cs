using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AwAUI.Cli;

// ==================================================================== 外部进程抽象

/// <summary>一次外部工具调用（测试可检查参数而不真正启动进程）。</summary>
internal sealed class PackageToolInvocation
{
    public PackageToolInvocation(string fileName, string workingDirectory)
    {
        FileName = fileName;
        WorkingDirectory = workingDirectory;
    }

    public string FileName { get; }
    public string WorkingDirectory { get; }
    public List<string> Arguments { get; } = new();

    /// <summary>值为 null 表示从子进程环境中移除该变量。</summary>
    public Dictionary<string, string?> Environment { get; } = new(StringComparer.Ordinal);

    /// <summary>以便于复制执行的形式显示命令行。</summary>
    public override string ToString()
    {
        var sb = new StringBuilder(PackageToolText.QuoteArgument(FileName));
        foreach (string arg in Arguments) sb.Append(' ').Append(PackageToolText.QuoteArgument(arg));
        return sb.ToString();
    }
}

/// <summary>查找并运行外部工具（codesign / hdiutil / sips / iconutil / appimagetool / iscc / dotnet）。</summary>
internal interface IPackageToolRunner
{
    /// <summary>在 PATH 中查找工具，找不到返回 null。</summary>
    string? FindTool(string name);

    /// <summary>运行工具并把输出逐行写到 <paramref name="output"/> / <paramref name="error"/>，返回进程退出码。</summary>
    int Run(PackageToolInvocation invocation, TextWriter output, TextWriter error);
}

/// <summary>发布与项目求值的抽象：测试用假实现写出伪造的发布目录，不调用 dotnet publish。</summary>
internal interface IPackagePublisher
{
    /// <summary>用 MSBuild 求值读取项目属性；失败时返回 null（调用方退回静态读取的结果）。</summary>
    ProjectMetadata? Evaluate(PackagePublishRequest request, TextWriter error);

    /// <summary>执行发布，返回 CLI 退出码。</summary>
    int Publish(PackagePublishRequest request, TextWriter output, TextWriter error);
}

/// <summary><c>dotnet publish</c> 的参数。</summary>
internal sealed class PackagePublishRequest
{
    public PackagePublishRequest(string projectPath, string configuration, string runtimeIdentifier, string outputDirectory)
    {
        ProjectPath = projectPath;
        Configuration = configuration;
        RuntimeIdentifier = runtimeIdentifier;
        OutputDirectory = outputDirectory;
    }

    public string ProjectPath { get; }
    public string Configuration { get; }
    public string RuntimeIdentifier { get; }
    public string OutputDirectory { get; }
    public string? Framework { get; init; }
    public bool SelfContained { get; init; } = true;
    public bool NativeAot { get; init; }
    public bool SizeOptimized { get; init; }

    /// <summary>要嵌入 apphost 的 Windows 应用清单（仅 Windows 目标，项目未自带清单时设置）。</summary>
    public string? ApplicationManifest { get; init; }

    public List<string> ToPublishArguments()
    {
        var args = new List<string>
        {
            "publish",
            ProjectPath,
            "-c", Configuration,
            "-r", RuntimeIdentifier,
            "--self-contained", SelfContained || NativeAot ? "true" : "false",
            "-o", OutputDirectory,
            "--nologo",
        };
        if (!string.IsNullOrWhiteSpace(Framework))
        {
            args.Add("-f");
            args.Add(Framework);
        }
        // NativeAot is a custom project switch consumed by AwAUI.Desktop/buildTransitive.
        // Do not pass PublishAot as a global property: it propagates into netstandard2.0
        // source-generator projects and fails with NETSDK1207.
        if (NativeAot) args.Add("-p:NativeAot=true");
        if (SizeOptimized) args.Add("-p:SizeOptimized=true");
        if (!string.IsNullOrEmpty(ApplicationManifest)) args.Add("-p:ApplicationManifest=" + ApplicationManifest);
        return args;
    }

    public List<string> ToEvaluateArguments()
    {
        var args = new List<string> { "msbuild", ProjectPath, "-nologo" };
        foreach (string name in ProjectMetadata.EvaluatedPropertyNames) args.Add("-getProperty:" + name);
        args.Add("-p:Configuration=" + Configuration);
        args.Add("-p:RuntimeIdentifier=" + RuntimeIdentifier);
        if (NativeAot) args.Add("-p:NativeAot=true");
        if (SizeOptimized) args.Add("-p:SizeOptimized=true");
        if (!string.IsNullOrWhiteSpace(Framework)) args.Add("-p:TargetFramework=" + Framework);
        return args;
    }
}

/// <summary>通过 <c>dotnet publish</c> / <c>dotnet msbuild -getProperty</c> 实现的发布器。</summary>
internal sealed class DotnetPackagePublisher : IPackagePublisher
{
    readonly IPackageToolRunner _runner;

    public DotnetPackagePublisher(IPackageToolRunner runner) => _runner = runner;

    public ProjectMetadata? Evaluate(PackagePublishRequest request, TextWriter error)
    {
        PackageToolInvocation invocation = CreateInvocation(request, request.ToEvaluateArguments());
        using var captured = new StringWriter();
        using var ignored = new StringWriter();
        int exit;
        try
        {
            exit = _runner.Run(invocation, captured, ignored);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            return null;
        }
        if (exit != 0) return null;
        return ParseEvaluation(captured.ToString(), Path.GetFileNameWithoutExtension(request.ProjectPath));
    }

    /// <summary>解析 <c>-getProperty</c> 输出的 JSON（<c>{"Properties":{...}}</c>）。</summary>
    internal static ProjectMetadata? ParseEvaluation(string json, string fallbackAssemblyName)
    {
        int start = json.IndexOf('{');
        if (start < 0) return null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(json[start..]);
            if (!document.RootElement.TryGetProperty("Properties", out JsonElement properties) ||
                properties.ValueKind != JsonValueKind.Object)
            {
                return null;
            }
            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in properties.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                    values[property.Name] = property.Value.GetString() ?? string.Empty;
            }
            return ProjectMetadata.FromProperties(values, fallbackAssemblyName);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public int Publish(PackagePublishRequest request, TextWriter output, TextWriter error)
    {
        PackageToolInvocation invocation = CreateInvocation(request, request.ToPublishArguments());
        output.WriteLine("[awaui] " + invocation);
        try
        {
            return _runner.Run(invocation, output, error) == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            error.WriteLine("awaui: 无法启动 dotnet publish: " + ex.Message);
            return CliApplication.ExitFailure;
        }
    }

    static PackageToolInvocation CreateInvocation(PackagePublishRequest request, List<string> arguments)
    {
        var invocation = new PackageToolInvocation("dotnet", Path.GetDirectoryName(request.ProjectPath) ?? System.Environment.CurrentDirectory);
        invocation.Arguments.AddRange(arguments);
        invocation.Environment["DOTNET_NOLOGO"] = "1";
        invocation.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        invocation.Environment["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0";
        invocation.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        foreach (string name in DotnetBuildEnvironment.InheritedVariables)
            invocation.Environment[name] = null;
        return invocation;
    }
}

/// <summary>真实进程实现。</summary>
internal sealed class ProcessPackageToolRunner : IPackageToolRunner
{
    public static readonly ProcessPackageToolRunner Instance = new();

    public string? FindTool(string name)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathEnv)) return null;

        string[] candidates = OperatingSystem.IsWindows()
            ? new[] { name + ".exe", name + ".cmd", name + ".bat", name }
            : new[] { name };
        foreach (string directory in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (string candidate in candidates)
            {
                try
                {
                    string full = Path.Combine(directory.Trim(), candidate);
                    if (File.Exists(full)) return full;
                }
                catch (ArgumentException)
                {
                }
            }
        }
        return null;
    }

    public int Run(PackageToolInvocation invocation, TextWriter output, TextWriter error)
    {
        var startInfo = new ProcessStartInfo(invocation.FileName)
        {
            WorkingDirectory = invocation.WorkingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string arg in invocation.Arguments) startInfo.ArgumentList.Add(arg);
        foreach (var pair in invocation.Environment)
        {
            if (pair.Value is null) startInfo.Environment.Remove(pair.Key);
            else startInfo.Environment[pair.Key] = pair.Value;
        }

        var gate = new object();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (gate) output.WriteLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (gate) error.WriteLine(e.Data); };
        if (!process.Start()) throw new InvalidOperationException("无法启动 " + invocation.FileName + "。");
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        return process.ExitCode;
    }
}

internal static class PackageToolText
{
    /// <summary>显示用的参数引用（含空白或引号时加双引号）。</summary>
    public static string QuoteArgument(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"', '\'' }) < 0) return arg;
        return "\"" + arg.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}

// ==================================================================== 布局

/// <summary>各平台布局共用的输入。</summary>
internal sealed class PackageLayoutContext
{
    public PackageLayoutContext(
        PackageAppInfo app,
        string publishDirectory,
        string outputDirectory,
        string runtimeIdentifier,
        IPackageToolRunner runner,
        TextWriter output,
        TextWriter error)
    {
        App = app;
        PublishDirectory = publishDirectory;
        OutputDirectory = outputDirectory;
        RuntimeIdentifier = runtimeIdentifier;
        Runner = runner;
        Output = output;
        Error = error;
    }

    public PackageAppInfo App { get; }
    public string PublishDirectory { get; }
    public string OutputDirectory { get; }
    public string RuntimeIdentifier { get; }
    public IPackageToolRunner Runner { get; }
    public TextWriter Output { get; }
    public TextWriter Error { get; }
    public string? IconPath { get; init; }
    public bool NativeAot { get; init; }
    public string? SignIdentity { get; init; }
    public string? EntitlementsPath { get; init; }
    public bool CreateDmg { get; init; }
    public bool CreateAppImage { get; init; }
    public bool CreateInstaller { get; init; }

    public void Info(string message) => Output.WriteLine("[awaui] " + message);

    public void Warn(string message) => Error.WriteLine("awaui: 警告: " + message);

    /// <summary>运行外部工具；工具不存在时打印需要执行的命令并返回 null。</summary>
    public int? RunTool(string toolName, string installHint, Action<PackageToolInvocation> configure)
    {
        string? tool = Runner.FindTool(toolName);
        var invocation = new PackageToolInvocation(tool ?? toolName, OutputDirectory);
        configure(invocation);
        if (tool is null)
        {
            Warn("未找到 " + toolName + "（" + installHint + "）。可在具备该工具的环境中手动执行:\n  " + invocation);
            return null;
        }
        Info(invocation.ToString());
        int exit;
        try
        {
            exit = Runner.Run(invocation, Output, Error);
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
        {
            Error.WriteLine("awaui: 无法启动 " + toolName + ": " + ex.Message);
            return CliApplication.ExitFailure;
        }
        if (exit != 0) Error.WriteLine("awaui: " + toolName + " 失败（退出码 " + exit + "）。");
        return exit == 0 ? CliApplication.ExitSuccess : CliApplication.ExitFailure;
    }
}

/// <summary>布局共用的文件操作。</summary>
internal static class PackageFiles
{
    /// <summary>
    /// 把发布目录复制到分发布局。默认跳过调试符号（<c>*.dSYM</c>、<c>*.dbg</c>、<c>*.pdb</c>）：
    /// 这些文件体积大，且 .dSYM 放进 .app 会干扰 codesign；需要符号时应从发布目录单独归档。
    /// </summary>
    public static void CopyPublishOutput(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.GetDirectories(source))
        {
            string name = Path.GetFileName(directory);
            if (name.EndsWith(".dSYM", StringComparison.OrdinalIgnoreCase)) continue;
            CopyPublishOutput(directory, Path.Combine(destination, name));
        }
        foreach (string file in Directory.GetFiles(source))
        {
            string name = Path.GetFileName(file);
            if (name.EndsWith(".dbg", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
            File.Copy(file, Path.Combine(destination, name), overwrite: true);
        }
    }

    /// <summary>删除上一次生成的布局目录（只针对本命令拥有的目标路径）。</summary>
    public static void ResetDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        Directory.CreateDirectory(path);
    }

    /// <summary><paramref name="child"/> 是否等于或位于 <paramref name="parent"/> 之下。</summary>
    public static bool IsSameOrUnder(string child, string parent)
    {
        string c = Path.TrimEndingDirectorySeparator(Path.GetFullPath(child));
        string p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(c, p, comparison) || c.StartsWith(p + Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>在类 Unix 构建机上给文件加可执行位（Windows 构建机上无法设置，由调用方提示）。</summary>
    public static void MakeExecutable(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path)) return;
        UnixFileMode mode = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute
            | UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }

    public static void WriteText(string path, string content)
    {
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    /// <summary>读取 PNG 的宽高（IHDR），不是 PNG 时返回 null。</summary>
    public static (int Width, int Height)? ReadPngSize(string path)
    {
        Span<byte> header = stackalloc byte[24];
        using FileStream stream = File.OpenRead(path);
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length) return null;
        ReadOnlySpan<byte> signature = stackalloc byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        if (!header[..8].SequenceEqual(signature)) return null;
        int width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
        int height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];
        return width > 0 && height > 0 ? (width, height) : null;
    }
}

/// <summary>macOS <c>.app</c> Bundle 布局、签名与 .dmg。</summary>
internal static class MacAppBundleBuilder
{
    static readonly int[] s_iconSizes = { 16, 32, 128, 256, 512 };

    public static int Build(PackageLayoutContext context)
    {
        PackageAppInfo app = context.App;
        string bundle = Path.Combine(context.OutputDirectory, app.FileSystemName + ".app");
        if (PackageFiles.IsSameOrUnder(context.PublishDirectory, bundle))
        {
            context.Error.WriteLine("awaui: 发布目录不能位于要生成的 " + bundle + " 内。");
            return CliApplication.ExitFailure;
        }

        string contents = Path.Combine(bundle, "Contents");
        string macOS = Path.Combine(contents, "MacOS");
        string resources = Path.Combine(contents, "Resources");
        PackageFiles.ResetDirectory(bundle);
        PackageFiles.CopyPublishOutput(context.PublishDirectory, macOS);
        Directory.CreateDirectory(resources);
        PackageFiles.MakeExecutable(Path.Combine(macOS, app.ExecutableName));

        string? iconFileName = PrepareIcon(context, resources);
        PackageFiles.WriteText(Path.Combine(contents, "Info.plist"), MacInfoPlistGenerator.Generate(app, iconFileName));
        PackageFiles.WriteText(Path.Combine(contents, "PkgInfo"), "APPL????");
        context.Info("已生成 " + bundle);

        if (!string.IsNullOrWhiteSpace(context.SignIdentity))
        {
            string? entitlements = context.EntitlementsPath;
            if (entitlements is null && !context.NativeAot)
            {
                entitlements = Path.Combine(context.OutputDirectory, app.ExecutableName + ".entitlements");
                PackageFiles.WriteText(entitlements, MacEntitlementsGenerator.Generate(requiresJit: true));
            }
            int? signed = context.RunTool("codesign", "需要 macOS 与 Xcode Command Line Tools", invocation =>
            {
                invocation.Arguments.AddRange(new[] { "--deep", "--force", "--options", "runtime", "--timestamp" });
                if (entitlements is not null)
                {
                    invocation.Arguments.Add("--entitlements");
                    invocation.Arguments.Add(entitlements);
                }
                invocation.Arguments.Add("--sign");
                invocation.Arguments.Add(context.SignIdentity!);
                invocation.Arguments.Add(bundle);
            });
            if (signed == CliApplication.ExitFailure) return CliApplication.ExitFailure;
        }
        else
        {
            context.Info("未签名：分发前用 --sign \"Developer ID Application: …\" 签名并公证（notarytool）。");
        }

        if (context.CreateDmg)
        {
            string dmg = Path.Combine(context.OutputDirectory, app.FileSystemName + "-" + app.Version + ".dmg");
            int? created = context.RunTool("hdiutil", "需要 macOS", invocation =>
            {
                // ULMO（LZMA）比 UDZO（zlib）小约三成；需要 macOS 10.15，低于 .NET 支持的最低系统版本
                invocation.Arguments.AddRange(new[] { "create", "-volname", app.DisplayName, "-srcfolder", bundle, "-ov", "-format", "ULMO", dmg });
            });
            if (created == CliApplication.ExitFailure) return CliApplication.ExitFailure;
            if (created == CliApplication.ExitSuccess) context.Info("已生成 " + dmg);
        }
        return CliApplication.ExitSuccess;
    }

    /// <summary>准备 .icns：直接复制 .icns；.png 在有 sips 与 iconutil 时转换。返回 Resources 下的文件名。</summary>
    static string? PrepareIcon(PackageLayoutContext context, string resources)
    {
        string? icon = context.IconPath;
        if (icon is null) return null;

        string iconFileName = context.App.ExecutableName + ".icns";
        string destination = Path.Combine(resources, iconFileName);
        string extension = Path.GetExtension(icon);
        if (extension.Equals(".icns", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(icon, destination, overwrite: true);
            return iconFileName;
        }
        if (!extension.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            context.Warn("macOS 图标需要 .icns（或可转换的 .png），已忽略 " + icon + "。");
            return null;
        }

        string? sips = context.Runner.FindTool("sips");
        string? iconutil = context.Runner.FindTool("iconutil");
        if (sips is null || iconutil is null)
        {
            context.Warn("把 .png 转换为 .icns 需要 macOS 的 sips 与 iconutil；已忽略图标。可预先用 iconutil -c icns 生成 .icns 再传给 --icon。");
            return null;
        }

        string iconset = Path.Combine(context.OutputDirectory, context.App.ExecutableName + ".iconset");
        try
        {
            PackageFiles.ResetDirectory(iconset);
            foreach (int size in s_iconSizes)
            {
                foreach (int scale in new[] { 1, 2 })
                {
                    int pixels = size * scale;
                    string name = "icon_" + size + "x" + size + (scale == 2 ? "@2x" : "") + ".png";
                    var resize = new PackageToolInvocation(sips, context.OutputDirectory);
                    resize.Arguments.AddRange(new[] { "-z", pixels.ToString(System.Globalization.CultureInfo.InvariantCulture), pixels.ToString(System.Globalization.CultureInfo.InvariantCulture), icon, "--out", Path.Combine(iconset, name) });
                    if (context.Runner.Run(resize, TextWriter.Null, context.Error) != 0)
                    {
                        context.Warn("sips 缩放图标失败，已忽略图标。");
                        return null;
                    }
                }
            }
            var convert = new PackageToolInvocation(iconutil, context.OutputDirectory);
            convert.Arguments.AddRange(new[] { "-c", "icns", iconset, "-o", destination });
            if (context.Runner.Run(convert, context.Output, context.Error) != 0 || !File.Exists(destination))
            {
                context.Warn("iconutil 生成 .icns 失败，已忽略图标。");
                return null;
            }
            return iconFileName;
        }
        catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception || ex is IOException)
        {
            context.Warn("转换图标失败: " + ex.Message);
            return null;
        }
        finally
        {
            try { if (Directory.Exists(iconset)) Directory.Delete(iconset, recursive: true); }
            catch (IOException) { }
        }
    }
}

/// <summary>Linux AppDir 布局与可选 AppImage。</summary>
internal static class LinuxAppDirBuilder
{
    public static int Build(PackageLayoutContext context)
    {
        PackageAppInfo app = context.App;
        string appDir = Path.Combine(context.OutputDirectory, app.FileSystemName + ".AppDir");
        if (PackageFiles.IsSameOrUnder(context.PublishDirectory, appDir))
        {
            context.Error.WriteLine("awaui: 发布目录不能位于要生成的 " + appDir + " 内。");
            return CliApplication.ExitFailure;
        }

        PackageFiles.ResetDirectory(appDir);
        string bin = Path.Combine(appDir, "usr", "bin");
        PackageFiles.CopyPublishOutput(context.PublishDirectory, bin);
        PackageFiles.MakeExecutable(Path.Combine(bin, app.ExecutableName));

        string appRun = Path.Combine(appDir, "AppRun");
        PackageFiles.WriteText(appRun, LinuxAppRunGenerator.Generate(app.ExecutableName));
        PackageFiles.MakeExecutable(appRun);

        string? iconName = PrepareIcon(context, appDir);
        string desktop = LinuxDesktopEntryGenerator.Generate(app, iconName);
        PackageFiles.WriteText(Path.Combine(appDir, app.AppId + ".desktop"), desktop);
        PackageFiles.WriteText(Path.Combine(appDir, "usr", "share", "applications", app.AppId + ".desktop"), desktop);

        string? mime = LinuxMimeInfoGenerator.Generate(app);
        if (mime is not null)
            PackageFiles.WriteText(Path.Combine(appDir, "usr", "share", "mime", "packages", app.AppId + ".xml"), mime);

        if (OperatingSystem.IsWindows())
            context.Warn("在 Windows 上无法设置可执行位；请在 Linux 上对 AppRun 与 usr/bin/" + app.ExecutableName + " 执行 chmod +x。");
        context.Info("已生成 " + appDir);

        if (context.CreateAppImage)
        {
            string arch = AppImageArch(context.RuntimeIdentifier);
            string appImage = Path.Combine(context.OutputDirectory, app.FileSystemName.Replace(' ', '_') + "-" + app.Version + "-" + arch + ".AppImage");
            if (iconName is null)
                context.Warn("appimagetool 要求 AppDir 根目录有 .desktop 中 Icon= 指向的图标；请用 --icon 提供 .png/.svg。");
            int? created = context.RunTool("appimagetool", "从 https://github.com/AppImage/appimagetool 获取并加入 PATH", invocation =>
            {
                invocation.Environment["ARCH"] = arch;
                invocation.Arguments.Add(appDir);
                invocation.Arguments.Add(appImage);
            });
            if (created == CliApplication.ExitFailure) return CliApplication.ExitFailure;
            if (created == CliApplication.ExitSuccess) context.Info("已生成 " + appImage);
        }
        return CliApplication.ExitSuccess;
    }

    /// <summary>RID 架构到 AppImage ARCH 名称。</summary>
    internal static string AppImageArch(string rid)
    {
        if (rid.EndsWith("-arm64", StringComparison.OrdinalIgnoreCase)) return "aarch64";
        if (rid.EndsWith("-x86", StringComparison.OrdinalIgnoreCase)) return "i686";
        if (rid.EndsWith("-arm", StringComparison.OrdinalIgnoreCase)) return "armhf";
        return "x86_64";
    }

    static readonly int[] s_hicolorSizes = { 16, 22, 24, 32, 48, 64, 96, 128, 256, 512 };

    /// <summary>
    /// hicolor 主题只索引固定尺寸目录（index.theme）：取不超过图标较大边的最大标准尺寸，
    /// 更大的图标（如 1024）归到 512x512，由图标主题按需缩放。
    /// </summary>
    internal static string HicolorSizeDirectory(int width, int height)
    {
        int edge = Math.Max(width, height);
        int chosen = s_hicolorSizes[0];
        foreach (int size in s_hicolorSizes)
        {
            if (size <= edge) chosen = size;
        }
        return chosen + "x" + chosen;
    }

    /// <summary>图标放进 hicolor 主题目录，并在 AppDir 根目录放一份（含 .DirIcon）。返回图标名或 null。</summary>
    static string? PrepareIcon(PackageLayoutContext context, string appDir)
    {
        string? icon = context.IconPath;
        string iconName = context.App.AppId;
        if (icon is null)
        {
            context.Info("未提供图标（--icon .png/.svg）；.desktop 不写 Icon。");
            return null;
        }

        string extension = Path.GetExtension(icon).ToLowerInvariant();
        string themeDirectory;
        if (extension == ".svg")
        {
            themeDirectory = "scalable";
        }
        else if (extension == ".png")
        {
            (int Width, int Height)? size = PackageFiles.ReadPngSize(icon);
            if (size is null)
            {
                context.Warn(icon + " 不是有效的 PNG，已忽略图标。");
                return null;
            }
            themeDirectory = HicolorSizeDirectory(size.Value.Width, size.Value.Height);
        }
        else
        {
            context.Warn("Linux 图标需要 .png 或 .svg，已忽略 " + icon + "。");
            return null;
        }

        string themed = Path.Combine(appDir, "usr", "share", "icons", "hicolor", themeDirectory, "apps", iconName + extension);
        Directory.CreateDirectory(Path.GetDirectoryName(themed)!);
        File.Copy(icon, themed, overwrite: true);
        File.Copy(icon, Path.Combine(appDir, iconName + extension), overwrite: true);
        File.Copy(icon, Path.Combine(appDir, ".DirIcon"), overwrite: true);
        return iconName;
    }
}

/// <summary>Windows 发布目录、应用清单与 Inno Setup 脚本。</summary>
internal static class WindowsPackageBuilder
{
    public const string AppDirectoryName = "app";
    public const string InstallerDirectoryName = "installer";

    public static int Build(PackageLayoutContext context)
    {
        PackageAppInfo app = context.App;
        string appDir = Path.Combine(context.OutputDirectory, AppDirectoryName);
        if (PackageFiles.IsSameOrUnder(context.PublishDirectory, appDir))
        {
            context.Error.WriteLine("awaui: 发布目录不能位于要生成的 " + appDir + " 内。");
            return CliApplication.ExitFailure;
        }

        PackageFiles.ResetDirectory(appDir);
        PackageFiles.CopyPublishOutput(context.PublishDirectory, appDir);

        string manifest = Path.Combine(context.OutputDirectory, app.ExecutableName + ".manifest");
        PackageFiles.WriteText(manifest, WindowsManifestGenerator.Generate(app));

        string? setupIcon = null;
        if (context.IconPath is not null)
        {
            if (Path.GetExtension(context.IconPath).Equals(".ico", StringComparison.OrdinalIgnoreCase))
            {
                setupIcon = app.ExecutableName + ".ico";
                File.Copy(context.IconPath, Path.Combine(context.OutputDirectory, setupIcon), overwrite: true);
            }
            else
            {
                context.Warn("Windows 安装程序图标需要 .ico，已忽略 " + context.IconPath + "。可执行文件图标请在项目中设置 <ApplicationIcon>。");
            }
        }

        string iss = Path.Combine(context.OutputDirectory, app.FileSystemName + ".iss");
        var layout = new InnoSetupLayout
        {
            SourceDirectory = AppDirectoryName,
            OutputDirectory = InstallerDirectoryName,
            SetupIconFile = setupIcon,
            Architecture = InnoArchitecture(context.RuntimeIdentifier),
        };
        PackageFiles.WriteText(iss, InnoSetupScriptGenerator.Generate(app, layout));
        context.Info("已生成 " + appDir);
        context.Info("已生成 " + manifest);
        context.Info("已生成 " + iss);

        if (context.CreateInstaller)
        {
            int? compiled = context.RunTool("iscc", "安装 Inno Setup 6 并把其目录加入 PATH", invocation =>
            {
                invocation.Arguments.Add(iss);
            });
            if (compiled == CliApplication.ExitFailure) return CliApplication.ExitFailure;
            if (compiled == CliApplication.ExitSuccess)
                context.Info("安装包已输出到 " + Path.Combine(context.OutputDirectory, InstallerDirectoryName));
        }
        else
        {
            context.Info("编译安装包: iscc " + PackageToolText.QuoteArgument(iss) + "（或使用 --installer）");
        }
        return CliApplication.ExitSuccess;
    }

    internal static string? InnoArchitecture(string rid)
    {
        if (rid.EndsWith("-arm64", StringComparison.OrdinalIgnoreCase)) return "arm64";
        if (rid.EndsWith("-x64", StringComparison.OrdinalIgnoreCase)) return "x64compatible";
        return null;
    }
}
