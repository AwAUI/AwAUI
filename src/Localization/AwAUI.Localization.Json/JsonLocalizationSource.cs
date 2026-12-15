using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace AwAUI.Localization.Json;

/// <summary>JSON 翻译文件的解析选项。</summary>
public sealed class JsonLocalizationOptions
{
    /// <summary>默认选项（共享，不要修改）。</summary>
    public static JsonLocalizationOptions Default { get; } = new();

    /// <summary>嵌套对象扁平化时的键分隔符（默认 <c>"."</c>：<c>{"menu": {"file": "文件"}}</c> → <c>menu.file</c>）。</summary>
    public string KeySeparator { get; set; } = ".";

    /// <summary>
    /// 是否把「全部属性名都是复数选择器（<c>zero/one/two/few/many/other/=N</c>）且包含 <c>other</c>、值都是字符串」的对象识别为复数条目
    /// （默认 true）：<c>{"files": {"one": "# 个文件", "other": "# 个文件"}}</c>。
    /// </summary>
    public bool DetectPluralObjects { get; set; } = true;

    /// <summary>是否允许注释（<c>//</c>、<c>/* */</c>，默认 true）。</summary>
    public bool AllowComments { get; set; } = true;

    /// <summary>是否允许尾随逗号（默认 true）。</summary>
    public bool AllowTrailingCommas { get; set; } = true;
}

/// <summary>
/// JSON 翻译文件解析器：只使用 <see cref="JsonDocument"/>（无序列化器反射，裁剪 / NativeAOT 安全）。
/// <list type="bullet">
/// <item>字符串值 → 条目；嵌套对象按 <see cref="JsonLocalizationOptions.KeySeparator"/> 扁平化为点号键；</item>
/// <item>复数对象（见 <see cref="JsonLocalizationOptions.DetectPluralObjects"/>）→ 复数条目；</item>
/// <item>数组 → <c>key.0</c>、<c>key.1</c> ...；数字 / 布尔按原文；<c>null</c> 跳过。</item>
/// </list>
/// </summary>
public static class JsonLocalizationParser
{
    /// <summary>解析 UTF-8 流。</summary>
    public static void Parse(Stream utf8Json, LocalizationCatalog catalog, JsonLocalizationOptions? options = null)
    {
        if (utf8Json is null) throw new ArgumentNullException(nameof(utf8Json));
        if (catalog is null) throw new ArgumentNullException(nameof(catalog));
        options ??= JsonLocalizationOptions.Default;
        try
        {
            using var doc = JsonDocument.Parse(utf8Json, DocumentOptions(options));
            Load(doc.RootElement, catalog, options);
        }
        catch (JsonException e)
        {
            throw new FormatException("JSON 翻译文件格式错误：" + e.Message, e);
        }
    }

    /// <summary>解析 JSON 文本。</summary>
    public static void Parse(string json, LocalizationCatalog catalog, JsonLocalizationOptions? options = null)
    {
        if (json is null) throw new ArgumentNullException(nameof(json));
        Parse(Encoding.UTF8.GetBytes(json), catalog, options);
    }

    /// <summary>解析 UTF-8 字节。</summary>
    public static void Parse(ReadOnlyMemory<byte> utf8Json, LocalizationCatalog catalog, JsonLocalizationOptions? options = null)
    {
        if (catalog is null) throw new ArgumentNullException(nameof(catalog));
        options ??= JsonLocalizationOptions.Default;
        try
        {
            using var doc = JsonDocument.Parse(utf8Json, DocumentOptions(options));
            Load(doc.RootElement, catalog, options);
        }
        catch (JsonException e)
        {
            throw new FormatException("JSON 翻译文件格式错误：" + e.Message, e);
        }
    }

    /// <summary>解析 JSON 文本为新目录。</summary>
    public static LocalizationCatalog ParseCatalog(string json, CultureInfo? culture = null, JsonLocalizationOptions? options = null)
    {
        var catalog = new LocalizationCatalog(culture);
        Parse(json, catalog, options);
        return catalog;
    }

    static JsonDocumentOptions DocumentOptions(JsonLocalizationOptions o) => new()
    {
        CommentHandling = o.AllowComments ? JsonCommentHandling.Skip : JsonCommentHandling.Disallow,
        AllowTrailingCommas = o.AllowTrailingCommas,
    };

    static void Load(JsonElement root, LocalizationCatalog catalog, JsonLocalizationOptions options)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new FormatException("JSON 翻译文件的根必须是对象。");
        foreach (var p in root.EnumerateObject()) Visit(p.Value, p.Name, catalog, options);
    }

    static void Visit(JsonElement e, string key, LocalizationCatalog catalog, JsonLocalizationOptions options)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.String:
                catalog.Set(key, e.GetString()!);
                break;
            case JsonValueKind.Number:
                catalog.Set(key, e.GetRawText());
                break;
            case JsonValueKind.True:
                catalog.Set(key, "true");
                break;
            case JsonValueKind.False:
                catalog.Set(key, "false");
                break;
            case JsonValueKind.Object:
                if (options.DetectPluralObjects && TryReadPlural(e, out var forms))
                {
                    catalog.Set(key, LocalizationEntry.CreatePlural(forms));
                    break;
                }
                foreach (var p in e.EnumerateObject()) Visit(p.Value, key + options.KeySeparator + p.Name, catalog, options);
                break;
            case JsonValueKind.Array:
                int index = 0;
                foreach (var item in e.EnumerateArray())
                {
                    Visit(item, key + options.KeySeparator + index.ToString(CultureInfo.InvariantCulture), catalog, options);
                    index++;
                }
                break;
        }
    }

    static bool TryReadPlural(JsonElement e, out List<KeyValuePair<string, string>> forms)
    {
        forms = null!;
        bool hasOther = false;
        int count = 0;
        foreach (var p in e.EnumerateObject())
        {
            if (p.Value.ValueKind != JsonValueKind.String || !PluralCategoryNames.IsPluralSelector(p.Name)) return false;
            if (string.Equals(p.Name, "other", StringComparison.OrdinalIgnoreCase)) hasOther = true;
            count++;
        }
        if (!hasOther || count == 0) return false;
        forms = new List<KeyValuePair<string, string>>(count);
        foreach (var p in e.EnumerateObject()) forms.Add(new KeyValuePair<string, string>(p.Name, p.Value.GetString()!));
        return true;
    }
}

/// <summary>
/// JSON 格式的翻译来源：每种文化一个 JSON 文件（默认文件名 <c>{culture}.json</c>，如 <c>zh-CN.json</c>）。
/// <code>
/// manager.AddSource(JsonLocalizationSource.FromDirectory("Locales"));                       // Locales/en.json、Locales/zh-CN.json
/// manager.AddSource(JsonLocalizationSource.FromDirectory("i18n", "{culture}/app.json", watch: true));
/// manager.AddSource(JsonLocalizationSource.FromEmbeddedResources(typeof(App).Assembly, "MyApp.Locales.{culture}.json"));
/// </code>
/// </summary>
public sealed class JsonLocalizationSource : StreamLocalizationSource
{
    /// <summary>以任意内容提供者创建。</summary>
    public JsonLocalizationSource(LocalizationContentProvider content, JsonLocalizationOptions? options = null, bool ownsContent = true)
        : base(content, ownsContent)
    {
        Options = options ?? JsonLocalizationOptions.Default;
    }

    /// <summary>解析选项。</summary>
    public JsonLocalizationOptions Options { get; }

    /// <summary>从目录加载（<paramref name="watch"/> 为 true 时文件变化自动热重载）。</summary>
    public static JsonLocalizationSource FromDirectory(string directory, string fileNamePattern = "{culture}.json", bool watch = false, JsonLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromDirectory(directory, fileNamePattern, watch), options) { Name = "json:" + directory };

    /// <summary>从程序集嵌入资源加载（资源名模式如 <c>"MyApp.Locales.{culture}.json"</c>）。</summary>
    public static JsonLocalizationSource FromEmbeddedResources(Assembly assembly, string resourceNamePattern, JsonLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromEmbeddedResources(assembly, resourceNamePattern), options) { Name = "json:" + resourceNamePattern };

    /// <summary>从内存字符串加载（文化名称 → JSON 文本）。</summary>
    public static JsonLocalizationSource FromStrings(IEnumerable<KeyValuePair<string, string>> jsonByCulture, JsonLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromStrings(jsonByCulture), options);

    /// <summary>从单个文化的 JSON 文本加载。</summary>
    public static JsonLocalizationSource FromString(string culture, string json, JsonLocalizationOptions? options = null) =>
        FromStrings(new[] { new KeyValuePair<string, string>(culture, json) }, options);

    /// <inheritdoc />
    protected override void Parse(Stream stream, CultureInfo culture, LocalizationCatalog catalog) =>
        JsonLocalizationParser.Parse(stream, catalog, Options);
}
