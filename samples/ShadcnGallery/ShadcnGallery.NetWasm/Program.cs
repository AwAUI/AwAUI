using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Shadcn;

namespace ShadcnGallery.NetWasm;

/// <summary>
/// NetWasm 页面模块入口：由 <c>main.mjs</c> 调用 <see cref="Start"/> 挂载 <see cref="ShadcnGalleryApp"/>，
/// 页面关闭时调用 <see cref="Stop"/> 释放渲染后端与窗口会话。
/// </summary>
public static partial class Program
{
    [JSExport("start")]
    public static Task Start()
    {
        string search = BrowserAppBuilder.LocationSearch;
        bool dark = search.IndexOf("dark=1", StringComparison.OrdinalIgnoreCase) >= 0
            || search.IndexOf("theme=dark", StringComparison.OrdinalIgnoreCase) >= 0;

        ShadcnTheme.Register();
        return BrowserAppBuilder.Create()
            .RunApplicationAsync(new ShadcnGalleryApp(dark: dark));
    }

    [JSExport("stop")]
    public static void Stop() => BrowserAppBuilder.StopAll();
}
