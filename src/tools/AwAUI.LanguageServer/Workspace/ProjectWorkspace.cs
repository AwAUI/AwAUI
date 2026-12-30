using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;
using AwAUI.Markup.Compiler;
using AwAUI.Markup.Compiler.Analysis;
using AwAUI.Markup.Compiler.CodeGen;
using AwAUI.Markup.Compiler.Syntax;
using AwAUI.Tailwind;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using MarkupSyntaxNode = AwAUI.Markup.Compiler.Syntax.SyntaxNode;

namespace AwAUI.LanguageServer.Workspace;

/// <summary>Metadata about a discoverable AwAUI component or element type from Roslyn.</summary>
public sealed record ComponentSymbolSummary(
    string Name,
    string FullName,
    string Namespace,
    int TypeParameterCount,
    IReadOnlyList<string> TypeParameterNames,
    bool IsElement,
    string? Documentation,
    string? SourceFilePath,
    IReadOnlyList<ComponentPropSummary> Props);

public sealed record ComponentPropSummary(
    string Name,
    string TypeDisplay,
    PropKind Kind,
    bool IsRequired,
    string? Documentation,
    string? DeclaringFilePath,
    int DeclaringLine,
    int DeclaringColumn,
    IReadOnlyList<string>? EnumValues = null,
    string? EnumTypeName = null);

/// <summary>Compiled projection snapshot for a single <c>.awaui</c> document.</summary>
public sealed class ProjectedDocument
{
    public ProjectedDocument(
        string uri,
        string? filePath,
        string text,
        MarkupCompilation compilation,
        SourceMapper mapper,
        SyntaxTree? syntaxTree,
        CSharpCompilation? roslynCompilation,
        ProjectContext? project,
        IReadOnlyList<string> effectiveImports,
        ComponentClassInfo? classInfo = null)
    {
        Uri = uri;
        FilePath = filePath;
        Text = text;
        Compilation = compilation;
        Mapper = mapper;
        SyntaxTree = syntaxTree;
        RoslynCompilation = roslynCompilation;
        Project = project;
        EffectiveImports = effectiveImports;
        ClassInfo = classInfo;
    }

    public string Uri { get; }
    public string? FilePath { get; }
    public string Text { get; }
    public MarkupCompilation Compilation { get; }
    public SourceMapper Mapper { get; }
    public SyntaxTree? SyntaxTree { get; }
    public CSharpCompilation? RoslynCompilation { get; }
    public ProjectContext? Project { get; }
    public IReadOnlyList<string> EffectiveImports { get; }
    public ComponentClassInfo? ClassInfo { get; }

    public SemanticModel? GetSemanticModel() =>
        RoslynCompilation is not null && SyntaxTree is not null
            ? RoslynCompilation.GetSemanticModel(SyntaxTree)
            : null;
}

/// <summary>Evaluated design-time context for a single <c>.csproj</c> project.</summary>
public sealed class ProjectContext
{
    static readonly string[] DefaultBuiltInNamespaces = { "AwAUI.Controls", "AwAUI.Controls.Primitives" };

    readonly object _sync = new();
    readonly Dictionary<string, string> _csTexts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _awauiTexts = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _importsByDir = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _cssBuffers = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, SyntaxTree> _csTrees = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (SyntaxTree Tree, string SourceText)> _reactiveTrees = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (SyntaxTree Tree, string FullTypeKey, string SkeletonText)> _awauiSkeletons = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _componentSourceFiles = new(StringComparer.Ordinal);
    static readonly CSharpParseOptions ParseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);

    CSharpCompilation? _baseCompilation;
    IReadOnlyList<ComponentSymbolSummary>? _discoverableComponents;
    TailwindCompiler? _tailwindCompiler;
    TailwindIntrospection? _tailwindIntrospection;

    public ProjectContext(
        string projectPath,
        string rootNamespace,
        string assemblyName,
        string targetFramework,
        string? targetPath,
        IReadOnlyList<string> extraMarkupNamespaces,
        IReadOnlyList<string> builtInMarkupNamespaces,
        IReadOnlyList<string> referencePaths,
        IReadOnlyList<string> compileFiles,
        IReadOnlyList<string> awauiFiles,
        IReadOnlyList<string> importsFiles,
        IReadOnlyList<string> tailwindStylesheets,
        IReadOnlyList<string> globalStylesheets,
        bool isFallback = false,
        IReadOnlyList<string>? runtimeReferencePaths = null,
        bool implicitUsingsEnabled = false)
    {
        ProjectPath = Path.GetFullPath(projectPath);
        ProjectDir = Path.GetDirectoryName(ProjectPath) ?? string.Empty;
        RootNamespace = string.IsNullOrWhiteSpace(rootNamespace)
            ? Path.GetFileNameWithoutExtension(ProjectPath)
            : rootNamespace;
        AssemblyName = string.IsNullOrWhiteSpace(assemblyName) ? RootNamespace : assemblyName;
        TargetFramework = targetFramework;
        TargetPath = targetPath;
        ExtraMarkupNamespaces = extraMarkupNamespaces;
        BuiltInMarkupNamespaces = builtInMarkupNamespaces;
        ReferencePaths = referencePaths;
        RuntimeReferencePaths = runtimeReferencePaths ?? FilterRuntimeReferencePaths(referencePaths);
        TailwindStylesheets = tailwindStylesheets;
        GlobalStylesheets = globalStylesheets;
        IsFallback = isFallback;
        ImplicitUsingsEnabled = implicitUsingsEnabled;
        CreatedUtc = DateTime.UtcNow;
        LastStaleCheckUtc = CreatedUtc;
        ProjectFileTimestampUtc = SafeGetLastWriteTimeUtc(ProjectPath);
        AssetsFileTimestampUtc = SafeGetLastWriteTimeUtc(Path.Combine(ProjectDir, "obj", "project.assets.json"));

        foreach (string f in compileFiles)
        {
            if (File.Exists(f))
                _csTexts[Path.GetFullPath(f)] = SafeReadAllText(f);
        }

        foreach (string f in awauiFiles)
        {
            if (File.Exists(f))
                _awauiTexts[Path.GetFullPath(f)] = SafeReadAllText(f);
        }

        foreach (string f in importsFiles)
        {
            if (File.Exists(f))
            {
                string dir = Path.GetDirectoryName(Path.GetFullPath(f)) ?? string.Empty;
                _importsByDir[dir] = SafeReadAllText(f);
            }
        }
    }

    public string ProjectPath { get; }
    public string ProjectDir { get; }
    public bool IsFallback { get; }
    public bool ImplicitUsingsEnabled { get; }
    public DateTime CreatedUtc { get; }
    public DateTime ProjectFileTimestampUtc { get; }
    public DateTime AssetsFileTimestampUtc { get; }
    internal DateTime LastStaleCheckUtc { get; set; }

    internal static DateTime SafeGetLastWriteTimeUtc(string path)
    {
        try { return !string.IsNullOrEmpty(path) && File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue; }
        catch { return DateTime.MinValue; }
    }
    public string RootNamespace { get; }
    public string AssemblyName { get; }
    public string TargetFramework { get; }
    public string? TargetPath { get; }
    public IReadOnlyList<string> ExtraMarkupNamespaces { get; }
    public IReadOnlyList<string> BuiltInMarkupNamespaces { get; }
    public IReadOnlyList<string> ReferencePaths { get; }
    /// <summary>Runtime implementation assembly paths (copy-local DLLs, excluding compile-time <c>ref/</c> assemblies).</summary>
    public IReadOnlyList<string> RuntimeReferencePaths { get; }
    public IReadOnlyList<string> TailwindStylesheets { get; }
    public IReadOnlyList<string> GlobalStylesheets { get; }

    public IReadOnlyDictionary<string, string> ComponentSourceFiles
    {
        get
        {
            lock (_sync)
            {
                EnsureBaseCompilationLocked();
                return new Dictionary<string, string>(_componentSourceFiles, StringComparer.Ordinal);
            }
        }
    }

    public TailwindIntrospection GetTailwindIntrospection()
    {
        lock (_sync)
        {
            if (_tailwindIntrospection is not null)
                return _tailwindIntrospection;

            _tailwindCompiler = CreateTailwindCompilerLocked();
            _tailwindIntrospection = _tailwindCompiler.Introspection;
            return _tailwindIntrospection;
        }
    }

    public TailwindCompiler GetTailwindCompiler()
    {
        lock (_sync)
        {
            if (_tailwindCompiler is null)
            {
                _tailwindCompiler = CreateTailwindCompilerLocked();
                _tailwindIntrospection = _tailwindCompiler.Introspection;
            }
            return _tailwindCompiler;
        }
    }

    public void InvalidateStyles()
    {
        lock (_sync)
        {
            _tailwindCompiler = null;
            _tailwindIntrospection = null;
        }
    }

    public bool UpdateBuffer(string filePath, string text)
    {
        string full = Path.GetFullPath(filePath);
        if (!string.IsNullOrEmpty(ProjectDir) && WorkspaceManager.IsIgnoredBuildPath(full, ProjectDir))
            return false;

        lock (_sync)
        {
            if (full.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetFileName(full), "_Imports.awaui", StringComparison.OrdinalIgnoreCase))
                {
                    string dir = Path.GetDirectoryName(full) ?? string.Empty;
                    if (_importsByDir.TryGetValue(dir, out string? prevImports) && string.Equals(prevImports, text, StringComparison.Ordinal))
                        return false;
                    _importsByDir[dir] = text;
                    _awauiSkeletons.Clear();
                    _reactiveTrees.Clear();
                    _baseCompilation = null;
                    _discoverableComponents = null;
                    return true;
                }
                else
                {
                    if (_awauiTexts.TryGetValue(full, out string? prevText) && string.Equals(prevText, text, StringComparison.Ordinal))
                        return false;
                    _awauiTexts[full] = text;
                    UpdateAwauiSkeletonIncrementalLocked(full, text);
                    return true;
                }
            }
            else if (full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                if (_csTexts.TryGetValue(full, out string? prevCs) && string.Equals(prevCs, text, StringComparison.Ordinal))
                    return false;
                _csTexts[full] = text;
                SyntaxTree newTree = CSharpSyntaxTree.ParseText(text, ParseOptions, full);
                if (_baseCompilation is not null)
                {
                    _baseCompilation = _csTrees.TryGetValue(full, out SyntaxTree? oldTree)
                        ? _baseCompilation.ReplaceSyntaxTree(oldTree, newTree)
                        : _baseCompilation.AddSyntaxTrees(newTree);
                }
                _csTrees[full] = newTree;
                if (_baseCompilation is not null)
                    SyncReactiveTreesLocked();
                _discoverableComponents = null;
                return true;
            }
            else if (full.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                if (_cssBuffers.TryGetValue(full, out string? prevCss) && string.Equals(prevCss, text, StringComparison.Ordinal))
                    return false;
                _cssBuffers[full] = text;
                _tailwindCompiler = null;
                _tailwindIntrospection = null;
                return true;
            }

            return false;
        }
    }

    public bool RemoveBuffer(string filePath)
    {
        string full = Path.GetFullPath(filePath);
        if (!string.IsNullOrEmpty(ProjectDir) && WorkspaceManager.IsIgnoredBuildPath(full, ProjectDir))
            return false;

        lock (_sync)
        {
            if (full.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(Path.GetFileName(full), "_Imports.awaui", StringComparison.OrdinalIgnoreCase))
                {
                    string dir = Path.GetDirectoryName(full) ?? string.Empty;
                    if (_importsByDir.Remove(dir))
                    {
                        _awauiSkeletons.Clear();
                        _reactiveTrees.Clear();
                        _baseCompilation = null;
                        _discoverableComponents = null;
                        return true;
                    }
                    return false;
                }
                else
                {
                    bool removed = _awauiTexts.Remove(full);
                    if (_awauiSkeletons.Remove(full, out var oldSkel))
                    {
                        _componentSourceFiles.Remove(oldSkel.FullTypeKey);
                        if (_baseCompilation is not null)
                        {
                            _baseCompilation = _baseCompilation.RemoveSyntaxTrees(oldSkel.Tree);
                            SyncReactiveTreesLocked();
                        }
                        _discoverableComponents = null;
                        removed = true;
                    }
                    return removed;
                }
            }
            else if (full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                bool removed = _csTexts.Remove(full);
                if (_csTrees.Remove(full, out SyntaxTree? oldTree))
                {
                    if (_baseCompilation is not null)
                    {
                        _baseCompilation = _baseCompilation.RemoveSyntaxTrees(oldTree);
                        SyncReactiveTreesLocked();
                    }
                    _discoverableComponents = null;
                    removed = true;
                }
                return removed;
            }
            else if (full.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            {
                bool removed = _cssBuffers.Remove(full);
                if (removed)
                {
                    _tailwindCompiler = null;
                    _tailwindIntrospection = null;
                }
                return removed;
            }

            return false;
        }
    }

    void UpdateAwauiSkeletonIncrementalLocked(string fullPath, string text)
    {
        if (_baseCompilation is null)
        {
            _awauiSkeletons.Remove(fullPath);
            _discoverableComponents = null;
            return;
        }

        MarkupAnalysis analysis = MarkupCompiler.Analyze(text, fullPath);
        IReadOnlyList<string> imports = GetImportsForFile(fullPath);
        string ns = InferNamespace(fullPath);
        string skeleton = BuildSkeleton(analysis, ns, fullPath, imports, out string fullTypeKey);

        if (_awauiSkeletons.TryGetValue(fullPath, out var prev)
            && string.Equals(prev.SkeletonText, skeleton, StringComparison.Ordinal)
            && string.Equals(prev.FullTypeKey, fullTypeKey, StringComparison.Ordinal))
        {
            // Skeleton unchanged (markup/style/body-only edit): keep existing Roslyn compilation & component catalog!
            return;
        }

        SyntaxTree newTree = CSharpSyntaxTree.ParseText(skeleton, ParseOptions, fullPath + ".skeleton.g.cs");
        if (prev.Tree is not null)
        {
            if (!string.Equals(prev.FullTypeKey, fullTypeKey, StringComparison.Ordinal))
                _componentSourceFiles.Remove(prev.FullTypeKey);
            _baseCompilation = _baseCompilation.ReplaceSyntaxTree(prev.Tree, newTree);
        }
        else
        {
            _baseCompilation = _baseCompilation.AddSyntaxTrees(newTree);
        }

        _awauiSkeletons[fullPath] = (newTree, fullTypeKey, skeleton);
        _componentSourceFiles[fullTypeKey] = fullPath;
        SyncReactiveTreesLocked();
        _discoverableComponents = null;
    }

    /// <summary>
    /// Resolves the component's full CLR type name (honoring any <c>@namespace</c> directive in the <c>.awaui</c> file).
    /// </summary>
    public string ResolveComponentFullTypeName(string filePath, string? sourceOverride = null)
    {
        string full = Path.GetFullPath(filePath);
        string className = Path.GetFileNameWithoutExtension(full);
        string ns = InferNamespace(full);

        string? text = sourceOverride;
        if (text is null)
        {
            lock (_sync)
            {
                _awauiTexts.TryGetValue(full, out text);
            }
            if (text is null && File.Exists(full))
                text = SafeReadAllText(full);
        }

        if (!string.IsNullOrEmpty(text))
        {
            if (full.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            {
                Preview.CSharpPreviewCandidate? candidate = Preview.CSharpPreviewDiscovery.FindPreviewType(text, full);
                if (candidate is not null && !string.IsNullOrWhiteSpace(candidate.FullTypeName))
                    return candidate.FullTypeName;
            }
            else
            {
                try
                {
                    MarkupAnalysis analysis = MarkupCompiler.Analyze(text, full);
                    foreach (MarkupSyntaxNode node in analysis.Tree.Root.Items)
                    {
                        if (node is DirectiveSyntax d
                            && string.Equals(d.Name, "namespace", StringComparison.Ordinal)
                            && !string.IsNullOrWhiteSpace(d.Value))
                        {
                            ns = d.Value.Trim();
                            break;
                        }
                    }
                }
                catch { }
            }
        }

        return string.IsNullOrEmpty(ns) ? className : $"{ns}.{className}";
    }

    string? ReadCssBufferOrFileLocked(string path)
    {
        if (_cssBuffers.TryGetValue(path, out string? buffered))
            return buffered;
        return File.Exists(path) ? SafeReadAllText(path) : null;
    }

    public IReadOnlyList<string> GetImportsForFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return Array.Empty<string>();

        lock (_sync)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            while (!string.IsNullOrEmpty(dir))
            {
                if (_importsByDir.TryGetValue(dir, out string? content))
                {
                    ParseImports(content, result, seen);
                }

                if (string.Equals(dir, ProjectDir, StringComparison.OrdinalIgnoreCase))
                    break;
                dir = Path.GetDirectoryName(dir);
            }
            return result;
        }
    }

    public string InferNamespace(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(ProjectDir))
            return RootNamespace;

        try
        {
            string relDir = Path.GetRelativePath(ProjectDir, Path.GetDirectoryName(Path.GetFullPath(filePath)) ?? ProjectDir);
            if (string.IsNullOrEmpty(relDir) || relDir == "." || relDir.StartsWith("..", StringComparison.Ordinal))
                return RootNamespace;

            var parts = relDir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            var sb = new StringBuilder(RootNamespace);
            foreach (string part in parts)
            {
                string sanitized = SanitizeIdentifier(part);
                if (sanitized.Length > 0)
                {
                    sb.Append('.');
                    sb.Append(sanitized);
                }
            }
            return sb.ToString();
        }
        catch
        {
            return RootNamespace;
        }
    }

    public IReadOnlyList<ComponentSymbolSummary> GetDiscoverableComponents()
    {
        lock (_sync)
        {
            if (_discoverableComponents is not null)
                return _discoverableComponents;

            CSharpCompilation comp = EnsureBaseCompilationLocked();
            _discoverableComponents = DiscoverComponentsLocked(comp);
            return _discoverableComponents;
        }
    }

    public ProjectedDocument ProjectAwauiDocument(string uri, string? filePath, string text)
    {
        string? fullPath = string.IsNullOrWhiteSpace(filePath) ? null : Path.GetFullPath(filePath);
        if (fullPath is not null)
        {
            UpdateBuffer(fullPath, text);
        }

        lock (_sync)
        {
            CSharpCompilation baseComp = EnsureBaseCompilationLocked();
            IReadOnlyList<string> imports = GetImportsForFile(fullPath);
            string ns = InferNamespace(fullPath);

            var catalog = new RoslynComponentCatalog(baseComp, ExtraMarkupNamespaces, BuiltInMarkupNamespaces);
            string? relPath = fullPath is not null && !string.IsNullOrEmpty(ProjectDir)
                ? Path.GetRelativePath(ProjectDir, fullPath).Replace('\\', '/')
                : fullPath;

            string? scopedSidecar = fullPath is not null
                ? ReadCssBufferOrFileLocked(fullPath + ".css")
                : null;
            string? globalSidecar = fullPath is not null
                ? ReadCssBufferOrFileLocked(fullPath + ".global.css")
                : null;

            MarkupAnalysis preAnalysis = MarkupCompiler.Analyze(text, fullPath);
            ComponentClassInfo? classInfo = BuildClassInfoLocked(baseComp, preAnalysis, ns, fullPath);

            var options = new CSharpEmitOptions
            {
                Namespace = ns,
                ClassName = fullPath is not null ? Path.GetFileNameWithoutExtension(fullPath) : null,
                LineDirectiveMode = LineDirectiveMode.Enhanced,
                EmitSourceMappings = true,
                LineDirectivePath = fullPath,
                ComponentSourcePath = relPath,
                Catalog = catalog,
                ClassInfo = classInfo,
                Imports = imports,
                ScopedStyleSheet = scopedSidecar,
                GlobalStyleSheet = globalSidecar,
                EmitPropsGlue = true,
                EmitNullableRestore = true,
            };

            MarkupCompilation compiled = MarkupCompiler.Compile(text, fullPath, options);
            var mapper = new SourceMapper(compiled.Analysis.Tree.Source, compiled.GeneratedCode, compiled.SourceMappings);

            string projectedPath = (fullPath ?? uri) + ".g.cs";
            var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
            SyntaxTree projectedTree = CSharpSyntaxTree.ParseText(compiled.GeneratedCode, parseOptions, projectedPath);

            // Replace the skeleton tree for this file with the full projected tree.
            CSharpCompilation activeComp = baseComp;
            if (fullPath is not null)
            {
                string skeletonPath = fullPath + ".skeleton.g.cs";
                SyntaxTree? existing = baseComp.SyntaxTrees.FirstOrDefault(t =>
                    string.Equals(t.FilePath, skeletonPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.FilePath, projectedPath, StringComparison.OrdinalIgnoreCase));
                activeComp = existing is not null
                    ? baseComp.ReplaceSyntaxTree(existing, projectedTree)
                    : baseComp.AddSyntaxTrees(projectedTree);
            }
            else
            {
                activeComp = baseComp.AddSyntaxTrees(projectedTree);
            }

            return new ProjectedDocument(
                uri,
                fullPath,
                text,
                compiled,
                mapper,
                projectedTree,
                activeComp,
                this,
                imports,
                classInfo);
        }
    }

    public string? TryResolveComponentSourceFile(INamedTypeSymbol symbol)
    {
        // 1. Check [ComponentSource("...")] attribute
        foreach (AttributeData attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.Name == "ComponentSourceAttribute"
                && attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string rel
                && !string.IsNullOrWhiteSpace(rel))
            {
                string candidate = Path.IsPathRooted(rel) ? rel : Path.GetFullPath(Path.Combine(ProjectDir, rel));
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        // 2. Check workspace .awaui registry
        string key = symbol.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        lock (_sync)
        {
            EnsureBaseCompilationLocked();
            if (_componentSourceFiles.TryGetValue(key, out string? found))
                return found;
        }

        // 3. Fall back to C# declaring syntax location
        foreach (Location loc in symbol.Locations)
        {
            if (loc.IsInSource && !string.IsNullOrEmpty(loc.SourceTree?.FilePath))
            {
                string p = loc.SourceTree.FilePath;
                if (!p.EndsWith(".skeleton.g.cs", StringComparison.OrdinalIgnoreCase)
                    && !p.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                {
                    return p;
                }
            }
        }

        return null;
    }

    CSharpCompilation EnsureBaseCompilationLocked()
    {
        if (_baseCompilation is not null)
            return _baseCompilation;

        _componentSourceFiles.Clear();
        var trees = new List<SyntaxTree>(_csTexts.Count + _awauiTexts.Count + 1);

        if (ImplicitUsingsEnabled
            && !_csTexts.Keys.Any(k => k.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase)))
        {
            const string sdkImplicitUsings =
                "global using global::System;\n" +
                "global using global::System.Collections.Generic;\n" +
                "global using global::System.IO;\n" +
                "global using global::System.Linq;\n" +
                "global using global::System.Net.Http;\n" +
                "global using global::System.Threading;\n" +
                "global using global::System.Threading.Tasks;\n";
            trees.Add(CSharpSyntaxTree.ParseText(sdkImplicitUsings, ParseOptions, Path.Combine(ProjectDir, "__AwAUI.ImplicitUsings.g.cs")));
        }

        foreach (var kv in _csTexts)
        {
            if (!_csTrees.TryGetValue(kv.Key, out SyntaxTree? csTree))
            {
                csTree = CSharpSyntaxTree.ParseText(kv.Value, ParseOptions, kv.Key);
                _csTrees[kv.Key] = csTree;
            }
            trees.Add(csTree);
        }

        foreach (var kv in _awauiTexts)
        {
            string filePath = kv.Key;
            string source = kv.Value;
            if (!_awauiSkeletons.TryGetValue(filePath, out var cachedSkel))
            {
                MarkupAnalysis analysis = MarkupCompiler.Analyze(source, filePath);
                IReadOnlyList<string> imports = GetImportsForFile(filePath);
                string ns = InferNamespace(filePath);
                string skeleton = BuildSkeleton(analysis, ns, filePath, imports, out string fullTypeKey);
                SyntaxTree skelTree = CSharpSyntaxTree.ParseText(skeleton, ParseOptions, filePath + ".skeleton.g.cs");
                cachedSkel = (skelTree, fullTypeKey, skeleton);
                _awauiSkeletons[filePath] = cachedSkel;
            }
            _componentSourceFiles[cachedSkel.FullTypeKey] = filePath;
            trees.Add(cachedSkel.Tree);
        }

        var refs = new List<MetadataReference>(ReferencePaths.Count);
        var seenRefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string r in ReferencePaths)
        {
            MetadataReference? mr = MetadataReferenceCache.TryGet(r);
            if (mr is not null)
            {
                refs.Add(mr);
                seenRefNames.Add(Path.GetFileNameWithoutExtension(r));
            }
        }

        if (refs.Count == 0 || IsFallback)
        {
            foreach (MetadataReference tpa in MetadataReferenceCache.GetDefaultTrustedReferences())
            {
                if (tpa is PortableExecutableReference pe && !string.IsNullOrEmpty(pe.FilePath)
                    && !seenRefNames.Add(Path.GetFileNameWithoutExtension(pe.FilePath)))
                {
                    continue;
                }
                refs.Add(tpa);
            }
        }

        var compOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: NullableContextOptions.Enable,
            allowUnsafe: true);

        _baseCompilation = CSharpCompilation.Create(AssemblyName, trees, refs, compOptions);
        _reactiveTrees.Clear();
        SyncReactiveTreesLocked();
        return _baseCompilation;
    }

    void SyncReactiveTreesLocked()
    {
        if (_baseCompilation is null)
            return;

        CSharpCompilation analysisComp = _baseCompilation;
        if (_reactiveTrees.Count > 0)
        {
            analysisComp = analysisComp.RemoveSyntaxTrees(_reactiveTrees.Values.Select(v => v.Tree));
        }

        Dictionary<string, string> desired = ReactiveMemberProjection.BuildReactiveSources(analysisComp, _csTrees.Values);

        List<string>? toRemove = null;
        foreach (string key in _reactiveTrees.Keys)
        {
            if (!desired.ContainsKey(key))
                (toRemove ??= new List<string>()).Add(key);
        }

        if (toRemove is not null)
        {
            var removedTrees = new List<SyntaxTree>(toRemove.Count);
            foreach (string key in toRemove)
            {
                removedTrees.Add(_reactiveTrees[key].Tree);
                _reactiveTrees.Remove(key);
            }
            _baseCompilation = _baseCompilation.RemoveSyntaxTrees(removedTrees);
        }

        foreach (var kv in desired)
        {
            bool hasExisting = _reactiveTrees.TryGetValue(kv.Key, out var existing);
            if (hasExisting && string.Equals(existing.SourceText, kv.Value, StringComparison.Ordinal))
                continue;

            string syntheticPath = string.IsNullOrEmpty(ProjectDir)
                ? kv.Key
                : Path.Combine(ProjectDir, "__AwAUI.Reactive", kv.Key);
            SyntaxTree newTree = CSharpSyntaxTree.ParseText(kv.Value, ParseOptions, syntheticPath);
            _baseCompilation = hasExisting
                ? _baseCompilation.ReplaceSyntaxTree(existing.Tree, newTree)
                : _baseCompilation.AddSyntaxTrees(newTree);
            _reactiveTrees[kv.Key] = (newTree, kv.Value);
        }
    }

    string BuildSkeleton(
        MarkupAnalysis analysis,
        string defaultNamespace,
        string filePath,
        IReadOnlyList<string> imports,
        out string fullTypeKey)
    {
        DocumentSyntax root = analysis.Tree.Root;
        string ns = defaultNamespace;
        string baseType = "global::AwAUI.UI.Component";
        var usings = new List<string>();
        var ifaces = new List<string>();
        var typeParams = new List<(string Name, string? Constraint)>();
        var injectStubs = new List<(string RawType, string Name, bool IsOptional)>();
        var seenInjectNames = new HashSet<string>(StringComparer.Ordinal);
        var codeBlocks = new List<string>();

        foreach (MarkupSyntaxNode node in root.Items)
        {
            switch (node)
            {
                case DirectiveSyntax d:
                    string arg = d.Value.Trim();
                    switch (d.Name)
                    {
                        case "namespace" when arg.Length > 0:
                            ns = arg;
                            break;
                        case "using" when arg.Length > 0:
                            usings.Add(arg);
                            break;
                        case "inherits" when arg.Length > 0:
                            baseType = arg;
                            break;
                        case "implements" when arg.Length > 0:
                            ifaces.Add(arg);
                            break;
                        case "inject" when arg.Length > 0:
                            if (MarkupValidator.TryParseInjectDirective(arg, out string rawType, out _, out string propName, out bool isOptional, out _, out _))
                            {
                                string norm = propName[0] == '@' ? propName.Substring(1) : propName;
                                if (seenInjectNames.Add(norm))
                                    injectStubs.Add((rawType, propName, isOptional));
                            }
                            break;
                        case "typeparam" when arg.Length > 0:
                            int whereIdx = arg.IndexOf(" where ", StringComparison.Ordinal);
                            if (whereIdx >= 0)
                                typeParams.Add((arg.Substring(0, whereIdx).Trim(), arg.Substring(whereIdx + 1).Trim()));
                            else
                                typeParams.Add((arg, null));
                            break;
                    }
                    break;
                case CodeBlockSyntax cb:
                    codeBlocks.Add(cb.Code);
                    break;
            }
        }

        string className = SanitizeIdentifier(Path.GetFileNameWithoutExtension(filePath));
        if (string.IsNullOrEmpty(className)) className = "Component";

        fullTypeKey = typeParams.Count > 0
            ? $"{ns}.{className}<{string.Join(", ", typeParams.Select(t => t.Name))}>"
            : $"{ns}.{className}";

        var sb = new StringBuilder(512);
        sb.AppendLine("#nullable enable");
        sb.Append("namespace ").Append(ns).AppendLine(";");
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Linq;");
        sb.AppendLine("using AwAUI.UI;");
        foreach (string u in usings)
            sb.Append("using ").Append(u).AppendLine(";");
        foreach (string u in imports)
            sb.Append("using ").Append(u).AppendLine(";");
        foreach (string u in ExtraMarkupNamespaces)
            if (!string.IsNullOrWhiteSpace(u)) sb.Append("using ").Append(u).AppendLine(";");
        foreach (string u in BuiltInMarkupNamespaces)
            if (!string.IsNullOrWhiteSpace(u)) sb.Append("using ").Append(u).AppendLine(";");

        string rel = !string.IsNullOrEmpty(ProjectDir)
            ? Path.GetRelativePath(ProjectDir, filePath).Replace('\\', '/')
            : filePath.Replace('\\', '/');
        sb.Append("[global::AwAUI.UI.ComponentSource(\"").Append(rel.Replace("\"", "\\\"")).AppendLine("\")]");
        sb.Append("partial class ").Append(className);
        if (typeParams.Count > 0)
            sb.Append('<').Append(string.Join(", ", typeParams.Select(t => t.Name))).Append('>');
        sb.Append(" : ").Append(baseType);
        foreach (string iface in ifaces)
            sb.Append(", ").Append(iface);
        foreach (var tp in typeParams)
            if (!string.IsNullOrEmpty(tp.Constraint))
                sb.Append(' ').Append(tp.Constraint);
        sb.AppendLine();
        sb.AppendLine("{");
        sb.AppendLine("private void __AwAUIMarkupBindProbe() { }");
        foreach (var (rawType, propName, isOptional) in injectStubs)
        {
            sb.Append("protected ").Append(rawType).Append(' ').Append(propName).AppendLine(" => default!;");
        }
        foreach (string code in codeBlocks)
            sb.AppendLine(code);
        sb.AppendLine("}");
        return sb.ToString();
    }

    ComponentClassInfo? BuildClassInfoLocked(
        CSharpCompilation baseComp,
        MarkupAnalysis analysis,
        string defaultNamespace,
        string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        string ns = defaultNamespace;
        int typeParamCount = 0;
        foreach (MarkupSyntaxNode node in analysis.Tree.Root.Items)
        {
            if (node is DirectiveSyntax d)
            {
                string arg = d.Value.Trim();
                if (d.Name == "namespace" && arg.Length > 0) ns = arg;
                else if (d.Name == "typeparam" && arg.Length > 0) typeParamCount++;
            }
        }

        string className = SanitizeIdentifier(Path.GetFileNameWithoutExtension(filePath));
        if (string.IsNullOrEmpty(className)) className = "Component";
        string metadataName = typeParamCount > 0
            ? $"{ns}.{className}`{typeParamCount}"
            : $"{ns}.{className}";

        INamedTypeSymbol? symbol = baseComp.GetTypeByMetadataName(metadataName);
        INamedTypeSymbol? componentType = baseComp.GetTypeByMetadataName("AwAUI.UI.Component");
        if (symbol is null || componentType is null)
            return null;

        INamedTypeSymbol? stateType = baseComp.GetTypeByMetadataName("AwAUI.UI.State`1");
        INamedTypeSymbol? computedType = baseComp.GetTypeByMetadataName("AwAUI.UI.Computed`1");

        // Probe @bind targets inside the skeleton's probe method to detect State<T> targets (exact parity with ComponentResolver).
        var stateTargets = new List<string>();
        IReadOnlyList<string> bindTargets = CSharpEmitter.CollectBindTargets(analysis.NormalizedRoot);
        if (bindTargets.Count > 0 && stateType is not null)
        {
            string skeletonPath = filePath + ".skeleton.g.cs";
            SyntaxTree? skeletonTree = baseComp.SyntaxTrees.FirstOrDefault(t =>
                string.Equals(t.FilePath, skeletonPath, StringComparison.OrdinalIgnoreCase));
            if (skeletonTree is not null)
            {
                SemanticModel model = baseComp.GetSemanticModel(skeletonTree);
                var probe = skeletonTree.GetRoot()
                    .DescendantNodes()
                    .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.MethodDeclarationSyntax>()
                    .FirstOrDefault(m => m.Identifier.ValueText == "__AwAUIMarkupBindProbe");
                if (probe?.Body is { } body)
                {
                    int position = body.OpenBraceToken.Span.End;
                    foreach (string target in bindTargets)
                    {
                        var expr = SyntaxFactory.ParseExpression(target);
                        ITypeSymbol? targetType = model.GetSpeculativeTypeInfo(
                            position, expr, SpeculativeBindingOption.BindAsExpression).Type;
                        if (targetType is INamedTypeSymbol named
                            && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, stateType))
                        {
                            stateTargets.Add(target);
                        }
                    }
                }
            }
        }

        // Collect reactive State<T> / Computed<T> members on the component and base chain.
        var reactiveMembers = new List<string>();
        if (stateType is not null || computedType is not null)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (INamedTypeSymbol? t = symbol; t is not null && !SymbolEqualityComparer.Default.Equals(t.OriginalDefinition, componentType); t = t.BaseType)
            {
                foreach (ISymbol m in t.GetMembers())
                {
                    if (m.IsStatic || m.IsImplicitlyDeclared) continue;
                    ITypeSymbol? memberType = m switch
                    {
                        IFieldSymbol f => f.Type,
                        IPropertySymbol p when !p.IsIndexer => p.Type,
                        _ => null,
                    };
                    if (memberType is not INamedTypeSymbol named) continue;
                    INamedTypeSymbol def = named.OriginalDefinition;
                    if (!SymbolEqualityComparer.Default.Equals(def, stateType)
                        && !SymbolEqualityComparer.Default.Equals(def, computedType))
                    {
                        continue;
                    }
                    if (seen.Add(m.Name)) reactiveMembers.Add(m.Name);
                }
            }
            reactiveMembers.Sort(StringComparer.Ordinal);
        }

        string ownSkeletonPath = filePath + ".skeleton.g.cs";
        bool hasCodeBehind = false;
        foreach (var sr in symbol.DeclaringSyntaxReferences)
        {
            if (!string.Equals(sr.SyntaxTree.FilePath, ownSkeletonPath, StringComparison.OrdinalIgnoreCase))
            {
                hasCodeBehind = true;
                break;
            }
        }

        return new ComponentClassInfo(
            Array.Empty<ComponentPropDeclaration>(),
            false,
            false,
            false,
            false,
            stateTargets,
            reactiveMembers,
            alwaysRebuild: false,
            isSealed: symbol.IsSealed,
            omitAccessibility: hasCodeBehind);
    }

    IReadOnlyList<ComponentSymbolSummary> DiscoverComponentsLocked(CSharpCompilation comp)
    {
        INamedTypeSymbol? nodeType = comp.GetTypeByMetadataName("AwAUI.UI.Node");
        INamedTypeSymbol? elementNodeType = comp.GetTypeByMetadataName("AwAUI.UI.ElementNode");
        if (nodeType is null)
            return Array.Empty<ComponentSymbolSummary>();

        var results = new List<ComponentSymbolSummary>(128);
        var visited = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        void WalkNamespace(INamespaceSymbol ns)
        {
            foreach (INamedTypeSymbol type in ns.GetTypeMembers())
            {
                if (!visited.Add(type)) continue;
                if (type.IsAbstract || type.IsStatic) continue;
                if (type.DeclaredAccessibility != Accessibility.Public && !SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, comp.Assembly))
                    continue;
                if (!RoslynComponentCatalog.DerivesFrom(type, nodeType)) continue;

                string? sourceFile = TryResolveComponentSourceFile(type);
                var props = RoslynComponentCatalog.DescribeProps(type, nodeType);
                string typeNs = type.ContainingNamespace?.IsGlobalNamespace == false
                    ? type.ContainingNamespace.ToDisplayString()
                    : string.Empty;

                results.Add(new ComponentSymbolSummary(
                    Name: type.Name,
                    FullName: string.IsNullOrEmpty(typeNs) ? type.Name : typeNs + "." + type.Name,
                    Namespace: typeNs,
                    TypeParameterCount: type.Arity,
                    TypeParameterNames: type.TypeParameters.Select(p => p.Name).ToArray(),
                    IsElement: elementNodeType is not null && RoslynComponentCatalog.DerivesFrom(type, elementNodeType),
                    Documentation: ExtractXmlSummary(type.GetDocumentationCommentXml()),
                    SourceFilePath: sourceFile,
                    Props: props));
            }

            foreach (INamespaceSymbol child in ns.GetNamespaceMembers())
            {
                string name = child.Name;
                if (name is "System" or "Microsoft" or "Internal" or "Windows") continue;
                WalkNamespace(child);
            }
        }

        WalkNamespace(comp.Assembly.GlobalNamespace);
        foreach (IAssemblySymbol asm in comp.SourceModule.ReferencedAssemblySymbols)
        {
            string asmName = asm.Name;
            if (asmName.StartsWith("System.", StringComparison.Ordinal)
                || asmName.StartsWith("Microsoft.", StringComparison.Ordinal)
                || asmName is "mscorlib" or "netstandard")
            {
                continue;
            }
            WalkNamespace(asm.GlobalNamespace);
        }

        results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
        return results;
    }

    TailwindCompiler CreateTailwindCompilerLocked()
    {
        foreach (string sheetPath in TailwindStylesheets)
        {
            if (File.Exists(sheetPath))
            {
                try
                {
                    string css = SafeReadAllText(sheetPath);
                    string sheetDir = Path.GetDirectoryName(sheetPath) ?? ProjectDir;
                    var opts = new TailwindOptions
                    {
                        BaseDirectory = sheetDir,
                        Resolver = new FileSystemStylesheetResolver(sheetDir),
                    };
                    return TailwindCompiler.Create(css, opts);
                }
                catch
                {
                    // Fall back to default Tailwind compiler if user CSS has syntax errors while editing.
                }
            }
        }

        return TailwindCompiler.CreateDefault();
    }

    internal static void ParseImports(string content, List<string> result, HashSet<string> seen)
    {
        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith("@using ", StringComparison.Ordinal))
                continue;
            string ns = trimmed.Substring(7).Trim().TrimEnd(';').Trim();
            if (ns.Length == 0 || ns.StartsWith("static ", StringComparison.Ordinal) || ns.Contains('='))
                continue;
            if (seen.Add(ns))
                result.Add(ns);
        }
    }

    internal static string? ExtractXmlSummary(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;

        try
        {
            var doc = XDocument.Parse($"<root>{xml}</root>");
            var summary = doc.Descendants("summary").FirstOrDefault();
            if (summary is null) return null;
            string raw = string.Join(" ", summary.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return raw.Length == 0 ? null : raw;
        }
        catch
        {
            return null;
        }
    }

    internal static string SanitizeIdentifier(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
                sb.Append(c);
        }
        if (sb.Length > 0 && char.IsDigit(sb[0]))
            sb.Insert(0, '_');
        return sb.ToString();
    }

    internal static IReadOnlyList<string> FilterRuntimeReferencePaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return Array.Empty<string>();
        var result = new List<string>(paths.Count);
        foreach (string p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            string normalized = p.Replace('\\', '/');
            if (normalized.Contains("/ref/", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains("/refint/", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains(".Ref/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!p.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(p);
        }
        return result;
    }

    static string SafeReadAllText(string path)
    {
        try { return File.ReadAllText(path); }
        catch { return string.Empty; }
    }

    sealed class FileSystemStylesheetResolver(string fallbackDir) : StylesheetResolver
    {
        public override ResolvedStylesheet? Resolve(string id, string? baseDirectory)
        {
            string root = string.IsNullOrEmpty(baseDirectory) ? fallbackDir : baseDirectory;
            string candidate = Path.IsPathRooted(id) ? id : Path.GetFullPath(Path.Combine(root, id));
            if (!File.Exists(candidate)) return null;
            return new ResolvedStylesheet(SafeReadAllText(candidate), Path.GetDirectoryName(candidate));
        }
    }
}

/// <summary>
/// Roslyn-backed <see cref="ComponentCatalog"/> matching <c>AwAUI.Markup.Generator/ComponentResolver.cs</c>
/// resolution precedence.
/// </summary>
internal sealed class RoslynComponentCatalog : ComponentCatalog
{
    static readonly string[] DefaultUsings = { "System", "System.Collections.Generic", "System.Linq", "AwAUI.UI" };

    readonly CSharpCompilation _compilation;
    readonly INamedTypeSymbol? _nodeType;
    readonly INamedTypeSymbol? _elementNodeType;
    readonly INamedTypeSymbol? _nodeListType;
    readonly INamedTypeSymbol? _classValueType;
    readonly INamedTypeSymbol? _styleValueType;
    readonly INamedTypeSymbol? _attrDictType;
    readonly INamedTypeSymbol? _captureAttrType;
    readonly IReadOnlyList<string> _extraNamespaces;
    readonly IReadOnlyList<string> _builtInNamespaces;

    static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers | SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    static readonly HashSet<string> DefaultUsingsSet = new(DefaultUsings, StringComparer.Ordinal);

    public RoslynComponentCatalog(
        CSharpCompilation compilation,
        IReadOnlyList<string> extraNamespaces,
        IReadOnlyList<string> builtInNamespaces)
    {
        _compilation = compilation;
        _nodeType = compilation.GetTypeByMetadataName("AwAUI.UI.Node");
        _elementNodeType = compilation.GetTypeByMetadataName("AwAUI.UI.ElementNode");
        _nodeListType = compilation.GetTypeByMetadataName("AwAUI.UI.NodeList");
        _classValueType = compilation.GetTypeByMetadataName("AwAUI.UI.ClassValue");
        _styleValueType = compilation.GetTypeByMetadataName("AwAUI.UI.StyleValue");
        _attrDictType = compilation.GetTypeByMetadataName("AwAUI.UI.AttributeDictionary");
        _captureAttrType = compilation.GetTypeByMetadataName("AwAUI.UI.CaptureUnmatchedAttributesAttribute");
        _extraNamespaces = extraNamespaces;
        _builtInNamespaces = builtInNamespaces;
    }

    public override ComponentInfo? Resolve(string tagName, ImportScope scope)
    {
        INamedTypeSymbol? type = ResolveTypeSymbol(tagName, scope.CurrentNamespace ?? string.Empty, scope.Usings);
        if (type is null || _nodeType is null)
            return null;

        var props = new List<PropInfo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? captureProp = null;

        for (INamedTypeSymbol? cur = type; cur is not null && !SymbolEqualityComparer.Default.Equals(cur, _nodeType); cur = cur.BaseType)
        {
            foreach (IPropertySymbol p in cur.GetMembers().OfType<IPropertySymbol>())
            {
                if (p.IsStatic || p.IsIndexer || p.DeclaredAccessibility != Accessibility.Public)
                    continue;
                if (p.SetMethod is null || p.SetMethod.DeclaredAccessibility != Accessibility.Public)
                    continue;

                if (captureProp is null && _attrDictType is not null && _captureAttrType is not null
                    && SymbolEqualityComparer.Default.Equals(p.Type, _attrDictType)
                    && p.GetAttributes().Any(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, _captureAttrType)))
                {
                    captureProp = p.Name;
                }

                if (seen.Add(p.Name))
                {
                    PropKind kind = ClassifyProp(p.Type, _nodeType, _nodeListType, _classValueType, _styleValueType);
                    string typeName = p.Type.ToDisplayString(TypeFormat);
                    props.Add(new PropInfo(p.Name, kind, typeName));
                }
            }
        }

        string fullName = type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (fullName.StartsWith("global::", StringComparison.Ordinal))
            fullName = fullName.Substring("global::".Length);
        int lt = fullName.IndexOf('<');
        if (lt >= 0) fullName = fullName.Substring(0, lt);

        bool isElement = _elementNodeType is not null && DerivesFrom(type, _elementNodeType);
        return new ComponentInfo(fullName, props, isElement, captureProp);
    }

    public INamedTypeSymbol? ResolveTypeSymbol(string tagName, string currentNamespace, IReadOnlyList<string> usings)
    {
        if (_nodeType is null || string.IsNullOrWhiteSpace(tagName))
            return null;

        bool qualified = tagName.Contains('.');
        var candidates = new List<string>(16);

        if (qualified)
        {
            candidates.Add(tagName);
            if (!string.IsNullOrEmpty(currentNamespace)) candidates.Add(currentNamespace + "." + tagName);
            foreach (string u in usings) candidates.Add(u + "." + tagName);
        }
        else
        {
            if (!string.IsNullOrEmpty(currentNamespace)) candidates.Add(currentNamespace + "." + tagName);
            // Explicit file @using and _Imports.awaui first (excluding implicit DefaultUsings like AwAUI.UI)
            foreach (string u in usings)
            {
                if (!DefaultUsingsSet.Contains(u))
                    candidates.Add(u + "." + tagName);
            }
            // Project-configured AwAUIMarkupNamespaces and built-in AwAUI.Controls BEFORE implicit AwAUI.UI
            // (exact parity with ComponentResolver.ResolveTag so <Button> resolves to AwAUI.Controls.Button!)
            foreach (string u in _extraNamespaces) if (!string.IsNullOrWhiteSpace(u)) candidates.Add(u + "." + tagName);
            foreach (string u in _builtInNamespaces) if (!string.IsNullOrWhiteSpace(u)) candidates.Add(u + "." + tagName);
            foreach (string u in DefaultUsings) candidates.Add(u + "." + tagName);

            // Walk enclosing parent namespaces
            string parent = currentNamespace;
            while (!string.IsNullOrEmpty(parent))
            {
                int dot = parent.LastIndexOf('.');
                parent = dot > 0 ? parent.Substring(0, dot) : string.Empty;
                if (parent.Length > 0) candidates.Add(parent + "." + tagName);
            }
            candidates.Add(tagName);
        }

        foreach (string metadataName in candidates)
        {
            INamedTypeSymbol? sym = _compilation.GetTypeByMetadataName(metadataName);
            if (sym is not null && DerivesFrom(sym, _nodeType))
                return sym;
        }

        return null;
    }

    internal static IReadOnlyList<ComponentPropSummary> DescribeProps(INamedTypeSymbol type, INamedTypeSymbol nodeType)
    {
        var props = new List<ComponentPropSummary>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        for (INamedTypeSymbol? cur = type; cur is not null && !SymbolEqualityComparer.Default.Equals(cur, nodeType); cur = cur.BaseType)
        {
            foreach (IPropertySymbol p in cur.GetMembers().OfType<IPropertySymbol>())
            {
                if (p.IsStatic || p.IsIndexer || p.DeclaredAccessibility != Accessibility.Public)
                    continue;
                if (p.SetMethod is null || p.SetMethod.DeclaredAccessibility != Accessibility.Public)
                    continue;
                if (!seen.Add(p.Name)) continue;

                PropKind kind = ClassifyPropByName(p.Type, nodeType);
                IReadOnlyList<string>? enumValues = ExtractEnumMemberNames(p.Type, out string? enumTypeName);
                string? declPath = null;
                int declLine = 0;
                int declCol = 0;
                Location? srcLoc = p.Locations.FirstOrDefault(l => l.IsInSource);
                if (srcLoc is not null)
                {
                    FileLinePositionSpan span = srcLoc.GetMappedLineSpan();
                    declPath = span.Path;
                    declLine = span.StartLinePosition.Line;
                    declCol = span.StartLinePosition.Character;
                }

                props.Add(new ComponentPropSummary(
                    Name: p.Name,
                    TypeDisplay: p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat),
                    Kind: kind,
                    IsRequired: p.IsRequired,
                    Documentation: ProjectContext.ExtractXmlSummary(p.GetDocumentationCommentXml()),
                    DeclaringFilePath: declPath,
                    DeclaringLine: declLine,
                    DeclaringColumn: declCol,
                    EnumValues: enumValues,
                    EnumTypeName: enumTypeName));
            }
        }

        return props;
    }

    static PropKind ClassifyProp(
        ITypeSymbol type,
        INamedTypeSymbol nodeType,
        INamedTypeSymbol? nodeListType,
        INamedTypeSymbol? classValueType,
        INamedTypeSymbol? styleValueType)
    {
        if (type.SpecialType == SpecialType.System_String
            || (classValueType is not null && SymbolEqualityComparer.Default.Equals(type, classValueType))
            || (styleValueType is not null && SymbolEqualityComparer.Default.Equals(type, styleValueType)))
        {
            return PropKind.String;
        }

        if (type.SpecialType == SpecialType.System_Boolean
            || (type is INamedTypeSymbol nt && nt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && nt.TypeArguments.Length == 1 && nt.TypeArguments[0].SpecialType == SpecialType.System_Boolean))
        {
            return PropKind.Bool;
        }

        if (nodeListType is not null && SymbolEqualityComparer.Default.Equals(type, nodeListType))
            return PropKind.Slot;

        if (type is INamedTypeSymbol del && del.TypeKind == TypeKind.Delegate && del.DelegateInvokeMethod is IMethodSymbol invoke)
        {
            if (invoke.Parameters.Length == 1 && DerivesFrom(invoke.ReturnType, nodeType))
                return PropKind.Template;
            return PropKind.Delegate;
        }

        return PropKind.Other;
    }

    static PropKind ClassifyPropByName(ITypeSymbol type, INamedTypeSymbol nodeType)
    {
        if (type.SpecialType == SpecialType.System_String || type.Name is "ClassValue" or "StyleValue")
            return PropKind.String;
        if (type.SpecialType == SpecialType.System_Boolean
            || (type is INamedTypeSymbol nt && nt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && nt.TypeArguments.Length == 1 && nt.TypeArguments[0].SpecialType == SpecialType.System_Boolean))
        {
            return PropKind.Bool;
        }
        if (type.Name == "NodeList")
            return PropKind.Slot;
        if (type is INamedTypeSymbol del && del.TypeKind == TypeKind.Delegate && del.DelegateInvokeMethod is IMethodSymbol invoke)
        {
            if (invoke.Parameters.Length == 1 && DerivesFrom(invoke.ReturnType, nodeType))
                return PropKind.Template;
            return PropKind.Delegate;
        }
        return PropKind.Other;
    }

    static IReadOnlyList<string>? ExtractEnumMemberNames(ITypeSymbol type, out string? enumTypeName)
    {
        enumTypeName = null;
        ITypeSymbol unwrapped = type;
        if (type is INamedTypeSymbol nt
            && nt.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && nt.TypeArguments.Length == 1)
        {
            unwrapped = nt.TypeArguments[0];
        }

        if (unwrapped.TypeKind != TypeKind.Enum)
            return null;

        enumTypeName = unwrapped.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        var names = new List<string>();
        foreach (IFieldSymbol field in unwrapped.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsStatic && field.HasConstantValue && field.DeclaredAccessibility == Accessibility.Public)
                names.Add(field.Name);
        }

        return names.Count > 0 ? names : null;
    }

    internal static bool DerivesFrom(ITypeSymbol? type, INamedTypeSymbol targetBase)
    {
        for (ITypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(cur.OriginalDefinition, targetBase))
                return true;
        }
        return false;
    }
}

/// <summary>Caches <see cref="PortableExecutableReference"/> instances across compilations without locking DLL files on disk.</summary>
internal static class MetadataReferenceCache
{
    readonly record struct CacheEntry(long Ticks, long Length, MetadataReference Reference);
    static readonly ConcurrentDictionary<string, CacheEntry> s_cache = new(StringComparer.OrdinalIgnoreCase);
    static IReadOnlyList<MetadataReference>? s_defaultRefs;

    public static MetadataReference? TryGet(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;
        try
        {
            string full = Path.GetFullPath(path);
            var fi = new FileInfo(full);
            long ticks = fi.LastWriteTimeUtc.Ticks;
            long len = fi.Length;
            if (s_cache.TryGetValue(full, out CacheEntry existing) && existing.Ticks == ticks && existing.Length == len)
                return existing.Reference;

            // Load from an in-memory byte image so Windows builds (dotnet build) never fail with MSB3027 file locks,
            // and overwrite the old CacheEntry by path so rebuilt DLLs don't leak memory indefinitely.
            byte[] bytes = File.ReadAllBytes(full);
            MetadataReference reference = MetadataReference.CreateFromImage(bytes, filePath: full);
            s_cache[full] = new CacheEntry(ticks, len, reference);
            return reference;
        }
        catch
        {
            return null;
        }
    }

    public static IReadOnlyList<MetadataReference> GetDefaultTrustedReferences()
    {
        if (s_defaultRefs is not null)
            return s_defaultRefs;

        var list = new List<MetadataReference>();
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (string path in tpa.Split(Path.PathSeparator))
            {
                string name = Path.GetFileName(path);
                if (name.StartsWith("System.", StringComparison.Ordinal)
                    || name.StartsWith("AwAUI.", StringComparison.Ordinal)
                    || name is "netstandard.dll" or "mscorlib.dll")
                {
                    MetadataReference? r = TryGet(path);
                    if (r is not null) list.Add(r);
                }
            }
        }
        s_defaultRefs = list;
        return list;
    }
}

/// <summary>
/// Manages discovered <see cref="ProjectContext"/> instances for a workspace root.
/// Uses <c>dotnet msbuild -getProperty/-getItem</c> design-time evaluation with fast XML fallback.
/// </summary>
public sealed class WorkspaceManager
{
    readonly ConcurrentDictionary<string, ProjectContext> _projects = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, string?> _dirToProject = new(StringComparer.OrdinalIgnoreCase);
    readonly Lazy<TailwindCompiler> _defaultTailwind = new(() => TailwindCompiler.CreateDefault());
    readonly Lazy<TailwindIntrospection> _defaultTailwindIntrospection;

    public WorkspaceManager()
    {
        _defaultTailwindIntrospection = new(() => _defaultTailwind.Value.Introspection);
    }

    public string? WorkspaceRoot { get; private set; }

    public void SetWorkspaceRoot(string? rootPath)
    {
        if (!string.IsNullOrWhiteSpace(rootPath) && Directory.Exists(rootPath))
            WorkspaceRoot = Path.GetFullPath(rootPath);
    }

    public TailwindIntrospection DefaultTailwindIntrospection => _defaultTailwindIntrospection.Value;

    public ProjectContext? GetOrLoadProjectForFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        string? fullPath;
        try { fullPath = Path.GetFullPath(filePath); }
        catch { return null; }

        string? dir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir))
            return null;

        if (!_dirToProject.TryGetValue(dir, out string? projectPath) || projectPath is null || !File.Exists(projectPath))
        {
            projectPath = FindEnclosingProject(dir);
            if (projectPath is not null)
                _dirToProject[dir] = projectPath;
            else
                return null;
        }

        ProjectContext ctx = _projects.GetOrAdd(projectPath, LoadProject);
        DateTime now = DateTime.UtcNow;
        bool shouldReload = ctx.IsFallback && (now - ctx.CreatedUtc).TotalSeconds >= 5.0;
        if (!shouldReload && (now - ctx.LastStaleCheckUtc).TotalSeconds >= 2.0)
        {
            ctx.LastStaleCheckUtc = now;
            if (HasProjectMetadataChanged(ctx))
                shouldReload = true;
        }
        if (shouldReload)
        {
            ProjectContext refreshed = LoadProject(projectPath);
            _projects[projectPath] = refreshed;
            return refreshed;
        }
        return ctx;
    }

    static bool HasProjectMetadataChanged(ProjectContext ctx)
    {
        DateTime csprojTs = ProjectContext.SafeGetLastWriteTimeUtc(ctx.ProjectPath);
        if (csprojTs != ctx.ProjectFileTimestampUtc)
            return true;
        string assetsPath = Path.Combine(ctx.ProjectDir, "obj", "project.assets.json");
        DateTime assetsTs = ProjectContext.SafeGetLastWriteTimeUtc(assetsPath);
        return assetsTs != ctx.AssetsFileTimestampUtc;
    }

    public int ReloadAllLoadedProjects()
    {
        int reloaded = 0;
        foreach (string projectPath in _projects.Keys.ToArray())
        {
            if (ReloadProject(projectPath) is not null)
                reloaded++;
        }
        return reloaded;
    }

    public bool HasLoadedProject(string? projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            return false;
        try { return _projects.ContainsKey(Path.GetFullPath(projectPath)); }
        catch { return false; }
    }

    public ProjectContext? TryGetLoadedProjectForFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        string fullPath;
        try { fullPath = Path.GetFullPath(filePath); }
        catch { return null; }

        string? dir = Directory.Exists(fullPath) ? fullPath : Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(dir))
            return null;

        if (!_dirToProject.TryGetValue(dir, out string? projectPath) || projectPath is null || !File.Exists(projectPath))
        {
            projectPath = FindEnclosingProject(dir);
            if (projectPath is not null)
                _dirToProject[dir] = projectPath;
            else
                return null;
        }

        return _projects.TryGetValue(projectPath, out ProjectContext? ctx) ? ctx : null;
    }

    public ProjectContext? ReloadProject(string projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath) || !File.Exists(projectPath))
            return null;

        string full = Path.GetFullPath(projectPath);
        _dirToProject.Clear();
        ProjectContext ctx = LoadProject(full);
        _projects[full] = ctx;
        return ctx;
    }

    public IReadOnlyCollection<ProjectContext> LoadedProjects => (IReadOnlyCollection<ProjectContext>)_projects.Values;

    string? FindEnclosingProject(string startDir)
    {
        string? cur = startDir;
        int depth = 0;
        while (!string.IsNullOrEmpty(cur) && depth++ < 16)
        {
            if (Directory.Exists(cur))
            {
                string[] csprojs = Directory.GetFiles(cur, "*.csproj", SearchOption.TopDirectoryOnly);
                if (csprojs.Length > 0)
                {
                    Array.Sort(csprojs, StringComparer.OrdinalIgnoreCase);
                    return Path.GetFullPath(csprojs[0]);
                }
            }

            if (!string.IsNullOrEmpty(WorkspaceRoot)
                && string.Equals(cur, WorkspaceRoot, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            cur = Path.GetDirectoryName(cur);
        }
        return null;
    }

    static ProjectContext LoadProject(string projectPath)
    {
        if (TryEvaluateWithMsBuild(projectPath, out ProjectContext? evaluated) && evaluated is not null)
            return evaluated;

        return EvaluateFallback(projectPath);
    }

    static bool TryEvaluateWithMsBuild(string projectPath, out ProjectContext? context)
    {
        string? preferredTfm = DetectMultiTargetFramework(projectPath);
        if (TryEvaluateWithMsBuildSingle(projectPath, preferredTfm, out context))
            return true;

        // If project uses <TargetFrameworks> via Directory.Build.props, query TargetFrameworks and retry with one TFM.
        if (preferredTfm is null)
        {
            string? evaluatedTfms = QueryMsBuildProperty(projectPath, "TargetFrameworks");
            string? retryTfm = SelectBestDesktopTfm(evaluatedTfms);
            if (!string.IsNullOrWhiteSpace(retryTfm))
                return TryEvaluateWithMsBuildSingle(projectPath, retryTfm, out context);
        }

        context = null;
        return false;
    }

    static string? DetectMultiTargetFramework(string projectPath)
    {
        try
        {
            var xdoc = XDocument.Load(projectPath);
            var tfms = xdoc.Descendants()
                .Where(e => string.Equals(e.Name.LocalName, "TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            return SelectBestDesktopTfm(tfms);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Runs a child process while draining stdout and stderr concurrently so OS pipe buffers never deadlock,
    /// killing the entire process tree if <paramref name="timeoutMs"/> elapses.
    /// </summary>
    static bool RunProcessCaptureStdout(ProcessStartInfo psi, int timeoutMs, out string stdout)
    {
        stdout = string.Empty;
        try
        {
            using Process? proc = Process.Start(psi);
            if (proc is null) return false;

            Task<string> outTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> errTask = proc.StandardError.ReadToEndAsync();

            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return false;
            }

            // Ensure async pipe readers have flushed after exit
            Task.WaitAll(new Task[] { outTask, errTask }, 2000);
            if (proc.ExitCode != 0)
                return false;

            stdout = outTask.IsCompletedSuccessfully ? outTask.Result : string.Empty;
            return true;
        }
        catch
        {
            return false;
        }
    }

    static void SanitizeMsBuildEnvironment(ProcessStartInfo psi)
    {
        // Visual Studio's devenv.exe injects Desktop MSBuild variables into child processes;
        // strip them so `dotnet msbuild` resolves the .NET SDK's own MSBuild cleanly.
        string[] varsToClear =
        {
            "MSBUILD_EXE_PATH",
            "MSBuildSDKsPath",
            "MSBuildExtensionsPath",
            "MSBuildExtensionsPath32",
            "MSBuildExtensionsPath64",
            "MSBuildLoadMicrosoftTargetsReadOnly",
            "MSBuildUserExtensionsPath",
            "VSToolsPath",
            "VisualStudioVersion",
        };
        foreach (string name in varsToClear)
            psi.Environment.Remove(name);
    }

    static string ResolveDotnetExecutable()
    {
        string? procPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(procPath) && File.Exists(procPath))
        {
            string fileName = Path.GetFileNameWithoutExtension(procPath);
            if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase))
                return procPath;
        }
        return "dotnet";
    }

    static string? QueryMsBuildProperty(string projectPath, string propertyName)
    {
        var psi = new ProcessStartInfo(ResolveDotnetExecutable())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(projectPath) ?? ".",
        };
        SanitizeMsBuildEnvironment(psi);
        psi.ArgumentList.Add("msbuild");
        psi.ArgumentList.Add(projectPath);
        psi.ArgumentList.Add("-nologo");
        psi.ArgumentList.Add($"-getProperty:{propertyName}");
        return RunProcessCaptureStdout(psi, 15000, out string stdout) ? stdout.Trim() : null;
    }

    static string? SelectBestDesktopTfm(string? targetFrameworksRaw)
    {
        if (string.IsNullOrWhiteSpace(targetFrameworksRaw))
            return null;

        string[] tfms = targetFrameworksRaw!
            .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0 && !t.StartsWith("$(", StringComparison.Ordinal))
            .ToArray();
        if (tfms.Length == 0)
            return null;

        foreach (string preferred in new[] { "net11.0", "net10.0", "net9.0", "net8.0" })
        {
            string? match = tfms.FirstOrDefault(t => string.Equals(t, preferred, StringComparison.OrdinalIgnoreCase));
            if (match is not null) return match;
        }

        return tfms.FirstOrDefault(t =>
                   !t.Contains("browser", StringComparison.OrdinalIgnoreCase)
                   && !t.Contains("android", StringComparison.OrdinalIgnoreCase)
                   && !t.Contains("ios", StringComparison.OrdinalIgnoreCase))
               ?? tfms[0];
    }

    static bool TryEvaluateWithMsBuildSingle(string projectPath, string? targetFramework, out ProjectContext? context)
    {
        context = null;
        try
        {
            var psi = new ProcessStartInfo(ResolveDotnetExecutable())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(projectPath) ?? ".",
            };
            SanitizeMsBuildEnvironment(psi);
            psi.ArgumentList.Add("msbuild");
            psi.ArgumentList.Add(projectPath);
            psi.ArgumentList.Add("-nologo");
            if (!string.IsNullOrWhiteSpace(targetFramework))
                psi.ArgumentList.Add($"-p:TargetFramework={targetFramework}");
            psi.ArgumentList.Add("-getProperty:RootNamespace");
            psi.ArgumentList.Add("-getProperty:TargetFramework");
            psi.ArgumentList.Add("-getProperty:AssemblyName");
            psi.ArgumentList.Add("-getProperty:TargetPath");
            psi.ArgumentList.Add("-getProperty:AwAUIMarkupNamespaces");
            psi.ArgumentList.Add("-getProperty:AwAUIMarkupBuiltInNamespaces");
            psi.ArgumentList.Add("-getProperty:ImplicitUsings");
            psi.ArgumentList.Add("-getItem:Compile");
            psi.ArgumentList.Add("-getItem:AdditionalFiles");
            psi.ArgumentList.Add("-getItem:AwAUITailwindStylesheet");
            psi.ArgumentList.Add("-getItem:AwAUIGlobalStylesheet");
            psi.ArgumentList.Add("-getItem:ReferencePath");
            psi.ArgumentList.Add("-getItem:ReferenceCopyLocalPaths");
            psi.ArgumentList.Add("-target:ResolveReferences");

            if (!RunProcessCaptureStdout(psi, 30000, out string stdout) || string.IsNullOrWhiteSpace(stdout))
                return false;

            int jsonStart = stdout.IndexOf('{');
            if (jsonStart < 0) return false;
            using JsonDocument doc = JsonDocument.Parse(stdout.AsSpan(jsonStart).ToString());
            JsonElement root = doc.RootElement;

            string rootNs = GetProp(root, "RootNamespace");
            string tfm = GetProp(root, "TargetFramework");
            string asmName = GetProp(root, "AssemblyName");
            string targetPath = GetProp(root, "TargetPath");
            string extraNsRaw = GetProp(root, "AwAUIMarkupNamespaces");
            string builtInNsRaw = GetProp(root, "AwAUIMarkupBuiltInNamespaces");
            string implicitUsingsRaw = GetProp(root, "ImplicitUsings").Trim();
            bool implicitUsingsEnabled = string.Equals(implicitUsingsRaw, "enable", StringComparison.OrdinalIgnoreCase)
                || string.Equals(implicitUsingsRaw, "true", StringComparison.OrdinalIgnoreCase);

            string projectDir = Path.GetDirectoryName(projectPath) ?? ".";
            // If default Debug TargetPath hasn't been built yet, check Release output (and vice-versa)
            if (string.IsNullOrWhiteSpace(targetPath) || !File.Exists(targetPath))
            {
                string dllFile = (string.IsNullOrWhiteSpace(asmName) ? Path.GetFileNameWithoutExtension(projectPath) : asmName) + ".dll";
                string effTfm = string.IsNullOrWhiteSpace(tfm) ? (targetFramework ?? "net11.0") : tfm;
                foreach (string cfg in new[] { "Debug", "Release" })
                {
                    string alt = Path.Combine(projectDir, "bin", cfg, effTfm, dllFile);
                    if (File.Exists(alt))
                    {
                        targetPath = alt;
                        break;
                    }
                }
            }

            string[] extraNs = SplitList(extraNsRaw);
            string[] builtInNs = string.Equals(builtInNsRaw.Trim(), "none", StringComparison.OrdinalIgnoreCase)
                ? Array.Empty<string>()
                : (string.IsNullOrWhiteSpace(builtInNsRaw)
                    ? new[] { "AwAUI.Controls", "AwAUI.Controls.Primitives" }
                    : SplitList(builtInNsRaw));

            List<string> compileFiles = GetItemPaths(root, "Compile", projectDir);
            List<string> additionalFiles = GetItemPaths(root, "AdditionalFiles", projectDir);
            List<string> twSheets = GetItemPaths(root, "AwAUITailwindStylesheet", projectDir);
            List<string> globalSheets = GetItemPaths(root, "AwAUIGlobalStylesheet", projectDir);
            List<string> refs = GetReferenceItemPaths(root, "ReferencePath", projectDir);
            List<string> copyLocalRefs = GetItemPaths(root, "ReferenceCopyLocalPaths", projectDir);
            // Supplement any NuGet compile assemblies missing from ReferencePath using obj/project.assets.json
            // (e.g. partial/interrupted design-time evaluation or NativeAOT/RID configurations).
            if (TryResolveReferencesFromAssetsFile(projectPath, string.IsNullOrWhiteSpace(tfm) ? targetFramework : tfm, out _, out List<string> assetsRefs)
                && assetsRefs.Count > 0)
            {
                var seenRefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string r in refs)
                {
                    if (File.Exists(r))
                        seenRefNames.Add(Path.GetFileNameWithoutExtension(r));
                }
                foreach (string ar in assetsRefs)
                {
                    string simple = Path.GetFileNameWithoutExtension(ar);
                    if (!string.IsNullOrEmpty(simple) && seenRefNames.Add(simple))
                        refs.Add(ar);
                }
            }
            var runtimeRefs = new List<string>(copyLocalRefs.Count + refs.Count);
            var seenRuntimeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string p in ProjectContext.FilterRuntimeReferencePaths(copyLocalRefs))
            {
                string simple = Path.GetFileNameWithoutExtension(p);
                if (!string.IsNullOrEmpty(simple) && seenRuntimeNames.Add(simple))
                    runtimeRefs.Add(p);
            }
            foreach (string p in ProjectContext.FilterRuntimeReferencePaths(refs))
            {
                string simple = Path.GetFileNameWithoutExtension(p);
                if (!string.IsNullOrEmpty(simple) && seenRuntimeNames.Add(simple))
                    runtimeRefs.Add(p);
            }

            var awauiFiles = new List<string>();
            var importsFiles = new List<string>();
            foreach (string f in additionalFiles)
            {
                if (!f.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase)) continue;
                if (string.Equals(Path.GetFileName(f), "_Imports.awaui", StringComparison.OrdinalIgnoreCase))
                    importsFiles.Add(f);
                else
                    awauiFiles.Add(f);
            }

            // Ensure any .awaui files on disk in projectDir are picked up even if AdditionalFiles is minimal.
            ScanAwauiFiles(projectDir, awauiFiles, importsFiles);

            context = new ProjectContext(
                projectPath, rootNs, asmName, tfm, targetPath,
                extraNs, builtInNs, refs, compileFiles, awauiFiles, importsFiles, twSheets, globalSheets,
                isFallback: false, runtimeReferencePaths: runtimeRefs, implicitUsingsEnabled: implicitUsingsEnabled);
            return true;
        }
        catch
        {
            return false;
        }
    }

    static ProjectContext EvaluateFallback(string projectPath)
    {
        string projectDir = Path.GetDirectoryName(projectPath) ?? ".";
        string name = Path.GetFileNameWithoutExtension(projectPath);
        var csFiles = new List<string>();
        var awauiFiles = new List<string>();
        var importsFiles = new List<string>();
        var twSheets = new List<string>();

        if (Directory.Exists(projectDir))
        {
            foreach (string f in Directory.EnumerateFiles(projectDir, "*.cs", SearchOption.AllDirectories))
            {
                if (!IsIgnoredBuildPath(f, projectDir))
                    csFiles.Add(Path.GetFullPath(f));
            }
            ScanAwauiFiles(projectDir, awauiFiles, importsFiles);
            foreach (string f in Directory.EnumerateFiles(projectDir, "*.css", SearchOption.AllDirectories))
            {
                if (!IsIgnoredBuildPath(f, projectDir) && !f.EndsWith(".awaui.css", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        string text = File.ReadAllText(f);
                        if (text.Contains("tailwindcss", StringComparison.OrdinalIgnoreCase))
                            twSheets.Add(Path.GetFullPath(f));
                    }
                    catch { }
                }
            }
        }

        string? fallbackTargetPath = null;
        var fallbackRefs = new List<string>();
        var seenFallbackNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        bool fallbackImplicitUsings = false;
        string? declaredTfm = null;
        try
        {
            var xdoc = XDocument.Load(projectPath);
            string? iu = xdoc.Descendants()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "ImplicitUsings", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();
            fallbackImplicitUsings = string.Equals(iu, "enable", StringComparison.OrdinalIgnoreCase)
                || string.Equals(iu, "true", StringComparison.OrdinalIgnoreCase);
            declaredTfm = xdoc.Descendants()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "TargetFramework", StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(declaredTfm))
            {
                string? tfms = xdoc.Descendants()
                    .FirstOrDefault(e => string.Equals(e.Name.LocalName, "TargetFrameworks", StringComparison.OrdinalIgnoreCase))
                    ?.Value;
                declaredTfm = SelectBestDesktopTfm(tfms);
            }
        }
        catch { }

        // Prefer NuGet compile references from obj/project.assets.json (works even for NativeAOT or uncopied bin/ outputs,
        // ensuring packages such as AwAUI.Mvvm are always visible to the Roslyn semantic model).
        string? resolvedAssetsTfm = null;
        if (TryResolveReferencesFromAssetsFile(projectPath, declaredTfm, out resolvedAssetsTfm, out List<string> assetsCompileRefs))
        {
            foreach (string dll in assetsCompileRefs)
            {
                string simple = Path.GetFileNameWithoutExtension(dll);
                if (!string.IsNullOrEmpty(simple) && seenFallbackNames.Add(simple))
                    fallbackRefs.Add(dll);
            }
        }

        string binDir = Path.Combine(projectDir, "bin");
        if (Directory.Exists(binDir))
        {
            try
            {
                string expectedDll = name + ".dll";
                fallbackTargetPath = Directory.EnumerateFiles(binDir, expectedDll, SearchOption.AllDirectories)
                    .OrderByDescending(f => File.GetLastWriteTimeUtc(f))
                    .FirstOrDefault();
                if (!string.IsNullOrEmpty(fallbackTargetPath))
                {
                    string? outDir = Path.GetDirectoryName(fallbackTargetPath);
                    if (!string.IsNullOrEmpty(outDir) && Directory.Exists(outDir))
                    {
                        foreach (string dll in Directory.EnumerateFiles(outDir, "*.dll", SearchOption.TopDirectoryOnly))
                        {
                            string fullDll = Path.GetFullPath(dll);
                            if (string.Equals(fullDll, Path.GetFullPath(fallbackTargetPath!), StringComparison.OrdinalIgnoreCase))
                                continue;
                            string simple = Path.GetFileNameWithoutExtension(fullDll);
                            if (!string.IsNullOrEmpty(simple) && seenFallbackNames.Add(simple))
                                fallbackRefs.Add(fullDll);
                        }
                    }
                }
            }
            catch { }
        }

        string fallbackTfm = !string.IsNullOrWhiteSpace(resolvedAssetsTfm)
            ? resolvedAssetsTfm!
            : (!string.IsNullOrWhiteSpace(declaredTfm) ? declaredTfm! : "net11.0");

        return new ProjectContext(
            projectPath,
            name,
            name,
            fallbackTfm,
            fallbackTargetPath,
            Array.Empty<string>(),
            new[] { "AwAUI.Controls", "AwAUI.Controls.Primitives" },
            fallbackRefs,
            csFiles,
            awauiFiles,
            importsFiles,
            twSheets,
            Array.Empty<string>(),
            isFallback: true,
            implicitUsingsEnabled: fallbackImplicitUsings);
    }

    internal static bool TryResolveReferencesFromAssetsFile(
        string projectPath,
        string? preferredTfm,
        out string? resolvedTfm,
        out List<string> compileRefs)
    {
        resolvedTfm = null;
        compileRefs = new List<string>();
        try
        {
            string? projectDir = Path.GetDirectoryName(Path.GetFullPath(projectPath));
            if (string.IsNullOrEmpty(projectDir)) return false;
            string assetsPath = Path.Combine(projectDir, "obj", "project.assets.json");
            if (!File.Exists(assetsPath)) return false;

            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(assetsPath));
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("targets", out JsonElement targets) || targets.ValueKind != JsonValueKind.Object)
                return false;

            var packageFolders = new List<string>();
            if (root.TryGetProperty("packageFolders", out JsonElement pfObj) && pfObj.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in pfObj.EnumerateObject())
                {
                    if (!string.IsNullOrWhiteSpace(p.Name))
                        packageFolders.Add(p.Name);
                }
            }
            if (packageFolders.Count == 0) return false;

            var libraryPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.TryGetProperty("libraries", out JsonElement libsObj) && libsObj.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty lib in libsObj.EnumerateObject())
                {
                    if (lib.Value.ValueKind != JsonValueKind.Object) continue;
                    if (lib.Value.TryGetProperty("type", out JsonElement typeEl)
                        && !string.Equals(typeEl.GetString(), "package", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    if (lib.Value.TryGetProperty("path", out JsonElement pathEl) && pathEl.ValueKind == JsonValueKind.String)
                    {
                        string? rel = pathEl.GetString();
                        if (!string.IsNullOrWhiteSpace(rel))
                            libraryPaths[lib.Name] = rel!;
                    }
                }
            }

            JsonProperty? selectedTarget = SelectAssetsTarget(targets, preferredTfm);
            if (selectedTarget is null) return false;

            string targetKey = selectedTarget.Value.Name;
            int slash = targetKey.IndexOf('/');
            resolvedTfm = slash > 0 ? targetKey.Substring(0, slash) : targetKey;

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty entry in selectedTarget.Value.Value.EnumerateObject())
            {
                if (entry.Value.ValueKind != JsonValueKind.Object) continue;
                if (!libraryPaths.TryGetValue(entry.Name, out string? libRelPath)) continue;

                bool addedCompile = CollectAssetDlls(entry.Value, "compile", libRelPath, packageFolders, seen, compileRefs);
                if (!addedCompile)
                    CollectAssetDlls(entry.Value, "runtime", libRelPath, packageFolders, seen, compileRefs);
            }
            return compileRefs.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    static JsonProperty? SelectAssetsTarget(JsonElement targets, string? preferredTfm)
    {
        var all = new List<JsonProperty>();
        foreach (JsonProperty prop in targets.EnumerateObject())
        {
            if (prop.Value.ValueKind == JsonValueKind.Object)
                all.Add(prop);
        }
        if (all.Count == 0) return null;

        if (!string.IsNullOrWhiteSpace(preferredTfm))
        {
            foreach (JsonProperty p in all)
                if (string.Equals(p.Name, preferredTfm, StringComparison.OrdinalIgnoreCase))
                    return p;
            string prefix = preferredTfm + "/";
            foreach (JsonProperty p in all)
                if (p.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return p;
        }

        // Prefer RID-agnostic desktop TFMs first, then RID-qualified desktop TFMs
        foreach (string pref in new[] { "net11.0", "net10.0", "net9.0", "net8.0" })
        {
            foreach (JsonProperty p in all)
                if (string.Equals(p.Name, pref, StringComparison.OrdinalIgnoreCase))
                    return p;
            foreach (JsonProperty p in all)
                if (p.Name.StartsWith(pref + "/", StringComparison.OrdinalIgnoreCase))
                    return p;
        }

        foreach (JsonProperty p in all)
        {
            if (!p.Name.Contains("browser", StringComparison.OrdinalIgnoreCase)
                && !p.Name.Contains("android", StringComparison.OrdinalIgnoreCase)
                && !p.Name.Contains("ios", StringComparison.OrdinalIgnoreCase))
                return p;
        }
        return all[0];
    }

    static bool CollectAssetDlls(
        JsonElement targetEntry,
        string sectionName,
        string libRelPath,
        List<string> packageFolders,
        HashSet<string> seen,
        List<string> output)
    {
        if (!targetEntry.TryGetProperty(sectionName, out JsonElement sec) || sec.ValueKind != JsonValueKind.Object)
            return false;

        bool added = false;
        foreach (JsonProperty asset in sec.EnumerateObject())
        {
            string relAsset = asset.Name;
            if (!relAsset.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                continue;
            if (relAsset.EndsWith("/_._", StringComparison.Ordinal) || relAsset.Equals("_._", StringComparison.Ordinal))
                continue;

            string normalizedLib = libRelPath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            string normalizedAsset = relAsset.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);

            foreach (string folder in packageFolders)
            {
                string candidate = Path.GetFullPath(Path.Combine(folder, normalizedLib, normalizedAsset));
                if (File.Exists(candidate))
                {
                    if (seen.Add(candidate))
                        output.Add(candidate);
                    added = true;
                    break;
                }
            }
        }
        return added;
    }

    static List<string> GetReferenceItemPaths(JsonElement root, string itemName, string projectDir)
    {
        var list = new List<string>();
        if (!root.TryGetProperty("Items", out JsonElement items)
            || !items.TryGetProperty(itemName, out JsonElement arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement item in arr.EnumerateArray())
        {
            string? path = null;
            if (item.TryGetProperty("FullPath", out JsonElement fp) && fp.ValueKind == JsonValueKind.String)
                path = fp.GetString();
            else if (item.TryGetProperty("Identity", out JsonElement id) && id.ValueKind == JsonValueKind.String)
                path = id.GetString();

            if (string.IsNullOrWhiteSpace(path)) continue;
            string full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(projectDir, path));

            if (!File.Exists(full))
            {
                if (item.TryGetProperty("ReferenceAssembly", out JsonElement ra) && ra.ValueKind == JsonValueKind.String)
                {
                    string? raPath = ra.GetString();
                    if (!string.IsNullOrWhiteSpace(raPath))
                    {
                        string raFull = Path.IsPathRooted(raPath) ? Path.GetFullPath(raPath) : Path.GetFullPath(Path.Combine(projectDir, raPath));
                        if (File.Exists(raFull)) full = raFull;
                    }
                }
                if (!File.Exists(full))
                {
                    string? alt = TrySwapBuildConfigurationPath(full);
                    if (alt is not null) full = alt;
                }
            }

            if (seen.Add(full)) list.Add(full);
        }
        return list;
    }

    static string? TrySwapBuildConfigurationPath(string path)
    {
        char sep = Path.DirectorySeparatorChar;
        string debugSeg = $"{sep}bin{sep}Debug{sep}";
        string releaseSeg = $"{sep}bin{sep}Release{sep}";
        int idx = path.IndexOf(debugSeg, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string candidate = path.Substring(0, idx) + releaseSeg + path.Substring(idx + debugSeg.Length);
            if (File.Exists(candidate)) return candidate;
        }
        idx = path.IndexOf(releaseSeg, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            string candidate = path.Substring(0, idx) + debugSeg + path.Substring(idx + releaseSeg.Length);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    static void ScanAwauiFiles(string projectDir, List<string> awauiFiles, List<string> importsFiles)
    {
        if (!Directory.Exists(projectDir)) return;
        var seenAwaui = new HashSet<string>(awauiFiles, StringComparer.OrdinalIgnoreCase);
        var seenImports = new HashSet<string>(importsFiles, StringComparer.OrdinalIgnoreCase);

        foreach (string f in Directory.EnumerateFiles(projectDir, "*.awaui", SearchOption.AllDirectories))
        {
            if (IsIgnoredBuildPath(f, projectDir)) continue;
            string full = Path.GetFullPath(f);
            if (string.Equals(Path.GetFileName(full), "_Imports.awaui", StringComparison.OrdinalIgnoreCase))
            {
                if (seenImports.Add(full)) importsFiles.Add(full);
            }
            else
            {
                if (seenAwaui.Add(full)) awauiFiles.Add(full);
            }
        }
    }

    internal static bool IsIgnoredBuildPath(string path, string projectDir)
    {
        string rel = Path.GetRelativePath(projectDir, path);
        foreach (string seg in rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (seg.Equals("bin", StringComparison.OrdinalIgnoreCase)
                || seg.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || seg.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
                || seg.Equals(".git", StringComparison.OrdinalIgnoreCase)
                || seg.Equals(".vs", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    static string GetProp(JsonElement root, string name)
    {
        if (root.TryGetProperty("Properties", out JsonElement props)
            && props.TryGetProperty(name, out JsonElement val)
            && val.ValueKind == JsonValueKind.String)
        {
            return val.GetString() ?? string.Empty;
        }
        return string.Empty;
    }

    static List<string> GetItemPaths(JsonElement root, string itemName, string projectDir)
    {
        var list = new List<string>();
        if (!root.TryGetProperty("Items", out JsonElement items)
            || !items.TryGetProperty(itemName, out JsonElement arr)
            || arr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement item in arr.EnumerateArray())
        {
            string? path = null;
            if (item.TryGetProperty("FullPath", out JsonElement fp) && fp.ValueKind == JsonValueKind.String)
                path = fp.GetString();
            else if (item.TryGetProperty("Identity", out JsonElement id) && id.ValueKind == JsonValueKind.String)
                path = id.GetString();

            if (string.IsNullOrWhiteSpace(path)) continue;
            string full = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(projectDir, path));
            if (seen.Add(full)) list.Add(full);
        }
        return list;
    }

    static string[] SplitList(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        return raw.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
