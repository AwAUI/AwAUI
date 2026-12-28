using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class NewProjectCommandTests
{
    static string TemplatesRoot => TestRepository.TemplatesRoot;

    [Theory]
    [InlineData("awaui-app", "Program.cs", "DevSample.csproj")]
    [InlineData("awaui-arc", "Program.cs", "DevSample.csproj")]
    [InlineData("awaui-shadcn", "Program.cs", "DevSample.csproj")]
    [InlineData("awaui-browser-app", "Program.cs", "DevSample.csproj")]
    [InlineData("awaui-ios-app", "Program.cs", "DevSample.csproj")]
    [InlineData("awaui-android-app", "MainActivity.cs", "DevSample.csproj")]
    [InlineData("awaui-harmony-app", "Native/AppEntry.cs", "Native/DevSample.csproj")]
    public void Devtools_option_wires_the_panel_into_debug_builds_only(string template, string programFile, string projectFile)
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run("new", "DevSample", "--template", template, "--devtools", "--output", temp.Path, "--templates", TemplatesRoot);

        Assert.Equal(0, run.ExitCode);
        string project = Path.Combine(temp.Path, "DevSample");
        string program = File.ReadAllText(Path.Combine(project, programFile));
        Assert.Contains("#if DEBUG", program, StringComparison.Ordinal);
        Assert.Contains(".UseDevToolsPanel()", program, StringComparison.Ordinal);
        Assert.DoesNotContain("cnd:noEmit", program, StringComparison.Ordinal);
        Assert.DoesNotContain("using AwAUI.DevTools;", program, StringComparison.Ordinal);
        string csproj = File.ReadAllText(Path.Combine(project, projectFile));
        Assert.Contains("<PackageReference Include=\"AwAUI.DevTools\" Version=", csproj, StringComparison.Ordinal);
        Assert.Contains("Condition=\"'$(Configuration)' == 'Debug'\"", csproj, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("awaui-browser-app", "Program.cs", "PlainSample.csproj")]
    [InlineData("awaui-ios-app", "Program.cs", "PlainSample.csproj")]
    [InlineData("awaui-android-app", "MainActivity.cs", "PlainSample.csproj")]
    [InlineData("awaui-harmony-app", "Native/AppEntry.cs", "Native/PlainSample.csproj")]
    public void Browser_and_mobile_templates_have_no_devtools_code_by_default(string template, string programFile, string projectFile)
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run("new", "PlainSample", "--template", template, "--output", temp.Path, "--templates", TemplatesRoot);

        Assert.Equal(0, run.ExitCode);
        string project = Path.Combine(temp.Path, "PlainSample");
        string program = File.ReadAllText(Path.Combine(project, programFile));
        Assert.DoesNotContain("DevTools", program, StringComparison.Ordinal);
        Assert.DoesNotContain("#if DEBUG", program, StringComparison.Ordinal);
        Assert.DoesNotContain("cnd:noEmit", program, StringComparison.Ordinal);
        Assert.DoesNotContain("AwAUI.DevTools", File.ReadAllText(Path.Combine(project, projectFile)), StringComparison.Ordinal);
    }

    [Fact]
    public void Cross_template_devtools_reach_every_head_in_debug_builds_only()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run("new", "DevCross", "--template", "awaui-cross", "--platforms", "desktop,browser,ios,android,harmony",
            "--devtools", "--output", temp.Path, "--templates", TemplatesRoot);

        Assert.Equal(0, run.ExitCode);
        string src = Path.Combine(temp.Path, "DevCross", "src");
        foreach ((string program, string csproj, bool remote) in new[]
        {
            ("DevCross.Desktop/Program.cs", "DevCross.Desktop/DevCross.Desktop.csproj", false),
            ("DevCross.Browser/Program.cs", "DevCross.Browser/DevCross.Browser.csproj", false),
            ("DevCross.iOS/Program.cs", "DevCross.iOS/DevCross.iOS.csproj", true),
            ("DevCross.Android/MainActivity.cs", "DevCross.Android/DevCross.Android.csproj", true),
            ("DevCross.HarmonyOS/Native/AppEntry.cs", "DevCross.HarmonyOS/Native/DevCross.HarmonyOS.csproj", true),
        })
        {
            string code = File.ReadAllText(Path.Combine(src, program));
            Assert.Contains("#if DEBUG", code, StringComparison.Ordinal);
            Assert.Contains(".UseDevToolsPanel()", code, StringComparison.Ordinal);
            Assert.DoesNotContain("cnd:noEmit", code, StringComparison.Ordinal);
            Assert.DoesNotContain("using AwAUI.DevTools;", code, StringComparison.Ordinal);
            // 浏览器不能监听套接字，只有移动端开启远程检查
            Assert.Equal(remote, code.Contains(".UseRemoteDevTools()", StringComparison.Ordinal));
            string project = File.ReadAllText(Path.Combine(src, csproj));
            Assert.Contains("<PackageReference Include=\"AwAUI.DevTools\" Version=", project, StringComparison.Ordinal);
            Assert.Contains("Condition=\"'$(Configuration)' == 'Debug'\"", project, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Without_devtools_option_the_project_has_no_devtools_code()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run("new", "PlainSample", "--output", temp.Path, "--templates", TemplatesRoot);

        Assert.Equal(0, run.ExitCode);
        string project = Path.Combine(temp.Path, "PlainSample");
        string program = File.ReadAllText(Path.Combine(project, "Program.cs"));
        Assert.DoesNotContain("DevTools", program, StringComparison.Ordinal);
        Assert.DoesNotContain("#if DEBUG", program, StringComparison.Ordinal);
        Assert.DoesNotContain("cnd:noEmit", program, StringComparison.Ordinal);
        Assert.DoesNotContain("AwAUI.DevTools", File.ReadAllText(Path.Combine(project, "PlainSample.csproj")), StringComparison.Ordinal);
    }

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
        string buildProps = Path.Combine(project, "Directory.Build.props");
        Assert.True(File.Exists(csproj), "missing " + csproj);
        Assert.True(File.Exists(program), "missing " + program);
        Assert.True(File.Exists(buildProps), "missing " + buildProps);
        Assert.False(File.Exists(platformFactory), "unexpected legacy " + platformFactory);
        Assert.True(File.Exists(page), "missing " + page);

        string csprojText = File.ReadAllText(csproj);
        Assert.Contains("<RootNamespace>SampleApp</RootNamespace>", csprojText);
        Assert.Contains("AwAUI.Markup", csprojText);
        Assert.Contains("Include=\"AwAUI.Arc\" Version=\"" + CliApplication.ArcPackageVersion + "\"", csprojText);
        Assert.Contains("Include=\"AwAUI.Tailwind\" Version=\"" + CliApplication.PackageVersion + "\"", csprojText);
        Assert.DoesNotContain("AwAUIApp", csprojText);
        Assert.True(File.Exists(Path.Combine(project, "Styles", "app.css")));
        Assert.False(File.Exists(Path.Combine(project, "awaui.json")));
        string buildPropsText = File.ReadAllText(buildProps);
        Assert.Contains("<PublishAot Condition=", buildPropsText, StringComparison.Ordinal);
        // SizeOptimized 预设与诊断开关来自 AwAUI.Desktop 包的 buildTransitive props，模板不再复制一份
        Assert.DoesNotContain("RuntimeHostConfigurationOption", buildPropsText, StringComparison.Ordinal);

        string programText = File.ReadAllText(program);
        Assert.Contains("namespace SampleApp;", programText);
        Assert.Contains("AwAppBuilder.Create()", programText);
        Assert.Contains("ArcControls.Register();", programText);
        Assert.Contains("ArcTheme.Register();", programText);
        // 平台、渲染、文本引擎与主题都有默认值，模板不再写这些装配调用
        Assert.DoesNotContain("UsePlatformDetect()", programText);
        Assert.DoesNotContain("UseDefaultTextEngine()", programText);
        Assert.DoesNotContain("\"--software\"", programText);
        Assert.Contains("new MainPage()", programText);

        Assert.Contains("SampleApp", File.ReadAllText(Path.Combine(project, "README.md")));
        Assert.False(Directory.Exists(Path.Combine(project, ".template.config")), ".template.config must not be copied");

        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("AwAUIApp", File.ReadAllText(file));
    }

    [Fact]
    public void Template_AwAUI_package_versions_use_the_version_token()
    {
        // 模板不写死包版本：AwAUI 包统一使用 __AWAUI_VERSION__，AwAUI.Arc* 统一使用 __AWAUI_ARC_VERSION__，
        // 打包与 awaui new 时自动替换为根目录 Directory.Build.props 中的版本，避免版本漂移（#55）。
        var reference = new System.Text.RegularExpressions.Regex(
            "<PackageReference\\s+Include=\"(?<id>AwAUI(\\.[A-Za-z0-9]+)*)\"\\s+Version=\"(?<version>[^\"]*)\"");
        int checkedCount = 0;
        int checkedArcCount = 0;
        foreach (string file in Directory.EnumerateFiles(TemplatesRoot, "*.csproj", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(TemplatesRoot, file).Replace('\\', '/');
            if (!relative.StartsWith("awaui-", System.StringComparison.Ordinal) || relative.Contains("/bin/") || relative.Contains("/obj/"))
                continue;
            foreach (System.Text.RegularExpressions.Match match in reference.Matches(File.ReadAllText(file)))
            {
                string id = match.Groups["id"].Value;
                string expectedToken = id == "AwAUI.Arc" || id.StartsWith("AwAUI.Arc.", System.StringComparison.Ordinal)
                    ? "__AWAUI_ARC_VERSION__"
                    : "__AWAUI_VERSION__";
                Assert.True(match.Groups["version"].Value == expectedToken,
                    relative + " 中 " + id + " 写死了版本 " + match.Groups["version"].Value + "，应使用 " + expectedToken + "。");
                if (expectedToken == "__AWAUI_ARC_VERSION__") checkedArcCount++;
                else checkedCount++;
            }
        }
        Assert.True(checkedCount > 0);
        Assert.True(checkedArcCount >= 3);
    }

    [Fact]
    public void Desktop_template_references_only_published_packages()
    {
        // AwAUI.Markup.Compiler 是 IsPackable=false（编入 AwAUI.Markup 分析器包）：
        // 模板若直接引用它，dotnet new 生成的项目无法 restore；桌面平台则通过已发布的 AwAUI.Desktop.* 元包按 OS / RID 选择。
        string project = Path.Combine(TemplatesRoot, "awaui-app");
        string csproj = File.ReadAllText(Path.Combine(project, "AwAUIApp.csproj"));

        Assert.DoesNotContain("AwAUI.Markup.Compiler", csproj, System.StringComparison.Ordinal);

        // 必须引用已发布的桌面入口包与标记编译器。
        Assert.Contains("Include=\"AwAUI.Desktop.App\" Version=", csproj, System.StringComparison.Ordinal);
        Assert.Contains("Include=\"AwAUI.Markup\" Version=", csproj, System.StringComparison.Ordinal);

        // 入口包在构建时按 RuntimeIdentifier 或构建机操作系统选择平台，模板不再手写 OS 判断与三个平台包引用。
        Assert.DoesNotContain("IsOSPlatform", csproj, System.StringComparison.Ordinal);
        Assert.DoesNotContain("AwAUIDesktopRuntime", csproj, System.StringComparison.Ordinal);
        Assert.DoesNotContain("Include=\"AwAUI.Desktop.Windows\"", csproj, System.StringComparison.Ordinal);
        Assert.DoesNotContain("Include=\"AwAUI.Desktop.macOS\"", csproj, System.StringComparison.Ordinal);
        Assert.DoesNotContain("Include=\"AwAUI.Desktop.Linux\"", csproj, System.StringComparison.Ordinal);

        string program = File.ReadAllText(Path.Combine(project, "Program.cs"));
        Assert.Contains("AwAUI.Desktop", program, System.StringComparison.Ordinal);
        Assert.Contains("AwAppBuilder", program, System.StringComparison.Ordinal);
        // 平台由 AwAUI.Desktop.* 元包注册，AwAppBuilder 默认按当前 OS 选择，模板不再写 UsePlatformDetect()
        Assert.DoesNotContain("UsePlatformDetect()", program, System.StringComparison.Ordinal);

        Assert.False(File.Exists(Path.Combine(project, "PlatformFactory.cs")), "unexpected legacy PlatformFactory.cs");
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
