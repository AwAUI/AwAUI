using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace AwAUI.UI;

/// <summary>
/// 诊断期运行时防线（Issue #275）：当组件声明了公共可写 Prop 或标注了 <see cref="AlwaysRebuildAttribute"/>，
/// 却未重写对应的 <see cref="Component.PropsEqual"/> / <see cref="Component.AdoptProps"/>（通常因为未声明
/// <c>partial</c> 或项目未加载 <c>AwAUI.Generators</c> 源生成器）时，向 <see cref="UIRoot.Diagnostic"/> 发出
/// <c>AW1016</c> 警告，避免父组件重建时静默跳过整棵子树却毫无提示。
/// <para>
/// 调用方必须以 <see cref="UIDevToolsOptions.IsDiagnosticsEnabled"/> 与 <see cref="RuntimeFeature.IsDynamicCodeSupported"/>
/// 守卫：Release 裁剪与 NativeAOT 构建中该分支被常量折叠并完全消除，零反射与零运行时开销。
/// </para>
/// </summary>
internal static class MissingPropsGlueDetector
{
    static readonly Type[] s_componentParamTypes = [typeof(Component)];
    static readonly ConcurrentDictionary<Type, string?> s_cache = new();

    public static string? GetWarningMessage(Type componentType) =>
        s_cache.GetOrAdd(componentType, static t => InspectType(t));

    [UnconditionalSuppressMessage("Trimming", "IL2070",
        Justification = "Only invoked when UIDevToolsOptions.IsDiagnosticsEnabled and RuntimeFeature.IsDynamicCodeSupported are both true; trimmed out in Release and NativeAOT builds.")]
    static string? InspectType(Type type)
    {
        const BindingFlags methodFlags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var propsEqualDecl = type.GetMethod("PropsEqual", methodFlags, binder: null, types: s_componentParamTypes, modifiers: null)?.DeclaringType;
        var adoptPropsDecl = type.GetMethod("AdoptProps", methodFlags, binder: null, types: s_componentParamTypes, modifiers: null)?.DeclaringType;
        var canAdoptPropsDecl = type.GetMethod("CanAdoptProps", methodFlags, binder: null, types: s_componentParamTypes, modifiers: null)?.DeclaringType;

        List<string>? uncoveredProps = null;
        bool missingPropsEqual = false;
        bool missingAdoptProps = false;
        bool missingCanAdoptProps = false;

        foreach (var prop in type.GetProperties(BindingFlags.Instance | BindingFlags.Public))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            if (prop.Name == "Key") continue;

            var getter = prop.GetMethod;
            var setter = prop.SetMethod;
            if (getter is null || !getter.IsPublic || setter is null || !setter.IsPublic) continue;

            var propType = prop.PropertyType;
            if (propType.IsByRefLike || propType.IsPointer || propType.IsFunctionPointer) continue;

            // 虚属性被子类 override 时，基类的 PropsEqual/AdoptProps 经虚分派已覆盖该属性，按基定义声明类型判定
            var declType = getter.GetBaseDefinition().DeclaringType ?? prop.DeclaringType;
            if (declType is null || declType == typeof(Component) || declType == typeof(Node)) continue;

            if (prop.IsDefined(typeof(StateAttribute), inherit: false)
                || prop.IsDefined(typeof(MotionAttribute), inherit: false)
                || prop.IsDefined(typeof(ComputedAttribute), inherit: false)
                || prop.IsDefined(typeof(InjectAttribute), inherit: false))
                continue;

            bool isInitOnly = IsInitOnly(setter);
            bool ignoreInEquals = prop.IsDefined(typeof(PropIgnoreAttribute), inherit: false);

            bool coveredPropsEqual = IsCoveredBy(propsEqualDecl, declType);
            bool coveredAdoptProps = IsCoveredBy(adoptPropsDecl, declType);
            bool coveredCanAdoptProps = IsCoveredBy(canAdoptPropsDecl, declType);

            bool propUncovered = false;
            if (isInitOnly)
            {
                // init-only Prop 可以通过 CanAdoptProps（触发重新挂载）或 PropsEqual 覆盖
                if (!coveredCanAdoptProps && !coveredPropsEqual)
                {
                    propUncovered = true;
                    missingCanAdoptProps = true;
                    if (!ignoreInEquals) missingPropsEqual = true;
                }
            }
            else
            {
                if (!coveredAdoptProps)
                {
                    propUncovered = true;
                    missingAdoptProps = true;
                }
                if (!ignoreInEquals && !coveredPropsEqual)
                {
                    propUncovered = true;
                    missingPropsEqual = true;
                }
            }

            if (propUncovered)
            {
                uncoveredProps ??= new List<string>();
                if (!uncoveredProps.Contains(prop.Name))
                    uncoveredProps.Add(prop.Name);
            }
        }

        // 检查 [AlwaysRebuild] 是否被 PropsEqual 覆盖（即使组件没有任何 Prop）
        bool uncoveredAlwaysRebuild = false;
        for (var t = type; t is not null && t != typeof(Component); t = t.BaseType)
        {
            if (t.IsDefined(typeof(AlwaysRebuildAttribute), inherit: false) && !IsCoveredBy(propsEqualDecl, t))
            {
                uncoveredAlwaysRebuild = true;
                missingPropsEqual = true;
                break;
            }
        }

        if (uncoveredProps is null && !uncoveredAlwaysRebuild) return null;

        var missingMethods = new List<string>(3);
        if (missingPropsEqual) missingMethods.Add("PropsEqual");
        if (missingAdoptProps) missingMethods.Add("AdoptProps");
        if (missingCanAdoptProps && !missingPropsEqual && !missingAdoptProps) missingMethods.Add("CanAdoptProps");
        string methodList = string.Join("/", missingMethods);

        if (uncoveredProps is not null)
        {
            string propList = string.Join(", ", uncoveredProps);
            return "组件 '" + type.Name + "' 声明了 Prop（" + propList + "），但未重写 " + methodList
                + "：父组件重建时该组件及其子树会静默保持旧值。请确认组件声明为 partial 且项目已启用 AwAUI.Generators"
                + "（随 AwAUI.UI / AwAUI.Desktop.App 自动提供；仓库内源码引用需作为 Analyzer 引用 AwAUI.Generators），"
                + "或手动重写 PropsEqual 与 AdoptProps。";
        }

        return "组件 '" + type.Name + "' 标注了 [AlwaysRebuild]，但未重写 PropsEqual"
            + "：父组件重建时该组件会被默认 PropsEqual => true 跳过。请确认组件声明为 partial 且项目已启用 AwAUI.Generators，"
            + "或手动重写 PropsEqual。";
    }

    static bool IsCoveredBy(Type? overrideDeclaringType, Type propDeclaringType)
    {
        if (overrideDeclaringType is null || overrideDeclaringType == typeof(Component)) return false;
        return overrideDeclaringType == propDeclaringType || overrideDeclaringType.IsSubclassOf(propDeclaringType);
    }

    static bool IsInitOnly(MethodInfo setter)
    {
        var mods = setter.ReturnParameter.GetRequiredCustomModifiers();
        for (int i = 0; i < mods.Length; i++)
            if (mods[i] == typeof(IsExternalInit)) return true;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ReportIfMissing(UIRoot root, Component live, ref HashSet<Type>? reported)
    {
        var type = live.GetType();
        var message = GetWarningMessage(type);
        if (message is null) return;
        reported ??= new HashSet<Type>();
        if (!reported.Add(type)) return;
        var diag = new UIDiagnostic("AW1016", DiagnosticSeverity.Warning, message, live);
        root.ReportDiagnostic(diag);
        Trace.WriteLine(diag.ToString());
    }
}
