using System;
using AwAUI.DevTools;
using AwAUI.UI;

namespace AwAUI.DevTools
{
    /// <summary>
    /// <c>UseDevToolsPanel()</c> 的共同实现（桌面、浏览器、iOS、Android、HarmonyOS 的构建器都继承 <see cref="AppBuilder{TSelf}"/>）。
    /// 公开入口按组合根放在各平台构建器的命名空间里（<c>AwAUI.Desktop</c>、<c>AwAUI.Browser</c> ……），应用只需 using 自己的构建器命名空间，
    /// 模板在 Release 中不引用本包时也不必条件编译 using。
    /// </summary>
    internal static class DevToolsBuilderIntegration
    {
        public static TSelf UseDevToolsPanel<TSelf>(AppBuilder<TSelf> builder, Action<DevToolsPanelOptions>? configure)
            where TSelf : AppBuilder<TSelf>
        {
            if (builder is null) throw new ArgumentNullException(nameof(builder));
            // 诊断特性开关关闭（Release 默认）时什么也不登记：下面对面板与停靠宿主的引用在裁剪时不可达
            if (!UIDevToolsOptions.IsDiagnosticsEnabled) return (TSelf)builder;
            var options = new DevToolsPanelOptions();
            configure?.Invoke(options);
            // 内容就位之后再附加：停靠形态要包装应用的主视图（单视图平台在主视图挂载之后才有内容）
            return builder.ConfigureMountedHost((host, context) => Attach(host, context, options));
        }

        /// <summary>按平台与 <see cref="DevToolsPanelOptions.Mode"/> 附加独立面板窗口或停靠面板；返回附加的对象（没有可包装的内容时为 null）。</summary>
        internal static IDisposable? Attach(UIHost host, AppHostContext context, DevToolsPanelOptions options)
        {
            bool singleView = context.IsSingleView;
            var mode = options.Mode == DevToolsPanelMode.Auto
                ? (singleView ? DevToolsPanelMode.Docked : DevToolsPanelMode.Window)
                : options.Mode;
            // 单视图平台不能打开第二个原生窗口
            if (mode == DevToolsPanelMode.Window && !singleView)
                return DevToolsPanel.Attach(host, context.Platform, context.Renderer, context.TextEngine, options);

            bool openRequested = options.OpenOnAttach
                ?? (AppLaunchOptions.OpenDevToolsRequested || Array.IndexOf(context.Args, AppLaunchOptions.DevToolsArgument) >= 0);
            var dock = CreateDockOptions(singleView, options, openRequested, OperatingSystem.IsBrowser());
            if (!singleView) dock.WithUndock(context.Platform, context.Renderer, context.TextEngine, options);
            options.ConfigureDock?.Invoke(dock);
            return DevToolsDockHost.TryAttach(host, dock);
        }

        /// <summary>
        /// 停靠形态的默认值。单视图平台（手机、平板、浏览器页面）：位置与尺寸跟随视口（<see cref="DevToolsDockOptions.AdaptiveLayout"/>：
        /// 宽屏横向停靠右侧，否则停靠底部约一半高度；面板窄于分栏断点时自动上下分栏），面板关闭时显示浮动开关按钮，
        /// 移动端（非浏览器）另外加大点按区域。
        /// </summary>
        internal static DevToolsDockOptions CreateDockOptions(bool singleView, DevToolsPanelOptions options, bool openRequested, bool browser)
        {
            var dock = new DevToolsDockOptions
            {
                OpenInitially = openRequested,
                OpenOnInspect = options.OpenOnInspect,
                ToggleOnShortcut = options.ToggleOnShortcut,
                TargetId = options.TargetId,
                PairingToken = options.PairingToken,
            };
            if (!singleView) return dock;

            dock.AdaptiveLayout = true;
            dock.ShowLauncher = true;
            dock.TouchFriendly = !browser;
            dock.MinSize = 120f;
            dock.MinAppSize = 120f;
            // 尺寸由自适应布局按视口给出，上限只受应用区域的最小保留量约束
            dock.MaxSize = 4096f;
            return dock;
        }
    }
}

// 每个组合根的命名空间各放一个入口：调用方只 using 自己的构建器命名空间（AwAUI.Desktop / AwAUI.Browser / ……）即可。
// 这些类只是命名空间里的入口，本程序集并不引用任何平台构建器的程序集。

namespace AwAUI.Desktop
{
    /// <summary>桌面构建器（<c>AwAppBuilder</c>）上的 DevTools 面板装配（由 <c>AwAUI.DevTools</c> 包提供）。</summary>
    public static class DevToolsAppBuilderExtensions
    {
        /// <summary>
        /// 为应用的每个窗口附加 DevTools 面板：默认打开独立的面板窗口（<see cref="DevToolsPanel.Attach"/>），
        /// <see cref="DevToolsPanelOptions.Mode"/> 为 <see cref="DevToolsPanelMode.Docked"/> 时停靠在窗口里。
        /// F12 进入元素拾取，<c>Ctrl+Shift+I</c>（macOS 为 <c>Cmd+Option+I</c>）开关面板，启动参数 <c>--devtools</c> 让面板随窗口一起打开。
        /// </summary>
        /// <remarks>
        /// 诊断特性开关（<c>AwAUI.Diagnostics.Enabled</c>，Release 构建默认关闭）关闭时什么也不做，NativeAOT 会裁掉整个面板，
        /// 所以不需要用 <c>#if DEBUG</c> 包住这次调用。同一个窗口只附加一个面板，重复调用或与手写的 <see cref="DevToolsPanel.Attach"/>
        /// 共存时以先执行的选项为准。
        /// </remarks>
        public static TSelf UseDevToolsPanel<TSelf>(this AppBuilder<TSelf> builder, Action<DevToolsPanelOptions>? configure = null)
            where TSelf : AppBuilder<TSelf> =>
            DevToolsBuilderIntegration.UseDevToolsPanel(builder, configure);
    }
}

namespace AwAUI.Browser
{
    /// <summary>浏览器构建器（<c>BrowserAppBuilder</c>）上的 DevTools 面板装配（由 <c>AwAUI.DevTools</c> 包提供）。</summary>
    public static class DevToolsAppBuilderExtensions
    {
        /// <summary>
        /// 在页面的画布里停靠 DevTools 面板（浏览器不能打开第二个原生窗口）：右下角的浮动按钮或 <c>Alt+Shift+D</c> 开关面板
        /// （浏览器把 <c>F12</c> / <c>Ctrl+Shift+I</c> 留给自己的开发者工具），页面地址带 <c>?devtools</c> 时随页面一起打开。
        /// 宽屏时停靠右侧，窄屏停靠底部。诊断特性开关关闭（Release 默认）时什么也不做。
        /// </summary>
        public static TSelf UseDevToolsPanel<TSelf>(this AppBuilder<TSelf> builder, Action<DevToolsPanelOptions>? configure = null)
            where TSelf : AppBuilder<TSelf> =>
            DevToolsBuilderIntegration.UseDevToolsPanel(builder, configure);
    }
}

namespace AwAUI.iOS
{
    /// <summary>iOS 构建器（<c>IosAppBuilder</c>）上的 DevTools 面板装配（由 <c>AwAUI.DevTools</c> 包提供）。</summary>
    public static class DevToolsAppBuilderExtensions
    {
        /// <summary>
        /// 在应用视图里停靠 DevTools 面板：右下角的浮动按钮或三指轻触开关面板，竖屏停靠底部、横屏宽屏停靠右侧，按钮与分隔条按触屏加大。
        /// 需要在电脑上检查时改用（或同时使用）<see cref="AppBuilder{TSelf}.UseRemoteDevTools"/>。诊断特性开关关闭（Release 默认）时什么也不做。
        /// </summary>
        public static TSelf UseDevToolsPanel<TSelf>(this AppBuilder<TSelf> builder, Action<DevToolsPanelOptions>? configure = null)
            where TSelf : AppBuilder<TSelf> =>
            DevToolsBuilderIntegration.UseDevToolsPanel(builder, configure);
    }
}

namespace AwAUI.Android
{
    /// <summary>Android 构建器（<c>AndroidAppBuilder</c>）上的 DevTools 面板装配（由 <c>AwAUI.DevTools</c> 包提供）。</summary>
    public static class DevToolsAppBuilderExtensions
    {
        /// <summary>
        /// 在应用视图里停靠 DevTools 面板：右下角的浮动按钮或三指轻触开关面板，竖屏停靠底部、横屏宽屏停靠右侧，按钮与分隔条按触屏加大。
        /// 需要在电脑上检查时改用（或同时使用）<see cref="AppBuilder{TSelf}.UseRemoteDevTools"/>。诊断特性开关关闭（Release 默认）时什么也不做。
        /// </summary>
        public static TSelf UseDevToolsPanel<TSelf>(this AppBuilder<TSelf> builder, Action<DevToolsPanelOptions>? configure = null)
            where TSelf : AppBuilder<TSelf> =>
            DevToolsBuilderIntegration.UseDevToolsPanel(builder, configure);
    }
}

namespace AwAUI.HarmonyOS
{
    /// <summary>HarmonyOS 构建器（<c>OhosAppBuilder</c>）上的 DevTools 面板装配（由 <c>AwAUI.DevTools</c> 包提供）。</summary>
    public static class DevToolsAppBuilderExtensions
    {
        /// <summary>
        /// 在应用视图里停靠 DevTools 面板：右下角的浮动按钮或三指轻触开关面板，竖屏停靠底部、横屏宽屏停靠右侧，按钮与分隔条按触屏加大。
        /// 需要在电脑上检查时改用（或同时使用）<see cref="AppBuilder{TSelf}.UseRemoteDevTools"/>。诊断特性开关关闭（Release 默认）时什么也不做。
        /// </summary>
        public static TSelf UseDevToolsPanel<TSelf>(this AppBuilder<TSelf> builder, Action<DevToolsPanelOptions>? configure = null)
            where TSelf : AppBuilder<TSelf> =>
            DevToolsBuilderIntegration.UseDevToolsPanel(builder, configure);
    }
}
