using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using Xunit;

namespace AwAUI.WebView.UnitTests;

public sealed class AuditRegressionTests
{
    static (HeadlessPlatform Platform, HeadlessWindow Window, UIHost Host) CreateTestHost(Node root)
    {
        var platform = new HeadlessPlatform();
        var options = new WindowOptions { Size = new Size(800, 600) };
        var window = (HeadlessWindow)platform.CreateWindow(options);
        window.NativeViewHostManager.Enabled = true;
        var host = new UIHost(window, new SoftwareRenderBackend(), new DefaultTextEngine(new FontCollection()),
            platform.Dispatcher, platform.HeadlessSettings, options);
        window.Show();
        host.Mount(root);
        host.RunFrame();
        return (platform, window, host);
    }

    static async Task DrainUntil(HeadlessPlatform platform, UIHost host, Func<bool> condition)
    {
        for (int i = 0; i < 60 && !condition(); i++)
        {
            platform.RunFrame();
            host.RunFrame();
            if (condition()) return;
            await Task.Delay(5);
        }
        platform.RunFrame();
        host.RunFrame();
    }

    [Fact]
    public async Task Unmounting_WebView_does_not_resubscribe_external_controller_events()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController(new WebViewCreationOptions { DetachPolicy = WebViewDetachPolicy.KeepAlive });
        int stateEvents = 0;
        var scene = new ToggleWebViewScene(backend, controller, () => stateEvents++);
        var (platform, _, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            int beforeUnmount = stateEvents;

            // 卸载 WebView：Reconciler 会依次触发 WebView.OnUnmount 与 NativeViewHostElement.OnRootChanged(oldRoot, null)
            scene.Mounted.Value = false;
            platform.RunFrame();
            host.RunFrame();

            // 卸载后外部控制器再产生状态变化，不应继续触发已卸载组件的回调
            int afterUnmount = stateEvents;
            controller.Dispose();
            Assert.Equal(afterUnmount, stateEvents);
            Assert.True(beforeUnmount > 0);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task Declarative_Source_hash_fragment_change_triggers_navigation()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new FragmentNavScene(backend, controller);
        var (platform, _, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var inst = Assert.Single(backend.Instances);
            Assert.Single(inst.NavigatedUris);
            Assert.Equal("app://demo/index.html#tab1", inst.NavigatedUris[0].AbsoluteUri);

            scene.TargetUrl.Value = "app://demo/index.html#tab2";
            platform.RunFrame();
            host.RunFrame();

            Assert.Equal(2, inst.NavigatedUris.Count);
            Assert.Equal("app://demo/index.html#tab2", inst.NavigatedUris[1].AbsoluteUri);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task StaticFolderResourceHandler_blocks_symlink_escape_and_backslash_traversal()
    {
        string outerDir = Path.Combine(Path.GetTempPath(), "awaui_wv_outer_" + Guid.NewGuid().ToString("N"));
        string rootDir = Path.Combine(outerDir, "site");
        Directory.CreateDirectory(rootDir);
        string secretFile = Path.Combine(outerDir, "secret.txt");
        string okFile = Path.Combine(rootDir, "index.html");
        File.WriteAllText(secretFile, "TOP_SECRET");
        File.WriteAllText(okFile, "<h1>OK</h1>");

        try
        {
            var handler = new StaticFolderResourceHandler(rootDir);

            // 1. 合法文件放行
            using (var okResp = await handler.HandleAsync(new WebResourceRequest(new Uri("app://local/index.html")), CancellationToken.None))
            {
                Assert.NotNull(okResp);
                Assert.Equal(200, okResp!.StatusCode);
            }

            // 2. 反斜杠（含百分号编码）与无 authority 路径穿越必须拒绝
            Assert.False(WebResourceMimeTypes.TryExtractSafeRelativePath(new Uri("app:/../secret.txt"), "index.html", out _));
            Assert.False(WebResourceMimeTypes.TryExtractSafeRelativePath(new Uri("app://local/..\\secret.txt"), "index.html", out _));
            Assert.False(WebResourceMimeTypes.TryExtractSafeRelativePath(new Uri("app://local/%5c..%5csecret.txt"), "index.html", out _));

            // 3. 符号链接逃逸到 rootDir 外必须被 403 拦截
            string linkPath = Path.Combine(rootDir, "escape.txt");
            try
            {
                File.CreateSymbolicLink(linkPath, secretFile);
            }
            catch
            {
                // 无符号链接权限的环境跳过此子断言
                return;
            }

            using var escapeResp = await handler.HandleAsync(new WebResourceRequest(new Uri("app://local/escape.txt")), CancellationToken.None);
            Assert.NotNull(escapeResp);
            Assert.Equal(403, escapeResp!.StatusCode);
        }
        finally
        {
            try { Directory.Delete(outerDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Zero_opacity_overlay_does_not_falsely_freeze_webview()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new OpacityOverlayScene(backend, controller);
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);

            scene.ShowHiddenOverlay.Value = true;
            platform.RunFrame();
            host.RunFrame();

            Assert.False(controller.IsAutoFrozenByOverlay);
            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task Headless_backend_pairs_concurrent_deferred_initializations_fifo()
    {
        var backend = new HeadlessWebViewBackend { DeferInitialization = true };
        var platform = new HeadlessPlatform();
        var window = platform.CreateWindow(new WindowOptions { Size = new Size(400, 300) });
        var ev1 = new StubEvents();
        var ev2 = new StubEvents();

        var task1 = backend.CreateInstanceAsync(window, new WebViewCreationOptions(), ev1, CancellationToken.None);
        var task2 = backend.CreateInstanceAsync(window, new WebViewCreationOptions(), ev2, CancellationToken.None);

        var first = backend.CompleteNextInitialization();
        var second = backend.CompleteNextInitialization();

        Assert.Same(first, await task1);
        Assert.Same(second, await task2);

        first.SimulateTitleChanged("Title-1");
        second.SimulateTitleChanged("Title-2");
        Assert.Equal("Title-1", ev1.LastTitle);
        Assert.Equal("Title-2", ev2.LastTitle);
    }

    sealed class ToggleWebViewScene : Component
    {
        readonly WebViewBackend _backend;
        readonly WebViewController _controller;
        readonly Action _onState;

        public ToggleWebViewScene(WebViewBackend backend, WebViewController controller, Action onState)
        {
            _backend = backend;
            _controller = controller;
            _onState = onState;
        }

        public State<bool> Mounted { get; } = new(true);

        protected override Node Build() => Mounted.Value
            ? new WebView { Backend = _backend, Controller = _controller, OnStateChanged = _ => _onState(), Style = "width: 200px; height: 150px;" }
            : new Div { Style = "width: 200px; height: 150px;" };
    }

    sealed class FragmentNavScene : Component
    {
        readonly WebViewBackend _backend;
        readonly WebViewController _controller;

        public FragmentNavScene(WebViewBackend backend, WebViewController controller)
        {
            _backend = backend;
            _controller = controller;
        }

        public State<string> TargetUrl { get; } = new("app://demo/index.html#tab1");

        protected override Node Build() => new WebView
        {
            Backend = _backend,
            Controller = _controller,
            Source = new Uri(TargetUrl.Value),
            Style = "width: 200px; height: 150px;",
        };
    }

    sealed class OpacityOverlayScene : Component
    {
        readonly WebViewBackend _backend;
        readonly WebViewController _controller;

        public OpacityOverlayScene(WebViewBackend backend, WebViewController controller)
        {
            _backend = backend;
            _controller = controller;
        }

        public State<bool> ShowHiddenOverlay { get; } = new(false);

        protected override Node Build()
        {
            var children = new NodeList
            {
                new WebView { Backend = _backend, Controller = _controller, Style = "width: 300px; height: 200px;" },
            };
            if (ShowHiddenOverlay.Value)
            {
                children.Add(new Portal
                {
                    Children =
                    [
                        new Div
                        {
                            Style = "position: fixed; left: 0; top: 0; width: 400px; height: 300px; opacity: 0;",
                            Children = [new Div { Style = "width: 100%; height: 100%; background-color: #000;" }],
                        },
                    ],
                });
            }
            return new Div { Style = "width: 800px; height: 600px;", Children = children };
        }
    }

    sealed class StubEvents : IWebViewEvents
    {
        public string? LastTitle { get; private set; }
        public void OnNavigationStarting(WebNavigationStartingEventArgs e) { }
        public void OnNavigationCompleted(WebNavigationCompletedEventArgs e) { }
        public void OnHistoryStateChanged(bool canGoBack, bool canGoForward) { }
        public void OnTitleChanged(string title) => LastTitle = title;
        public void OnWebMessageReceived(string message, string sourceOrigin) { }
        public void OnNewWindowRequested(WebNewWindowRequestedEventArgs e) { }
        public void OnPermissionRequested(WebPermissionRequestedEventArgs e) { }
        public void OnScriptDialogRequested(WebScriptDialogRequestedEventArgs e) { }
        public void OnDownloadRequested(WebDownloadRequestedEventArgs e) { }
        public void OnProcessTerminated(WebProcessTerminationKind kind) { }
    }
}
