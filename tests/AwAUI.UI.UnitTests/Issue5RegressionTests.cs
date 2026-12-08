using System;
using System.Threading.Tasks;
using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary>
/// Issue #5 回归测试：
/// 1. 宿主在分数缩放（如 Android 1080×2400 @ 2.75x）下按平台表面精确物理尺寸调整渲染目标，不因 float 往返多出 1px。
/// 2. 通过 BackButtonService + Navigator.Replace（无触摸事件）切换 Tab class 时，下一帧立即重绘并更新像素。
/// 3. RenderPipeline.InvalidateAll() 触发帧请求并以全帧（LastDamage == null）重新光栅化。
/// </summary>
public partial class Issue5RegressionTests
{
    const string TabShellCss = """
        :root { background-color: #0f172a; color: #f8fafc; }
        .shell { width: 100%; height: 100%; display: flex; flex-direction: column; }
        .topbar { height: 48px; padding: 12px; background-color: #1e293b; color: #f8fafc; }
        .content { flex: 1; padding: 16px; background-color: #0f172a; }
        .tabbar { height: 56px; display: flex; flex-direction: row; background-color: #1e293b; }
        .tab { flex: 1; display: flex; align-items: center; justify-content: center; background-color: #1e293b; color: #94a3b8; }
        .tab.active { background-color: #0284c7; color: #ffffff; }
        .tab .label { color: #94a3b8; }
        .tab.active .label { color: #ffffff; }
        """;

    sealed class TestBackService : IBackButtonService
    {
        public event Action? BackRequested;
        public void TriggerBack() => BackRequested?.Invoke();
    }

    sealed partial class SimplePage : Component
    {
        public string Label { get; init; } = "";
        protected override Node Build() => new Div { Class = "page", Children = [new Text(Label)] };
    }

    sealed partial class TabShell : Component
    {
        readonly RouteTable _routes;
        readonly TestBackService _back;
        readonly State<string> _currentTab = new("cast");
        NavigationHost? _navHost;
        bool _wired;

        public TabShell(TestBackService back)
        {
            _back = back;
            _routes = new RouteTable()
                .Map("cast", _ => new SimplePage { Label = "Cast Page" })
                .Map("queue", _ => new SimplePage { Label = "Queue Page" });
        }

        public string CurrentTab => _currentTab.Peek();

        public Task SwitchTab(string tab)
        {
            if (_navHost is null) return Task.CompletedTask;
            _currentTab.Value = tab;
            return _navHost.Navigator.Replace(tab);
        }

        protected override Node Build()
        {
            _navHost ??= new NavigationHost
            {
                Routes = _routes,
                InitialRoute = "cast",
                BackButtonService = _back,
            };
            if (!_wired)
            {
                _wired = true;
                _navHost.Navigator.BackRequested += args =>
                {
                    if (_currentTab.Peek() != "cast")
                    {
                        args.Handled = true;
                        _currentTab.Value = "cast";
                        _ = _navHost.Navigator.Replace("cast");
                    }
                };
            }

            string current = _currentTab.Value;
            return new Div
            {
                Class = "shell",
                Children =
                [
                    new Div { Id = "topbar", Class = "topbar", Children = [new Text("Title: " + current)] },
                    new Div { Class = "content", Children = [_navHost] },
                    new Div
                    {
                        Id = "tabbar",
                        Class = "tabbar",
                        Children =
                        [
                            new Div
                            {
                                Id = "tab-cast",
                                Class = ClassValue.Cx("tab", ("active", current == "cast")),
                                Children = [new Span { Class = "label", Children = ["Cast"] }],
                            },
                            new Div
                            {
                                Id = "tab-queue",
                                Class = ClassValue.Cx("tab", ("active", current == "queue")),
                                Children = [new Span { Class = "label", Children = ["Queue"] }],
                            },
                        ],
                    },
                ],
            };
        }
    }

    static Color SamplePixel(Bitmap bitmap, int x, int y)
    {
        var rgba = bitmap.ToRgbaUnpremultiplied();
        int i = (y * bitmap.Width + x) * 4;
        return new Color(rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
    }

    [Fact]
    public void Class_change_via_back_button_navigator_replace_repaints_immediately_without_touch()
    {
        var back = new TestBackService();
        var platform = new HeadlessPlatform { DefaultScale = 1 };
        var shell = new TabShell(back);
        using var backend = new SoftwareRenderBackend();
        using var host = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(360, 640) }, backend, new TestTextEngine(), shell, StyleSheet.Parse(TabShellCss));
        var window = (HeadlessWindow)host.Window;

        // 首次挂载后运行至稳定（InitialRoute Push）
        platform.RunFrame();
        platform.RunFrame();

        var castRect = host.Root.RootElement.ById("tab-cast").BoundingRect;
        var queueRect = host.Root.RootElement.ById("tab-queue").BoundingRect;

        // 初始：tab-cast 高亮 (#0284c7)，tab-queue 非高亮 (#1e293b)
        var initialCast = SamplePixel(window.Framebuffer!, (int)castRect.X + 4, (int)castRect.Y + 4);
        var initialQueue = SamplePixel(window.Framebuffer!, (int)queueRect.X + 4, (int)queueRect.Y + 4);
        Assert.Equal(new Color(0x02, 0x84, 0xc7, 0xff), initialCast);
        Assert.Equal(new Color(0x1e, 0x29, 0x3b, 0xff), initialQueue);

        // 切换到 queue Tab
        _ = shell.SwitchTab("queue");
        platform.RunFrame();
        platform.RunFrame();
        Assert.Equal(new Color(0x1e, 0x29, 0x3b, 0xff), SamplePixel(window.Framebuffer!, (int)castRect.X + 4, (int)castRect.Y + 4));
        Assert.Equal(new Color(0x02, 0x84, 0xc7, 0xff), SamplePixel(window.Framebuffer!, (int)queueRect.X + 4, (int)queueRect.Y + 4));

        // 模拟 Android 返回键（无任何触摸事件）走 Navigator.Replace("cast")
        int frameRequests = 0;
        host.Root.FrameRequested += _ => frameRequests++;
        back.TriggerBack();
        Assert.True(frameRequests > 0, "Back button Navigator.Replace should request a frame.");

        // 下一帧立即更新像素（无需额外触摸），且与整帧重绘一致
        platform.RunFrame();
        var afterCast = SamplePixel(window.Framebuffer!, (int)castRect.X + 4, (int)castRect.Y + 4);
        var afterQueue = SamplePixel(window.Framebuffer!, (int)queueRect.X + 4, (int)queueRect.Y + 4);
        Assert.Equal(new Color(0x02, 0x84, 0xc7, 0xff), afterCast);
        Assert.Equal(new Color(0x1e, 0x29, 0x3b, 0xff), afterQueue);
    }

    [Fact]
    public void InvalidateAll_requests_frame_and_forces_full_frame_rasterization()
    {
        var back = new TestBackService();
        var platform = new HeadlessPlatform { DefaultScale = 1 };
        var shell = new TabShell(back);
        using var backend = new SoftwareRenderBackend();
        using var host = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(360, 640) }, backend, new TestTextEngine(), shell, StyleSheet.Parse(TabShellCss));

        platform.RunFrame();
        platform.RunFrame();
        long versionBefore = host.Pipeline.FrameVersion;

        int requests = 0;
        host.Root.FrameRequested += _ => requests++;
        host.Pipeline.InvalidateAll();
        Assert.True(requests > 0);

        platform.RunFrame();
        Assert.Equal(versionBefore + 1, host.Pipeline.FrameVersion);
        Assert.True(host.LastFrame.Rendered);
        Assert.Null(host.LastDamage);
    }

    sealed class ExactSurfaceWindow : WindowImpl
    {
        readonly ExactSurface _surface;
        Size _clientSize;
        double _scale;

        public ExactSurfaceWindow(Size clientSize, double scale, PixelSize pixelSize)
        {
            _clientSize = clientSize;
            _scale = scale;
            _surface = new ExactSurface(pixelSize, scale);
        }

        public override NativeSurface Surface => _surface;
        public override Size ClientSize => _clientSize;
        public override double RenderScale => _scale;
        public override void Show() { }
        public override void Close() => Events?.OnClosed();
        public override void SetTitle(string title) { }
        public override void RequestFrame() { }
        public override void Invalidate(in Rect rect) { }

        public void SimulateSurfaceChanged(int widthPx, int heightPx, double scale)
        {
            _scale = scale;
            _surface.Update(new PixelSize(widthPx, heightPx), scale);
            _clientSize = new Size((float)(widthPx / scale), (float)(heightPx / scale));
            Events?.OnResized(_clientSize, _scale);
        }

        sealed class ExactSurface : NativeSurface
        {
            PixelSize _size;
            double _scale;
            public ExactSurface(PixelSize size, double scale) { _size = size; _scale = scale; }
            public override PixelSize Size => _size;
            public override double Scale => _scale;
            public void Update(PixelSize size, double scale) { _size = size; _scale = scale; }
        }
    }

    sealed class RecordingRenderBackend : RenderBackend
    {
        public RecordingRenderTarget? LastTarget { get; private set; }
        public override string Name => "RecordingGpu";
        public override BackendCapabilities Capabilities => BackendCapabilities.Gpu;
        public override RenderTarget CreateRenderTarget(NativeSurface surface) => LastTarget = new RecordingRenderTarget(surface.Size, surface.Scale);
        public override RenderTarget CreateOffscreenTarget(PixelSize size, double scale) => new RecordingRenderTarget(size, scale);
    }

    sealed class RecordingRenderTarget : RenderTarget
    {
        PixelSize _size;
        double _scale;
        public RecordingRenderTarget(PixelSize size, double scale) { _size = size; _scale = scale; }
        public override PixelSize PixelSize => _size;
        public override double Scale => _scale;
        public override void Resize(PixelSize size, double scale) { _size = size; _scale = scale; }
        public override void Render(DisplayList content, in RenderOptions options) { }
        public override void ReadPixels(PixelRect rect, Span<byte> destination, PixelFormat format) { }
    }

    [Fact]
    public void Host_resize_uses_exact_surface_pixel_size_under_fractional_android_density()
    {
        // Android 1080x2400 @ 2.75x: float(2400 / 2.75) * 2.75 = 2400.000075 -> PixelSize.FromSize 会向上取整到 2401，
        // 宿主应优先使用平台表面给出的精确像素尺寸 1080x2400。
        using var window = new ExactSurfaceWindow(new Size(392.72726f, 436.36365f), 2.75, new PixelSize(1080, 1200));
        using var backend = new RecordingRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine());

        Assert.Equal(new PixelSize(1080, 1200), backend.LastTarget!.PixelSize);
        window.SimulateSurfaceChanged(1080, 2400, 2.75);
        Assert.Equal(new PixelSize(1080, 2400), backend.LastTarget!.PixelSize);
    }

    const string ColorOnlyTabCss = """
        :root { background-color: #000000; }
        .bar { display: flex; flex-direction: row; width: 300px; height: 60px; }
        .tab-flex { flex: 1; display: flex; align-items: center; justify-content: center; color: #ff0000; }
        .tab-flex.active { color: #00ff00; }
        .tab-block { flex: 1; display: block; color: #ff0000; }
        .tab-block.active { color: #00ff00; }
        .tab-deep { flex: 1; display: flex; }
        .tab-deep .lbl { color: #ff0000; }
        .tab-deep.active .lbl { color: #00ff00; }
        """;

    sealed partial class ColorOnlyTabs : Component
    {
        public readonly State<bool> Active = new(false);

        protected override Node Build()
        {
            bool on = Active.Value;
            return new Div
            {
                Class = "bar",
                Children =
                [
                    new Div
                    {
                        Id = "t1",
                        Class = ClassValue.Cx("tab-flex", ("active", on)),
                        Children = [new Text("AAA")],
                    },
                    new Div
                    {
                        Id = "t2",
                        Class = ClassValue.Cx("tab-block", ("active", on)),
                        Children = ["BBB"],
                    },
                    new Div
                    {
                        Id = "t3",
                        Class = ClassValue.Cx("tab-deep", ("active", on)),
                        Children = [new Span { Id = "t3-lbl", Class = "lbl", Children = ["CCC"] }],
                    },
                ],
            };
        }
    }

    [Fact]
    public void Color_only_class_change_repaints_text_and_descendant_selector_immediately()
    {
        var platform = new HeadlessPlatform { DefaultScale = 1 };
        var tabs = new ColorOnlyTabs();
        using var backend = new SoftwareRenderBackend();
        using var host = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(300, 60) }, backend, new TestTextEngine(), tabs, StyleSheet.Parse(ColorOnlyTabCss));
        var window = (HeadlessWindow)host.Window;

        var refPlatform = new HeadlessPlatform { DefaultScale = 1 };
        var refTabs = new ColorOnlyTabs();
        using var refBackend = new SoftwareRenderBackend();
        using var refHost = AwApp.CreateHost(refPlatform, new WindowOptions { Size = new Size(300, 60) }, refBackend, new TestTextEngine(), refTabs, StyleSheet.Parse(ColorOnlyTabCss));
        refHost.Pipeline.IncrementalPaint = false;
        refHost.PartialRaster = false;
        var refWindow = (HeadlessWindow)refHost.Window;

        platform.RunFrame();
        refPlatform.RunFrame();

        // 仅通过 class 切换继承颜色（.tab-flex.active / .tab-block.active / .tab-deep.active .lbl），无任何触摸事件
        tabs.Active.Value = true;
        refTabs.Active.Value = true;
        platform.RunFrame();
        refPlatform.RunFrame();

        Assert.True(host.LastFrame.Rendered);
        Assert.Equal(Color.FromRgb(0, 255, 0), host.Root.RootElement.ById("t1").ComputedStyle!.Color.Value);
        Assert.Equal(Color.FromRgb(0, 255, 0), host.Root.RootElement.ById("t2").ComputedStyle!.Color.Value);
        Assert.Equal(Color.FromRgb(0, 255, 0), host.Root.RootElement.ById("t3-lbl").ComputedStyle!.Color.Value);
        Assert.True(
            window.Framebuffer!.ToRgbaUnpremultiplied().AsSpan().SequenceEqual(refWindow.Framebuffer!.ToRgbaUnpremultiplied()),
            "Incremental + PartialRaster pixels should match full render byte-for-byte after color-only class change.");
    }
}
