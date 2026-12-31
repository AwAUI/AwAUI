using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AwAUI.Cli;

/// <summary>模板配置（<c>template.json</c>）中的一个符号定义。</summary>
public sealed class TemplateSymbol
{
    internal TemplateSymbol(
        string name,
        string type,
        string? dataType,
        string? defaultValue,
        string? replaces,
        string? expression,
        string? generator,
        string? casingSource,
        bool toLower,
        IReadOnlyList<string> choices,
        IReadOnlyList<(string Condition, string Value)> switchCases)
    {
        Name = name;
        Type = type;
        DataType = dataType;
        DefaultValue = defaultValue;
        Replaces = replaces;
        Expression = expression;
        Generator = generator;
        CasingSource = casingSource;
        ToLower = toLower;
        Choices = choices;
        SwitchCases = switchCases;
    }

    public string Name { get; }
    public string Type { get; }
    public string? DataType { get; }
    public string? DefaultValue { get; }
    public string? Replaces { get; }
    public string? Expression { get; }
    public string? Generator { get; }
    public string? CasingSource { get; }
    public bool ToLower { get; }
    public IReadOnlyList<string> Choices { get; }
    public IReadOnlyList<(string Condition, string Value)> SwitchCases { get; }
}

/// <summary><c>template.json</c> 中 <c>sources[].modifiers[]</c> 的条件排除规则。</summary>
public sealed class TemplateSourceModifier
{
    internal TemplateSourceModifier(string condition, IReadOnlyList<string> excludes)
    {
        Condition = condition;
        Excludes = excludes;
    }

    public string Condition { get; }
    public IReadOnlyList<string> Excludes { get; }
}

/// <summary>
/// 与 <c>dotnet new</c>（Microsoft.TemplateEngine）兼容的轻量模板求值器：
/// 解析符号、求值条件表达式、应用 <c>sources.modifiers</c> 排除规则并处理 <c>//#if</c> / <c>&lt;!--#if</c> / <c>/*#if</c> 条件块。
/// </summary>
internal static class TemplateProcessor
{
    /// <summary>
    /// 模板中 AwAUI 包版本的占位符。<c>awaui new</c> 替换为 <see cref="CliApplication.PackageVersion"/>；
    /// <c>dotnet new</c> 模板包在打包时由 <c>AwAUI.Templates.csproj</c> 替换为 <c>$(Version)</c>。
    /// </summary>
    internal const string VersionToken = "__AWAUI_VERSION__";

    /// <summary>
    /// 模板中推荐组件库 AwA.Arc（<c>AwAUI.Arc</c>）版本的占位符。<c>awaui new</c> 替换为
    /// <see cref="CliApplication.ArcPackageVersion"/>；<c>dotnet new</c> 模板包在打包时由 <c>AwAUI.Templates.csproj</c>
    /// 替换为根目录 <c>Directory.Build.props</c> 中的 <c>$(AwAUIArcVersion)</c>。
    /// </summary>
    internal const string ArcVersionToken = "__AWAUI_ARC_VERSION__";

    /// <summary>
    /// 模板中 <c>NetWasm.Sdk</c> 版本的占位符。<c>awaui new</c> 替换为 <see cref="CliApplication.NetWasmSdkVersion"/>；
    /// <c>dotnet new</c> 模板包在打包时由 <c>AwAUI.Templates.csproj</c> 替换为根目录 <c>$(NetWasmSdkVersion)</c>。
    /// </summary>
    internal const string NetWasmSdkVersionToken = "__AWAUI_NETWASM_SDK_VERSION__";

    internal static (List<TemplateSymbol> Symbols, List<TemplateSourceModifier> Modifiers, string? Description, string TemplateType) ReadMetadata(string configPath)
    {
        var symbols = new List<TemplateSymbol>();
        var modifiers = new List<TemplateSourceModifier>();
        string? description = null;
        string templateType = "project";

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(configPath));
        JsonElement root = doc.RootElement;

        if (root.TryGetProperty("description", out JsonElement descEl) && descEl.ValueKind == JsonValueKind.String)
            description = descEl.GetString();

        if (root.TryGetProperty("tags", out JsonElement tagsEl) && tagsEl.ValueKind == JsonValueKind.Object)
        {
            if (GetString(tagsEl, "type") is { Length: > 0 } parsedType)
                templateType = parsedType;
        }

        if (root.TryGetProperty("symbols", out JsonElement symbolsEl) && symbolsEl.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty prop in symbolsEl.EnumerateObject())
            {
                if (prop.Value.ValueKind != JsonValueKind.Object) continue;
                JsonElement s = prop.Value;
                string type = GetString(s, "type") ?? "parameter";
                string? dataType = GetString(s, "datatype");
                string? defaultValue = GetScalarString(s, "defaultValue");
                string? replaces = GetString(s, "replaces");
                string? valueExpr = GetScalarString(s, "value");
                string? generator = GetString(s, "generator");

                var choices = new List<string>();
                if (s.TryGetProperty("choices", out JsonElement choicesEl) && choicesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement ch in choicesEl.EnumerateArray())
                    {
                        if (ch.ValueKind == JsonValueKind.Object && GetString(ch, "choice") is { Length: > 0 } c)
                            choices.Add(c);
                    }
                }

                string? casingSource = null;
                bool toLower = false;
                var switchCases = new List<(string Condition, string Value)>();
                if (s.TryGetProperty("parameters", out JsonElement paramsEl) && paramsEl.ValueKind == JsonValueKind.Object)
                {
                    casingSource = GetString(paramsEl, "source");
                    if (paramsEl.TryGetProperty("toLower", out JsonElement tl) && tl.ValueKind == JsonValueKind.True)
                        toLower = true;
                    if (paramsEl.TryGetProperty("cases", out JsonElement casesEl) && casesEl.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement item in casesEl.EnumerateArray())
                        {
                            if (item.ValueKind != JsonValueKind.Object) continue;
                            string cond = GetString(item, "condition") ?? "";
                            string val = GetScalarString(item, "value") ?? "";
                            switchCases.Add((cond, val));
                        }
                    }
                }

                symbols.Add(new TemplateSymbol(
                    prop.Name, type, dataType, defaultValue, replaces, valueExpr,
                    generator, casingSource, toLower, choices, switchCases));
            }
        }

        if (root.TryGetProperty("sources", out JsonElement sourcesEl) && sourcesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement src in sourcesEl.EnumerateArray())
            {
                if (src.ValueKind != JsonValueKind.Object) continue;
                if (!src.TryGetProperty("modifiers", out JsonElement modsEl) || modsEl.ValueKind != JsonValueKind.Array) continue;
                foreach (JsonElement mod in modsEl.EnumerateArray())
                {
                    if (mod.ValueKind != JsonValueKind.Object) continue;
                    string? cond = GetString(mod, "condition");
                    if (string.IsNullOrWhiteSpace(cond)) continue;
                    var excludes = new List<string>();
                    if (mod.TryGetProperty("exclude", out JsonElement exEl))
                    {
                        if (exEl.ValueKind == JsonValueKind.String && exEl.GetString() is { Length: > 0 } one)
                            excludes.Add(one);
                        else if (exEl.ValueKind == JsonValueKind.Array)
                        {
                            foreach (JsonElement exItem in exEl.EnumerateArray())
                                if (exItem.ValueKind == JsonValueKind.String && exItem.GetString() is { Length: > 0 } s)
                                    excludes.Add(s);
                        }
                    }
                    if (excludes.Count > 0)
                        modifiers.Add(new TemplateSourceModifier(cond, excludes));
                }
            }
        }

        return (symbols, modifiers, description, templateType);
    }

    internal static Dictionary<string, string> ResolveSymbols(
        ProjectTemplate template,
        string projectName,
        IReadOnlyDictionary<string, string>? overrides)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = projectName,
            [template.SourceName] = projectName,
        };

        // 1. 参数默认值 + CLI 覆盖
        foreach (TemplateSymbol sym in template.Symbols)
        {
            if (!string.Equals(sym.Type, "parameter", StringComparison.OrdinalIgnoreCase)) continue;
            string? val = null;
            if (overrides is not null && overrides.TryGetValue(sym.Name, out string? ov))
                val = ov;
            else
                val = sym.DefaultValue;

            if (val is not null)
                values[sym.Name] = NormalizeValue(sym, val);
        }

        // 2. 生成符号（casing 等）
        foreach (TemplateSymbol sym in template.Symbols)
        {
            if (!string.Equals(sym.Type, "generated", StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(sym.Generator, "casing", StringComparison.OrdinalIgnoreCase) && sym.CasingSource is not null)
            {
                string src = values.TryGetValue(sym.CasingSource, out string? v) ? v : projectName;
                values[sym.Name] = sym.ToLower ? src.ToLowerInvariant() : src.ToUpperInvariant();
            }
        }

        // 3. computed 与 switch 符号（做两轮，允许 computed 依赖另一个 computed）
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (TemplateSymbol sym in template.Symbols)
            {
                if (string.Equals(sym.Type, "computed", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(sym.Expression))
                {
                    bool result = EvaluateCondition(sym.Expression, values);
                    values[sym.Name] = result ? "true" : "false";
                }
                else if (string.Equals(sym.Type, "generated", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(sym.Generator, "switch", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var (cond, val) in sym.SwitchCases)
                    {
                        if (string.IsNullOrWhiteSpace(cond) || EvaluateCondition(cond, values))
                        {
                            values[sym.Name] = val;
                            break;
                        }
                    }
                }
            }
        }

        // 对包含 {lowerName} 或内置占位符的默认字符串参数（如 BundleId）做展开
        if (values.TryGetValue("BundleId", out string? bundleId) && bundleId.Contains(template.SourceName.ToLowerInvariant(), StringComparison.Ordinal))
        {
            // 若用户未显式覆盖 BundleId 且默认值含模板小写名，则自动替换为新项目小写名
            bool userProvided = overrides is not null && overrides.ContainsKey("BundleId");
            if (!userProvided)
                values["BundleId"] = bundleId.Replace(template.SourceName.ToLowerInvariant(), projectName.ToLowerInvariant(), StringComparison.Ordinal);
        }

        return values;
    }

    internal static List<(string Token, string Replacement)> BuildReplacements(
        ProjectTemplate template,
        string projectName,
        IReadOnlyDictionary<string, string> resolvedSymbols)
    {
        var list = new List<(string Token, string Replacement)>();
        foreach (TemplateSymbol sym in template.Symbols)
        {
            if (string.IsNullOrEmpty(sym.Replaces)) continue;
            if (!resolvedSymbols.TryGetValue(sym.Name, out string? val)) continue;
            list.Add((sym.Replaces, val));
        }
        list.Add((template.SourceName, projectName));
        list.Add((VersionToken, CliApplication.PackageVersion));
        list.Add((ArcVersionToken, CliApplication.ArcPackageVersion));
        list.Add((NetWasmSdkVersionToken, CliApplication.NetWasmSdkVersion));
        list.Sort((a, b) => b.Token.Length.CompareTo(a.Token.Length));
        return list;
    }

    internal static bool ShouldExclude(
        ProjectTemplate template,
        string relativePath,
        IReadOnlyDictionary<string, string> symbols)
    {
        if (template.Modifiers.Count == 0) return false;
        string normalized = relativePath.Replace('\\', '/');
        foreach (TemplateSourceModifier mod in template.Modifiers)
        {
            if (!EvaluateCondition(mod.Condition, symbols)) continue;
            foreach (string pattern in mod.Excludes)
                if (MatchesGlob(normalized, pattern))
                    return true;
        }
        return false;
    }

    internal static string ProcessText(
        string content,
        IReadOnlyList<(string Token, string Replacement)> replacements,
        IReadOnlyDictionary<string, string> symbols)
    {
        string processed = ProcessDirectives(content, symbols);
        foreach (var (token, replacement) in replacements)
        {
            if (token.Length > 0 && !string.Equals(token, replacement, StringComparison.Ordinal))
                processed = processed.Replace(token, replacement, StringComparison.Ordinal);
        }
        return processed;
    }

    internal static string ProcessDirectives(string content, IReadOnlyDictionary<string, string> symbols)
    {
        if (!content.Contains("#if", StringComparison.Ordinal))
            return content;

        string newline = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        bool trailingNewline = content.EndsWith('\n');
        string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (trailingNewline && lines.Length > 0 && lines[^1].Length == 0)
            lines = lines[..^1];

        var output = new List<string>(lines.Length);
        var stack = new Stack<(bool ParentActive, bool BranchMatched, bool CurrentActive)>();

        bool IsActive() => stack.Count == 0 || stack.Peek().CurrentActive;

        foreach (string line in lines)
        {
            // dotnet new 的「暂停条件处理」标记（//-:cnd:noEmit … //+:cnd:noEmit），用来保留模板里的 #if DEBUG 等 C# 预处理指令。
            // 本处理器本来就不处理裸 #if，只需去掉标记行本身。
            if (IsConditionalProcessingMarker(line))
                continue;

            if (TryParseDirective(line, out string kind, out string? condition))
            {
                switch (kind)
                {
                    case "if":
                    {
                        bool parentActive = IsActive();
                        bool matched = parentActive && EvaluateCondition(condition ?? "", symbols);
                        stack.Push((parentActive, matched, matched));
                        break;
                    }
                    case "elseif":
                    {
                        if (stack.Count > 0)
                        {
                            var top = stack.Pop();
                            bool matched = top.ParentActive && !top.BranchMatched && EvaluateCondition(condition ?? "", symbols);
                            stack.Push((top.ParentActive, top.BranchMatched || matched, matched));
                        }
                        break;
                    }
                    case "else":
                    {
                        if (stack.Count > 0)
                        {
                            var top = stack.Pop();
                            bool active = top.ParentActive && !top.BranchMatched;
                            stack.Push((top.ParentActive, true, active));
                        }
                        break;
                    }
                    case "endif":
                    {
                        if (stack.Count > 0) stack.Pop();
                        break;
                    }
                }
                continue;
            }

            if (IsActive())
                output.Add(line);
        }

        string joined = string.Join(newline, output);
        return trailingNewline ? joined + newline : joined;
    }

    static bool IsConditionalProcessingMarker(string line)
    {
        string trimmed = line.Trim();
        return trimmed.StartsWith("//-:cnd", StringComparison.Ordinal) || trimmed.StartsWith("//+:cnd", StringComparison.Ordinal);
    }

    static bool TryParseDirective(string line, out string kind, out string? condition)
    {
        kind = "";
        condition = null;
        string trimmed = line.Trim();

        string? body = null;
        if (trimmed.StartsWith("//#", StringComparison.Ordinal))
            body = trimmed[3..].Trim();
        else if (trimmed.StartsWith("<!--#", StringComparison.Ordinal))
        {
            body = trimmed[5..].Trim();
            if (body.EndsWith("-->", StringComparison.Ordinal))
                body = body[..^3].Trim();
        }
        else if (trimmed.StartsWith("/*#", StringComparison.Ordinal))
        {
            body = trimmed[3..].Trim();
            if (body.EndsWith("*/", StringComparison.Ordinal))
                body = body[..^2].Trim();
        }

        if (body is null) return false;

        if (body.StartsWith("elseif", StringComparison.OrdinalIgnoreCase) && (body.Length == 6 || !char.IsLetterOrDigit(body[6])))
        {
            kind = "elseif";
            condition = body[6..].Trim();
            return true;
        }
        if (body.StartsWith("if", StringComparison.OrdinalIgnoreCase) && (body.Length == 2 || !char.IsLetterOrDigit(body[2])))
        {
            kind = "if";
            condition = body[2..].Trim();
            return true;
        }
        if (string.Equals(body, "else", StringComparison.OrdinalIgnoreCase))
        {
            kind = "else";
            return true;
        }
        if (string.Equals(body, "endif", StringComparison.OrdinalIgnoreCase))
        {
            kind = "endif";
            return true;
        }
        return false;
    }

    internal static bool EvaluateCondition(string expression, IReadOnlyDictionary<string, string> symbols)
    {
        if (string.IsNullOrWhiteSpace(expression)) return false;
        var parser = new ConditionParser(expression, symbols);
        return parser.ParseOr();
    }

    static bool MatchesGlob(string path, string pattern)
    {
        string p = pattern.Replace('\\', '/').TrimStart('/');
        if (p.EndsWith("/**", StringComparison.Ordinal))
        {
            string prefix = p[..^3];
            return path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)
                || string.Equals(path, prefix, StringComparison.OrdinalIgnoreCase);
        }
        if (p.StartsWith("**/", StringComparison.Ordinal))
        {
            string suffix = p[3..];
            if (suffix.EndsWith("/**", StringComparison.Ordinal))
            {
                string mid = suffix[..^3];
                return path.Contains("/" + mid + "/", StringComparison.OrdinalIgnoreCase)
                    || path.StartsWith(mid + "/", StringComparison.OrdinalIgnoreCase);
            }
            return string.Equals(path, suffix, StringComparison.OrdinalIgnoreCase)
                || path.EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase)
                || WildcardMatch(Path.GetFileName(path), suffix);
        }
        return WildcardMatch(path, p);
    }

    static bool WildcardMatch(string text, string pattern)
    {
        int ti = 0, pi = 0, star = -1, match = 0;
        while (ti < text.Length)
        {
            if (pi < pattern.Length && (pattern[pi] == '?' || char.ToLowerInvariant(pattern[pi]) == char.ToLowerInvariant(text[ti])))
            {
                ti++;
                pi++;
            }
            else if (pi < pattern.Length && pattern[pi] == '*')
            {
                star = pi++;
                match = ti;
            }
            else if (star != -1)
            {
                pi = star + 1;
                ti = ++match;
            }
            else
            {
                return false;
            }
        }
        while (pi < pattern.Length && pattern[pi] == '*') pi++;
        return pi == pattern.Length;
    }

    static string NormalizeValue(TemplateSymbol sym, string value)
    {
        if (string.Equals(sym.DataType, "bool", StringComparison.OrdinalIgnoreCase))
            return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ? "true" : "false";
        return value;
    }

    static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    static string? GetScalarString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out JsonElement el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    ref struct ConditionParser
    {
        readonly string _text;
        readonly IReadOnlyDictionary<string, string> _symbols;
        int _pos;

        public ConditionParser(string text, IReadOnlyDictionary<string, string> symbols)
        {
            _text = text;
            _symbols = symbols;
            _pos = 0;
        }

        public bool ParseOr()
        {
            bool left = ParseAnd();
            while (true)
            {
                SkipWs();
                if (Match("||"))
                {
                    bool right = ParseAnd();
                    left = left || right;
                }
                else return left;
            }
        }

        bool ParseAnd()
        {
            bool left = ParseUnary();
            while (true)
            {
                SkipWs();
                if (Match("&&"))
                {
                    bool right = ParseUnary();
                    left = left && right;
                }
                else return left;
            }
        }

        bool ParseUnary()
        {
            SkipWs();
            if (Match("!")) return !ParseUnary();
            if (Match("("))
            {
                bool inner = ParseOr();
                SkipWs();
                Match(")");
                return inner;
            }
            return ParseComparison();
        }

        bool ParseComparison()
        {
            string left = ReadAtom(out bool isLiteral);
            SkipWs();
            if (Match("=="))
            {
                string right = ReadAtom(out bool rightLit);
                return string.Equals(ResolveAtom(left, isLiteral), ResolveAtom(right, rightLit), StringComparison.OrdinalIgnoreCase);
            }
            if (Match("!="))
            {
                string right = ReadAtom(out bool rightLit);
                return !string.Equals(ResolveAtom(left, isLiteral), ResolveAtom(right, rightLit), StringComparison.OrdinalIgnoreCase);
            }
            string resolved = ResolveAtom(left, isLiteral);
            return string.Equals(resolved, "true", StringComparison.OrdinalIgnoreCase);
        }

        string ResolveAtom(string atom, bool isLiteral)
        {
            if (isLiteral) return atom;
            if (string.Equals(atom, "true", StringComparison.OrdinalIgnoreCase)) return "true";
            if (string.Equals(atom, "false", StringComparison.OrdinalIgnoreCase)) return "false";
            return _symbols.TryGetValue(atom, out string? v) ? v : "";
        }

        string ReadAtom(out bool isLiteral)
        {
            SkipWs();
            if (_pos < _text.Length && (_text[_pos] == '\'' || _text[_pos] == '"'))
            {
                isLiteral = true;
                char quote = _text[_pos++];
                int start = _pos;
                while (_pos < _text.Length && _text[_pos] != quote) _pos++;
                string val = _text[start.._pos];
                if (_pos < _text.Length) _pos++;
                return val;
            }
            isLiteral = false;
            int idStart = _pos;
            while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] is '_' or '-' or '.'))
                _pos++;
            return _text[idStart.._pos];
        }

        void SkipWs()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
        }

        bool Match(string token)
        {
            if (_pos + token.Length <= _text.Length && _text.AsSpan(_pos, token.Length).SequenceEqual(token.AsSpan()))
            {
                _pos += token.Length;
                return true;
            }
            return false;
        }
    }
}
