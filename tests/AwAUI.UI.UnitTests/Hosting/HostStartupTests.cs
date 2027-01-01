using AwAUI.Css;
using AwAUI.Graphics;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.Threading;

namespace AwAUI.UI.UnitTests;

public class HostStartupTests
{
    // 和 macOS Metal / Win32 一样，Show 可以在返回之前同步要求绘制首帧。
    sealed class PaintOnShowWindow(HeadlessWindow inner) : WindowImpl
    {
        public override NativeSurface Surface => inner.Surface;
        public override Size ClientSize => inner.ClientSize;
        public override double RenderScale => inner.RenderScale;
        public override bool IsVisible => inner.IsVisible;
        public override void Close() => inner.Close();
        public override void SetTitle(string title) => inner.SetTitle(title);
        public override void RequestFrame() => inner.RequestFrame();
        public Color? FirstPixel { get; private set; }

        public override void Show()
        {
            inner.Show();
            Events!.OnFrame(TimeSpan.Zero);
            FirstPixel ??= inner.Framebuffer?.GetPixel(10, 10);
        }
    }

    sealed class PaintOnShowPlatform : PlatformBackend
    {
        readonly HeadlessPlatform _inner = new();
        public override string Name => "PaintOnShow";
        public override IDispatcher Dispatcher => _inner.Dispatcher;
        public override WindowImpl CreateWindow(WindowOptions options) => new PaintOnShowWindow((HeadlessWindow)_inner.CreateWindow(options));
        public override void Run() => _inner.Run();
        public override void Exit() => _inner.Exit();
    }

    [Fact]
    public void Frame_completed_exposes_the_platform_tick_even_without_new_content()
    {
        using var renderer = new SoftwareRenderBackend();
        using var host = AwApp.CreateHost(new PaintOnShowPlatform(), new WindowOptions { Size = new Size(40, 30) },
            renderer, new TestTextEngine(), new Div(), StyleSheet.Parse(""));
        var ticks = new List<TimeSpan>();
        host.FrameCompleted += h => ticks.Add(h.LastFrame.Timestamp);
        var start = TimeSpan.FromHours(12);
        var next = start + TimeSpan.FromTicks(83333);
        ((IWindowEvents)host).OnFrame(start);
        ((IWindowEvents)host).OnFrame(next);
        Assert.Equal(new[] { start, next }, ticks);
    }

    [Fact]
    public void CreateHost_paints_styled_content_on_show_instead_of_a_white_frame()
    {
        using var renderer = new SoftwareRenderBackend();
        using var host = AwApp.CreateHost(new PaintOnShowPlatform(), new WindowOptions { Size = new Size(40, 30) },
            renderer, new TestTextEngine(), new Div { Class = "page" },
            StyleSheet.Parse(".page { width: 100%; height: 100%; background-color: black; }"));

        var window = Assert.IsType<PaintOnShowWindow>(host.Window);
        Assert.Equal(Color.Black, window.FirstPixel);
    }
}
