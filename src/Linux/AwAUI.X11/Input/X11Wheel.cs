using AwAUI.Platform;

namespace AwAUI.X11;

// 本目录（Input/）只含与 Xlib 无关的纯逻辑：由测试以源码链接方式在任何系统上编译运行（含 net48）。

/// <summary>
/// 核心协议的滚轮：按钮 4 / 5 / 6 / 7 = 向上 / 向下 / 向左 / 向右一格（只有按下有意义）。X11 没有统一的「每格行数」系统设置，
/// 按 <see cref="WheelDeltas.DefaultLinesPerNotch"/> 行换算（每格 100 逻辑像素，与 Win32 默认一致）。
/// <para>
/// XInput2 可用时，触控板与高分辨率滚轮的 XIScrollClass valuator 由 X11Window 的 XI2 路径换算成精确像素增量；
/// 这里的核心按钮路径仍是普通鼠标滚轮与 XI2 不可用时的后备。
/// </summary>
internal static class X11Wheel
{
    /// <summary>按钮号 → 滚动增量（逻辑像素；框架约定：dy &gt; 0 向上，dx &gt; 0 向左）。不是滚轮按钮时返回 false。</summary>
    public static bool TryGetDelta(uint button, int linesPerNotch, out float dx, out float dy)
    {
        dx = dy = 0;
        float step = WheelDeltas.NotchesToPixels(1, linesPerNotch);
        switch (button)
        {
            case 4: dy = step; return true;
            case 5: dy = -step; return true;
            case 6: dx = step; return true;
            case 7: dx = -step; return true;
            default: return false;
        }
    }

    /// <summary>是否为滚轮按钮（4–7）。</summary>
    public static bool IsWheelButton(uint button) => button >= 4 && button <= 7;
}
