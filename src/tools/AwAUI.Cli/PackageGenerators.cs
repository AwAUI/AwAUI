using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace AwAUI.Cli;

// awaui package 的各平台元数据生成器：全部是纯函数（输入元数据、输出文本），不访问文件系统，便于单元测试。
// XML 一律经 XDocument + XmlWriter 输出（自动转义），INI 类格式（.desktop / .iss）由各自的转义函数处理。

/// <summary>生成器共用的 XML 输出工具。</summary>
internal static class PackageXml
{
    /// <summary>以 UTF-8（无 BOM）、两空格缩进、LF 换行输出 XML 文档。</summary>
    public static string Write(XDocument document)
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            NewLineHandling = NewLineHandling.Replace,
            Encoding = new UTF8Encoding(false),
        };
        using var stream = new MemoryStream();
        using (XmlWriter writer = XmlWriter.Create(stream, settings))
            document.Save(writer);
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    /// <summary>去掉 XML 1.0 不允许出现的字符（控制字符、孤立代理项），其余字符由 XmlWriter 转义。</summary>
    public static string Clean(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                sb.Append(c).Append(value[i + 1]);
                i++;
            }
            else if (XmlConvert.IsXmlChar(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}

/// <summary>macOS <c>Contents/Info.plist</c>。</summary>
public static class MacInfoPlistGenerator
{
    /// <summary>生成 Info.plist；<paramref name="iconFileName"/> 为 <c>Contents/Resources</c> 下的 .icns 文件名（可空）。</summary>
    public static string Generate(PackageAppInfo app, string? iconFileName)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));

        string shortVersion = PackageNames.NumericVersion(app.Version, 1, 3);
        var dict = new XElement("dict");
        AddString(dict, "CFBundleDevelopmentRegion", "en");
        AddString(dict, "CFBundleIdentifier", app.AppId);
        AddString(dict, "CFBundleName", app.DisplayName);
        AddString(dict, "CFBundleDisplayName", app.DisplayName);
        AddString(dict, "CFBundleExecutable", app.ExecutableName);
        AddString(dict, "CFBundleVersion", shortVersion);
        AddString(dict, "CFBundleShortVersionString", shortVersion);
        AddString(dict, "CFBundlePackageType", "APPL");
        AddString(dict, "CFBundleSignature", "????");
        AddString(dict, "CFBundleInfoDictionaryVersion", "6.0");
        if (!string.IsNullOrEmpty(iconFileName))
            AddString(dict, "CFBundleIconFile", iconFileName);
        AddString(dict, "LSMinimumSystemVersion", app.MinimumMacOSVersion);
        AddString(dict, "NSPrincipalClass", "NSApplication");
        dict.Add(new XElement("key", "NSHighResolutionCapable"), new XElement("true"));
        dict.Add(new XElement("key", "NSSupportsAutomaticGraphicsSwitching"), new XElement("true"));
        if (!string.IsNullOrEmpty(app.Copyright))
            AddString(dict, "NSHumanReadableCopyright", app.Copyright);

        if (app.UrlSchemes.Count > 0)
        {
            var schemes = new XElement("array");
            foreach (string scheme in app.UrlSchemes)
                schemes.Add(new XElement("string", PackageXml.Clean(scheme)));

            var urlType = new XElement("dict");
            AddString(urlType, "CFBundleURLName", app.AppId);
            AddString(urlType, "CFBundleTypeRole", "Viewer");
            urlType.Add(new XElement("key", "CFBundleURLSchemes"), schemes);

            dict.Add(new XElement("key", "CFBundleURLTypes"), new XElement("array", urlType));
        }

        if (app.FileAssociations.Count > 0)
        {
            var documentTypes = new XElement("array");
            foreach (PackageFileAssociation association in app.FileAssociations)
            {
                var type = new XElement("dict");
                AddString(type, "CFBundleTypeName", association.Description);
                AddString(type, "CFBundleTypeRole", "Editor");
                // 本应用定义的类型声明为 Owner；系统已知类型只作为可选打开方式。
                AddString(type, "LSHandlerRank", association.IsCustomMimeType ? "Owner" : "Alternate");
                type.Add(
                    new XElement("key", "CFBundleTypeExtensions"),
                    new XElement("array", new XElement("string", PackageXml.Clean(association.Extension))));
                type.Add(
                    new XElement("key", "CFBundleTypeMIMETypes"),
                    new XElement("array", new XElement("string", PackageXml.Clean(association.MimeType))));
                if (!string.IsNullOrEmpty(iconFileName))
                    AddString(type, "CFBundleTypeIconFile", iconFileName);
                documentTypes.Add(type);
            }
            dict.Add(new XElement("key", "CFBundleDocumentTypes"), documentTypes);
        }

        return WritePlist(dict);
    }

    /// <summary>
    /// 输出 plist 文本。XmlWriter 把空元素写成 <c>&lt;true /&gt;</c>，而 codesign 的 entitlements 解析器（AMFI）
    /// 只接受 <c>&lt;true/&gt;</c>，因此统一改写布尔元素。
    /// </summary>
    internal static string WritePlist(XElement dict) =>
        PackageXml.Write(PlistDocument(dict))
            .Replace("<true />", "<true/>", StringComparison.Ordinal)
            .Replace("<false />", "<false/>", StringComparison.Ordinal);

    internal static XDocument PlistDocument(XElement dict) =>
        new(
            new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), dict));

    internal static void AddString(XElement dict, string key, string value)
    {
        dict.Add(new XElement("key", key), new XElement("string", PackageXml.Clean(value)));
    }
}

/// <summary>macOS 签名用的 entitlements（启用 Hardened Runtime 时 CoreCLR 的 JIT 需要显式授权）。</summary>
public static class MacEntitlementsGenerator
{
    /// <summary>
    /// <paramref name="requiresJit"/> 为 true（非 NativeAOT）时授权 JIT、可写可执行内存与加载未同签名的 dylib；
    /// NativeAOT 产物不需要这些例外，返回空字典。
    /// </summary>
    public static string Generate(bool requiresJit)
    {
        var dict = new XElement("dict");
        if (requiresJit)
        {
            foreach (string key in new[]
            {
                "com.apple.security.cs.allow-jit",
                "com.apple.security.cs.allow-unsigned-executable-memory",
                "com.apple.security.cs.disable-library-validation",
            })
            {
                dict.Add(new XElement("key", key), new XElement("true"));
            }
        }
        return MacInfoPlistGenerator.WritePlist(dict);
    }
}

/// <summary>Linux freedesktop <c>.desktop</c> 桌面入口。</summary>
public static class LinuxDesktopEntryGenerator
{
    /// <summary>生成 .desktop；<paramref name="iconName"/> 为图标主题中的图标名（不含扩展名，可空）。</summary>
    public static string Generate(PackageAppInfo app, string? iconName)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));

        var sb = new StringBuilder();
        sb.Append("[Desktop Entry]\n");
        sb.Append("Type=Application\n");
        sb.Append("Name=").Append(EscapeString(app.DisplayName)).Append('\n');
        if (!string.IsNullOrEmpty(app.Description))
            sb.Append("Comment=").Append(EscapeString(app.Description)).Append('\n');

        string exec = QuoteExecArgument(app.ExecutableName);
        if (app.FileAssociations.Count > 0) exec += " %U";
        else if (app.UrlSchemes.Count > 0) exec += " %u";
        sb.Append("Exec=").Append(EscapeString(exec)).Append('\n');

        if (!string.IsNullOrEmpty(iconName))
            sb.Append("Icon=").Append(EscapeString(iconName)).Append('\n');
        sb.Append("Terminal=false\n");
        sb.Append("Categories=").Append(EscapeString(NormalizeCategories(app.Categories))).Append('\n');

        var mimeTypes = new List<string>();
        foreach (string scheme in app.UrlSchemes) mimeTypes.Add("x-scheme-handler/" + scheme);
        foreach (PackageFileAssociation association in app.FileAssociations)
        {
            if (!mimeTypes.Contains(association.MimeType)) mimeTypes.Add(association.MimeType);
        }
        if (mimeTypes.Count > 0)
        {
            sb.Append("MimeType=");
            foreach (string mime in mimeTypes) sb.Append(EscapeString(EscapeListItem(mime))).Append(';');
            sb.Append('\n');
        }

        // X11 后端把 WM_CLASS 的 class 设为首字母大写的进程名（见 X11Window.SetClassHint），据此把窗口归到本入口。
        string exe = app.ExecutableName;
        if (exe.Length > 0)
            sb.Append("StartupWMClass=").Append(EscapeString(char.ToUpperInvariant(exe[0]) + exe[1..])).Append('\n');
        sb.Append("X-AppImage-Version=").Append(EscapeString(app.Version)).Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// Desktop Entry 规范的 string / localestring 转义：反斜杠、换行、制表、回车，以及值开头的空格（<c>\s</c>）。
    /// </summary>
    public static string EscapeString(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        bool leading = true;
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\r': sb.Append("\\r"); break;
                case ' ' when leading: sb.Append("\\s"); continue;
                default:
                    if (c < 0x20) continue;
                    sb.Append(c);
                    break;
            }
            leading = false;
        }
        return sb.ToString();
    }

    /// <summary>
    /// Exec 键的参数引用：含保留字符时用双引号包裹，并对 <c>" ` $ \</c> 加反斜杠；字面 <c>%</c> 写成 <c>%%</c>。
    /// 结果还需再经 <see cref="EscapeString"/>（规范要求两层转义）。
    /// </summary>
    public static string QuoteExecArgument(string argument)
    {
        string text = argument.Replace("%", "%%", StringComparison.Ordinal);
        const string reserved = " \t\n\"'\\><~|&;$*?#()`";
        if (text.Length > 0 && text.IndexOfAny(reserved.ToCharArray()) < 0) return text;

        var sb = new StringBuilder(text.Length + 2);
        sb.Append('"');
        foreach (char c in text)
        {
            if (c == '"' || c == '`' || c == '$' || c == '\\') sb.Append('\\');
            sb.Append(c);
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>列表项中的分号需转义为 <c>\;</c>。</summary>
    static string EscapeListItem(string value) => value.Replace(";", "\\;", StringComparison.Ordinal);

    /// <summary>Categories 规范化为 <c>A;B;</c> 形式（去空项、保证结尾分号）。</summary>
    public static string NormalizeCategories(string categories)
    {
        var sb = new StringBuilder();
        foreach (string part in categories.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            sb.Append(part).Append(';');
        return sb.Length == 0 ? "Utility;" : sb.ToString();
    }
}

/// <summary>Linux shared-mime-info 定义（<c>usr/share/mime/packages/&lt;appId&gt;.xml</c>）。</summary>
public static class LinuxMimeInfoGenerator
{
    public const string Namespace = "http://www.freedesktop.org/standards/shared-mime-info";

    /// <summary>为本应用自定义的文件类型生成 MIME 定义；没有自定义类型时返回 null。</summary>
    public static string? Generate(PackageAppInfo app)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));

        XNamespace ns = Namespace;
        var root = new XElement(ns + "mime-info");
        foreach (PackageFileAssociation association in app.FileAssociations)
        {
            if (!association.IsCustomMimeType) continue;
            root.Add(new XElement(
                ns + "mime-type",
                new XAttribute("type", PackageXml.Clean(association.MimeType)),
                new XElement(ns + "comment", PackageXml.Clean(association.Description)),
                new XElement(ns + "glob", new XAttribute("pattern", "*." + PackageXml.Clean(association.Extension)))));
        }
        if (!root.HasElements) return null;
        return PackageXml.Write(new XDocument(new XDeclaration("1.0", "UTF-8", null), root));
    }
}

/// <summary>AppDir 的 <c>AppRun</c> 启动脚本。</summary>
public static class LinuxAppRunGenerator
{
    public static string Generate(string executableName)
    {
        if (executableName is null) throw new ArgumentNullException(nameof(executableName));
        return
            "#!/bin/sh\n" +
            "# Generated by awaui package.\n" +
            "HERE=\"$(dirname \"$(readlink -f \"$0\")\")\"\n" +
            "export PATH=\"$HERE/usr/bin:$PATH\"\n" +
            "exec \"$HERE/usr/bin/\"" + ShellQuote(executableName) + " \"$@\"\n";
    }

    /// <summary>POSIX shell 单引号引用。</summary>
    public static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}

/// <summary>Windows 应用清单（嵌入 apphost 或随包分发）。</summary>
public static class WindowsManifestGenerator
{
    /// <summary>Windows 10 / Windows 11 共用的 supportedOS GUID。</summary>
    public const string Windows10SupportedOsId = "{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}";

    public static string Generate(PackageAppInfo app)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));

        XNamespace asmV1 = "urn:schemas-microsoft-com:asm.v1";
        XNamespace asmV3 = "urn:schemas-microsoft-com:asm.v3";
        XNamespace compat = "urn:schemas-microsoft-com:compatibility.v1";
        XNamespace ws2005 = "http://schemas.microsoft.com/SMI/2005/WindowsSettings";
        XNamespace ws2016 = "http://schemas.microsoft.com/SMI/2016/WindowsSettings";
        XNamespace ws2019 = "http://schemas.microsoft.com/SMI/2019/WindowsSettings";

        var assembly = new XElement(
            asmV1 + "assembly",
            new XAttribute("manifestVersion", "1.0"),
            new XElement(
                asmV1 + "assemblyIdentity",
                new XAttribute("version", PackageNames.NumericVersion(app.Version, 4, 4)),
                new XAttribute("name", PackageXml.Clean(app.AppId)),
                new XAttribute("type", "win32")),
            new XElement(
                asmV3 + "trustInfo",
                new XElement(
                    asmV3 + "security",
                    new XElement(
                        asmV3 + "requestedPrivileges",
                        new XElement(
                            asmV3 + "requestedExecutionLevel",
                            new XAttribute("level", "asInvoker"),
                            new XAttribute("uiAccess", "false"))))),
            new XElement(
                compat + "compatibility",
                new XElement(
                    compat + "application",
                    new XComment(" Windows 10 / Windows 11 "),
                    new XElement(compat + "supportedOS", new XAttribute("Id", Windows10SupportedOsId)))),
            new XElement(
                asmV3 + "application",
                new XElement(
                    asmV3 + "windowsSettings",
                    new XElement(ws2005 + "dpiAware", "true/pm"),
                    new XElement(ws2016 + "dpiAwareness", "PerMonitorV2, PerMonitor"),
                    new XElement(ws2016 + "longPathAware", "true"),
                    new XElement(ws2019 + "activeCodePage", "UTF-8"))),
            new XElement(
                asmV1 + "dependency",
                new XElement(
                    asmV1 + "dependentAssembly",
                    new XElement(
                        asmV1 + "assemblyIdentity",
                        new XAttribute("type", "win32"),
                        new XAttribute("name", "Microsoft.Windows.Common-Controls"),
                        new XAttribute("version", "6.0.0.0"),
                        new XAttribute("processorArchitecture", "*"),
                        new XAttribute("publicKeyToken", "6595b64144ccf1df"),
                        new XAttribute("language", "*")))));

        return PackageXml.Write(new XDocument(new XDeclaration("1.0", "utf-8", "yes"), assembly));
    }
}

/// <summary>Inno Setup 脚本中各路径（相对 .iss 所在目录）与架构。</summary>
public sealed class InnoSetupLayout
{
    /// <summary>发布文件所在目录（相对 .iss）。</summary>
    public string SourceDirectory { get; init; } = "app";

    /// <summary>安装包输出目录（相对 .iss）。</summary>
    public string OutputDirectory { get; init; } = "installer";

    /// <summary>安装程序图标 .ico（相对 .iss，可空）。</summary>
    public string? SetupIconFile { get; init; }

    /// <summary>Inno 架构标识（<c>x64compatible</c> / <c>arm64</c>），为空表示 32 位安装。</summary>
    public string? Architecture { get; init; }
}

/// <summary>Inno Setup <c>.iss</c> 安装脚本：按当前用户安装，注册 URL 协议与文件关联。</summary>
public static class InnoSetupScriptGenerator
{
    public static string Generate(PackageAppInfo app, InnoSetupLayout layout)
    {
        if (app is null) throw new ArgumentNullException(nameof(app));
        if (layout is null) throw new ArgumentNullException(nameof(layout));

        string exeFile = app.ExecutableName + ".exe";
        string appExe = "{app}\\" + EscapeConstants(exeFile);
        string command = "\"" + appExe + "\" \"%1\"";
        string iconValue = "\"" + appExe + "\",0";

        var sb = new StringBuilder();
        sb.Append("; Generated by awaui package. Compile with: iscc \"<this file>\"\n\n");

        sb.Append("[Setup]\n");
        Directive(sb, "AppId", EscapeConstants(app.AppId));
        Directive(sb, "AppName", EscapeConstants(app.DisplayName));
        Directive(sb, "AppVersion", EscapeConstants(app.Version));
        Directive(sb, "AppVerName", EscapeConstants(app.DisplayName + " " + app.Version));
        if (!string.IsNullOrEmpty(app.Publisher))
            Directive(sb, "AppPublisher", EscapeConstants(app.Publisher));
        Directive(sb, "VersionInfoVersion", PackageNames.NumericVersion(app.Version, 4, 4));
        Directive(sb, "DefaultDirName", "{autopf}\\" + EscapeConstants(app.FileSystemName));
        Directive(sb, "DefaultGroupName", EscapeConstants(app.FileSystemName));
        Directive(sb, "DisableProgramGroupPage", "yes");
        Directive(sb, "PrivilegesRequired", "lowest");
        Directive(sb, "PrivilegesRequiredOverridesAllowed", "dialog");
        Directive(sb, "OutputDir", layout.OutputDirectory);
        Directive(sb, "OutputBaseFilename", SafeFileName(app.FileSystemName + "-" + app.Version + "-setup"));
        if (!string.IsNullOrEmpty(layout.SetupIconFile))
            Directive(sb, "SetupIconFile", layout.SetupIconFile);
        Directive(sb, "UninstallDisplayIcon", appExe);
        Directive(sb, "Compression", "lzma2");
        Directive(sb, "SolidCompression", "yes");
        Directive(sb, "WizardStyle", "modern");
        if (!string.IsNullOrEmpty(layout.Architecture))
        {
            Directive(sb, "ArchitecturesAllowed", layout.Architecture);
            Directive(sb, "ArchitecturesInstallIn64BitMode", layout.Architecture);
        }
        if (app.FileAssociations.Count > 0)
            Directive(sb, "ChangesAssociations", "yes");

        sb.Append("\n[Tasks]\n");
        sb.Append("Name: \"desktopicon\"; Description: \"{cm:CreateDesktopIcon}\"; GroupDescription: \"{cm:AdditionalIcons}\"; Flags: unchecked\n");

        sb.Append("\n[Files]\n");
        sb.Append("Source: ").Append(Quote(layout.SourceDirectory.TrimEnd('\\', '/') + "\\*"))
          .Append("; DestDir: \"{app}\"; Flags: ignoreversion recursesubdirs createallsubdirs\n");

        sb.Append("\n[Icons]\n");
        sb.Append("Name: ").Append(QuoteRaw("{autoprograms}\\" + EscapeConstants(app.FileSystemName)))
          .Append("; Filename: ").Append(QuoteRaw(appExe)).Append('\n');
        sb.Append("Name: ").Append(QuoteRaw("{autodesktop}\\" + EscapeConstants(app.FileSystemName)))
          .Append("; Filename: ").Append(QuoteRaw(appExe)).Append("; Tasks: desktopicon\n");

        if (app.UrlSchemes.Count > 0 || app.FileAssociations.Count > 0)
        {
            sb.Append("\n[Registry]\n");
            foreach (string scheme in app.UrlSchemes)
            {
                string key = "Software\\Classes\\" + EscapeConstants(scheme);
                sb.Append("; URL protocol: ").Append(scheme).Append("://\n");
                Registry(sb, key, "", "URL:" + EscapeConstants(app.DisplayName), "uninsdeletekey");
                Registry(sb, key, "URL Protocol", "", null);
                Registry(sb, key + "\\DefaultIcon", "", iconValue, null);
                Registry(sb, key + "\\shell\\open\\command", "", command, null);
            }
            foreach (PackageFileAssociation association in app.FileAssociations)
            {
                string progId = ProgId(app.AppId, association.Extension);
                string extKey = "Software\\Classes\\." + EscapeConstants(association.Extension);
                string progKey = "Software\\Classes\\" + progId;
                sb.Append("; File association: .").Append(association.Extension).Append('\n');
                if (association.IsCustomMimeType)
                    Registry(sb, extKey, "", progId, "uninsdeletevalue");
                Registry(sb, extKey + "\\OpenWithProgids", progId, "", "uninsdeletevalue");
                Registry(sb, progKey, "", EscapeConstants(association.Description), "uninsdeletekey");
                Registry(sb, progKey + "\\DefaultIcon", "", iconValue, null);
                Registry(sb, progKey + "\\shell\\open\\command", "", command, null);
            }
        }

        sb.Append("\n[Run]\n");
        sb.Append("Filename: ").Append(QuoteRaw(appExe))
          .Append("; Description: ").Append(QuoteRaw("{cm:LaunchProgram," + EscapeConstants(EscapeMessageArgument(app.DisplayName)) + "}"))
          .Append("; Flags: nowait postinstall skipifsilent\n");
        return sb.ToString();
    }

    /// <summary>
    /// 转义 Inno 常量语法：字面 <c>{</c> 写成 <c>{{</c>；去掉换行（脚本按行解析）。
    /// </summary>
    public static string EscapeConstants(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (c == '\r' || c == '\n') { sb.Append(' '); continue; }
            if (c < 0x20) continue;
            if (c == '{') sb.Append('{');
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>参数值加双引号，内部双引号写成两个；先转义常量。</summary>
    public static string Quote(string value) => QuoteRaw(EscapeConstants(value));

    /// <summary>参数值加双引号（调用方已处理常量转义），内部双引号写成两个。</summary>
    static string QuoteRaw(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>{cm:...} 参数里逗号与右花括号要用 %, / %} 转义，百分号写成 %%。</summary>
    static string EscapeMessageArgument(string value) =>
        value.Replace("%", "%%", StringComparison.Ordinal)
             .Replace(",", "%,", StringComparison.Ordinal)
             .Replace("}", "%}", StringComparison.Ordinal);

    /// <summary>注册表 ProgID：应用标识 + 扩展名，只保留字母、数字与点。</summary>
    public static string ProgId(string appId, string extension)
    {
        var sb = new StringBuilder();
        foreach (char c in appId + "." + extension)
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.') sb.Append(c);
        }
        return sb.ToString();
    }

    static void Directive(StringBuilder sb, string name, string value) => sb.Append(name).Append('=').Append(value).Append('\n');

    static void Registry(StringBuilder sb, string subkey, string valueName, string valueData, string? flags)
    {
        sb.Append("Root: HKCU; Subkey: ").Append(QuoteRaw(subkey))
          .Append("; ValueType: string; ValueName: ").Append(QuoteRaw(valueName))
          .Append("; ValueData: ").Append(QuoteRaw(valueData));
        if (flags is not null) sb.Append("; Flags: ").Append(flags);
        sb.Append('\n');
    }

    static string SafeFileName(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (char c in value)
            sb.Append(c == '{' || c == '}' || c == ' ' ? '-' : c);
        return sb.ToString();
    }
}
