using AwAUI.Css;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;

namespace AwAUI.UI.UnitTests;

/// <summary><see cref="UIClock.ScheduleFrame"/>：窗口根的逐帧回调与帧时钟对齐，手动时钟保持原来的 16 毫秒语义。</summary>
[Collection("Application")]
public partial class FrameClockTests
{
    static (HeadlessPlatform Platform, UIHost Host) Create()
    {
        var platform = new HeadlessPlatform();
        var host = AwApp.CreateHost(platform, new WindowOptions { Size = new Size(100, 80) }, new SoftwareRenderBackend(), new TestTextEngine(),
            new Div(), StyleSheet.Parse(""));
        platform.RunFrame();
        return (platform, host);
    }

    [Fact]
    public void Frame_callbacks_run_once_per_window_frame_before_the_tree_is_updated()
    {
        var (_, host) = Create();
        using (host)
        {
            var clock = host.Root.Clock!;
            var frames = new List<long>();
            void Tick()
            {
                frames.Add(host.Root.FrameNumber);
                if (frames.Count < 5) clock.ScheduleFrame(Tick);
            }
            clock.ScheduleFrame(Tick);
            long start = host.Root.FrameNumber;
            for (int i = 0; i < 8; i++) host.RunFrame();
            // 每帧恰好推进一次，且先于该帧的 Root.RunFrame（帧号尚未递增）
            Assert.Equal(Enumerable.Range(0, 5).Select(i => start + i), frames);
        }
    }

    [Fact]
    public void A_pending_frame_callback_keeps_requesting_frames_and_stops_when_done()
    {
        var (platform, host) = Create();
        using (host)
        {
            var clock = host.Root.Clock!;
            int ticks = 0;
            void Tick()
            {
                if (++ticks < 4) clock.ScheduleFrame(Tick);
            }
            clock.ScheduleFrame(Tick);
            for (int i = 0; i < 10; i++) platform.RunFrame();
            Assert.Equal(4, ticks);
            // 没有待执行的回调后不再请求帧
            long settled = host.Root.FrameNumber;
            for (int i = 0; i < 5; i++) platform.RunFrame();
            Assert.Equal(settled, host.Root.FrameNumber);
        }
    }

    [Fact]
    public void Disposed_frame_callbacks_do_not_run_and_a_throwing_one_does_not_lose_the_rest()
    {
        var (_, host) = Create();
        using (host)
        {
            var clock = host.Root.Clock!;
            bool cancelled = false, after = false;
            clock.ScheduleFrame(() => cancelled = true).Dispose();
            clock.ScheduleFrame(() => throw new InvalidOperationException("boom"));
            clock.ScheduleFrame(() => after = true);
            Assert.Throws<InvalidOperationException>(host.RunFrame);
            Assert.False(after);
            host.RunFrame();
            Assert.True(after);
            Assert.False(cancelled);
        }
    }

    [Fact]
    public void Manual_clock_runs_frame_callbacks_after_sixteen_milliseconds()
    {
        var clock = new ManualUIClock();
        int ticks = 0;
        clock.ScheduleFrame(() => ticks++);
        clock.Advance(TimeSpan.FromMilliseconds(15));
        Assert.Equal(0, ticks);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, ticks);
    }

    sealed partial class TransitionBox : Component
    {
        public readonly State<bool> On = new(false);

        protected override Node Build() => new Div
        {
            Style = "width:100px;height:100px;transition:background-color 500ms linear;background-color:"
                + (On.Value ? "#ffffff" : "#000000"),
        };
    }

    static Color RunHeadlessTransition(int frames, int wallClockStallMs)
    {
        var platform = new HeadlessPlatform();
        platform.ReducedMotionPreference.PrefersReducedMotion = false;
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(100, 100) });
        using var host = new UIHost(window, new SoftwareRenderBackend(), new TestTextEngine(), platform.Dispatcher);
        var box = new TransitionBox();
        host.Mount(box);
        platform.RunFrame();
        platform.RunFrame();

        box.On.Value = true;
        platform.RunFrame(); // 500ms transition starts here
        if (wallClockStallMs > 0) Thread.Sleep(wallClockStallMs);
        for (int i = 0; i < frames; i++) platform.RunFrame();
        return window.Framebuffer!.GetPixel(50, 50);
    }

    [Fact]
    public void Headless_css_transitions_follow_RunFrame_not_wall_clock()
    {
        // Issue #305: without setting ManualUIClock, HeadlessPlatform.RunFrame() advances UIRoot.Clock deterministically.
        var mid = RunHeadlessTransition(frames: 15, wallClockStallMs: 0);
        Assert.InRange(mid.R, 0.2f, 0.8f);

        var done = RunHeadlessTransition(frames: 60, wallClockStallMs: 0);
        Assert.Equal(Color.White, done);

        // Even after a real-time stall exceeding the transition duration, 2 frames (~33ms) stay near the start.
        var stalled = RunHeadlessTransition(frames: 2, wallClockStallMs: 550);
        Assert.InRange(stalled.R, 0.001f, 0.15f);
    }

    [Fact]
    public void Headless_scheduled_timers_fire_deterministically_on_RunFrame()
    {
        var platform = new HeadlessPlatform { FrameInterval = TimeSpan.FromMilliseconds(50) };
        var window = (HeadlessWindow)platform.CreateWindow(new WindowOptions { Size = new Size(64, 64) });
        using var host = new UIHost(window, new SoftwareRenderBackend(), new TestTextEngine(), platform.Dispatcher);
        host.Mount(new Div());
        platform.RunFrame();

        var clock = host.Root.Clock!;
        var log = new List<string>();
        clock.Schedule(TimeSpan.FromMilliseconds(120), () => log.Add("fired"));
        clock.Schedule(TimeSpan.FromMilliseconds(80), () => log.Add("cancelled")).Dispose();

        // 2 frames = +100ms (< 120ms): should not have fired yet
        platform.RunFrame();
        platform.RunFrame();
        Assert.Empty(log);

        // 3rd frame = +150ms (>= 120ms): fires deterministically
        platform.RunFrame();
        Assert.Equal(["fired"], log);
    }
}
