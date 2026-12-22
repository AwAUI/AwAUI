using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using Xunit;

namespace AwAUI.Cli.UnitTests;

/// <summary>
/// <c>awaui package</c>：生成器输出（解析回 XML / 文本断言）、参数解析，以及用伪造发布目录验证的完整布局。
/// 不调用 dotnet publish，也不启动 codesign / hdiutil / appimagetool / iscc（由 <see cref="FakeToolRunner"/> 记录调用）。
/// </summary>
public class PackageCommandTests
{
    // ================================================================ 公共样例

    static PackageAppInfo SampleApp(string name = "Demo App", string[]? schemes = null, PackageFileAssociation[]? associations = null) =>
        new("com.acme.demo", name, "DemoApp", "2.1.0-beta.1",
            schemes ?? new[] { "demo", "demo-auth" },
            associations ?? new[]
            {
                new PackageFileAssociation("demodoc", "application/x-demodoc", true, "Demo Document"),
                new PackageFileAssociation("md", "text/markdown", false, "Markdown"),
            })
        {
            Publisher = "Acme & Co",
            Copyright = "© Acme & Co",
        };

    static XDocument ParseXml(string xml)
    {
        // plist 带 DOCTYPE：解析声明但不取外部 DTD（XmlResolver = null）。
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Parse, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml), settings);
        return XDocument.Load(reader);
    }

    /// <summary>把 plist 的 &lt;dict&gt; 转为 键 → 值元素。</summary>
    static Dictionary<string, XElement> PlistDict(XElement dict)
    {
        var result = new Dictionary<string, XElement>(StringComparer.Ordinal);
        List<XElement> children = dict.Elements().ToList();
        for (int i = 0; i + 1 < children.Count; i += 2)
        {
            Assert.Equal("key", children[i].Name.LocalName);
            result.Add(children[i].Value, children[i + 1]);
        }
        return result;
    }

    // ================================================================ Info.plist

    [Fact]
    public void Info_plist_is_well_formed_and_contains_bundle_keys()
    {
        string xml = MacInfoPlistGenerator.Generate(SampleApp(), "DemoApp.icns");
        XDocument document = ParseXml(xml);

        Assert.Equal("plist", document.Root!.Name.LocalName);
        Assert.Equal("plist", document.DocumentType!.Name);
        var dict = PlistDict(document.Root.Element("dict")!);
        Assert.Equal("com.acme.demo", dict["CFBundleIdentifier"].Value);
        Assert.Equal("Demo App", dict["CFBundleName"].Value);
        Assert.Equal("DemoApp", dict["CFBundleExecutable"].Value);
        Assert.Equal("2.1.0", dict["CFBundleVersion"].Value);
        Assert.Equal("2.1.0", dict["CFBundleShortVersionString"].Value);
        Assert.Equal("DemoApp.icns", dict["CFBundleIconFile"].Value);
        Assert.Equal("APPL", dict["CFBundlePackageType"].Value);
        Assert.Equal("12.0", dict["LSMinimumSystemVersion"].Value);
        Assert.Equal("true", dict["NSHighResolutionCapable"].Name.LocalName);
        Assert.Equal("© Acme & Co", dict["NSHumanReadableCopyright"].Value);
        Assert.Contains("&amp;", xml);
        // codesign 的 AMFI 解析器不接受 <true />。
        Assert.Contains("<true/>", xml);
        Assert.DoesNotContain("<true />", xml);
    }

    [Fact]
    public void Info_plist_declares_url_schemes_and_document_types()
    {
        var dict = PlistDict(ParseXml(MacInfoPlistGenerator.Generate(SampleApp(), null)).Root!.Element("dict")!);
        Assert.False(dict.ContainsKey("CFBundleIconFile"));

        XElement urlTypes = dict["CFBundleURLTypes"];
        XElement urlType = Assert.Single(urlTypes.Elements("dict"));
        var url = PlistDict(urlType);
        Assert.Equal("com.acme.demo", url["CFBundleURLName"].Value);
        Assert.Equal(new[] { "demo", "demo-auth" }, url["CFBundleURLSchemes"].Elements("string").Select(e => e.Value));

        List<Dictionary<string, XElement>> documents = dict["CFBundleDocumentTypes"].Elements("dict").Select(PlistDict).ToList();
        Assert.Equal(2, documents.Count);
        Assert.Equal("demodoc", documents[0]["CFBundleTypeExtensions"].Elements("string").Single().Value);
        Assert.Equal("application/x-demodoc", documents[0]["CFBundleTypeMIMETypes"].Elements("string").Single().Value);
        Assert.Equal("Owner", documents[0]["LSHandlerRank"].Value);
        Assert.Equal("Alternate", documents[1]["LSHandlerRank"].Value);
    }

    [Fact]
    public void Info_plist_escapes_markup_and_drops_invalid_xml_characters()
    {
        PackageAppInfo app = SampleApp(name: "A <b> & \"c\"\u0001", schemes: Array.Empty<string>(), associations: Array.Empty<PackageFileAssociation>());
        string xml = MacInfoPlistGenerator.Generate(app, null);
        var dict = PlistDict(ParseXml(xml).Root!.Element("dict")!);
        Assert.Equal("A <b> & \"c\"", dict["CFBundleName"].Value);
        Assert.False(dict.ContainsKey("CFBundleURLTypes"));
        Assert.False(dict.ContainsKey("CFBundleDocumentTypes"));
    }

    [Fact]
    public void Entitlements_allow_jit_only_when_required()
    {
        var jit = PlistDict(ParseXml(MacEntitlementsGenerator.Generate(requiresJit: true)).Root!.Element("dict")!);
        Assert.Equal("true", jit["com.apple.security.cs.allow-jit"].Name.LocalName);
        Assert.DoesNotContain("<true />", MacEntitlementsGenerator.Generate(requiresJit: true));
        var aot = ParseXml(MacEntitlementsGenerator.Generate(requiresJit: false)).Root!.Element("dict")!;
        Assert.False(aot.HasElements);
    }

    // ================================================================ Linux

    [Fact]
    public void Desktop_entry_registers_scheme_handlers_and_mime_types()
    {
        string desktop = LinuxDesktopEntryGenerator.Generate(SampleApp(), "com.acme.demo");
        string[] lines = desktop.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal("[Desktop Entry]", lines[0]);
        Assert.Contains("Type=Application", lines);
        Assert.Contains("Name=Demo App", lines);
        Assert.Contains("Exec=DemoApp %U", lines);
        Assert.Contains("Icon=com.acme.demo", lines);
        Assert.Contains("Categories=Utility;", lines);
        Assert.Contains("MimeType=x-scheme-handler/demo;x-scheme-handler/demo-auth;application/x-demodoc;text/markdown;", lines);
        Assert.Contains("StartupWMClass=DemoApp", lines);
    }

    [Fact]
    public void Desktop_entry_uses_single_url_field_code_without_file_associations()
    {
        string desktop = LinuxDesktopEntryGenerator.Generate(SampleApp(associations: Array.Empty<PackageFileAssociation>()), null);
        Assert.Contains("Exec=DemoApp %u\n", desktop);
        Assert.DoesNotContain("Icon=", desktop);
        Assert.Contains("MimeType=x-scheme-handler/demo;x-scheme-handler/demo-auth;\n", desktop);
    }

    [Fact]
    public void Desktop_entry_escapes_strings_and_quotes_exec()
    {
        Assert.Equal("\\sa\\\\b\\nc\\td", LinuxDesktopEntryGenerator.EscapeString(" a\\b\nc\td"));
        Assert.Equal("Plain", LinuxDesktopEntryGenerator.QuoteExecArgument("Plain"));
        Assert.Equal("\"My App\"", LinuxDesktopEntryGenerator.QuoteExecArgument("My App"));
        Assert.Equal("\"a\\$b\"", LinuxDesktopEntryGenerator.QuoteExecArgument("a$b"));
        Assert.Equal("100%%", LinuxDesktopEntryGenerator.QuoteExecArgument("100%"));

        var app = new PackageAppInfo("com.acme.demo", "Line1\nLine2", "My App", "1.0", Array.Empty<string>(), Array.Empty<PackageFileAssociation>());
        string desktop = LinuxDesktopEntryGenerator.Generate(app, null);
        Assert.Contains("Name=Line1\\nLine2\n", desktop);
        // Exec 先按 Exec 规则加引号，再按字符串规则转义（这里不含反斜杠，故原样）。
        Assert.Contains("Exec=\"My App\"\n", desktop);
        Assert.Equal("A;B;", LinuxDesktopEntryGenerator.NormalizeCategories(" A ;; B"));
        Assert.Equal("Utility;", LinuxDesktopEntryGenerator.NormalizeCategories(";"));
    }

    [Fact]
    public void Mime_info_defines_only_custom_types()
    {
        string? xml = LinuxMimeInfoGenerator.Generate(SampleApp());
        Assert.NotNull(xml);
        XDocument document = ParseXml(xml!);
        XNamespace ns = LinuxMimeInfoGenerator.Namespace;
        Assert.Equal(ns + "mime-info", document.Root!.Name);
        XElement type = Assert.Single(document.Root.Elements(ns + "mime-type"));
        Assert.Equal("application/x-demodoc", type.Attribute("type")!.Value);
        Assert.Equal("*.demodoc", type.Element(ns + "glob")!.Attribute("pattern")!.Value);
        Assert.Equal("Demo Document", type.Element(ns + "comment")!.Value);

        Assert.Null(LinuxMimeInfoGenerator.Generate(SampleApp(associations: new[]
        {
            new PackageFileAssociation("md", "text/markdown", false, "Markdown"),
        })));
    }

    [Fact]
    public void App_run_execs_bundled_binary_with_shell_quoting()
    {
        string script = LinuxAppRunGenerator.Generate("Demo'App");
        Assert.StartsWith("#!/bin/sh\n", script);
        Assert.Contains("exec \"$HERE/usr/bin/\"'Demo'\\''App' \"$@\"", script);
    }

    // ================================================================ Windows

    [Fact]
    public void Windows_manifest_declares_dpi_long_paths_supported_os_and_utf8()
    {
        XDocument document = ParseXml(WindowsManifestGenerator.Generate(SampleApp()));
        XNamespace asmV1 = "urn:schemas-microsoft-com:asm.v1";
        XNamespace asmV3 = "urn:schemas-microsoft-com:asm.v3";
        XNamespace compat = "urn:schemas-microsoft-com:compatibility.v1";
        XNamespace ws2016 = "http://schemas.microsoft.com/SMI/2016/WindowsSettings";
        XNamespace ws2019 = "http://schemas.microsoft.com/SMI/2019/WindowsSettings";

        Assert.Equal(asmV1 + "assembly", document.Root!.Name);
        Assert.Equal("yes", document.Declaration!.Standalone);
        XElement identity = document.Root.Element(asmV1 + "assemblyIdentity")!;
        Assert.Equal("2.1.0.0", identity.Attribute("version")!.Value);
        Assert.Equal("com.acme.demo", identity.Attribute("name")!.Value);

        XElement supportedOs = document.Descendants(compat + "supportedOS").Single();
        Assert.Equal("{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}", supportedOs.Attribute("Id")!.Value);

        XElement settings = document.Descendants(asmV3 + "windowsSettings").Single();
        Assert.Contains("PerMonitorV2", settings.Element(ws2016 + "dpiAwareness")!.Value);
        Assert.Equal("true", settings.Element(ws2016 + "longPathAware")!.Value);
        Assert.Equal("UTF-8", settings.Element(ws2019 + "activeCodePage")!.Value);
        Assert.Equal("asInvoker", document.Descendants(asmV3 + "requestedExecutionLevel").Single().Attribute("level")!.Value);
    }

    [Fact]
    public void Inno_script_registers_url_protocols_and_file_associations_under_hkcu()
    {
        string iss = InnoSetupScriptGenerator.Generate(SampleApp(), new InnoSetupLayout { SetupIconFile = "DemoApp.ico", Architecture = "x64compatible" });
        string[] lines = iss.Split('\n');

        Assert.Contains("AppId=com.acme.demo", lines);
        Assert.Contains("AppName=Demo App", lines);
        Assert.Contains("AppVersion=2.1.0-beta.1", lines);
        Assert.Contains("PrivilegesRequired=lowest", lines);
        Assert.Contains("SetupIconFile=DemoApp.ico", lines);
        Assert.Contains("ArchitecturesInstallIn64BitMode=x64compatible", lines);
        Assert.Contains("ChangesAssociations=yes", lines);
        Assert.Contains("Source: \"app\\*\"; DestDir: \"{app}\"; Flags: ignoreversion recursesubdirs createallsubdirs", lines);

        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\demo\"; ValueType: string; ValueName: \"\"; ValueData: \"URL:Demo App\"; Flags: uninsdeletekey", lines);
        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\demo\"; ValueType: string; ValueName: \"URL Protocol\"; ValueData: \"\"", lines);
        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\demo\\shell\\open\\command\"; ValueType: string; ValueName: \"\"; ValueData: \"\"\"{app}\\DemoApp.exe\"\" \"\"%1\"\"\"", lines);
        Assert.Contains(lines, l => l.StartsWith("Root: HKCU; Subkey: \"Software\\Classes\\demo-auth\\shell\\open\\command\"", StringComparison.Ordinal));

        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\.demodoc\"; ValueType: string; ValueName: \"\"; ValueData: \"com.acme.demo.demodoc\"; Flags: uninsdeletevalue", lines);
        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\.demodoc\\OpenWithProgids\"; ValueType: string; ValueName: \"com.acme.demo.demodoc\"; ValueData: \"\"; Flags: uninsdeletevalue", lines);
        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\com.acme.demo.demodoc\\shell\\open\\command\"; ValueType: string; ValueName: \"\"; ValueData: \"\"\"{app}\\DemoApp.exe\"\" \"\"%1\"\"\"", lines);
        // 系统已知类型（显式 MIME）只加入“打开方式”，不抢默认程序。
        Assert.DoesNotContain("Root: HKCU; Subkey: \"Software\\Classes\\.md\"; ValueType: string; ValueName: \"\";", iss);
        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\.md\\OpenWithProgids\"; ValueType: string; ValueName: \"com.acme.demo.md\"; ValueData: \"\"; Flags: uninsdeletevalue", lines);
    }

    [Fact]
    public void Inno_script_escapes_quotes_braces_and_newlines()
    {
        PackageAppInfo app = SampleApp(name: "My \"App\" {x}\nnext", associations: Array.Empty<PackageFileAssociation>());
        string iss = InnoSetupScriptGenerator.Generate(app, new InnoSetupLayout());
        string[] lines = iss.Split('\n');

        Assert.Contains("AppName=My \"App\" {{x} next", lines);
        Assert.Contains("Root: HKCU; Subkey: \"Software\\Classes\\demo\"; ValueType: string; ValueName: \"\"; ValueData: \"URL:My \"\"App\"\" {{x} next\"; Flags: uninsdeletekey", lines);
        Assert.DoesNotContain("ChangesAssociations", iss);
        Assert.DoesNotContain("ArchitecturesAllowed", iss);
        Assert.Equal("{{app}", InnoSetupScriptGenerator.EscapeConstants("{app}"));
        Assert.Equal("\"a\"\"b\"", InnoSetupScriptGenerator.Quote("a\"b"));
    }

    // ================================================================ 名称与元数据

    [Theory]
    [InlineData("1.2.3-beta.1+sha", 1, 3, "1.2.3")]
    [InlineData("1.2.3.4.5", 4, 4, "1.2.3.4")]
    [InlineData("2", 4, 4, "2.0.0.0")]
    [InlineData("70000.1", 2, 4, "65535.1")]
    [InlineData("x", 1, 3, "1")]
    public void Numeric_version_strips_suffix_and_pads(string input, int min, int max, string expected)
    {
        Assert.Equal(expected, PackageNames.NumericVersion(input, min, max));
    }

    [Fact]
    public void App_id_and_scheme_validation()
    {
        Assert.Equal("com.example.my-app", PackageNames.DefaultAppId("My_App"));
        Assert.Equal("com.example.demo.desktop", PackageNames.DefaultAppId("Demo.Desktop"));
        Assert.True(PackageNames.IsValidAppId("com.acme.demo-1"));
        Assert.False(PackageNames.IsValidAppId("demo"));
        Assert.False(PackageNames.IsValidAppId("com..demo"));
        Assert.False(PackageNames.IsValidAppId("com.acme.de mo"));

        Assert.True(PackageNames.TryNormalizeUrlScheme("MyApp://", out string scheme));
        Assert.Equal("myapp", scheme);
        Assert.True(PackageNames.TryNormalizeUrlScheme("web+demo", out _));
        Assert.False(PackageNames.TryNormalizeUrlScheme("1app", out _));
        Assert.False(PackageNames.TryNormalizeUrlScheme("my app", out _));
    }

    [Fact]
    public void File_association_parsing()
    {
        Assert.True(PackageNames.TryParseFileAssociation(".DemoDoc", "Demo", out PackageFileAssociation? custom, out _));
        Assert.Equal("demodoc", custom!.Extension);
        Assert.Equal("application/x-demodoc", custom.MimeType);
        Assert.True(custom.IsCustomMimeType);
        Assert.Equal("Demo DEMODOC Document", custom.Description);

        Assert.True(PackageNames.TryParseFileAssociation("md=text/markdown", "Demo", out PackageFileAssociation? known, out _));
        Assert.Equal("text/markdown", known!.MimeType);
        Assert.False(known.IsCustomMimeType);

        Assert.False(PackageNames.TryParseFileAssociation("a b", "Demo", out _, out string? error));
        Assert.Contains("无效的文件扩展名", error);
        Assert.False(PackageNames.TryParseFileAssociation("x=notamime", "Demo", out _, out error));
        Assert.Contains("MIME", error);
    }

    [Fact]
    public void Project_metadata_reads_static_properties_and_skips_expressions()
    {
        const string xml =
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +
            "  <PropertyGroup Condition=\"'$(Configuration)' == 'Debug'\"><Version>9.9.9</Version></PropertyGroup>\n" +
            "  <PropertyGroup>\n" +
            "    <AssemblyName>DemoApp</AssemblyName>\n" +
            "    <Version>2.1.0</Version>\n" +
            "    <ApplicationId>com.acme.demo</ApplicationId>\n" +
            "    <Product>$(AssemblyName) Pro</Product>\n" +
            "    <Company>Acme</Company>\n" +
            "  </PropertyGroup>\n" +
            "</Project>";
        ProjectMetadata metadata = ProjectMetadata.ParseProjectXml(xml, "/x/Demo.csproj");
        Assert.Equal("DemoApp", metadata.AssemblyName);
        Assert.Equal("2.1.0", metadata.Version);
        Assert.Equal("com.acme.demo", metadata.ApplicationId);
        Assert.Null(metadata.Title);
        Assert.Equal("Acme", metadata.Publisher);

        ProjectMetadata fallback = ProjectMetadata.ParseProjectXml("<Project />", "/x/Other.csproj");
        Assert.Equal("Other", fallback.AssemblyName);
        Assert.Null(fallback.Version);
    }

    [Fact]
    public void Evaluated_properties_are_parsed_from_msbuild_json()
    {
        const string json = "{\n  \"Properties\": {\n    \"AssemblyName\": \"DemoApp\",\n    \"Version\": \"0.2.17\",\n" +
                            "    \"ApplicationId\": \"\",\n    \"Description\": \"Package Description\",\n    \"Product\": \"Demo\"\n  }\n}";
        ProjectMetadata? metadata = DotnetPackagePublisher.ParseEvaluation(json, "Fallback");
        Assert.NotNull(metadata);
        Assert.Equal("DemoApp", metadata!.AssemblyName);
        Assert.Equal("0.2.17", metadata.Version);
        Assert.Null(metadata.ApplicationId);
        Assert.Null(metadata.Description);
        Assert.Equal("Demo", metadata.Title);
        Assert.Null(DotnetPackagePublisher.ParseEvaluation("not json", "Fallback"));
    }

    [Fact]
    public void App_info_defaults_from_project_and_options_override()
    {
        var metadata = new ProjectMetadata { AssemblyName = "DemoApp", Version = "3.0.0" };
        Assert.True(PackageCommand.TryCreateAppInfo(new PackageOptions("."), metadata, out PackageAppInfo? app, out _));
        Assert.Equal("com.example.demoapp", app!.AppId);
        Assert.Equal("DemoApp", app.DisplayName);
        Assert.Equal("3.0.0", app.Version);

        var options = new PackageOptions(".")
        {
            AppId = "org.demo.x",
            Name = "Demo X",
            Version = "4.5",
            UrlSchemes = new[] { "DemoX", "demox" },
            FileExtensions = new[] { "dx", ".DX" },
        };
        Assert.True(PackageCommand.TryCreateAppInfo(options, metadata, out app, out _));
        Assert.Equal("org.demo.x", app!.AppId);
        Assert.Equal(new[] { "demox" }, app.UrlSchemes);
        Assert.Single(app.FileAssociations);

        Assert.False(PackageCommand.TryCreateAppInfo(new PackageOptions(".") { AppId = "bad id" }, metadata, out _, out string? error));
        Assert.Contains("无效的应用标识", error);
        Assert.False(PackageCommand.TryCreateAppInfo(new PackageOptions(".") { UrlSchemes = new[] { "9x" } }, metadata, out _, out error));
        Assert.Contains("URL 协议名", error);
    }

    [Fact]
    public void Default_runtime_identifier_follows_target_and_architecture()
    {
        Assert.Equal("osx-arm64", PackageCommand.DefaultRuntimeIdentifier(PackageTarget.MacOS, Architecture.Arm64));
        Assert.Equal("linux-x64", PackageCommand.DefaultRuntimeIdentifier(PackageTarget.Linux, Architecture.X64));
        Assert.Equal("win-arm64", PackageCommand.DefaultRuntimeIdentifier(PackageTarget.Windows, Architecture.Arm64));
        Assert.Equal("aarch64", LinuxAppDirBuilder.AppImageArch("linux-arm64"));
        Assert.Equal("x86_64", LinuxAppDirBuilder.AppImageArch("linux-musl-x64"));
        Assert.Equal("128x128", LinuxAppDirBuilder.HicolorSizeDirectory(128, 128));
        Assert.Equal("512x512", LinuxAppDirBuilder.HicolorSizeDirectory(1024, 1024));
        Assert.Equal("256x256", LinuxAppDirBuilder.HicolorSizeDirectory(300, 200));
        Assert.Equal("16x16", LinuxAppDirBuilder.HicolorSizeDirectory(8, 8));
        Assert.Equal("x64compatible", WindowsPackageBuilder.InnoArchitecture("win-x64"));
        Assert.Null(WindowsPackageBuilder.InnoArchitecture("win-x86"));
    }

    // ================================================================ 参数解析

    [Fact]
    public void Help_is_listed_and_package_help_succeeds()
    {
        Assert.Contains("package", CliHarness.Run("--help").Output);
        CliRun run = CliHarness.Run("package", "--help");
        Assert.Equal(CliApplication.ExitSuccess, run.ExitCode);
        Assert.Contains("awaui package", run.Output);
        Assert.Contains("--url-scheme", run.Output);
        Assert.Contains("--file-ext", run.Output);
        Assert.Contains("--installer", run.Output);
        Assert.Contains("--size-optimized", run.Output);
    }

    [Fact]
    public void Parse_collects_options()
    {
        PackageOptions? options = Parse(
            "App.csproj", "-t", "macos", "-c", "Debug", "-r", "osx-x64", "-f", "net10.0", "--aot", "--size-optimized", "--no-self-contained",
            "--app-id=com.acme.demo", "--name", "Demo App", "--version", "1.2.3", "--exe", "DemoApp", "--publisher", "Acme",
            "--icon", "a.icns", "--url-scheme", "demo,demo-auth", "--url-scheme", "third", "--file-ext", "dd", "--file-ext=md=text/markdown",
            "--category", "Development;", "--min-macos", "13.0", "--sign", "Dev ID", "--entitlements", "e.plist", "--dmg",
            "--appimage", "--installer", "-o", "out", "--publish-dir", "pub");

        Assert.NotNull(options);
        Assert.Equal("App.csproj", options!.TargetPath);
        Assert.Equal("macos", options.Target);
        Assert.Equal("Debug", options.Configuration);
        Assert.Equal("osx-x64", options.RuntimeIdentifier);
        Assert.Equal("net10.0", options.Framework);
        Assert.True(options.NativeAot);
        Assert.True(options.SizeOptimized);
        Assert.False(options.SelfContained);
        Assert.Equal("com.acme.demo", options.AppId);
        Assert.Equal("Demo App", options.Name);
        Assert.Equal("1.2.3", options.Version);
        Assert.Equal("DemoApp", options.Executable);
        Assert.Equal("Acme", options.Publisher);
        Assert.Equal("a.icns", options.Icon);
        Assert.Equal(new[] { "demo", "demo-auth", "third" }, options.UrlSchemes);
        Assert.Equal(new[] { "dd", "md=text/markdown" }, options.FileExtensions);
        Assert.Equal("Development;", options.Categories);
        Assert.Equal("13.0", options.MinimumMacOSVersion);
        Assert.Equal("Dev ID", options.SignIdentity);
        Assert.Equal("e.plist", options.Entitlements);
        Assert.True(options.Dmg && options.AppImage && options.Installer);
        Assert.Equal("out", options.OutputDirectory);
        Assert.Equal("pub", options.PublishDirectory);
    }

    [Fact]
    public void Parse_defaults_to_current_directory_and_self_contained()
    {
        PackageOptions? options = Parse();
        Assert.NotNull(options);
        Assert.Equal(Environment.CurrentDirectory, options!.TargetPath);
        Assert.True(options.SelfContained);
        Assert.False(options.NativeAot);
        Assert.False(options.SizeOptimized);
        Assert.Null(options.Target);
        Assert.Empty(options.UrlSchemes);
    }

    [Fact]
    public void Parse_rejects_bad_usage()
    {
        CliRun unknown = CliHarness.Run("package", "--wat");
        Assert.Equal(CliApplication.ExitFailure, unknown.ExitCode);
        Assert.Contains("未知选项", unknown.Error);

        CliRun missing = CliHarness.Run("package", "--target");
        Assert.Equal(CliApplication.ExitFailure, missing.ExitCode);
        Assert.Contains("缺少", missing.Error);

        CliRun extra = CliHarness.Run("package", "a.csproj", "b.csproj");
        Assert.Equal(CliApplication.ExitFailure, extra.ExitCode);
        Assert.Contains("只接受一个项目", extra.Error);

        CliRun flagValue = CliHarness.Run("package", "--dmg=yes");
        Assert.Equal(CliApplication.ExitFailure, flagValue.ExitCode);
        Assert.Contains("不接受值", flagValue.Error);
    }

    static PackageOptions? Parse(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        PackageOptions? options = PackageCommand.ParseArguments(args, output, error, out int exitCode);
        Assert.True(options is not null, "exit " + exitCode + ": " + error);
        return options;
    }

    // ================================================================ 布局（伪造发布目录）

    const string ProjectXml =
        "<Project Sdk=\"Microsoft.NET.Sdk\">\n" +
        "  <PropertyGroup>\n" +
        "    <OutputType>WinExe</OutputType>\n" +
        "    <AssemblyName>DemoApp</AssemblyName>\n" +
        "    <Version>2.1.0</Version>\n" +
        "    <ApplicationId>com.acme.demo</ApplicationId>\n" +
        "    <ApplicationTitle>Demo App</ApplicationTitle>\n" +
        "  </PropertyGroup>\n" +
        "</Project>\n";

    sealed class PackageRun : IDisposable
    {
        public PackageRun(string exeFile)
        {
            Temp = new TempDirectory();
            Project = Temp.WriteFile(Path.Combine("src", "Demo", "Demo.csproj"), ProjectXml);
            Output = Path.Combine(Temp.Path, "out");
            Publisher = new FakePublisher(exeFile);
        }

        public TempDirectory Temp { get; }
        public string Project { get; }
        public string Output { get; }
        public FakePublisher Publisher { get; }
        public FakeToolRunner Runner { get; } = new();

        public CliRun Run(params string[] args)
        {
            var all = new List<string> { Project, "-o", Output };
            all.AddRange(args);
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exit = new PackageCommand(Publisher, Runner).Execute(all, output, error);
            return new CliRun(exit, output.ToString(), error.ToString());
        }

        public void Dispose() => Temp.Dispose();
    }

    [Fact]
    public void Macos_layout_produces_app_bundle_from_fake_publish()
    {
        using var run = new PackageRun("DemoApp");
        string icns = run.Temp.WriteFile("App.icns", "icns");
        CliRun result = run.Run("-t", "macos", "-r", "osx-arm64", "--url-scheme", "demo", "--file-ext", "demodoc", "--icon", icns);
        Assert.True(result.ExitCode == 0, result.Error + result.Output);

        PackagePublishRequest request = Assert.Single(run.Publisher.Requests);
        Assert.Equal("osx-arm64", request.RuntimeIdentifier);
        Assert.Equal("Release", request.Configuration);
        Assert.Null(request.ApplicationManifest);
        List<string> args = request.ToPublishArguments();
        Assert.Contains("--self-contained", args);
        Assert.Equal("true", args[args.IndexOf("--self-contained") + 1]);
        string expectedIntermediate = Path.Combine(Path.GetDirectoryName(run.Project)!, "obj", "awaui-package", "Release", "osx-arm64", "publish");
        Assert.Equal(expectedIntermediate, request.OutputDirectory);

        string contents = Path.Combine(run.Output, "Demo App.app", "Contents");
        string exe = Path.Combine(contents, "MacOS", "DemoApp");
        Assert.True(File.Exists(exe));
        Assert.True(File.Exists(Path.Combine(contents, "MacOS", "DemoApp.dll")));
        Assert.True(File.Exists(Path.Combine(contents, "MacOS", "runtimes", "native", "libdemo.dylib")));
        Assert.False(Directory.Exists(Path.Combine(contents, "MacOS", "DemoApp.dSYM")));
        Assert.False(File.Exists(Path.Combine(contents, "MacOS", "DemoApp.dbg")));
        Assert.False(File.Exists(Path.Combine(contents, "MacOS", "DemoApp.pdb")));
        Assert.True(File.Exists(Path.Combine(contents, "Resources", "DemoApp.icns")));
        Assert.Equal("APPL????", File.ReadAllText(Path.Combine(contents, "PkgInfo")));
        if (!OperatingSystem.IsWindows())
            Assert.True((File.GetUnixFileMode(exe) & UnixFileMode.UserExecute) != 0);

        var dict = PlistDict(ParseXml(File.ReadAllText(Path.Combine(contents, "Info.plist"))).Root!.Element("dict")!);
        Assert.Equal("com.acme.demo", dict["CFBundleIdentifier"].Value);
        Assert.Equal("Demo App", dict["CFBundleName"].Value);
        Assert.Equal("2.1.0", dict["CFBundleShortVersionString"].Value);
        Assert.Equal("DemoApp.icns", dict["CFBundleIconFile"].Value);
        Assert.True(dict.ContainsKey("CFBundleURLTypes"));
        Assert.True(dict.ContainsKey("CFBundleDocumentTypes"));
        Assert.Empty(run.Runner.Invocations);
    }

    [Fact]
    public void Macos_sign_and_dmg_run_tools_when_available()
    {
        using var run = new PackageRun("DemoApp");
        run.Runner.Available.Add("codesign");
        run.Runner.Available.Add("hdiutil");
        CliRun result = run.Run("-t", "macos", "-r", "osx-x64", "--sign", "Developer ID Application: Acme", "--dmg");
        Assert.True(result.ExitCode == 0, result.Error + result.Output);

        Assert.Equal(2, run.Runner.Invocations.Count);
        PackageToolInvocation codesign = run.Runner.Invocations[0];
        Assert.EndsWith("codesign", codesign.FileName);
        Assert.Equal(new[] { "--deep", "--force", "--options", "runtime" }, codesign.Arguments.Take(4));
        string entitlements = codesign.Arguments[codesign.Arguments.IndexOf("--entitlements") + 1];
        Assert.Contains("com.apple.security.cs.allow-jit", File.ReadAllText(entitlements));
        Assert.Equal("Developer ID Application: Acme", codesign.Arguments[codesign.Arguments.IndexOf("--sign") + 1]);
        Assert.EndsWith("Demo App.app", codesign.Arguments[^1]);

        PackageToolInvocation hdiutil = run.Runner.Invocations[1];
        Assert.EndsWith("hdiutil", hdiutil.FileName);
        Assert.Equal("create", hdiutil.Arguments[0]);
        Assert.Equal("ULMO", hdiutil.Arguments[hdiutil.Arguments.IndexOf("-format") + 1]);
        Assert.EndsWith("Demo App-2.1.0.dmg", hdiutil.Arguments[^1]);
    }

    [Fact]
    public void Macos_missing_tools_print_commands_instead_of_running()
    {
        using var run = new PackageRun("DemoApp");
        CliRun result = run.Run("-t", "macos", "-r", "osx-arm64", "--sign", "Dev", "--dmg");
        Assert.Equal(CliApplication.ExitSuccess, result.ExitCode);
        Assert.Empty(run.Runner.Invocations);
        Assert.Contains("未找到 codesign", result.Error);
        Assert.Contains("未找到 hdiutil", result.Error);
        Assert.Contains("--options runtime", result.Error);
    }

    [Fact]
    public void Macos_png_icon_is_converted_with_sips_and_iconutil()
    {
        using var run = new PackageRun("DemoApp");
        run.Runner.Available.Add("sips");
        run.Runner.Available.Add("iconutil");
        run.Runner.OnRun = invocation =>
        {
            if (invocation.FileName.EndsWith("iconutil", StringComparison.Ordinal))
                File.WriteAllText(invocation.Arguments[invocation.Arguments.IndexOf("-o") + 1], "icns");
            return 0;
        };
        string png = WritePng(run.Temp, "icon.png", 1024, 1024);
        CliRun result = run.Run("-t", "macos", "-r", "osx-arm64", "--icon", png);
        Assert.True(result.ExitCode == 0, result.Error + result.Output);

        Assert.Equal(10, run.Runner.Invocations.Count(i => i.FileName.EndsWith("sips", StringComparison.Ordinal)));
        Assert.Single(run.Runner.Invocations, i => i.FileName.EndsWith("iconutil", StringComparison.Ordinal));
        string contents = Path.Combine(run.Output, "Demo App.app", "Contents");
        Assert.True(File.Exists(Path.Combine(contents, "Resources", "DemoApp.icns")));
        Assert.Contains("<string>DemoApp.icns</string>", File.ReadAllText(Path.Combine(contents, "Info.plist")));
        Assert.False(Directory.Exists(Path.Combine(run.Output, "DemoApp.iconset")));
    }

    [Fact]
    public void Linux_layout_produces_app_dir()
    {
        using var run = new PackageRun("DemoApp");
        string png = WritePng(run.Temp, "icon.png", 128, 128);
        CliRun result = run.Run("-t", "linux", "-r", "linux-x64", "--url-scheme", "demo", "--file-ext", "demodoc", "--icon", png, "--category", "Development");
        Assert.True(result.ExitCode == 0, result.Error + result.Output);

        string appDir = Path.Combine(run.Output, "Demo App.AppDir");
        string appRun = Path.Combine(appDir, "AppRun");
        Assert.True(File.Exists(Path.Combine(appDir, "usr", "bin", "DemoApp")));
        Assert.True(File.Exists(appRun));
        Assert.Contains("usr/bin/\"'DemoApp'", File.ReadAllText(appRun));
        if (!OperatingSystem.IsWindows())
        {
            Assert.True((File.GetUnixFileMode(appRun) & UnixFileMode.UserExecute) != 0);
            Assert.True((File.GetUnixFileMode(Path.Combine(appDir, "usr", "bin", "DemoApp")) & UnixFileMode.UserExecute) != 0);
        }

        string desktop = File.ReadAllText(Path.Combine(appDir, "com.acme.demo.desktop"));
        Assert.Contains("Exec=DemoApp %U\n", desktop);
        Assert.Contains("Icon=com.acme.demo\n", desktop);
        Assert.Contains("Categories=Development;\n", desktop);
        Assert.Contains("MimeType=x-scheme-handler/demo;application/x-demodoc;\n", desktop);
        Assert.Equal(desktop, File.ReadAllText(Path.Combine(appDir, "usr", "share", "applications", "com.acme.demo.desktop")));

        Assert.True(File.Exists(Path.Combine(appDir, "usr", "share", "icons", "hicolor", "128x128", "apps", "com.acme.demo.png")));
        Assert.True(File.Exists(Path.Combine(appDir, "com.acme.demo.png")));
        Assert.True(File.Exists(Path.Combine(appDir, ".DirIcon")));

        XDocument mime = ParseXml(File.ReadAllText(Path.Combine(appDir, "usr", "share", "mime", "packages", "com.acme.demo.xml")));
        Assert.Equal("*.demodoc", mime.Descendants(XName.Get("glob", LinuxMimeInfoGenerator.Namespace)).Single().Attribute("pattern")!.Value);
    }

    [Fact]
    public void Linux_appimage_runs_appimagetool_with_arch()
    {
        using var run = new PackageRun("DemoApp");
        run.Runner.Available.Add("appimagetool");
        CliRun result = run.Run("-t", "linux", "-r", "linux-arm64", "--appimage", "--icon", WritePng(run.Temp, "i.png", 256, 256));
        Assert.True(result.ExitCode == 0, result.Error + result.Output);

        PackageToolInvocation tool = Assert.Single(run.Runner.Invocations);
        Assert.Equal("aarch64", tool.Environment["ARCH"]);
        Assert.EndsWith("Demo App.AppDir", tool.Arguments[0]);
        Assert.EndsWith("Demo_App-2.1.0-aarch64.AppImage", tool.Arguments[1]);
    }

    [Fact]
    public void Windows_layout_produces_manifest_and_inno_script()
    {
        using var run = new PackageRun("DemoApp.exe");
        string ico = run.Temp.WriteFile("App.ico", "ico");
        CliRun result = run.Run("-t", "windows", "-r", "win-x64", "--url-scheme", "demo", "--file-ext", "demodoc", "--icon", ico, "--installer");
        Assert.True(result.ExitCode == 0, result.Error + result.Output);

        // 项目未自带清单：生成的清单经 ApplicationManifest 嵌入可执行文件。
        PackagePublishRequest request = Assert.Single(run.Publisher.Requests);
        Assert.NotNull(request.ApplicationManifest);
        Assert.Contains("-p:ApplicationManifest=" + request.ApplicationManifest, request.ToPublishArguments());
        Assert.True(File.Exists(request.ApplicationManifest));

        Assert.True(File.Exists(Path.Combine(run.Output, "app", "DemoApp.exe")));
        Assert.True(File.Exists(Path.Combine(run.Output, "DemoApp.ico")));
        ParseXml(File.ReadAllText(Path.Combine(run.Output, "DemoApp.manifest")));
        string iss = File.ReadAllText(Path.Combine(run.Output, "Demo App.iss"));
        Assert.Contains("SetupIconFile=DemoApp.ico\n", iss);
        Assert.Contains("ArchitecturesAllowed=x64compatible\n", iss);
        Assert.Contains("Software\\Classes\\demo\\shell\\open\\command", iss);
        Assert.Contains("Software\\Classes\\.demodoc\\OpenWithProgids", iss);

        // iscc 不存在：只提示，不失败。
        Assert.Empty(run.Runner.Invocations);
        Assert.Contains("未找到 iscc", result.Error);
    }

    [Fact]
    public void Existing_publish_dir_skips_publish()
    {
        using var run = new PackageRun("DemoApp");
        string publish = Path.Combine(run.Temp.Path, "prebuilt");
        Directory.CreateDirectory(publish);
        File.WriteAllText(Path.Combine(publish, "DemoApp.exe"), "exe");
        run.Runner.Available.Add("iscc");
        CliRun result = run.Run("-t", "windows", "-r", "win-arm64", "--publish-dir", publish, "--installer");
        Assert.True(result.ExitCode == 0, result.Error + result.Output);

        Assert.Empty(run.Publisher.Requests);
        PackageToolInvocation iscc = Assert.Single(run.Runner.Invocations);
        Assert.EndsWith("Demo App.iss", iscc.Arguments[0]);
        Assert.Contains("ArchitecturesAllowed=arm64\n", File.ReadAllText(iscc.Arguments[0]));
    }

    [Fact]
    public void Execute_reports_usage_errors_before_layout()
    {
        using var run = new PackageRun("DemoApp");

        CliRun mismatch = run.Run("-t", "macos", "-r", "linux-x64");
        Assert.Equal(CliApplication.ExitFailure, mismatch.ExitCode);
        Assert.Contains("不一致", mismatch.Error);

        CliRun badTarget = run.Run("-t", "beos");
        Assert.Equal(CliApplication.ExitFailure, badTarget.ExitCode);
        Assert.Contains("不支持的 --target", badTarget.Error);

        CliRun badScheme = run.Run("-t", "linux", "-r", "linux-x64", "--url-scheme", "bad scheme");
        Assert.Equal(CliApplication.ExitFailure, badScheme.ExitCode);
        Assert.Contains("URL 协议名", badScheme.Error);

        CliRun missingIcon = run.Run("-t", "linux", "-r", "linux-x64", "--icon", Path.Combine(run.Temp.Path, "none.png"));
        Assert.Equal(CliApplication.ExitFailure, missingIcon.ExitCode);
        Assert.Contains("找不到图标文件", missingIcon.Error);

        CliRun wrongExe = run.Run("-t", "linux", "-r", "linux-x64", "--exe", "Other");
        Assert.Equal(CliApplication.ExitFailure, wrongExe.ExitCode);
        Assert.Contains("没有可执行文件 'Other'", wrongExe.Error);

        Assert.Empty(run.Runner.Invocations);
    }

    [Fact]
    public void Publish_failure_stops_packaging()
    {
        using var run = new PackageRun("DemoApp");
        run.Publisher.ExitCode = CliApplication.ExitFailure;
        CliRun result = run.Run("-t", "linux", "-r", "linux-x64");
        Assert.Equal(CliApplication.ExitFailure, result.ExitCode);
        Assert.Contains("dotnet publish 失败", result.Error);
        Assert.False(Directory.Exists(Path.Combine(run.Output, "Demo App.AppDir")));
    }

    [Fact]
    public void Publish_request_arguments_include_aot_and_framework()
    {
        var request = new PackagePublishRequest("/p/App.csproj", "Release", "linux-x64", "/tmp/pub")
        {
            Framework = "net11.0",
            SelfContained = false,
            NativeAot = true,
            SizeOptimized = true,
        };
        List<string> args = request.ToPublishArguments();
        Assert.Equal("publish", args[0]);
        Assert.Contains("-p:NativeAot=true", args);
        Assert.Contains("-p:SizeOptimized=true", args);
        Assert.DoesNotContain("-p:PublishAot=true", args);
        Assert.Equal("net11.0", args[args.IndexOf("-f") + 1]);
        // NativeAOT 必然独立发布。
        Assert.Equal("true", args[args.IndexOf("--self-contained") + 1]);

        List<string> evaluate = request.ToEvaluateArguments();
        Assert.Equal("msbuild", evaluate[0]);
        Assert.Contains("-getProperty:ApplicationId", evaluate);
        Assert.Contains("-p:RuntimeIdentifier=linux-x64", evaluate);
        Assert.Contains("-p:NativeAot=true", evaluate);
        Assert.Contains("-p:SizeOptimized=true", evaluate);
    }

    static string WritePng(TempDirectory temp, string name, int width, int height)
    {
        var bytes = new byte[33];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' }.CopyTo(bytes, 0);
        bytes[16] = (byte)(width >> 24); bytes[17] = (byte)(width >> 16); bytes[18] = (byte)(width >> 8); bytes[19] = (byte)width;
        bytes[20] = (byte)(height >> 24); bytes[21] = (byte)(height >> 16); bytes[22] = (byte)(height >> 8); bytes[23] = (byte)height;
        string path = Path.Combine(temp.Path, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}

/// <summary>伪造发布：把一组文件写到请求的输出目录。</summary>
internal sealed class FakePublisher : IPackagePublisher
{
    readonly string _exeFile;

    public FakePublisher(string exeFile) => _exeFile = exeFile;

    public List<PackagePublishRequest> Requests { get; } = new();
    public int ExitCode { get; set; } = CliApplication.ExitSuccess;
    public ProjectMetadata? Evaluated { get; set; }

    public ProjectMetadata? Evaluate(PackagePublishRequest request, TextWriter error) => Evaluated;

    public int Publish(PackagePublishRequest request, TextWriter output, TextWriter error)
    {
        Requests.Add(request);
        if (ExitCode != CliApplication.ExitSuccess) return ExitCode;
        string root = request.OutputDirectory;
        Directory.CreateDirectory(Path.Combine(root, "runtimes", "native"));
        Directory.CreateDirectory(Path.Combine(root, "DemoApp.dSYM", "Contents"));
        File.WriteAllText(Path.Combine(root, _exeFile), "apphost");
        File.WriteAllText(Path.Combine(root, "DemoApp.dll"), "il");
        File.WriteAllText(Path.Combine(root, "DemoApp.pdb"), "managed-symbols");
        File.WriteAllText(Path.Combine(root, "DemoApp.dbg"), "symbols");
        File.WriteAllText(Path.Combine(root, "runtimes", "native", "libdemo.dylib"), "native");
        File.WriteAllText(Path.Combine(root, "DemoApp.dSYM", "Contents", "Info.plist"), "dsym");
        return CliApplication.ExitSuccess;
    }
}

/// <summary>记录外部工具调用；<see cref="Available"/> 中的工具视为已安装。</summary>
internal sealed class FakeToolRunner : IPackageToolRunner
{
    public HashSet<string> Available { get; } = new(StringComparer.Ordinal);
    public List<PackageToolInvocation> Invocations { get; } = new();
    public Func<PackageToolInvocation, int>? OnRun { get; set; }

    public string? FindTool(string name) => Available.Contains(name) ? "/fake/bin/" + name : null;

    public int Run(PackageToolInvocation invocation, TextWriter output, TextWriter error)
    {
        Invocations.Add(invocation);
        return OnRun?.Invoke(invocation) ?? 0;
    }
}
