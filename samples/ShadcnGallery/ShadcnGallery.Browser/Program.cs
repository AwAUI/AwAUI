using System;
using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Rhi.WebGL;
using AwAUI.Samples.Browser;
using AwAUI.Shadcn;
using AwAUI.UI;

namespace ShadcnGallery.Browser;

public static class Program
{
    static IDisposable? s_session;
    static RenderBackend? s_backend;

    public static async Task<int> Main(string[] args)
    {
        bool useWebGL = BrowserSampleSupport.WantsWebGL();
        // Start JS module import asynchronously first, then overlap font loading & CSS theme registration while it fetches.
        var platformTask = BrowserPlatform.CreateAsync();
        ShadcnTheme.Register();
        var textEngine = BrowserSampleSupport.CreateTextEngine();

        var platform = await platformTask;
        var window = platform.AttachCanvas("app", new BrowserWindowOptions { WebGL = useWebGL });
        s_backend = useWebGL
            ? await WebGLRenderer.CreateAsync(window.Handle, preferGpu: true)
            : new SoftwareRenderBackend();

        var lifetime = new SingleViewApplicationLifetime(window, platform, s_backend, textEngine);
        s_session = lifetime.Attach(new ShadcnGalleryApp(dark: BrowserSampleSupport.WantsDarkTheme()), args);
        return 0;
    }
}
