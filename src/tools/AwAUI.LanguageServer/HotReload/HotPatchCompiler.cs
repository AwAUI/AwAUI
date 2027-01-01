using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AwAUI.LanguageServer.Workspace;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Tailwind;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace AwAUI.LanguageServer.HotReload;

/// <summary>Result of compiling an <c>.awaui</c> edit into an in-memory Hot-Swap patch assembly + Portable PDB.</summary>
public sealed record HotPatchCompileResult(
    bool Ok,
    string? TargetTypeName,
    string PatchId,
    byte[]? DllBytes,
    byte[]? PdbBytes,
    string? ScopedCss,
    string? GlobalCss,
    bool OverrideStyles,
    string? TailwindCss,
    string? TailwindKey,
    string? Error,
    string? GeneratedPatchSource = null,
    bool IsNotComponent = false)
{
    internal bool HasInaccessibleMembers { get; init; }
}

/// <summary>
/// Compiles an edited <c>.awaui</c> component into a tiny standalone patch assembly (DLL + Portable PDB)
/// using .NET <c>[UnsafeAccessor]</c> to access private/protected members on the live component instance,
/// and <c>HotReloadRegistry.GetOrAddSlot</c> for newly added fields during a debug session.
/// <para>
/// Because the emitted patch contains <c>#line</c> directives pointing back to the original <c>.awaui</c>
/// file and a Portable PDB, loading it via <see cref="System.Runtime.Loader.AssemblyLoadContext.LoadFromStream(Stream, Stream?)"/>
/// automatically triggers <c>ICorDebugManagedCallback::LoadModule</c>, binding IDE breakpoints to the
/// hot-reloaded code in VS Code (<c>vsdbg</c>/<c>netcoredbg</c>) and JetBrains Rider.
/// </para>
/// </summary>
public static class HotPatchCompiler
{
    // Each patch loads in its own collectible context. Keep the friend assembly name
    // stable while retaining unique patch IDs for generated types and transport.
    const string PatchAssemblyName = "AwAUI.HotPatch";
    static long s_patchCounter;

    public static HotPatchCompileResult CompileAwauiPatch(
        string awauiText,
        string filePath,
        ProjectContext? project,
        IReadOnlyList<MetadataReference>? extraReferences = null,
        string? explicitNamespace = null,
        string? explicitClassName = null)
    {
        string patchId = $"{Environment.TickCount64:x}_{System.Threading.Interlocked.Increment(ref s_patchCounter)}";

        try
        {
            string ns = explicitNamespace ?? project?.InferNamespace(filePath) ?? "AwAUI.Generated";
            string className = explicitClassName ?? ProjectContext.SanitizeIdentifier(Path.GetFileNameWithoutExtension(filePath));
            if (string.IsNullOrEmpty(className)) className = "Component";

            IReadOnlyList<string> imports = project?.GetImportsForFile(filePath) ?? Array.Empty<string>();
            string? scopedSidecar = File.Exists(filePath + ".css") ? File.ReadAllText(filePath + ".css") : null;
            string? globalSidecar = File.Exists(filePath + ".global.css") ? File.ReadAllText(filePath + ".global.css") : null;

            // Compile markup with enhanced #line directives and no Props glue (the live class already exists!)
            var emitOpts = new CSharpEmitOptions
            {
                Namespace = ns,
                ClassName = className,
                LineDirectiveMode = LineDirectiveMode.Enhanced,
                EmitSourceMappings = false,
                LineDirectivePath = filePath,
                Imports = imports,
                ScopedStyleSheet = scopedSidecar,
                GlobalStyleSheet = globalSidecar,
                EmitPropsGlue = false,
                EmitNullableRestore = true,
                EmitHotReloadHooks = false,
            };

            // Provide Roslyn ComponentCatalog if project is available
            ProjectedDocument? projected = project?.ProjectAwauiDocument(
                RoslynIntelliSensePathToUri(filePath),
                filePath,
                awauiText);
            if (projected is not null && projected.RoslynCompilation is not null && project is not null)
            {
                emitOpts.Catalog = new RoslynComponentCatalog(
                    projected.RoslynCompilation,
                    project.ExtraMarkupNamespaces,
                    project.BuiltInMarkupNamespaces);
                emitOpts.ClassInfo = projected.ClassInfo;
            }

            MarkupCompilation compiled = MarkupCompiler.Compile(awauiText, filePath, emitOpts);
            var markupErrors = compiled.Diagnostics.Where(d => d.IsError).ToList();
            if (markupErrors.Count > 0)
            {
                return Failure(patchId, string.Join("; ", markupErrors.Select(e => $"{e.Code}: {e.Message}")));
            }

            string targetFullName = string.IsNullOrEmpty(compiled.Namespace)
                ? compiled.ClassName
                : $"{compiled.Namespace}.{compiled.ClassName}";

            // Gather metadata references: project references + project built TargetPath + any caller extras
            var refs = new List<MetadataReference>();
            var seenRefPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (extraReferences is not null)
                refs.AddRange(extraReferences);

            if (project is not null)
            {
                foreach (string rp in project.ReferencePaths)
                {
                    if (seenRefPaths.Add(rp) && MetadataReferenceCache.TryGet(rp) is MetadataReference mr)
                        refs.Add(mr);
                }
                if (!string.IsNullOrEmpty(project.TargetPath) && File.Exists(project.TargetPath)
                    && seenRefPaths.Add(project.TargetPath!)
                    && MetadataReferenceCache.TryGet(project.TargetPath!) is MetadataReference targetRef)
                {
                    refs.Add(targetRef);
                }
            }

            // 降级的项目上下文（设计时构建失败或超时）只含输出目录里的 dll，没有框架引用；与 ProjectContext 的基础编译一致，
            // 这时补上运行时的可信程序集（按程序集名去重），否则连 System 命名空间都找不到。
            if (refs.Count == 0 || project?.IsFallback == true)
            {
                var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string rp in seenRefPaths)
                    seenNames.Add(Path.GetFileNameWithoutExtension(rp));
                foreach (MetadataReference tpa in MetadataReferenceCache.GetDefaultTrustedReferences())
                {
                    if (tpa is PortableExecutableReference pe && !string.IsNullOrEmpty(pe.FilePath)
                        && !seenNames.Add(Path.GetFileNameWithoutExtension(pe.FilePath)))
                        continue;
                    refs.Add(tpa);
                }
            }

            // Build probe compilation to inspect the LIVE target type's existing members (from TargetPath / extraReferences)
            var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
            var probeComp = CSharpCompilation.Create(
                $"AwAUI.HotPatchProbe.{patchId}",
                syntaxTrees: Array.Empty<SyntaxTree>(),
                references: refs,
                options: new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    allowUnsafe: true,
                    metadataImportOptions: MetadataImportOptions.All));

            INamedTypeSymbol? targetType = probeComp.GetTypeByMetadataName(targetFullName);
            if (targetType is null)
            {
                return Failure(patchId, $"Target component type '{targetFullName}' not found in compiled assemblies. Build once before F5 hot reload.");
            }

            if (targetType.IsGenericType)
            {
                return Failure(patchId, $"Generic component '{targetFullName}' hot-swap requires standard EnC or rebuild.");
            }

            // Transform generated partial class into standalone static patch class using [UnsafeAccessor] + HotReloadSlots
            IReadOnlyList<string> globalUsings = CollectProjectGlobalUsings(projected?.RoslynCompilation);
            string patchSource = TransformToPatchClass(compiled.GeneratedCode, targetType, patchId, compiled.StyleScope, globalUsings);
            SyntaxTree patchTree = CSharpSyntaxTree.ParseText(patchSource, parseOpts, path: filePath + $".hotpatch.{patchId}.cs", encoding: Encoding.UTF8);

            var patchComp = CSharpCompilation.Create(
                PatchAssemblyName,
                syntaxTrees: new[] { patchTree },
                references: refs,
                options: new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: OptimizationLevel.Debug,
                    nullableContextOptions: NullableContextOptions.Disable,
                    allowUnsafe: true));

            using var dllMs = new MemoryStream();
            using var pdbMs = new MemoryStream();
            var emitOptions = new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb);
            EmitResult emitResult = patchComp.Emit(dllMs, pdbMs, options: emitOptions);

            if (!emitResult.Success)
            {
                string errs = string.Join("\n", emitResult.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"{d.Id}: {d.GetMessage()}"));
                return Failure(patchId, errs, patchSource) with
                {
                    HasInaccessibleMembers = emitResult.Diagnostics.Any(d => d.Id == "CS0122"),
                };
            }

            // Compile incremental Tailwind CSS if project uses Tailwind
            string? twCss = null;
            string? twKey = null;
            if (project is not null && project.TailwindStylesheets.Count > 0)
            {
                try
                {
                    TailwindCompiler tw = project.GetTailwindCompiler();
                    var candidates = CandidateScanner.Extract(awauiText);
                    if (candidates.Count > 0)
                    {
                        twCss = tw.Build(candidates);
                        // Key per component so hot-reloading Component B does not wipe Component A's Tailwind utilities.
                        twKey = $"tailwind-hotreload:{project.AssemblyName}:{targetFullName}";
                    }
                }
                catch
                {
                    // Non-fatal if Tailwind compilation fails during partial edit
                }
            }

            return new HotPatchCompileResult(
                Ok: true,
                TargetTypeName: targetFullName,
                PatchId: patchId,
                DllBytes: dllMs.ToArray(),
                PdbBytes: pdbMs.ToArray(),
                ScopedCss: compiled.ScopedStyleSheet,
                GlobalCss: compiled.GlobalStyleSheet,
                OverrideStyles: true,
                TailwindCss: twCss,
                TailwindKey: twKey,
                Error: null,
                GeneratedPatchSource: patchSource);
        }
        catch (Exception ex)
        {
            return Failure(patchId, ex.Message);
        }
    }

    /// <summary>Fast syntactic pre-check for whether a C# file contains any class declaring a 0-arg <c>Build()</c> method.</summary>
    public static bool HasComponentBuildMethod(string csharpText)
    {
        if (string.IsNullOrWhiteSpace(csharpText) || !csharpText.Contains("Build", StringComparison.Ordinal))
            return false;

        try
        {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(csharpText, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview));
            CompilationUnitSyntax root = tree.GetCompilationUnitRoot();
            return root.DescendantNodes().OfType<ClassDeclarationSyntax>().Any(c => FindBuildMethod(c) is not null);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Compiles an edited pure C# code-first <see cref="AwAUI.UI.Component"/> subclass (no <c>.awaui</c> markup)
    /// into a collectible Hot-Swap patch assembly (DLL + Portable PDB) using the same <c>[UnsafeAccessor]</c>
    /// and <c>HotReloadRegistry.GetOrAddBox</c> rewrite pipeline as <see cref="CompileAwauiPatch"/>.
    /// </summary>
    public static HotPatchCompileResult CompileCSharpPatch(
        string csharpText,
        string filePath,
        ProjectContext? project,
        IReadOnlyList<MetadataReference>? extraReferences = null,
        string? explicitTargetTypeName = null)
    {
        string patchId = $"cs_{Environment.TickCount64:x}_{System.Threading.Interlocked.Increment(ref s_patchCounter)}";

        try
        {
            var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
            SyntaxTree sourceTree = CSharpSyntaxTree.ParseText(csharpText, parseOpts, path: filePath, encoding: Encoding.UTF8);
            CompilationUnitSyntax root = sourceTree.GetCompilationUnitRoot();

            var syntaxErrors = sourceTree.GetDiagnostics()
                .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                .ToList();
            if (syntaxErrors.Count > 0)
            {
                return Failure(patchId, string.Join("; ", syntaxErrors.Select(d => $"{d.Id}: {d.GetMessage()}")));
            }

            var candidateClasses = root.DescendantNodes()
                .OfType<ClassDeclarationSyntax>()
                .Where(c => FindBuildMethod(c) is not null)
                .ToList();

            if (candidateClasses.Count == 0)
            {
                return NotComponent(patchId);
            }

            var refs = CollectMetadataReferences(project, extraReferences);

            var probeComp = CSharpCompilation.Create(
                $"AwAUI.HotPatchProbe.{patchId}",
                syntaxTrees: Array.Empty<SyntaxTree>(),
                references: refs,
                options: new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    allowUnsafe: true,
                    metadataImportOptions: MetadataImportOptions.All));

            ClassDeclarationSyntax? selectedClass = null;
            INamedTypeSymbol? targetType = null;
            string? unresolvedComponentName = null;

            foreach (ClassDeclarationSyntax candidate in candidateClasses)
            {
                string candidateName = GetMetadataTypeName(candidate);
                if (!string.IsNullOrEmpty(explicitTargetTypeName)
                    && !string.Equals(candidateName, explicitTargetTypeName, StringComparison.Ordinal)
                    && !string.Equals(candidate.Identifier.ValueText, explicitTargetTypeName, StringComparison.Ordinal))
                {
                    continue;
                }

                INamedTypeSymbol? sym = probeComp.GetTypeByMetadataName(candidateName);
                if (sym is not null)
                {
                    if (DerivesFromAwauiComponent(sym))
                    {
                        selectedClass = candidate;
                        targetType = sym;
                        break;
                    }
                    continue;
                }

                // Syntactically looks like an override Node Build() Component, but not yet built into TargetPath
                MethodDeclarationSyntax? buildM = FindBuildMethod(candidate);
                if (buildM is not null && buildM.Modifiers.Any(m => m.IsKind(SyntaxKind.OverrideKeyword)))
                {
                    unresolvedComponentName ??= candidateName;
                }
            }

            if (targetType is null || selectedClass is null)
            {
                if (!string.IsNullOrEmpty(unresolvedComponentName))
                {
                    return Failure(patchId, $"Target component type '{unresolvedComponentName}' not found in compiled assemblies. Build once before F5 hot reload.");
                }
                return NotComponent(patchId);
            }

            if (targetType.IsGenericType)
            {
                return Failure(patchId, $"Generic component '{targetType.ToDisplayString()}' hot-swap requires standard EnC or rebuild.");
            }

            string targetFullName = GetFullMetadataName(targetType);

            IReadOnlyList<string> globalUsings = Array.Empty<string>();
            if (project is not null)
            {
                try
                {
                    ProjectedDocument? projected = project.ProjectAwauiDocument(
                        RoslynIntelliSensePathToUri(filePath),
                        filePath,
                        string.Empty);
                    globalUsings = CollectProjectGlobalUsings(projected?.RoslynCompilation);
                }
                catch { }
            }

            string? scopedLiteral = TryExtractStringLiteralProperty(selectedClass, "ScopedStyleSheet");
            string? globalLiteral = TryExtractStringLiteralProperty(selectedClass, "GlobalStyleSheet");
            bool overrideStyles = scopedLiteral is not null || globalLiteral is not null;

            string patchSource = TransformToPatchClass(
                csharpText,
                targetType,
                patchId,
                styleScope: null,
                extraGlobalUsings: globalUsings,
                targetClassSpanStart: selectedClass.SpanStart,
                sourceLinePath: filePath);

            SyntaxTree patchTree = CSharpSyntaxTree.ParseText(
                patchSource,
                parseOpts,
                path: filePath + $".hotpatch.{patchId}.cs",
                encoding: Encoding.UTF8);

            var patchComp = CSharpCompilation.Create(
                PatchAssemblyName,
                syntaxTrees: new[] { patchTree },
                references: refs,
                options: new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: OptimizationLevel.Debug,
                    nullableContextOptions: NullableContextOptions.Disable,
                    allowUnsafe: true));

            using var dllMs = new MemoryStream();
            using var pdbMs = new MemoryStream();
            var emitOptions = new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb);
            EmitResult emitResult = patchComp.Emit(dllMs, pdbMs, options: emitOptions);

            if (!emitResult.Success)
            {
                string errs = string.Join("\n", emitResult.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"{d.Id}: {d.GetMessage()}"));
                return Failure(patchId, errs, patchSource);
            }

            string? twCss = null;
            string? twKey = null;
            if (project is not null && project.TailwindStylesheets.Count > 0)
            {
                try
                {
                    TailwindCompiler tw = project.GetTailwindCompiler();
                    var candidates = CandidateScanner.Extract(csharpText);
                    if (candidates.Count > 0)
                    {
                        twCss = tw.Build(candidates);
                        twKey = $"tailwind-hotreload:{project.AssemblyName}:{targetFullName}";
                    }
                }
                catch { }
            }

            return new HotPatchCompileResult(
                Ok: true,
                TargetTypeName: targetFullName,
                PatchId: patchId,
                DllBytes: dllMs.ToArray(),
                PdbBytes: pdbMs.ToArray(),
                ScopedCss: scopedLiteral,
                GlobalCss: globalLiteral,
                OverrideStyles: overrideStyles,
                TailwindCss: twCss,
                TailwindKey: twKey,
                Error: null,
                GeneratedPatchSource: patchSource);
        }
        catch (Exception ex)
        {
            return Failure(patchId, ex.Message);
        }
    }

    static List<MetadataReference> CollectMetadataReferences(
        ProjectContext? project,
        IReadOnlyList<MetadataReference>? extraReferences)
    {
        var refs = new List<MetadataReference>();
        var seenRefPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (extraReferences is not null)
            refs.AddRange(extraReferences);

        if (project is not null)
        {
            foreach (string rp in project.ReferencePaths)
            {
                if (seenRefPaths.Add(rp) && MetadataReferenceCache.TryGet(rp) is MetadataReference mr)
                    refs.Add(mr);
            }
            if (!string.IsNullOrEmpty(project.TargetPath) && File.Exists(project.TargetPath)
                && seenRefPaths.Add(project.TargetPath!)
                && MetadataReferenceCache.TryGet(project.TargetPath!) is MetadataReference targetRef)
            {
                refs.Add(targetRef);
            }
        }

        if (refs.Count == 0 || project?.IsFallback == true)
        {
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string rp in seenRefPaths)
                seenNames.Add(Path.GetFileNameWithoutExtension(rp));
            foreach (MetadataReference tpa in MetadataReferenceCache.GetDefaultTrustedReferences())
            {
                if (tpa is PortableExecutableReference pe && !string.IsNullOrEmpty(pe.FilePath)
                    && !seenNames.Add(Path.GetFileNameWithoutExtension(pe.FilePath)))
                    continue;
                refs.Add(tpa);
            }
        }

        return refs;
    }

    static MethodDeclarationSyntax? FindBuildMethod(ClassDeclarationSyntax classDecl) =>
        classDecl.Members
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m =>
                m.Identifier.ValueText == "Build"
                && m.ParameterList.Parameters.Count == 0
                && (m.Body is not null || m.ExpressionBody is not null));

    static string GetMetadataTypeName(TypeDeclarationSyntax typeDecl)
    {
        var typeChain = new Stack<string>();
        SyntaxNode? cur = typeDecl;
        while (cur is TypeDeclarationSyntax td)
        {
            typeChain.Push(td.Identifier.ValueText);
            cur = td.Parent;
        }
        var nsParts = new Stack<string>();
        while (cur is not null)
        {
            if (cur is BaseNamespaceDeclarationSyntax nsDecl)
                nsParts.Push(nsDecl.Name.ToString());
            cur = cur.Parent;
        }
        string nestedName = string.Join("+", typeChain);
        return nsParts.Count > 0 ? $"{string.Join(".", nsParts)}.{nestedName}" : nestedName;
    }

    static string GetFullMetadataName(INamedTypeSymbol type)
    {
        var typeChain = new Stack<string>();
        for (INamedTypeSymbol? t = type; t is not null; t = t.ContainingType)
            typeChain.Push(t.MetadataName);
        string nestedName = string.Join("+", typeChain);
        string ns = type.ContainingNamespace is { IsGlobalNamespace: false }
            ? type.ContainingNamespace.ToDisplayString()
            : string.Empty;
        return string.IsNullOrEmpty(ns) ? nestedName : $"{ns}.{nestedName}";
    }

    static bool DerivesFromAwauiComponent(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? cur = type.BaseType; cur is not null; cur = cur.BaseType)
        {
            if (cur.Name == "Component" && cur.ContainingNamespace?.ToDisplayString() == "AwAUI.UI")
                return true;
        }
        return false;
    }

    static string? TryExtractStringLiteralProperty(ClassDeclarationSyntax classDecl, string propName)
    {
        PropertyDeclarationSyntax? prop = classDecl.Members
            .OfType<PropertyDeclarationSyntax>()
            .FirstOrDefault(p => p.Identifier.ValueText == propName);
        if (prop is null) return null;

        ExpressionSyntax? expr = prop.ExpressionBody?.Expression;
        if (expr is null && prop.AccessorList is not null)
        {
            AccessorDeclarationSyntax? getter = prop.AccessorList.Accessors
                .FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
            expr = getter?.ExpressionBody?.Expression;
            if (expr is null && getter?.Body is { Statements.Count: 1 } body && body.Statements[0] is ReturnStatementSyntax ret)
                expr = ret.Expression;
        }

        if (expr is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.StringLiteralExpression))
            return lit.Token.ValueText;
        return null;
    }

    /// <summary>Prefer state-preserving patches. Only a preview may remount on private type access (#353).</summary>
    public static (HotPatchCompileResult Result, bool Remount) CompilePreviewEdit(
        string content, string filePath, ProjectContext? project, IReadOnlyList<MetadataReference>? extraReferences = null)
    {
        var patch = CompileAwauiPatch(content, filePath, project, extraReferences);
        if (patch.HasInaccessibleMembers)
        {
            // The full component can name its private nested records; the external patch cannot.
            var standalone = CompileStandalonePreview(content, filePath, project, extraReferences: extraReferences);
            if (standalone.Ok) return (standalone, true);
        }
        return (patch, false);
    }

    /// <summary>
    /// Compiles a single <c>.awaui</c> file into a standalone in-memory component assembly (DLL + Portable PDB)
    /// without requiring a pre-built project output assembly. Used for:
    /// <list type="bullet">
    /// <item>Instant preview of newly created or unbuilt single <c>.awaui</c> files,</item>
    /// <item>WPF-style "Disable project code" safe mode (strips <c>@code</c> blocks so crashing constructors never break the designer).</item>
    /// </list>
    /// </summary>
    public static HotPatchCompileResult CompileStandalonePreview(
        string awauiText,
        string filePath,
        ProjectContext? project,
        bool disableProjectCode = false,
        IReadOnlyList<MetadataReference>? extraReferences = null)
    {
        string patchId = $"standalone_{Environment.TickCount64:x}_{System.Threading.Interlocked.Increment(ref s_patchCounter)}";
        try
        {
            string effectiveText = disableProjectCode ? StripCodeBlocks(awauiText) : awauiText;
            string ns = project?.InferNamespace(filePath) ?? "AwAUI.StandalonePreview";
            string className = ProjectContext.SanitizeIdentifier(Path.GetFileNameWithoutExtension(filePath));
            if (string.IsNullOrEmpty(className)) className = "PreviewComponent";

            IReadOnlyList<string> imports = project?.GetImportsForFile(filePath) ?? Array.Empty<string>();
            string? scopedSidecar = File.Exists(filePath + ".css") ? File.ReadAllText(filePath + ".css") : null;
            string? globalSidecar = File.Exists(filePath + ".global.css") ? File.ReadAllText(filePath + ".global.css") : null;

            var emitOpts = new CSharpEmitOptions
            {
                Namespace = ns,
                ClassName = className,
                LineDirectiveMode = LineDirectiveMode.Enhanced,
                EmitSourceMappings = false,
                LineDirectivePath = filePath,
                Imports = imports,
                ScopedStyleSheet = scopedSidecar,
                GlobalStyleSheet = globalSidecar,
                EmitPropsGlue = false,
                EmitNullableRestore = true,
                EmitHotReloadHooks = false,
            };

            ProjectedDocument? projected = project?.ProjectAwauiDocument(
                RoslynIntelliSensePathToUri(filePath),
                filePath,
                effectiveText);
            if (projected is not null && projected.RoslynCompilation is not null && project is not null)
            {
                emitOpts.Catalog = new RoslynComponentCatalog(
                    projected.RoslynCompilation,
                    project.ExtraMarkupNamespaces,
                    project.BuiltInMarkupNamespaces);
                emitOpts.ClassInfo = projected.ClassInfo;
            }

            MarkupCompilation compiled = MarkupCompiler.Compile(effectiveText, filePath, emitOpts);
            var markupErrors = compiled.Diagnostics.Where(d => d.IsError).ToList();
            if (markupErrors.Count > 0)
                return Failure(patchId, string.Join("; ", markupErrors.Select(e => $"{e.Code}: {e.Message}")));

            string targetFullName = string.IsNullOrEmpty(compiled.Namespace)
                ? compiled.ClassName
                : $"{compiled.Namespace}.{compiled.ClassName}";

            var refs = new List<MetadataReference>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddRefIfNew(string dllPath)
            {
                if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath)) return;
                string name = Path.GetFileNameWithoutExtension(dllPath);
                if (seenNames.Add(name) && MetadataReferenceCache.TryGet(dllPath) is MetadataReference mr)
                    refs.Add(mr);
            }

            if (extraReferences is not null)
                refs.AddRange(extraReferences);

            if (project is not null)
            {
                foreach (string rp in project.ReferencePaths) AddRefIfNew(rp);
                if (!disableProjectCode && !string.IsNullOrEmpty(project.TargetPath) && File.Exists(project.TargetPath))
                    AddRefIfNew(project.TargetPath!);
            }

            // Only supplement with bundled AwAUI*.dll & server TPA BCL when the project didn't already supply a complete BCL.
            // Mixing a net10.0 project's System.Runtime (v10) with awaui-lsp's net11.0 System.Private.CoreLib (v11) causes CS0433!
            bool hasProjectBcl = seenNames.Contains("System.Runtime") || seenNames.Contains("System.Private.CoreLib") || seenNames.Contains("netstandard");
            bool hasAwauiUi = seenNames.Contains("AwAUI.UI");

            if (!hasAwauiUi)
            {
                string baseDir = AppContext.BaseDirectory;
                if (Directory.Exists(baseDir))
                {
                    foreach (string awauiDll in Directory.GetFiles(baseDir, "AwAUI*.dll"))
                        AddRefIfNew(awauiDll);
                }
                string? previewWorkerPath = Preview.PreviewOrchestrator.ResolvePreviewWorkerPath();
                string? previewDir = previewWorkerPath is not null ? Path.GetDirectoryName(previewWorkerPath) : null;
                if (!string.IsNullOrEmpty(previewDir) && Directory.Exists(previewDir))
                {
                    foreach (string awauiDll in Directory.GetFiles(previewDir!, "AwAUI*.dll"))
                        AddRefIfNew(awauiDll);
                }
            }

            if (!hasProjectBcl)
            {
                foreach (MetadataReference tpa in MetadataReferenceCache.GetDefaultTrustedReferences())
                {
                    if (tpa is PortableExecutableReference pe && !string.IsNullOrEmpty(pe.FilePath))
                    {
                        if (seenNames.Add(Path.GetFileNameWithoutExtension(pe.FilePath!)))
                            refs.Add(tpa);
                    }
                    else
                    {
                        refs.Add(tpa);
                    }
                }
            }

            var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
            const string implicitUsingsCode =
                "global using System;\n" +
                "global using System.Collections.Generic;\n" +
                "global using System.IO;\n" +
                "global using System.Linq;\n" +
                "global using System.Threading;\n" +
                "global using System.Threading.Tasks;\n" +
                "global using AwAUI.UI;\n" +
                "global using AwAUI.Controls;\n";

            SyntaxTree usingsTree = CSharpSyntaxTree.ParseText(implicitUsingsCode, parseOpts, path: "GlobalUsings.g.cs", encoding: Encoding.UTF8);
            SyntaxTree compTree = CSharpSyntaxTree.ParseText(compiled.GeneratedCode, parseOpts, path: filePath + ".standalone.g.cs", encoding: Encoding.UTF8);

            var standaloneComp = CSharpCompilation.Create(
                $"AwAUI.StandalonePreview.{patchId}",
                syntaxTrees: new[] { usingsTree, compTree },
                references: refs,
                options: new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: OptimizationLevel.Debug,
                    nullableContextOptions: NullableContextOptions.Disable,
                    allowUnsafe: true));

            using var dllMs = new MemoryStream();
            using var pdbMs = new MemoryStream();
            EmitResult emitResult = standaloneComp.Emit(dllMs, pdbMs, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            if (!emitResult.Success)
            {
                string errs = string.Join("\n", emitResult.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"{d.Id}: {d.GetMessage()}"));
                return Failure(patchId, errs, compiled.GeneratedCode);
            }

            string? twCss = null;
            string? twKey = null;
            if (project is not null && project.TailwindStylesheets.Count > 0)
            {
                try
                {
                    TailwindCompiler tw = project.GetTailwindCompiler();
                    var candidates = CandidateScanner.Extract(effectiveText);
                    if (candidates.Count > 0)
                    {
                        twCss = tw.Build(candidates);
                        // Key per component so hot-reloading Component B does not wipe Component A's Tailwind utilities.
                        twKey = $"tailwind-hotreload:{project.AssemblyName}:{targetFullName}";
                    }
                }
                catch { }
            }

            return new HotPatchCompileResult(
                Ok: true,
                TargetTypeName: targetFullName,
                PatchId: patchId,
                DllBytes: dllMs.ToArray(),
                PdbBytes: pdbMs.ToArray(),
                ScopedCss: compiled.ScopedStyleSheet,
                GlobalCss: compiled.GlobalStyleSheet,
                OverrideStyles: true,
                TailwindCss: twCss,
                TailwindKey: twKey,
                Error: null,
                GeneratedPatchSource: compiled.GeneratedCode);
        }
        catch (Exception ex)
        {
            return Failure(patchId, ex.Message);
        }
    }

    /// <summary>
    /// Compiles a pure C# (<c>.cs</c>) component or <c>[AwAuiPreview]</c> factory file into a standalone
    /// in-memory preview assembly (DLL + Portable PDB) for live preview — works for unbuilt projects,
    /// single-file pure C# components, and unsaved editor edits without rebuilding the whole project.
    /// </summary>
    public static HotPatchCompileResult CompileStandaloneCSharpPreview(
        string csharpText,
        string filePath,
        ProjectContext? project,
        IReadOnlyList<MetadataReference>? extraReferences = null)
    {
        string patchId = $"standalone_cs_{Environment.TickCount64:x}_{System.Threading.Interlocked.Increment(ref s_patchCounter)}";
        try
        {
            Preview.CSharpPreviewCandidate? candidate = Preview.CSharpPreviewDiscovery.FindPreviewType(csharpText, filePath);
            if (candidate is null || string.IsNullOrWhiteSpace(candidate.FullTypeName))
            {
                return Failure(patchId, "No previewable Component or [AwAuiPreview] type found in this C# file.");
            }

            string targetFullName = candidate.FullTypeName;

            var refs = new List<MetadataReference>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void AddRefIfNew(string dllPath)
            {
                if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath)) return;
                string name = Path.GetFileNameWithoutExtension(dllPath);
                if (seenNames.Add(name) && MetadataReferenceCache.TryGet(dllPath) is MetadataReference mr)
                    refs.Add(mr);
            }

            if (extraReferences is not null)
                refs.AddRange(extraReferences);

            if (project is not null)
            {
                foreach (string rp in project.ReferencePaths) AddRefIfNew(rp);
                if (!string.IsNullOrEmpty(project.TargetPath) && File.Exists(project.TargetPath))
                    AddRefIfNew(project.TargetPath!);
            }

            bool hasProjectBcl = seenNames.Contains("System.Runtime") || seenNames.Contains("System.Private.CoreLib") || seenNames.Contains("netstandard");
            bool hasAwauiUi = seenNames.Contains("AwAUI.UI");

            if (!hasAwauiUi)
            {
                string baseDir = AppContext.BaseDirectory;
                if (Directory.Exists(baseDir))
                {
                    foreach (string awauiDll in Directory.GetFiles(baseDir, "AwAUI*.dll"))
                        AddRefIfNew(awauiDll);
                }
                string? previewWorkerPath = Preview.PreviewOrchestrator.ResolvePreviewWorkerPath();
                string? previewDir = previewWorkerPath is not null ? Path.GetDirectoryName(previewWorkerPath) : null;
                if (!string.IsNullOrEmpty(previewDir) && Directory.Exists(previewDir))
                {
                    foreach (string awauiDll in Directory.GetFiles(previewDir!, "AwAUI*.dll"))
                        AddRefIfNew(awauiDll);
                }
            }

            if (!hasProjectBcl)
            {
                foreach (MetadataReference tpa in MetadataReferenceCache.GetDefaultTrustedReferences())
                {
                    if (tpa is PortableExecutableReference pe && !string.IsNullOrEmpty(pe.FilePath))
                    {
                        if (seenNames.Add(Path.GetFileNameWithoutExtension(pe.FilePath!)))
                            refs.Add(tpa);
                    }
                    else
                    {
                        refs.Add(tpa);
                    }
                }
            }

            var parseOpts = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
            const string implicitUsingsCode =
                "global using System;\n" +
                "global using System.Collections.Generic;\n" +
                "global using System.IO;\n" +
                "global using System.Linq;\n" +
                "global using System.Net.Http;\n" +
                "global using System.Threading;\n" +
                "global using System.Threading.Tasks;\n";

            var trees = new List<SyntaxTree>
            {
                CSharpSyntaxTree.ParseText(implicitUsingsCode, parseOpts, path: "ImplicitUsings.g.cs", encoding: Encoding.UTF8),
                CSharpSyntaxTree.ParseText(csharpText, parseOpts, path: filePath, encoding: Encoding.UTF8),
            };

            if (project is not null && !string.IsNullOrWhiteSpace(project.ProjectDir))
            {
                string globalUsingsFile = Path.Combine(project.ProjectDir, "GlobalUsings.cs");
                if (File.Exists(globalUsingsFile)
                    && !string.Equals(Path.GetFullPath(globalUsingsFile), Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        trees.Add(CSharpSyntaxTree.ParseText(
                            File.ReadAllText(globalUsingsFile),
                            parseOpts,
                            path: globalUsingsFile,
                            encoding: Encoding.UTF8));
                    }
                    catch { }
                }
            }

            var standaloneComp = CSharpCompilation.Create(
                $"AwAUI.StandaloneCSharpPreview.{patchId}",
                syntaxTrees: trees,
                references: refs,
                options: new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optimizationLevel: OptimizationLevel.Debug,
                    nullableContextOptions: NullableContextOptions.Enable,
                    allowUnsafe: true));

            using var dllMs = new MemoryStream();
            using var pdbMs = new MemoryStream();
            EmitResult emitResult = standaloneComp.Emit(dllMs, pdbMs, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            if (!emitResult.Success)
            {
                string errs = string.Join("\n", emitResult.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d => $"{d.Id}: {d.GetMessage()}"));
                return Failure(patchId, errs, csharpText);
            }

            string? twCss = null;
            string? twKey = null;
            if (project is not null && project.TailwindStylesheets.Count > 0)
            {
                try
                {
                    TailwindCompiler tw = project.GetTailwindCompiler();
                    var candidates = CandidateScanner.Extract(csharpText);
                    if (candidates.Count > 0)
                    {
                        twCss = tw.Build(candidates);
                        twKey = $"tailwind-hotreload:{project.AssemblyName}:{targetFullName}";
                    }
                }
                catch { }
            }

            return new HotPatchCompileResult(
                Ok: true,
                TargetTypeName: targetFullName,
                PatchId: patchId,
                DllBytes: dllMs.ToArray(),
                PdbBytes: pdbMs.ToArray(),
                ScopedCss: null,
                GlobalCss: null,
                OverrideStyles: false,
                TailwindCss: twCss,
                TailwindKey: twKey,
                Error: null,
                GeneratedPatchSource: csharpText);
        }
        catch (Exception ex)
        {
            return Failure(patchId, ex.Message);
        }
    }

    static string StripCodeBlocks(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            if (text[i] == '@' && i + 5 <= text.Length && text.AsSpan(i, 5).SequenceEqual("@code".AsSpan()))
            {
                int j = i + 5;
                while (j < text.Length && char.IsWhiteSpace(text[j])) j++;
                if (j < text.Length && text[j] == '{')
                {
                    int depth = 1;
                    j++;
                    while (j < text.Length && depth > 0)
                    {
                        if (text[j] == '{') depth++;
                        else if (text[j] == '}') depth--;
                        j++;
                    }
                    i = j;
                    continue;
                }
            }
            sb.Append(text[i++]);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Rewrites a compiled component partial class into a standalone static patch class:
    /// <c>public static global::AwAUI.UI.Node Build(global::AwAUI.UI.Component __rawSelf)</c>.
    /// </summary>
    static string TransformToPatchClass(
        string generatedCode,
        INamedTypeSymbol targetType,
        string patchId,
        string? styleScope,
        IReadOnlyList<string>? extraGlobalUsings = null,
        int? targetClassSpanStart = null,
        string? sourceLinePath = null)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(generatedCode, CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview));
        CompilationUnitSyntax root = tree.GetCompilationUnitRoot();

        ClassDeclarationSyntax? classDecl = targetClassSpanStart.HasValue
            ? root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.SpanStart == targetClassSpanStart.Value)
            : root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault();
        if (classDecl is null)
            throw new InvalidOperationException("No component class declaration found in generated C#.");

        string targetTypeGlobal = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

        // Index existing members on live targetType (including base chain!)
        var existingFields = new Dictionary<string, IFieldSymbol>(StringComparer.Ordinal);
        var existingConsts = new Dictionary<string, IFieldSymbol>(StringComparer.Ordinal);
        var existingProps = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
        var existingMethods = new Dictionary<string, List<IMethodSymbol>>(StringComparer.Ordinal);

        for (INamedTypeSymbol? cur = targetType; cur is not null; cur = cur.BaseType)
        {
            foreach (ISymbol m in cur.GetMembers())
            {
                switch (m)
                {
                    case IFieldSymbol f when !f.IsImplicitlyDeclared
                        && f.Name is not ("__StyleScope" or "StyleSheetSource" or "GlobalStyleSheetSource"):
                        if (f.IsConst)
                        {
                            if (!existingConsts.ContainsKey(f.Name))
                                existingConsts[f.Name] = f;
                        }
                        else if (!existingFields.ContainsKey(f.Name))
                        {
                            existingFields[f.Name] = f;
                        }
                        break;
                    case IPropertySymbol p when !p.IsIndexer && !existingProps.ContainsKey(p.Name):
                        existingProps[p.Name] = p;
                        break;
                    case IMethodSymbol meth when meth.MethodKind == MethodKind.Ordinary:
                        if (!existingMethods.TryGetValue(meth.Name, out var list))
                        {
                            list = new List<IMethodSymbol>();
                            existingMethods[meth.Name] = list;
                        }
                        list.Add(meth);
                        break;
                }
            }
        }

        // Inspect members declared inside the edited component class
        MethodDeclarationSyntax? buildMethod = null;
        var patchHelperMethods = new List<MethodDeclarationSyntax>();
        var patchHelperMethodMap = new Dictionary<string, MethodDeclarationSyntax>(StringComparer.Ordinal);
        var patchHelperProps = new Dictionary<string, PropertyDeclarationSyntax>(StringComparer.Ordinal);
        var newSlotFields = new Dictionary<string, (string TypeName, string Initializer)>(StringComparer.Ordinal);
        var patchStaticFields = new List<FieldDeclarationSyntax>();
        var patchStaticFieldNames = new HashSet<string>(StringComparer.Ordinal);
        var patchEventCacheLocals = new List<(string Name, string TypeName)>();
        var usedPrivateFieldAccessors = new Dictionary<string, IFieldSymbol>(StringComparer.Ordinal);
        var usedPrivatePropGetters = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
        var usedPrivatePropSetters = new Dictionary<string, IPropertySymbol>(StringComparer.Ordinal);
        var usedPrivateMethodAccessors = new Dictionary<string, IMethodSymbol>(StringComparer.Ordinal);

        foreach (MemberDeclarationSyntax member in classDecl.Members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax m when m.Identifier.ValueText == "Build" && m.ParameterList.Parameters.Count == 0:
                    buildMethod = m;
                    break;

                case MethodDeclarationSyntax m when !m.Modifiers.Any(mod => mod.IsKind(SyntaxKind.OverrideKeyword))
                    && m.Identifier.ValueText is not ("PropsEqual" or "AdoptProps" or "CanAdoptProps" or "OnMount" or "OnUnmount" or "OnNavigatedTo" or "OnNavigatedFrom" or "OnNavigatedBackTo" or "CanNavigateAway" or "Dispose"):
                    patchHelperMethods.Add(m);
                    patchHelperMethodMap[m.Identifier.ValueText] = m;
                    break;

                case PropertyDeclarationSyntax p when !p.Modifiers.Any(mod => mod.IsKind(SyntaxKind.OverrideKeyword))
                    && p.Identifier.ValueText is not ("ScopedStyleSheet" or "GlobalStyleSheet" or "StyleSheetSource" or "GlobalStyleSheetSource"):
                    // Handle computed / expression-bodied properties in @code / pure C# (e.g. `private string Label => ...;`)
                    if (p.ExpressionBody is not null || (p.AccessorList is not null && p.AccessorList.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null)))
                    {
                        patchHelperProps[p.Identifier.ValueText] = p;
                    }
                    break;

                case FieldDeclarationSyntax f:
                    bool isStatic = f.Modifiers.Any(mod => mod.IsKind(SyntaxKind.StaticKeyword) || mod.IsKind(SyntaxKind.ConstKeyword));
                    foreach (VariableDeclaratorSyntax v in f.Declaration.Variables)
                    {
                        string fname = v.Identifier.ValueText;
                        if (fname is "__StyleScope" or "StyleSheetSource" or "GlobalStyleSheetSource")
                            continue;

                        if (isStatic)
                        {
                            patchStaticFields.Add(f);
                            foreach (VariableDeclaratorSyntax sv in f.Declaration.Variables)
                                patchStaticFieldNames.Add(sv.Identifier.ValueText);
                            break;
                        }

                        if (fname.StartsWith("__hs", StringComparison.Ordinal) || fname.StartsWith("__hr", StringComparison.Ordinal))
                        {
                            patchEventCacheLocals.Add((fname, f.Declaration.Type.ToString()));
                            continue;
                        }

                        if (!existingFields.ContainsKey(fname))
                        {
                            // Newly added instance field (State<T> OR mutable int/string/etc.) -> HotReloadBox<T>!
                            string typeName = f.Declaration.Type.ToString();
                            string init = v.Initializer is not null
                                ? v.Initializer.Value.ToString()
                                : $"default({typeName})!";
                            newSlotFields[fname] = (typeName, init);
                        }
                    }
                    break;
            }
        }

        if (buildMethod is null)
            throw new InvalidOperationException("Generated component does not contain Build().");

        var rewriter = new InstanceMemberRewriter(
            targetType,
            existingFields,
            existingConsts,
            patchStaticFieldNames,
            existingProps,
            existingMethods,
            newSlotFields,
            patchHelperMethodMap,
            patchHelperProps,
            usedPrivateFieldAccessors,
            usedPrivatePropGetters,
            usedPrivatePropSetters,
            usedPrivateMethodAccessors);

        // Rewrite Build() body (block or expression-bodied), helper methods, and computed properties
        BlockSyntax? rewrittenBuildBody = buildMethod.Body is not null
            ? (BlockSyntax)rewriter.Visit(buildMethod.Body)!
            : null;
        ExpressionSyntax? rewrittenBuildExpr = buildMethod.Body is null && buildMethod.ExpressionBody is not null
            ? (ExpressionSyntax)rewriter.Visit(buildMethod.ExpressionBody.Expression)!
            : null;
        if (rewrittenBuildBody is null && rewrittenBuildExpr is null)
            throw new InvalidOperationException("Component Build() method has neither a body nor an expression body.");
        var rewrittenHelpers = new List<string>(patchHelperMethods.Count + patchHelperProps.Count);
        foreach (MethodDeclarationSyntax helper in patchHelperMethods)
        {
            rewrittenHelpers.Add(RewriteHelperMethod(helper, targetTypeGlobal, rewriter));
        }
        foreach (PropertyDeclarationSyntax prop in patchHelperProps.Values)
        {
            rewrittenHelpers.Add(RewriteHelperProperty(prop, targetTypeGlobal, rewriter));
        }

        // Collect all using directives from the generated unit + implicit usings + project global usings + ancestor namespaces
        var usings = new List<string>();
        var seenUsings = new HashSet<string>(StringComparer.Ordinal);
        void AddUsing(string uLine)
        {
            string trimmed = uLine.Trim();
            if (trimmed.StartsWith("global using ", StringComparison.Ordinal))
                trimmed = trimmed.Substring("global ".Length);
            if (!string.IsNullOrEmpty(trimmed) && seenUsings.Add(trimmed))
                usings.Add(trimmed);
        }

        // Restore lookup of nested types lost when lifting Build out of its component.
        if (targetType.GetTypeMembers().Length != 0)
            AddUsing($"using static {targetTypeGlobal};");

        AddUsing("using System;");
        AddUsing("using System.Collections.Generic;");
        AddUsing("using System.IO;");
        AddUsing("using System.Linq;");
        AddUsing("using System.Runtime.CompilerServices;");
        AddUsing("using System.Threading;");
        AddUsing("using System.Threading.Tasks;");

        if (extraGlobalUsings is not null)
        {
            foreach (string gu in extraGlobalUsings) AddUsing(gu);
        }

        foreach (UsingDirectiveSyntax u in root.DescendantNodes().OfType<UsingDirectiveSyntax>())
        {
            AddUsing(u.WithoutTrivia().ToFullString());
        }

        // In C#, a class inside `namespace A.B.C` automatically sees types in `A.B.C`, `A.B`, and `A`.
        // Since the hot-patch static class lives in the global namespace, import every enclosing namespace!
        for (INamespaceSymbol? curNs = targetType.ContainingNamespace;
             curNs is not null && !curNs.IsGlobalNamespace;
             curNs = curNs.ContainingNamespace)
        {
            string nsName = curNs.ToDisplayString();
            if (!string.IsNullOrEmpty(nsName))
                AddUsing($"using {nsName};");
        }

        var sb = new StringBuilder(4096);
        sb.AppendLine("// <auto-generated hot-reload patch/>");
        sb.AppendLine("#pragma warning disable");
        sb.AppendLine("#nullable disable");
        foreach (string u in usings) sb.AppendLine(u);

        sb.AppendLine();
        sb.Append("public static class AwAuiHotPatch_").Append(patchId).AppendLine();
        sb.AppendLine("{");

        if (!string.IsNullOrEmpty(styleScope))
        {
            sb.Append("    private const string __StyleScope = \"").Append(styleScope!.Replace("\"", "\\\"")).AppendLine("\";");
        }

        foreach (FieldDeclarationSyntax sf in patchStaticFields)
        {
            sb.Append("    ").AppendLine(sf.WithoutTrivia().ToFullString().Trim());
        }

        // Emit [UnsafeAccessor] shims for accessed private/protected fields & properties on the live target instance
        foreach (var kv in usedPrivateFieldAccessors)
        {
            IFieldSymbol f = kv.Value;
            string fieldType = f.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string declaringType = f.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string kind = f.IsStatic ? "StaticField" : "Field";
            sb.Append($"    [UnsafeAccessor(UnsafeAccessorKind.{kind}, Name = \"{f.Name}\")]")
              .AppendLine();
            sb.AppendLine($"    private static extern ref {fieldType} __hrField_{f.Name}({declaringType} target);");
        }

        foreach (var kv in usedPrivatePropGetters)
        {
            IPropertySymbol p = kv.Value;
            string propType = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string declaringType = p.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string kind = p.IsStatic ? "StaticMethod" : "Method";
            sb.AppendLine($"    [UnsafeAccessor(UnsafeAccessorKind.{kind}, Name = \"get_{p.Name}\")]");
            sb.AppendLine($"    private static extern {propType} __hrGet_{p.Name}({declaringType} target);");
        }

        foreach (var kv in usedPrivatePropSetters)
        {
            IPropertySymbol p = kv.Value;
            string propType = p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string declaringType = p.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string kind = p.IsStatic ? "StaticMethod" : "Method";
            sb.AppendLine($"    [UnsafeAccessor(UnsafeAccessorKind.{kind}, Name = \"set_{p.Name}\")]");
            sb.AppendLine($"    private static extern void __hrSet_{p.Name}({declaringType} target, {propType} value);");
        }

        foreach (var helper in rewriter.PropertyUpdates.Values) sb.AppendLine(helper);

        foreach (var kv in usedPrivateMethodAccessors)
        {
            IMethodSymbol m = kv.Value;
            string retType = m.ReturnsVoid ? "void" : m.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string declaringType = m.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string kind = m.IsStatic ? "StaticMethod" : "Method";
            var parms = new List<string> { $"{declaringType} target" };
            for (int pi = 0; pi < m.Parameters.Length; pi++)
            {
                IParameterSymbol ps = m.Parameters[pi];
                parms.Add($"{ps.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)} p{pi}");
            }
            sb.AppendLine($"    [UnsafeAccessor(UnsafeAccessorKind.{kind}, Name = \"{m.Name}\")]");
            sb.AppendLine($"    private static extern {retType} __hrCall_{m.Name}({string.Join(", ", parms)});");
        }

        // Emit Build(Component __rawSelf) entry point preserving #line directives!
        sb.AppendLine();
        sb.AppendLine("    public static global::AwAUI.UI.Node Build(global::AwAUI.UI.Component __rawSelf)");
        sb.AppendLine("    {");
        sb.AppendLine($"        var __self = ({targetTypeGlobal})__rawSelf;");
        foreach (var ec in patchEventCacheLocals)
            sb.AppendLine($"        {ec.TypeName} {ec.Name} = default;");
        if (!string.IsNullOrEmpty(sourceLinePath))
        {
            int startLine = (buildMethod.Body is not null
                ? buildMethod.Body.OpenBraceToken.GetLocation()
                : buildMethod.ExpressionBody!.ArrowToken.GetLocation()).GetLineSpan().StartLinePosition.Line + 1;
            sb.Append("#line ").Append(startLine).Append(" \"").Append(sourceLinePath!.Replace("\\", "\\\\").Replace("\"", "\\\"")).AppendLine("\"");
        }
        if (rewrittenBuildBody is not null)
        {
            foreach (StatementSyntax stmt in rewrittenBuildBody.Statements)
                sb.AppendLine(stmt.ToFullString());
        }
        else
        {
            sb.Append("        return ").Append(rewrittenBuildExpr!.ToFullString()).AppendLine(";");
        }
        if (!string.IsNullOrEmpty(sourceLinePath))
            sb.AppendLine("#line default");
        sb.AppendLine("    }");

        foreach (string helperCode in rewrittenHelpers)
        {
            sb.AppendLine();
            sb.AppendLine(helperCode);
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    static string RewriteHelperMethod(MethodDeclarationSyntax method, string targetTypeGlobal, InstanceMemberRewriter rewriter)
    {
        bool isStatic = method.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword));
        bool isAsync = method.Modifiers.Any(m => m.IsKind(SyntaxKind.AsyncKeyword));

        string asyncMod = isAsync ? "async " : string.Empty;
        string retType = method.ReturnType.ToString();
        string name = method.Identifier.ValueText;
        string typeParams = method.TypeParameterList?.ToString() ?? string.Empty;

        var paramList = new List<string>();
        if (!isStatic) paramList.Add($"{targetTypeGlobal} __self");
        foreach (ParameterSyntax p in method.ParameterList.Parameters)
            paramList.Add(p.ToString());

        string bodyText;
        if (method.Body is not null)
        {
            var visited = (BlockSyntax)rewriter.Visit(method.Body)!;
            bodyText = visited.ToFullString();
        }
        else if (method.ExpressionBody is not null)
        {
            var visited = (ArrowExpressionClauseSyntax)rewriter.Visit(method.ExpressionBody)!;
            bodyText = visited.ToFullString() + ";";
        }
        else
        {
            bodyText = "{ }";
        }

        return $"    private static {asyncMod}{retType} __hrPatch_{name}{typeParams}({string.Join(", ", paramList)})\n    {bodyText}";
    }

    static string RewriteHelperProperty(PropertyDeclarationSyntax prop, string targetTypeGlobal, InstanceMemberRewriter rewriter)
    {
        string retType = prop.Type.ToString();
        string name = prop.Identifier.ValueText;
        if (prop.ExpressionBody is not null)
        {
            var visited = (ArrowExpressionClauseSyntax)rewriter.Visit(prop.ExpressionBody)!;
            return $"    private static {retType} __hrPatchProp_{name}({targetTypeGlobal} __self) {visited.ToFullString()};";
        }
        AccessorDeclarationSyntax? getter = prop.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        if (getter?.Body is not null)
        {
            var visited = (BlockSyntax)rewriter.Visit(getter.Body)!;
            return $"    private static {retType} __hrPatchProp_{name}({targetTypeGlobal} __self)\n    {visited.ToFullString()}";
        }
        if (getter?.ExpressionBody is not null)
        {
            var visited = (ArrowExpressionClauseSyntax)rewriter.Visit(getter.ExpressionBody)!;
            return $"    private static {retType} __hrPatchProp_{name}({targetTypeGlobal} __self) {visited.ToFullString()};";
        }
        return $"    private static {retType} __hrPatchProp_{name}({targetTypeGlobal} __self) => default!;";
    }

    static HotPatchCompileResult Failure(string patchId, string error, string? generatedSource = null) =>
        new(false, null, patchId, null, null, null, null, false, null, null, error, generatedSource, IsNotComponent: false);

    static HotPatchCompileResult NotComponent(string patchId) =>
        new(false, null, patchId, null, null, null, null, false, null, null, null, null, IsNotComponent: true);

    static string RoslynIntelliSensePathToUri(string path)
    {
        try { return new Uri(Path.GetFullPath(path)).AbsoluteUri; }
        catch { return "file:///" + path.Replace('\\', '/').TrimStart('/'); }
    }

    /// <summary>
    /// Rewrites unqualified / <c>this.</c>-qualified member accesses inside <c>Build()</c> and
    /// <c>@code</c> helper methods so they operate on <c>__self</c> using <c>[UnsafeAccessor]</c>
    /// or <c>HotReloadRegistry.GetOrAddSlot</c>.
    /// </summary>
    sealed class InstanceMemberRewriter : CSharpSyntaxRewriter
    {
        readonly INamedTypeSymbol _targetType;
        readonly Dictionary<string, IFieldSymbol> _existingFields;
        readonly Dictionary<string, IFieldSymbol> _existingConsts;
        readonly HashSet<string> _patchStaticFieldNames;
        readonly Dictionary<string, IPropertySymbol> _existingProps;
        readonly Dictionary<string, List<IMethodSymbol>> _existingMethods;
        readonly Dictionary<string, (string TypeName, string Initializer)> _newSlotFields;
        readonly Dictionary<string, MethodDeclarationSyntax> _patchHelperMethods;
        readonly Dictionary<string, PropertyDeclarationSyntax> _patchHelperProps;
        readonly Dictionary<string, IFieldSymbol> _usedPrivateFields;
        readonly Dictionary<string, IPropertySymbol> _usedPrivatePropGetters;
        readonly Dictionary<string, IPropertySymbol> _usedPrivatePropSetters;
        readonly Dictionary<string, IMethodSymbol> _usedPrivateMethods;

        public InstanceMemberRewriter(
            INamedTypeSymbol targetType,
            Dictionary<string, IFieldSymbol> existingFields,
            Dictionary<string, IFieldSymbol> existingConsts,
            HashSet<string> patchStaticFieldNames,
            Dictionary<string, IPropertySymbol> existingProps,
            Dictionary<string, List<IMethodSymbol>> existingMethods,
            Dictionary<string, (string TypeName, string Initializer)> newSlotFields,
            Dictionary<string, MethodDeclarationSyntax> patchHelperMethods,
            Dictionary<string, PropertyDeclarationSyntax> patchHelperProps,
            Dictionary<string, IFieldSymbol> usedPrivateFields,
            Dictionary<string, IPropertySymbol> usedPrivatePropGetters,
            Dictionary<string, IPropertySymbol> usedPrivatePropSetters,
            Dictionary<string, IMethodSymbol> usedPrivateMethods)
        {
            _targetType = targetType;
            _existingFields = existingFields;
            _existingConsts = existingConsts;
            _patchStaticFieldNames = patchStaticFieldNames;
            _existingProps = existingProps;
            _existingMethods = existingMethods;
            _newSlotFields = newSlotFields;
            _patchHelperMethods = patchHelperMethods;
            _patchHelperProps = patchHelperProps;
            _usedPrivateFields = usedPrivateFields;
            _usedPrivatePropGetters = usedPrivatePropGetters;
            _usedPrivatePropSetters = usedPrivatePropSetters;
            _usedPrivateMethods = usedPrivateMethods;
        }

        public override SyntaxNode? VisitThisExpression(ThisExpressionSyntax node) =>
            SyntaxFactory.IdentifierName("__self").WithTriviaFrom(node);

        public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
        {
            // Rewrite `this.<member>` for private/protected fields, properties, new slots, and computed properties
            if (node.Expression is ThisExpressionSyntax)
            {
                string name = node.Name.Identifier.ValueText;
                if (_newSlotFields.TryGetValue(name, out var slot))
                {
                    return SyntaxFactory.ParseExpression(
                        $"(global::AwAUI.UI.HotReload.HotReloadRegistry.GetOrAddBox<{slot.TypeName}>(__self, \"{name}\", static () => {slot.Initializer}).Value)")
                        .WithTriviaFrom(node);
                }
                if (_patchHelperProps.ContainsKey(name))
                {
                    return SyntaxFactory.ParseExpression($"__hrPatchProp_{name}(__self)").WithTriviaFrom(node);
                }
                if (_existingFields.TryGetValue(name, out IFieldSymbol? field)
                    && (field.DeclaredAccessibility != Accessibility.Public || field.IsStatic))
                {
                    _usedPrivateFields[name] = field;
                    return SyntaxFactory.ParseExpression($"__hrField_{name}(__self)").WithTriviaFrom(node);
                }
                if (_existingProps.TryGetValue(name, out IPropertySymbol? prop)
                    && (prop.DeclaredAccessibility != Accessibility.Public || prop.IsStatic)
                    && prop.GetMethod is not null)
                {
                    _usedPrivatePropGetters[name] = prop;
                    return SyntaxFactory.ParseExpression($"__hrGet_{name}(__self)").WithTriviaFrom(node);
                }
            }
            return base.VisitMemberAccessExpression(node);
        }

        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
        {
            // Rewrite direct calls to edited `@code` helper methods: Foo(a, b) -> __hrPatch_Foo(__self, a, b)
            if (node.Expression is IdentifierNameSyntax id && _patchHelperMethods.TryGetValue(id.Identifier.ValueText, out MethodDeclarationSyntax? helper))
            {
                bool isStatic = helper.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword));
                var visitedArgs = (ArgumentListSyntax)Visit(node.ArgumentList)!;
                var newArgs = isStatic
                    ? visitedArgs.Arguments
                    : visitedArgs.Arguments.Insert(0, SyntaxFactory.Argument(SyntaxFactory.IdentifierName("__self")));
                return node
                    .WithExpression(SyntaxFactory.IdentifierName("__hrPatch_" + id.Identifier.ValueText).WithTriviaFrom(id))
                    .WithArgumentList(visitedArgs.WithArguments(newArgs));
            }

            if (node.Expression is MemberAccessExpressionSyntax ma
                && ma.Expression is ThisExpressionSyntax
                && _patchHelperMethods.TryGetValue(ma.Name.Identifier.ValueText, out MethodDeclarationSyntax? thisHelper))
            {
                bool isStatic = thisHelper.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword));
                var visitedArgs = (ArgumentListSyntax)Visit(node.ArgumentList)!;
                var newArgs = isStatic
                    ? visitedArgs.Arguments
                    : visitedArgs.Arguments.Insert(0, SyntaxFactory.Argument(SyntaxFactory.IdentifierName("__self")));
                return node
                    .WithExpression(SyntaxFactory.IdentifierName("__hrPatch_" + ma.Name.Identifier.ValueText).WithTriviaFrom(ma))
                    .WithArgumentList(visitedArgs.WithArguments(newArgs));
            }

            // Rewrite calls to existing private/protected methods (e.g. declared in .awaui.cs code-behind!) via [UnsafeAccessor]
            if (node.Expression is IdentifierNameSyntax privId
                && _existingMethods.TryGetValue(privId.Identifier.ValueText, out List<IMethodSymbol>? overloads))
            {
                int argCount = node.ArgumentList.Arguments.Count;
                IMethodSymbol? privMatch = overloads.FirstOrDefault(m =>
                    !m.IsStatic && m.DeclaredAccessibility != Accessibility.Public && m.Parameters.Length == argCount && !m.IsGenericMethod);
                if (privMatch is not null)
                {
                    _usedPrivateMethods[privMatch.Name] = privMatch;
                    var visitedArgs = (ArgumentListSyntax)Visit(node.ArgumentList)!;
                    var newArgs = visitedArgs.Arguments.Insert(0, SyntaxFactory.Argument(SyntaxFactory.IdentifierName("__self")));
                    return node
                        .WithExpression(SyntaxFactory.IdentifierName("__hrCall_" + privMatch.Name).WithTriviaFrom(privId))
                        .WithArgumentList(visitedArgs.WithArguments(newArgs));
                }
            }

            return base.VisitInvocationExpression(node);
        }

        public Dictionary<string, string> PropertyUpdates { get; } = new(StringComparer.Ordinal);

        public override SyntaxNode? VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node) =>
            RewriteUpdate(node.Operand, node.OperatorToken.Text, postfix: true)?.WithTriviaFrom(node)
                ?? base.VisitPostfixUnaryExpression(node);

        public override SyntaxNode? VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node) =>
            RewriteUpdate(node.Operand, node.OperatorToken.Text, postfix: false)?.WithTriviaFrom(node)
                ?? base.VisitPrefixUnaryExpression(node);

        ExpressionSyntax? RewriteUpdate(ExpressionSyntax operand, string op, bool postfix)
        {
            if (op is not ("++" or "--")) return null;
            string? name = operand switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } ma => ma.Name.Identifier.ValueText,
                _ => null,
            };
            if (name is null || !_existingProps.TryGetValue(name, out var prop)
                || prop.GetMethod is null || prop.SetMethod is null
                || (!prop.IsStatic && prop.GetMethod.DeclaredAccessibility == Accessibility.Public
                    && prop.SetMethod.DeclaredAccessibility == Accessibility.Public)) return null;

            // A getter call isn't an lvalue. Update a local once, then write it back, preserving
            // the expression result for both prefix and postfix forms.
            _usedPrivatePropGetters[name] = _usedPrivatePropSetters[name] = prop;
            string helper = $"__hr{(postfix ? "Post" : "Pre")}{(op == "++" ? "Inc" : "Dec")}_{name}";
            string type = prop.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string target = _targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            string update = postfix ? $"value{op}" : $"{op}value";
            PropertyUpdates[helper] = $$"""
                    private static {{type}} {{helper}}({{target}} self)
                    {
                        var value = __hrGet_{{name}}(self);
                        var result = {{update}};
                        __hrSet_{{name}}(self, value);
                        return result;
                    }
                """;
            return SyntaxFactory.ParseExpression($"{helper}(__self)");
        }

        public override SyntaxNode? VisitAssignmentExpression(AssignmentExpressionSyntax node)
        {
            // Handle `privateProp = val` and `this.privateProp = val` -> `__hrSet_privateProp(__self, val)`
            string? propName = node.Left switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } ma => ma.Name.Identifier.ValueText,
                _ => null,
            };
            if (node.IsKind(SyntaxKind.SimpleAssignmentExpression)
                && propName is not null
                && _existingProps.TryGetValue(propName, out IPropertySymbol? prop)
                && prop.SetMethod is not null
                && prop.SetMethod.DeclaredAccessibility != Accessibility.Public)
            {
                _usedPrivatePropSetters[prop.Name] = prop;
                var right = (ExpressionSyntax)Visit(node.Right)!;
                return SyntaxFactory.ParseExpression($"__hrSet_{prop.Name}(__self, {right})").WithTriviaFrom(node);
            }

            return base.VisitAssignmentExpression(node);
        }

        public override SyntaxNode? VisitIdentifierName(IdentifierNameSyntax node)
        {
            string name = node.Identifier.ValueText;

            // Don't rewrite member access RHS (foo.Bar), object initializer LHS (new X { Prop = 1 }), named args (arg: val), or type names
            if (node.Parent is MemberAccessExpressionSyntax ma && ma.Name == node)
                return node;
            if (node.Parent is AssignmentExpressionSyntax assign && assign.Left == node && assign.Parent is InitializerExpressionSyntax)
                return node;
            if (node.Parent is NameColonSyntax)
                return node;
            if (node.Parent is VariableDeclarationSyntax vd && vd.Type == node)
                return node;
            if (node.Parent is ObjectCreationExpressionSyntax oc && oc.Type == node)
                return node;
            if (node.Parent is ParameterSyntax ps && ps.Type == node)
                return node;

            // 0. Static/const fields emitted directly on the patch class (e.g. __StyleScope or `@code` consts)
            if (name is "__StyleScope" or "StyleSheetSource" or "GlobalStyleSheetSource" || _patchStaticFieldNames.Contains(name))
                return node;

            // 1. Newly added field during debug session -> HotReloadBox<T>.Value (supports mutable int/string/State<T>!)
            if (_newSlotFields.TryGetValue(name, out var slot))
            {
                if (node.Parent is ArgumentSyntax arg && arg.RefKindKeyword.IsKind(SyntaxKind.RefKeyword))
                    return node;

                return SyntaxFactory.ParseExpression(
                    $"(global::AwAUI.UI.HotReload.HotReloadRegistry.GetOrAddBox<{slot.TypeName}>(__self, \"{name}\", static () => {slot.Initializer}).Value)")
                    .WithTriviaFrom(node);
            }

            // 2. Edited computed property in `@code` -> `__hrPatchProp_Name(__self)`
            if (_patchHelperProps.ContainsKey(name))
            {
                return SyntaxFactory.ParseExpression($"__hrPatchProp_{name}(__self)").WithTriviaFrom(node);
            }

            // 3. Method group reference to edited @code helper (supports 0-arg Action AND typed Event handlers like `(PointerEvent e)`!)
            if (_patchHelperMethods.TryGetValue(name, out MethodDeclarationSyntax? helper))
            {
                return BuildMethodGroupLambda(helper).WithTriviaFrom(node);
            }

            // 3b. Existing `const` field from code-behind (`.awaui.cs`) — `const` has no CLR field slot for [UnsafeAccessor]!
            if (_existingConsts.TryGetValue(name, out IFieldSymbol? constField))
            {
                if (constField.DeclaredAccessibility == Accessibility.Public)
                    return SyntaxFactory.ParseExpression($"{constField.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}.{name}").WithTriviaFrom(node);
                if (constField.HasConstantValue)
                {
                    string fallbackLiteral = $"default({constField.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)})";
                    string lit = constField.ConstantValue is null
                        ? fallbackLiteral
                        : SymbolDisplay.FormatPrimitive(constField.ConstantValue, quoteStrings: true, useHexadecimalNumbers: false) ?? fallbackLiteral;
                    return SyntaxFactory.ParseExpression(lit).WithTriviaFrom(node);
                }
            }

            // 4. Existing instance field on target component
            if (_existingFields.TryGetValue(name, out IFieldSymbol? field))
            {
                if (field.DeclaredAccessibility == Accessibility.Public && !field.IsStatic)
                    return SyntaxFactory.ParseExpression($"__self.{name}").WithTriviaFrom(node);

                _usedPrivateFields[name] = field;
                return SyntaxFactory.ParseExpression($"__hrField_{name}(__self)").WithTriviaFrom(node);
            }

            // 5. Existing property on target component
            if (_existingProps.TryGetValue(name, out IPropertySymbol? prop))
            {
                if (prop.DeclaredAccessibility == Accessibility.Public && !prop.IsStatic)
                    return SyntaxFactory.ParseExpression($"__self.{name}").WithTriviaFrom(node);

                if (prop.GetMethod is not null)
                {
                    _usedPrivatePropGetters[name] = prop;
                    return SyntaxFactory.ParseExpression($"__hrGet_{name}(__self)").WithTriviaFrom(node);
                }
            }

            // 6. Existing public instance method on target component (e.g., StateHasChanged, Use<T>, public handlers)
            if (_existingMethods.TryGetValue(name, out List<IMethodSymbol>? methods)
                && methods.Any(m => !m.IsStatic && m.DeclaredAccessibility == Accessibility.Public))
            {
                return SyntaxFactory.ParseExpression($"__self.{name}").WithTriviaFrom(node);
            }

            // 7. Existing private/protected method group on target component (e.g. code-behind `.awaui.cs` handler)
            if (_existingMethods.TryGetValue(name, out List<IMethodSymbol>? privMethods))
            {
                IMethodSymbol? pm = privMethods.FirstOrDefault(m => !m.IsStatic && m.DeclaredAccessibility != Accessibility.Public && !m.IsGenericMethod);
                if (pm is not null)
                {
                    _usedPrivateMethods[pm.Name] = pm;
                    return BuildPrivateMethodSymbolLambda(pm).WithTriviaFrom(node);
                }
            }

            return base.VisitIdentifierName(node);
        }

        static ExpressionSyntax BuildMethodGroupLambda(MethodDeclarationSyntax helper)
        {
            string name = helper.Identifier.ValueText;
            bool isStatic = helper.Modifiers.Any(m => m.IsKind(SyntaxKind.StaticKeyword));
            var parms = helper.ParameterList.Parameters;
            bool isVoid = helper.ReturnType is PredefinedTypeSyntax pt && pt.Keyword.IsKind(SyntaxKind.VoidKeyword);

            var paramDecls = new List<string>(parms.Count);
            var callArgs = new List<string>(parms.Count + 1);
            var typeArgs = new List<string>(parms.Count + 1);
            if (!isStatic) callArgs.Add("__self");

            for (int i = 0; i < parms.Count; i++)
            {
                string pType = parms[i].Type?.ToString() ?? "object";
                paramDecls.Add($"{pType} __p{i}");
                callArgs.Add($"__p{i}");
                typeArgs.Add(pType);
            }

            string delegateType;
            if (isVoid)
            {
                delegateType = typeArgs.Count == 0
                    ? "global::System.Action"
                    : $"global::System.Action<{string.Join(", ", typeArgs)}>";
            }
            else
            {
                typeArgs.Add(helper.ReturnType.ToString());
                delegateType = $"global::System.Func<{string.Join(", ", typeArgs)}>";
            }

            return SyntaxFactory.ParseExpression($"(({delegateType})(({string.Join(", ", paramDecls)}) => __hrPatch_{name}({string.Join(", ", callArgs)})))");
        }

        static ExpressionSyntax BuildPrivateMethodSymbolLambda(IMethodSymbol pm)
        {
            var paramDecls = new List<string>(pm.Parameters.Length);
            var callArgs = new List<string>(pm.Parameters.Length + 1) { "__self" };
            var typeArgs = new List<string>(pm.Parameters.Length + 1);
            for (int i = 0; i < pm.Parameters.Length; i++)
            {
                string pType = pm.Parameters[i].Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                paramDecls.Add($"{pType} __p{i}");
                callArgs.Add($"__p{i}");
                typeArgs.Add(pType);
            }

            string delegateType = pm.ReturnsVoid
                ? (typeArgs.Count == 0 ? "global::System.Action" : $"global::System.Action<{string.Join(", ", typeArgs)}>")
                : $"global::System.Func<{string.Join(", ", typeArgs.Append(pm.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))}>";

            return SyntaxFactory.ParseExpression($"(({delegateType})(({string.Join(", ", paramDecls)}) => __hrCall_{pm.Name}({string.Join(", ", callArgs)})))");
        }

        public override SyntaxNode? VisitArgument(ArgumentSyntax node)
        {
            // Simplify `EventHandlers.Wrap(ref __hs0, ref __hr0, handler)` when __hs0/__hr0 are newly emitted
            if (node.RefKindKeyword.IsKind(SyntaxKind.RefKeyword)
                && node.Expression is IdentifierNameSyntax id
                && _newSlotFields.ContainsKey(id.Identifier.ValueText))
            {
                // Redirect ref cache to a harmless static dummy per-site or pass through
                return node;
            }
            return base.VisitArgument(node);
        }
    }

    static IReadOnlyList<string> CollectProjectGlobalUsings(CSharpCompilation? compilation)
    {
        if (compilation is null) return Array.Empty<string>();
        var list = new List<string>();
        foreach (SyntaxTree tree in compilation.SyntaxTrees)
        {
            if (tree.GetRoot() is not CompilationUnitSyntax cu) continue;
            foreach (UsingDirectiveSyntax u in cu.Usings)
            {
                if (u.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword))
                {
                    list.Add(u.WithoutTrivia().ToFullString().Trim());
                }
            }
        }
        return list;
    }
}
