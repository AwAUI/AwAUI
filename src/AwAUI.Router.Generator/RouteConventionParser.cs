using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AwAUI.Router.Generator;

internal enum RouteCaseStyle : byte
{
    Kebab = 0,
    Lower = 1,
    Preserve = 2,
}

internal enum RouteFileRole : byte
{
    Page = 0,
    Index = 1,
    Layout = 2,
    NotFound = 3,
    Loading = 4,
    Error = 5,
    Ignored = 6,
}

internal sealed class RouteAttributeInfo
{
    public List<string> ExplicitRoutes { get; } = new();
    public string? RouteName { get; set; }
    public string? MetaTitle { get; set; }
    public string? MetaIcon { get; set; }
    public bool? MetaRequiresAuth { get; set; }
    public List<(string Key, string CSharpLiteral)> MetaEntries { get; } = new();
    public string? RedirectTarget { get; set; }
    public bool RedirectPermanent { get; set; }
    public int Order { get; set; }
    public bool Ignore { get; set; }

    public void MergeFrom(RouteAttributeInfo other)
    {
        for (int i = 0; i < other.ExplicitRoutes.Count; i++)
            if (!ExplicitRoutes.Contains(other.ExplicitRoutes[i]))
                ExplicitRoutes.Add(other.ExplicitRoutes[i]);
        if (other.RouteName is not null) RouteName = other.RouteName;
        if (other.MetaTitle is not null) MetaTitle = other.MetaTitle;
        if (other.MetaIcon is not null) MetaIcon = other.MetaIcon;
        if (other.MetaRequiresAuth.HasValue) MetaRequiresAuth = other.MetaRequiresAuth;
        for (int i = 0; i < other.MetaEntries.Count; i++)
            MetaEntries.Add(other.MetaEntries[i]);
        if (other.RedirectTarget is not null)
        {
            RedirectTarget = other.RedirectTarget;
            RedirectPermanent = other.RedirectPermanent;
        }
        if (other.Order != 0) Order = other.Order;
        if (other.Ignore) Ignore = true;
    }
}

internal sealed class DiscoveredRouteItem
{
    public DiscoveredRouteItem(
        string fullTypeName,
        string filePath,
        string relativeToRoutesDir,
        string className,
        bool isMarkup,
        bool hasParameterlessCtor,
        RouteAttributeInfo attributes)
    {
        FullTypeName = fullTypeName;
        FilePath = filePath;
        RelativeToRoutesDir = relativeToRoutesDir;
        ClassName = className;
        IsMarkup = isMarkup;
        HasParameterlessCtor = hasParameterlessCtor;
        Attributes = attributes;
    }

    public string FullTypeName { get; }
    public string FilePath { get; }
    public string RelativeToRoutesDir { get; }
    public string ClassName { get; }
    public bool IsMarkup { get; }
    public bool HasParameterlessCtor { get; set; }
    public RouteAttributeInfo Attributes { get; }
}

internal static class RouteConventionParser
{
    public static RouteFileRole ClassifyFileName(string stem)
    {
        if (string.Equals(stem, "_Imports", StringComparison.OrdinalIgnoreCase)) return RouteFileRole.Ignored;
        if (string.Equals(stem, "_Layout", StringComparison.OrdinalIgnoreCase)) return RouteFileRole.Layout;
        if (string.Equals(stem, "_NotFound", StringComparison.OrdinalIgnoreCase)
            || string.Equals(stem, "_404", StringComparison.OrdinalIgnoreCase)) return RouteFileRole.NotFound;
        if (string.Equals(stem, "_Loading", StringComparison.OrdinalIgnoreCase)) return RouteFileRole.Loading;
        if (string.Equals(stem, "_Error", StringComparison.OrdinalIgnoreCase)) return RouteFileRole.Error;
        if (string.Equals(stem, "Index", StringComparison.OrdinalIgnoreCase)) return RouteFileRole.Index;
        return RouteFileRole.Page;
    }

    /// <summary>
    /// 判断目录名是否为路由分组（前后由下划线包裹，例如 <c>_Tabs_</c>、<c>_Auth_</c>）：
    /// 仅用于局部布局嵌套，不产生 URL 路径段。
    /// </summary>
    public static bool IsRouteGroupFolder(string folderName) =>
        folderName.Length >= 3
        && folderName[0] == '_'
        && folderName[folderName.Length - 1] == '_'
        && folderName[1] != '_';

    /// <summary>
    /// 将符合 C# 合法命名规范的文件名/目录名映射为路由 URL 段：
    /// <list type="bullet">
    /// <item><c>_Tabs_</c>（路由分组目录）→ null（不产生 URL 段）</item>
    /// <item><c>__Slug</c>（双前导下划线）→ <c>*slug</c>（通配捕获）</item>
    /// <item><c>_Id</c> / <c>_UserId</c>（单前导下划线）→ <c>:id</c> / <c>:userId</c>（动态参数）</item>
    /// <item><c>UserProfile</c> → 按 <paramref name="caseStyle"/> 转换（默认 <c>user-profile</c>）</item>
    /// </list>
    /// </summary>
    public static string? MapSegment(string name, RouteCaseStyle caseStyle, bool isDirectory)
    {
        if (string.IsNullOrEmpty(name)) return null;
        if (isDirectory && IsRouteGroupFolder(name)) return null;

        // 通配捕获段：__Slug -> *slug, __404 -> *notFound
        if (name.Length >= 3 && name[0] == '_' && name[1] == '_' && name[name.Length - 1] != '_')
        {
            string raw = name.Substring(2);
            string paramName = ToCamelCaseParam(raw, fallback: "catchAll");
            return "*" + paramName;
        }

        // 动态参数段：_Id -> :id, _UserId -> :userId
        if (name.Length >= 2 && name[0] == '_' && name[name.Length - 1] != '_')
        {
            string raw = name.Substring(1);
            string paramName = ToCamelCaseParam(raw, fallback: "id");
            return ":" + paramName;
        }

        return FormatStaticSegment(name, caseStyle);
    }

    static string ToCamelCaseParam(string raw, string fallback)
    {
        if (string.IsNullOrEmpty(raw)) return fallback;
        // 如果以数字开头（如 __404），转为合法参数名
        if (char.IsDigit(raw[0]))
            return string.Equals(raw, "404", StringComparison.Ordinal) ? "notFound" : "p" + raw;
        if (raw.Length == 1) return raw.ToLowerInvariant();
        return char.ToLowerInvariant(raw[0]) + raw.Substring(1);
    }

    public static string FormatStaticSegment(string name, RouteCaseStyle caseStyle)
    {
        switch (caseStyle)
        {
            case RouteCaseStyle.Preserve:
                return name;
            case RouteCaseStyle.Lower:
                return name.ToLowerInvariant();
            default:
            {
                var sb = new StringBuilder(name.Length + 4);
                for (int i = 0; i < name.Length; i++)
                {
                    char c = name[i];
                    if (c == '_')
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != '-') sb.Append('-');
                        continue;
                    }
                    if (char.IsUpper(c))
                    {
                        if (i > 0 && sb.Length > 0 && sb[sb.Length - 1] != '-')
                        {
                            char prev = name[i - 1];
                            bool prevLowerOrDigit = char.IsLower(prev) || char.IsDigit(prev);
                            bool nextLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                            if (prevLowerOrDigit || (char.IsUpper(prev) && nextLower))
                                sb.Append('-');
                        }
                        sb.Append(char.ToLowerInvariant(c));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                return sb.ToString();
            }
        }
    }

    public static string SanitizeNamespace(string ns)
    {
        var sb = new StringBuilder(ns.Length);
        foreach (var part in ns.Split('.'))
        {
            string seg = SanitizeIdentifier(part.Trim());
            if (seg.Length == 0) continue;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(seg);
        }
        return sb.ToString();
    }

    public static string SanitizeIdentifier(string s)
    {
        var sb = new StringBuilder(s.Length + 1);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            sb.Append(c == '_' || char.IsLetterOrDigit(c) ? c : '_');
        }
        if (sb.Length > 0 && char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }

    /// <summary>按与 AwAUI.Markup.Generator 一致的规则推导 .awaui 文件的命名空间与类名，并解析文件中的 @namespace 与 @attribute。</summary>
    public static (string FullTypeName, string ClassName, RouteAttributeInfo Attributes) ParseMarkupMetadata(
        string text,
        string relativeToProjectDir,
        string rootNamespace)
    {
        string normalized = relativeToProjectDir.Replace('\\', '/');
        string[] segs = normalized.Split('/');
        string file = segs[segs.Length - 1];
        string className = file.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase)
            ? file.Substring(0, file.Length - 6)
            : file;

        var nsBuilder = new StringBuilder(SanitizeNamespace(rootNamespace));
        for (int i = 0; i < segs.Length - 1; i++)
        {
            string seg = SanitizeIdentifier(segs[i]);
            if (seg.Length == 0) continue;
            if (nsBuilder.Length > 0) nsBuilder.Append('.');
            nsBuilder.Append(seg);
        }
        string ns = nsBuilder.Length > 0 ? nsBuilder.ToString() : "AwAUI.Generated";

        var attrs = new RouteAttributeInfo();
        var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith("@namespace ", StringComparison.Ordinal))
            {
                string explicitNs = line.Substring(11).Trim().TrimEnd(';').Trim();
                if (explicitNs.Length > 0) ns = explicitNs;
            }
            else if (line.StartsWith("@attribute ", StringComparison.Ordinal))
            {
                string attrText = line.Substring(11).Trim();
                ParseAttributeSnippet(attrText, attrs);
            }
        }

        string fullTypeName = ns.Length > 0 ? "global::" + ns + "." + className : "global::" + className;
        return (fullTypeName, className, attrs);
    }

    static void ParseAttributeSnippet(string attrText, RouteAttributeInfo target)
    {
        if (string.IsNullOrWhiteSpace(attrText)) return;
        string code = attrText + "\nclass __RouteProbe {}";
        var tree = CSharpSyntaxTree.ParseText(code);
        var root = tree.GetCompilationUnitRoot();
        var cls = root.Members.Count > 0 ? root.Members[0] as ClassDeclarationSyntax : null;
        if (cls is null) return;

        foreach (var list in cls.AttributeLists)
        {
            foreach (var attr in list.Attributes)
            {
                string name = ExtractSimpleAttributeName(attr.Name.ToString());
                var args = attr.ArgumentList?.Arguments ?? default;
                switch (name)
                {
                    case "Route":
                        if (args.Count > 0 && TryReadStringLiteral(args[0].Expression, out var tmpl))
                            target.ExplicitRoutes.Add(tmpl);
                        break;
                    case "RouteName":
                        if (args.Count > 0 && TryReadStringLiteral(args[0].Expression, out var rname))
                            target.RouteName = rname;
                        break;
                    case "RouteMeta":
                        foreach (var a in args)
                        {
                            string? prop = a.NameEquals?.Name.Identifier.ValueText;
                            if (string.Equals(prop, "Title", StringComparison.Ordinal) && TryReadStringLiteral(a.Expression, out var title))
                                target.MetaTitle = title;
                            else if (string.Equals(prop, "Icon", StringComparison.Ordinal) && TryReadStringLiteral(a.Expression, out var icon))
                                target.MetaIcon = icon;
                            else if (string.Equals(prop, "RequiresAuth", StringComparison.Ordinal) && TryReadBoolLiteral(a.Expression, out var req))
                                target.MetaRequiresAuth = req;
                        }
                        break;
                    case "RouteMetaEntry":
                        if (args.Count >= 2 && TryReadStringLiteral(args[0].Expression, out var key))
                        {
                            string literal = FormatExpressionAsLiteral(args[1].Expression);
                            target.MetaEntries.Add((key, literal));
                        }
                        break;
                    case "RouteRedirect":
                        if (args.Count > 0 && TryReadStringLiteral(args[0].Expression, out var redir))
                        {
                            target.RedirectTarget = redir;
                            for (int k = 1; k < args.Count; k++)
                            {
                                string? prop = args[k].NameEquals?.Name.Identifier.ValueText;
                                if (string.Equals(prop, "Permanent", StringComparison.Ordinal) && TryReadBoolLiteral(args[k].Expression, out var perm))
                                    target.RedirectPermanent = perm;
                            }
                        }
                        break;
                    case "RouteOrder":
                        if (args.Count > 0 && TryReadIntLiteral(args[0].Expression, out var order))
                            target.Order = order;
                        break;
                    case "RouteIgnore":
                        target.Ignore = true;
                        break;
                }
            }
        }
    }

    public static RouteAttributeInfo ReadSymbolAttributes(INamedTypeSymbol symbol)
    {
        var info = new RouteAttributeInfo();
        foreach (var ad in symbol.GetAttributes())
        {
            string? fullName = ad.AttributeClass?.ToDisplayString();
            if (fullName is null) continue;
            switch (fullName)
            {
                case "AwAUI.Router.RouteAttribute":
                    if (ad.ConstructorArguments.Length > 0 && ad.ConstructorArguments[0].Value is string tmpl)
                        info.ExplicitRoutes.Add(tmpl);
                    break;
                case "AwAUI.Router.RouteNameAttribute":
                    if (ad.ConstructorArguments.Length > 0 && ad.ConstructorArguments[0].Value is string rname)
                        info.RouteName = rname;
                    break;
                case "AwAUI.Router.RouteMetaAttribute":
                    foreach (var na in ad.NamedArguments)
                    {
                        if (na.Key == "Title" && na.Value.Value is string title) info.MetaTitle = title;
                        else if (na.Key == "Icon" && na.Value.Value is string icon) info.MetaIcon = icon;
                        else if (na.Key == "RequiresAuth" && na.Value.Value is bool req) info.MetaRequiresAuth = req;
                    }
                    break;
                case "AwAUI.Router.RouteMetaEntryAttribute":
                    if (ad.ConstructorArguments.Length >= 2 && ad.ConstructorArguments[0].Value is string key)
                        info.MetaEntries.Add((key, FormatTypedConstant(ad.ConstructorArguments[1])));
                    break;
                case "AwAUI.Router.RouteRedirectAttribute":
                    if (ad.ConstructorArguments.Length > 0 && ad.ConstructorArguments[0].Value is string redir)
                    {
                        info.RedirectTarget = redir;
                        foreach (var na in ad.NamedArguments)
                            if (na.Key == "Permanent" && na.Value.Value is bool perm)
                                info.RedirectPermanent = perm;
                    }
                    break;
                case "AwAUI.Router.RouteOrderAttribute":
                    if (ad.ConstructorArguments.Length > 0 && ad.ConstructorArguments[0].Value is int ord)
                        info.Order = ord;
                    break;
                case "AwAUI.Router.RouteIgnoreAttribute":
                    info.Ignore = true;
                    break;
            }
        }
        return info;
    }

    static string ExtractSimpleAttributeName(string raw)
    {
        int dot = raw.LastIndexOf('.');
        string name = dot >= 0 ? raw.Substring(dot + 1) : raw;
        if (name.EndsWith("Attribute", StringComparison.Ordinal))
            name = name.Substring(0, name.Length - 9);
        return name;
    }

    static bool TryReadStringLiteral(ExpressionSyntax expr, out string value)
    {
        if (expr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
        {
            value = lit.Token.ValueText;
            return true;
        }
        value = "";
        return false;
    }

    static bool TryReadBoolLiteral(ExpressionSyntax expr, out bool value)
    {
        if (expr is LiteralExpressionSyntax lit)
        {
            if (lit.IsKind(SyntaxKind.TrueLiteralExpression)) { value = true; return true; }
            if (lit.IsKind(SyntaxKind.FalseLiteralExpression)) { value = false; return true; }
        }
        value = false;
        return false;
    }

    static bool TryReadIntLiteral(ExpressionSyntax expr, out int value)
    {
        if (expr is LiteralExpressionSyntax lit && lit.Token.Value is int i)
        {
            value = i;
            return true;
        }
        if (expr is PrefixUnaryExpressionSyntax prefix && prefix.IsKind(SyntaxKind.UnaryMinusExpression)
            && prefix.Operand is LiteralExpressionSyntax inner && inner.Token.Value is int neg)
        {
            value = -neg;
            return true;
        }
        value = 0;
        return false;
    }

    static string FormatExpressionAsLiteral(ExpressionSyntax expr)
    {
        if (expr is LiteralExpressionSyntax lit)
        {
            if (lit.IsKind(SyntaxKind.StringLiteralExpression)) return EscapeCSharpString(lit.Token.ValueText);
            if (lit.IsKind(SyntaxKind.TrueLiteralExpression)) return "true";
            if (lit.IsKind(SyntaxKind.FalseLiteralExpression)) return "false";
            if (lit.IsKind(SyntaxKind.NullLiteralExpression)) return "null";
            return lit.ToString();
        }
        return expr.ToString();
    }

    static string FormatTypedConstant(TypedConstant tc)
    {
        if (tc.IsNull) return "null";
        if (tc.Value is string s) return EscapeCSharpString(s);
        if (tc.Value is bool b) return b ? "true" : "false";
        if (tc.Value is int i) return i.ToString(CultureInfo.InvariantCulture);
        if (tc.Value is long l) return l.ToString(CultureInfo.InvariantCulture) + "L";
        if (tc.Value is double d) return d.ToString("R", CultureInfo.InvariantCulture) + "d";
        return EscapeCSharpString(tc.Value?.ToString() ?? "");
    }

    public static string EscapeCSharpString(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(c); break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    public static string CombinePaths(string parentPath, string childPath)
    {
        string p = NormalizePath(parentPath);
        if (string.IsNullOrWhiteSpace(childPath)) return p;
        string c = childPath.Trim();
        if (c == "/") return p;
        if (c.StartsWith("/", StringComparison.Ordinal)) c = c.Substring(1);
        if (c.Length == 0) return p;
        return p == "/" ? NormalizePath("/" + c) : NormalizePath(p + "/" + c);
    }

    public static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        string trimmed = path.Trim();
        var sb = new StringBuilder(trimmed.Length + 1);
        sb.Append('/');
        bool prevSlash = true;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char c = trimmed[i] == '\\' ? '/' : trimmed[i];
            if (c == '/')
            {
                if (!prevSlash) { sb.Append('/'); prevSlash = true; }
            }
            else
            {
                sb.Append(c);
                prevSlash = false;
            }
        }
        if (sb.Length > 1 && sb[sb.Length - 1] == '/') sb.Length--;
        return sb.ToString();
    }

    /// <summary>从完整路径模板提取参数信息（同时支持 :id、:id(int)、{id}、{id:int}、*slug、{*slug}），并做基本语法校验。</summary>
    public static bool TryExtractTemplateParams(
        string template,
        out List<(string Name, string CSharpType, bool IsCatchAll)> parameters,
        out string? error)
    {
        parameters = new List<(string, string, bool)>();
        error = null;
        string normalized = NormalizePath(template);
        if (normalized == "/") return true;

        string[] segs = normalized.Substring(1).Split('/');
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < segs.Length; i++)
        {
            string raw = segs[i];
            bool isLast = i == segs.Length - 1;
            if (raw.Length >= 2 && raw[0] == '{' && raw[raw.Length - 1] == '}')
            {
                string inner = raw.Substring(1, raw.Length - 2).Trim();
                if (inner.Length == 0) { error = $"Empty parameter segment '{{}}' in '{template}'."; return false; }
                if (inner[0] == '*')
                {
                    if (!isLast) { error = $"Catch-all segment '{raw}' must be the last segment in '{template}'."; return false; }
                    string name = inner.TrimStart('*').Trim();
                    if (!IsValidParamIdentifier(name)) { error = $"Invalid parameter name '{name}' in '{template}'."; return false; }
                    if (!seen.Add(name)) { error = $"Duplicate parameter '{name}' in '{template}'."; return false; }
                    parameters.Add((name, "string", true));
                    continue;
                }
                int colon = inner.IndexOf(':');
                string pname = colon >= 0 ? inner.Substring(0, colon).Trim() : inner;
                string? constraint = colon >= 0 ? inner.Substring(colon + 1).Trim() : null;
                if (!IsValidParamIdentifier(pname)) { error = $"Invalid parameter name '{pname}' in '{template}'."; return false; }
                if (!seen.Add(pname)) { error = $"Duplicate parameter '{pname}' in '{template}'."; return false; }
                if (constraint is not null && !TryMapConstraintType(constraint, out var csType))
                {
                    error = $"Unknown parameter constraint '{constraint}' in '{template}'.";
                    return false;
                }
                parameters.Add((pname, constraint is not null ? MapConstraintType(constraint) : "object", false));
            }
            else if (raw.Length >= 2 && raw[0] == ':')
            {
                string inner = raw.Substring(1);
                int open = inner.IndexOf('(');
                string pname = inner;
                string? constraint = null;
                if (open >= 0)
                {
                    if (inner[inner.Length - 1] != ')') { error = $"Unclosed constraint parenthesis in '{raw}' of '{template}'."; return false; }
                    pname = inner.Substring(0, open).Trim();
                    constraint = inner.Substring(open + 1, inner.Length - open - 2).Trim();
                }
                if (!IsValidParamIdentifier(pname)) { error = $"Invalid parameter name '{pname}' in '{template}'."; return false; }
                if (!seen.Add(pname)) { error = $"Duplicate parameter '{pname}' in '{template}'."; return false; }
                if (constraint is not null && !TryMapConstraintType(constraint, out _))
                {
                    error = $"Unknown parameter constraint '{constraint}' in '{template}'.";
                    return false;
                }
                parameters.Add((pname, constraint is not null ? MapConstraintType(constraint) : "object", false));
            }
            else if (raw.Length >= 1 && raw[0] == '*')
            {
                if (!isLast) { error = $"Catch-all segment '{raw}' must be the last segment in '{template}'."; return false; }
                string name = raw.TrimStart('*').Trim();
                if (name.Length == 0) name = "catchAll";
                else if (!IsValidParamIdentifier(name)) { error = $"Invalid parameter name '{name}' in '{template}'."; return false; }
                if (!seen.Add(name)) { error = $"Duplicate parameter '{name}' in '{template}'."; return false; }
                parameters.Add((name, "string", true));
            }
            else if (raw.IndexOf('{') >= 0 || raw.IndexOf('}') >= 0)
            {
                error = $"Invalid braces in segment '{raw}' of '{template}'.";
                return false;
            }
        }
        return true;
    }

    static bool IsValidParamIdentifier(string name)
    {
        if (name.Length == 0) return false;
        if (!(char.IsLetter(name[0]) || name[0] == '_')) return false;
        for (int i = 1; i < name.Length; i++)
            if (!(char.IsLetterOrDigit(name[i]) || name[i] == '_')) return false;
        return true;
    }

    static bool TryMapConstraintType(string constraint, out string csType)
    {
        csType = MapConstraintType(constraint);
        return csType.Length > 0;
    }

    static string MapConstraintType(string constraint) => constraint.ToLowerInvariant() switch
    {
        "int" or "int32" => "int",
        "long" or "int64" => "long",
        "guid" => "global::System.Guid",
        "bool" => "bool",
        "double" or "float" => "double",
        "decimal" => "decimal",
        "alpha" or "nonempty" or "string" => "string",
        _ => "",
    };
}
