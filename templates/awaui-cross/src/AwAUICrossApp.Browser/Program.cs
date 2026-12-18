using System;
using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Rhi.WebGL;
using AwAUI.Text;
//#if (UseFluent)
using AwAUI.Themes.Fluent;
//#endif
using AwAUI.UI;

namespace AwAUICrossApp.Browser;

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

        var lifetime = new SingleViewApplicationLifetime(window, platform, s_backend, CreateTextEngine())
        {
//#if (UseFluent)
            HostConfiguring = host => host.UseFluentTheme(),
//#endif
        };
        s_session = lifetime.Attach(new App("WebAssembly"), args);
        return 0;
    }

    static DefaultTextEngine CreateTextEngine()
    {
        var fonts = new FontCollection();
        using var stream = typeof(Program).Assembly.GetManifestResourceStream("NotoSans-Regular.ttf")
            ?? throw new InvalidOperationException("Missing embedded font resource: NotoSans-Regular.ttf");
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        fonts.Register(bytes);
        string[] generics = ["sans-serif", "system-ui", "ui-sans-serif", "serif", "monospace", "ui-monospace"];
        foreach (string family in generics)
            fonts.SetGenericFamily(family, "Noto Sans");
        return new DefaultTextEngine(fonts);
    }
}
