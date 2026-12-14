using System;
using System.Collections.Immutable;
using AwAUI.CodeGen;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace AwAUI.Markup.Generator;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class StateFieldAnalyzer : DiagnosticAnalyzer
{
    static readonly DiagnosticDescriptor Rule = new(
        "AW1010", "不应直接读写 [State] 后备字段",
        "直接读写 [State] 后备字段 '{0}' 会绕过依赖跟踪或变更通知，请改用生成的属性 '{1}'",
        "AwAUI.Reactive", DiagnosticSeverity.Warning, isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create(Rule);

    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterSyntaxNodeAction(Analyze, SyntaxKind.IdentifierName);
    }

    static void Analyze(SyntaxNodeAnalysisContext context)
    {
        var id = (IdentifierNameSyntax)context.Node;
        var tree = id.SyntaxTree;
        var ct = context.CancellationToken;
        if (!tree.FilePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
            tree.GetLineVisibility(id.SpanStart, ct) == LineVisibility.Hidden ||
            !tree.GetMappedLineSpan(id.Span, ct).Path.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase) ||
            !StateFieldAccess.IsDirectAccess(id, context.SemanticModel, ct)) return;

        string field = id.Identifier.ValueText;
        string property = ReactiveMemberEmitter.DerivePropertyName(field);
        if (context.ContainingSymbol?.ContainingType?.GetMembers(property).Length > 0)
            context.ReportDiagnostic(Diagnostic.Create(Rule, id.GetLocation(), field, property));
    }
}
