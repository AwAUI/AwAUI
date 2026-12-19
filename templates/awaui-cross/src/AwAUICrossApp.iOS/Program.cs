using AwAUI.iOS;
using AwAUI.Platform;

namespace AwAUICrossApp.iOS;

public static class Program
{
    // Metal 渲染、系统字体与主题都是默认值
    public static void Main(string[] args) =>
        IosAppBuilder.Create()
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj）：面板停靠在应用视图里，右下角按钮或三指轻触开关；
            // UseRemoteDevTools：模拟器直接连 ws://127.0.0.1:9230/devtools，真机先运行 iproxy 9230 9230
            .UseDevToolsPanel()
            .UseRemoteDevTools()
#endif
//+:cnd:noEmit
//#endif
            .ConfigurePlatform(platform => platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.Default))
            .RunApplication(context => new App("iOS · " + context.Renderer.Name), args);
}
