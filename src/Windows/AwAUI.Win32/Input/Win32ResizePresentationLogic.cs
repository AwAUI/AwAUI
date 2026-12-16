namespace AwAUI.Win32;

/// <summary>
/// Win32 交互式拖拽缩放（<c>WM_SIZE</c>）同步出帧的判定与重入保护纯逻辑（#49）。
/// 在系统模态缩放循环（<c>WM_ENTERSIZEMOVE</c>..<c>WM_EXITSIZEMOVE</c>）或无边框拖拽缩放期间，
/// 连续鼠标移动会饿死低优先级的 <c>WM_PAINT</c> / <c>WM_TIMER</c>；仅在非重入、窗口可见且尺寸确有变化时同步呈现一帧，
/// 使新尺寸布局与交换链后备缓冲即时对齐，同时严格保留 #43 的重入保护语义。
/// </summary>
internal static class Win32ResizePresentationLogic
{
    public static bool ShouldPresentSynchronously(
        bool sizeChanged,
        bool isInteractiveResize,
        bool isNestedSizeMessage,
        bool isInPaint,
        bool isClosed,
        bool isVisible,
        bool hasHandle,
        bool hasNonEmptyClientArea,
        bool hasEvents) =>
        sizeChanged
        && isInteractiveResize
        && !isNestedSizeMessage
        && !isInPaint
        && !isClosed
        && isVisible
        && hasHandle
        && hasNonEmptyClientArea
        && hasEvents;
}
