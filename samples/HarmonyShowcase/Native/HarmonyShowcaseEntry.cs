using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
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
    public delegate* unmanaged[Cdecl]<int, void> SetWindowDecorVisible;
    public delegate* unmanaged[Cdecl]<int, void> BeginWindowDragMove;
    public delegate* unmanaged[Cdecl]<void> MinimizeWindow;
    public delegate* unmanaged[Cdecl]<void> MaximizeWindow;
    public delegate* unmanaged[Cdecl]<void> RecoverWindow;
    public delegate* unmanaged[Cdecl]<void> CloseWindow;
    public delegate* unmanaged[Cdecl]<int, int, void> SetWindowBackdrop;
    public delegate* unmanaged[Cdecl]<int, void> SetCursor;
    public delegate* unmanaged[Cdecl]<int, double, double, int, double, double, void> CreateSubWindow;
    public delegate* unmanaged[Cdecl]<int, void> DestroySubWindow;
    public delegate* unmanaged[Cdecl]<int, double, void> SetWindowCornerRadius;
    public delegate* unmanaged[Cdecl]<int, double, void> SetWindowShadowRadius;
    public delegate* unmanaged[Cdecl]<int, void> OpenFiles;
    public delegate* unmanaged[Cdecl]<int, byte*, int, byte*, int, void> ShareText;
}

internal sealed class ShowcaseWindowChromeController
{
    readonly OhosHostCallbacks _cb;
    readonly bool _hasCallbacks;

    public ShowcaseWindowChromeController(OhosHostCallbacks cb, bool hasCallbacks)
    {
        _cb = cb;
        _hasCallbacks = hasCallbacks;
    }

    public unsafe void SetWindowDecorVisible(bool visible)
    {
        if (_hasCallbacks && _cb.SetWindowDecorVisible != null)
            _cb.SetWindowDecorVisible(visible ? 1 : 0);
    }

    public void ToggleGlassSubWindow(int mode = 2) => HarmonyShowcaseEntry.ToggleGlassSubWindow(mode);

    public void OpenOrUpdateGlassSubWindow(int mode) => HarmonyShowcaseEntry.OpenOrUpdateGlassSubWindow(mode);

    public void CloseGlassSubWindow() => HarmonyShowcaseEntry.CloseGlassSubWindow();
}

public static unsafe class HarmonyShowcaseEntry
{
    static OhosPlatform? s_platform;
    static RenderBackend? s_backend;
    static DefaultTextEngine? s_textEngine;
    static UIHost? s_host;
    static HarmonyShowcaseRoot? s_root;
    static UIHost? s_subHost;
    static GlassSubWindowRoot? s_subRoot;
    static TaskCompletionSource<string?>? s_pendingClipboardRead;
    static int s_nextRequestId;
    static readonly ConcurrentDictionary<int, TaskCompletionSource<IReadOnlyList<StorageFile>>> s_pendingFilePickers = new();
    static readonly ConcurrentDictionary<int, TaskCompletionSource<bool>> s_pendingShares = new();

    [DllImport("libhilog_ndk.z.so", EntryPoint = "OH_LOG_Print", CallingConvention = CallingConvention.Cdecl)]
    static extern int HiLogPrint(int type, int level, uint domain, byte* tag, byte* fmt, byte* arg);

    static readonly byte[] s_logTag = Encoding.UTF8.GetBytes("AwAUIShowcase\0");
    static readonly byte[] s_logFmt = Encoding.UTF8.GetBytes("%{public}s\0");

    static void LogInfo(string message)
    {
        try
        {
            byte[] msg = Encoding.UTF8.GetBytes((message ?? string.Empty) + "\0");
            fixed (byte* pTag = s_logTag)
            fixed (byte* pFmt = s_logFmt)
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

        public override Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
        {
            if (_cb.OpenFiles == null)
                return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());
            int reqId = Interlocked.Increment(ref s_nextRequestId);
            var tcs = new TaskCompletionSource<IReadOnlyList<StorageFile>>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_pendingFilePickers[reqId] = tcs;
            _cb.OpenFiles(reqId);
            return tcs.Task;
        }

        public override Task<bool> ShareAsync(ShareRequest request)
        {
            if (_cb.ShareText == null)
                return Task.FromResult(false);
            int reqId = Interlocked.Increment(ref s_nextRequestId);
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            s_pendingShares[reqId] = tcs;
            byte[] titleBytes = Encoding.UTF8.GetBytes(request.Title ?? "AwAUI Studio");
            byte[] textBytes = Encoding.UTF8.GetBytes(request.Text ?? request.Uri?.AbsoluteUri ?? "AwAUI HarmonyOS NEXT");
            fixed (byte* pTitle = titleBytes)
            fixed (byte* pText = textBytes)
            {
                _cb.ShareText(reqId, pTitle, titleBytes.Length, pText, textBytes.Length);
            }
            return tcs.Task;
        }

        public override void ExitApplication()
        {
            if (_cb.CloseWindow != null) _cb.CloseWindow();
        }

        public override void SetWindowDecorVisible(bool visible)
        {
            if (_cb.SetWindowDecorVisible != null) _cb.SetWindowDecorVisible(visible ? 1 : 0);
        }

        public override void SetWindowBackdrop(int windowId, OhosWindowBackdrop backdrop)
        {
            if (_cb.SetWindowBackdrop != null) _cb.SetWindowBackdrop(windowId, (int)backdrop);
        }

        public override void BeginWindowDragMove(int windowId)
        {
            if (_cb.BeginWindowDragMove != null) _cb.BeginWindowDragMove(windowId);
        }

        public override void MinimizeWindow()
        {
            if (_cb.MinimizeWindow != null) _cb.MinimizeWindow();
        }

        public override void MaximizeWindow()
        {
            if (_cb.MaximizeWindow != null) _cb.MaximizeWindow();
        }

        public override void RecoverWindow()
        {
            if (_cb.RecoverWindow != null) _cb.RecoverWindow();
        }

        public override void SetCursor(CursorShape shape)
        {
            if (_cb.SetCursor != null) _cb.SetCursor((int)shape);
        }

        public override void CreateSubWindow(OhosSubWindowRequest request)
        {
            if (_cb.CreateSubWindow != null)
            {
                _cb.CreateSubWindow(
                    request.WindowId,
                    request.SizeDip.Width,
                    request.SizeDip.Height,
                    (int)request.Backdrop,
                    request.CornerRadiusDip ?? 24.0,
                    request.ShadowRadiusPx ?? 36.0);
            }
        }

        public override void DestroySubWindow(int windowId)
        {
            if (_cb.DestroySubWindow != null) _cb.DestroySubWindow(windowId);
        }

        public override void SetWindowCornerRadius(int windowId, double radiusDip)
        {
            if (_cb.SetWindowCornerRadius != null) _cb.SetWindowCornerRadius(windowId, radiusDip);
        }

        public override void SetWindowShadowRadius(int windowId, double radiusPx)
        {
            if (_cb.SetWindowShadowRadius != null) _cb.SetWindowShadowRadius(windowId, radiusPx);
        }
    }

    internal static void ToggleGlassSubWindow(int mode)
    {
        if (s_subHost is not null)
        {
            CloseGlassSubWindow();
            return;
        }
        OpenOrUpdateGlassSubWindow(mode);
    }

    internal static void OpenOrUpdateGlassSubWindow(int mode)
    {
        int clamped = Math.Clamp(mode, 1, 5);
        if (s_subHost is not null && s_subRoot is not null)
        {
            s_subRoot.ApplyMode(clamped);
            return;
        }
        if (s_platform is null || s_backend is null || s_textEngine is null) return;

        var subRoot = new GlassSubWindowRoot(clamped, CloseGlassSubWindow);
        var subSheet = StyleSheet.Parse(GlassSubWindowRoot.StyleSheetText);
        var subHost = AwApp.CreateHost(
            s_platform,
            new WindowOptions
            {
                Title = "AwAUI C# 透桌面玻璃子窗",
                Decorations = WindowDecorations.None,
                TransparentBackground = true,
                Size = new Size(510, 245),
                Owner = s_platform.MainWindow,
            },
            s_backend,
            s_textEngine,
            subRoot,
            subSheet);
        subHost.ClearColor = Color.Transparent;

        if (subHost.Window is OhosWindow ohosSub)
        {
            subRoot.AttachWindow(ohosSub, subHost);
            subRoot.ApplyMode(clamped);
        }

        s_subRoot = subRoot;
        s_subHost = subHost;
        subHost.RequestFrame();
    }

    internal static void CloseGlassSubWindow()
    {
        if (s_subHost is null) return;
        var host = s_subHost;
        s_subHost = null;
        s_subRoot = null;
        try { host.Dispose(); } catch { }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_showcase_init", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int ShowcaseInit(int width, int height, double density, OhosHostCallbacks* callbacks)
    {
        try
        {
            CloseGlassSubWindow();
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
            s_textEngine = textEngine;
            s_backend = backend;

            var chrome = new ShowcaseWindowChromeController(
                callbacks != null ? *callbacks : default,
                callbacks != null);
            bool isDesktop = width / Math.Max(1.0, density) >= 680.0;
            string backendName = backend.Name;
            var root = new HarmonyShowcaseRoot(platform, () => s_host?.BackendName ?? backendName, fontCount, chrome, isDesktop);
            s_root = root;

            var sheet = StyleSheet.Parse(HarmonyShowcaseRoot.StyleSheetText);
            var host = AwApp.CreateHost(platform, new WindowOptions
            {
                Title = "AwAUI Studio",
                Decorations = isDesktop ? WindowDecorations.None : WindowDecorations.System,
                TransparentBackground = false,
            }, backend, textEngine, root, sheet);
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
            var icuDiag = OhosGlobalization.CollectDiagnostics();
            LogInfo($"Showcase initialized {width}x{height}@{density:F2}x fonts={fontCount} backend={host.BackendName} icu={icuDiag.Summary}");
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

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_showcase_file_picker_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void FilePickerResult(int requestId, IntPtr utf8Paths, int byteLength)
    {
        if (!s_pendingFilePickers.TryRemove(requestId, out var tcs)) return;
        string raw = utf8Paths != IntPtr.Zero && byteLength > 0
            ? Marshal.PtrToStringUTF8(utf8Paths, byteLength)
            : string.Empty;
        if (string.IsNullOrWhiteSpace(raw))
        {
            tcs.TrySetResult(Array.Empty<StorageFile>());
            return;
        }
        var lines = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var files = new List<StorageFile>(lines.Length);
        for (int i = 0; i < lines.Length; i++)
            files.Add(new OhosStorageFile(lines[i]));
        tcs.TrySetResult(files);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_showcase_share_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void ShareResult(int requestId, byte succeeded)
    {
        if (s_pendingShares.TryRemove(requestId, out var tcs))
            tcs.TrySetResult(succeeded != 0);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_select_tab", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SelectTab(int tab) => s_root?.SetTabFromHost(tab);
}
