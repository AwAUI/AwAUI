using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;

namespace AwAUIHarmonyApp;

/// <summary>
/// HarmonyOS NEXT NativeAOT 入口：导出 C ABI <c>awaui_ohos_app_init</c>，XComponent 首次创建 Surface 时由
/// <c>awaui_ohos_napi.cpp</c> 调用。<see cref="OhosAppBuilder"/> 创建平台、OpenGL ES 渲染器（不可用时回退软件渲染）、
/// 系统字体与 Fluent 主题，并挂载 <see cref="MainPage"/>；再次调用会先结束上一次运行。
/// 参数 <c>callbacks</c> 是宿主（<c>App/</c>）的回调表：消息框、剪贴板、分享、链接拉起、触觉反馈、系统通知等平台服务经它调用 ArkTS。
/// </summary>
public static unsafe class AppEntry
{
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Init(int width, int height, double density, OhosHostCallbacks* callbacks) =>
        OhosAppBuilder.Create()
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj），Release 与发布输出里没有它：
            // 面板停靠在应用视图里，右下角按钮或三指轻触开关；UseRemoteDevTools 让电脑上的 DevTools 经端口转发连进来（见 README）
            // 电脑上先运行 hdc fport tcp:9230 tcp:9230，再连 ws://127.0.0.1:9230/devtools
            .UseDevToolsPanel()
            .UseRemoteDevTools()
#endif
//+:cnd:noEmit
//#endif
            .UseStyleSheet(MainPage.Styles)
            .ConfigureHost(host => host.ClearColor = new Color(15, 23, 42, 255))
            // 页面订阅设备类型变化（手机 / 平板 / 2-in-1），所以从上下文取鸿蒙平台
            .Init(width, height, density, callbacks, context => new MainPage((OhosPlatform)context.Platform));
}
