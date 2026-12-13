using System;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Browser;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Rhi.WebGL;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUIBrowserApp;

/// <summary>
/// WebAssembly 浏览器入口：优先启用 WebGL GPU 渲染（不可用时自动回退到软件渲染），
/// 并通过 <see cref="SingleViewApplicationLifetime"/> 挂载标准 <see cref="Application"/>。
/// </summary>
public static class Program
{
    static IDisposable? s_session;
    static RenderBackend? s_backend;

    public static async Task<int> Main(string[] args)
    {
        bool preferWebGL = Array.IndexOf(args, "--software") < 0;
        BrowserPlatform platform = await BrowserPlatform.CreateAsync();
        BrowserWindow window = platform.AttachCanvas("app", new BrowserWindowOptions { WebGL = preferWebGL });
        s_backend = preferWebGL
            ? await WebGLRenderer.CreateAsync(window.Handle, preferGpu: true)
            : new SoftwareRenderBackend();

        var lifetime = new SingleViewApplicationLifetime(window, platform, s_backend, new DefaultTextEngine(SystemFonts.CreateCollection()))
        {
            HostConfiguring = host => host.UseFluentTheme(),
        };
        s_session = lifetime.Attach(new BrowserApp(), args);
        return 0;
    }
}

public sealed class BrowserApp : Application
{
    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is SingleViewApplicationLifetime singleView)
            singleView.MainView = new MainPage();
    }
}
