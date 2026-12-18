using System.Threading.Tasks;
using AwAUI.Browser;

namespace AwAUICrossApp.Browser;

public static class Program
{
    // 挂到 wwwroot/index.html 里 id 为 app 的 canvas；WebGL2 渲染、内置字体与主题都是默认值（?renderer=software 强制软件渲染）
    public static Task<int> Main(string[] args) =>
        BrowserAppBuilder.Create().RunApplicationAsync(new App("WebAssembly"), args);
}
