using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.HarmonyOS;
using AwAUI.HarmonyOS.Interop;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Rhi.Gles;
using AwAUI.Text;
using AwAUI.Themes.Fluent;
using AwAUI.UI;

namespace AwAUI.Samples.HarmonyShowcase;

[StructLayout(LayoutKind.Sequential)]
public unsafe struct OhosHostCallbacks
{
    public delegate* unmanaged[Cdecl]<void> Wakeup;
    public delegate* unmanaged[Cdecl]<int, int, void> ShowSoftKeyboard;
    public delegate* unmanaged[Cdecl]<void> HideSoftKeyboard;
    public delegate* unmanaged[Cdecl]<int, void> PerformHaptics;
    public delegate* unmanaged[Cdecl]<int, int, int, void> ApplySystemBars;
    public delegate* unmanaged[Cdecl]<int, void> SetFullScreen;
    public delegate* unmanaged[Cdecl]<byte*, int, void> SetClipboardText;
    public delegate* unmanaged[Cdecl]<void> RequestClipboardText;
    public delegate* unmanaged[Cdecl]<byte*, int, void> LaunchUri;
}

public static unsafe class HarmonyShowcaseEntry
{
    static OhosPlatform? s_platform;
    static UIHost? s_host;
    static HarmonyShowcaseRoot? s_root;
    static TaskCompletionSource<string?>? s_pendingClipboardRead;

    [DllImport("libhilog_ndk.z.so", EntryPoint = "OH_LOG_Print", CallingConvention = CallingConvention.Cdecl)]
    static extern int HiLogPrint(int type, int level, uint domain, byte* tag, byte* fmt, byte* arg);

    static void LogInfo(string message)
    {
        try
        {
            byte[] tag = Encoding.UTF8.GetBytes("AwAUIShowcase\0");
            byte[] fmt = Encoding.UTF8.GetBytes("%{public}s\0");
            byte[] msg = Encoding.UTF8.GetBytes((message ?? string.Empty) + "\0");
            fixed (byte* pTag = tag)
            fixed (byte* pFmt = fmt)
            fixed (byte* pMsg = msg)
            {
                HiLogPrint(0, 4, 0xD00A002, pTag, pFmt, pMsg);
            }
        }
        catch
        {
        }
    }

    sealed class NativeCallbackHostBridge : OhosHostBridge
    {
        readonly OhosHostCallbacks _cb;
        string? _localClipboardCache;

        public NativeCallbackHostBridge(OhosHostCallbacks cb) => _cb = cb;

        public override void RequestWakeup()
        {
            if (_cb.Wakeup != null) _cb.Wakeup();
        }

        public override void ShowSoftKeyboard(OhosSoftKeyboardConfig config)
        {
            if (_cb.ShowSoftKeyboard != null)
                _cb.ShowSoftKeyboard((int)config.KeyboardType, (int)config.EnterKeyType);
        }

        public override void HideSoftKeyboard()
        {
            if (_cb.HideSoftKeyboard != null) _cb.HideSoftKeyboard();
        }

        public override void PerformHaptics(HapticFeedbackKind kind)
        {
            if (_cb.PerformHaptics != null) _cb.PerformHaptics((int)kind);
        }

        public override void ApplySystemBars(OhosSystemBarsState state)
        {
            if (_cb.ApplySystemBars != null)
            {
                int statusLight = state.StatusBarStyle == SystemBarStyle.LightContent ? 1 : 0;
                int navLight = state.NavigationBarStyle == SystemBarStyle.LightContent ? 1 : 0;
                int visible = state.IsStatusBarVisible ? 1 : 0;
                _cb.ApplySystemBars(statusLight, navLight, visible);
            }
        }

        public override void SetFullScreen(bool fullScreen)
        {
            if (_cb.SetFullScreen != null) _cb.SetFullScreen(fullScreen ? 1 : 0);
        }

        public override Task<bool> SetClipboardTextAsync(string text)
        {
            _localClipboardCache = text;
            if (_cb.SetClipboardText != null)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(text);
                fixed (byte* p = utf8) _cb.SetClipboardText(p, utf8.Length);
            }
            return Task.FromResult(true);
        }

        public override Task<string?> GetClipboardTextAsync()
        {
            if (_cb.RequestClipboardText != null)
            {
                var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                s_pendingClipboardRead = tcs;
                _cb.RequestClipboardText();
                return tcs.Task;
            }
            return Task.FromResult(_localClipboardCache);
        }

        public override Task<bool> LaunchUriAsync(Uri uri)
        {
            if (_cb.LaunchUri != null)
            {
                byte[] utf8 = Encoding.UTF8.GetBytes(uri.AbsoluteUri);
                fixed (byte* p = utf8) _cb.LaunchUri(p, utf8.Length);
                return Task.FromResult(true);
            }
            return Task.FromResult(false);
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_showcase_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int ShowcaseInit(int width, int height, double density, OhosHostCallbacks* callbacks)
    {
        try
        {
            s_host?.Dispose();
            s_host = null;
            if (s_platform is not null)
            {
                OhosNativeHost.Detach(s_platform);
                s_platform.Dispose();
                s_platform = null;
            }

            var bridge = callbacks != null
                ? (OhosHostBridge)new NativeCallbackHostBridge(*callbacks)
                : new DefaultOhosHostBridge();

            var platform = new OhosPlatform(bridge, width, height, density);
            OhosNativeHost.Attach(platform);
            s_platform = platform;

            var fontProvider = SystemFonts.Default;
            int fontCount = fontProvider.FontFiles.Count;
            var fonts = new FontCollection { SystemFonts = fontProvider };
            var textEngine = new DefaultTextEngine(fonts);
            var backend = GlesRenderer.Create(preferGpu: true);

            string backendName = backend.Name;
            var root = new HarmonyShowcaseRoot(platform, () => s_host?.BackendName ?? backendName, fontCount);
            s_root = root;

            var sheet = StyleSheet.Parse(HarmonyShowcaseRoot.StyleSheetText);
            var host = AwApp.CreateHost(platform, new WindowOptions { Title = "AwAUI Studio" }, backend, textEngine, root, sheet);
            host.UseFluentTheme();
            FluentTheme.SetVariant(host.Root, FluentThemeVariant.Dark);
            root.AttachHost(host);
            host.ClearColor = new Color(11, 17, 32, 255);

            host.FrameCompleted += h =>
            {
                if (!h.LastFrame.Rendered) return;
                s_root?.UpdateFrameMetrics(h.LastFrame.TotalMs);
            };

            s_host = host;
            if (platform.Screens is { } screens)
                screens.Changed += () => s_root?.NotifyViewportChanged();
            platform.GetService<ISystemBarsService>()?.SetStatusBarStyle(SystemBarStyle.LightContent);
            host.RequestFrame();
            LogInfo($"Showcase initialized {width}x{height}@{density:F2}x fonts={fontCount} backend={host.BackendName}");
            return 0;
        }
        catch (Exception ex)
        {
            LogInfo("ShowcaseInit error: " + ex);
            return -1;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_clipboard_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void ClipboardResult(IntPtr utf8Ptr, int byteLength)
    {
        var tcs = s_pendingClipboardRead;
        s_pendingClipboardRead = null;
        if (tcs is null) return;
        string? text = utf8Ptr != IntPtr.Zero && byteLength > 0
            ? Marshal.PtrToStringUTF8(utf8Ptr, byteLength)
            : string.Empty;
        tcs.TrySetResult(text);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_select_tab", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SelectTab(int tab) => s_root?.SetTabFromHost(tab);
}
