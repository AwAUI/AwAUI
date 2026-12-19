using AwAUI;
using AwAUI.iOS;
using AwAUI.Platform;

namespace AwAUIIosApp;

/// <summary>
/// iOS 应用入口：<see cref="IosAppBuilder"/> 启动 UIKit 消息循环，在场景就绪后挂载 <see cref="MainPage"/>。
/// 默认 Metal GPU 渲染（不可用时自动回退软件渲染）、系统字体与 Fluent 主题。
/// </summary>
public static class Program
{
    public static void Main(string[] args) =>
        IosAppBuilder.Create()
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj），Release 与发布输出里没有它：
            // 面板停靠在应用视图里，右下角按钮或三指轻触开关；UseRemoteDevTools 让电脑上的 DevTools 经端口转发连进来（见 README）
            // 模拟器与电脑共用回环地址，直接连 ws://127.0.0.1:9230/devtools；真机先运行 iproxy 9230 9230
            .UseDevToolsPanel()
            .UseRemoteDevTools()
#endif
//+:cnd:noEmit
//#endif
            .UseStyleSheet(MainPage.Styles)
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent))
            .ConfigureHost(host => host.ClearColor = new Color(15, 23, 42, 255))
            // 页面用平台服务做触觉反馈与状态栏切换，所以通过上下文构造；不需要时写 .Run<MainPage>(args)
            .Run(args, context => new MainPage(context.Platform, context.Renderer.Name));
}
