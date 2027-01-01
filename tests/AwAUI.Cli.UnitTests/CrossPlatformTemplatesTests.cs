using System;
using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

/// <summary>
/// 跨平台可选端模板（awaui-cross）与新增栈模板（awaui-shadcn / awaui-mvvm / awaui-csharp / awaui-lib）及 --list 测试。
/// </summary>
[Collection(RepoBuildCollection.Name)]
public sealed class CrossPlatformTemplatesTests
{
    static string TemplatesRoot => TestRepository.TemplatesRoot;

    [Theory]
    [InlineData("awaui-app/MainPage.awaui", "Count Dark")]
    [InlineData("awaui-arc/MainPage.awaui", "Dark Draft Items")]
    [InlineData("awaui-browser-app/MainPage.awaui", "Count")]
    [InlineData("awaui-netwasm-app/MainPage.awaui", "Count")]
    [InlineData("awaui-shadcn/MainPage.awaui", "Dark Draft Items")]
    [InlineData("awaui-cross/src/AwAUICrossApp/Pages/MainPage.awaui", "Count Dark Draft Items")]
    public void ReactiveSamplesUseGeneratedProperties(string path, string properties)
    {
        string page = File.ReadAllText(Path.Combine(TemplatesRoot, path));
        foreach (string property in properties.Split(' '))
        {
            string field = "_" + char.ToLowerInvariant(property[0]) + property[1..];
            // Only the declaration may reference the backing field.
            Assert.Matches($@"\[State\][^\n]*\b{field}\b", page);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(page, $@"\b{field}\b"));
            Assert.Matches($@"(@\(?| in ){property}\b", page);
        }
    }

    static void AssertNoTemplateArtifacts(string projectRoot, string sourceToken)
    {
        foreach (string file in Directory.EnumerateFiles(projectRoot, "*", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain(sourceToken, text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_TFM__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_DEFAULT_IOS_VER__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_CUSTOM_IOS_VER__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_IOS_MIN_VER__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_ANDROID_MIN_SDK__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_VERSION__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_ARC_VERSION__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__AWAUI_NETWASM_SDK_VERSION__", text, StringComparison.Ordinal);
            Assert.DoesNotContain("//#if", text, StringComparison.Ordinal);
            Assert.DoesNotContain("//#endif", text, StringComparison.Ordinal);
            Assert.DoesNotContain("<!--#if", text, StringComparison.Ordinal);
            Assert.DoesNotContain("<!--#endif", text, StringComparison.Ordinal);
            Assert.DoesNotContain("/*#if", text, StringComparison.Ordinal);
            Assert.DoesNotContain("/*#endif", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void New_list_displays_all_12_templates()
    {
        CliRun run = CliHarness.Run("new", "--list", "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);
        foreach (string name in new[]
        {
            "awaui-cross", "awaui-app", "awaui-arc", "awaui-shadcn", "awaui-mvvm", "awaui-csharp",
            "awaui-lib", "awaui-browser-app", "awaui-netwasm-app", "awaui-ios-app", "awaui-android-app", "awaui-harmony-app",
        })
        {
            Assert.Contains(name, run.Output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NetWasm_template_scaffolds_project_with_sdk_version_and_mjs_rewriting()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("new", "TinyWeb", "-t", "awaui-netwasm-app", "--devtools", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, "TinyWeb");
        string csproj = File.ReadAllText(Path.Combine(root, "TinyWeb.csproj"));
        Assert.Contains($"Sdk=\"NetWasm.Sdk/{CliApplication.NetWasmSdkVersion}\"", csproj);
        Assert.Contains("<TargetFramework>net10.0-netwasm</TargetFramework>", csproj);
        Assert.Contains($"Include=\"AwAUI.Browser.App\" Version=\"{CliApplication.PackageVersion}\"", csproj);
        Assert.Contains("Include=\"AwAUI.DevTools\"", csproj);

        string mainMjs = File.ReadAllText(Path.Combine(root, "wwwroot", "main.mjs"));
        Assert.Contains("./browser/TinyWeb.mjs", mainMjs);
        Assert.Contains("app.SyncHeap()", mainMjs);

        string program = File.ReadAllText(Path.Combine(root, "Program.cs"));
        Assert.Contains("[JSExport(\"start\")]", program);
        Assert.Contains("BrowserAppBuilder.StopAll()", program);
        Assert.Contains(".UseDevToolsPanel()", program);

        AssertNoTemplateArtifacts(root, "AwAUINetWasmApp");
    }

    [Fact]
    public void Cross_template_supports_netwasm_head_and_net11_shared_core_compat()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run(
            "new", "UnifiedWeb",
            "-t", "awaui-cross",
            "--platforms", "desktop,netwasm",
            "--framework", "net11.0",
            "-o", temp.Path,
            "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, "UnifiedWeb");
        Assert.True(File.Exists(Path.Combine(root, "src", "UnifiedWeb.Desktop", "UnifiedWeb.Desktop.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "UnifiedWeb.NetWasm", "UnifiedWeb.NetWasm.csproj")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "UnifiedWeb.Browser")));

        string coreCsproj = File.ReadAllText(Path.Combine(root, "src", "UnifiedWeb", "UnifiedWeb.csproj"));
        Assert.Contains("<TargetFrameworks>net10.0;net11.0</TargetFrameworks>", coreCsproj);

        string netwasmCsproj = File.ReadAllText(Path.Combine(root, "src", "UnifiedWeb.NetWasm", "UnifiedWeb.NetWasm.csproj"));
        Assert.Contains($"Sdk=\"NetWasm.Sdk/{CliApplication.NetWasmSdkVersion}\"", netwasmCsproj);
        Assert.Contains("<TargetFramework>net10.0-netwasm</TargetFramework>", netwasmCsproj);

        string mainMjs = File.ReadAllText(Path.Combine(root, "src", "UnifiedWeb.NetWasm", "wwwroot", "main.mjs"));
        Assert.Contains("./browser/UnifiedWeb.NetWasm.mjs", mainMjs);

        string slnx = File.ReadAllText(Path.Combine(root, "UnifiedWeb.slnx"));
        Assert.Contains("UnifiedWeb.NetWasm.csproj", slnx);
        Assert.DoesNotContain("UnifiedWeb.Browser.csproj", slnx);

        AssertNoTemplateArtifacts(root, "AwAUICrossApp");
    }

    [Fact]
    public void Interactive_wizard_creates_netwasm_project_from_prompts()
    {
        using var temp = new TempDirectory();
        using var input = new StringReader("WizardWasm\n3\ny\n");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exit = CliApplication.Run(
            ["new", "--interactive", "-o", temp.Path, "--templates", TemplatesRoot],
            input, stdout, stderr);

        Assert.Equal(0, exit);
        Assert.Equal("", stderr.ToString());
        Assert.Contains("AwAUI 项目创建向导", stdout.ToString());
        string root = Path.Combine(temp.Path, "WizardWasm");
        Assert.True(File.Exists(Path.Combine(root, "WizardWasm.csproj")));
        Assert.Contains("<TargetFramework>net10.0-netwasm</TargetFramework>", File.ReadAllText(Path.Combine(root, "WizardWasm.csproj")));
        Assert.Contains("AwAUI.DevTools", File.ReadAllText(Path.Combine(root, "WizardWasm.csproj")));
        AssertNoTemplateArtifacts(root, "AwAUINetWasmApp");
    }

    [Fact]
    public void Cross_template_default_includes_desktop_and_browser_with_arc_and_tests_only()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("new", "AcmePortal", "-t", "awaui-cross", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, "AcmePortal");
        Assert.True(File.Exists(Path.Combine(root, "AcmePortal.slnx")));
        Assert.True(File.Exists(Path.Combine(root, "AGENTS.md")));
        Assert.True(File.Exists(Path.Combine(root, "src", "AcmePortal", "AcmePortal.csproj")));
        Assert.False(File.Exists(Path.Combine(root, "src", "AcmePortal", "awaui.json")));
        Assert.True(File.Exists(Path.Combine(root, "src", "AcmePortal", "Styles", "app.css")));
        Assert.True(File.Exists(Path.Combine(root, "src", "AcmePortal.Desktop", "AcmePortal.Desktop.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "AcmePortal.Browser", "AcmePortal.Browser.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "tests", "AcmePortal.Tests", "AcmePortal.Tests.csproj")));

        Assert.False(Directory.Exists(Path.Combine(root, "src", "AcmePortal.iOS")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "AcmePortal.Android")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "AcmePortal.HarmonyOS")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "AcmePortal", "ViewModels")));

        string slnx = File.ReadAllText(Path.Combine(root, "AcmePortal.slnx"));
        Assert.Contains("AcmePortal.Desktop.csproj", slnx);
        Assert.Contains("AcmePortal.Browser.csproj", slnx);
        Assert.Contains("AcmePortal.Tests.csproj", slnx);
        Assert.DoesNotContain("AcmePortal.iOS.csproj", slnx);
        Assert.DoesNotContain("AcmePortal.Android.csproj", slnx);
        Assert.DoesNotContain("AcmePortal.HarmonyOS.csproj", slnx);

        string coreCsproj = File.ReadAllText(Path.Combine(root, "src", "AcmePortal", "AcmePortal.csproj"));
        Assert.Contains("<TargetFramework>net10.0</TargetFramework>", coreCsproj);
        Assert.Contains("Include=\"AwAUI.Arc\" Version=\"" + CliApplication.ArcPackageVersion + "\"", coreCsproj);
        Assert.Contains("Include=\"AwAUI.Tailwind\" Version=\"" + CliApplication.PackageVersion + "\"", coreCsproj);
        Assert.DoesNotContain("AwAUI.Shadcn", coreCsproj);

        string appCs = File.ReadAllText(Path.Combine(root, "src", "AcmePortal", "App.cs"));
        Assert.Contains("ArcControls.Register();", appCs);
        Assert.Contains("ArcTheme.Register();", appCs);

        string browserCsproj = File.ReadAllText(Path.Combine(root, "src", "AcmePortal.Browser", "AcmePortal.Browser.csproj"));
        Assert.Contains("<TargetFramework>net10.0-browser</TargetFramework>", browserCsproj);
        Assert.Contains("Include=\"AwAUI.Browser.App\" Version=\"" + CliApplication.PackageVersion + "\"", browserCsproj);

        AssertNoTemplateArtifacts(root, "AwAUICrossApp");
    }

    [Fact]
    public void Cross_template_allows_selecting_arbitrary_platform_subset_and_options()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run(
            "new", "FieldSuite",
            "-t", "awaui-multi",
            "--platforms", "desktop,ios,android",
            "--ui", "fluent",
            "--mvvm",
            "--no-tests",
            "--framework", "net11.0",
            "--bundle-id", "com.acme.fieldsuite",
            "-o", temp.Path,
            "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, "FieldSuite");
        Assert.True(File.Exists(Path.Combine(root, "src", "FieldSuite.Desktop", "FieldSuite.Desktop.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "FieldSuite.iOS", "FieldSuite.iOS.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "FieldSuite.Android", "FieldSuite.Android.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "FieldSuite", "ViewModels", "MainViewModel.cs")));

        Assert.False(Directory.Exists(Path.Combine(root, "src", "FieldSuite.Browser")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "FieldSuite.HarmonyOS")));
        Assert.False(Directory.Exists(Path.Combine(root, "tests")));
        Assert.False(File.Exists(Path.Combine(root, "src", "FieldSuite", "awaui.json")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "FieldSuite", "Styles")));

        string coreCsproj = File.ReadAllText(Path.Combine(root, "src", "FieldSuite", "FieldSuite.csproj"));
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", coreCsproj);
        Assert.Contains("AwAUI.Mvvm", coreCsproj);
        Assert.DoesNotContain("AwAUI.Shadcn", coreCsproj);

        string iosCsproj = File.ReadAllText(Path.Combine(root, "src", "FieldSuite.iOS", "FieldSuite.iOS.csproj"));
        Assert.Contains("<TargetFramework>net11.0-ios27.2</TargetFramework>", iosCsproj);
        Assert.Contains("<ApplicationId>com.acme.fieldsuite</ApplicationId>", iosCsproj);

        string androidCsproj = File.ReadAllText(Path.Combine(root, "src", "FieldSuite.Android", "FieldSuite.Android.csproj"));
        Assert.Contains("<TargetFramework>net11.0-android</TargetFramework>", androidCsproj);

        string androidManifest = File.ReadAllText(Path.Combine(root, "src", "FieldSuite.Android", "AndroidManifest.xml"));
        Assert.Contains("package=\"com.acme.fieldsuite\"", androidManifest);

        string slnx = File.ReadAllText(Path.Combine(root, "FieldSuite.slnx"));
        Assert.Contains("FieldSuite.Desktop.csproj", slnx);
        Assert.Contains("FieldSuite.iOS.csproj", slnx);
        Assert.Contains("FieldSuite.Android.csproj", slnx);
        Assert.DoesNotContain("FieldSuite.Browser.csproj", slnx);
        Assert.DoesNotContain("FieldSuite.HarmonyOS.csproj", slnx);
        Assert.DoesNotContain("FieldSuite.Tests.csproj", slnx);

        AssertNoTemplateArtifacts(root, "AwAUICrossApp");
    }

    [Fact]
    public void Cross_template_supports_all_platforms_and_rejects_unknown_platform()
    {
        using var temp = new TempDirectory();
        CliRun bad = CliHarness.Run("new", "BadApp", "-t", "awaui-cross", "--platforms", "desktop,symbian", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, bad.ExitCode);
        Assert.Contains("未知平台", bad.Error);

        CliRun all = CliHarness.Run("new", "OmniApp", "-t", "awaui-cross", "--platforms", "all", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, all.ExitCode);

        string root = Path.Combine(temp.Path, "OmniApp");
        Assert.True(File.Exists(Path.Combine(root, "src", "OmniApp.Desktop", "OmniApp.Desktop.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "OmniApp.Browser", "OmniApp.Browser.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "OmniApp.NetWasm", "OmniApp.NetWasm.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "OmniApp.iOS", "OmniApp.iOS.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "OmniApp.Android", "OmniApp.Android.csproj")));
        Assert.True(File.Exists(Path.Combine(root, "src", "OmniApp.HarmonyOS", "Native", "OmniApp.HarmonyOS.csproj")));
        AssertNoTemplateArtifacts(root, "AwAUICrossApp");
    }

    [Fact]
    public void Cross_template_unifies_net11_framework_across_all_heads_and_supports_custom_ios_version()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run(
            "new", "UnifiedApp",
            "-t", "awaui-cross",
            "--platforms", "all",
            "--framework", "net11.0",
            "--ios-version", "27.0",
            "-o", temp.Path,
            "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, "UnifiedApp");
        // all 包含 NetWasm（net10.0-netwasm），因此共享核心库多目标 net10.0;net11.0 以同时兼容全部头项目
        Assert.Contains("<TargetFrameworks>net10.0;net11.0</TargetFrameworks>", File.ReadAllText(Path.Combine(root, "src", "UnifiedApp", "UnifiedApp.csproj")));
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", File.ReadAllText(Path.Combine(root, "src", "UnifiedApp.Desktop", "UnifiedApp.Desktop.csproj")));
        Assert.Contains("<TargetFramework>net11.0-browser</TargetFramework>", File.ReadAllText(Path.Combine(root, "src", "UnifiedApp.Browser", "UnifiedApp.Browser.csproj")));
        Assert.Contains("<TargetFramework>net10.0-netwasm</TargetFramework>", File.ReadAllText(Path.Combine(root, "src", "UnifiedApp.NetWasm", "UnifiedApp.NetWasm.csproj")));
        Assert.Contains("<TargetFramework>net11.0-ios27.0</TargetFramework>", File.ReadAllText(Path.Combine(root, "src", "UnifiedApp.iOS", "UnifiedApp.iOS.csproj")));
        Assert.Contains("<TargetFramework>net11.0-android</TargetFramework>", File.ReadAllText(Path.Combine(root, "src", "UnifiedApp.Android", "UnifiedApp.Android.csproj")));
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", File.ReadAllText(Path.Combine(root, "src", "UnifiedApp.HarmonyOS", "Native", "UnifiedApp.HarmonyOS.csproj")));
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", File.ReadAllText(Path.Combine(root, "tests", "UnifiedApp.Tests", "UnifiedApp.Tests.csproj")));
        AssertNoTemplateArtifacts(root, "AwAUICrossApp");
    }

    [Fact]
    public void Cross_and_desktop_templates_support_all_ui_stacks()
    {
        using var temp = new TempDirectory();
        CliRun crossRun = CliHarness.Run(
            "new", "ArcPortal",
            "-t", "awaui-cross",
            "--ui", "arc",
            "--mvvm",
            "-o", temp.Path,
            "--templates", TemplatesRoot);
        Assert.Equal(0, crossRun.ExitCode);

        string crossRoot = Path.Combine(temp.Path, "ArcPortal");
        string crossCoreCsproj = File.ReadAllText(Path.Combine(crossRoot, "src", "ArcPortal", "ArcPortal.csproj"));
        Assert.Contains("Include=\"AwAUI.Arc\" Version=\"" + CliApplication.ArcPackageVersion + "\"", crossCoreCsproj);
        Assert.Contains("AwAUI.Tailwind", crossCoreCsproj);
        Assert.DoesNotContain("AwAUI.Shadcn", crossCoreCsproj);
        Assert.True(File.Exists(Path.Combine(crossRoot, "src", "ArcPortal", "Styles", "app.css")));
        Assert.False(File.Exists(Path.Combine(crossRoot, "src", "ArcPortal", "awaui.json")));

        string crossApp = File.ReadAllText(Path.Combine(crossRoot, "src", "ArcPortal", "App.cs"));
        Assert.Contains("ArcControls.Register();", crossApp);
        Assert.Contains("ArcTheme.Register();", crossApp);

        string crossPage = File.ReadAllText(Path.Combine(crossRoot, "src", "ArcPortal", "Pages", "MainPage.awaui"));
        Assert.Contains("ArcTheme.Attach(root);", crossPage);
        Assert.Contains("ObservableStateAdapter.For(", crossPage);
        AssertNoTemplateArtifacts(crossRoot, "AwAUICrossApp");

        CliRun crossShadcn = CliHarness.Run(
            "new", "ShadcnPortal",
            "-t", "awaui-cross",
            "--ui", "shadcn",
            "-o", temp.Path,
            "--templates", TemplatesRoot);
        Assert.Equal(0, crossShadcn.ExitCode);
        string crossShadcnRoot = Path.Combine(temp.Path, "ShadcnPortal");
        Assert.True(File.Exists(Path.Combine(crossShadcnRoot, "src", "ShadcnPortal", "awaui.json")));
        Assert.Contains("AwAUI.Shadcn", File.ReadAllText(Path.Combine(crossShadcnRoot, "src", "ShadcnPortal", "ShadcnPortal.csproj")));
        AssertNoTemplateArtifacts(crossShadcnRoot, "AwAUICrossApp");

        CliRun desktopRun = CliHarness.Run(
            "new", "ArcDesktop",
            "-t", "awaui-app",
            "--framework", "net11.0",
            "-o", temp.Path,
            "--templates", TemplatesRoot);
        Assert.Equal(0, desktopRun.ExitCode);

        string desktopRoot = Path.Combine(temp.Path, "ArcDesktop");
        string desktopCsproj = File.ReadAllText(Path.Combine(desktopRoot, "ArcDesktop.csproj"));
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", desktopCsproj);
        Assert.Contains("Include=\"AwAUI.Arc\" Version=\"" + CliApplication.ArcPackageVersion + "\"", desktopCsproj);
        Assert.True(File.Exists(Path.Combine(desktopRoot, "Styles", "app.css")));
        Assert.False(File.Exists(Path.Combine(desktopRoot, "awaui.json")));
        AssertNoTemplateArtifacts(desktopRoot, "AwAUIApp");

        CliRun desktopFluent = CliHarness.Run(
            "new", "FluentDesktop",
            "-t", "awaui-app",
            "--ui", "fluent",
            "-o", temp.Path,
            "--templates", TemplatesRoot);
        Assert.Equal(0, desktopFluent.ExitCode);
        string desktopFluentRoot = Path.Combine(temp.Path, "FluentDesktop");
        string desktopFluentCsproj = File.ReadAllText(Path.Combine(desktopFluentRoot, "FluentDesktop.csproj"));
        Assert.DoesNotContain("AwAUI.Arc", desktopFluentCsproj);
        Assert.DoesNotContain("AwAUI.Shadcn", desktopFluentCsproj);
        Assert.False(Directory.Exists(Path.Combine(desktopFluentRoot, "Styles")));
        AssertNoTemplateArtifacts(desktopFluentRoot, "AwAUIApp");
    }

    [Fact]
    public void Standalone_arc_template_uses_arc_theme_and_devtools_by_default()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("new", "MyArcStudio", "-t", "awaui-arc", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, "MyArcStudio");
        string csproj = File.ReadAllText(Path.Combine(root, "MyArcStudio.csproj"));
        Assert.Contains("Include=\"AwAUI.Arc\" Version=\"" + CliApplication.ArcPackageVersion + "\"", csproj);
        Assert.Contains("Include=\"AwAUI.Tailwind\" Version=\"" + CliApplication.PackageVersion + "\"", csproj);
        Assert.Contains("Include=\"AwAUI.DevTools\" Version=\"" + CliApplication.PackageVersion + "\"", csproj);

        string program = File.ReadAllText(Path.Combine(root, "Program.cs"));
        Assert.Contains("ArcControls.Register();", program);
        Assert.Contains(".UseArcTheme()", program);
        Assert.Contains(".UseDevToolsPanel()", program);

        Assert.True(File.Exists(Path.Combine(root, "Styles", "app.css")));
        Assert.True(File.Exists(Path.Combine(root, "Directory.Build.props")));
        AssertNoTemplateArtifacts(root, "AwAUIArcApp");

        CliRun noDevTools = CliHarness.Run("new", "MyArcRelease", "-t", "awaui-arc-app", "--no-devtools", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, noDevTools.ExitCode);
        string noDtRoot = Path.Combine(temp.Path, "MyArcRelease");
        Assert.DoesNotContain("AwAUI.DevTools", File.ReadAllText(Path.Combine(noDtRoot, "MyArcRelease.csproj")));
        Assert.DoesNotContain("UseDevToolsPanel", File.ReadAllText(Path.Combine(noDtRoot, "Program.cs")));
        AssertNoTemplateArtifacts(noDtRoot, "AwAUIArcApp");
    }

    [Fact]
    public void Single_platform_templates_support_net11_framework_and_ios_version()
    {
        using var temp = new TempDirectory();

        CliRun browser = CliHarness.Run("new", "Web11", "-t", "awaui-browser-app", "--framework", "net11.0", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, browser.ExitCode);
        Assert.Contains("<TargetFramework>net11.0-browser</TargetFramework>", File.ReadAllText(Path.Combine(temp.Path, "Web11", "Web11.csproj")));
        AssertNoTemplateArtifacts(Path.Combine(temp.Path, "Web11"), "AwAUIBrowserApp");

        CliRun ios = CliHarness.Run("new", "Ios11", "-t", "awaui-ios-app", "--framework", "net11.0", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, ios.ExitCode);
        Assert.Contains("<TargetFramework>net11.0-ios27.2</TargetFramework>", File.ReadAllText(Path.Combine(temp.Path, "Ios11", "Ios11.csproj")));
        AssertNoTemplateArtifacts(Path.Combine(temp.Path, "Ios11"), "AwAUIIosApp");

        CliRun iosCustom = CliHarness.Run("new", "IosCustom", "-t", "awaui-ios-app", "--framework", "net10.0", "--ios-version", "26.2", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, iosCustom.ExitCode);
        Assert.Contains("<TargetFramework>net10.0-ios26.2</TargetFramework>", File.ReadAllText(Path.Combine(temp.Path, "IosCustom", "IosCustom.csproj")));
        AssertNoTemplateArtifacts(Path.Combine(temp.Path, "IosCustom"), "AwAUIIosApp");

        CliRun android = CliHarness.Run("new", "Droid11", "-t", "awaui-android-app", "--framework", "net11.0", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, android.ExitCode);
        Assert.Contains("<TargetFramework>net11.0-android</TargetFramework>", File.ReadAllText(Path.Combine(temp.Path, "Droid11", "Droid11.csproj")));
        Assert.False(File.Exists(Path.Combine(temp.Path, "Droid11", "Resources", "drawable", "tv_banner.xml")));
        Assert.DoesNotContain("LEANBACK_LAUNCHER", File.ReadAllText(Path.Combine(temp.Path, "Droid11", "MainActivity.cs")));
        Assert.DoesNotContain("android:banner", File.ReadAllText(Path.Combine(temp.Path, "Droid11", "AndroidManifest.xml")));
        AssertNoTemplateArtifacts(Path.Combine(temp.Path, "Droid11"), "AwAUIAndroidApp");

        CliRun androidTv = CliHarness.Run("new", "LivingRoomTv", "-t", "awaui-android-app", "--android-tv", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, androidTv.ExitCode);
        string tvRoot = Path.Combine(temp.Path, "LivingRoomTv");
        Assert.True(File.Exists(Path.Combine(tvRoot, "Resources", "drawable", "tv_banner.xml")));
        string tvManifest = File.ReadAllText(Path.Combine(tvRoot, "AndroidManifest.xml"));
        Assert.Contains("android.software.leanback", tvManifest);
        Assert.Contains("android.hardware.touchscreen", tvManifest);
        Assert.Contains("android:banner=\"@drawable/tv_banner\"", tvManifest);
        string tvActivity = File.ReadAllText(Path.Combine(tvRoot, "MainActivity.cs"));
        Assert.Contains("Intent.CategoryLeanbackLauncher", tvActivity);
        Assert.Contains("ConfigChanges.Navigation", tvActivity);
        AssertNoTemplateArtifacts(tvRoot, "AwAUIAndroidApp");

        CliRun crossTv = CliHarness.Run("new", "CrossTv", "-t", "awaui-cross", "--platforms", "desktop,android", "--android-tv", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, crossTv.ExitCode);
        string crossTvAndroid = Path.Combine(temp.Path, "CrossTv", "src", "CrossTv.Android");
        Assert.True(File.Exists(Path.Combine(crossTvAndroid, "Resources", "drawable", "tv_banner.xml")));
        Assert.Contains("android.software.leanback", File.ReadAllText(Path.Combine(crossTvAndroid, "AndroidManifest.xml")));
        Assert.Contains("Intent.CategoryLeanbackLauncher", File.ReadAllText(Path.Combine(crossTvAndroid, "MainActivity.cs")));
        AssertNoTemplateArtifacts(Path.Combine(temp.Path, "CrossTv"), "AwAUICrossApp");

        CliRun harmony = CliHarness.Run("new", "Harmony11", "-t", "awaui-harmony-app", "--framework", "net11.0", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, harmony.ExitCode);
        Assert.Contains("<TargetFramework>net11.0</TargetFramework>", File.ReadAllText(Path.Combine(temp.Path, "Harmony11", "Native", "Harmony11.csproj")));
        AssertNoTemplateArtifacts(Path.Combine(temp.Path, "Harmony11"), "AwAUIHarmonyApp");
    }

    [Theory]
    [InlineData("awaui-arc", "AwAUIArcApp", "DemoArc.csproj")]
    [InlineData("awaui-shadcn", "AwAUIShadcnApp", "DemoShadcn.csproj")]
    [InlineData("awaui-mvvm", "AwAUIMvvmApp", "DemoMvvm.csproj")]
    [InlineData("awaui-csharp", "AwAUICSharpApp", "DemoCSharp.csproj")]
    [InlineData("awaui-lib", "AwAUIComponentLib", "DemoLib.csproj")]
    public void New_specialized_templates_generate_clean_projects(string templateName, string sourceToken, string expectedCsproj)
    {
        using var temp = new TempDirectory();
        string projectName = Path.GetFileNameWithoutExtension(expectedCsproj);
        CliRun run = CliHarness.Run("new", projectName, "-t", templateName, "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, projectName);
        Assert.True(File.Exists(Path.Combine(root, expectedCsproj)));
        AssertNoTemplateArtifacts(root, sourceToken);
    }

    [Fact]
    public void Awaui_csharp_template_compiles_cleanly_against_repo()
    {
        using var temp = new TempDirectory();
        CliRun run = CliHarness.Run("new", "PureCodeSmoke", "-t", "awaui-csharp", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, run.ExitCode);

        string root = Path.Combine(temp.Path, "PureCodeSmoke");
        // macOS 上 Path.GetTempPath() 返回 /var/folders/...（/private/var 的符号链接），会导致 MSBuild 计算相对 ProjectReference 路径差一级。
        if (OperatingSystem.IsMacOS() && root.StartsWith("/var/", StringComparison.Ordinal))
            root = "/private" + root;
        string csprojPath = Path.Combine(root, "PureCodeSmoke.csproj");
        string mainView = File.ReadAllText(Path.Combine(root, "MainView.cs"));
        Assert.DoesNotContain("ComponentStyleSheet", mainView);
        Assert.Contains("protected override string GlobalStyleSheet", mainView);
        Assert.Contains("Text.BindFormatted(", mainView);

        string desktopProject = Path.Combine(TestRepository.Root, "src", "AwAUI.Desktop", "AwAUI.Desktop.csproj");
        string fluentProject = Path.Combine(TestRepository.Root, "src", "AwAUI.Themes.Fluent", "AwAUI.Themes.Fluent.csproj");
        string localCsproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <RootNamespace>PureCodeSmoke</RootNamespace>
                <Nullable>enable</Nullable>
                <ImplicitUsings>disable</ImplicitUsings>
                <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
              </PropertyGroup>
              <ItemGroup>
                <ProjectReference Include="{desktopProject}" />
                <ProjectReference Include="{fluentProject}" />
              </ItemGroup>
            </Project>
            """;
        File.WriteAllText(csprojPath, localCsproj);

        // 与测试程序集相同的配置：CI 已经以 Release 构建了整个仓库，复用其输出，而不是在并行测试负载下从头构建 Debug 依赖链
#if DEBUG
        const string configuration = "Debug";
#else
        const string configuration = "Release";
#endif
        DotnetResult build = DotnetProcess.Run(root, "build", csprojPath, "-c", configuration, "--nologo", "-v", "minimal");
        Assert.True(build.ExitCode == 0, $"awaui-csharp template failed to compile:{Environment.NewLine}{build.Output}{Environment.NewLine}{build.Error}");
    }

    [Fact]
    public void Browser_templates_use_runMain_and_the_browser_entry_package()
    {
        using var temp = new TempDirectory();

        CliRun cross = CliHarness.Run("new", "WebCross", "-t", "awaui-cross", "--platforms", "browser", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, cross.ExitCode);
        string crossBrowser = Path.Combine(temp.Path, "WebCross", "src", "WebCross.Browser");
        string crossMainJs = File.ReadAllText(Path.Combine(crossBrowser, "wwwroot", "main.js"));
        string crossProgram = File.ReadAllText(Path.Combine(crossBrowser, "Program.cs"));
        Assert.Contains("createAwAuiRuntime", crossMainJs);
        Assert.Contains("runtime.runMain(", crossMainJs);
        Assert.DoesNotContain("await dotnet.run()", crossMainJs);
        // 字体、渲染器选择与挂载都在 AwAUI.Browser.App 里，头项目只剩一行入口
        Assert.Contains("BrowserAppBuilder.Create()", crossProgram);
        Assert.Contains(".RunApplicationAsync(new App(\"WebAssembly\"), args)", crossProgram);
        Assert.Contains("// .UseFallbackFont(", crossProgram);
        Assert.DoesNotContain("SingleViewApplicationLifetime", crossProgram);
        Assert.False(Directory.Exists(Path.Combine(crossBrowser, "Fonts")));
        string crossCsproj = File.ReadAllText(Path.Combine(crossBrowser, "WebCross.Browser.csproj"));
        Assert.Contains("Include=\"AwAUI.Browser.App\" Version=\"" + CliApplication.PackageVersion + "\"", crossCsproj);
        Assert.DoesNotContain("EmbeddedResource", crossCsproj);

        CliRun standalone = CliHarness.Run("new", "WebSolo", "-t", "awaui-browser-app", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(0, standalone.ExitCode);
        string soloRoot = Path.Combine(temp.Path, "WebSolo");
        string soloMainJs = File.ReadAllText(Path.Combine(soloRoot, "wwwroot", "main.js"));
        string soloProgram = File.ReadAllText(Path.Combine(soloRoot, "Program.cs"));
        Assert.Contains("createAwAuiRuntime", soloMainJs);
        Assert.Contains("runtime.runMain(", soloMainJs);
        Assert.DoesNotContain("await dotnet.run()", soloMainJs);
        Assert.Contains("BrowserAppBuilder.Create()", soloProgram);
        Assert.Contains(".RunAsync<MainPage>(args)", soloProgram);
        Assert.Contains("// .UseFallbackFont(", soloProgram);
        Assert.False(Directory.Exists(Path.Combine(soloRoot, "Fonts")));
        string soloCsproj = File.ReadAllText(Path.Combine(soloRoot, "WebSolo.csproj"));
        Assert.Contains("Include=\"AwAUI.Browser.App\" Version=\"" + CliApplication.PackageVersion + "\"", soloCsproj);
        Assert.DoesNotContain("Include=\"AwAUI.Rhi.WebGL\"", soloCsproj);
    }
}
