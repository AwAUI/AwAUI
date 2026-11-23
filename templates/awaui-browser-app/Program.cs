using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUIBrowserApp;

/// <summary>
/// 应用入口：创建浏览器平台、附加页面中的 canvas，并用软件渲染后端挂载 <see cref="MainPage"/>。
/// <para>与 samples/BrowserDemo 一样，Main 只做初始化；之后由浏览器的 rAF 与输入事件驱动。</para>
/// </summary>
public static class Program
{
    // 保留宿主与后端：Main 返回后浏览器事件仍要访问它们。
    static SoftwareRenderBackend? s_backend;
    static UIHost? s_host;

    public static async Task<int> Main(string[] args)
    {
        BrowserPlatform platform = await BrowserPlatform.CreateAsync();
        BrowserWindow window = platform.AttachCanvas("app");
        s_backend = new SoftwareRenderBackend();
        s_host = new UIHost(window, s_backend, new DefaultTextEngine(SystemFonts.CreateCollection()), platform.Dispatcher);
        s_host.Mount(new MainPage());
        window.RequestFrame();
        return 0;
    }
}
