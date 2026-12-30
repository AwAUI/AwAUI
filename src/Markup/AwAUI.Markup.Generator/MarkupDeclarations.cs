using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Syntax;

namespace AwAUI.Markup.Generator;

// Shared by the incremental generator and the language server's live projection.
internal static class MarkupDeclarations
{
    /// <summary>
    /// 根命名空间逐段转为合法标识符：SDK 的默认值只把项目名中的空格换成 <c>_</c>（<c>my-app</c> 仍是 <c>my-app</c>），
    /// 程序集名也可能含 <c>-</c>。空段被丢弃。
    /// </summary>
    internal static string SanitizeNamespace(string ns)
    {
        var sb = new StringBuilder(ns.Length);
        foreach (var part in ns.Split('.'))
        {
            string seg = FileInput.SanitizeIdentifier(part.Trim());
            if (seg.Length == 0) continue;
            if (sb.Length > 0) sb.Append('.');
            sb.Append(seg);
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------ 声明阶段

    internal static FileDeclaration Declare(FileInput input, CancellationToken ct)
    {
        var analysis = MarkupCompiler.Analyze(input.Text, input.Path);
        ct.ThrowIfCancellationRequested();
        string className = Compiler.Analysis.MarkupValidator.ClassNameFromPath(input.Path);
        string ns = input.DefaultNamespace;
        string baseType = CSharpEmitter.DefaultBase;
        bool hasInherits = false;
        var usings = new List<string>();
        var staticUsings = new List<string>();
        var usingLines = new List<string>();
        var interfaces = new List<string>();
        var typeParams = new List<string>();
        var constraints = new List<string>();
        var injectStubs = new List<(string RawType, string Name, bool IsOptional)>();
        var seenInjectNames = new HashSet<string>(StringComparer.Ordinal);
        var code = new StringBuilder();
        foreach (var item in analysis.NormalizedRoot.Items)
        {
            switch (item)
            {
                case DirectiveSyntax d:
                    switch (d.DirectiveKind)
                    {
                        case DirectiveKind.Namespace: ns = d.Value; break;
                        case DirectiveKind.Using:
                        {
                            usingLines.Add(d.Value);
                            string trimmed = d.Value.Trim();
                            if (trimmed.StartsWith("static ", StringComparison.Ordinal))
                                staticUsings.Add(trimmed.Substring(7).Trim());
                            else if (trimmed.IndexOf('=') < 0)
                                usings.Add(trimmed);
                            break;
                        }
                        case DirectiveKind.Inherits: baseType = d.Value; hasInherits = true; break;
                        case DirectiveKind.Implements: interfaces.Add(d.Value); break;
                        case DirectiveKind.Inject:
                            if (Compiler.Analysis.MarkupValidator.TryParseInjectDirective(d.Value, out string rawType, out _, out string propName, out bool isOptional, out _, out _))
                            {
                                string norm = propName[0] == '@' ? propName.Substring(1) : propName;
                                if (seenInjectNames.Add(norm))
                                    injectStubs.Add((rawType, propName, isOptional));
                            }
                            break;
                        case DirectiveKind.TypeParam:
                        {
                            int i = 0;
                            while (i < d.Value.Length && (char.IsLetterOrDigit(d.Value[i]) || d.Value[i] == '_')) i++;
                            typeParams.Add(d.Value.Substring(0, i));
                            string rest = d.Value.Substring(i).Trim();
                            if (rest.Length > 0) constraints.Add(rest);
                            break;
                        }
                    }
                    break;
                case CodeBlockSyntax c:
                    code.Append(c.Code).Append('\n');
                    break;
            }
        }
        // _Imports.awaui 的导入：写在文件自身的 @using 之后，因此文件中的显式 using 优先
        foreach (var u in input.GlobalUsings)
        {
            usingLines.Add(u);
            string trimmed = u.Trim();
            if (trimmed.StartsWith("static ", StringComparison.Ordinal))
                staticUsings.Add(trimmed.Substring(7).Trim());
            else
                usings.Add(trimmed);
        }
        int explicitUsingCount = usings.Count;
        usings.AddRange(CSharpEmitter.DefaultUsings);

        var sb = new StringBuilder();
        sb.Append("namespace ").Append(ns).Append("\n{\n");
        var emittedProbeUsings = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in CSharpEmitter.DefaultUsings)
        {
            emittedProbeUsings.Add(u);
            sb.Append("using global::").Append(u).Append(";\n");
        }
        foreach (var u in usingLines)
            if (emittedProbeUsings.Add(CSharpEmitter.StripGlobalPrefix(u.Trim())))
                sb.Append("using ").Append(u).Append(";\n");
        sb.Append("partial class ").Append(className);
        if (typeParams.Count > 0) sb.Append('<').Append(string.Join(", ", typeParams)).Append('>');
        sb.Append(" : ").Append(baseType);
        foreach (var i in interfaces) sb.Append(", ").Append(i);
        sb.Append('\n');
        foreach (var c in constraints) sb.Append(c).Append('\n');
        sb.Append("{\nprivate void ").Append(ComponentResolver.ProbeMethod).Append("() { }\n");
        foreach (var (rawType, propName, isOptional) in injectStubs)
        {
            if (isOptional) sb.Append("#nullable enable\n");
            sb.Append("protected ").Append(rawType).Append(' ').Append(propName).Append(" { get { return default; } }\n");
            if (isOptional) sb.Append("#nullable restore\n");
        }
        sb.Append(code);
        sb.Append("\n}\n}\n");

        return new FileDeclaration(input, ns, className, typeParams.Count, sb.ToString(),
            new EquatableArray<string>(usings), explicitUsingCount,
            new EquatableArray<string>(CSharpEmitter.CollectComponentTags(analysis.NormalizedRoot)),
            new EquatableArray<string>(CSharpEmitter.CollectBindTargets(analysis.NormalizedRoot)),
            new EquatableArray<string>(CSharpEmitter.CollectComponentRefTargets(analysis.NormalizedRoot)),
            hasInherits,
            new EquatableArray<string>(staticUsings));
    }

    /// <summary>
    /// 生成文件的提示名：相对路径中的非法字符替换为 <c>_</c>，附加路径的哈希（区分只有大小写或非法字符不同的路径）；
    /// 相对路径相同的第 n 个文件（n ≥ 2）再附加 <c>_n</c>（见 <see cref="ComponentResolver"/>）。
    /// </summary>
    internal static string HintName(string relativePath, int duplicate = 1)
    {
        var sb = new StringBuilder(relativePath.Length + 16);
        foreach (char c in relativePath)
            sb.Append((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '_' || c == '-' ? c : c == '/' ? '.' : '_');
        uint h = 2166136261;
        foreach (char c in relativePath)
        {
            h ^= c;
            h *= 16777619;
        }
        sb.Append('.').Append(h.ToString("x8", System.Globalization.CultureInfo.InvariantCulture));
        if (duplicate > 1) sb.Append('_').Append(duplicate.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return sb.Append(".g.cs").ToString();
    }
}
