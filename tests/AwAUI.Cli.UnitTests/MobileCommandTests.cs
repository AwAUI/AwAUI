using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class MobileCommandTests
{
    static string TemplatesRoot => TestRepository.TemplatesRoot;

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Mobile_help_lists_all_subcommands(string helpArg)
    {
        CliRun run = CliHarness.Run("mobile", helpArg);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("new", run.Output);
        Assert.Contains("build", run.Output);
        Assert.Contains("doctor", run.Output);
    }

    [Fact]
    public void Top_level_help_documents_mobile_command()
    {
        CliRun run = CliHarness.Run("--help");
        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("mobile", run.Output);
    }

    [Fact]
    public void Mobile_new_ios_scaffolds_project_replaces_tokens_and_patches_bundle_id()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run(
            "mobile", "new", "DemoIos",
            "--platform", "ios",
            "--bundle-id", "com.acme.demoios",
            "-o", temp.Path,
            "--templates", TemplatesRoot);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("BundleId: com.acme.demoios", run.Output);

        string project = Path.Combine(temp.Path, "DemoIos");
        string csproj = Path.Combine(project, "DemoIos.csproj");
        string plist = Path.Combine(project, "Info.plist");
        string program = Path.Combine(project, "Program.cs");
        string mainPage = Path.Combine(project, "MainPage.cs");
        string readme = Path.Combine(project, "README.md");

        Assert.True(File.Exists(csproj), "missing " + csproj);
        Assert.True(File.Exists(plist), "missing " + plist);
        Assert.True(File.Exists(program), "missing " + program);
        Assert.True(File.Exists(mainPage), "missing " + mainPage);
        Assert.True(File.Exists(readme), "missing " + readme);
        Assert.False(Directory.Exists(Path.Combine(project, ".template.config")));

        string csprojText = File.ReadAllText(csproj);
        Assert.Contains("<TargetFramework>net10.0-ios26.0</TargetFramework>", csprojText);
        Assert.Contains("<OutputType>Exe</OutputType>", csprojText);
        Assert.Contains("<SupportedOSPlatformVersion>15.0</SupportedOSPlatformVersion>", csprojText);
        Assert.Contains("<ApplicationId>com.acme.demoios</ApplicationId>", csprojText);
        Assert.Contains("<RootNamespace>DemoIos</RootNamespace>", csprojText);
        Assert.Contains("Include=\"AwAUI.Markup\"", csprojText);
        Assert.Contains("Include=\"AwAUI.iOS.App\"", csprojText);
        Assert.DoesNotContain("Include=\"AwAUI.Rhi.Metal\"", csprojText);

        string plistText = File.ReadAllText(plist);
        Assert.Contains("<string>DemoIos</string>", plistText);
        Assert.Contains("<string>com.acme.demoios</string>", plistText);
        Assert.Contains("UIApplicationSupportsIndirectInputEvents", plistText);
        Assert.Contains("UISupportedInterfaceOrientations", plistText);
        Assert.Contains("AwAUISceneDelegate", plistText);

        string programText = File.ReadAllText(program);
        Assert.Contains("namespace DemoIos;", programText);
        // 平台、Metal 渲染器、字体与挂载都在 AwAUI.iOS.App 的 IosAppBuilder 里
        Assert.Contains("IosAppBuilder.Create()", programText);
        Assert.Contains(".Run(args, context => new MainPage(context.Platform, context.Renderer.Name))", programText);
        Assert.DoesNotContain("MetalRenderer", programText);

        string mainPageText = File.ReadAllText(mainPage);
        Assert.Contains("namespace DemoIos;", mainPageText);

        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("AwAUIIosApp", File.ReadAllText(file));
    }

    [Fact]
    public void Mobile_new_android_scaffolds_project_replaces_tokens_and_patches_bundle_id()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run(
            "mobile", "new", "DemoAndroid",
            "--platform", "android",
            "--bundle-id", "com.acme.demoandroid",
            "-o", temp.Path,
            "--templates", TemplatesRoot);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("BundleId: com.acme.demoandroid", run.Output);

        string project = Path.Combine(temp.Path, "DemoAndroid");
        string csproj = Path.Combine(project, "DemoAndroid.csproj");
        string manifest = Path.Combine(project, "AndroidManifest.xml");
        string mainActivity = Path.Combine(project, "MainActivity.cs");
        string mainPage = Path.Combine(project, "MainPage.cs");
        string readme = Path.Combine(project, "README.md");

        Assert.True(File.Exists(csproj), "missing " + csproj);
        Assert.True(File.Exists(manifest), "missing " + manifest);
        Assert.True(File.Exists(mainActivity), "missing " + mainActivity);
        Assert.True(File.Exists(mainPage), "missing " + mainPage);
        Assert.True(File.Exists(readme), "missing " + readme);
        Assert.False(Directory.Exists(Path.Combine(project, ".template.config")));

        string csprojText = File.ReadAllText(csproj);
        Assert.Contains("<TargetFramework>net10.0-android</TargetFramework>", csprojText);
        Assert.Contains("<OutputType>Exe</OutputType>", csprojText);
        Assert.Contains("<SupportedOSPlatformVersion>26.0</SupportedOSPlatformVersion>", csprojText);
        Assert.Contains("<ApplicationId>com.acme.demoandroid</ApplicationId>", csprojText);
        Assert.Contains("<RootNamespace>DemoAndroid</RootNamespace>", csprojText);
        Assert.Contains("Include=\"AwAUI.Markup\"", csprojText);
        Assert.Contains("Include=\"AwAUI.Android.App\"", csprojText);
        Assert.DoesNotContain("Include=\"AwAUI.Rhi.Gles\"", csprojText);

        string manifestText = File.ReadAllText(manifest);
        Assert.Contains("package=\"com.acme.demoandroid\"", manifestText);
        Assert.Contains("android.permission.INTERNET", manifestText);
        Assert.Contains("android:hardwareAccelerated=\"true\"", manifestText);
        Assert.Contains("android:label=\"DemoAndroid\"", manifestText);

        string activityText = File.ReadAllText(mainActivity);
        Assert.Contains("namespace DemoAndroid;", activityText);
        // 平台、OpenGL ES 渲染器、字体与挂载都在 AwAUI.Android.App 的 AwAUIActivity 里
        Assert.Contains(": AwAUIActivity", activityText);
        Assert.Contains("protected override Node CreateMainView(AppHostContext context)", activityText);
        Assert.DoesNotContain("GlesRenderer", activityText);
        Assert.Contains("ConfigChanges.Orientation", activityText);
        Assert.Contains("ConfigChanges.ScreenSize", activityText);
        Assert.Contains("ConfigChanges.KeyboardHidden", activityText);

        string mainPageText = File.ReadAllText(mainPage);
        Assert.Contains("namespace DemoAndroid;", mainPageText);

        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("AwAUIAndroidApp", File.ReadAllText(file));
    }

    [Fact]
    public void Mobile_new_all_creates_ios_and_android_with_matching_bundle_ids()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run(
            "mobile", "new", "DualApp",
            "--platform", "all",
            "--bundle-id", "com.acme.dualapp",
            "-o", temp.Path,
            "--templates", TemplatesRoot);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);

        string root = Path.Combine(temp.Path, "DualApp");
        string iosDir = Path.Combine(root, "iOS");
        string androidDir = Path.Combine(root, "Android");

        Assert.True(File.Exists(Path.Combine(iosDir, "DualApp.csproj")));
        Assert.True(File.Exists(Path.Combine(iosDir, "Info.plist")));
        Assert.True(File.Exists(Path.Combine(iosDir, "Program.cs")));
        Assert.True(File.Exists(Path.Combine(androidDir, "DualApp.csproj")));
        Assert.True(File.Exists(Path.Combine(androidDir, "AndroidManifest.xml")));
        Assert.True(File.Exists(Path.Combine(androidDir, "MainActivity.cs")));

        Assert.Contains("<ApplicationId>com.acme.dualapp</ApplicationId>", File.ReadAllText(Path.Combine(iosDir, "DualApp.csproj")));
        Assert.Contains("<string>com.acme.dualapp</string>", File.ReadAllText(Path.Combine(iosDir, "Info.plist")));
        Assert.Contains("<ApplicationId>com.acme.dualapp</ApplicationId>", File.ReadAllText(Path.Combine(androidDir, "DualApp.csproj")));
        Assert.Contains("package=\"com.acme.dualapp\"", File.ReadAllText(Path.Combine(androidDir, "AndroidManifest.xml")));

        foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            string text = File.ReadAllText(file);
            Assert.DoesNotContain("AwAUIIosApp", text);
            Assert.DoesNotContain("AwAUIAndroidApp", text);
        }

        // 非空目录不带 --force 应拒绝
        CliRun second = CliHarness.Run("mobile", "new", "DualApp", "--platform", "all", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, second.ExitCode);
        Assert.Contains("非空", second.Error);

        // 带 --force 应覆盖成功
        CliRun forced = CliHarness.Run("mobile", "new", "DualApp", "--platform", "all", "-o", temp.Path, "--templates", TemplatesRoot, "--force");
        Assert.Equal(CliApplication.ExitSuccess, forced.ExitCode);
    }

    [Theory]
    [InlineData("awaui-ios", "AliasIos", "Info.plist", "AwAUIIosApp")]
    [InlineData("awaui-android", "AliasAndroid", "AndroidManifest.xml", "AwAUIAndroidApp")]
    public void New_command_accepts_mobile_short_name_aliases_and_replaces_plist_and_xml(
        string shortName,
        string appName,
        string manifestFile,
        string sourceToken)
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run(
            "new", appName,
            "--template", shortName,
            "--output", temp.Path,
            "--templates", TemplatesRoot);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        string project = Path.Combine(temp.Path, appName);
        Assert.True(File.Exists(Path.Combine(project, appName + ".csproj")));
        Assert.Contains(appName, File.ReadAllText(Path.Combine(project, manifestFile)));

        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain(sourceToken, File.ReadAllText(file));
    }

    [Fact]
    public void Mobile_new_rejects_invalid_platform_name_and_bundle_id()
    {
        using var temp = new TempDirectory();

        CliRun badPlatform = CliHarness.Run("mobile", "new", "DemoApp", "--platform", "winphone", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, badPlatform.ExitCode);
        Assert.Contains("--platform", badPlatform.Error);

        CliRun badName = CliHarness.Run("mobile", "new", "9Invalid", "--platform", "ios", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, badName.ExitCode);
        Assert.Contains("项目名", badName.Error);

        CliRun badBundle = CliHarness.Run("mobile", "new", "DemoApp", "--platform", "android", "--bundle-id", "notabundle", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, badBundle.ExitCode);
        Assert.Contains("--bundle-id", badBundle.Error);

        CliRun hyphenOnAndroid = CliHarness.Run("mobile", "new", "DemoApp", "--platform", "android", "--bundle-id", "com.acme.my-app", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, hyphenOnAndroid.ExitCode);
        Assert.Contains("--bundle-id", hyphenOnAndroid.Error);

        CliRun missingName = CliHarness.Run("mobile", "new", "--platform", "ios");
        Assert.Equal(CliApplication.ExitFailure, missingName.ExitCode);
    }

    [Fact]
    public void Mobile_build_dry_run_supports_ios_device_simulator_and_publish()
    {
        using var temp = new TempDirectory();
        CliRun scaffold = CliHarness.Run("mobile", "new", "IosBuild", "--platform", "ios", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitSuccess, scaffold.ExitCode);

        string project = Path.Combine(temp.Path, "IosBuild");

        CliRun deviceBuild = CliHarness.Run("mobile", "build", project, "--platform", "ios", "--dry-run");
        Assert.Equal(CliApplication.ExitSuccess, deviceBuild.ExitCode);
        Assert.Contains("dotnet build", deviceBuild.Output);
        Assert.Contains("-c Release", deviceBuild.Output);
        Assert.Contains("-f net10.0-ios26.0", deviceBuild.Output);
        Assert.Contains("-r ios-arm64", deviceBuild.Output);

        CliRun simBuild = CliHarness.Run("mobile", "build", project, "--platform", "ios", "--simulator", "-c", "Debug", "--dry-run");
        Assert.Equal(CliApplication.ExitSuccess, simBuild.ExitCode);
        Assert.Contains("dotnet build", simBuild.Output);
        Assert.Contains("-c Debug", simBuild.Output);
        Assert.Contains("-f net10.0-ios26.0", simBuild.Output);
        Assert.Contains("-r iossimulator-arm64", simBuild.Output);

        CliRun pubBuild = CliHarness.Run("mobile", "build", project, "--platform", "ios", "--publish", "--dry-run");
        Assert.Equal(CliApplication.ExitSuccess, pubBuild.ExitCode);
        Assert.Contains("dotnet publish", pubBuild.Output);
        Assert.Contains("-f net10.0-ios26.0", pubBuild.Output);
        Assert.Contains("-r ios-arm64", pubBuild.Output);
    }

    [Fact]
    public void Mobile_build_dry_run_supports_android_and_custom_rid()
    {
        using var temp = new TempDirectory();
        CliRun scaffold = CliHarness.Run("mobile", "new", "DroidBuild", "--platform", "android", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitSuccess, scaffold.ExitCode);

        string project = Path.Combine(temp.Path, "DroidBuild");

        CliRun defaultBuild = CliHarness.Run("mobile", "build", project, "--platform", "android", "--dry-run");
        Assert.Equal(CliApplication.ExitSuccess, defaultBuild.ExitCode);
        Assert.Contains("dotnet build", defaultBuild.Output);
        Assert.Contains("-c Release", defaultBuild.Output);
        Assert.Contains("-f net10.0-android", defaultBuild.Output);
        Assert.Contains("-r android-arm64", defaultBuild.Output);

        CliRun publishX64 = CliHarness.Run("mobile", "build", project, "--platform", "android", "--publish", "--rid", "android-x64", "-c", "Debug", "--dry-run");
        Assert.Equal(CliApplication.ExitSuccess, publishX64.ExitCode);
        Assert.Contains("dotnet publish", publishX64.Output);
        Assert.Contains("-c Debug", publishX64.Output);
        Assert.Contains("-f net10.0-android", publishX64.Output);
        Assert.Contains("-r android-x64", publishX64.Output);
    }

    [Fact]
    public void Mobile_build_dry_run_all_builds_both_ios_and_android_and_supports_auto_inference()
    {
        using var temp = new TempDirectory();
        CliRun scaffold = CliHarness.Run("mobile", "new", "OmniApp", "--platform", "all", "-o", temp.Path, "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitSuccess, scaffold.ExitCode);

        string project = Path.Combine(temp.Path, "OmniApp");

        CliRun allDryRun = CliHarness.Run("mobile", "build", project, "--platform", "all", "--simulator", "--publish", "--dry-run");
        Assert.Equal(CliApplication.ExitSuccess, allDryRun.ExitCode);
        Assert.Contains("[ios:publish] dotnet publish", allDryRun.Output);
        Assert.Contains("-f net10.0-ios26.0 -r iossimulator-arm64", allDryRun.Output);
        Assert.Contains("[android:publish] dotnet publish", allDryRun.Output);
        Assert.Contains("-f net10.0-android -r android-arm64", allDryRun.Output);

        // 省略 --platform 时自动识别为 all
        CliRun inferred = CliHarness.Run("mobile", "build", project, "--dry-run");
        Assert.Equal(CliApplication.ExitSuccess, inferred.ExitCode);
        Assert.Contains("-f net10.0-ios26.0", inferred.Output);
        Assert.Contains("-f net10.0-android", inferred.Output);
    }

    [Fact]
    public void Mobile_build_validates_missing_project_configuration_and_all_with_rid()
    {
        using var temp = new TempDirectory();

        CliRun missingCsproj = CliHarness.Run("mobile", "build", temp.Path, "--platform", "ios", "--dry-run");
        Assert.Equal(CliApplication.ExitFailure, missingCsproj.ExitCode);
        Assert.Contains(".csproj", missingCsproj.Error);

        CliRun badPlatform = CliHarness.Run("mobile", "build", temp.Path, "--platform", "symbian", "--dry-run");
        Assert.Equal(CliApplication.ExitFailure, badPlatform.ExitCode);
        Assert.Contains("--platform", badPlatform.Error);

        CliRun badConfig = CliHarness.Run("mobile", "build", temp.Path, "--platform", "ios", "-c", "Profile", "--dry-run");
        Assert.Equal(CliApplication.ExitFailure, badConfig.ExitCode);
        Assert.Contains("--configuration", badConfig.Error);

        CliRun allWithRid = CliHarness.Run("mobile", "build", temp.Path, "--platform", "all", "--rid", "ios-arm64", "--dry-run");
        Assert.Equal(CliApplication.ExitFailure, allWithRid.ExitCode);
        Assert.Contains("--rid", allWithRid.Error);
    }

    [Fact]
    public void Mobile_doctor_reports_structured_toolchain_diagnostics()
    {
        CliRun run = CliHarness.Run("mobile", "doctor");

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("dotnet SDK", run.Output);
        Assert.Contains("workload ios", run.Output);
        Assert.Contains("workload android", run.Output);
        Assert.Contains("Xcode", run.Output);
        Assert.Contains("xcrun", run.Output);
        Assert.Contains("simctl", run.Output);
        Assert.Contains("JAVA_HOME", run.Output);
        Assert.Contains("ANDROID_HOME", run.Output);
        Assert.Contains("adb", run.Output);
        Assert.Contains("keytool", run.Output);
    }

    [Fact]
    public void ParseInstalledWorkloads_handles_english_and_localized_output()
    {
        const string localizedOutput =
            "已安装的工作负载 ID           清单版本                     安装源文件\n" +
            "-----------------------------------------------------------\n" +
            "android               37.2.31/11.0.100         SDK 11.0.100\n" +
            "ios                   27.2.11039/11.0.100      SDK 11.0.100\n" +
            "wasm-tools            11.0.100/11.0.100        SDK 11.0.100\n" +
            "\n" +
            "使用`dotnet workload search`查找要安装的其他工作负载。\n";

        HashSet<string> parsed = MobileCommand.ParseInstalledWorkloads(localizedOutput);
        Assert.Contains("android", parsed);
        Assert.Contains("ios", parsed);
        Assert.Contains("wasm-tools", parsed);
        Assert.Equal(3, parsed.Count);
    }
}
