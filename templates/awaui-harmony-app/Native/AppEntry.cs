using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;
using AwAUI.Rhi.Gles;
using AwAUI.Text;
using AwAUI.UI;

namespace AwAUIHarmonyApp;

/// <summary>
/// HarmonyOS NEXT NativeAOT 入口：导出 C ABI <c>awaui_ohos_app_init</c>，
/// 在 <c>XComponent</c> 首次创建 Surface 时初始化 <see cref="OhosPlatform"/>、
/// <see cref="GlesRenderer"/>、<see cref="SystemFonts.Default"/> 与 <see cref="AwApp.CreateHost"/>。
/// </summary>
public static unsafe class AppEntry
{
    static OhosPlatform? s_platform;
    static RenderBackend? s_renderer;
    static UIHost? s_host;

    sealed class NativeWakeupHostBridge : OhosHostBridge
    {
        readonly delegate* unmanaged[Cdecl]<void> _wakeup;

        public NativeWakeupHostBridge(delegate* unmanaged[Cdecl]<void> wakeup) => _wakeup = wakeup;

        public override void RequestWakeup()
        {
            if (_wakeup != null) _wakeup();
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Init(
        int width,
        int height,
        double density,
        delegate* unmanaged[Cdecl]<void> wakeupCallback)
    {
        try
        {
            Teardown();

            OhosHostBridge hostBridge = wakeupCallback != null
                ? new NativeWakeupHostBridge(wakeupCallback)
                : new DefaultOhosHostBridge();

            var platform = new OhosPlatform(hostBridge, width, height, density);
            OhosNativeHost.Attach(platform);

            RenderBackend renderer = GlesRenderer.Create(preferGpu: true);
            var fonts = new FontCollection { SystemFonts = SystemFonts.Default };
            var textEngine = new DefaultTextEngine(fonts);

            var options = new WindowOptions
            {
                Title = "AwAUIHarmonyApp",
            };

            var root = new MainPage(platform);
            UIHost host = AwApp.CreateHost(platform, options, renderer, textEngine, root, MainPage.Styles);
            host.ClearColor = new Color(15, 23, 42, 255);
            host.RequestFrame();

            s_platform = platform;
            s_renderer = renderer;
            s_host = host;
            return 0;
        }
        catch
        {
            Teardown();
            return -1;
        }
    }

    static void Teardown()
    {
        if (s_host is not null)
        {
            s_host.Dispose();
            s_host = null;
        }

        if (s_renderer is not null)
        {
            s_renderer.Dispose();
            s_renderer = null;
        }

        if (s_platform is not null)
        {
            OhosNativeHost.Detach(s_platform);
            s_platform.Dispose();
            s_platform = null;
        }
    }
}
