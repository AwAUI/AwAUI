using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AwAUI.CodeGen;

/// <summary>
/// 组件 Props 与手写胶水方法的共享 Roslyn 符号契约（利用 C# 15 旧运行时 <c>netstandard2.0</c> 上的非虚 <c>static</c> 接口成员，
/// 同时供 <c>AwAUI.Generators</c> 与 <c>AwAUI.Markup.Generator</c> 静态调用，消除两套源生成器的重复符号规则）。
/// </summary>
internal interface IComponentSymbolContract
{
    public const int GluePropsEqual = 1;
    public const int GlueAdoptProps = 2;
    public const int GlueCanAdoptProps = 4;

    public static readonly SymbolDisplayFormat PropTypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <summary>
    /// 判断成员是否符合 AwAUI 组件 Prop 规则（design/12）：
    /// <c>public</c>、非 <c>static</c>、非索引器、<c>public get</c> + <c>public set/init</c>、非 <c>ref struct</c>/指针/函数指针、名称不是 <c>Key</c>。
    /// </summary>
    public static bool TryGetComponentProp(ISymbol member, out IPropertySymbol prop, out bool isInitOnly)
    {
        if (member is IPropertySymbol p
            && !p.IsStatic
            && !p.IsIndexer
            && p.DeclaredAccessibility == Accessibility.Public
            && p.SetMethod is { DeclaredAccessibility: Accessibility.Public } set
            && p.GetMethod is { DeclaredAccessibility: Accessibility.Public }
            && !p.Type.IsRefLikeType
            && p.Type.TypeKind != TypeKind.Pointer
            && p.Type.TypeKind != TypeKind.FunctionPointer
            && p.Name != "Key")
        {
            prop = p;
            isInitOnly = set.IsInitOnly;
            return true;
        }
        prop = null!;
        isInitOnly = false;
        return false;
    }

    /// <summary>类型自身已重写的胶水方法位掩码（1 = <c>PropsEqual</c>, 2 = <c>AdoptProps</c>, 4 = <c>CanAdoptProps</c>）。</summary>
    public static int GetDeclaredGlueBits(INamedTypeSymbol type)
    {
        int result = 0;
        foreach (var m in type.GetMembers())
        {
            if (m is not IMethodSymbol { IsOverride: true } method) continue;
            switch (method.Name)
            {
                case "PropsEqual": result |= GluePropsEqual; break;
                case "AdoptProps": result |= GlueAdoptProps; break;
                case "CanAdoptProps": result |= GlueCanAdoptProps; break;
            }
        }
        return result;
    }

    /// <summary>类型在当前编译的源码声明中是否包含 <c>partial class</c>。</summary>
    public static bool IsSourcePartialClass(INamedTypeSymbol definition, CancellationToken ct)
    {
        if (definition.DeclaringSyntaxReferences.Length == 0) return false;
        foreach (var r in definition.DeclaringSyntaxReferences)
        {
            if (r.GetSyntax(ct) is ClassDeclarationSyntax cls && cls.Modifiers.Any(SyntaxKind.PartialKeyword))
                return true;
        }
        return false;
    }
}
