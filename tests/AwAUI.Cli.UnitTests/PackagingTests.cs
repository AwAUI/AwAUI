using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;
using Xunit;
using Xunit.Abstractions;

namespace AwAUI.Cli.UnitTests;

/// <summary>
/// 实际执行 <c>dotnet pack</c> 并解包检查 nuspec / 内容。测试串行运行（见 AssemblyInfo），
/// 因此不会与其他打包测试并发写 obj/bin。
/// </summary>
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
    };

    readonly ITestOutputHelper _output;

    public PackagingTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void Templates_package_contains_both_templates()
    {
        using var temp = new TempDirectory();
        string outputDirectory = Path.Combine(temp.Path, "packages");

        var stopwatch = Stopwatch.StartNew();
        DotnetResult result = DotnetProcess.Run(TestRepository.Root,
            "pack", TestRepository.TemplatesProject,
            "--nologo", "-c", "Release", "-o", outputDirectory, "-p:IncludeSymbols=false");
        stopwatch.Stop();
        _output.WriteLine("dotnet pack templates: exit {0}, {1} ms", result.ExitCode, stopwatch.ElapsedMilliseconds);

        Assert.True(result.ExitCode == 0, result.Describe());
        string package = FindPackage(outputDirectory);
        using ZipArchive archive = ZipFile.OpenRead(package);
        var entries = new HashSet<string>(archive.Entries.Select(e => e.FullName), StringComparer.Ordinal);

        Assert.Contains("content/awaui-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-app/AwAUIApp.csproj", entries);
        Assert.Contains("content/awaui-app/Program.cs", entries);
        Assert.Contains("content/awaui-app/PlatformFactory.cs", entries);
        Assert.Contains("content/awaui-app/MainPage.awaui", entries);
        Assert.Contains("content/awaui-browser-app/.template.config/template.json", entries);
        Assert.Contains("content/awaui-browser-app/AwAUIBrowserApp.csproj", entries);
        Assert.Contains("content/awaui-browser-app/wwwroot/index.html", entries);
    }

    [Fact]
    public void Meta_package_nuspec_declares_the_core_dependencies()
    {
        using var temp = new TempDirectory();
        string outputDirectory = Path.Combine(temp.Path, "packages");

        var stopwatch = Stopwatch.StartNew();
        // 元包只声明依赖：不构建引用项目，避免测试顺带构建整个仓库；依赖版本来自各项目自己的 csproj。
        DotnetResult result = DotnetProcess.Run(TestRepository.Root,
            "pack", TestRepository.MetaProject,
            "--nologo", "-c", "Release", "-o", outputDirectory,
            "-p:BuildProjectReferences=false", "-p:IncludeSymbols=false");
        stopwatch.Stop();
        _output.WriteLine("dotnet pack AwAUI metapackage: exit {0}, {1} ms", result.ExitCode, stopwatch.ElapsedMilliseconds);

        Assert.True(result.ExitCode == 0, result.Describe());
        string package = FindPackage(outputDirectory);

        using ZipArchive archive = ZipFile.OpenRead(package);
        ZipArchiveEntry nuspecEntry = archive.Entries.Single(e => e.FullName.EndsWith(".nuspec", StringComparison.OrdinalIgnoreCase));
        using Stream stream = nuspecEntry.Open();
        XDocument nuspec = XDocument.Load(stream);
        XNamespace ns = nuspec.Root!.Name.Namespace;

        Assert.Equal("AwAUI", (string?)nuspec.Root.Element(ns + "metadata")?.Element(ns + "id"));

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
            Assert.Contains("0.1.0", dependencies[id]);
        }

        // 元包自身不带程序集（IncludeBuildOutput=false）。
        Assert.DoesNotContain(archive.Entries, e => e.FullName.StartsWith("lib/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Cli_test_project_does_not_target_net48_on_windows()
    {
        // build/Tests.props 在 Windows 上追加 net48，但本测试项目引用只以 net10.0 构建的 AwAUI.Cli，
        // 必须覆盖成 net10.0;net11.0，否则 Windows 上整个解决方案无法还原 / 编译。
        DotnetResult result = DotnetProcess.Run(TestRepository.Root,
            "msbuild", TestRepository.CliTestProject,
            "--nologo", "-p:OS=Windows_NT", "-getProperty:TargetFrameworks");

        Assert.True(result.ExitCode == 0, result.Describe());
        Assert.DoesNotContain("net48", result.Output);
        Assert.Contains("net10.0", result.Output);
        Assert.Contains("net11.0", result.Output);
    }

    static string FindPackage(string directory)
    {
        string[] packages = Directory.GetFiles(directory, "*.nupkg", SearchOption.TopDirectoryOnly);
        Assert.True(packages.Length > 0, "没有生成 .nupkg: " + directory);
        Array.Sort(packages, StringComparer.Ordinal);
        return packages[0];
    }
}
