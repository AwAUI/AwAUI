using System;
using AwAUI.Platform;
using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// Win32 初始窗口跨不同 DPI 显示器定位与 <c>WM_DPICHANGED</c> 协同的跨平台回归测试（#320）。
/// </summary>
public class Win32DpiBoundsTests
{
    [Fact]
    public void Suggested_rect_is_suppressed_during_initial_bounds_and_applied_at_runtime()
    {
        Assert.False(Win32DpiBoundsLogic.ShouldApplySuggestedRectOnDpiChanged(isApplyingInitialBounds: true));
        Assert.True(Win32DpiBoundsLogic.ShouldApplySuggestedRectOnDpiChanged(isApplyingInitialBounds: false));
    }

    [Theory]
    [InlineData(1.0, 96u)]
    [InlineData(1.25, 120u)]
    [InlineData(1.5, 144u)]
    [InlineData(1.75, 168u)]
    [InlineData(2.0, 192u)]
    [InlineData(0.5, 96u)]
    [InlineData(0.0, 96u)]
    [InlineData(-1.0, 96u)]
    [InlineData(double.NaN, 96u)]
    [InlineData(double.PositiveInfinity, 96u)]
    public void ScaleToDpi_converts_and_clamps_to_at_least_default_dpi(double scale, uint expectedDpi)
    {
        Assert.Equal(expectedDpi, Win32DpiBoundsLogic.ScaleToDpi(scale));
    }

    [Theory]
    [InlineData(120u, 120u, 120u)] // Win10+ 两者一致
    [InlineData(120u, 96u, 120u)]  // 旧系统无 GetDpiForWindow 时优先采信 WM_DPICHANGED 上报的 DPI
    [InlineData(0u, 144u, 144u)]   // 未触发 WM_DPICHANGED 时采用 GetWindowDpi
    [InlineData(0u, 0u, 96u)]      // 全缺失回退默认 96 DPI
    public void ResolveActualDpi_prefers_message_dpi_then_queried_dpi_then_default(
        uint dpiFromMessage,
        uint queriedWindowDpi,
        uint expected)
    {
        Assert.Equal(expected, Win32DpiBoundsLogic.ResolveActualDpi(dpiFromMessage, queriedWindowDpi));
    }

    [Fact]
    public void Borderless_window_opened_on_higher_dpi_monitor_keeps_single_scaled_size()
    {
        // #320 实测复现：主屏 100% (96 DPI)，副屏 125% (120 DPI)，无边框 620x560。
        const uint primaryDpi = 96;
        const double targetScale = 1.25;
        uint targetDpi = Win32DpiBoundsLogic.ScaleToDpi(targetScale);
        Assert.Equal(120u, targetDpi);

        int physicalWidth = (int)Math.Round(620 * targetScale);
        int physicalHeight = (int)Math.Round(560 * targetScale);
        Assert.Equal(775, physicalWidth);
        Assert.Equal(700, physicalHeight);

        // 首次 SetWindowPos 移至 125% 副屏时，Windows 按 120/96 二次放大给出建议矩形 969x875。
        int suggestedWidth = (int)Math.Round(physicalWidth * (targetDpi / (double)primaryDpi));
        int suggestedHeight = (int)Math.Round(physicalHeight * (targetDpi / (double)primaryDpi));
        Assert.Equal(969, suggestedWidth);
        Assert.Equal(875, suggestedHeight);

        bool applySuggested = Win32DpiBoundsLogic.ShouldApplySuggestedRectOnDpiChanged(isApplyingInitialBounds: true);
        Assert.False(applySuggested);

        int finalWidth = applySuggested ? suggestedWidth : physicalWidth;
        int finalHeight = applySuggested ? suggestedHeight : physicalHeight;
        uint actualDpi = Win32DpiBoundsLogic.ResolveActualDpi(dpiFromMessage: targetDpi, queriedWindowDpi: targetDpi);
        var postAction = Win32DpiBoundsLogic.DeterminePostInitialBoundsAction(
            targetDpi,
            actualDpi,
            dpiChangedDuringSetBounds: true,
            WindowDecorations.None);

        Assert.Equal(Win32PostInitialBoundsAction.None, postAction);
        Assert.Equal(775, finalWidth);
        Assert.Equal(700, finalHeight);
        Assert.Equal(620.0, finalWidth / (actualDpi / 96.0));
        Assert.Equal(560.0, finalHeight / (actualDpi / 96.0));
    }

    [Fact]
    public void Borderless_window_opened_on_lower_dpi_monitor_avoids_double_downscale()
    {
        // 反向场景：主屏 150% (144 DPI)，副屏 100% (96 DPI)，逻辑尺寸 620x560 不应被系统建议矩形再缩小为 413x373。
        const uint primaryDpi = 144;
        const double targetScale = 1.0;
        uint targetDpi = Win32DpiBoundsLogic.ScaleToDpi(targetScale);
        Assert.Equal(96u, targetDpi);

        int physicalWidth = (int)Math.Round(620 * targetScale);
        int physicalHeight = (int)Math.Round(560 * targetScale);
        int suggestedWidth = (int)Math.Round(physicalWidth * (targetDpi / (double)primaryDpi));
        Assert.Equal(413, suggestedWidth);

        bool applySuggested = Win32DpiBoundsLogic.ShouldApplySuggestedRectOnDpiChanged(isApplyingInitialBounds: true);
        Assert.False(applySuggested);

        uint actualDpi = Win32DpiBoundsLogic.ResolveActualDpi(dpiFromMessage: targetDpi, queriedWindowDpi: targetDpi);
        var postAction = Win32DpiBoundsLogic.DeterminePostInitialBoundsAction(
            targetDpi,
            actualDpi,
            dpiChangedDuringSetBounds: true,
            WindowDecorations.None);

        Assert.Equal(Win32PostInitialBoundsAction.None, postAction);
        Assert.Equal(620, physicalWidth);
        Assert.Equal(560, physicalHeight);
    }

    [Theory]
    [InlineData(WindowDecorations.System)]
    [InlineData(WindowDecorations.ExtendClientArea)]
    public void Decorated_window_refreshes_non_client_frame_when_dpi_changed_to_expected_target(WindowDecorations decorations)
    {
        var postAction = Win32DpiBoundsLogic.DeterminePostInitialBoundsAction(
            targetDpi: 120,
            actualDpi: 120,
            dpiChangedDuringSetBounds: true,
            decorations);

        Assert.Equal(Win32PostInitialBoundsAction.RefreshNonClientFrame, postAction);
    }

    [Theory]
    [InlineData(WindowDecorations.None)]
    [InlineData(WindowDecorations.System)]
    [InlineData(WindowDecorations.ExtendClientArea)]
    public void Same_dpi_initial_placement_requires_no_extra_action(WindowDecorations decorations)
    {
        var postAction = Win32DpiBoundsLogic.DeterminePostInitialBoundsAction(
            targetDpi: 96,
            actualDpi: 96,
            dpiChangedDuringSetBounds: false,
            decorations);

        Assert.Equal(Win32PostInitialBoundsAction.None, postAction);
    }

    [Theory]
    [InlineData(96u, 120u, WindowDecorations.None)]
    [InlineData(96u, 120u, WindowDecorations.System)]
    [InlineData(144u, 96u, WindowDecorations.ExtendClientArea)]
    public void Mismatched_actual_dpi_recomputes_size_for_actual_dpi(
        uint targetDpi,
        uint actualDpi,
        WindowDecorations decorations)
    {
        var postAction = Win32DpiBoundsLogic.DeterminePostInitialBoundsAction(
            targetDpi,
            actualDpi,
            dpiChangedDuringSetBounds: true,
            decorations);

        Assert.Equal(Win32PostInitialBoundsAction.RecomputeSizeForActualDpi, postAction);
    }
}
