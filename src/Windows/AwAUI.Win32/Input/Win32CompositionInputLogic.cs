using System;

namespace AwAUI.Win32;

// 纯逻辑输入换算与双击合成状态机（不依赖 user32，可在任意平台上单元测试）。

/// <summary>
/// 合成型嵌入式视图（如 WebView2 CompositionController）的鼠标事件常量与消息映射。
/// 数值与 Win32 <c>WM_*</c> 及 <c>COREWEBVIEW2_MOUSE_EVENT_KIND</c> 一一对应。
/// </summary>
internal static class Win32CompositionMouse
{
    public const uint Move = 0x0200;
    public const uint LeftDown = 0x0201;
    public const uint LeftUp = 0x0202;
    public const uint LeftDoubleClick = 0x0203;
    public const uint RightDown = 0x0204;
    public const uint RightUp = 0x0205;
    public const uint RightDoubleClick = 0x0206;
    public const uint MiddleDown = 0x0207;
    public const uint MiddleUp = 0x0208;
    public const uint MiddleDoubleClick = 0x0209;
    public const uint Wheel = 0x020A;
    public const uint XDown = 0x020B;
    public const uint XUp = 0x020C;
    public const uint XDoubleClick = 0x020D;
    public const uint HorizontalWheel = 0x020E;
    public const uint Leave = 0x02A3;

    public const uint VirtualKeysMask = 0x007F;

    /// <summary>将 Win32 鼠标消息与是否命中双击映射为 <c>COREWEBVIEW2_MOUSE_EVENT_KIND</c>。</summary>
    public static bool TryMapEventKind(uint wmMessage, bool isDoubleClick, out uint eventKind)
    {
        switch (wmMessage)
        {
            case 0x0200: eventKind = Move; return true;
            case 0x0201: eventKind = isDoubleClick ? LeftDoubleClick : LeftDown; return true;
            case 0x0202: eventKind = LeftUp; return true;
            case 0x0203: eventKind = LeftDoubleClick; return true;
            case 0x0204: eventKind = isDoubleClick ? RightDoubleClick : RightDown; return true;
            case 0x0205: eventKind = RightUp; return true;
            case 0x0206: eventKind = RightDoubleClick; return true;
            case 0x0207: eventKind = isDoubleClick ? MiddleDoubleClick : MiddleDown; return true;
            case 0x0208: eventKind = MiddleUp; return true;
            case 0x0209: eventKind = MiddleDoubleClick; return true;
            case 0x020A: eventKind = Wheel; return true;
            case 0x020B: eventKind = isDoubleClick ? XDoubleClick : XDown; return true;
            case 0x020C: eventKind = XUp; return true;
            case 0x020D: eventKind = XDoubleClick; return true;
            case 0x020E: eventKind = HorizontalWheel; return true;
            case 0x02A3: eventKind = Leave; return true;
            default:
                eventKind = 0;
                return false;
        }
    }

    public static uint ExtractVirtualKeys(IntPtr wParam) => (uint)((long)wParam & VirtualKeysMask);
}

/// <summary>
/// 合成视图双击检测器（design/60 §6.2）：
/// <c>AwAUIWindow</c> 未注册 <c>CS_DBLCLKS</c>，因此窗口只收到连续的 <c>WM_*BUTTONDOWN</c>；
/// 本状态机按系统双击时间与距离阈值（<c>GetDoubleClickTime</c> / <c>SM_CXDOUBLECLK</c> / <c>SM_CYDOUBLECLK</c>）
/// 在转发给 WebView2 时合成 <c>*_DOUBLE_CLICK</c>，并在命中后重置以防三连击重复触发双击。
/// </summary>
internal struct Win32CompositionDoubleClickTracker
{
    bool _valid;
    int _lastButtonKey;
    uint _lastTimeMs;
    int _lastX;
    int _lastY;

    public bool RegisterButtonDown(int buttonKey, uint timeMs, int x, int y, uint maxTimeMs, int maxWidthPx, int maxHeightPx)
    {
        if (_valid && _lastButtonKey == buttonKey)
        {
            uint elapsed = unchecked(timeMs - _lastTimeMs);
            int halfW = Math.Max(0, maxWidthPx / 2);
            int halfH = Math.Max(0, maxHeightPx / 2);
            if (elapsed <= maxTimeMs && Math.Abs(x - _lastX) <= halfW && Math.Abs(y - _lastY) <= halfH)
            {
                _valid = false;
                return true;
            }
        }

        _valid = true;
        _lastButtonKey = buttonKey;
        _lastTimeMs = timeMs;
        _lastX = x;
        _lastY = y;
        return false;
    }

    public void Reset() => _valid = false;
}
