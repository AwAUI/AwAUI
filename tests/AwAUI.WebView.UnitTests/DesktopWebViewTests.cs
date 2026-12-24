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
            clipRadius: new NativeViewCornerRadius(10f),
            zOrder: 0,
            isVisible: true,
            renderScale: 1.5);

        var frames = Win32NativeViewLayoutMath.Compute(in layout);
        Assert.True(frames.IsVisible);
        Assert.Equal(new Win32NativeViewLayoutMath.PixelRect32(45, 75, 180, 120), frames.ClipContainer);
        Assert.Equal(new Win32NativeViewLayoutMath.PixelRect32(-30, -45, 450, 300), frames.ChildInClip);
        Assert.Equal(15, frames.CornerRadiusPx);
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
        Assert.Equal(20, WebView2VtableSlots.Env10_CreateCoreWebView2ControllerOptions);
        Assert.Equal(21, WebView2VtableSlots.Env10_CreateCoreWebView2ControllerWithOptions);
        Assert.Equal(6, WebView2VtableSlots.ControllerOptions_put_IsInPrivateModeEnabled);
        Assert.Equal(6, WebView2VtableSlots.Controller_put_Bounds);
        Assert.Equal(12, WebView2VtableSlots.Controller_MoveFocus);
        Assert.Equal(13, WebView2VtableSlots.Controller_add_MoveFocusRequested);
        Assert.Equal(25, WebView2VtableSlots.Controller_get_CoreWebView2);
        Assert.Equal(27, WebView2VtableSlots.Controller2_put_DefaultBackgroundColor);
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
        Assert.True(new Win32WebViewBackend().Capabilities.HasFlag(WebViewCapabilities.SnapshotCapture));
    }

    [Fact]
    public void WebView2_does_not_claim_transparent_background()
    {
        // #199：宿主 STATIC 窗口不透明，透明网页无法透出 AwAUI 内容
        Assert.False(new Win32WebViewBackend().Capabilities.HasFlag(WebViewCapabilities.TransparentBackground));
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
