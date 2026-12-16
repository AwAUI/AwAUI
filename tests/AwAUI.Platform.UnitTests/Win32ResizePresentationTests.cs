using AwAUI.Win32;

namespace AwAUI.Platform.UnitTests;

/// <summary>
/// Win32 交互式拖拽缩放同步呈现判定与重入保护的跨平台单元测试（#49）。
/// </summary>
public class Win32ResizePresentationTests
{
    [Fact]
    public void Interactive_resize_presents_synchronously_when_visible_non_empty_and_non_reentrant()
    {
        Assert.True(Win32ResizePresentationLogic.ShouldPresentSynchronously(
            sizeChanged: true,
            isInteractiveResize: true,
            isNestedSizeMessage: false,
            isInPaint: false,
            isClosed: false,
            isVisible: true,
            hasHandle: true,
            hasNonEmptyClientArea: true,
            hasEvents: true));
    }

    [Theory]
    [InlineData(false, true, false, false, false, true, true, true, true)]  // 尺寸未变
    [InlineData(true, false, false, false, false, true, true, true, true)]  // 非交互式缩放（程序性 SetClientSize / Show）
    [InlineData(true, true, true, false, false, true, true, true, true)]    // 嵌套 WM_SIZE 重入
    [InlineData(true, true, false, true, false, true, true, true, true)]    // Paint() 重入（含 #43 渲染中重入 WM_SIZE）
    [InlineData(true, true, false, false, true, true, true, true, true)]    // 窗口已关闭
    [InlineData(true, true, false, false, false, false, true, true, true)]  // 窗口不可见
    [InlineData(true, true, false, false, false, true, false, true, true)]  // 无有效 HWND
    [InlineData(true, true, false, false, false, true, true, false, true)]  // 客户区为空（0x0）
    [InlineData(true, true, false, false, false, true, true, true, false)]  // 尚未挂接事件宿主
    public void Synchronous_resize_presentation_is_skipped_when_any_guard_blocks(
        bool sizeChanged,
        bool isInteractiveResize,
        bool isNestedSizeMessage,
        bool isInPaint,
        bool isClosed,
        bool isVisible,
        bool hasHandle,
        bool hasNonEmptyClientArea,
        bool hasEvents)
    {
        Assert.False(Win32ResizePresentationLogic.ShouldPresentSynchronously(
            sizeChanged,
            isInteractiveResize,
            isNestedSizeMessage,
            isInPaint,
            isClosed,
            isVisible,
            hasHandle,
            hasNonEmptyClientArea,
            hasEvents));
    }
}
