using System;
using AwAUI.DevTools;
using AwAUI.UI;

// 放在组合根的命名空间：调用方只需 using AwAUI.Desktop，模板在 Release 中不引用 AwAUI.DevTools 包时也不必条件编译 using
namespace AwAUI.Desktop;

/// <summary><see cref="AwAppBuilder"/> 上的 DevTools 面板装配（由 <c>AwAUI.DevTools</c> 包提供）。</summary>
public static class DevToolsAppBuilderExtensions
{
    /// <summary>
    /// 为应用的每个窗口附加内嵌 DevTools 面板（<see cref="DevToolsPanel.Attach"/>）：F12 进入元素拾取，
    /// <c>Ctrl+Shift+I</c>（macOS 为 <c>Cmd+Option+I</c>）开关面板，启动参数 <c>--devtools</c> 让面板随窗口一起打开。
    /// </summary>
    /// <remarks>
    /// 诊断特性开关（<c>AwAUI.Diagnostics.Enabled</c>，Release 构建默认关闭）关闭时什么也不做，NativeAOT 会裁掉整个面板，
    /// 所以不需要用 <c>#if DEBUG</c> 包住这次调用。附加动作登记为一个 <see cref="AwAppBuilder.ConfigureHost(Action{UIHost, DesktopHostContext})"/> 回调；
    /// 同一个窗口只附加一个面板，重复调用或与手写的 <see cref="DevToolsPanel.Attach"/> 共存时以先执行的选项为准。
    /// </remarks>
    /// <param name="builder">桌面组合根。</param>
    /// <param name="configure">面板选项（所有窗口共用）。</param>
    public static AwAppBuilder UseDevToolsPanel(this AwAppBuilder builder, Action<DevToolsPanelOptions>? configure = null)
    {
        if (builder is null) throw new ArgumentNullException(nameof(builder));
        if (!UIDevToolsOptions.IsDiagnosticsEnabled) return builder;
        var options = new DevToolsPanelOptions();
        configure?.Invoke(options);
        return builder.ConfigureHost((host, context) =>
            DevToolsPanel.Attach(host, context.Platform, context.Renderer, context.TextEngine, options));
    }
}
