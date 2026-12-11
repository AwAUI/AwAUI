using System;
using System.Diagnostics.CodeAnalysis;

namespace AwAUI.UI;

/// <summary>
/// 设计器运行态探测（对标 WPF <c>DesignerProperties.GetIsInDesignMode</c>）。
/// <para>
/// 在 Visual Studio / VS Code / Rider 实时预览进程（<c>AwAUI.PreviewWorker</c>）中为 <c>true</c>；
/// 在真实应用运行时恒为 <c>false</c>，且受 <see cref="FeatureSwitchDefinitionAttribute"/> 门控，
/// Release / NativeAOT 发布下若关闭该特性开关将被静态折叠并完整裁剪。
/// </para>
/// </summary>
public static class DesignMode
{
    /// <summary>特性开关名（<see cref="AppContext"/> 开关，同时也是 MSBuild 裁剪开关名）。</summary>
    public const string SwitchName = "AwAUI.UI.DesignMode";

    /// <summary>当前进程是否正运行在 IDE 实时设计器 / 预览器中。</summary>
    [FeatureSwitchDefinition(SwitchName)]
    public static bool IsInDesignMode =>
        AppContext.TryGetSwitch(SwitchName, out bool enabled) && enabled;
}

/// <summary>
/// 可选的 IDE 预览外壳扩展点：允许用户项目为所有单文件组件预览统一注入业务主题、样式表或 Mock DI 上下文。
/// 通过程序集特性 <see cref="AwAuiPreviewHostAttribute"/> 注册。
/// </summary>
public abstract class PreviewHost
{
    /// <summary>在组件挂载前配置预览 <see cref="UIRoot"/>（例如注册全局样式表或平台服务）。</summary>
    public virtual void ConfigureRoot(UIRoot root) { }

    /// <summary>将单个预览组件节点包裹在主题或 <c>ContextProvider</c> 中返回。</summary>
    public abstract Node Wrap(Node previewContent);
}

/// <summary>
/// 在程序集级别声明自定义的 <see cref="PreviewHost"/> 实现类型，供 IDE 实时预览器自动包裹单文件组件。
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = false)]
public sealed class AwAuiPreviewHostAttribute : Attribute
{
    public AwAuiPreviewHostAttribute(Type hostType)
    {
        HostType = hostType ?? throw new ArgumentNullException(nameof(hostType));
    }

    /// <summary>继承自 <see cref="PreviewHost"/> 且具备公共无参构造函数的类型。</summary>
    public Type HostType { get; }
}
