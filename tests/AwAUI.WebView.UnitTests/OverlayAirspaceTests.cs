using System;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using Xunit;

namespace AwAUI.WebView.UnitTests;

public sealed class OverlayAirspaceTests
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

    static NativeViewHostElement FindHostElement(Element root)
    {
        if (root is NativeViewHostElement found) return found;
        foreach (var child in root.Children)
        {
            if (TryFindHostElement(child) is { } match) return match;
        }
        throw new InvalidOperationException("NativeViewHostElement not found.");
    }

    static NativeViewHostElement? TryFindHostElement(Element element)
    {
        if (element is NativeViewHostElement found) return found;
        foreach (var child in element.Children)
        {
            if (TryFindHostElement(child) is { } match) return match;
        }
        return null;
    }

    [Fact]
    public async Task Overlapping_portal_auto_freezes_webview_snapshot_and_restores_on_close()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new OverlayTestScene(backend, controller);
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.True(slot.LastLayout?.IsVisible);
            Assert.False(controller.IsAutoFrozenByOverlay);
            Assert.False(controller.IsFrozenToSnapshot);

            // 打开遮挡 WebView 的全屏模态 Portal
            scene.ShowModal.Value = true;
            await DrainUntil(platform, host, () => controller.IsAutoFrozenByOverlay && controller.IsFrozenToSnapshot && slot.LastLayout is { IsVisible: false });

            Assert.True(controller.IsAutoFrozenByOverlay);
            Assert.True(controller.IsFrozenToSnapshot);
            Assert.False(slot.LastLayout?.IsVisible);

            // 关闭模态 Portal，原生视图应自动恢复
            scene.ShowModal.Value = false;
            await DrainUntil(platform, host, () => !controller.IsAutoFrozenByOverlay && !controller.IsFrozenToSnapshot && slot.LastLayout is { IsVisible: true });

            Assert.False(controller.IsAutoFrozenByOverlay);
            Assert.False(controller.IsFrozenToSnapshot);
            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task Non_overlapping_portal_does_not_freeze_webview()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new OverlayTestScene(backend, controller);
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.True(slot.LastLayout?.IsVisible);

            // 右下角不与 WebView (0,0,300,200) 相交的小浮层
            scene.ShowCornerPopover.Value = true;
            platform.RunFrame();
            host.RunFrame();

            Assert.False(controller.IsAutoFrozenByOverlay);
            Assert.False(controller.IsFrozenToSnapshot);
            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task Transparent_pointer_events_none_backdrop_only_freezes_when_menu_card_overlaps_webview()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new OverlayTestScene(backend, controller);
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.True(slot.LastLayout?.IsVisible);

            // 全屏透明 pointer-events:none 遮罩 + 不与 WebView 相交的菜单卡片：不应触发冻结
            scene.ShowNonOverlappingMenuBackdrop.Value = true;
            platform.RunFrame();
            host.RunFrame();

            Assert.False(controller.IsAutoFrozenByOverlay);
            Assert.False(controller.IsFrozenToSnapshot);
            Assert.True(slot.LastLayout?.IsVisible);

            // 切换到与 WebView 相交的菜单卡片：应自动触发快照冻结
            scene.ShowNonOverlappingMenuBackdrop.Value = false;
            scene.ShowOverlappingMenuBackdrop.Value = true;
            await DrainUntil(platform, host, () => controller.IsAutoFrozenByOverlay && controller.IsFrozenToSnapshot && slot.LastLayout is { IsVisible: false });

            Assert.True(controller.IsAutoFrozenByOverlay);
            Assert.True(controller.IsFrozenToSnapshot);
            Assert.False(slot.LastLayout?.IsVisible);

            // 关闭后恢复原生视图
            scene.ShowOverlappingMenuBackdrop.Value = false;
            await DrainUntil(platform, host, () => !controller.IsAutoFrozenByOverlay && !controller.IsFrozenToSnapshot && slot.LastLayout is { IsVisible: true });
            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task AutoFreezeOnOverlay_false_keeps_native_view_active_while_reporting_occlusion()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new OverlayTestScene(backend, controller) { AutoFreeze = false };
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            var hostEl = FindHostElement(host.Root.RootElement);

            scene.ShowModal.Value = true;
            await DrainUntil(platform, host, () => hostEl.IsOccludedByOverlay);

            Assert.True(hostEl.IsOccludedByOverlay);
            Assert.False(controller.IsAutoFrozenByOverlay);
            Assert.False(controller.IsFrozenToSnapshot);
            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task Manual_suspend_survives_overlay_open_and_close_until_explicit_resume()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new OverlayTestScene(backend, controller);
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var snapTask = controller.SuspendToSnapshotAsync();
            await DrainUntil(platform, host, () => snapTask.IsCompleted);
            Assert.True(await snapTask);
            Assert.True(controller.IsFrozenToSnapshot);

            scene.ShowModal.Value = true;
            await DrainUntil(platform, host, () => controller.IsAutoFrozenByOverlay);
            scene.ShowModal.Value = false;
            await DrainUntil(platform, host, () => !controller.IsAutoFrozenByOverlay);

            // 手动冻结在覆盖层关闭后仍应保持
            Assert.True(controller.IsFrozenToSnapshot);

            controller.ResumeFromSnapshot();
            host.RunFrame();
            Assert.False(controller.IsFrozenToSnapshot);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task Null_snapshot_fallback_still_suppresses_native_view_under_overlay()
    {
        var backend = new NullSnapshotWebViewBackend();
        var controller = new WebViewController();
        var scene = new OverlayTestScene(backend, controller);
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);
            Assert.True(slot.LastLayout?.IsVisible);

            scene.ShowModal.Value = true;
            await DrainUntil(platform, host, () => controller.IsAutoFrozenByOverlay && slot.LastLayout is { IsVisible: false });

            Assert.False(controller.IsFrozenToSnapshot);
            Assert.False(slot.LastLayout?.IsVisible);

            scene.ShowModal.Value = false;
            await DrainUntil(platform, host, () => !controller.IsAutoFrozenByOverlay && slot.LastLayout is { IsVisible: true });

            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    [Fact]
    public async Task WebView_inside_portal_is_only_occluded_by_higher_portal_layer()
    {
        var backend = new HeadlessWebViewBackend();
        var controller = new WebViewController();
        var scene = new NestedPortalScene(backend, controller);
        var (platform, window, host) = CreateTestHost(scene);
        try
        {
            await DrainUntil(platform, host, () => controller.State == WebViewState.Ready);
            var slot = Assert.Single(window.NativeViewHostManager.ActiveSlots);

            // 自身处于 Portal 中，不应被自己所在层判定为遮挡
            Assert.False(controller.IsAutoFrozenByOverlay);
            Assert.True(slot.LastLayout?.IsVisible);

            // 打开更高 ZOrder 的上层 Portal 才触发遮挡冻结
            scene.ShowHigherOverlay.Value = true;
            await DrainUntil(platform, host, () => controller.IsAutoFrozenByOverlay && slot.LastLayout is { IsVisible: false });
            Assert.True(controller.IsAutoFrozenByOverlay);

            scene.ShowHigherOverlay.Value = false;
            await DrainUntil(platform, host, () => !controller.IsAutoFrozenByOverlay && slot.LastLayout is { IsVisible: true });
            Assert.True(slot.LastLayout?.IsVisible);
        }
        finally
        {
            controller.Dispose();
            host.Dispose();
        }
    }

    sealed class OverlayTestScene : Component
    {
        readonly WebViewBackend _backend;
        readonly WebViewController _controller;

        public OverlayTestScene(WebViewBackend backend, WebViewController controller)
        {
            _backend = backend;
            _controller = controller;
        }

        public bool AutoFreeze { get; set; } = true;
        public State<bool> ShowModal { get; } = new(false);
        public State<bool> ShowCornerPopover { get; } = new(false);
        public State<bool> ShowNonOverlappingMenuBackdrop { get; } = new(false);
        public State<bool> ShowOverlappingMenuBackdrop { get; } = new(false);

        protected override Node Build()
        {
            var children = new NodeList
            {
                new WebView
                {
                    Backend = _backend,
                    Controller = _controller,
                    AutoFreezeOnOverlay = AutoFreeze,
                    Style = "width: 300px; height: 200px;",
                },
            };

            if (ShowModal.Value)
            {
                children.Add(new Portal
                {
                    ZOrder = OverlayZOrder.Default,
                    Children =
                    [
                        new Div { Style = "position: fixed; left: 0; top: 0; width: 400px; height: 300px; background-color: rgba(0, 0, 0, 0.5);" },
                    ],
                });
            }

            if (ShowCornerPopover.Value)
            {
                children.Add(new Portal
                {
                    ZOrder = OverlayZOrder.Default,
                    Children =
                    [
                        new Div { Style = "position: fixed; left: 500px; top: 400px; width: 120px; height: 60px; background-color: #222;" },
                    ],
                });
            }

            if (ShowNonOverlappingMenuBackdrop.Value)
            {
                children.Add(new Portal
                {
                    ZOrder = OverlayZOrder.Default,
                    Children =
                    [
                        new Div
                        {
                            Style = "position: fixed; inset: 0; background: transparent; pointer-events: none;",
                            Children =
                            [
                                new Div { Style = "position: fixed; left: 420px; top: 80px; width: 160px; height: 120px; background-color: #252526; pointer-events: auto;" },
                            ],
                        },
                    ],
                });
            }

            if (ShowOverlappingMenuBackdrop.Value)
            {
                children.Add(new Portal
                {
                    ZOrder = OverlayZOrder.Default,
                    Children =
                    [
                        new Div
                        {
                            Style = "position: fixed; inset: 0; background: transparent; pointer-events: none;",
                            Children =
                            [
                                new Div { Style = "position: fixed; left: 100px; top: 80px; width: 160px; height: 120px; background-color: #252526; pointer-events: auto;" },
                            ],
                        },
                    ],
                });
            }

            return new Div { Style = "width: 800px; height: 600px;", Children = children };
        }
    }

    sealed class NestedPortalScene : Component
    {
        readonly WebViewBackend _backend;
        readonly WebViewController _controller;

        public NestedPortalScene(WebViewBackend backend, WebViewController controller)
        {
            _backend = backend;
            _controller = controller;
        }

        public State<bool> ShowHigherOverlay { get; } = new(false);

        protected override Node Build()
        {
            var children = new NodeList
            {
                new Portal
                {
                    ZOrder = OverlayZOrder.Default,
                    Children =
                    [
                        new Div
                        {
                            Style = "position: fixed; left: 40px; top: 40px; width: 320px; height: 220px; background-color: #111;",
                            Children =
                            [
                                new WebView
                                {
                                    Backend = _backend,
                                    Controller = _controller,
                                    Style = "width: 300px; height: 200px;",
                                },
                            ],
                        },
                    ],
                },
            };

            if (ShowHigherOverlay.Value)
            {
                children.Add(new Portal
                {
                    ZOrder = OverlayZOrder.Toast,
                    Children =
                    [
                        new Div { Style = "position: fixed; left: 0; top: 0; width: 400px; height: 300px; background-color: rgba(0,0,0,0.4);" },
                    ],
                });
            }

            return new Div { Style = "width: 800px; height: 600px;", Children = children };
        }
    }

    sealed class NullSnapshotWebViewBackend : WebViewBackend
    {
        int _seq;
        public override string Name => "NullSnapshot";
        public override WebViewCapabilities Capabilities => WebViewCapabilities.None;

        public override Task<WebViewInstance> CreateInstanceAsync(
            WindowImpl hostWindow,
            WebViewCreationOptions options,
            IWebViewEvents events,
            CancellationToken ct)
        {
            var handle = new NativeViewHandle(new IntPtr(9000 + Interlocked.Increment(ref _seq)));
            return Task.FromResult<WebViewInstance>(new NullSnapshotInstance(handle));
        }

        sealed class NullSnapshotInstance : WebViewInstance
        {
            public NullSnapshotInstance(NativeViewHandle handle) => NativeHandle = handle;
            public override NativeViewHandle NativeHandle { get; }
            public override void Navigate(Uri uri) { }
            public override void LoadHtml(string html, Uri? baseUri) { }
            public override void GoBack() { }
            public override void GoForward() { }
            public override void Reload() { }
            public override void Stop() { }
            public override void SetZoomFactor(double zoom) { }
            public override void SetBackgroundColor(Color color) { }
            public override void AddPreloadScript(string script) { }
            public override Task<WebScriptResult> EvaluateScriptAsync(string script, CancellationToken ct) =>
                Task.FromResult(WebScriptResult.Ok("null"));
            public override void PostWebMessage(string message) { }
            public override void RegisterResourceHandler(string scheme, WebResourceHandler handler) { }
            public override Task<Bitmap?> CaptureSnapshotAsync(CancellationToken ct) => Task.FromResult<Bitmap?>(null);
            public override void Dispose() { }
        }
    }
}
