using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AwAUI.Router;

/// <summary>路径段类型（匹配优先级由小到大：Static &gt; ConstrainedParam &gt; Param &gt; CatchAll）。</summary>
internal enum RouteSegmentKind : byte
{
    Static = 0,
    ConstrainedParam = 1,
    Param = 2,
    CatchAll = 3,
}

/// <summary>内置零反射参数约束类型。</summary>
internal enum RouteParamConstraint : byte
{
    None = 0,
    Int32,
    Int64,
    Guid,
    Bool,
    Double,
    Decimal,
    Alpha,
    NonEmpty,
}

internal readonly struct RouteSegment
{
    public RouteSegment(RouteSegmentKind kind, string text, RouteParamConstraint constraint = RouteParamConstraint.None)
    {
        Kind = kind;
        Text = text;
        Constraint = constraint;
    }

    public RouteSegmentKind Kind { get; }

    /// <summary>静态段为字面量；动态段与通配段为参数名。</summary>
    public string Text { get; }

    public RouteParamConstraint Constraint { get; }

    public bool MatchesConstraint(ReadOnlySpan<char> raw) => Constraint switch
    {
        RouteParamConstraint.None => true,
        RouteParamConstraint.Int32 => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        RouteParamConstraint.Int64 => long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
        RouteParamConstraint.Guid => System.Guid.TryParse(raw, out _),
        RouteParamConstraint.Bool => bool.TryParse(raw, out _),
        RouteParamConstraint.Double => double.TryParse(raw, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out _),
        RouteParamConstraint.Decimal => decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out _),
        RouteParamConstraint.Alpha => IsAllLetters(raw),
        RouteParamConstraint.NonEmpty => !raw.IsEmpty,
        _ => true,
    };

    static bool IsAllLetters(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty) return false;
        for (int i = 0; i < span.Length; i++)
            if (!char.IsLetter(span[i])) return false;
        return true;
    }
}

/// <summary>
/// 已编译的路径模板，同时兼容两种动态参数语法：
/// <list type="bullet">
/// <item><c>go_router</c> / Express 风格：<c>/users/:id</c>、<c>/users/:id(int)</c>、<c>/docs/*slug</c></item>
/// <item>ASP.NET / Blazor 风格：<c>/users/{id}</c>、<c>/users/{id:int}</c>、<c>/docs/{*slug}</c>、<c>/docs/{**slug}</c></item>
/// </list>
/// </summary>
public sealed class RoutePattern
{
    readonly RouteSegment[] _segments;

    RoutePattern(string template, RouteSegment[] segments)
    {
        Template = template;
        _segments = segments;
    }

    /// <summary>规范化后的模板文本（以 <c>/</c> 开头）。</summary>
    public string Template { get; }

    internal RouteSegment[] Segments => _segments;

    /// <summary>是否包含通配捕获段。</summary>
    public bool HasCatchAll => _segments.Length > 0 && _segments[_segments.Length - 1].Kind == RouteSegmentKind.CatchAll;

    /// <summary>解析路径模板字符串。</summary>
    public static RoutePattern Parse(string template)
    {
        if (template is null) throw new ArgumentNullException(nameof(template));
        string normalized = RouteLocation.NormalizePath(template);
        if (normalized == "/") return new RoutePattern("/", Array.Empty<RouteSegment>());

        string[] parts = normalized.Substring(1).Split('/');
        var segments = new RouteSegment[parts.Length];
        var seenParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < parts.Length; i++)
        {
            string raw = parts[i];
            var seg = ParseSegment(raw, i == parts.Length - 1, template);
            if (seg.Kind != RouteSegmentKind.Static && !seenParams.Add(seg.Text))
                throw new ArgumentException($"Route template '{template}' defines duplicate parameter '{seg.Text}'.", nameof(template));
            segments[i] = seg;
        }

        return new RoutePattern(normalized, segments);
    }

    /// <summary>使用路径参数和可选查询参数反向生成完整 URL。</summary>
    public string Format(
        IReadOnlyDictionary<string, object?>? pathParams = null,
        IReadOnlyDictionary<string, object?>? queryParams = null,
        string? fragment = null)
    {
        if (_segments.Length == 0)
            return RouteLocation.AppendQuery("/", queryParams, fragment);

        var sb = new StringBuilder();
        for (int i = 0; i < _segments.Length; i++)
        {
            var seg = _segments[i];
            if (seg.Kind == RouteSegmentKind.Static)
            {
                sb.Append('/');
                sb.Append(seg.Text);
                continue;
            }

            if (pathParams is null || !TryLookupCaseInsensitive(pathParams, seg.Text, out var rawVal) || rawVal is null)
            {
                if (seg.Kind == RouteSegmentKind.CatchAll) continue;
                throw new ArgumentException($"Missing required route parameter '{seg.Text}' for template '{Template}'.", nameof(pathParams));
            }

            string text = Convert.ToString(rawVal, CultureInfo.InvariantCulture) ?? "";
            if (seg.Kind == RouteSegmentKind.ConstrainedParam && !seg.MatchesConstraint(text.AsSpan()))
                throw new ArgumentException($"Parameter '{seg.Text}' value '{text}' does not satisfy constraint '{seg.Constraint}' in template '{Template}'.", nameof(pathParams));

            if (seg.Kind == RouteSegmentKind.CatchAll)
            {
                string trimmed = text.Trim('/');
                if (trimmed.Length > 0)
                {
                    foreach (var part in trimmed.Split('/'))
                    {
                        sb.Append('/');
                        sb.Append(Uri.EscapeDataString(part));
                    }
                }
            }
            else
            {
                sb.Append('/');
                sb.Append(Uri.EscapeDataString(text));
            }
        }

        string path = sb.Length == 0 ? "/" : sb.ToString();
        return RouteLocation.AppendQuery(path, queryParams, fragment);
    }

    static bool TryLookupCaseInsensitive(IReadOnlyDictionary<string, object?> dict, string key, out object? value)
    {
        if (dict.TryGetValue(key, out value)) return true;
        foreach (var kv in dict)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = null;
        return false;
    }

    static RouteSegment ParseSegment(string raw, bool isLast, string fullTemplate)
    {
        // 1. ASP.NET / Blazor 风格：{id}、{id:int}、{*slug}、{**slug}
        if (raw.Length >= 2 && raw[0] == '{' && raw[raw.Length - 1] == '}')
        {
            string inner = raw.Substring(1, raw.Length - 2).Trim();
            if (inner.Length == 0)
                throw new ArgumentException($"Empty parameter segment '{{}}' in route template '{fullTemplate}'.", nameof(fullTemplate));

            if (inner[0] == '*')
            {
                if (!isLast)
                    throw new ArgumentException($"Catch-all segment '{raw}' must be the last segment in route template '{fullTemplate}'.", nameof(fullTemplate));
                string name = inner.TrimStart('*').Trim();
                ValidateParamName(name, raw, fullTemplate);
                return new RouteSegment(RouteSegmentKind.CatchAll, name);
            }

            int colon = inner.IndexOf(':');
            if (colon >= 0)
            {
                string name = inner.Substring(0, colon).Trim();
                string constraintName = inner.Substring(colon + 1).Trim();
                ValidateParamName(name, raw, fullTemplate);
                var constraint = ParseConstraint(constraintName, raw, fullTemplate);
                return new RouteSegment(RouteSegmentKind.ConstrainedParam, name, constraint);
            }

            ValidateParamName(inner, raw, fullTemplate);
            return new RouteSegment(RouteSegmentKind.Param, inner);
        }

        // 2. go_router / Express 风格：:id、:id(int)
        if (raw.Length >= 2 && raw[0] == ':')
        {
            string inner = raw.Substring(1);
            int openParen = inner.IndexOf('(');
            if (openParen >= 0)
            {
                if (inner[inner.Length - 1] != ')')
                    throw new ArgumentException($"Unclosed constraint parenthesis in segment '{raw}' of route template '{fullTemplate}'.", nameof(fullTemplate));
                string name = inner.Substring(0, openParen).Trim();
                string constraintName = inner.Substring(openParen + 1, inner.Length - openParen - 2).Trim();
                ValidateParamName(name, raw, fullTemplate);
                var constraint = ParseConstraint(constraintName, raw, fullTemplate);
                return new RouteSegment(RouteSegmentKind.ConstrainedParam, name, constraint);
            }

            ValidateParamName(inner, raw, fullTemplate);
            return new RouteSegment(RouteSegmentKind.Param, inner);
        }

        // 3. 通配符风格：*slug、*、**slug
        if (raw.Length >= 1 && raw[0] == '*')
        {
            if (!isLast)
                throw new ArgumentException($"Catch-all segment '{raw}' must be the last segment in route template '{fullTemplate}'.", nameof(fullTemplate));
            string name = raw.TrimStart('*').Trim();
            if (name.Length == 0) name = "catchAll";
            else ValidateParamName(name, raw, fullTemplate);
            return new RouteSegment(RouteSegmentKind.CatchAll, name);
        }

        // 不完整的大括号直接报错，避免静默误当静态段
        if (raw.IndexOf('{') >= 0 || raw.IndexOf('}') >= 0)
            throw new ArgumentException($"Invalid braces in segment '{raw}' of route template '{fullTemplate}'.", nameof(fullTemplate));

        return new RouteSegment(RouteSegmentKind.Static, raw);
    }

    static void ValidateParamName(string name, string rawSegment, string fullTemplate)
    {
        if (name.Length == 0)
            throw new ArgumentException($"Parameter name cannot be empty in segment '{rawSegment}' of route template '{fullTemplate}'.", nameof(fullTemplate));
        if (!(char.IsLetter(name[0]) || name[0] == '_'))
            throw new ArgumentException($"Invalid parameter name '{name}' in segment '{rawSegment}' of route template '{fullTemplate}'.", nameof(fullTemplate));
        for (int i = 1; i < name.Length; i++)
        {
            char c = name[i];
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                throw new ArgumentException($"Invalid character '{c}' in parameter name '{name}' of route template '{fullTemplate}'.", nameof(fullTemplate));
        }
    }

    static RouteParamConstraint ParseConstraint(string constraint, string rawSegment, string fullTemplate)
    {
        if (constraint.Length == 0)
            throw new ArgumentException($"Empty constraint in segment '{rawSegment}' of route template '{fullTemplate}'.", nameof(fullTemplate));
        return constraint.ToLowerInvariant() switch
        {
            "int" or "int32" => RouteParamConstraint.Int32,
            "long" or "int64" => RouteParamConstraint.Int64,
            "guid" => RouteParamConstraint.Guid,
            "bool" => RouteParamConstraint.Bool,
            "double" or "float" => RouteParamConstraint.Double,
            "decimal" => RouteParamConstraint.Decimal,
            "alpha" => RouteParamConstraint.Alpha,
            "nonempty" or "string" => RouteParamConstraint.NonEmpty,
            _ => throw new ArgumentException($"Unknown parameter constraint '{constraint}' in segment '{rawSegment}' of route template '{fullTemplate}'.", nameof(fullTemplate)),
        };
    }

    /// <inheritdoc />
    public override string ToString() => Template;
}
