using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Xml;

namespace AwAUI.Localization.Xml;

/// <summary>XML 翻译文件的解析选项。</summary>
public sealed class XmlLocalizationOptions
{
    /// <summary>默认选项（共享，不要修改）。</summary>
    public static XmlLocalizationOptions Default { get; } = new();

    /// <summary>嵌套 <c>&lt;group name&gt;</c> 与 <c>&lt;string-array&gt;</c> 下标的键分隔符（默认 <c>"."</c>）。</summary>
    public string KeySeparator { get; set; } = ".";

    /// <summary>
    /// 是否对 <c>&lt;string&gt;</c> / <c>&lt;item&gt;</c> 文本应用 Android 资源规则（默认 true）：
    /// 反斜杠转义（<c>\n \t \' \" \@ \? \\ \uXXXX</c>）、引号外空白折叠并去首尾空白、双引号内空白原样保留。
    /// <c>.resx</c> 的 <c>&lt;value&gt;</c> 始终按原文读取。
    /// </summary>
    public bool AndroidEscapes { get; set; } = true;
}

/// <summary>
/// XML 翻译文件解析器（<see cref="XmlReader"/> 流式读取，无 DTD / 外部实体解析，裁剪 / NativeAOT 安全）。支持：
/// <list type="bullet">
/// <item>Android 风格：<c>&lt;resources&gt;&lt;string name="title"&gt;标题&lt;/string&gt;&lt;/resources&gt;</c>；</item>
/// <item>复数：<c>&lt;plurals name="files"&gt;&lt;item quantity="one"&gt;# file&lt;/item&gt;&lt;item quantity="other"&gt;# files&lt;/item&gt;&lt;/plurals&gt;</c>；</item>
/// <item>字符串数组：<c>&lt;string-array name="days"&gt;&lt;item&gt;Mon&lt;/item&gt;...&lt;/string-array&gt;</c> → <c>days.0</c>、<c>days.1</c> ...；</item>
/// <item>嵌套分组：<c>&lt;group name="menu"&gt;&lt;string name="file"&gt;...</c> → <c>menu.file</c>（可多层）；</item>
/// <item>.resx 兼容：<c>&lt;data name="Title"&gt;&lt;value&gt;...&lt;/value&gt;&lt;/data&gt;</c>（带 <c>type</c> / <c>mimetype</c> 的非字符串资源被跳过）。</item>
/// </list>
/// 元素内的内联标记（如 <c>&lt;b&gt;</c>、<c>&lt;xliff:g&gt;</c>）只取其文本内容。
/// </summary>
public static class XmlLocalizationParser
{
    /// <summary>解析流。</summary>
    public static void Parse(Stream stream, LocalizationCatalog catalog, XmlLocalizationOptions? options = null)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        using var reader = XmlReader.Create(stream, ReaderSettings());
        Parse(reader, catalog, options);
    }

    /// <summary>解析 XML 文本。</summary>
    public static void Parse(string xml, LocalizationCatalog catalog, XmlLocalizationOptions? options = null)
    {
        if (xml is null) throw new ArgumentNullException(nameof(xml));
        using var reader = XmlReader.Create(new StringReader(xml), ReaderSettings());
        Parse(reader, catalog, options);
    }

    /// <summary>解析 XML 文本为新目录。</summary>
    public static LocalizationCatalog ParseCatalog(string xml, CultureInfo? culture = null, XmlLocalizationOptions? options = null)
    {
        var catalog = new LocalizationCatalog(culture);
        Parse(xml, catalog, options);
        return catalog;
    }

    /// <summary>从已定位的读取器解析（读取器位于文档开头）。</summary>
    public static void Parse(XmlReader reader, LocalizationCatalog catalog, XmlLocalizationOptions? options = null)
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));
        if (catalog is null) throw new ArgumentNullException(nameof(catalog));
        options ??= XmlLocalizationOptions.Default;
        try
        {
            if (reader.MoveToContent() != XmlNodeType.Element) throw new FormatException("XML 翻译文件缺少根元素。");
            if (reader.IsEmptyElement) return;
            reader.ReadStartElement();
            ReadChildren(reader, string.Empty, catalog, options);
        }
        catch (XmlException e)
        {
            throw new FormatException("XML 翻译文件格式错误：" + e.Message, e);
        }
    }

    static XmlReaderSettings ReaderSettings() => new()
    {
        DtdProcessing = DtdProcessing.Ignore,
        XmlResolver = null,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = false,
    };

    /// <summary>读取当前容器的子元素，直到容器的结束标记（并消费它）。</summary>
    static void ReadChildren(XmlReader reader, string prefix, LocalizationCatalog catalog, XmlLocalizationOptions options)
    {
        while (true)
        {
            var type = reader.MoveToContent();
            if (type == XmlNodeType.EndElement)
            {
                reader.ReadEndElement();
                return;
            }
            if (type == XmlNodeType.None) return;
            if (type != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }
            string local = reader.LocalName;
            string? name = reader.GetAttribute("name");
            switch (local)
            {
                case "string" when name is not null:
                    {
                        string raw = ReadText(reader);
                        catalog.Set(prefix + name, options.AndroidEscapes ? UnescapeAndroid(raw) : raw);
                        break;
                    }
                case "plurals" when name is not null:
                    ReadPlurals(reader, prefix + name, catalog, options);
                    break;
                case "string-array" when name is not null:
                    ReadArray(reader, prefix + name, catalog, options);
                    break;
                case "group" when name is not null:
                    if (reader.IsEmptyElement)
                    {
                        reader.Read();
                    }
                    else
                    {
                        reader.ReadStartElement();
                        ReadChildren(reader, prefix + name + options.KeySeparator, catalog, options);
                    }
                    break;
                case "data" when name is not null:
                    ReadResxData(reader, prefix + name, catalog);
                    break;
                default:
                    reader.Skip();
                    break;
            }
        }
    }

    static void ReadPlurals(XmlReader reader, string key, LocalizationCatalog catalog, XmlLocalizationOptions options)
    {
        var forms = new List<KeyValuePair<string, string>>();
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }
        reader.ReadStartElement();
        while (true)
        {
            var type = reader.MoveToContent();
            if (type == XmlNodeType.EndElement)
            {
                reader.ReadEndElement();
                break;
            }
            if (type == XmlNodeType.None) break;
            if (type == XmlNodeType.Element && reader.LocalName == "item" && reader.GetAttribute("quantity") is { } q)
            {
                string raw = ReadText(reader);
                forms.Add(new KeyValuePair<string, string>(q, options.AndroidEscapes ? UnescapeAndroid(raw) : raw));
            }
            else if (type == XmlNodeType.Element)
            {
                reader.Skip();
            }
            else
            {
                reader.Read();
            }
        }
        if (forms.Count > 0) catalog.Set(key, LocalizationEntry.CreatePlural(forms));
    }

    static void ReadArray(XmlReader reader, string key, LocalizationCatalog catalog, XmlLocalizationOptions options)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }
        reader.ReadStartElement();
        int index = 0;
        while (true)
        {
            var type = reader.MoveToContent();
            if (type == XmlNodeType.EndElement)
            {
                reader.ReadEndElement();
                return;
            }
            if (type == XmlNodeType.None) return;
            if (type == XmlNodeType.Element && reader.LocalName == "item")
            {
                string raw = ReadText(reader);
                catalog.Set(key + options.KeySeparator + index.ToString(CultureInfo.InvariantCulture), options.AndroidEscapes ? UnescapeAndroid(raw) : raw);
                index++;
            }
            else if (type == XmlNodeType.Element)
            {
                reader.Skip();
            }
            else
            {
                reader.Read();
            }
        }
    }

    static void ReadResxData(XmlReader reader, string key, LocalizationCatalog catalog)
    {
        // 带 type / mimetype 的是图片、字节数组等非字符串资源
        bool nonString = reader.GetAttribute("type") is not null || reader.GetAttribute("mimetype") is not null;
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return;
        }
        reader.ReadStartElement();
        string? value = null;
        while (true)
        {
            var type = reader.MoveToContent();
            if (type == XmlNodeType.EndElement)
            {
                reader.ReadEndElement();
                break;
            }
            if (type == XmlNodeType.None) break;
            if (type == XmlNodeType.Element && reader.LocalName == "value")
            {
                value = ReadText(reader);
            }
            else if (type == XmlNodeType.Element)
            {
                reader.Skip();
            }
            else
            {
                reader.Read();
            }
        }
        if (!nonString && value is not null) catalog.Set(key, value);
    }

    /// <summary>读取当前元素的全部文本内容（含子元素中的文本），并移动到其后。</summary>
    static string ReadText(XmlReader reader)
    {
        if (reader.IsEmptyElement)
        {
            reader.Read();
            return string.Empty;
        }
        int depth = reader.Depth;
        var sb = new StringBuilder();
        reader.Read();
        while (!(reader.NodeType == XmlNodeType.EndElement && reader.Depth == depth) && reader.NodeType != XmlNodeType.None)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                case XmlNodeType.Whitespace:
                case XmlNodeType.SignificantWhitespace:
                    sb.Append(reader.Value);
                    break;
            }
            reader.Read();
        }
        if (reader.NodeType == XmlNodeType.EndElement) reader.Read();
        return sb.ToString();
    }

    /// <summary>
    /// 应用 Android 字符串资源规则：反斜杠转义、引号外空白折叠并去首尾空白、双引号内文本原样保留（引号本身去掉）。
    /// </summary>
    public static string UnescapeAndroid(string raw)
    {
        if (raw is null) throw new ArgumentNullException(nameof(raw));
        var sb = new StringBuilder(raw.Length);
        bool quoted = false;
        bool pendingSpace = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }
            if (!quoted && char.IsWhiteSpace(c))
            {
                pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                if (sb.Length > 0) sb.Append(' ');
                pendingSpace = false;
            }
            if (c == '\\' && i + 1 < raw.Length)
            {
                char n = raw[++i];
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (i + 4 < raw.Length && int.TryParse(raw.AsSpan(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                        {
                            sb.Append((char)code);
                            i += 4;
                        }
                        else
                        {
                            sb.Append('u');
                        }
                        break;
                    default: sb.Append(n); break; // \' \" \@ \? \\ 及其他：取字面字符
                }
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>
/// XML 格式的翻译来源（Android <c>&lt;resources&gt;</c> 或 .resx），每种文化一个文件（默认文件名 <c>strings.{culture}.xml</c>）。
/// <code>
/// manager.AddSource(XmlLocalizationSource.FromDirectory("Resources"));                          // Resources/strings.zh-CN.xml
/// manager.AddSource(XmlLocalizationSource.FromDirectory("Resources", "Strings.{culture}.resx"));  // .resx
/// </code>
/// </summary>
public sealed class XmlLocalizationSource : StreamLocalizationSource
{
    /// <summary>以任意内容提供者创建。</summary>
    public XmlLocalizationSource(LocalizationContentProvider content, XmlLocalizationOptions? options = null, bool ownsContent = true)
        : base(content, ownsContent)
    {
        Options = options ?? XmlLocalizationOptions.Default;
    }

    /// <summary>解析选项。</summary>
    public XmlLocalizationOptions Options { get; }

    /// <summary>从目录加载（<paramref name="watch"/> 为 true 时文件变化自动热重载）。</summary>
    public static XmlLocalizationSource FromDirectory(string directory, string fileNamePattern = "strings.{culture}.xml", bool watch = false, XmlLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromDirectory(directory, fileNamePattern, watch), options) { Name = "xml:" + directory };

    /// <summary>从程序集嵌入资源加载（资源名模式如 <c>"MyApp.Resources.strings.{culture}.xml"</c>）。</summary>
    public static XmlLocalizationSource FromEmbeddedResources(Assembly assembly, string resourceNamePattern, XmlLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromEmbeddedResources(assembly, resourceNamePattern), options) { Name = "xml:" + resourceNamePattern };

    /// <summary>从内存字符串加载（文化名称 → XML 文本）。</summary>
    public static XmlLocalizationSource FromStrings(IEnumerable<KeyValuePair<string, string>> xmlByCulture, XmlLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromStrings(xmlByCulture), options);

    /// <summary>从单个文化的 XML 文本加载。</summary>
    public static XmlLocalizationSource FromString(string culture, string xml, XmlLocalizationOptions? options = null) =>
        FromStrings(new[] { new KeyValuePair<string, string>(culture, xml) }, options);

    /// <inheritdoc />
    protected override void Parse(Stream stream, CultureInfo culture, LocalizationCatalog catalog) =>
        XmlLocalizationParser.Parse(stream, catalog, Options);
}
