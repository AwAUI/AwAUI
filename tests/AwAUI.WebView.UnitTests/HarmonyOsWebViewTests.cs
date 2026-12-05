using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.HarmonyOS;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using AwAUI.WebView.HarmonyOS;
using AwAUI.WebView.HarmonyOS.Interop;
using Xunit;

namespace AwAUI.WebView.UnitTests;

[Collection("WebViewRegistry")]
public sealed class HarmonyOsWebViewTests
{
    sealed class FakeOhosHostBridge : OhosHostBridge
    {
        public List<NativeViewHandle> Attached { get; } = new();
        public List<NativeViewHandle> Detached { get; } = new();
        public List<IReadOnlyList<OhosNativeViewSlotLayout>> LayoutBatches { get; } = new();

        public override void AttachNativeView(NativeViewHandle handle) => Attached.Add(handle);
        public override void DetachNativeView(NativeViewHandle handle) => Detached.Add(handle);
        public override void CommitNativeViewLayouts(IReadOnlyList<OhosNativeViewSlotLayout> batch) => LayoutBatches.Add(batch);
    }

    sealed class FakeOhosWebViewBridge : OhosWebViewHostBridge
    {
        public List<(string Tag, WebViewCreationOptions Options)> Created { get; } = new();
        public List<string> Destroyed { get; } = new();
        public List<(string Tag, string Url)> LoadedUrls { get; } = new();
        public List<(string Tag, string Script)> PreloadScripts { get; } = new();
        public Dictionary<string, double> Zooms { get; } = new();

        public override void CreateWebComponent(string webTag, WebViewCreationOptions options) => Created.Add((webTag, options));
        public override void DestroyWebComponent(string webTag) => Destroyed.Add(webTag);
        public override void LoadUrl(string webTag, string url) => LoadedUrls.Add((webTag, url));
        public override void AddDocumentStartScript(string webTag, string script) => PreloadScripts.Add((webTag, script));
        public override void SetZoomFactor(string webTag, double zoom) => Zooms[webTag] = zoom;
    }

    sealed class FakeOhosArkWebApi : OhosArkWebApi
    {
        public List<CustomSchemeRegistration> RegisteredSchemes { get; } = new();
        public Dictionary<string, (Action Attached, Action PageBegin, Action PageEnd, Action Destroy)> ComponentHooks { get; } = new();
        public List<(string Tag, string Scheme, WebResourceHandler Handler)> SchemeHandlers { get; } = new();
        public List<(string Tag, string Script)> ExecutedScripts { get; } = new();
        public int RefreshCount { get; private set; }

        public override bool RegisterCustomScheme(CustomSchemeRegistration scheme)
        {
            RegisteredSchemes.Add(scheme);
            return true;
        }

        public override void RegisterComponentCallbacks(string webTag, Action onControllerAttached, Action onPageBegin, Action onPageEnd, Action onDestroy)
        {
            ComponentHooks[webTag] = (onControllerAttached, onPageBegin, onPageEnd, onDestroy);
        }

        public override void UnregisterComponentCallbacks(string webTag) => ComponentHooks.Remove(webTag);

        public override bool SetSchemeHandler(string webTag, string scheme, WebResourceHandler handler)
        {
            SchemeHandlers.Add((webTag, scheme, handler));
            return true;
        }

        public override void RemoveSchemeHandlers(string webTag) =>
            SchemeHandlers.RemoveAll(x => string.Equals(x.Tag, webTag, StringComparison.Ordinal));

        public override Task<WebScriptResult> RunJavaScriptAsync(string webTag, string script, CancellationToken ct)
        {
            ExecutedScripts.Add((webTag, script));
            return Task.FromResult(WebScriptResult.Ok("\"ohos_ok\""));
        }

        public override void Refresh(string webTag) => RefreshCount++;
    }

    [Fact]
    public void Ohos_scheme_option_mapping_covers_all_flags()
    {
        var reg = new CustomSchemeRegistration("app", isStandard: true, isSecure: true, allowCors: true, allowFetch: true);
        var mapped = OhosArkWebApi.MapSchemeOptions(reg);
        Assert.True(mapped.HasFlag(ArkWebCustomSchemeOption.Standard));
        Assert.True(mapped.HasFlag(ArkWebCustomSchemeOption.Secure));
        Assert.True(mapped.HasFlag(ArkWebCustomSchemeOption.CorsEnabled));
        Assert.True(mapped.HasFlag(ArkWebCustomSchemeOption.FetchEnabled));
    }

    [Fact]
    public async Task Ohos_hybrid_webview_batches_layouts_registers_schemes_early_and_bridges_libohweb_api()
    {
        WebViewRegistry.Reset();
        var hostBridge = new FakeOhosHostBridge();
        var webBridge = new FakeOhosWebViewBridge();
        var nativeApi = new FakeOhosArkWebApi();

        using var platform = new OhosPlatform(hostBridge, initialPixelWidth: 1080, initialPixelHeight: 2340, initialDensity: 3.0);
        var backend = platform.UseWebView(
            webBridge,
            nativeApi,
            new[] { new CustomSchemeRegistration("app") });

        // 1. 进程级协议必须在创建任何 ArkUI Web 组件之前向 libohweb.so 注册（design/31 §4.6）
        Assert.Single(nativeApi.RegisteredSchemes);
        Assert.Equal("app", nativeApi.RegisteredSchemes[0].Scheme);
        Assert.Empty(webBridge.Created);

        var options = new WindowOptions { Size = new Size(360, 780) };
        var window = (OhosWindow)platform.CreateWindow(options);
        using var uiHost = new UIHost(window, new SoftwareRenderBackend(), new DefaultTextEngine(new FontCollection()),
            platform.Dispatcher, platform.GetService<PlatformSettings>(), options);

        var controller = new WebViewController();
        var handler = new StaticFolderResourceHandler(Path.GetTempPath());
        controller.RegisterResourceHandler("app", handler);
        controller.Navigate(new Uri("app://local/index.html"));
        controller.ZoomFactor = 1.25;
        var evalTask = controller.EvaluateScriptAsync("1+2");
        var messages = new List<string>();
        controller.WebMessageReceived += e => messages.Add(e.Message);
        controller.ProcessTerminated += e => e.ShouldReload = true;

        uiHost.Mount(new WebView
        {
            Controller = controller,
            Backend = backend,
            Style = "width: 360px; height: 500px; border-radius: 16px;",
        });
        uiHost.RunFrame();

        // 2. 等待 ArkUI onControllerAttached 前，控制器处于 Initializing，Web 组件已通知 ArkTS 创建
        Assert.Equal(WebViewState.Initializing, controller.State);
        Assert.Single(webBridge.Created);
        string webTag = webBridge.Created[0].Tag;
        Assert.True(nativeApi.ComponentHooks.ContainsKey(webTag));

        // 3. 模拟 libohweb.so 触发 onControllerAttached 回调
        nativeApi.ComponentHooks[webTag].Attached();
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (controller.State != WebViewState.Ready && DateTime.UtcNow < deadline)
        {
            platform.DrainDispatcher();
            Thread.Sleep(2);
        }

        Assert.Equal(WebViewState.Ready, controller.State);
        uiHost.RunFrame();

        // 4. 校验 ArkTS 覆盖层单次批量提交与几何/圆角同步
        Assert.Single(hostBridge.Attached);
        Assert.Equal(webTag, hostBridge.Attached[0].Tag);
        Assert.NotEmpty(hostBridge.LayoutBatches);
        var lastBatch = hostBridge.LayoutBatches[hostBridge.LayoutBatches.Count - 1];
        Assert.Single(lastBatch);
        Assert.Equal(new Rect(0, 0, 360, 500), lastBatch[0].Layout.Bounds);
        Assert.Equal(new NativeViewCornerRadius(16f), lastBatch[0].Layout.ClipRadius);

        // 5. 校验协议处理器挂接到 libohweb.so、导航回放、JS 求值与双向消息
        Assert.Single(nativeApi.SchemeHandlers);
        Assert.Equal("app", nativeApi.SchemeHandlers[0].Scheme);
        Assert.Single(webBridge.LoadedUrls);
        Assert.Equal("app://local/index.html", webBridge.LoadedUrls[0].Url);
        Assert.Equal(1.25, webBridge.Zooms[webTag]);

        var evalResult = await evalTask;
        Assert.True(evalResult.Succeeded);
        Assert.Equal("\"ohos_ok\"", evalResult.JsonResult);
        Assert.Contains(nativeApi.ExecutedScripts, s => s.Tag == webTag && s.Script == "1+2");

        backend.NotifyWebMessageReceived(webTag, "{\"from\":\"arkweb\"}", "app://local");
        Assert.Single(messages);
        Assert.Equal("{\"from\":\"arkweb\"}", messages[0]);

        // 6. 模拟渲染进程退出触发自动刷新（走 libohweb.so ArkWeb_ControllerAPI.Refresh）
        backend.NotifyRenderExited(webTag, WebProcessTerminationKind.Crashed);
        Assert.Equal(1, nativeApi.RefreshCount);

        controller.Dispose();
        Assert.Single(webBridge.Destroyed);
        Assert.Equal(webTag, webBridge.Destroyed[0]);
        Assert.Empty(nativeApi.SchemeHandlers);
        WebViewRegistry.Reset();
    }
}
