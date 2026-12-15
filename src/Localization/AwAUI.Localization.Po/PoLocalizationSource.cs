using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;

namespace AwAUI.Localization.Po;

/// <summary>.po 文件的解析选项。</summary>
public sealed class PoLocalizationOptions
{
    /// <summary>默认选项（共享，不要修改）。</summary>
    public static PoLocalizationOptions Default { get; } = new();

    /// <summary>是否包含标记为 <c>#, fuzzy</c> 的条目（默认 false，与 msgfmt 一致）。</summary>
    public bool IncludeFuzzy { get; set; }
}

/// <summary>
/// GNU gettext .po 解析器。支持：
/// <list type="bullet">
/// <item><c>msgctxt</c>（键组合为 <see cref="LocalizationCatalog.ComposeKey"/>，即 <c>ctx + '\u0004' + msgid</c>）、<c>msgid</c>、<c>msgstr</c>；</item>
/// <item><c>msgid_plural</c> 与 <c>msgstr[n]</c>：按头部 <c>Plural-Forms</c> 表达式（<see cref="GettextPluralForms"/>）选择形式，
/// 缺省时使用 gettext 默认的 <c>n != 1</c>；</item>
/// <item>多行字符串拼接（<c>msgid ""</c> 后接若干 <c>"..."</c> 行）与 C 转义（<c>\n \t \" \\ \ooo \xhh</c> 等）；</item>
/// <item>注释（<c>#</c>、<c>#.</c>、<c>#:</c>、<c>#|</c>）忽略；<c>#~</c> 过时条目跳过；<c>#, fuzzy</c> 条目默认跳过；未翻译（空 msgstr）条目跳过。</item>
/// </list>
/// 以原文为键：<c>manager.T("Open file")</c>。占位符请使用格式化器语法（<c>{0}</c>、<c>{name}</c>），printf 风格的 <c>%s</c> 不做替换。
/// </summary>
public static class PoLocalizationParser
{
    /// <summary>解析流（UTF-8，可带 BOM）。</summary>
    public static void Parse(Stream stream, LocalizationCatalog catalog, PoLocalizationOptions? options = null)
    {
        if (stream is null) throw new ArgumentNullException(nameof(stream));
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 4096, leaveOpen: true);
        Parse(reader, catalog, options);
    }

    /// <summary>解析 .po 文本。</summary>
    public static void Parse(string po, LocalizationCatalog catalog, PoLocalizationOptions? options = null)
    {
        if (po is null) throw new ArgumentNullException(nameof(po));
        using var reader = new StringReader(po);
        Parse(reader, catalog, options);
    }

    /// <summary>解析 .po 文本为新目录。</summary>
    public static LocalizationCatalog ParseCatalog(string po, CultureInfo? culture = null, PoLocalizationOptions? options = null)
    {
        var catalog = new LocalizationCatalog(culture);
        Parse(po, catalog, options);
        return catalog;
    }

    /// <summary>从文本读取器解析。</summary>
    public static void Parse(TextReader reader, LocalizationCatalog catalog, PoLocalizationOptions? options = null)
    {
        if (reader is null) throw new ArgumentNullException(nameof(reader));
        if (catalog is null) throw new ArgumentNullException(nameof(catalog));
        options ??= PoLocalizationOptions.Default;

        var pending = new List<PoEntry>();
        var entry = new PoEntry();
        StringBuilder? target = null;
        GettextPluralForms pluralForms = GettextPluralForms.Germanic;
        int lineNo = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNo++;
            var t = line.Trim();
            if (t.Length == 0)
            {
                Flush(ref entry, pending, ref target);
                continue;
            }
            if (t[0] == '#')
            {
                // 注释出现在已有译文之后：前一条目结束
                if (entry.HasMsgstr) Flush(ref entry, pending, ref target);
                if (t.StartsWith("#~", StringComparison.Ordinal))
                {
                    entry.Obsolete = true;
                }
                else if (t.StartsWith("#,", StringComparison.Ordinal))
                {
                    foreach (var flag in t.Substring(2).Split(','))
                        if (flag.Trim() == "fuzzy") entry.Fuzzy = true;
                }
                target = null;
                continue;
            }
            if (t[0] == '"')
            {
                if (target is null) throw Error(lineNo, "续行字符串前没有关键字");
                target.Append(ParseQuoted(t, 0, lineNo));
                continue;
            }

            int sp = 0;
            while (sp < t.Length && !char.IsWhiteSpace(t[sp]) && t[sp] != '"') sp++;
            string keyword = t.Substring(0, sp);
            int q = t.IndexOf('"', sp);
            if (q < 0) throw Error(lineNo, "关键字 " + keyword + " 缺少字符串");
            string value = ParseQuoted(t, q, lineNo);

            if (keyword == "msgctxt")
            {
                if (entry.HasMsgid) Flush(ref entry, pending, ref target);
                entry.Context = new StringBuilder(value);
                target = entry.Context;
            }
            else if (keyword == "msgid")
            {
                if (entry.HasMsgid) Flush(ref entry, pending, ref target);
                entry.Msgid = new StringBuilder(value);
                target = entry.Msgid;
            }
            else if (keyword == "msgid_plural")
            {
                entry.MsgidPlural = new StringBuilder(value);
                target = entry.MsgidPlural;
            }
            else if (keyword == "msgstr")
            {
                entry.Msgstr.Clear();
                var sb = new StringBuilder(value);
                entry.Msgstr.Add(sb);
                entry.HasMsgstr = true;
                target = sb;
            }
            else if (keyword.StartsWith("msgstr[", StringComparison.Ordinal) && keyword.EndsWith("]", StringComparison.Ordinal))
            {
                if (!int.TryParse(keyword.AsSpan(7, keyword.Length - 8), NumberStyles.None, CultureInfo.InvariantCulture, out int index) || index > 64)
                    throw Error(lineNo, "无效的复数下标 " + keyword);
                while (entry.Msgstr.Count <= index) entry.Msgstr.Add(new StringBuilder());
                entry.Msgstr[index].Append(value);
                entry.HasMsgstr = true;
                entry.IsPlural = true;
                target = entry.Msgstr[index];
            }
            else
            {
                throw Error(lineNo, "未知关键字 " + keyword);
            }
        }
        Flush(ref entry, pending, ref target);

        // 先处理头部（取得 Plural-Forms），再写入条目
        foreach (var e in pending)
        {
            if (e.Context is null && e.Msgid is { Length: 0 } && !e.Obsolete && e.Msgstr.Count > 0)
            {
                foreach (var headerLine in e.Msgstr[0].ToString().Split('\n'))
                {
                    int colon = headerLine.IndexOf(':');
                    if (colon <= 0) continue;
                    if (headerLine.Substring(0, colon).Trim().Equals("Plural-Forms", StringComparison.OrdinalIgnoreCase)
                        && GettextPluralForms.TryParse(headerLine.Substring(colon + 1), out var pf))
                        pluralForms = pf;
                }
            }
        }
        Func<long, int> selector = pluralForms.GetIndex;
        foreach (var e in pending)
        {
            if (e.Obsolete || e.Msgid is null || e.Msgid.Length == 0) continue;
            if (e.Fuzzy && !options.IncludeFuzzy) continue;
            string key = LocalizationCatalog.ComposeKey(e.Context?.ToString(), e.Msgid.ToString());
            if (e.IsPlural || e.MsgidPlural is not null)
            {
                var forms = new string[e.Msgstr.Count];
                bool any = false;
                for (int k = 0; k < forms.Length; k++)
                {
                    forms[k] = e.Msgstr[k].ToString();
                    if (forms[k].Length > 0) any = true;
                }
                if (!any) continue;
                // 部分形式未翻译：以原文补齐（下标 0 用 msgid，其余用 msgid_plural）
                for (int k = 0; k < forms.Length; k++)
                    if (forms[k].Length == 0) forms[k] = k == 0 ? e.Msgid.ToString() : e.MsgidPlural?.ToString() ?? e.Msgid.ToString();
                catalog.Set(key, LocalizationEntry.CreateIndexedPlural(forms, selector));
            }
            else
            {
                if (e.Msgstr.Count == 0 || e.Msgstr[0].Length == 0) continue;
                catalog.Set(key, e.Msgstr[0].ToString());
            }
        }
    }

    static void Flush(ref PoEntry entry, List<PoEntry> pending, ref StringBuilder? target)
    {
        if (entry.HasMsgid || entry.HasMsgstr) pending.Add(entry);
        entry = new PoEntry();
        target = null;
    }

    static FormatException Error(int line, string message) =>
        new(string.Create(CultureInfo.InvariantCulture, $".po 第 {line} 行：{message}"));

    /// <summary>解析从 <paramref name="start"/>（左引号）开始的 C 字符串字面量。</summary>
    static string ParseQuoted(string s, int start, int lineNo)
    {
        if (start >= s.Length || s[start] != '"') throw Error(lineNo, "缺少左引号");
        var sb = new StringBuilder();
        int i = start + 1;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '"') return sb.ToString();
            if (c == '\\' && i + 1 < s.Length)
            {
                char n = s[i + 1];
                i += 2;
                switch (n)
                {
                    case 'n': sb.Append('\n'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'a': sb.Append('\a'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'v': sb.Append('\v'); break;
                    case 'x':
                        {
                            int st = i;
                            while (i < s.Length && i - st < 2 && Uri.IsHexDigit(s[i])) i++;
                            if (i == st) sb.Append('x');
                            else sb.Append((char)int.Parse(s.AsSpan(st, i - st), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                            break;
                        }
                    case >= '0' and <= '7':
                        {
                            int v = n - '0';
                            int digits = 1;
                            while (digits < 3 && i < s.Length && s[i] is >= '0' and <= '7')
                            {
                                v = v * 8 + (s[i] - '0');
                                i++;
                                digits++;
                            }
                            sb.Append((char)v);
                            break;
                        }
                    default: sb.Append(n); break; // \" \\ \' \?
                }
                continue;
            }
            sb.Append(c);
            i++;
        }
        throw Error(lineNo, "字符串缺少右引号");
    }

    sealed class PoEntry
    {
        public StringBuilder? Context;
        public StringBuilder? Msgid;
        public StringBuilder? MsgidPlural;
        public readonly List<StringBuilder> Msgstr = new();
        public bool HasMsgstr;
        public bool IsPlural;
        public bool Fuzzy;
        public bool Obsolete;

        public bool HasMsgid => Msgid is not null;
    }
}

/// <summary>
/// GNU gettext .po 格式的翻译来源，每种文化一个文件（默认文件名 <c>{culture}.po</c>，<c>zh_CN.po</c> 形式同样可识别）。
/// <code>
/// manager.AddSource(PoLocalizationSource.FromDirectory("po"));                      // po/de.po、po/zh_CN.po
/// manager.AddSource(PoLocalizationSource.FromDirectory("locale", "{culture}/LC_MESSAGES/app.po"));
/// </code>
/// </summary>
public sealed class PoLocalizationSource : StreamLocalizationSource
{
    /// <summary>以任意内容提供者创建。</summary>
    public PoLocalizationSource(LocalizationContentProvider content, PoLocalizationOptions? options = null, bool ownsContent = true)
        : base(content, ownsContent)
    {
        Options = options ?? PoLocalizationOptions.Default;
    }

    /// <summary>解析选项。</summary>
    public PoLocalizationOptions Options { get; }

    /// <summary>从目录加载（<paramref name="watch"/> 为 true 时文件变化自动热重载）。</summary>
    public static PoLocalizationSource FromDirectory(string directory, string fileNamePattern = "{culture}.po", bool watch = false, PoLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromDirectory(directory, fileNamePattern, watch), options) { Name = "po:" + directory };

    /// <summary>从程序集嵌入资源加载（资源名模式如 <c>"MyApp.po.{culture}.po"</c>）。</summary>
    public static PoLocalizationSource FromEmbeddedResources(Assembly assembly, string resourceNamePattern, PoLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromEmbeddedResources(assembly, resourceNamePattern), options) { Name = "po:" + resourceNamePattern };

    /// <summary>从内存字符串加载（文化名称 → .po 文本）。</summary>
    public static PoLocalizationSource FromStrings(IEnumerable<KeyValuePair<string, string>> poByCulture, PoLocalizationOptions? options = null) =>
        new(LocalizationContentProvider.FromStrings(poByCulture), options);

    /// <summary>从单个文化的 .po 文本加载。</summary>
    public static PoLocalizationSource FromString(string culture, string po, PoLocalizationOptions? options = null) =>
        FromStrings(new[] { new KeyValuePair<string, string>(culture, po) }, options);

    /// <inheritdoc />
    protected override void Parse(Stream stream, CultureInfo culture, LocalizationCatalog catalog) =>
        PoLocalizationParser.Parse(stream, catalog, Options);
}
