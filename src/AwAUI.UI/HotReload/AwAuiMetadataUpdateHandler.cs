using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;

[assembly: MetadataUpdateHandler(typeof(AwAUI.UI.HotReload.AwAuiMetadataUpdateHandler))]

namespace AwAUI.UI.HotReload;

/// <summary>
/// .NET Hot Reload 元数据更新处理器：在 <see cref="UpdateApplication"/> 阶段刷新生成样式登记，
/// 并转发至 <see cref="HotReloadManager.NotifyMetadataUpdated"/>。
/// </summary>
public static class AwAuiMetadataUpdateHandler
{
    public static void ClearCache(Type[]? updatedTypes)
    {
        // 内联 SVG 的解析结果可能已被热更新替换，必须丢弃；UI 刷新仍统一在 UpdateApplication 进行，
        // 这里不重建组件树（否则一次编辑会重建两遍）。
        SvgDocumentCache.Clear();
    }

    public static void UpdateApplication(Type[]? updatedTypes)
    {
        if (!HotReloadFeature.IsEnabled) return;
        RefreshGeneratedStyleRegistrations(updatedTypes);
        HotReloadManager.NotifyMetadataUpdated(updatedTypes);
    }

    /// <summary>
    /// 重新调用带 <see cref="AwAuiHotReloadStylesAttribute"/> 的生成类型的 Register。
    /// 模块初始化器不会在 Hot Reload 后再次运行，因此这里是全局/Tailwind 样式表能热替换的关键补桥。
    /// 注册代码异常不中断其余类型的元数据更新通知。
    /// </summary>
    [UnconditionalSuppressMessage("Trimming", "IL2075",
        Justification = ".NET Hot Reload 只用于未裁剪的开发时进程；裁剪/NativeAOT 发布的应用不会接收元数据更新。")]
    internal static void RefreshGeneratedStyleRegistrations(Type[]? updatedTypes)
    {
        Type[] types;
        if (updatedTypes is null)
        {
            // dotnet watch 与部分 EnC 宿主用 null 表示“所有类型”：刷新登记过的生成样式类型，
            // 否则全局 / Tailwind 样式会在这些宿主下悄悄保持旧版本。
            types = AwAuiHotReloadStyleRegistry.GetRegisteredTypes();
        }
        else
        {
            // 首次注册即登记：之后即便收到 null 更新也能刷新这个类型。
            AwAuiHotReloadStyleRegistry.Register(updatedTypes);
            types = updatedTypes;
        }

        foreach (Type type in types)
        {
            if (!type.IsDefined(typeof(AwAuiHotReloadStylesAttribute), inherit: false)) continue;
            MethodInfo? register = null;
            foreach (MethodInfo method in type.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (method.Name != "Register" || method.GetParameters().Length != 0) continue;
                register = method;
                break;
            }
            if (register is null) continue;
            try
            {
                register.Invoke(null, null);
            }
            catch (TargetInvocationException)
            {
            }
            catch (MethodAccessException)
            {
            }
        }
    }
}
