using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;

namespace AwAUICrossApp.HarmonyOS;

public static unsafe class AppEntry
{
    // XComponent 创建 Surface 时由 awaui_ohos_napi.cpp（awaui-harmony-app 模板的 App/ 或 AwAUI.HarmonyOS 的 HostShell）调用；
    // callbacks 提供消息框、剪贴板、分享等宿主服务。OpenGL ES 渲染、系统字体与主题都是默认值
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Init(int width, int height, double density, OhosHostCallbacks* callbacks) =>
        OhosAppBuilder.Create()
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj）：面板停靠在应用视图里，右下角按钮或三指轻触开关；
            // UseRemoteDevTools：电脑上先运行 hdc fport tcp:9230 tcp:9230，再连 ws://127.0.0.1:9230/devtools（awaui harmony build -c Debug）
            .UseDevToolsPanel()
            .UseRemoteDevTools()
#endif
//+:cnd:noEmit
//#endif
            .InitApplication(width, height, density, callbacks, context => new App("HarmonyOS · " + context.Renderer.Name));
}
