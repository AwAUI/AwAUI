using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using AwAUI.Browser;

namespace AwAUINetWasmApp;

/// <summary>
/// NetWasm 页面模块入口：由 <c>wwwroot/main.mjs</c> 调用 <see cref="Start"/> 挂载 <see cref="MainPage"/>，
/// 页面卸载时调用 <see cref="Stop"/> 释放渲染器与窗口会话。
/// </summary>
public static partial class Program
{
    [JSExport("start")]
    public static Task Start() =>
        BrowserAppBuilder.Create()
//#if (IncludeDevTools)
//-:cnd:noEmit
#if DEBUG
            // DevTools 只进 Debug 构建（见 csproj）：停靠在页面画布里，右下角按钮或 Alt+Shift+D 开关，地址加 ?devtools 随页面打开
            .UseDevToolsPanel()
#endif
//+:cnd:noEmit
//#endif
            // 内置字体只覆盖拉丁 / 希腊 / 西里尔文字。显示中日韩文字时把字体放进 wwwroot/fonts/ 并取消注释：
            // .UseFallbackFont("fonts/NotoSansSC-Regular.otf")
            .RunAsync<MainPage>();

    [JSExport("stop")]
    public static void Stop() => BrowserAppBuilder.StopAll();
}
