using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 带 <see cref="AwAuiHotReloadStylesAttribute"/> 的生成样式类型登记表。
/// 元数据更新携带类型列表时把它们登记到这里；当宿主以 <c>updatedTypes == null</c>（表示“所有类型”）通知更新时，
/// 处理器用本表刷新全部登记类型——首次遇到 null 时会扫描已加载程序集补齐尚未登记的类型。
/// </summary>
internal static class AwAuiHotReloadStyleRegistry
{
    static readonly object s_gate = new();
    static readonly HashSet<Type> s_types = new();
    static readonly HashSet<Assembly> s_scannedAssemblies = new();

    /// <summary>登记给定类型中带 <see cref="AwAuiHotReloadStylesAttribute"/> 的项（忽略 null 与未标记类型）。</summary>
    public static void Register(Type[]? types)
    {
        if (types is null) return;

        lock (s_gate)
        {
            foreach (var type in types)
            {
                if (type is null || !IsAttributed(type)) continue;
                s_types.Add(type);
            }
        }
    }

    /// <summary>
    /// 返回所有已登记的类型。扫描已加载程序集（每个程序集只扫描一次），补上“首次元数据更新就是 null”时
    /// 还没有机会经过 <see cref="Register"/> 的生成类型，也覆盖之后才加载的程序集。
    /// </summary>
    public static Type[] GetRegisteredTypes()
    {
        lock (s_gate)
        {
            ScanAssembliesLocked();

            if (s_types.Count == 0) return Array.Empty<Type>();

            var result = new Type[s_types.Count];
            s_types.CopyTo(result);
            return result;
        }
    }

    static bool IsAttributed(Type type) =>
        type.IsDefined(typeof(AwAuiHotReloadStylesAttribute), inherit: false);

    // .NET Hot Reload 只用于未裁剪的开发时进程；裁剪/NativeAOT 发布不会接收元数据更新，也不会走到这里。
    [UnconditionalSuppressMessage("Trimming", "IL2026",
        Justification = "仅在 .NET Hot Reload 开发进程中扫描已加载程序集的生成样式类型；Release/NativeAOT 下该路径被 FeatureSwitchDefinition 裁剪。")]
    static void ScanAssembliesLocked()
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        var uiAssembly = typeof(AwAuiHotReloadStyleRegistry).Assembly;

        foreach (var assembly in assemblies)
        {
            if (assembly.IsDynamic || ReferenceEquals(assembly, uiAssembly)) continue;
            if (!s_scannedAssemblies.Add(assembly)) continue;

            try
            {
                foreach (var type in assembly.GetTypes())
                {
                    if (type is not null && IsAttributed(type))
                        s_types.Add(type);
                }
            }
            catch (ReflectionTypeLoadException ex)
            {
                if (ex.Types is null) continue;
                foreach (var type in ex.Types)
                {
                    if (type is not null && IsAttributed(type))
                        s_types.Add(type);
                }
            }
            catch (NotSupportedException)
            {
                // 动态程序集（例如 Reflection.Emit）无法枚举类型，跳过即可。
            }
            catch (Exception)
            {
                // 程序集可能正在卸载或依赖缺失；扫描是尽力而为，不能中断热重载。
            }
        }
    }
}
