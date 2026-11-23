using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class NewProjectCommandTests
{
    static string TemplatesRoot => TestRepository.TemplatesRoot;

    [Fact]
    public void New_creates_the_desktop_project_and_replaces_the_source_name_token()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run("new", "SampleApp", "--output", temp.Path, "--templates", TemplatesRoot);

        Assert.Equal(0, run.ExitCode);
        string project = Path.Combine(temp.Path, "SampleApp");
        Assert.True(Directory.Exists(project));

        string csproj = Path.Combine(project, "SampleApp.csproj");
        string program = Path.Combine(project, "Program.cs");
        string platformFactory = Path.Combine(project, "PlatformFactory.cs");
        string page = Path.Combine(project, "MainPage.awaui");
        Assert.True(File.Exists(csproj), "missing " + csproj);
        Assert.True(File.Exists(program), "missing " + program);
        Assert.True(File.Exists(platformFactory), "missing " + platformFactory);
        Assert.True(File.Exists(page), "missing " + page);

        string csprojText = File.ReadAllText(csproj);
        Assert.Contains("<RootNamespace>SampleApp</RootNamespace>", csprojText);
        Assert.Contains("AwAUI.Markup", csprojText);
        Assert.DoesNotContain("AwAUIApp", csprojText);

        string programText = File.ReadAllText(program);
        Assert.Contains("namespace SampleApp;", programText);
        Assert.Contains("AwApp.CreateHost", programText);
        Assert.Contains("new MainPage()", programText);

        string platformFactoryText = File.ReadAllText(platformFactory);
        Assert.Contains("#if AWAUI_PLATFORM_WIN32", platformFactoryText);
        Assert.Contains("#elif AWAUI_PLATFORM_MACOS", platformFactoryText);
        Assert.Contains("#elif AWAUI_PLATFORM_X11", platformFactoryText);

        Assert.Contains("SampleApp", File.ReadAllText(Path.Combine(project, "README.md")));
        Assert.False(Directory.Exists(Path.Combine(project, ".template.config")), ".template.config must not be copied");

        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("AwAUIApp", File.ReadAllText(file));
    }

    [Fact]
    public void Desktop_template_references_only_published_packages()
    {
        // AwAUI.Desktop 与 AwAUI.Markup.Compiler 都是 IsPackable=false：
        // 模板若引用它们，dotnet new 生成的项目永远无法 restore。
        string project = Path.Combine(TemplatesRoot, "awaui-app");
        string csproj = File.ReadAllText(Path.Combine(project, "AwAUIApp.csproj"));

        Assert.DoesNotContain("AwAUI.Desktop", csproj, System.StringComparison.Ordinal);
        Assert.DoesNotContain("AwAUI.Markup.Compiler", csproj, System.StringComparison.Ordinal);

        // 必须引用已发布的聚合包与标记编译器。
        Assert.Contains("Include=\"AwAUI\" Version=", csproj, System.StringComparison.Ordinal);
        Assert.Contains("Include=\"AwAUI.Markup\" Version=", csproj, System.StringComparison.Ordinal);

        // 平台包按构建机操作系统选择。
        Assert.Contains("IsOSPlatform('Windows')", csproj, System.StringComparison.Ordinal);
        Assert.Contains("IsOSPlatform('OSX')", csproj, System.StringComparison.Ordinal);
        Assert.Contains("IsOSPlatform('Linux')", csproj, System.StringComparison.Ordinal);
        Assert.Contains("AwAUI.Win32", csproj, System.StringComparison.Ordinal);
        Assert.Contains("AwAUI.MacOS", csproj, System.StringComparison.Ordinal);
        Assert.Contains("AwAUI.X11", csproj, System.StringComparison.Ordinal);
        Assert.Contains("AWAUI_PLATFORM_WIN32", csproj, System.StringComparison.Ordinal);
        Assert.Contains("AWAUI_PLATFORM_MACOS", csproj, System.StringComparison.Ordinal);
        Assert.Contains("AWAUI_PLATFORM_X11", csproj, System.StringComparison.Ordinal);

        string program = File.ReadAllText(Path.Combine(project, "Program.cs"));
        Assert.DoesNotContain("AwAUI.Desktop", program, System.StringComparison.Ordinal);
        Assert.DoesNotContain("AwAppBuilder", program, System.StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(project, "PlatformFactory.cs")), "missing PlatformFactory.cs");
    }

    [Fact]
    public void New_creates_the_browser_project_with_its_own_template()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run("new", "SampleBrowser", "--template", "awaui-browser-app", "--output", temp.Path, "--templates", TemplatesRoot);

        Assert.Equal(0, run.ExitCode);
        string project = Path.Combine(temp.Path, "SampleBrowser");
        string csproj = Path.Combine(project, "SampleBrowser.csproj");
        Assert.True(File.Exists(csproj), "missing " + csproj);

        string csprojText = File.ReadAllText(csproj);
        Assert.Contains("Microsoft.NET.Sdk.WebAssembly", csprojText);
        Assert.Contains("<TargetFramework>net10.0-browser</TargetFramework>", csprojText);
        Assert.Contains("AwAUI.Browser", csprojText);
        Assert.Contains("<RootNamespace>SampleBrowser</RootNamespace>", csprojText);

        Assert.True(File.Exists(Path.Combine(project, "wwwroot", "index.html")));
        Assert.True(File.Exists(Path.Combine(project, "wwwroot", "main.js")));
        Assert.Contains("SampleBrowser", File.ReadAllText(Path.Combine(project, "wwwroot", "index.html")));

        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("AwAUIBrowserApp", File.ReadAllText(file));
    }

    [Fact]
    public void New_refuses_a_non_empty_destination_without_force()
    {
        using var temp = new TempDirectory();
        string project = Path.Combine(temp.Path, "SampleApp");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, "keep.txt"), "keep");

        CliRun withoutForce = CliHarness.Run("new", "SampleApp", "--output", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, withoutForce.ExitCode);
        Assert.Contains("非空", withoutForce.Error);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(project, "keep.txt")));

        CliRun withForce = CliHarness.Run("new", "SampleApp", "--output", temp.Path, "--templates", TemplatesRoot, "--force");
        Assert.Equal(0, withForce.ExitCode);
        Assert.True(File.Exists(Path.Combine(project, "SampleApp.csproj")));
        // --force 只覆盖同名文件，不删除目标目录里已有的其他文件
        Assert.Equal("keep", File.ReadAllText(Path.Combine(project, "keep.txt")));
    }

    [Theory]
    [InlineData("bad-name")]
    [InlineData("9StartsWithDigit")]
    [InlineData("has space")]
    [InlineData("../escape")]
    [InlineData("A.9B")]
    [InlineData("A.")]
    [InlineData("A..B")]
    [InlineData("class")]
    public void New_rejects_invalid_project_names(string name)
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("new", name, "--output", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("项目名", run.Error);
    }

    [Fact]
    public void New_reports_an_unknown_template()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("new", "SampleApp", "--template", "does-not-exist", "--output", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("未知模板", run.Error);
        Assert.Contains("awaui-app", run.Error);
    }

    [Fact]
    public void New_reports_a_missing_template_root()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("new", "SampleApp", "--output", temp.Path, "--templates", Path.Combine(temp.Path, "nope"));
        Assert.Equal(CliApplication.ExitFailure, run.ExitCode);
        Assert.Contains("模板根目录", run.Error);
    }
}
