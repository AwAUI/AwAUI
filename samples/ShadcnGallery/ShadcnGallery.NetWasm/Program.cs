using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using AwAUI.Browser;
using AwAUI.Browser.Interop;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Rhi.WebGL;
using AwAUI.Shadcn;
using AwAUI.Text;
using AwAUI.UI;
using ShadcnGallery.NetWasm.Bridge;

namespace ShadcnGallery.NetWasm;

/// <summary>
/// NetWasm 页面模块入口：由 <c>main.mjs</c> 调用 <see cref="Start"/> 挂载 <see cref="ShadcnGalleryApp"/>，
/// 页面关闭时调用 <see cref="Stop"/> 释放渲染后端与窗口会话。
/// </summary>
public static partial class Program
{
    const string FontResourceName = "ShadcnGallery.NetWasm.NotoSans-Regular.ttf";
    static readonly string[] GenericFamilies = ["sans-serif", "system-ui", "ui-sans-serif", "serif", "monospace", "ui-monospace"];

    static IDisposable? s_session;
    static RenderBackend? s_backend;

    [JSExport("start")]
    public static async Task Start()
    {
        NetWasmHeap.EnsureSynced();

        string search = BrowserInterop.GetLocationSearch();
        bool useWebGL = search.IndexOf("renderer=software", StringComparison.OrdinalIgnoreCase) < 0
            && search.IndexOf("renderer=canvas", StringComparison.OrdinalIgnoreCase) < 0;
        bool dark = search.IndexOf("dark=1", StringComparison.OrdinalIgnoreCase) >= 0
            || search.IndexOf("theme=dark", StringComparison.OrdinalIgnoreCase) >= 0;

        ShadcnTheme.Register();
        var textEngine = CreateTextEngine();
        var platform = await BrowserPlatform.CreateAsync().ConfigureAwait(true);
        var window = platform.AttachCanvas("app", new BrowserWindowOptions { WebGL = useWebGL });
        s_backend = useWebGL
            ? await WebGLRenderer.CreateAsync(window.Handle, preferGpu: true).ConfigureAwait(true)
            : new SoftwareRenderBackend();

        var lifetime = new SingleViewApplicationLifetime(window, platform, s_backend, textEngine);
        s_session = lifetime.Attach(new ShadcnGalleryApp(dark: dark), Array.Empty<string>());
    }

    [JSExport("stop")]
    public static void Stop()
    {
        s_session?.Dispose();
        s_session = null;
        s_backend?.Dispose();
        s_backend = null;
    }

    static TextEngine CreateTextEngine()
    {
        var fonts = new FontCollection();
        using var stream = typeof(Program).Assembly.GetManifestResourceStream(FontResourceName)
            ?? throw new InvalidOperationException("Missing embedded font resource: " + FontResourceName);
        byte[] bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        fonts.Register(bytes);
        foreach (string family in GenericFamilies)
            fonts.SetGenericFamily(family, "Noto Sans");
        return new DefaultTextEngine(fonts);
    }
}
