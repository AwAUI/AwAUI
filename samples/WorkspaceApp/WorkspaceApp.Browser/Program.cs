using System;
using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Rhi.WebGL;
using AwAUI.Samples.Browser;
using AwAUI.UI;

namespace WorkspaceApp.Browser;

public static class Program
{
    static IDisposable? s_session;
    static RenderBackend? s_backend;

    public static async Task<int> Main(string[] args)
    {
        bool useWebGL = BrowserSampleSupport.WantsWebGL();
        var platform = await BrowserPlatform.CreateAsync();
        var window = platform.AttachCanvas("app", new BrowserWindowOptions { WebGL = useWebGL });
        s_backend = useWebGL
            ? await WebGLRenderer.CreateAsync(window.Handle, preferGpu: true)
            : new SoftwareRenderBackend();

        var lifetime = new SingleViewApplicationLifetime(window, platform, s_backend, BrowserSampleSupport.CreateTextEngine());
        s_session = lifetime.Attach(new WorkspaceApplication(dark: BrowserSampleSupport.WantsDarkTheme(), customChrome: false), args);
        return 0;
    }
}
