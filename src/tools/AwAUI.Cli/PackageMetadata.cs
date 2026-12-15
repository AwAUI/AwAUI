using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace AwAUI.Cli;

/// <summary><c>awaui package</c> 的目标平台。</summary>
public enum PackageTarget
{
    MacOS,
    Linux,
    Windows,
}

/// <summary>一条文件关联：扩展名（不含点）、MIME 类型与显示名。</summary>
public sealed class PackageFileAssociation
{
    public PackageFileAssociation(string extension, string mimeType, bool isCustomMimeType, string description)
    {
        Extension = extension ?? throw new ArgumentNullException(nameof(extension));
        MimeType = mimeType ?? throw new ArgumentNullException(nameof(mimeType));
        IsCustomMimeType = isCustomMimeType;
        Description = description ?? throw new ArgumentNullException(nameof(description));
    }

    /// <summary>扩展名，不含前导点，小写（如 <c>mydoc</c>、<c>tar.gz</c>）。</summary>
    public string Extension { get; }

    /// <summary>关联的 MIME 类型。</summary>
    public string MimeType { get; }

    /// <summary>
    /// MIME 类型由本工具按扩展名合成（<c>application/x-&lt;扩展名&gt;</c>）：Linux 需要额外写 shared-mime-info 定义；
    /// 用户显式给出的 MIME 视为系统已知类型，不重复定义。
    /// </summary>
    public bool IsCustomMimeType { get; }

    /// <summary>文件类型显示名（Finder / 资源管理器 / 文件管理器中显示）。</summary>
    public string Description { get; }
}

/// <summary>
/// 打包所需的应用元数据：全部生成器只依赖它（以及各自的布局参数），不读文件系统、不启动进程。
/// </summary>
public sealed class PackageAppInfo
{
    public PackageAppInfo(
        string appId,
        string displayName,
        string executableName,
        string version,
        IReadOnlyList<string> urlSchemes,
        IReadOnlyList<PackageFileAssociation> fileAssociations)
    {
        AppId = appId ?? throw new ArgumentNullException(nameof(appId));
        DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
        ExecutableName = executableName ?? throw new ArgumentNullException(nameof(executableName));
        Version = version ?? throw new ArgumentNullException(nameof(version));
        UrlSchemes = urlSchemes ?? throw new ArgumentNullException(nameof(urlSchemes));
        FileAssociations = fileAssociations ?? throw new ArgumentNullException(nameof(fileAssociations));
    }

    /// <summary>反向域名形式的应用标识（如 <c>com.example.myapp</c>）。</summary>
    public string AppId { get; }

    /// <summary>显示名称。</summary>
    public string DisplayName { get; }

    /// <summary>可执行文件名（不含 <c>.exe</c>）。</summary>
    public string ExecutableName { get; }

    /// <summary>原始版本字符串（可含预发布后缀）。</summary>
    public string Version { get; }

    /// <summary>发布者 / 公司名，可为空。</summary>
    public string? Publisher { get; init; }

    /// <summary>简短描述，可为空。</summary>
    public string? Description { get; init; }

    /// <summary>版权声明（macOS NSHumanReadableCopyright），可为空。</summary>
    public string? Copyright { get; init; }

    /// <summary>要注册的 URL 协议（小写、已校验）。</summary>
    public IReadOnlyList<string> UrlSchemes { get; }

    /// <summary>要注册的文件关联。</summary>
    public IReadOnlyList<PackageFileAssociation> FileAssociations { get; }

    /// <summary>Linux .desktop 的 Categories（以分号结尾）。</summary>
    public string Categories { get; init; } = "Utility;";

    /// <summary>macOS LSMinimumSystemVersion。</summary>
    public string MinimumMacOSVersion { get; init; } = "12.0";

    /// <summary>可用于文件名的显示名称（去掉路径非法字符）。</summary>
    public string FileSystemName => PackageNames.ToFileSystemName(DisplayName, ExecutableName);
}

/// <summary>从 .csproj 读到的元数据（缺失的项为 null）。</summary>
public sealed class ProjectMetadata
{
    public string? AssemblyName { get; init; }
    public string? Version { get; init; }
    public string? ApplicationId { get; init; }
    public string? Title { get; init; }
    public string? Publisher { get; init; }
    public string? Description { get; init; }
    public string? Copyright { get; init; }
    public string? ApplicationIcon { get; init; }
    public string? ApplicationManifest { get; init; }

    /// <summary>MSBuild 求值时要查询的属性。</summary>
    internal static readonly string[] EvaluatedPropertyNames =
    {
        "AssemblyName",
        "Version",
        "ApplicationDisplayVersion",
        "ApplicationId",
        "ApplicationTitle",
        "Product",
        "Company",
        "Authors",
        "Description",
        "Copyright",
        "ApplicationIcon",
        "ApplicationManifest",
    };

    /// <summary>
    /// 静态读取 .csproj 中直接写出的属性（不求值 MSBuild 表达式、不读 Directory.Build.props）。
    /// 含 <c>$(...)</c> 的值视为无法静态确定而忽略。无条件 PropertyGroup 中的值优先。
    /// </summary>
    public static ProjectMetadata ParseProjectXml(string projectXml, string projectFileName)
    {
        if (projectXml is null) throw new ArgumentNullException(nameof(projectXml));
        if (projectFileName is null) throw new ArgumentNullException(nameof(projectFileName));

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var conditional = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            XDocument document = XDocument.Parse(projectXml);
            if (document.Root is not null)
            {
                foreach (XElement group in document.Root.Elements())
                {
                    if (group.Name.LocalName != "PropertyGroup") continue;
                    bool groupConditional = group.Attribute("Condition") is not null;
                    foreach (XElement property in group.Elements())
                    {
                        string value = property.Value.Trim();
                        if (value.Length == 0 || value.Contains("$(", StringComparison.Ordinal)) continue;
                        bool isConditional = groupConditional || property.Attribute("Condition") is not null;
                        var target = isConditional ? conditional : values;
                        target.TryAdd(property.Name.LocalName, value);
                    }
                }
            }
        }
        catch (XmlException)
        {
            // 项目文件损坏时退回默认值，由 dotnet publish 报告真正的错误。
        }

        foreach (var pair in conditional) values.TryAdd(pair.Key, pair.Value);
        return FromProperties(values, Path.GetFileNameWithoutExtension(projectFileName));
    }

    /// <summary>从属性表（静态读取或 <c>dotnet msbuild -getProperty</c> 的结果）组装元数据。</summary>
    internal static ProjectMetadata FromProperties(IReadOnlyDictionary<string, string> values, string? fallbackAssemblyName)
    {
        string? Get(string name) =>
            values.TryGetValue(name, out string? value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

        return new ProjectMetadata
        {
            AssemblyName = Get("AssemblyName") ?? fallbackAssemblyName,
            Version = Get("ApplicationDisplayVersion") ?? Get("Version") ?? Get("VersionPrefix"),
            ApplicationId = Get("ApplicationId"),
            Title = Get("ApplicationTitle") ?? Get("Product"),
            Publisher = Get("Company") ?? Get("Authors"),
            // NuGet 目标给未设置的 Description 填的占位值，不能当作应用描述。
            Description = Get("Description") is { } description && description != "Package Description" ? description : null,
            Copyright = Get("Copyright"),
            ApplicationIcon = Get("ApplicationIcon"),
            ApplicationManifest = Get("ApplicationManifest"),
        };
    }

    /// <summary>用 <paramref name="evaluated"/> 中非空的值覆盖本对象（求值结果比静态读取更准确）。</summary>
    internal ProjectMetadata MergeWith(ProjectMetadata evaluated) => new()
    {
        AssemblyName = evaluated.AssemblyName ?? AssemblyName,
        Version = evaluated.Version ?? Version,
        ApplicationId = evaluated.ApplicationId ?? ApplicationId,
        Title = evaluated.Title ?? Title,
        Publisher = evaluated.Publisher ?? Publisher,
        Description = evaluated.Description ?? Description,
        Copyright = evaluated.Copyright ?? Copyright,
        ApplicationIcon = evaluated.ApplicationIcon ?? ApplicationIcon,
        ApplicationManifest = evaluated.ApplicationManifest ?? ApplicationManifest,
    };
}

/// <summary>标识、版本、URL 协议与扩展名的校验和规范化。</summary>
public static class PackageNames
{
    /// <summary>未给出 <c>--app-id</c> 且项目没有 ApplicationId 时的前缀。</summary>
    public const string DefaultAppIdPrefix = "com.example.";

    /// <summary>反向域名标识：字母、数字、连字符、点，至少两段，且不以点开头或结尾。</summary>
    public static bool IsValidAppId(string value)
    {
        if (string.IsNullOrEmpty(value) || value[0] == '.' || value[^1] == '.') return false;
        if (value.Contains("..", StringComparison.Ordinal) || !value.Contains('.', StringComparison.Ordinal)) return false;
        foreach (char c in value)
        {
            if (!(IsAsciiLetterOrDigit(c) || c == '-' || c == '.')) return false;
        }
        return true;
    }

    /// <summary>由程序集名合成默认标识：<c>com.example.&lt;小写程序集名&gt;</c>，非法字符替换为连字符。</summary>
    public static string DefaultAppId(string assemblyName)
    {
        var sb = new StringBuilder();
        foreach (char c in assemblyName.ToLowerInvariant())
        {
            if (IsAsciiLetterOrDigit(c) || c == '.') sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        string tail = sb.ToString().Trim('-', '.');
        return DefaultAppIdPrefix + (tail.Length == 0 ? "app" : tail);
    }

    /// <summary>URL 协议名（RFC 3986）：字母开头，后接字母、数字、<c>+ - .</c>。返回小写形式。</summary>
    public static bool TryNormalizeUrlScheme(string value, out string scheme)
    {
        scheme = string.Empty;
        string trimmed = value.Trim();
        if (trimmed.EndsWith("://", StringComparison.Ordinal)) trimmed = trimmed[..^3];
        else if (trimmed.EndsWith(':')) trimmed = trimmed[..^1];
        if (trimmed.Length == 0 || !IsAsciiLetter(trimmed[0])) return false;
        foreach (char c in trimmed)
        {
            if (!(IsAsciiLetterOrDigit(c) || c == '+' || c == '-' || c == '.')) return false;
        }
        scheme = trimmed.ToLowerInvariant();
        return true;
    }

    /// <summary>
    /// 解析 <c>--file-ext</c> 的值：<c>扩展名[=MIME]</c>，扩展名可带前导点。
    /// 扩展名只允许字母、数字与 <c>_ + - .</c>；MIME 必须形如 <c>type/subtype</c>。
    /// </summary>
    public static bool TryParseFileAssociation(string value, string displayName, out PackageFileAssociation? association, out string? error)
    {
        association = null;
        error = null;
        string text = value.Trim();
        string? mime = null;
        int equals = text.IndexOf('=');
        if (equals >= 0)
        {
            mime = text[(equals + 1)..].Trim();
            text = text[..equals].Trim();
        }

        string extension = text.TrimStart('*').TrimStart('.').ToLowerInvariant();
        if (extension.Length == 0 || extension[^1] == '.')
        {
            error = "无效的文件扩展名 '" + value + "'。";
            return false;
        }
        foreach (char c in extension)
        {
            if (!(IsAsciiLetterOrDigit(c) || c == '_' || c == '+' || c == '-' || c == '.'))
            {
                error = "无效的文件扩展名 '" + value + "'：只允许字母、数字与 _ + - .。";
                return false;
            }
        }

        bool custom = string.IsNullOrEmpty(mime);
        if (custom)
        {
            mime = "application/x-" + extension.Replace('.', '-');
        }
        else if (!IsValidMimeType(mime!))
        {
            error = "无效的 MIME 类型 '" + mime + "'（应形如 application/x-mydoc）。";
            return false;
        }

        association = new PackageFileAssociation(
            extension,
            mime!.ToLowerInvariant(),
            custom,
            displayName + " " + extension.ToUpperInvariant() + " Document");
        return true;
    }

    /// <summary>MIME 类型：<c>type/subtype</c>，两段均为 RFC 6838 允许的字符。</summary>
    public static bool IsValidMimeType(string value)
    {
        int slash = value.IndexOf('/');
        if (slash <= 0 || slash == value.Length - 1 || value.IndexOf('/', slash + 1) >= 0) return false;
        foreach (char c in value)
        {
            if (c == '/') continue;
            if (!(IsAsciiLetterOrDigit(c) || c == '!' || c == '#' || c == '$' || c == '&' || c == '-' ||
                  c == '^' || c == '_' || c == '.' || c == '+'))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>取版本号的数字部分（去掉 <c>-预发布</c> 与 <c>+元数据</c>），最多 <paramref name="maxParts"/> 段，至少补足 <paramref name="minParts"/> 段。</summary>
    public static string NumericVersion(string version, int minParts, int maxParts)
    {
        var parts = new List<string>();
        string core = version.Trim();
        int cut = core.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) core = core[..cut];
        foreach (string part in core.Split('.'))
        {
            if (parts.Count == maxParts) break;
            if (part.Length == 0 || !uint.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out uint number)) break;
            // Windows 清单的每段上限为 65535。
            parts.Add(Math.Min(number, 65535u).ToString(CultureInfo.InvariantCulture));
        }
        if (parts.Count == 0) parts.Add("1");
        while (parts.Count < minParts) parts.Add("0");
        return string.Join(".", parts);
    }

    /// <summary>把显示名转换为可作为文件 / 目录名的形式；结果为空时用 <paramref name="fallback"/>。</summary>
    public static string ToFileSystemName(string name, string fallback)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (c < 0x20 || c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' ||
                c == '<' || c == '>' || c == '|')
            {
                continue;
            }
            sb.Append(c);
        }
        string result = sb.ToString().Trim().TrimEnd('.');
        return result.Length == 0 ? fallback : result;
    }

    static bool IsAsciiLetter(char c) => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');

    static bool IsAsciiLetterOrDigit(char c) => IsAsciiLetter(c) || (c >= '0' && c <= '9');
}
