using System;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// Win32 高精度帧节拍、无漂移锁相调度与鼠标移动反饥饿策略的跨平台单元测试。
/// </summary>
public class Win32FramePacingTests
{
    const long Freq10MHz = 10_000_000L; // 1 tick = 100ns, 1ms = 10,000 ticks

    [Theory]
    [InlineData(0, 60.0)]
    [InlineData(1, 60.0)]
    [InlineData(-60, 60.0)]
    [InlineData(10, 60.0)]
    [InlineData(1000, 60.0)]
    [InlineData(29, 30.0)]
    [InlineData(59, 60.0)]
    [InlineData(60, 60.0)]
    [InlineData(75, 75.0)]
    [InlineData(119, 120.0)]
    [InlineData(120, 120.0)]
    [InlineData(143, 144.0)]
    [InlineData(144, 144.0)]
    [InlineData(164, 165.0)]
    [InlineData(239, 240.0)]
    [InlineData(240, 240.0)]
    public void NormalizeRefreshRateHz_handles_ntsc_truncations_and_invalid_values(int reportedHz, double expectedHz)
    {
        Assert.Equal(expectedHz, Win32FramePacingLogic.NormalizeRefreshRateHz(reportedHz));
    }

    [Fact]
    public void ComputeFrameIntervalTicks_matches_monitor_cadence()
    {
        long interval60 = Win32FramePacingLogic.ComputeFrameIntervalTicks(60, Freq10MHz);
        long interval120 = Win32FramePacingLogic.ComputeFrameIntervalTicks(120, Freq10MHz);
        long interval144 = Win32FramePacingLogic.ComputeFrameIntervalTicks(144, Freq10MHz);

        Assert.Equal(166_667L, interval60);
        Assert.Equal(83_333L, interval120);
        Assert.Equal(69_444L, interval144);
    }

    [Fact]
    public void ComputeNextFrameDueTicks_phase_locks_without_drift_under_jitter()
    {
        long interval = Win32FramePacingLogic.ComputeFrameIntervalTicks(60, Freq10MHz);
        long firstPaintStart = 1_000_000L;
        long firstPaintEnd = firstPaintStart + 5_000L; // 0.5ms

        long due1 = Win32FramePacingLogic.ComputeNextFrameDueTicks(firstPaintStart, firstPaintEnd, 0, interval);
        Assert.Equal(firstPaintStart + interval, due1);

        // 鼠标消息让第 2 帧晚启动 3ms（小于 1 个帧间隔）：下一帧仍应严格锁定在 due1 + interval，无累积漂移
        long secondPaintStart = due1 + 30_000L;
        long secondPaintEnd = secondPaintStart + 5_000L;
        long due2 = Win32FramePacingLogic.ComputeNextFrameDueTicks(secondPaintStart, secondPaintEnd, due1, interval);
        Assert.Equal(due1 + interval, due2);
    }

    [Fact]
    public void ComputeNextFrameDueTicks_reanchors_when_stalled_full_frame_and_returns_now_when_paint_exceeds_interval()
    {
        long interval = Win32FramePacingLogic.ComputeFrameIntervalTicks(60, Freq10MHz);
        long prevDue = 1_000_000L;

        // 落后超过 1 个完整帧间隔：重锚定，避免追帧突发
        long stalledStart = prevDue + interval + 20_000L;
        long stalledEnd = stalledStart + 5_000L;
        long nextAfterStall = Win32FramePacingLogic.ComputeNextFrameDueTicks(stalledStart, stalledEnd, prevDue, interval);
        Assert.Equal(stalledStart + interval, nextAfterStall);

        // 本帧自身耗时超过帧间隔（例如显式 AWAUI_D3D11_VSYNC=1 等待 VBlank 或重绘耗时 25ms）：不叠加二次等待
        long slowStart = prevDue;
        long slowEnd = slowStart + 250_000L; // 25ms > 16.67ms
        long nextAfterSlow = Win32FramePacingLogic.ComputeNextFrameDueTicks(slowStart, slowEnd, prevDue, interval);
        Assert.Equal(slowEnd, nextAfterSlow);
    }

    [Fact]
    public void ComputeRequestedFrameDueTicks_is_immediate_after_idle_and_coalesces_within_interval()
    {
        long interval = Win32FramePacingLogic.ComputeFrameIntervalTicks(60, Freq10MHz);

        // 首帧立即到期
        Assert.Equal(500_000L, Win32FramePacingLogic.ComputeRequestedFrameDueTicks(500_000L, 0, 0, interval));

        // 距离上次绘制已超过一个刷新周期：零输入延迟，立即到期
        long idleNow = 1_000_000L + interval + 10_000L;
        Assert.Equal(idleNow, Win32FramePacingLogic.ComputeRequestedFrameDueTicks(idleNow, 1_000_000L, 0, interval));

        // 同一刷新周期内（仅过 2ms）：合并到下一帧边界
        long burstNow = 1_000_000L + 20_000L;
        Assert.Equal(1_000_000L + interval, Win32FramePacingLogic.ComputeRequestedFrameDueTicks(burstNow, 1_000_000L, 0, interval));
    }

    [Fact]
    public void WaitableTimer_and_fallback_delay_conversions_are_negative_relative_and_bounded()
    {
        // 已到期：不等待
        Assert.Equal(0L, Win32FramePacingLogic.ComputeWaitableTimerDueTime100ns(100, 100, Freq10MHz));
        Assert.Equal(0L, Win32FramePacingLogic.ComputeWaitableTimerDueTime100ns(200, 100, Freq10MHz));
        Assert.Equal(0u, Win32FramePacingLogic.ComputeFallbackWaitTimeoutMs(200, 100, Freq10MHz));

        // 剩余 16.67ms -> -166,670（100ns 相对负值），兜底 SetTimer 带 +2ms 缓冲不与主循环 WaitableTimer 竞争
        long due100ns = Win32FramePacingLogic.ComputeWaitableTimerDueTime100ns(1_000_000L, 1_166_670L, Freq10MHz);
        Assert.Equal(-166_670L, due100ns);
        Assert.Equal(17u, Win32FramePacingLogic.ComputeFallbackWaitTimeoutMs(1_000_000L, 1_166_670L, Freq10MHz));
        Assert.Equal(19u, Win32FramePacingLogic.ComputeFallbackTimerDelayMs(1_000_000L, 1_166_670L, Freq10MHz));
    }

    [Fact]
    public void ShouldYieldDrainToDueFrame_prevents_mouse_move_starvation_while_preserving_other_messages()
    {
        // 尚未到点：绝不提前中断消息排空
        Assert.False(Win32FramePacingLogic.ShouldYieldDrainToDueFrame(hasDueFrame: false, dispatchedMouseMove: true, messagesDispatched: 1));
        Assert.False(Win32FramePacingLogic.ShouldYieldDrainToDueFrame(hasDueFrame: false, dispatchedMouseMove: false, messagesDispatched: 100));

        // 已到点且刚派发过合并后的 WM_MOUSEMOVE：立即让位出帧，防止高频鼠标移动饿死帧循环
        Assert.True(Win32FramePacingLogic.ShouldYieldDrainToDueFrame(hasDueFrame: true, dispatchedMouseMove: true, messagesDispatched: 1));

        // 已到点但仅派发少量非鼠标消息（如点击 / 调度器任务）：先允许这些消息在帧前落地，达到上限后再让位
        Assert.False(Win32FramePacingLogic.ShouldYieldDrainToDueFrame(hasDueFrame: true, dispatchedMouseMove: false, messagesDispatched: 1));
        Assert.False(Win32FramePacingLogic.ShouldYieldDrainToDueFrame(
            hasDueFrame: true, dispatchedMouseMove: false, messagesDispatched: Win32FramePacingLogic.MaxMessagesBeforeDueFrame - 1));
        Assert.True(Win32FramePacingLogic.ShouldYieldDrainToDueFrame(
            hasDueFrame: true, dispatchedMouseMove: false, messagesDispatched: Win32FramePacingLogic.MaxMessagesBeforeDueFrame));
    }
}
