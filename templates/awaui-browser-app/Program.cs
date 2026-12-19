using System.Threading.Tasks;
using AwAUI.Browser;

namespace AwAUIBrowserApp;

/// <summary>
/// WebAssembly 浏览器入口：把 <see cref="MainPage"/> 挂到 wwwroot/index.html 里 id 为 <c>app</c> 的 canvas 上。
/// 默认 WebGL2 GPU 渲染（不可用时自动回退软件渲染，<c>?renderer=software</c> 强制软件渲染）、内置 Noto Sans 字体、Fluent 主题。
/// </summary>
public static class Program
{
    public static Task<int> Main(string[] args) =>
        BrowserAppBuilder.Create()
            // 内置字体只覆盖拉丁 / 希腊 / 西里尔文字。显示中日韩文字时把字体放进 wwwroot/fonts/ 并取消注释：
            // .UseFallbackFont("fonts/NotoSansSC-Regular.otf")
            .RunAsync<MainPage>(args);
}
