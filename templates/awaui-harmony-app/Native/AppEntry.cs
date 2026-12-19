using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.HarmonyOS;

namespace AwAUIHarmonyApp;

/// <summary>
/// HarmonyOS NEXT NativeAOT 入口：导出 C ABI <c>awaui_ohos_app_init</c>，XComponent 首次创建 Surface 时由
/// <c>awaui_ohos_napi.cpp</c> 调用。<see cref="OhosAppBuilder"/> 创建平台、OpenGL ES 渲染器（不可用时回退软件渲染）、
/// 系统字体与 Fluent 主题，并挂载 <see cref="MainPage"/>；再次调用会先结束上一次运行。
/// </summary>
public static unsafe class AppEntry
{
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Init(int width, int height, double density, delegate* unmanaged[Cdecl]<void> wakeupCallback) =>
        OhosAppBuilder.Create()
            .UseStyleSheet(MainPage.Styles)
            .ConfigureHost(host => host.ClearColor = new Color(15, 23, 42, 255))
            // 页面订阅设备类型变化（手机 / 平板 / 2-in-1），所以从上下文取鸿蒙平台
            .Init(width, height, density, wakeupCallback, context => new MainPage((OhosPlatform)context.Platform));
}
