using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace AwAUI.Cli.UnitTests;

public class HarmonyCommandTests
{
    static string TemplatesRoot => TestRepository.TemplatesRoot;

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    [InlineData("help")]
    public void Harmony_help_lists_all_subcommands(string helpArg)
    {
        CliRun run = CliHarness.Run("harmony", helpArg);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("new", run.Output);
        Assert.Contains("sign-init", run.Output);
        Assert.Contains("build", run.Output);
        Assert.Contains("doctor", run.Output);
    }

    [Fact]
    public void Top_level_help_documents_harmony_command()
    {
        CliRun run = CliHarness.Run("--help");
        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("harmony", run.Output);
    }

    [Fact]
    public void Harmony_new_scaffolds_project_replaces_tokens_and_patches_bundle_and_icu()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run(
            "harmony", "new", "DemoHarmony",
            "-o", temp.Path,
            "--bundle-id", "com.acme.demo",
            "--icu", "system",
            "--locales", "zh-CN,en-US",
            "--templates", TemplatesRoot);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("awaui harmony sign-init", run.Output);
        Assert.Contains("awaui harmony build --hap", run.Output);

        string project = Path.Combine(temp.Path, "DemoHarmony");
        string csproj = Path.Combine(project, "Native", "DemoHarmony.csproj");
        string appEntry = Path.Combine(project, "Native", "AppEntry.cs");
        string mainPage = Path.Combine(project, "Native", "MainPage.cs");
        string appJson5 = Path.Combine(project, "App", "AppScope", "app.json5");
        string buildProfile = Path.Combine(project, "App", "build-profile.json5");
        string moduleJson5 = Path.Combine(project, "App", "entry", "src", "main", "module.json5");
        string napiCpp = Path.Combine(project, "App", "entry", "src", "main", "cpp", "awaui_ohos_napi.cpp");
        string entryAbility = Path.Combine(project, "App", "entry", "src", "main", "ets", "entryability", "EntryAbility.ets");
        string indexEts = Path.Combine(project, "App", "entry", "src", "main", "ets", "pages", "Index.ets");

        Assert.True(File.Exists(csproj), "missing " + csproj);
        Assert.True(File.Exists(appEntry), "missing " + appEntry);
        Assert.True(File.Exists(mainPage), "missing " + mainPage);
        Assert.True(File.Exists(appJson5), "missing " + appJson5);
        Assert.True(File.Exists(buildProfile), "missing " + buildProfile);
        Assert.True(File.Exists(moduleJson5), "missing " + moduleJson5);
        Assert.True(File.Exists(napiCpp), "missing " + napiCpp);
        Assert.True(File.Exists(entryAbility), "missing " + entryAbility);
        Assert.True(File.Exists(indexEts), "missing " + indexEts);
        Assert.False(Directory.Exists(Path.Combine(project, ".template.config")));

        string csprojText = File.ReadAllText(csproj);
        Assert.Contains("<RootNamespace>DemoHarmony</RootNamespace>", csprojText);
        Assert.Contains("<AssemblyName>AwAUIApp</AssemblyName>", csprojText);
        Assert.Contains("<PublishAot>true</PublishAot>", csprojText);
        Assert.Contains("<NativeLib>Shared</NativeLib>", csprojText);
        Assert.Contains("<AwAUIHarmonyOS>true</AwAUIHarmonyOS>", csprojText);
        Assert.Contains("<AwAUIHarmonyOSIcuMode>system</AwAUIHarmonyOSIcuMode>", csprojText);
        Assert.Contains("<InvariantGlobalization>false</InvariantGlobalization>", csprojText);
        Assert.Contains("<AwAUIHarmonyOSLocales>zh-CN,en-US</AwAUIHarmonyOSLocales>", csprojText);

        string appJson5Text = File.ReadAllText(appJson5);
        Assert.Contains("\"bundleName\": \"com.acme.demo\"", appJson5Text);

        string appEntryText = File.ReadAllText(appEntry);
        Assert.Contains("namespace DemoHarmony;", appEntryText);
        Assert.Contains("awaui_ohos_app_init", appEntryText);
        // 平台、OpenGL ES 渲染器、字体与挂载都在 AwAUI.HarmonyOS.App 的 OhosAppBuilder 里
        Assert.Contains("OhosAppBuilder.Create()", appEntryText);
        // 宿主回调表交给 OhosAppBuilder：消息框、剪贴板、分享等服务无需额外配置
        Assert.Contains("OhosHostCallbacks* callbacks", appEntryText);
        Assert.Contains(".Init(width, height, density, callbacks, context => new MainPage((OhosPlatform)context.Platform))", appEntryText);
        Assert.DoesNotContain("GlesRenderer", appEntryText);

        string mainPageText = File.ReadAllText(mainPage);
        Assert.Contains("namespace DemoHarmony;", mainPageText);

        // App/ 的 ArkTS 与 NAPI 是 AwAUI.HarmonyOS HostShell 的原样副本（不含项目名令牌）：注册宿主处理器并传入回调表
        string entryAbilityText = File.ReadAllText(entryAbility);
        Assert.Contains("awaui.registerHostHandlers({", entryAbilityText);
        Assert.Contains("showMessageBox: (json: string): boolean =>", entryAbilityText);

        string napiCppText = File.ReadAllText(napiCpp);
        Assert.Contains("struct OhosHostCallbacks {", napiCppText);
        Assert.Contains("&g_callbacks) == 0", napiCppText);

        string moduleJson5Text = File.ReadAllText(moduleJson5);
        Assert.Contains("\"phone\"", moduleJson5Text);
        Assert.Contains("\"tablet\"", moduleJson5Text);
        Assert.Contains("\"2in1\"", moduleJson5Text);

        // 确认没有任何残留的 AwAUIHarmonyApp 模板令牌
        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("AwAUIHarmonyApp", File.ReadAllText(file));
    }

    [Fact]
    public void New_command_accepts_harmony_short_name_alias_and_replaces_harmony_extensions()
    {
        using var temp = new TempDirectory();

        CliRun run = CliHarness.Run(
            "new", "AliasHarmony",
            "--template", "awaui-harmony",
            "--output", temp.Path,
            "--templates", TemplatesRoot);

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        string project = Path.Combine(temp.Path, "AliasHarmony");
        Assert.True(File.Exists(Path.Combine(project, "Native", "AliasHarmony.csproj")));

        foreach (string file in Directory.EnumerateFiles(project, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain("AwAUIHarmonyApp", File.ReadAllText(file));
    }

    [Fact]
    public void Harmony_new_rejects_invalid_icu_mode_and_bundle_id()
    {
        using var temp = new TempDirectory();

        CliRun badIcu = CliHarness.Run("harmony", "new", "DemoApp", "-o", temp.Path, "--icu", "full", "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, badIcu.ExitCode);
        Assert.Contains("--icu", badIcu.Error);

        CliRun badBundle = CliHarness.Run("harmony", "new", "DemoApp", "-o", temp.Path, "--bundle-id", "notabundle", "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitFailure, badBundle.ExitCode);
        Assert.Contains("bundleName", badBundle.Error);
    }

    [Fact]
    public void Harmony_sign_init_creates_signing_scaffold_protects_gitignore_patches_build_profile_and_is_idempotent()
    {
        using var temp = new TempDirectory();
        CliRun scaffold = CliHarness.Run(
            "harmony", "new", "SignDemo",
            "-o", temp.Path,
            "--bundle-id", "com.acme.signdemo",
            "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitSuccess, scaffold.ExitCode);

        string project = Path.Combine(temp.Path, "SignDemo");
        CliRun init1 = CliHarness.Run("harmony", "sign-init", project);
        Assert.Equal(CliApplication.ExitSuccess, init1.ExitCode);

        string templateJson5 = Path.Combine(project, "signing", "signing-config.template.json5");
        string certScript = Path.Combine(project, "signing", "generate-dev-cert.sh");
        string signingReadme = Path.Combine(project, "signing", "README.md");
        string gitignore = Path.Combine(project, ".gitignore");
        string buildProfile = Path.Combine(project, "App", "build-profile.json5");

        Assert.True(File.Exists(templateJson5));
        Assert.True(File.Exists(certScript));
        Assert.True(File.Exists(signingReadme));
        Assert.True(File.Exists(gitignore));

        string templateText = File.ReadAllText(templateJson5);
        Assert.Contains("\"signAlg\": \"SHA256withECDSA\"", templateText);
        Assert.Contains("\"keyAlias\": \"debugKey\"", templateText);
        Assert.Contains("${OHOS_SIGN_STORE_PASSWORD}", templateText);
        Assert.Contains("${OHOS_SIGN_KEY_PASSWORD}", templateText);

        string scriptText = File.ReadAllText(certScript);
        Assert.Contains("hap-sign-tool.jar", scriptText);
        Assert.Contains("generate-keypair", scriptText);
        Assert.Contains("generate-app-cert", scriptText);
        Assert.Contains("com.acme.signdemo", scriptText);
        Assert.Contains("DEVECO_SDK_HOME", scriptText);
        Assert.Contains("JAVA_HOME", scriptText);

        if (!OperatingSystem.IsWindows())
        {
            UnixFileMode mode = File.GetUnixFileMode(certScript);
            Assert.True((mode & UnixFileMode.UserExecute) != 0, "generate-dev-cert.sh should be executable on Unix");
        }

        string readmeText = File.ReadAllText(signingReadme);
        Assert.Contains("DevEco Studio", readmeText);
        Assert.Contains("hap-sign-tool.jar", readmeText);
        Assert.Contains("AppGallery Connect", readmeText);

        string gitignoreText = File.ReadAllText(gitignore);
        Assert.Contains("signing/*.p12", gitignoreText);
        Assert.Contains("signing/*.cer", gitignoreText);
        Assert.Contains("signing/*.csr", gitignoreText);
        Assert.Contains("signing/*.p7b", gitignoreText);
        Assert.Contains("signing/signing-config.local.json5", gitignoreText);

        string buildProfileText = File.ReadAllText(buildProfile);
        Assert.Contains("\"storeFile\": \"../signing/debug.p12\"", buildProfileText);
        Assert.Contains("\"certpath\": \"../signing/debug.cer\"", buildProfileText);
        Assert.Contains("\"profile\": \"../signing/debug.p7b\"", buildProfileText);
        Assert.Contains("\"signAlg\": \"SHA256withECDSA\"", buildProfileText);
        Assert.Contains("\"keyAlias\": \"debugKey\"", buildProfileText);

        // 幂等性验证：不带 --force 再次运行不覆盖已有文件、不重复写入 .gitignore
        File.WriteAllText(signingReadme, "custom-readme");
        CliRun init2 = CliHarness.Run("harmony", "sign-init", project, "--alias", "otherKey");
        Assert.Equal(CliApplication.ExitSuccess, init2.ExitCode);
        Assert.Equal("custom-readme", File.ReadAllText(signingReadme));
        Assert.Contains("\"keyAlias\": \"debugKey\"", File.ReadAllText(buildProfile));
        Assert.Single(Regex.Matches(File.ReadAllText(gitignore), Regex.Escape("signing/*.p12")));

        // 带 --force 时覆盖模板文件与 build-profile.json5
        CliRun initForce = CliHarness.Run("harmony", "sign-init", project, "--profile", "release", "--alias", "releaseKey", "--force");
        Assert.Equal(CliApplication.ExitSuccess, initForce.ExitCode);
        Assert.Contains("AppGallery Connect", File.ReadAllText(signingReadme));
        string forcedBuildProfile = File.ReadAllText(buildProfile);
        Assert.Contains("\"name\": \"release\"", forcedBuildProfile);
        Assert.Contains("\"keyAlias\": \"releaseKey\"", forcedBuildProfile);

        // 非法 profile / alias 字符应被安全拦截（防止 JSON5/Shell 注入）
        CliRun badAlias = CliHarness.Run("harmony", "sign-init", project, "--alias", "bad\"key;rm", "--force");
        Assert.Equal(CliApplication.ExitFailure, badAlias.ExitCode);
        Assert.Contains("--alias", badAlias.Error);
    }

    [Fact]
    public void Harmony_build_dry_run_dual_abi_system_icu_and_hap_prints_full_plan()
    {
        using var temp = new TempDirectory();
        CliRun scaffold = CliHarness.Run(
            "harmony", "new", "BuildDemo",
            "-o", temp.Path,
            "--icu", "system",
            "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitSuccess, scaffold.ExitCode);

        string project = Path.Combine(temp.Path, "BuildDemo");
        CliRun run = CliHarness.Run(
            "harmony", "build", project,
            "--abi", "all",
            "--icu", "system",
            "--hap",
            "--dry-run");

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("dotnet publish", run.Output);
        Assert.Contains("linux-musl-arm64", run.Output);
        Assert.Contains("linux-musl-x64", run.Output);
        Assert.DoesNotContain("-p:PublishAot=true", run.Output);
        Assert.Contains("-p:AwAUIHarmonyOS=true", run.Output);
        Assert.Contains("-p:AwAUIHarmonyOSIcuMode=system", run.Output);
        Assert.Contains("-p:InvariantGlobalization=false", run.Output);
        Assert.Contains("arm64-v8a", run.Output);
        Assert.Contains("x86_64", run.Output);
        Assert.Contains("libAwAUIApp.so", run.Output);
        Assert.Contains("libicuuc.so", run.Output);
        Assert.Contains("libicui18n.so", run.Output);
        Assert.Contains("hvigorw assembleHap --mode module -p product=default --no-daemon", run.Output);
    }

    [Fact]
    public void Harmony_build_dry_run_trimmed_icu_plans_icudt_trimmed_dat_copy()
    {
        using var temp = new TempDirectory();
        CliRun scaffold = CliHarness.Run(
            "harmony", "new", "TrimmedDemo",
            "-o", temp.Path,
            "--icu", "trimmed",
            "--templates", TemplatesRoot);
        Assert.Equal(CliApplication.ExitSuccess, scaffold.ExitCode);

        string project = Path.Combine(temp.Path, "TrimmedDemo");
        CliRun run = CliHarness.Run("harmony", "build", project, "--abi", "arm64", "--dry-run");

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("linux-musl-arm64", run.Output);
        Assert.DoesNotContain("linux-musl-x64", run.Output);
        Assert.Contains("-p:AwAUIHarmonyOSIcuMode=trimmed", run.Output);
        Assert.Contains("icudt_trimmed.dat", run.Output);
        Assert.DoesNotContain("hvigorw assembleHap", run.Output);
    }

    [Fact]
    public void Harmony_build_validates_project_layout_and_abi()
    {
        using var temp = new TempDirectory();

        CliRun missingLayout = CliHarness.Run("harmony", "build", temp.Path, "--dry-run");
        Assert.Equal(CliApplication.ExitFailure, missingLayout.ExitCode);
        Assert.Contains("Native/", missingLayout.Error);

        CliRun badAbi = CliHarness.Run("harmony", "build", temp.Path, "--abi", "mips64", "--dry-run");
        Assert.Equal(CliApplication.ExitFailure, badAbi.ExitCode);
        Assert.Contains("--abi", badAbi.Error);
    }

    [Fact]
    public void Harmony_doctor_reports_structured_toolchain_diagnostics()
    {
        CliRun run = CliHarness.Run("harmony", "doctor");

        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("dotnet SDK", run.Output);
        Assert.Contains("OHOS NDK", run.Output);
        Assert.Contains("clang", run.Output);
        Assert.Contains("llvm-objcopy", run.Output);
        Assert.Contains("libicu.so", run.Output);
        Assert.Contains("JAVA_HOME", run.Output);
        Assert.Contains("hvigorw", run.Output);
        Assert.Contains("hdc", run.Output);
        Assert.Contains("hap-sign-tool.jar", run.Output);
    }
}
