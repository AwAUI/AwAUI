using System.Threading.Tasks;
using AwAUI.Browser;

namespace AwAUICrossApp.Browser;

public static class Program
{
    // 挂到 wwwroot/index.html 里 id 为 app 的 canvas；WebGL2 渲染、内置字体与主题都是默认值（?renderer=software 强制软件渲染）
    public static Task<int> Main(string[] args) =>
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
            .RunApplicationAsync(new App("WebAssembly"), args);
}
