using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
#if NET11_0_OR_GREATER
using System.Text.Json.Serialization;
#endif

namespace AwAUI.Cli;

/// <summary><c>template.json</c> 中 <c>shortName</c> 的 C# 15 联合体（单字符串或字符串数组；.NET 11 STJ 原生零 <c>JsonDocument</c> 缓冲）。</summary>
internal union ShortNameSpec(string, string[]);

#if NET11_0_OR_GREATER
internal sealed class TemplateConfigDto
{
    [JsonPropertyName("identity")]
    public string? Identity { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("sourceName")]
    public string? SourceName { get; set; }

    [JsonPropertyName("shortName")]
    public ShortNameSpec ShortName { get; set; }
}

[JsonSerializable(typeof(TemplateConfigDto))]
[JsonSerializable(typeof(ComponentRegistryPayload))]
internal partial class TemplateJsonContext : JsonSerializerContext;
#endif

/// <summary>模板目录读取失败（缺字段、JSON 非法等）。</summary>
public sealed class TemplateException : Exception
{
    public TemplateException(string message) : base(message)
    {
    }

    public TemplateException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>一个可用的项目模板（来自 <c>.template.config/template.json</c>）。</summary>
public sealed class ProjectTemplate
{
    internal ProjectTemplate(
        string directoryPath,
        string identity,
        string name,
        string sourceName,
        IReadOnlyList<string> shortNames,
        string? description = null,
        IReadOnlyList<TemplateSymbol>? symbols = null,
        IReadOnlyList<TemplateSourceModifier>? modifiers = null,
        string templateType = "project")
    {
        DirectoryPath = directoryPath;
        Identity = identity;
        Name = name;
        SourceName = sourceName;
        ShortNames = shortNames;
        Description = description;
        Symbols = symbols ?? Array.Empty<TemplateSymbol>();
        Modifiers = modifiers ?? Array.Empty<TemplateSourceModifier>();
        TemplateType = string.IsNullOrWhiteSpace(templateType) ? "project" : templateType;
    }

    /// <summary>模板目录的绝对路径。</summary>
    public string DirectoryPath { get; }

    /// <summary>模板身份（<c>identity</c>）。</summary>
    public string Identity { get; }

    /// <summary>显示名（<c>name</c>）。</summary>
    public string Name { get; }

    /// <summary>描述（<c>description</c>）。</summary>
    public string? Description { get; }

    /// <summary>内容中用作项目名的令牌（<c>sourceName</c>）。</summary>
    public string SourceName { get; }

    /// <summary><c>shortName</c>，可多个。</summary>
    public IReadOnlyList<string> ShortNames { get; }

    /// <summary>模板类型（<c>tags.type</c>，通常为 <c>project</c> 或 <c>item</c>）。</summary>
    public string TemplateType { get; }

    /// <summary>是否为项模板（<c>tags.type == "item"</c>）。</summary>
    public bool IsItemTemplate => string.Equals(TemplateType, "item", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>template.json</c> 中的参数、计算和生成符号。</summary>
    public IReadOnlyList<TemplateSymbol> Symbols { get; }

    /// <summary><c>template.json</c> 中 <c>sources[].modifiers[]</c> 的条件排除规则。</summary>
    public IReadOnlyList<TemplateSourceModifier> Modifiers { get; }
}

/// <summary>
/// 读取 <c>templates/</c> 下各模板的 <c>.template.config/template.json</c>，并按 shortName 查找。
/// 与 <c>dotnet new</c> 的模板包使用同一份配置，<c>awaui new</c> 从源码树直接取用。
/// </summary>
public static class TemplateCatalog
{
    /// <summary>模板配置目录名。</summary>
    public const string ConfigDirectory = ".template.config";

    /// <summary>模板配置文件名。</summary>
    public const string ConfigFileName = "template.json";

    /// <summary>读取根目录下的全部模板；不存在模板目录时抛 <see cref="TemplateException"/>。</summary>
    public static IReadOnlyList<ProjectTemplate> Load(string root)
    {
        if (string.IsNullOrEmpty(root)) throw new ArgumentException("模板根目录不能为空。", nameof(root));
        string fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot))
            throw new TemplateException("模板根目录不存在: " + fullRoot);

        var templates = new List<ProjectTemplate>();
        foreach (string directory in Directory.EnumerateDirectories(fullRoot))
        {
            string config = Path.Combine(directory, ConfigDirectory, ConfigFileName);
            if (File.Exists(config))
                templates.Add(Read(directory, config));
        }

        templates.Sort((a, b) => string.CompareOrdinal(a.DirectoryPath, b.DirectoryPath));
        return templates;
    }

    /// <summary>按 shortName（不区分大小写）或目录名查找模板；找不到返回 null。</summary>
    public static ProjectTemplate? Find(IReadOnlyList<ProjectTemplate> templates, string shortName)
    {
        if (templates is null) throw new ArgumentNullException(nameof(templates));
        if (shortName is null) throw new ArgumentNullException(nameof(shortName));

        foreach (ProjectTemplate template in templates)
            foreach (string name in template.ShortNames)
                if (string.Equals(name, shortName, StringComparison.OrdinalIgnoreCase))
                    return template;

        foreach (ProjectTemplate template in templates)
            if (string.Equals(Path.GetFileName(template.DirectoryPath), shortName, StringComparison.OrdinalIgnoreCase))
                return template;

        return null;
    }

    /// <summary>
    /// 在程序集目录与当前目录的祖先中查找仓库的 <c>templates/</c>（含 <c>awaui-app</c> 模板）。
    /// 找不到时返回 null；发布后的工具应由调用方用 <c>--templates</c> 显式指定。
    /// </summary>
    public static string? FindDefaultRoot(string baseDirectory, string currentDirectory)
    {
        ReadOnlySpan<string?> starts = [baseDirectory, currentDirectory];
        foreach (string? start in starts)
        {
            if (string.IsNullOrEmpty(start)) continue;
            DirectoryInfo? directory;
            try
            {
                directory = new DirectoryInfo(Path.GetFullPath(start));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                continue;
            }

            for (int depth = 0; directory is not null && depth < 8; depth++, directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "templates");
                if (File.Exists(Path.Combine(candidate, "awaui-app", ConfigDirectory, ConfigFileName)))
                    return candidate;
            }
        }
        return null;
    }

    static ProjectTemplate Read(string directory, string configPath)
    {
#if NET11_0_OR_GREATER
        TemplateConfigDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(File.ReadAllBytes(configPath), TemplateJsonContext.Default.TemplateConfigDto);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw new TemplateException("无法读取模板配置 '" + configPath + "': " + ex.Message, ex);
        }
        catch (JsonException ex)
        {
            throw new TemplateException("模板配置不是合法 JSON '" + configPath + "': " + ex.Message, ex);
        }

        if (dto is null)
            throw new TemplateException("模板配置必须是 JSON 对象: " + configPath);

        string identity = RequireNonEmpty(dto.Identity, "identity", configPath);
        string name = RequireNonEmpty(dto.Name, "name", configPath);
        string sourceName = RequireNonEmpty(dto.SourceName, "sourceName", configPath);

        List<string> shortNames = ParseShortNames(dto.ShortName, configPath);
#else
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(File.ReadAllBytes(configPath));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw new TemplateException("无法读取模板配置 '" + configPath + "': " + ex.Message, ex);
        }
        catch (JsonException ex)
        {
            throw new TemplateException("模板配置不是合法 JSON '" + configPath + "': " + ex.Message, ex);
        }

        string identity;
        string name;
        string sourceName;
        ShortNameSpec spec;
        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new TemplateException("模板配置必须是 JSON 对象: " + configPath);

            identity = RequiredString(root, "identity", configPath);
            name = RequiredString(root, "name", configPath);
            sourceName = RequiredString(root, "sourceName", configPath);

            if (!root.TryGetProperty("shortName", out JsonElement shortName))
                throw new TemplateException("模板配置缺少 shortName: " + configPath);

            if (shortName.ValueKind == JsonValueKind.String)
            {
                spec = shortName.GetString()!;
            }
            else if (shortName.ValueKind == JsonValueKind.Array)
            {
                List<string> items = [];
                foreach (JsonElement item in shortName.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String)
                        items.Add(item.GetString()!);
                spec = items.ToArray();
            }
            else
            {
                throw new TemplateException("模板配置的 shortName 必须是字符串或字符串数组: " + configPath);
            }
        }

        List<string> shortNames = ParseShortNames(spec, configPath);
#endif
        if (shortNames.Count == 0)
            throw new TemplateException("模板配置的 shortName 为空: " + configPath);

        var (symbols, modifiers, description, templateType) = TemplateProcessor.ReadMetadata(configPath);
        return new ProjectTemplate(directory, identity, name, sourceName, shortNames, description, symbols, modifiers, templateType);
    }

    static List<string> ParseShortNames(ShortNameSpec spec, string configPath) => spec switch
    {
        string s when !string.IsNullOrEmpty(s) => [s],
        string => [],
        string[] arr => FilterStrings(arr),
        null => throw new TemplateException("模板配置缺少 shortName: " + configPath),
    };

    static List<string> FilterStrings(string[] arr)
    {
        List<string> result = [with(capacity: arr.Length)];
        foreach (string item in arr)
            if (item is not null)
                result.Add(item);
        return result;
    }

#if NET11_0_OR_GREATER
    static string RequireNonEmpty(string? value, string property, string configPath)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new TemplateException("模板配置缺少字符串字段 " + property + ": " + configPath);
        return value;
    }
#else
    static string RequiredString(JsonElement root, string property, string configPath)
    {
        if (!root.TryGetProperty(property, out JsonElement value) || value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
            throw new TemplateException("模板配置缺少字符串字段 " + property + ": " + configPath);
        return value.GetString()!;
    }
#endif
}
