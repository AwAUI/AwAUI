using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Desktop;
using AwAUI.MacOS;
using AwAUI.Platform;
using AwAUI.WebView.Desktop;
using AwAUI.WebView.MacOS;
using AwAUI.WebView.Win32;
using AwAUI.WebView.Win32.Interop;
using AwAUI.Win32;
using Xunit;

namespace AwAUI.WebView.UnitTests;

[Collection("WebViewRegistry")]
public sealed class DesktopWebViewTests
{
    [Fact]
    public void Mac_native_view_layout_math_flips_y_and_computes_clip_child_offset()
    {
        var client = new Size(800, 600);

        // 情形 1：顶部未被裁，底部被裁（bounds=[0,0,300,200], clip=[0,0,150,100]）
        var layout1 = new NativeViewLayout(
            bounds: new Rect(0, 0, 300, 200),
            clipRect: new Rect(0, 0, 150, 100),
            clipRadius: new NativeViewCornerRadius(8f),
            zOrder: 0,
            isVisible: true,
            renderScale: 2.0);
        var f1 = MacNativeViewLayoutMath.Compute(in layout1, client);
        Assert.True(f1.IsVisible);
        Assert.Equal(new Rect(0, 500, 150, 100), f1.ClipFrame);
        Assert.Equal(new Rect(0, -100, 300, 200), f1.ChildFrame);
        Assert.Equal(8f, f1.CornerRadius);

        // 情形 2：顶部被滚出 50px（bounds=[20,50,300,200], clip=[20,100,300,150]）
        var layout2 = new NativeViewLayout(
            bounds: new Rect(20, 50, 300, 200),
            clipRect: new Rect(20, 100, 300, 150),
            clipRadius: NativeViewCornerRadius.Zero,
            zOrder: 1,
            isVisible: true,
            renderScale: 2.0);
        var f2 = MacNativeViewLayoutMath.Compute(in layout2, client);
        Assert.True(f2.IsVisible);
        Assert.Equal(new Rect(20, 350, 300, 150), f2.ClipFrame);
        Assert.Equal(new Rect(0, 0, 300, 200), f2.ChildFrame);

        // 情形 3：隐藏时返回不可见
        var hidden = new NativeViewLayout(new Rect(0, 0, 100, 100), Rect.Empty, NativeViewCornerRadius.Zero, 0, isVisible: false, 2.0);
        Assert.False(MacNativeViewLayoutMath.Compute(in hidden, client).IsVisible);
    }

    [Fact]
    public void Win32_native_view_layout_math_scales_dpi_and_computes_clip_offset()
    {
        var layout = new NativeViewLayout(
            bounds: new Rect(10, 20, 300, 200),
            clipRect: new Rect(30, 50, 120, 80),
            clipRadius: new NativeViewCornerRadius(10f, 4f, 16f, 0f),
            zOrder: 0,
            isVisible: true,
            renderScale: 1.5);

        var frames = Win32NativeViewLayoutMath.Compute(in layout);
        Assert.True(frames.IsVisible);
        Assert.Equal(new Win32NativeViewLayoutMath.PixelRect32(45, 75, 180, 120), frames.ClipContainer);
        Assert.Equal(new Win32NativeViewLayoutMath.PixelRect32(-30, -45, 450, 300), frames.ChildInClip);
        Assert.Equal(24, frames.CornerRadiusPx);
        Assert.Equal(new Win32NativeViewLayoutMath.CornerRadiiPx(15f, 6f, 24f, 0f), frames.RadiiPx);
    }

    [Fact]
    public void Win32_native_view_layout_math_clamps_radii_and_hit_tests_rounded_corners()
    {
        // CSS 等比钳制：100x40 容器设 9999px 圆角应钳制为 20px
        var pill = Win32NativeViewLayoutMath.ClampCornerRadii(9999f, 9999f, 9999f, 9999f, 100, 40);
        Assert.Equal(20f, pill.TopLeft, 3);
        Assert.Equal(20f, pill.TopRight, 3);
        Assert.Equal(20f, pill.BottomRight, 3);
        Assert.Equal(20f, pill.BottomLeft, 3);

        var clip = new Win32NativeViewLayoutMath.PixelRect32(100, 50, 200, 100);
        var radii = new Win32NativeViewLayoutMath.CornerRadiiPx(30f, 0f, 30f, 0f);

        // 中心命中
        Assert.True(Win32NativeViewLayoutMath.HitTestRoundedRect(200, 100, in clip, in radii));
        // 左上角裁掉的外角（0,0 相对角点）应穿透
        Assert.False(Win32NativeViewLayoutMath.HitTestRoundedRect(100, 50, in clip, in radii));
        // 左上角圆弧内点命中
        Assert.True(Win32NativeViewLayoutMath.HitTestRoundedRect(125, 75, in clip, in radii));
        // 右上角半径为 0，最右上角像素仍命中
        Assert.True(Win32NativeViewLayoutMath.HitTestRoundedRect(299, 50, in clip, in radii));
        // 右下角裁掉的外角应穿透
        Assert.False(Win32NativeViewLayoutMath.HitTestRoundedRect(299, 149, in clip, in radii));
        // 左下角半径为 0，最左下角像素仍命中
        Assert.True(Win32NativeViewLayoutMath.HitTestRoundedRect(100, 149, in clip, in radii));
        // 矩形外穿透
        Assert.False(Win32NativeViewLayoutMath.HitTestRoundedRect(99, 100, in clip, in radii));
        Assert.False(Win32NativeViewLayoutMath.HitTestRoundedRect(300, 100, in clip, in radii));
    }

    [Fact]
    public void WebView2_runtime_locator_resolves_embedded_dll_paths_for_all_architectures()
    {
        Assert.Equal("x64", WebView2RuntimeLocator.GetArchFolder(Architecture.X64));
        Assert.Equal("arm64", WebView2RuntimeLocator.GetArchFolder(Architecture.Arm64));
        Assert.Equal("x86", WebView2RuntimeLocator.GetArchFolder(Architecture.X86));

        string rootPath = WebView2RuntimeLocator.ResolveEmbeddedDllPath(@"C:\WebView2\130.0.0.1", Architecture.X64);
        Assert.EndsWith(Path.Combine("EBWebView", "x64", "EmbeddedBrowserWebView.dll"), rootPath);

        string archPath = WebView2RuntimeLocator.ResolveEmbeddedDllPath(@"C:\WebView2\130.0.0.1\EBWebView\arm64", Architecture.Arm64);
        Assert.EndsWith(Path.Combine("arm64", "EmbeddedBrowserWebView.dll"), archPath);

        string directPath = WebView2RuntimeLocator.ResolveEmbeddedDllPath("\"C:\\Custom\\EmbeddedBrowserWebView.dll\"", Architecture.X64);
        Assert.Equal(@"C:\Custom\EmbeddedBrowserWebView.dll", directPath);
    }

    [Fact]
    public void WebView2_com_vtable_slots_match_published_abi()
    {
        Assert.Equal(0, WebView2VtableSlots.IUnknown_QueryInterface);
        Assert.Equal(1, WebView2VtableSlots.IUnknown_AddRef);
        Assert.Equal(2, WebView2VtableSlots.IUnknown_Release);
        Assert.Equal(3, WebView2VtableSlots.Env_CreateCoreWebView2Controller);
        Assert.Equal(9, WebView2VtableSlots.Env3_CreateCoreWebView2CompositionController);
        Assert.Equal(10, WebView2VtableSlots.Env3_CreateCoreWebView2PointerInfo);
        Assert.Equal(20, WebView2VtableSlots.Env10_CreateCoreWebView2ControllerOptions);
        Assert.Equal(21, WebView2VtableSlots.Env10_CreateCoreWebView2ControllerWithOptions);
        Assert.Equal(22, WebView2VtableSlots.Env10_CreateCoreWebView2CompositionControllerWithOptions);
        Assert.Equal(6, WebView2VtableSlots.ControllerOptions_put_IsInPrivateModeEnabled);
        Assert.Equal(10, WebView2VtableSlots.ControllerOptions3_put_DefaultBackgroundColor);
        Assert.Equal(6, WebView2VtableSlots.Controller_put_Bounds);
        Assert.Equal(12, WebView2VtableSlots.Controller_MoveFocus);
        Assert.Equal(13, WebView2VtableSlots.Controller_add_MoveFocusRequested);
        Assert.Equal(15, WebView2VtableSlots.Controller_add_GotFocus);
        Assert.Equal(17, WebView2VtableSlots.Controller_add_LostFocus);
        Assert.Equal(23, WebView2VtableSlots.Controller_NotifyParentWindowPositionChanged);
        Assert.Equal(25, WebView2VtableSlots.Controller_get_CoreWebView2);
        Assert.Equal(27, WebView2VtableSlots.Controller2_put_DefaultBackgroundColor);
        Assert.Equal(29, WebView2VtableSlots.Controller3_put_RasterizationScale);
        Assert.Equal(31, WebView2VtableSlots.Controller3_put_ShouldDetectMonitorScaleChanges);
        Assert.Equal(35, WebView2VtableSlots.Controller3_put_BoundsMode);
        Assert.Equal(3, WebView2VtableSlots.CompositionController_get_RootVisualTarget);
        Assert.Equal(4, WebView2VtableSlots.CompositionController_put_RootVisualTarget);
        Assert.Equal(5, WebView2VtableSlots.CompositionController_SendMouseInput);
        Assert.Equal(6, WebView2VtableSlots.CompositionController_SendPointerInput);
        Assert.Equal(7, WebView2VtableSlots.CompositionController_get_Cursor);
        Assert.Equal(9, WebView2VtableSlots.CompositionController_add_CursorChanged);
        Assert.Equal(12, WebView2VtableSlots.CompositionController3_DragEnter);
        Assert.Equal(13, WebView2VtableSlots.CompositionController3_DragLeave);
        Assert.Equal(14, WebView2VtableSlots.CompositionController3_DragOver);
        Assert.Equal(15, WebView2VtableSlots.CompositionController3_Drop);
        Assert.Equal(4, WebView2VtableSlots.PointerInfo_put_PointerKind);
        Assert.Equal(16, WebView2VtableSlots.PointerInfo_put_PixelLocation);
        Assert.Equal(52, WebView2VtableSlots.PointerInfo_put_TouchContact);
        Assert.Equal(58, WebView2VtableSlots.PointerInfo_put_TouchPressure);
        Assert.Equal(5, WebView2VtableSlots.WebView_Navigate);
        Assert.Equal(6, WebView2VtableSlots.WebView_NavigateToString);
        Assert.Equal(27, WebView2VtableSlots.WebView_AddScriptToExecuteOnDocumentCreated);
        Assert.Equal(29, WebView2VtableSlots.WebView_ExecuteScript);
        Assert.Equal(30, WebView2VtableSlots.WebView_CapturePreview);
        Assert.Equal(33, WebView2VtableSlots.WebView_PostWebMessageAsString);
        Assert.Equal(34, WebView2VtableSlots.WebView_add_WebMessageReceived);
        Assert.Equal(43, WebView2VtableSlots.WebView_Stop);
        Assert.Equal(44, WebView2VtableSlots.WebView_add_NewWindowRequested);
        Assert.Equal(46, WebView2VtableSlots.WebView_add_DocumentTitleChanged);
        Assert.Equal(48, WebView2VtableSlots.WebView_get_DocumentTitle);
        Assert.Equal(51, WebView2VtableSlots.WebView_OpenDevToolsWindow);
        Assert.Equal(4, WebView2VtableSlots.Settings_put_IsScriptEnabled);
        Assert.Equal(6, WebView2VtableSlots.Settings_put_IsWebMessageEnabled);
        Assert.Equal(12, WebView2VtableSlots.Settings_put_AreDevToolsEnabled);
        Assert.Equal(21, WebView2VtableSlots.Settings2_get_UserAgent);
        Assert.Equal(22, WebView2VtableSlots.Settings2_put_UserAgent);
        Assert.Equal(8, WebView2VtableSlots.NewWindowArgs_get_IsUserInitiated);
        Assert.Equal(6, WebView2VtableSlots.NavCompletedArgs2_get_HttpStatusCode);
        Assert.Equal("EE9A0F68-F46C-4E32-AC23-EF8CAC224D2A", WebView2Guids.ICoreWebView2Settings2.ToString().ToUpperInvariant());
        Assert.Equal("697E05E9-3D8F-45FA-96F4-8FFE1EDEDAF5", WebView2Guids.CapturePreviewCompletedHandler.ToString().ToUpperInvariant());
        Assert.Equal("80A22AE3-BE7C-4CE2-AFE1-5A50056CDEEB", WebView2Guids.ICoreWebView2Environment3.ToString().ToUpperInvariant());
        Assert.Equal("F9614724-5D2B-41DC-AEF7-73D62B51543B", WebView2Guids.ICoreWebView2Controller3.ToString().ToUpperInvariant());
        Assert.Equal("B32B191A-8998-57CA-B7CB-E04617E4CE4A", WebView2Guids.ICoreWebView2ControllerOptions3.ToString().ToUpperInvariant());
        Assert.Equal("3DF9B733-B9AE-4A15-86B4-EB9EE9826469", WebView2Guids.ICoreWebView2CompositionController.ToString().ToUpperInvariant());
        Assert.Equal("9570570E-4D76-4361-9EE1-F04D0DBDFB1E", WebView2Guids.ICoreWebView2CompositionController3.ToString().ToUpperInvariant());
        Assert.Equal("02FAB84B-1428-4FB7-AD45-1B2E64736184", WebView2Guids.CreateCompositionControllerCompletedHandler.ToString().ToUpperInvariant());
        Assert.Equal("9DA43CCC-26E1-4DAD-B56C-D8961C94C571", WebView2Guids.CursorChangedHandler.ToString().ToUpperInvariant());
        Assert.Equal("05EA24BD-6452-4926-9014-4B82B498135D", WebView2Guids.FocusChangedHandler.ToString().ToUpperInvariant());
        Assert.Equal("69035451-6DC7-4CB8-9BCE-B2BD70AD289F", WebView2Guids.MoveFocusRequestedHandler.ToString().ToUpperInvariant());
        Assert.True(new Win32WebViewBackend().Capabilities.HasFlag(WebViewCapabilities.SnapshotCapture));
    }

    [Fact]
    public void WebView2_transparent_background_capability_follows_composition_mode()
    {
        Assert.True(Win32WebViewBackend.IsCompositionPreferred(isWindows10OrGreater: true, envValue: null));
        Assert.True(Win32WebViewBackend.IsCompositionPreferred(isWindows10OrGreater: true, envValue: "1"));
        Assert.True(Win32WebViewBackend.IsCompositionPreferred(isWindows10OrGreater: true, envValue: "true"));
        Assert.False(Win32WebViewBackend.IsCompositionPreferred(isWindows10OrGreater: true, envValue: "0"));
        Assert.False(Win32WebViewBackend.IsCompositionPreferred(isWindows10OrGreater: true, envValue: "false"));
        Assert.False(Win32WebViewBackend.IsCompositionPreferred(isWindows10OrGreater: true, envValue: " FALSE "));
        Assert.False(Win32WebViewBackend.IsCompositionPreferred(isWindows10OrGreater: false, envValue: null));

        string? original = Environment.GetEnvironmentVariable(Win32WebViewBackend.CompositionEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(Win32WebViewBackend.CompositionEnvironmentVariable, null);
            bool expectedDefault = !RuntimeInformation.IsOSPlatform(OSPlatform.Windows) || OperatingSystem.IsWindowsVersionAtLeast(10, 0);
            Assert.Equal(expectedDefault, new Win32WebViewBackend().Capabilities.HasFlag(WebViewCapabilities.TransparentBackground));

            Environment.SetEnvironmentVariable(Win32WebViewBackend.CompositionEnvironmentVariable, "0");
            Assert.False(new Win32WebViewBackend().Capabilities.HasFlag(WebViewCapabilities.TransparentBackground));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Win32WebViewBackend.CompositionEnvironmentVariable, original);
        }
    }

    [Fact]
    public void WebView2_background_color_normalizes_alpha_to_valid_webview2_values()
    {
        var transparent = Win32WebViewInstance.ToWebView2Color(Color.Transparent, allowTransparent: true);
        Assert.Equal((byte)0, transparent.A);
        Assert.Equal((byte)0, transparent.R);
        Assert.Equal((byte)0, transparent.G);
        Assert.Equal((byte)0, transparent.B);

        var windowedTransparent = Win32WebViewInstance.ToWebView2Color(Color.Transparent, allowTransparent: false);
        Assert.Equal((byte)255, windowedTransparent.A);

        // WebView2 拒绝半透明 alpha（0 < A < 255 返回 E_INVALIDARG），必须规范化为不透明 255
        var semi = Win32WebViewInstance.ToWebView2Color(new Color(1f, 0.5f, 0f, 0.5f), allowTransparent: true);
        Assert.Equal((byte)255, semi.A);
        Assert.Equal((byte)255, semi.R);
        Assert.Equal((byte)128, semi.G);
        Assert.Equal((byte)0, semi.B);

        Assert.True(Win32WebViewInstance.TryMapPointerEventKind(0x0245, out uint upd));
        Assert.Equal(WebView2VtableSlots.PointerEventKind_Update, upd);
        Assert.True(Win32WebViewInstance.TryMapPointerEventKind(0x0246, out uint down));
        Assert.Equal(WebView2VtableSlots.PointerEventKind_Down, down);
        Assert.True(Win32WebViewInstance.TryMapPointerEventKind(0x0247, out uint up));
        Assert.Equal(WebView2VtableSlots.PointerEventKind_Up, up);
        Assert.True(Win32WebViewInstance.TryMapPointerEventKind(0x024C, out uint cancel));
        Assert.Equal(WebView2VtableSlots.PointerEventKind_Leave, cancel);
    }

    [Fact]
    public async Task WebView2_environment_cache_shares_creation_for_the_same_profile()
    {
        int addRefCount = 0;
        int releaseCount = 0;
        int createCount = 0;
        var cache = new WebView2EnvironmentCache(_ => addRefCount++, _ => releaseCount++);
        var environmentSource = new TaskCompletionSource<IntPtr>();
        string profile = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "awaui-cache-profile"));

        Task<WebView2EnvironmentCache.Lease> first = cache.AcquireAsync(
            profile,
            () => { createCount++; return environmentSource.Task; },
            CancellationToken.None);
        Task<WebView2EnvironmentCache.Lease> second = cache.AcquireAsync(
            profile + Path.DirectorySeparatorChar,
            () => { createCount++; return environmentSource.Task; },
            CancellationToken.None);

        Assert.Equal(1, createCount);
        environmentSource.SetResult(new IntPtr(123));
        WebView2EnvironmentCache.Lease firstLease = await first;
        WebView2EnvironmentCache.Lease secondLease = await second;

        Assert.Equal(firstLease.Environment, secondLease.Environment);
        Assert.Equal(2, addRefCount);

        firstLease.Dispose();
        Assert.Equal(1, releaseCount);
        secondLease.Dispose();
        Assert.Equal(3, releaseCount);
    }

    [Fact]
    public async Task WebView2_environment_cache_keeps_profiles_isolated()
    {
        int createCount = 0;
        int releaseCount = 0;
        var cache = new WebView2EnvironmentCache(_ => { }, _ => releaseCount++);
        string profile = Path.Combine(Path.GetTempPath(), "awaui-profile-" + Guid.NewGuid().ToString("N"));

        WebView2EnvironmentCache.Lease first = await cache.AcquireAsync(
            Path.Combine(profile, "first"),
            () => Task.FromResult(new IntPtr(++createCount)),
            CancellationToken.None);
        WebView2EnvironmentCache.Lease second = await cache.AcquireAsync(
            Path.Combine(profile, "second"),
            () => Task.FromResult(new IntPtr(++createCount)),
            CancellationToken.None);

        Assert.NotEqual(first.Environment, second.Environment);
        Assert.Equal(2, createCount);

        first.Dispose();
        second.Dispose();
        Assert.Equal(4, releaseCount);
    }

    [Fact]
    public async Task WebView2_environment_cache_retries_after_creation_failure_before_all_waiters_unwind()
    {
        int createCount = 0;
        var cache = new WebView2EnvironmentCache(_ => { }, _ => { });
        var environmentSource = new TaskCompletionSource<IntPtr>();
        string profile = Path.Combine(Path.GetTempPath(), "awaui-failed-profile-" + Guid.NewGuid().ToString("N"));
        var queuedContext = new QueuedSynchronizationContext();
        SynchronizationContext? originalContext = SynchronizationContext.Current;

        Task<WebView2EnvironmentCache.Lease> first;
        Task<WebView2EnvironmentCache.Lease> second;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            first = cache.AcquireAsync(
                profile,
                () => { createCount++; return environmentSource.Task; },
                CancellationToken.None);

            SynchronizationContext.SetSynchronizationContext(queuedContext);
            second = cache.AcquireAsync(
                profile,
                () => { createCount++; return Task.FromResult(new IntPtr(456)); },
                CancellationToken.None);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(originalContext);
        }

        environmentSource.SetException(new InvalidOperationException("Environment creation failed."));
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);

        WebView2EnvironmentCache.Lease retryLease = await cache.AcquireAsync(
            profile,
            () => { createCount++; return Task.FromResult(new IntPtr(789)); },
            CancellationToken.None);

        // second 的续延由 first 失败所在的线程投递到 queuedContext，可能晚于这里才到：
        // 只抽取一次会与投递竞争，second 永远不结束（CI 的 macOS 上曾因此整个测试进程挂起）。抽取直到 second 结束。
        var unwind = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            queuedContext.RunPending();
            if (second.IsCompleted) break;
            Assert.True(unwind.Elapsed < TimeSpan.FromSeconds(30), "the second waiter never unwound");
            Thread.Sleep(1);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => second);

        WebView2EnvironmentCache.Lease sharedLease = await cache.AcquireAsync(
            profile,
            () => { createCount++; return Task.FromResult(new IntPtr(999)); },
            CancellationToken.None);

        Assert.Equal(2, createCount);
        Assert.Equal(retryLease.Environment, sharedLease.Environment);
        retryLease.Dispose();
        sharedLease.Dispose();
    }

    [Fact]
    public void WebView2_environment_cache_treats_blank_profile_directories_as_default()
    {
        Assert.Null(WebView2EnvironmentCache.NormalizeUserDataFolder(null));
        Assert.Null(WebView2EnvironmentCache.NormalizeUserDataFolder(string.Empty));
        Assert.Null(WebView2EnvironmentCache.NormalizeUserDataFolder(" \t "));
    }

    [Fact]
    public async Task WebView2_environment_cache_releases_an_unleased_environment_after_cancellation()
    {
        int releaseCount = 0;
        var cache = new WebView2EnvironmentCache(_ => { }, _ => releaseCount++);
        var environmentSource = new TaskCompletionSource<IntPtr>();
        using var cancellation = new CancellationTokenSource();

        Task<WebView2EnvironmentCache.Lease> acquisition = cache.AcquireAsync(
            Path.Combine(Path.GetTempPath(), "awaui-cancelled-profile"),
            () => environmentSource.Task,
            cancellation.Token);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => acquisition);

        environmentSource.SetResult(new IntPtr(456));
        await Task.Yield();

        Assert.Equal(1, releaseCount);
    }

    [Fact]
    public async Task Disposed_webview_releases_an_environment_lease_before_adopting_it()
    {
        int releaseCount = 0;
        var cache = new WebView2EnvironmentCache(_ => { }, _ => releaseCount++);
        WebView2EnvironmentCache.Lease lease = await cache.AcquireAsync(
            Path.Combine(Path.GetTempPath(), "awaui-disposed-profile"),
            () => Task.FromResult(new IntPtr(789)),
            CancellationToken.None);

        bool adopted = Win32WebViewInstance.TryAdoptEnvironmentLease(
            lease, true, CancellationToken.None, out IntPtr environment);

        Assert.False(adopted);
        Assert.Equal(IntPtr.Zero, environment);
        Assert.Equal(2, releaseCount);
    }

    [Fact]
    public void Desktop_UseWebView_registers_backend_and_global_schemes()
    {
        WebViewRegistry.Reset();
        try
        {
            var mockBackend = new HeadlessWebViewBackend();
            var handler = new StaticFolderResourceHandler(Path.GetTempPath());
            using var builder = AwAppBuilder.Create()
                .UseWebView(o =>
                {
                    o.CustomBackend = mockBackend;
                    o.RegisterCustomScheme("app", handler);
                });

            Assert.Same(mockBackend, WebViewRegistry.DefaultBackend);
            Assert.Single(mockBackend.InitializedGlobalSchemes);
            Assert.Equal("app", mockBackend.InitializedGlobalSchemes[0].Scheme);
            Assert.True(WebViewRegistry.GlobalResourceHandlers.ContainsKey("app"));

            // 同时校验桌面聚合后端在当前宿主 OS 上能解析出对应原生实现
            if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                Assert.Equal("macOS", DesktopWebView.TargetOS);
                Assert.IsType<MacWebViewBackend>(DesktopWebView.CreateBackend());
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                Assert.Equal("Windows", DesktopWebView.TargetOS);
                Assert.IsType<Win32WebViewBackend>(DesktopWebView.CreateBackend());
            }
        }

        finally
        {
            WebViewRegistry.Reset();
        }
    }
}

sealed class QueuedSynchronizationContext : SynchronizationContext
{
    readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posted = new();

    public override void Post(SendOrPostCallback callback, object? state) =>
        _posted.Enqueue((callback, state));

    public void RunPending()
    {
        while (_posted.TryDequeue(out var work))
        {
            SynchronizationContext? previous = Current;
            SetSynchronizationContext(this);
            try { work.Callback(work.State); }
            finally { SetSynchronizationContext(previous); }
        }
    }
}
