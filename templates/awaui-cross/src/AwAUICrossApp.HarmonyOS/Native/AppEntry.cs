using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.HarmonyOS;

namespace AwAUICrossApp.HarmonyOS;

public static unsafe class AppEntry
{
    // XComponent 创建 Surface 时由 awaui_ohos_napi.cpp 调用；OpenGL ES 渲染、系统字体与主题都是默认值
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Init(int width, int height, double density, delegate* unmanaged[Cdecl]<void> wakeupCallback) =>
        OhosAppBuilder.Create()
            .InitApplication(width, height, density, wakeupCallback, context => new App("HarmonyOS · " + context.Renderer.Name));
}
