using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using AwAUI.Diagnostics.Inspection;
using AwAUI.UI.HotReload;

namespace AwAUI.UI;

/// <summary>
/// <see cref="HotReloadInspector"/> 的 UI 层实现：把经由 DevTools JSON-RPC 2.0 通道（如移动端的
/// <c>UseRemoteDevTools()</c> + <c>adb forward</c>）到达的样式补丁与纯 IL 组件补丁直接落地到当前进程的
/// <see cref="HotReloadManager"/> 与 <see cref="HotReloadRegistry"/>，无需 <c>DOTNET_STARTUP_HOOKS</c>。
/// </summary>
internal sealed class ElementHotReloadInspector : HotReloadInspector
{
    static readonly object s_patchGate = new();
    static readonly ConcurrentDictionary<Type, CollectiblePatchContext> s_activePatches = new();
    static readonly ConcurrentDictionary<string, Type?> s_typeCache = new(StringComparer.Ordinal);

    readonly UIRoot _root;

    public ElementHotReloadInspector(UIRoot root)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
    }

    public override HotReloadStatusInfo GetStatus() => new(
        enabled: HotReloadFeature.IsEnabled,
        dynamicCodeSupported: RuntimeFeature.IsDynamicCodeSupported,
        patchCount: HotReloadRegistry.PatchVersion,
        metadataUpdateCount: HotReloadManager.MetadataUpdateCount,
        activeRoots: HotReloadManager.ActiveRootCount);

    public override HotReloadPatchResult ApplyStylePatch(
        string key,
        string css,
        bool isAppStyleSheet = false,
        string? componentTypeName = null,
        bool isGlobalComponentStyle = false)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            EnsureHotReloadEnabled();

            if (!string.IsNullOrWhiteSpace(componentTypeName))
            {
                Type? compType = ResolveLoadedType(componentTypeName!);
                if (compType is null)
                {
                    return new HotReloadPatchResult(
                        false,
                        sw.ElapsedMilliseconds,
                        $"Component type '{componentTypeName}' not found in loaded assemblies.");
                }

                HotReloadRegistry.RegisterStyleOverride(
                    compType,
                    isGlobalComponentStyle ? null : css,
                    isGlobalComponentStyle ? css : null);
                HotReloadManager.NotifyMetadataUpdated(new[] { compType });
                return new HotReloadPatchResult(true, sw.ElapsedMilliseconds);
            }

            if (isAppStyleSheet)
            {
                AppStyleSheets.RegisterOrUpdate(css, key);
                HotReloadManager.NotifyMetadataUpdated(null);
                return new HotReloadPatchResult(true, sw.ElapsedMilliseconds);
            }

            HotReloadManager.ApplyStyleUpdate(key, css);
            return new HotReloadPatchResult(true, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return new HotReloadPatchResult(false, sw.ElapsedMilliseconds, ex.InnerException?.Message ?? ex.Message);
        }
    }

    public override HotReloadPatchResult ApplyComponentPatch(
        string targetTypeName,
        string patchId,
        byte[] dllBytes,
        byte[]? pdbBytes,
        string? scopedCss,
        string? globalCss,
        bool overrideStyles)
    {
        var sw = Stopwatch.StartNew();
        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            return new HotReloadPatchResult(
                false,
                sw.ElapsedMilliseconds,
                "Dynamic IL patch loading is not supported by this runtime (NativeAOT / static AOT). Build in non-AOT Debug mode (CoreCLR JIT) to hot-reload components.");
        }

        try
        {
            EnsureHotReloadEnabled();
            return ApplyComponentPatchDynamic(targetTypeName, patchId, dllBytes, pdbBytes, scopedCss, globalCss, overrideStyles, sw);
        }
        catch (Exception ex)
        {
            return new HotReloadPatchResult(false, sw.ElapsedMilliseconds, ex.InnerException?.Message ?? ex.Message);
        }
    }

    public override HotReloadPatchResult NotifyMetadataUpdate(string? targetTypeName = null)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            EnsureHotReloadEnabled();
            Type[]? updatedTypes = null;
            if (!string.IsNullOrWhiteSpace(targetTypeName))
            {
                Type? resolved = ResolveLoadedType(targetTypeName!);
                if (resolved is not null)
                    updatedTypes = new[] { resolved };
            }

            SvgDocumentCache.Clear();
            HotReloadManager.NotifyMetadataUpdated(updatedTypes);
            return new HotReloadPatchResult(true, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            return new HotReloadPatchResult(false, sw.ElapsedMilliseconds, ex.InnerException?.Message ?? ex.Message);
        }
    }

    void EnsureHotReloadEnabled()
    {
        if (!HotReloadFeature.IsEnabled)
            AppContext.SetSwitch(HotReloadFeature.SwitchName, true);
        HotReloadManager.Attach(_root);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Remote component hot reload only runs in non-AOT Debug builds gated by AwAUI.Diagnostics.Enabled and RuntimeFeature.IsDynamicCodeSupported.")]
    [UnconditionalSuppressMessage("Trimming", "IL2075",
        Justification = "Dynamically loaded patch assemblies are never trimmed; method lookup runs only in non-AOT Debug sessions.")]
    [UnconditionalSuppressMessage("AOT", "IL3050",
        Justification = "Remote component hot reload is explicitly guarded by RuntimeFeature.IsDynamicCodeSupported.")]
    static HotReloadPatchResult ApplyComponentPatchDynamic(
        string targetTypeName,
        string patchId,
        byte[] dllBytes,
        byte[]? pdbBytes,
        string? scopedCss,
        string? globalCss,
        bool overrideStyles,
        Stopwatch sw)
    {
        Type? targetType = ResolveLoadedType(targetTypeName);
        if (targetType is null)
        {
            return new HotReloadPatchResult(
                false,
                sw.ElapsedMilliseconds,
                $"Component type '{targetTypeName}' not found in loaded assemblies.");
        }

        AssemblyLoadContext? targetAlc = AssemblyLoadContext.GetLoadContext(targetType.Assembly);
        var alc = new CollectiblePatchContext($"AwAUI.RemoteHotPatch.{patchId}", targetAlc, targetType.Assembly);
        bool registered = false;
        try
        {
            using var dllStream = new MemoryStream(dllBytes, writable: false);
            using var pdbStream = pdbBytes is { Length: > 0 } ? new MemoryStream(pdbBytes, writable: false) : null;
            Assembly patchAsm = pdbStream is not null
                ? alc.LoadFromStream(dllStream, pdbStream)
                : alc.LoadFromStream(dllStream);

            MethodInfo? buildMethod = null;
            foreach (Type t in patchAsm.GetTypes())
            {
                MethodInfo? m = t.GetMethod("Build", BindingFlags.Public | BindingFlags.Static, new[] { typeof(Component) });
                if (m is not null && typeof(Node).IsAssignableFrom(m.ReturnType))
                {
                    buildMethod = m;
                    break;
                }
            }

            if (buildMethod is null)
            {
                return new HotReloadPatchResult(
                    false,
                    sw.ElapsedMilliseconds,
                    "Patch assembly does not contain static Build(Component) entry point.");
            }

            var buildDelegate = (Func<Component, Node>)buildMethod.CreateDelegate(typeof(Func<Component, Node>));
            CollectiblePatchContext? previous = null;
            lock (s_patchGate)
            {
                HotReloadRegistry.RegisterBuildOverride(targetType, buildDelegate, scopedCss, globalCss, overrideStyles);
                s_activePatches.TryGetValue(targetType, out previous);
                s_activePatches[targetType] = alc;
                registered = true;
            }

            if (previous is not null && !ReferenceEquals(previous, alc))
            {
                try { previous.Unload(); }
                catch { }
            }

            SvgDocumentCache.Clear();
            HotReloadManager.NotifyMetadataUpdated(new[] { targetType });
            return new HotReloadPatchResult(true, sw.ElapsedMilliseconds);
        }
        finally
        {
            if (!registered)
            {
                try { alc.Unload(); }
                catch { }
            }
        }
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "Remote hot reload resolves component types by full name only inside Debug DevTools sessions.")]
    static Type? ResolveLoadedType(string fullTypeName)
    {
        if (s_typeCache.TryGetValue(fullTypeName, out var cached) && cached is not null)
            return cached;
        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (asm.IsDynamic) continue;
            Type? t = asm.GetType(fullTypeName, throwOnError: false);
            if (t is not null)
            {
                s_typeCache[fullTypeName] = t;
                return t;
            }
        }
        return null;
    }

    sealed class CollectiblePatchContext(string name, AssemblyLoadContext? targetAlc, Assembly? targetAssembly)
        : AssemblyLoadContext(name, isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (targetAssembly is not null
                && string.Equals(targetAssembly.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
            {
                return targetAssembly;
            }
            if (targetAlc is not null)
            {
                foreach (Assembly loaded in targetAlc.Assemblies)
                {
                    if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                        return loaded;
                }
                try
                {
                    return targetAlc.LoadFromAssemblyName(assemblyName);
                }
                catch { }
            }
            foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(loaded.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            }
            return null;
        }
    }
}
