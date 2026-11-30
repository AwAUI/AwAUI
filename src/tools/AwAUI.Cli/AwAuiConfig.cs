using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AwAUI.Cli;

/// <summary><c>awaui.json</c> 解析或写入失败。</summary>
public sealed class ConfigException : Exception
{
    public ConfigException(string message) : base(message)
    {
    }

    public ConfigException(string message, Exception innerException) : base(message, innerException)
    {
    }
}

/// <summary>AwAUI 项目配置（<c>awaui.json</c>）。</summary>
public sealed class AwAuiConfig
{
    public const string FileName = "awaui.json";
    public const string DefaultSchema = "https://awaui.dev/schema.json";
    public const string DefaultStyle = "new-york";
    public const string DefaultCssPath = "Styles/app.css";
    public const string DefaultComponentsDirectory = "Components/Ui";
    public const string DefaultRegistry = "builtin";

    static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    [JsonPropertyName("$schema")]
    public string? Schema { get; set; } = DefaultSchema;

    [JsonPropertyName("style")]
    public string Style { get; set; } = DefaultStyle;

    [JsonPropertyName("tailwind")]
    public TailwindConfig Tailwind { get; set; } = new();

    [JsonPropertyName("aliases")]
    public AliasesConfig Aliases { get; set; } = new();

    [JsonPropertyName("registry")]
    public string Registry { get; set; } = DefaultRegistry;

    /// <summary>获取相对于项目根目录的组件输出目录绝对路径。</summary>
    public string ResolveComponentsDirectory(string projectDirectory)
    {
        string relative = string.IsNullOrWhiteSpace(Aliases.Ui)
            ? (string.IsNullOrWhiteSpace(Aliases.Components) ? DefaultComponentsDirectory : Aliases.Components)
            : Aliases.Ui;
        return Path.GetFullPath(Path.Combine(projectDirectory, relative));
    }

    /// <summary>获取相对于项目根目录的 Tailwind CSS 入口文件绝对路径。</summary>
    public string ResolveCssPath(string projectDirectory)
    {
        string relative = string.IsNullOrWhiteSpace(Tailwind.Css) ? DefaultCssPath : Tailwind.Css;
        return Path.GetFullPath(Path.Combine(projectDirectory, relative));
    }

    /// <summary>从指定目录读取 <c>awaui.json</c>；不存在时返回 null，JSON 非法或读取失败时抛 <see cref="ConfigException"/>。</summary>
    public static AwAuiConfig? TryLoadFromDirectory(string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(projectDirectory))
            throw new ArgumentException("项目目录不能为空。", nameof(projectDirectory));

        string configPath = Path.Combine(Path.GetFullPath(projectDirectory), FileName);
        if (!File.Exists(configPath)) return null;

        string json;
        try
        {
            json = File.ReadAllText(configPath);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            throw new ConfigException("无法读取配置文件 '" + configPath + "': " + ex.Message, ex);
        }

        try
        {
            AwAuiConfig? config = JsonSerializer.Deserialize<AwAuiConfig>(json, s_jsonOptions);
            if (config is null)
                throw new ConfigException("配置文件为空或格式无效: " + configPath);
            config.Tailwind ??= new TailwindConfig();
            config.Aliases ??= new AliasesConfig();
            if (string.IsNullOrWhiteSpace(config.Style)) config.Style = DefaultStyle;
            if (string.IsNullOrWhiteSpace(config.Registry)) config.Registry = DefaultRegistry;
            return config;
        }
        catch (JsonException ex)
        {
            throw new ConfigException("配置文件不是合法 JSON '" + configPath + "': " + ex.Message, ex);
        }
    }

    /// <summary>将配置序列化并写入到指定路径。</summary>
    public void Save(string configPath)
    {
        string? directory = Path.GetDirectoryName(configPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        string json = JsonSerializer.Serialize(this, s_jsonOptions) + Environment.NewLine;
        File.WriteAllText(configPath, json);
    }
}

/// <summary>Tailwind 配置节点。</summary>
public sealed class TailwindConfig
{
    [JsonPropertyName("css")]
    public string Css { get; set; } = AwAuiConfig.DefaultCssPath;
}

/// <summary>路径别名配置节点。</summary>
public sealed class AliasesConfig
{
    [JsonPropertyName("components")]
    public string Components { get; set; } = "Components";

    [JsonPropertyName("ui")]
    public string Ui { get; set; } = AwAuiConfig.DefaultComponentsDirectory;
}
