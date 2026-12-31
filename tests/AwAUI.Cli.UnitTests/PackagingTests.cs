using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;

namespace AwAUI.Cli.UnitTests;

/// <summary>
/// 实际执行 <c>dotnet pack</c> 并解包检查 nuspec / 内容。
/// <para>
/// 两个包都没有自己的程序集（<c>IncludeBuildOutput=false</c>），打包时不构建（<c>NoBuild=true</c>）：不依赖引用项目的 Release 产物
/// （干净的克隆里没有它们，编译元包会报 CS0006），也不与同时进行的构建争用编译器。中间文件、输出与 nuspec 都写进本测试的临时目录：
/// 测试项目按 net10.0 / net11.0 两个测试宿主并行运行，各自的打包不会并发写仓库里的 obj/bin。子进程的隔离见 <see cref="DotnetProcess"/>。
/// </para>
/// </summary>
[Collection(RepoBuildCollection.Name)]
public class PackagingTests
{
    static readonly string[] s_metaDependencies =
    {
        "AwAUI.Foundation",
        "AwAUI.Graphics",
        "AwAUI.Imaging",
        "AwAUI.Unicode",
        "AwAUI.Text",
        "AwAUI.Css",
        "AwAUI.Layout",
        "AwAUI.Platform",
        "AwAUI.Svg",
        "AwAUI.UI",
        "AwAUI.Render",
        "AwAUI.Controls",
        "AwAUI.Themes.Fluent",
        "AwAUI.Hosting",
    };

    readonly ITestOutputHelper _output;

    public PackagingTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Templates_package_contains_both_templates()
    {
        using var temp = new TempDirectory();
        string outputDirectory = Path.Combine(temp.Path, "packages");

        var stopwatch = Stopwatch.StartNew();
        DotnetResult result = DotnetProcess.Run(TestRepository.Root, PackArguments(TestRepository.TemplatesProject, temp.Path, outputDirectory));
        stopwatch.Stop();
        _output.WriteLine("dotnet pack templates: exit {0}, {1} ms", result.ExitCode, stopwatch.ElapsedMilliseconds);

        Assert.True(result.ExitCode == 0, result.Describe());
        string package = FindPackage(outputDirectory);
        using ZipArchive archive = ZipFile.OpenRead(package);
        var entries = new HashSet<string>(archive.Entries.Select(e => e.FullName), StringComparer.Ordinal);

        Assert.Contains("content/awaui-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-app/Directory.Build.props", entries);
        Assert.Contains("content/awaui-app/AwAUIApp.csproj", entries);
        Assert.Contains("content/awaui-app/Program.cs", entries);
        Assert.DoesNotContain("content/awaui-app/PlatformFactory.cs", entries);
        Assert.Contains("content/awaui-app/MainPage.awaui", entries);
        Assert.Contains("content/awaui-arc/.template.config/template.json", entries);
        Assert.Contains("content/awaui-arc/Directory.Build.props", entries);
        Assert.Contains("content/awaui-arc/AwAUIArcApp.csproj", entries);
        Assert.Contains("content/awaui-arc/Program.cs", entries);
        Assert.Contains("content/awaui-arc/MainPage.awaui", entries);
        Assert.Contains("content/awaui-arc/Styles/app.css", entries);
        Assert.Contains("content/awaui-browser-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-browser-app/AwAUIBrowserApp.csproj", entries);
        Assert.Contains("content/awaui-browser-app/wwwroot/index.html", entries);
        Assert.Contains("content/awaui-netwasm-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-netwasm-app/AwAUINetWasmApp.csproj", entries);
        Assert.Contains("content/awaui-netwasm-app/wwwroot/index.html", entries);
        Assert.Contains("content/awaui-netwasm-app/wwwroot/main.mjs", entries);
        Assert.Contains("content/awaui-ios-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-ios-app/AwAUIIosApp.csproj", entries);
        Assert.Contains("content/awaui-ios-app/Info.plist", entries);
        Assert.Contains("content/awaui-ios-app/Program.cs", entries);
        Assert.Contains("content/awaui-ios-app/MainPage.cs", entries);
        Assert.Contains("content/awaui-android-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-android-app/AwAUIAndroidApp.csproj", entries);
        Assert.Contains("content/awaui-android-app/AndroidManifest.xml", entries);
        Assert.Contains("content/awaui-android-app/MainActivity.cs", entries);
        Assert.Contains("content/awaui-android-app/MainPage.cs", entries);
        Assert.Contains("content/awaui-harmony-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-harmony-app/Native/AwAUIHarmonyApp.csproj", entries);
        Assert.Contains("content/awaui-harmony-app/Native/AppEntry.cs", entries);
        Assert.Contains("content/awaui-harmony-app/Native/MainPage.cs", entries);
        Assert.Contains("content/awaui-harmony-app/App/AppScope/app.json5", entries);
        Assert.Contains("content/awaui-harmony-app/App/entry/src/main/cpp/awaui_ohos_napi.cpp", entries);
        Assert.Contains("content/awaui-harmony-app/App/entry/src/main/ets/pages/Index.ets", entries);
        Assert.Contains("content/awaui-cross/.template.config/template.json", entries);
        Assert.Contains("content/awaui-cross/AwAUICrossApp.slnx", entries);
        Assert.Contains("content/awaui-cross/Directory.Build.props", entries);
        Assert.Contains("content/awaui-cross/src/AwAUICrossApp/App.cs", entries);
        Assert.Contains("content/awaui-cross/src/AwAUICrossApp.Desktop/AwAUICrossApp.Desktop.csproj", entries);
        Assert.Contains("content/awaui-cross/src/AwAUICrossApp.Browser/AwAUICrossApp.Browser.csproj", entries);
        Assert.Contains("content/awaui-cross/src/AwAUICrossApp.NetWasm/AwAUICrossApp.NetWasm.csproj", entries);
        Assert.Contains("content/awaui-cross/src/AwAUICrossApp.iOS/AwAUICrossApp.iOS.csproj", entries);
        Assert.Contains("content/awaui-cross/src/AwAUICrossApp.Android/AwAUICrossApp.Android.csproj", entries);
        Assert.Contains("content/awaui-cross/src/AwAUICrossApp.HarmonyOS/Native/AwAUICrossApp.HarmonyOS.csproj", entries);
        Assert.Contains("content/awaui-shadcn/.template.config/template.json", entries);
        Assert.Contains("content/awaui-shadcn/AwAUIShadcnApp.csproj", entries);
        Assert.Contains("content/awaui-mvvm/.template.config/template.json", entries);
        Assert.Contains("content/awaui-mvvm/ViewModels/MainViewModel.cs", entries);
        Assert.Contains("content/awaui-csharp/.template.config/template.json", entries);
        Assert.Contains("content/awaui-csharp/MainView.cs", entries);
        Assert.Contains("content/awaui-lib/.template.config/template.json", entries);
        Assert.Contains("content/awaui-lib/StatCard.awaui", entries);
        Assert.Contains("content/awaui-component/.template.config/template.json", entries);
        Assert.Contains("content/awaui-component/NewComponent.awaui", entries);
        Assert.Contains("content/awaui-page/.template.config/template.json", entries);
        Assert.Contains("content/awaui-page/NewPage.awaui", entries);
        Assert.Contains("content/awaui-cscomponent/.template.config/template.json", entries);
        Assert.Contains("content/awaui-cscomponent/NewComponent.cs", entries);

        foreach (string csprojEntry in new[]
        {
            "content/awaui-app/AwAUIApp.csproj",
            "content/awaui-arc/AwAUIArcApp.csproj",
            "content/awaui-cross/src/AwAUICrossApp/AwAUICrossApp.csproj",
            "content/awaui-cross/src/AwAUICrossApp.Desktop/AwAUICrossApp.Desktop.csproj",
        })
        {
            using var reader = new StreamReader(archive.GetEntry(csprojEntry)!.Open());
            string csprojText = reader.ReadToEnd();
            Assert.DoesNotContain("__AWAUI_VERSION__", csprojText, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_ARC_VERSION__", csprojText, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_NETWASM_SDK_VERSION__", csprojText, StringComparison.Ordinal);
            Assert.Contains("Include=\"AwAUI.Arc\" Version=\"" + CliApplication.ArcPackageVersion + "\"", csprojText, StringComparison.Ordinal);
        }

        foreach (string netwasmEntry in new[]
        {
            "content/awaui-netwasm-app/AwAUINetWasmApp.csproj",
            "content/awaui-cross/src/AwAUICrossApp.NetWasm/AwAUICrossApp.NetWasm.csproj",
        })
        {
            using var reader = new StreamReader(archive.GetEntry(netwasmEntry)!.Open());
            string text = reader.ReadToEnd();
            Assert.DoesNotContain("__AWAUI_VERSION__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_NETWASM_SDK_VERSION__", text, StringComparison.Ordinal);
            Assert.Contains($"Sdk=\"NetWasm.Sdk/{CliApplication.NetWasmSdkVersion}\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Meta_package_nuspec_declares_the_core_dependencies()
    {
        using var temp = new TempDirectory();
        string outputDirectory = Path.Combine(temp.Path, "packages");

        var stopwatch = Stopwatch.StartNew();
        // 元包只声明依赖：不构建（也就不构建引用项目），依赖版本来自各项目自己的 csproj。
        DotnetResult result = DotnetProcess.Run(TestRepository.Root, PackArguments(TestRepository.MetaProject, temp.Path, outputDirectory));
        stopwatch.Stop();
        _output.WriteLine("dotnet pack AwAUI metapackage: exit {0}, {1} ms", result.ExitCode, stopwatch.ElapsedMilliseconds);

        Assert.True(result.ExitCode == 0, result.Describe());
        string package = FindPackage(outputDirectory);

        using ZipArchive archive = ZipFile.OpenRead(package);
        ZipArchiveEntry nuspecEntry = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using Stream stream = nuspecEntry.Open();
        XDocument nuspec = XDocument.Load(stream);
        XNamespace ns = nuspec.Root!.Name.Namespace;

        XElement? metadata = nuspec.Root.Element(ns + "metadata");
        Assert.Equal("AwAUI", (string?)metadata?.Element(ns + "id"));
        string packageVersion = (string?)metadata?.Element(ns + "version") ?? "";
        Assert.False(string.IsNullOrEmpty(packageVersion));

        var dependencies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement dependency in nuspec.Descendants(ns + "dependency"))
        {
            string id = (string?)dependency.Attribute("id") ?? "";
            string version = (string?)dependency.Attribute("version") ?? "";
            Assert.False(string.IsNullOrEmpty(id));
            dependencies[id] = version;
        }

        foreach (string id in s_metaDependencies)
        {
            Assert.True(dependencies.ContainsKey(id), "nuspec 缺少依赖 " + id + "；实际依赖: " + string.Join(", ", dependencies.Keys));
            Assert.Equal(packageVersion, dependencies[id]);
        }

        // 元包自身不带程序集（IncludeBuildOutput=false）。
        Assert.DoesNotContain(archive.Entries, e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Desktop_entry_package_strips_exactly_the_platform_exclusive_packages()
    {
        // AwAUI.Desktop.App.targets 为每个 OS 列出「只属于该平台」的包，构建其他平台时从输出去掉。
        // 列表必须等于该平台包的依赖闭包减去另外两个平台包的依赖闭包：多列会删掉共享程序集，少列会把其他平台带进输出。
        var closures = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (string os in new[] { "Windows", "macOS", "Linux" })
        {
            string project = Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop." + os, "AwAUI.Desktop." + os + ".csproj");
            var closure = new HashSet<string>(StringComparer.Ordinal) { "AwAUI.Desktop." + os };
            CollectProjectReferences(project, closure);
            closures[os] = closure;
        }

        XDocument targets = XDocument.Load(Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop.App", "buildTransitive", "AwAUI.Desktop.App.targets"));
        var listed = targets.Descendants("_AwAUIDesktopForeignPackage")
            .Where(e => e.Attribute("Include") is not null)
            .ToDictionary(
                e => e.Attribute("Condition")!.Value.Split('\'')[3],
                e => e.Attribute("Include")!.Value.Split(';').ToHashSet(StringComparer.Ordinal),
                StringComparer.Ordinal);

        foreach ((string os, HashSet<string> closure) in closures)
        {
            var exclusive = closure.Where(id => closures.Where(c => c.Key != os).All(c => !c.Value.Contains(id))).ToHashSet(StringComparer.Ordinal);
            Assert.True(listed.ContainsKey(os), "AwAUI.Desktop.App.targets 缺少 " + os + " 的去除列表");
            Assert.True(exclusive.SetEquals(listed[os]),
                $"{os}: 期望 [{string.Join(";", exclusive.Order())}]，实际 [{string.Join(";", listed[os].Order())}]");
        }

        // 三个平台包都只在目标平台（或 All）时注入启动钩子
        foreach (string os in closures.Keys)
        {
            string platformTargets = File.ReadAllText(Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop." + os, "buildTransitive", "AwAUI.Desktop." + os + ".targets"));
            Assert.Contains("'$(AwAUIDesktopEntryPackage)' != 'true' or '$(AwAUIDesktopTargetOS)' == '" + os + "'", platformTargets, StringComparison.Ordinal);
        }
    }

    static void CollectProjectReferences(string project, HashSet<string> closure)
    {
        foreach (XElement reference in XDocument.Load(project).Descendants("ProjectReference"))
        {
            if (string.Equals((string?)reference.Attribute("ReferenceOutputAssembly"), "false", StringComparison.OrdinalIgnoreCase)) continue;
            // 带条件的引用（AwAUI.Desktop 按 AwAUIDesktopTargetOS 的仓库内静态选择）在打包时不成立，不会进入 nuspec
            if (reference.Attribute("Condition") is not null) continue;
            string include = reference.Attribute("Include")!.Value.Replace('\\', '/');
            string path = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(project)!, include));
            if (closure.Add(Path.GetFileNameWithoutExtension(path)))
                CollectProjectReferences(path, closure);
        }
    }

    [Theory]
    [InlineData("Windows", "", "AwAUI.Rhi.D3D11")]
    [InlineData("Windows", "awaui.rhi.vulkan", "AwAUI.Rhi.D3D11;AwAUI.Rhi.Vulkan")]
    [InlineData("macOS", "AwAUI.Rhi.Gles", "AwAUI.Rhi.Metal;AwAUI.Rhi.Gles")]
    [InlineData("Linux", "", "AwAUI.Rhi.Vulkan;AwAUI.Rhi.Gles;AwAUI.X11")]
    [InlineData("All", "", "AwAUI.Rhi.D3D11;AwAUI.Rhi.Metal;AwAUI.Rhi.Vulkan;AwAUI.Rhi.Gles;AwAUI.X11")]
    public void Desktop_entry_package_keeps_explicit_renderer_assets(string os, string renderer, string expected)
    {
        // 模拟 ResolvePackageAssets 的输出，执行入口包真正的筛选目标，无需还原或安装平台包。
        using var temp = new TempDirectory();
        string targets = Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop.App", "buildTransitive", "AwAUI.Desktop.App.targets");
        string project = temp.WriteFile("Assets.proj", """
            <Project>
              <Import Project="$(EntryTargets)" />
              <ItemGroup>
                <PackageReference Include="AwAUI.Desktop.App" />
                <PackageReference Include="$(Renderer)" Condition="'$(Renderer)' != ''" />
              </ItemGroup>
              <Target Name="ResolvePackageAssets">
                <ItemGroup>
                  <_Asset Include="AwAUI.Rhi.D3D11;AwAUI.Rhi.Metal;AwAUI.Rhi.Vulkan;AwAUI.Rhi.Gles;AwAUI.X11" />
                  <_Asset NuGetPackageId="%(Identity)" />
                  <RuntimeCopyLocalItems Include="@(_Asset)" />
                  <RuntimeTargetsCopyLocalItems Include="@(_Asset)" />
                  <NativeCopyLocalItems Include="@(_Asset)" />
                  <ResourceCopyLocalItems Include="@(_Asset)" />
                </ItemGroup>
              </Target>
            </Project>
            """);
        string[] groups = { "RuntimeCopyLocalItems", "RuntimeTargetsCopyLocalItems", "NativeCopyLocalItems", "ResourceCopyLocalItems" };
        DotnetResult result = DotnetProcess.Run(TestRepository.Root, "msbuild", project, "--nologo",
            "-t:ResolvePackageAssets", "-getItem:" + string.Join(",", groups),
            "-p:EntryTargets=" + targets, "-p:AwAUIDesktopTargetOS=" + os, "-p:Renderer=" + renderer);

        Assert.True(result.ExitCode == 0, result.Describe());
        using var json = JsonDocument.Parse(result.Output);
        foreach (string group in groups)
        {
            var items = json.RootElement.GetProperty("Items").GetProperty(group).EnumerateArray();
            Assert.Equal(expected.Split(';'), items.Select(item => item.GetProperty("NuGetPackageId").GetString()));
        }
    }

    [Theory]
    [InlineData("osx-arm64", "Exe", true, true, false, "false", "2097152")]
    [InlineData("osx-x64", "WinExe", true, true, true, "false", "2097152")]
    [InlineData("osx-arm64", "Exe", true, false, false, "", "")]
    [InlineData("osx-arm64", "Exe", false, true, false, "", "")]
    [InlineData("osx-arm64", "Library", true, true, true, "", "")]
    [InlineData("linux-x64", "Exe", true, true, true, "", "")]
    [InlineData("win-x64", "Exe", true, true, false, "", "")]
    [InlineData("ios-arm64", "Exe", true, true, false, "", "")]
    [InlineData("osx-arm64", "Exe", true, true, false, "true", "4194304", true)]
    [InlineData("osx-arm64", "Exe", true, true, true, "true", "4194304", true)]
    public void Low_memory_preset_is_opt_in_for_macos_native_aot_and_respects_overrides(
        string rid, string outputType, bool aot, bool lowMemory, bool lateImport,
        string dehydrate, string budget, bool explicitSettings = false)
    {
        // NuGet imports props before the project body, samples/Directory.Build.targets imports them afterwards.
        using var temp = new TempDirectory();
        string project = temp.WriteFile("Preset.proj", """
            <Project>
              <Import Project="$(PresetProps)" Condition="'$(LateImport)' != 'true'" />
              <PropertyGroup>
                <OutputType>$(ApplicationType)</OutputType>
                <RuntimeIdentifier>$(Rid)</RuntimeIdentifier>
                <AwAUILowMemory>$(OptIn)</AwAUILowMemory>
                <IlcDehydrate Condition="'$(ExplicitSettings)' == 'true'">true</IlcDehydrate>
              </PropertyGroup>
              <ItemGroup Condition="'$(ExplicitSettings)' == 'true'">
                <RuntimeHostConfigurationOption Include="System.GC.Gen0MaxBudget" Value="4194304" />
                <RuntimeHostConfigurationOption Include="AwAUI.Rhi.Metal.ComputeSolid.Enabled" Value="false" />
              </ItemGroup>
              <Import Project="$(PresetProps)" Condition="'$(LateImport)' == 'true'" />
              <Target Name="WriteIlcRspFileForCompilation" />
            </Project>
            """);
        DotnetResult result = DotnetProcess.Run(TestRepository.Root, "msbuild", project, "--nologo",
            "-t:WriteIlcRspFileForCompilation", "-getProperty:IlcDehydrate", "-getItem:RuntimeHostConfigurationOption",
            "-p:PresetProps=" + Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop", "buildTransitive", "AwAUI.Desktop.props"),
            "-p:Rid=" + rid, "-p:ApplicationType=" + outputType, "-p:NativeAot=" + aot,
            "-p:OptIn=" + lowMemory, "-p:LateImport=" + lateImport, "-p:ExplicitSettings=" + explicitSettings);
        Assert.True(result.ExitCode == 0, result.Describe());
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal(dehydrate, json.RootElement.GetProperty("Properties").GetProperty("IlcDehydrate").GetString());
        var options = json.RootElement.GetProperty("Items").GetProperty("RuntimeHostConfigurationOption").EnumerateArray()
            .Where(item => item.GetProperty("Identity").GetString() == "System.GC.Gen0MaxBudget");
        if (budget.Length == 0) Assert.Empty(options);
        else Assert.Equal(budget, Assert.Single(options).GetProperty("Value").GetString());
        var compute = json.RootElement.GetProperty("Items").GetProperty("RuntimeHostConfigurationOption").EnumerateArray()
            .Where(item => item.GetProperty("Identity").GetString() == "AwAUI.Rhi.Metal.ComputeSolid.Enabled");
        if (budget.Length == 0) Assert.Empty(compute);
        else Assert.Equal(explicitSettings ? "false" : "true", Assert.Single(compute).GetProperty("Value").GetString());
    }

    [Theory]
    [InlineData("src/AwAUI.Desktop/buildTransitive/AwAUI.Desktop.props")]
    [InlineData("templates/awaui-cross/Directory.Build.props")]
    public void Size_optimized_preset_keeps_the_local_time_zone(string props)
    {
        // InvariantTimezone=true 会让发布版的 TimeZoneInfo.Local 变成 UTC，而 Debug 一切正常（#210）。
        using var temp = new TempDirectory();
        string project = temp.WriteFile("Preset.Desktop.proj", """<Project><Import Project="$(PresetProps)" /></Project>""");
        DotnetResult result = DotnetProcess.Run(TestRepository.Root, "msbuild", project, "--nologo",
            "-getProperty:InvariantTimezone,InvariantGlobalization,StackTraceSupport",
            "-p:PresetProps=" + Path.Combine(TestRepository.Root, props), "-p:NativeAot=true", "-p:SizeOptimized=true");

        Assert.True(result.ExitCode == 0, result.Describe());
        using var json = JsonDocument.Parse(result.Output);
        JsonElement properties = json.RootElement.GetProperty("Properties");
        Assert.Equal("", properties.GetProperty("InvariantTimezone").GetString());
        Assert.Equal("true", properties.GetProperty("InvariantGlobalization").GetString());
        Assert.Equal("false", properties.GetProperty("StackTraceSupport").GetString());
    }

    [Fact]
    public void Template_native_aot_switch_targets_only_desktop_head_projects()
    {
        // #288：-p:NativeAot=true 不能把 PublishAot=true 泄漏到 Browser / 共享库 / 子目录 netstandard2.0 分析器项目
        using var temp = new TempDirectory();
        string crossProps = Path.Combine(TestRepository.Root, "templates", "awaui-cross", "Directory.Build.props");
        foreach ((string projectFile, string expected) in new[]
        {
            ("MyApp.Desktop.csproj", "true"),
            ("MyApp.Browser.csproj", ""),
            ("MyApp.csproj", ""),
            ("MyApp.Analyzer.csproj", ""),
        })
        {
            string proj = temp.WriteFile(Path.Combine("cross", projectFile), """<Project><Import Project="$(CrossProps)" /></Project>""");
            DotnetResult result = DotnetProcess.Run(TestRepository.Root, "msbuild", proj, "--nologo",
                "-getProperty:PublishAot", "-p:CrossProps=" + crossProps, "-p:NativeAot=true");
            Assert.True(result.ExitCode == 0, result.Describe());
            Assert.Equal(expected, result.Output.Trim());
        }

        // 单项目桌面模板的 Directory.Build.props 只作用于同目录主项目，不污染子目录新增的分析器/类库
        string singleTemplateDir = temp.WriteFile(Path.Combine("single", "Directory.Build.props"),
            File.ReadAllText(Path.Combine(TestRepository.Root, "templates", "awaui-app", "Directory.Build.props")));
        _ = singleTemplateDir;
        string rootProj = temp.WriteFile(Path.Combine("single", "App.csproj"),
            """<Project><Import Project="Directory.Build.props" /></Project>""");
        string subProj = temp.WriteFile(Path.Combine("single", "Analyzers", "Gen.csproj"),
            """<Project><Import Project="../Directory.Build.props" /></Project>""");

        DotnetResult rootRes = DotnetProcess.Run(TestRepository.Root, "msbuild", rootProj, "--nologo",
            "-getProperty:PublishAot", "-p:NativeAot=true");
        Assert.True(rootRes.ExitCode == 0, rootRes.Describe());
        Assert.Equal("true", rootRes.Output.Trim());

        DotnetResult subRes = DotnetProcess.Run(TestRepository.Root, "msbuild", subProj, "--nologo",
            "-getProperty:PublishAot", "-p:NativeAot=true");
        Assert.True(subRes.ExitCode == 0, subRes.Describe());
        Assert.Equal("", subRes.Output.Trim());
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void Size_optimized_publish_reports_settings_that_change_runtime_behavior(bool sizeOptimized, bool optOut, bool reported)
    {
        using var temp = new TempDirectory();
        string project = temp.WriteFile("Preset.proj", """
            <Project>
              <Import Project="$(PresetProps)" />
              <PropertyGroup Condition="'$(OptOut)' == 'True'">
                <InvariantGlobalization>false</InvariantGlobalization>
                <StackTraceSupport>true</StackTraceSupport>
              </PropertyGroup>
              <Target Name="PrepareForPublish" />
            </Project>
            """);
        DotnetResult result = DotnetProcess.Run(TestRepository.Root, "msbuild", project, "--nologo", "-t:PrepareForPublish",
            "-p:PresetProps=" + Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop", "buildTransitive", "AwAUI.Desktop.props"),
            "-p:NativeAot=true", "-p:SizeOptimized=" + (sizeOptimized ? "true" : "false"), "-p:OptOut=" + optOut);

        Assert.True(result.ExitCode == 0, result.Describe());
        Assert.Equal(reported, result.Output.Contains("InvariantGlobalization=true", StringComparison.Ordinal));
        Assert.Equal(reported, result.Output.Contains("StackTraceSupport=false", StringComparison.Ordinal));
    }

    [Fact]
    public void Desktop_platform_packages_contain_startup_bootstrap_assets()
    {
        string desktopProject = Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop", "AwAUI.Desktop.csproj");
        string desktopCsproj = File.ReadAllText(desktopProject);
        Assert.Contains("Pack=\"true\" PackagePath=\"buildTransitive\\\"", desktopCsproj);
        string desktopProps = File.ReadAllText(Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop", "buildTransitive", "AwAUI.Desktop.props"));
        Assert.Contains("<PublishAot Condition=", desktopProps, StringComparison.Ordinal);
        Assert.Contains("SizeOptimized", desktopProps, StringComparison.Ordinal);

        foreach ((string projectName, string registerType) in new[]
        {
            ("AwAUI.Desktop.Windows", "WindowsDesktopBackend"),
            ("AwAUI.Desktop.macOS", "MacOSDesktopBackend"),
            ("AwAUI.Desktop.Linux", "LinuxDesktopBackend"),
        })
        {
            string projectDirectory = Path.Combine(TestRepository.Root, "src", projectName);
            string csproj = File.ReadAllText(Path.Combine(projectDirectory, projectName + ".csproj"));
            Assert.Contains("<Compile Remove=\"buildTransitive", csproj);
            Assert.Contains("Pack=\"true\" PackagePath=\"buildTransitive\\\"", csproj);

            string targetsName = projectName + ".targets";
            string bootstrapName = projectName + ".Bootstrap.cs";
            string targets = File.ReadAllText(Path.Combine(projectDirectory, "buildTransitive", targetsName));
            string bootstrap = File.ReadAllText(Path.Combine(projectDirectory, "buildTransitive", bootstrapName));
            Assert.Contains("<Compile Include=\"$(MSBuildThisFileDirectory)" + bootstrapName + "\"", targets);
            Assert.Contains("ModuleInitializer", bootstrap);
            Assert.Contains(registerType + ".Register()", bootstrap);
        }

        // 三个项目的打包结构相同；实际执行一次 dotnet pack，验证 None/Pack 元数据确实把文件放进 buildTransitive。
        using var temp = new TempDirectory();
        string outputDirectory = Path.Combine(temp.Path, "packages");
        string macProject = Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop.macOS", "AwAUI.Desktop.macOS.csproj");
        DotnetResult result = DotnetProcess.Run(TestRepository.Root, PackDesktopPlatformArguments(macProject, temp.Path, outputDirectory));
        _output.WriteLine("dotnet pack AwAUI.Desktop.macOS: exit {0}", result.ExitCode);
        Assert.True(result.ExitCode == 0, result.Describe());

        string package = FindPackage(outputDirectory);
        using ZipArchive archive = ZipFile.OpenRead(package);
        var entries = new HashSet<string>(archive.Entries.Select(e => e.FullName), StringComparer.Ordinal);
        Assert.Contains("buildTransitive/AwAUI.Desktop.macOS.props", entries);
        Assert.Contains("buildTransitive/AwAUI.Desktop.macOS.targets", entries);
        Assert.Contains("buildTransitive/AwAUI.Desktop.macOS.Bootstrap.cs", entries);
    }

    [Fact]
    public void Cli_test_project_targets_modern_frameworks()
    {
        // AwAUI.Cli 只以现代 .NET 构建；测试项目必须保持 net10.0/net11.0，避免重新引入不受支持的 TFM。
        DotnetResult result = DotnetProcess.Run(TestRepository.Root,
            "msbuild", TestRepository.CliTestProject,
            "--nologo", "-p:OS=Windows_NT", "-getProperty:TargetFrameworks");

        Assert.True(result.ExitCode == 0, result.Describe());
        Assert.DoesNotContain("net48", result.Output);
        Assert.DoesNotContain("netstandard2.0", result.Output);
        Assert.Contains("net10.0", result.Output);
        Assert.Contains("net11.0", result.Output);
    }

    /// <summary>桌面平台元包的打包参数；不放入程序集，只验证 buildTransitive 资产，因此干净克隆中也不需要先有编译产物。</summary>
    static string[] PackDesktopPlatformArguments(string project, string tempDirectory, string outputDirectory)
    {
        string intermediate = Path.Combine(tempDirectory, "obj") + Path.DirectorySeparatorChar;
        return new[]
        {
            "pack", project, "--nologo", "-c", "Release", "-o", outputDirectory,
            "-p:NoBuild=true", "-p:IncludeBuildOutput=false", "-p:IncludeSymbols=false", "-p:NoWarn=NU5128",
            "-p:IntermediateOutputPath=" + intermediate,
            "-p:NuspecOutputPath=" + intermediate,
            "-p:OutputPath=" + Path.Combine(tempDirectory, "bin") + Path.DirectorySeparatorChar,
        };
    }

    /// <summary>不构建、中间文件写进临时目录的 <c>dotnet pack</c> 参数（见类注释）。</summary>
    static string[] PackArguments(string project, string tempDirectory, string outputDirectory)
    {
        string intermediate = Path.Combine(tempDirectory, "obj") + Path.DirectorySeparatorChar;
        return new[]
        {
            "pack", project, "--nologo", "-c", "Release", "-o", outputDirectory,
            "-p:NoBuild=true", "-p:IncludeSymbols=false",
            // 只还原被打包的项目本身（其 obj 在临时目录）。默认的递归还原会改写被引用项目在仓库里的
            // obj/project.assets.json，与并行运行的其他测试程序集构建同一项目时竞争（"project.assets.json already exists"）。
            "-p:RestoreRecursive=false",
            "-p:IntermediateOutputPath=" + intermediate,
            "-p:NuspecOutputPath=" + intermediate,
            "-p:OutputPath=" + Path.Combine(tempDirectory, "bin") + Path.DirectorySeparatorChar,
        };
    }

    static string FindPackage(string directory)
    {
        string[] packages = Directory.GetFiles(directory, "*.nupkg", SearchOption.TopDirectoryOnly);
        Assert.True(packages.Length > 0, "没有生成 .nupkg: " + directory);
        Array.Sort(packages, StringComparer.Ordinal);
        return packages[0];
    }
}
