using System;

namespace AwAUI.Win32;

/// <summary>
/// Win32 帧节拍与反饥饿调度的纯逻辑（跨平台单元测试覆盖）。
/// <para>
/// Win32 的 <c>GetMessageW</c> 优先级为 投递消息 &gt; 硬件输入（<c>WM_MOUSEMOVE</c>）&gt; <c>WM_PAINT</c> &gt; <c>WM_TIMER</c>。
/// 仅依赖 <c>SetTimer</c> + <c>InvalidateRect</c> 时，125Hz–1000Hz 鼠标移动会连续抢占 <c>WM_TIMER</c> 与 <c>WM_PAINT</c>，
/// 并将 <c>SetTimer</c> 推过 15.625ms 系统时钟边界，导致动画帧率从 60fps 骤降至 17–50fps。
/// 本调度器配合高精度 WaitableTimer 与 <c>MsgWaitForMultipleObjectsEx</c> 实现无漂移锁相节拍与到点优先出帧。
/// </para>
/// </summary>
internal static class Win32FramePacingLogic
{
    /// <summary>无法读取有效显示器刷新率（如虚拟屏 / RDP）时的默认刷新率。</summary>
    public const double DefaultRefreshRateHz = 60.0;

    /// <summary>单次合并连续 <c>WM_MOUSEMOVE</c> 的上限，避免极端高频合成输入滞留循环。</summary>
    public const int MaxMouseMoveCoalesce = 64;

    /// <summary>帧已到期时，本轮排空最多先处理的非鼠标移动消息数（保留点击/关闭/调度器响应，同时防止消息洪峰饿死渲染）。</summary>
    public const int MaxMessagesBeforeDueFrame = 16;

    /// <summary>
    /// 规范化 <c>DEVMODEW.dmDisplayFrequency</c> 报告的整数刷新率：
    /// 过滤 0/1/异常值并回退 60Hz，同时将 Windows 对 NTSC 分数刷新率的向下取整（59/119/143/164/239）归一化到标称刷新率。
    /// </summary>
    public static double NormalizeRefreshRateHz(int reportedHz)
    {
        if (reportedHz < 24 || reportedHz > 360)
            return DefaultRefreshRateHz;
        return reportedHz switch
        {
            29 => 30.0,
            59 => 60.0,
            119 => 120.0,
            143 => 144.0,
            164 => 165.0,
            239 => 240.0,
            _ => reportedHz,
        };
    }

    /// <summary>根据显示器刷新率与 <see cref="System.Diagnostics.Stopwatch.Frequency"/> 计算单帧间隔（ticks）。</summary>
    public static long ComputeFrameIntervalTicks(int reportedHz, long stopwatchFrequency)
    {
        if (stopwatchFrequency <= 0) return 1;
        double hz = NormalizeRefreshRateHz(reportedHz);
        return Math.Max(1L, (long)Math.Round(stopwatchFrequency / hz));
    }

    /// <summary>
    /// 连续动画结束当前帧后计算下一帧的锁相截止时间（Stopwatch ticks）：
    /// 若本帧起绘时间相对上次目标截止时间仅轻度抖动（不足 1 个完整帧间隔），则沿 <c>previousDueTicks + intervalTicks</c> 推进，
    /// 消除鼠标消息引起的累积相位漂移；若落后整帧及以上或本帧耗时超过帧间隔（如开启 VSync 等待），则重锚定且不追帧爆发。
    /// </summary>
    public static long ComputeNextFrameDueTicks(
        long paintStartTicks,
        long nowTicks,
        long previousDueTicks,
        long intervalTicks)
    {
        if (intervalTicks <= 0) intervalTicks = 1;
        long candidate;
        if (previousDueTicks > 0 && paintStartTicks >= previousDueTicks)
        {
            long lateness = paintStartTicks - previousDueTicks;
            candidate = lateness < intervalTicks
                ? previousDueTicks + intervalTicks
                : paintStartTicks + intervalTicks;
        }
        else
        {
            candidate = paintStartTicks + intervalTicks;
        }
        return candidate <= nowTicks ? nowTicks : candidate;
    }

    /// <summary>
    /// 帧外调用 <c>RequestFrame()</c> 时计算本次帧的截止时间：
    /// 空闲超过一个帧间隔时立即到期（零输入延迟）；同一刷新周期内的突发请求合并到下一个帧边界。
    /// </summary>
    public static long ComputeRequestedFrameDueTicks(
        long nowTicks,
        long lastPaintStartTicks,
        long lastScheduledDueTicks,
        long intervalTicks)
    {
        if (lastPaintStartTicks <= 0 || intervalTicks <= 0)
            return nowTicks;
        long nextBoundary = ComputeNextFrameDueTicks(
            lastPaintStartTicks, nowTicks, lastScheduledDueTicks, intervalTicks);
        return nextBoundary <= nowTicks ? nowTicks : nextBoundary;
    }

    /// <summary>
    /// 将距下一帧的剩余时间换算为 <c>SetWaitableTimer</c> 的相对 100ns 负值；已到期时返回 0。
    /// </summary>
    public static long ComputeWaitableTimerDueTime100ns(
        long nowTicks,
        long earliestDueTicks,
        long stopwatchFrequency)
    {
        if (earliestDueTicks <= nowTicks || stopwatchFrequency <= 0)
            return 0;
        long remainingTicks = earliestDueTicks - nowTicks;
        double due100ns = remainingTicks * (10_000_000.0 / stopwatchFrequency);
        long clamped = due100ns >= long.MaxValue / 2.0 ? long.MaxValue / 2 : (long)Math.Round(due100ns);
        return -Math.Max(1L, clamped);
    }

    /// <summary>WaitableTimer 不可用时，为 <c>MsgWaitForMultipleObjectsEx</c> 计算毫秒等待超时。</summary>
    public static uint ComputeFallbackWaitTimeoutMs(
        long nowTicks,
        long earliestDueTicks,
        long stopwatchFrequency)
    {
        if (earliestDueTicks <= nowTicks || stopwatchFrequency <= 0)
            return 0;
        double remainingMs = (earliestDueTicks - nowTicks) * 1000.0 / stopwatchFrequency;
        if (remainingMs >= int.MaxValue) return int.MaxValue;
        return (uint)Math.Max(1, (int)Math.Ceiling(remainingMs));
    }

    /// <summary>
    /// 为模态循环兜底 <c>SetTimer</c> 计算毫秒间隔（略晚于高精度 WaitableTimer 2ms，避免正常主循环中产生多余 <c>WM_TIMER</c>）。
    /// </summary>
    public static uint ComputeFallbackTimerDelayMs(
        long nowTicks,
        long dueTicks,
        long stopwatchFrequency)
    {
        if (dueTicks <= nowTicks || stopwatchFrequency <= 0)
            return 2;
        double remainingMs = (dueTicks - nowTicks) * 1000.0 / stopwatchFrequency;
        if (remainingMs >= 998.0) return 1000;
        return (uint)Math.Clamp((int)Math.Ceiling(remainingMs) + 2, 2, 1000);
    }

    /// <summary>
    /// 反饥饿判定：已有窗口到达帧截止时间时，派发完至多一条合并后的 <c>WM_MOUSEMOVE</c>
    /// 或 <see cref="MaxMessagesBeforeDueFrame"/> 条其他消息即让位给渲染，防止高频鼠标移动饿死帧循环。
    /// </summary>
    public static bool ShouldYieldDrainToDueFrame(
        bool hasDueFrame,
        bool dispatchedMouseMove,
        int messagesDispatched) =>
        hasDueFrame && (dispatchedMouseMove || messagesDispatched >= MaxMessagesBeforeDueFrame);
}
