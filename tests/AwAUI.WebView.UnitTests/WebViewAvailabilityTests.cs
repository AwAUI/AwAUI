using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.WebView.HarmonyOS;
using AwAUI.WebView.Linux;
using AwAUI.WebView.MacOS;
using AwAUI.WebView.Win32;
using Xunit;

namespace AwAUI.WebView.UnitTests;

[Collection("WebViewRegistry")]
public sealed class WebViewAvailabilityTests : IDisposable
{
    public WebViewAvailabilityTests() => WebViewRegistry.Reset();
    public void Dispose() => WebViewRegistry.Reset();

    [Fact]
    public void Missing_backend_and_missing_host_are_distinct()
    {
        using var window = (HeadlessWindow)new HeadlessPlatform().CreateWindow(new WindowOptions());
        window.NativeViewHostManager.Enabled = false;
        var missing = WebViewRegistry.CheckAvailability(window);
        Assert.True(missing.IsKnown);
        Assert.False(missing.IsAvailable);
        Assert.Equal(WebViewFailureReason.BackendNotRegistered, missing.FailureReason);

        var backend = new HeadlessWebViewBackend();
        WebViewRegistry.RegisterDefault(backend);
        Assert.True(WebViewRegistry.CheckAvailability().IsAvailable);
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, WebViewRegistry.CheckAvailability(window).FailureReason);
        window.NativeViewHostManager.Enabled = true;
        Assert.True(WebViewRegistry.CheckAvailability(window).IsAvailable);
        Assert.Empty(window.NativeViewHostManager.Slots);
        Assert.Empty(backend.Instances);
    }

    [Fact]
    public void Explicit_backend_overrides_window_feature_which_overrides_default()
    {
        var fallback = new HeadlessWebViewBackend { SimulatedFailure = WebViewFailureReason.RuntimeNotFound };
        var local = new HeadlessWebViewBackend { SimulatedFailure = WebViewFailureReason.LibraryLoadFailed };
        var explicitBackend = new HeadlessWebViewBackend();
        using var window = new FeatureWindow(local);
        WebViewRegistry.RegisterDefault(fallback);

        Assert.Equal(WebViewFailureReason.RuntimeNotFound, WebViewRegistry.CheckAvailability().FailureReason);
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, WebViewRegistry.CheckAvailability(window).FailureReason);
        Assert.True(WebViewRegistry.CheckAvailability(window, explicitBackend).IsAvailable);
        Assert.Same(fallback, WebViewRegistry.DefaultBackend);
        Assert.Empty(fallback.Instances);
        Assert.Empty(local.Instances);
        Assert.Empty(explicitBackend.Instances);
    }

    [Fact]
    public void Existing_custom_backend_is_unknown_without_creating_a_view()
    {
        WebViewRegistry.RegisterDefault(new CustomBackend());
        var result = WebViewRegistry.CheckAvailability();
        Assert.False(result.IsKnown);
        Assert.False(result.IsAvailable);
        Assert.Equal(WebViewFailureReason.None, result.FailureReason);
    }

    [Fact]
    public void Probe_reports_loader_and_initialization_failures_without_caching_them()
    {
        var backend = new ProbingBackend();
        WebViewRegistry.RegisterDefault(backend);
        backend.Error = new DllNotFoundException();
        Assert.Equal(WebViewFailureReason.LibraryLoadFailed, WebViewRegistry.CheckAvailability().FailureReason);
        backend.Error = new WebViewInitializationException(WebViewFailureReason.ThreadingModelUnsupported, "STA");
        Assert.Equal(WebViewFailureReason.ThreadingModelUnsupported, WebViewRegistry.CheckAvailability().FailureReason);
        backend.Error = null;
        Assert.True(WebViewRegistry.CheckAvailability().IsAvailable);
    }

    [Fact]
    public void Linux_without_a_window_does_not_choose_a_port_or_prepare_WPE()
    {
        var backend = new LinuxWebViewBackend { PrepareWpeRuntimeAsync = _ => throw new InvalidOperationException() };
        var result = backend.CheckAvailability();
        if (OperatingSystem.IsLinux())
            Assert.Equal(WebViewAvailability.Unknown, result);
        else
            Assert.Equal(WebViewFailureReason.LibraryLoadFailed, result.FailureReason);
    }

    [Fact]
    public void Desktop_preflight_respects_the_current_runtime()
    {
        var mac = new MacWebViewBackend().CheckAvailability();
        Assert.Equal(OperatingSystem.IsMacOS(), mac.IsAvailable);
        var win = new Win32WebViewBackend().CheckAvailability();
        Assert.Equal(WebView2RuntimeLocator.TryLocate(out _, out _), win.IsAvailable);
    }

    [Fact]
    public void Empty_ArkWeb_bridge_cannot_host_a_view()
    {
        var result = new OhosWebViewBackend().CheckAvailability();
        Assert.Equal(WebViewFailureReason.NativeHostUnsupported, result.FailureReason);
    }

    class CustomBackend : WebViewBackend
    {
        public override string Name => "Custom";
        public override WebViewCapabilities Capabilities => WebViewCapabilities.None;
        public override Task<WebViewInstance> CreateInstanceAsync(WindowImpl hostWindow, WebViewCreationOptions options,
            IWebViewEvents events, CancellationToken ct) => throw new InvalidOperationException("Unexpected creation");
    }

    sealed class ProbingBackend : CustomBackend
    {
        public Exception? Error { get; set; }
        protected override WebViewAvailability CheckAvailabilityCore(WindowImpl? hostWindow) =>
            Error is { } error ? throw error : WebViewAvailability.Available;
    }

    sealed class FeatureWindow(WebViewBackend backend) : WindowImpl
    {
        readonly HeadlessNativeViewHostManager _manager = new();
        public override T? GetFeature<T>() where T : class => backend as T ?? _manager as T;
        public override NativeSurface Surface => throw new NotSupportedException();
        public override Size ClientSize => default;
        public override double RenderScale => 1;
        public override void Show() { }
        public override void Close() { }
        public override void SetTitle(string title) { }
        public override void RequestFrame() { }
    }
}
