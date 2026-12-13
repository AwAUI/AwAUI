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
//#if (UseFluent)
using AwAUI.Themes.Fluent;
//#endif
using AwAUI.UI;

namespace AwAUICrossApp.HarmonyOS;

public static unsafe class AppEntry
{
    static OhosPlatform? s_platform;
    static RenderBackend? s_renderer;
    static IDisposable? s_session;

    sealed class NativeWakeupHostBridge(delegate* unmanaged[Cdecl]<void> wakeup) : OhosHostBridge
    {
        public override void RequestWakeup()
        {
            if (wakeup != null) wakeup();
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_app_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int Init(int width, int height, double density, delegate* unmanaged[Cdecl]<void> wakeupCallback)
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
            var textEngine = new DefaultTextEngine(new FontCollection { SystemFonts = SystemFonts.Default });
            WindowImpl window = platform.CreateWindow(new WindowOptions { Title = "AwAUICrossApp" });

            var lifetime = new SingleViewApplicationLifetime(window, platform, renderer, textEngine)
            {
//#if (UseFluent)
                HostConfiguring = host => host.UseFluentTheme(),
//#endif
            };
            s_session = lifetime.Attach(new App("HarmonyOS · " + renderer.Name), Array.Empty<string>());
            s_platform = platform;
            s_renderer = renderer;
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
        s_session?.Dispose();
        s_session = null;
        s_renderer?.Dispose();
        s_renderer = null;
        if (s_platform is not null)
        {
            OhosNativeHost.Detach(s_platform);
            s_platform.Dispose();
            s_platform = null;
        }
    }
}
