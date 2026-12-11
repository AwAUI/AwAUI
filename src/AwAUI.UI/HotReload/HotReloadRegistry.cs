using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;

namespace AwAUI.UI.HotReload;

/// <summary>可变的调试期槽位装箱容器（支持值类型与引用类型字段的赋值、自增与 <c>ref</c> 访问）。</summary>
public sealed class HotReloadBox<T>
{
    public T Value;
    public HotReloadBox(T value) => Value = value;
}

/// <summary>
/// 运行时组件热替换注册表（Phase 2 F5 Debug Hot Reload）：
/// 允许调试期补丁程序集（通过可回收 <see cref="System.Runtime.Loader.AssemblyLoadContext"/> 加载）
/// 接管指定组件类型的 <c>Build()</c>、作用域/全局样式，并在活体组件实例上安全存取调试期新增的状态槽位。
/// <para>
/// 所有热路径入口都受 <see cref="HotReloadFeature.IsEnabled"/> 门控；Release / NativeAOT 关闭热重载开关后，
/// 本类与全部引用会被 ILLink / ILC 完整裁剪，产生零运行时开销。
/// </para>
/// </summary>
public static class HotReloadRegistry
{
    sealed class PatchEntry
    {
        public Func<Component, Node>? BuildOverride;
        public bool HasScopedCss;
        public string? ScopedCss;
        public bool HasGlobalCss;
        public string? GlobalCss;
    }

    static readonly ConcurrentDictionary<Type, PatchEntry> s_patches = new();
    static readonly ConditionalWeakTable<Component, ConcurrentDictionary<string, object?>> s_slots = new();
    static volatile bool s_hasAnyOverrides;
    static long s_patchVersion;

    /// <summary>是否已登记任何组件热替换补丁（未激活时供 <c>Build()</c> 热路径做单次无锁快判）。</summary>
    public static bool HasAnyOverrides => s_hasAnyOverrides;

    /// <summary>已应用的热替换补丁累计版本号。</summary>
    public static long PatchVersion => Interlocked.Read(ref s_patchVersion);

    /// <summary>
    /// 为 <paramref name="componentType"/> 登记新的 <c>Build</c> 委托及可选样式覆写。
    /// 相同类型多次登记时直接替换旧委托，方便卸载上一版补丁程序集。
    /// </summary>
    public static void RegisterBuildOverride(
        Type componentType,
        Func<Component, Node> buildOverride,
        string? scopedCss = null,
        string? globalCss = null,
        bool overrideStyles = false)
    {
        if (componentType is null) throw new ArgumentNullException(nameof(componentType));
        if (buildOverride is null) throw new ArgumentNullException(nameof(buildOverride));

        s_patches.AddOrUpdate(
            componentType,
            _ => new PatchEntry
            {
                BuildOverride = buildOverride,
                HasScopedCss = overrideStyles,
                ScopedCss = scopedCss,
                HasGlobalCss = overrideStyles,
                GlobalCss = globalCss,
            },
            (_, existing) =>
            {
                existing.BuildOverride = buildOverride;
                if (overrideStyles)
                {
                    existing.HasScopedCss = true;
                    existing.ScopedCss = scopedCss;
                    existing.HasGlobalCss = true;
                    existing.GlobalCss = globalCss;
                }
                return existing;
            });

        s_hasAnyOverrides = true;
        Interlocked.Increment(ref s_patchVersion);
    }

    /// <summary>仅为 <paramref name="componentType"/> 登记或更新组件样式覆写（不替换 <c>Build()</c>，未提供的那一侧保持组件原有样式）。</summary>
    public static void RegisterStyleOverride(Type componentType, string? scopedCss, string? globalCss)
    {
        if (componentType is null) throw new ArgumentNullException(nameof(componentType));

        s_patches.AddOrUpdate(
            componentType,
            _ => new PatchEntry
            {
                HasScopedCss = scopedCss is not null,
                ScopedCss = scopedCss,
                HasGlobalCss = globalCss is not null,
                GlobalCss = globalCss,
            },
            (_, existing) =>
            {
                if (scopedCss is not null)
                {
                    existing.HasScopedCss = true;
                    existing.ScopedCss = scopedCss;
                }
                if (globalCss is not null)
                {
                    existing.HasGlobalCss = true;
                    existing.GlobalCss = globalCss;
                }
                return existing;
            });

        s_hasAnyOverrides = true;
        Interlocked.Increment(ref s_patchVersion);
    }

    /// <summary>查询 <paramref name="component"/> 是否存在活跃的 <c>Build</c> 热替换委托。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryGetBuildOverride(Component component, out Func<Component, Node>? buildOverride)
    {
        if (!s_hasAnyOverrides || component is null)
        {
            buildOverride = null;
            return false;
        }

        Type type = component.GetType();
        if (s_patches.TryGetValue(type, out PatchEntry? entry) && entry.BuildOverride is not null)
        {
            buildOverride = entry.BuildOverride;
            return true;
        }

        if (type.IsGenericType
            && s_patches.TryGetValue(type.GetGenericTypeDefinition(), out PatchEntry? genericEntry)
            && genericEntry.BuildOverride is not null)
        {
            buildOverride = genericEntry.BuildOverride;
            return true;
        }

        buildOverride = null;
        return false;
    }

    /// <summary>查询 <paramref name="componentType"/> 是否存在活跃的样式热替换覆写。</summary>
    public static bool TryGetStyleOverride(Type componentType, out string? scopedCss, out string? globalCss)
    {
        if (s_hasAnyOverrides && componentType is not null)
        {
            if (s_patches.TryGetValue(componentType, out PatchEntry? entry) && (entry.HasScopedCss || entry.HasGlobalCss))
            {
                scopedCss = entry.ScopedCss;
                globalCss = entry.GlobalCss;
                return true;
            }
            if (componentType.IsGenericType
                && s_patches.TryGetValue(componentType.GetGenericTypeDefinition(), out PatchEntry? genEntry)
                && (genEntry.HasScopedCss || genEntry.HasGlobalCss))
            {
                scopedCss = genEntry.ScopedCss;
                globalCss = genEntry.GlobalCss;
                return true;
            }
        }

        scopedCss = null;
        globalCss = null;
        return false;
    }

    /// <summary>仅将已登记的热替换样式覆写应用到对应侧（scoped / global），未覆写的一侧保留组件原有样式。</summary>
    internal static void ApplyStyleOverrides(Type componentType, ref string? scopedCss, ref string? globalCss)
    {
        if (!s_hasAnyOverrides || componentType is null) return;

        PatchEntry? entry = null;
        if (!s_patches.TryGetValue(componentType, out entry) && componentType.IsGenericType)
            s_patches.TryGetValue(componentType.GetGenericTypeDefinition(), out entry);

        if (entry is null) return;
        if (entry.HasScopedCss) scopedCss = entry.ScopedCss;
        if (entry.HasGlobalCss) globalCss = entry.GlobalCss;
    }

    /// <summary>
    /// 在活体组件实例上按名称获取或初始化调试期新增的状态槽位（如热更新期间新加的 <c>State&lt;T&gt;</c> 字段）。
    /// 使用 <see cref="ConditionalWeakTable{TKey, TValue}"/>，组件卸载后自动随 GC 释放。
    /// </summary>
    public static T GetOrAddSlot<T>(Component component, string slotName, Func<T> factory)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        if (string.IsNullOrEmpty(slotName)) throw new ArgumentException("Slot name must not be empty.", nameof(slotName));
        if (factory is null) throw new ArgumentNullException(nameof(factory));

        var bag = s_slots.GetOrCreateValue(component);
        object? value = bag.GetOrAdd(slotName, _ => factory());
        if (value is T typed)
            return typed;

        // 类型在两次热更新之间改变时重建该槽位
        T created = factory();
        bag[slotName] = created;
        return created;
    }

    /// <summary>
    /// 获取或初始化可变装箱槽位（<see cref="HotReloadBox{T}"/>），支持调试期新增的任意值类型/引用类型字段做读写与自增。
    /// </summary>
    public static HotReloadBox<T> GetOrAddBox<T>(Component component, string slotName, Func<T> factory)
    {
        if (component is null) throw new ArgumentNullException(nameof(component));
        if (string.IsNullOrEmpty(slotName)) throw new ArgumentException("Slot name must not be empty.", nameof(slotName));
        if (factory is null) throw new ArgumentNullException(nameof(factory));

        var bag = s_slots.GetOrCreateValue(component);
        object? value = bag.GetOrAdd(slotName, _ => new HotReloadBox<T>(factory()));
        if (value is HotReloadBox<T> typed)
            return typed;

        var created = new HotReloadBox<T>(factory());
        bag[slotName] = created;
        return created;
    }

    /// <summary>移除指定组件类型的热替换覆写。</summary>
    public static bool RemoveOverride(Type componentType)
    {
        if (componentType is null) return false;
        bool removed = s_patches.TryRemove(componentType, out _);
        if (s_patches.IsEmpty) s_hasAnyOverrides = false;
        return removed;
    }

    /// <summary>清空全部热替换覆写（供测试与会话重置使用）。</summary>
    public static void ClearOverrides()
    {
        s_patches.Clear();
        s_hasAnyOverrides = false;
    }
}
