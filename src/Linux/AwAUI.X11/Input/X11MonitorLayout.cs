using System;
using System.Collections.Generic;
using AwAUI.Platform;

namespace AwAUI.X11;

// 本目录（Input/）只含与 Xlib 无关的纯逻辑：由测试以源码链接方式在任何系统上编译运行，不能引用 Interop/ 中的 P/Invoke。

/// <summary>XRandR 查询得到的一台活动显示器（设备像素，根窗口坐标）。</summary>
internal readonly struct X11MonitorInfo
{
    public X11MonitorInfo(string name, ulong crtc, int x, int y, int width, int height, bool isPrimary)
    {
        Name = name ?? "";
        Crtc = crtc;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        IsPrimary = isPrimary;
    }

    /// <summary>输出名（例如 <c>eDP-1</c>、<c>HDMI-1</c>）。</summary>
    public string Name { get; }

    /// <summary>驱动该输出的 CRTC；镜像（克隆）的多个输出共享同一个 CRTC。</summary>
    public ulong Crtc { get; }

    public int X { get; }
    public int Y { get; }
    public int Width { get; }
    public int Height { get; }

    /// <summary>是否为 <c>XRRGetOutputPrimary</c> 返回的主输出。</summary>
    public bool IsPrimary { get; }
}

/// <summary>
/// XRandR 多显示器布局（design/59 §4.2）的纯逻辑：把 CRTC 已连接的输出列表换算成 <see cref="Screen"/>。
/// <list type="bullet">
/// <item>镜像输出（同一 CRTC）合并为一台显示器，名称取主输出或第一个输出；</item>
/// <item>EWMH 只有一个跨所有显示器的全局 <c>_NET_WORKAREA</c>，逐显示器工作区取它与显示器边界的交集（不相交时为整个边界）；</item>
/// <item>主显示器优先取 RandR 主输出，其次是包含根窗口原点的显示器，最后是第一台；</item>
/// <item>缩放沿用平台的全局缩放（Xft.dpi / AWAUI_SCALE），设备像素统一除以它得到逻辑坐标。</item>
/// </list>
/// </summary>
internal static class X11MonitorLayout
{
    /// <summary>
    /// 构造显示器列表；没有有效显示器时返回空列表（调用方退回 Xlib 单屏路径）。
    /// </summary>
    /// <param name="monitors">活动输出（宽高非正的项被忽略）。</param>
    /// <param name="workAreaPx">全局工作区（设备像素）；为空时工作区等于显示器边界。</param>
    /// <param name="scale">逻辑像素到设备像素的缩放。</param>
    /// <param name="primaryIndex">输出列表中主显示器的下标。</param>
    public static List<Screen> Build(IReadOnlyList<X11MonitorInfo> monitors, Rect workAreaPx, double scale, out int primaryIndex)
    {
        if (!(scale > 0) || double.IsInfinity(scale) || double.IsNaN(scale)) scale = 1;
        primaryIndex = -1;
        var result = new List<Screen>();
        if (monitors is null || monitors.Count == 0) return result;

        // 镜像合并：按 CRTC 去重，保持首次出现的顺序；组内主输出的名称优先
        var merged = new List<X11MonitorInfo>(monitors.Count);
        var byCrtc = new Dictionary<ulong, int>();
        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            if (m.Width <= 0 || m.Height <= 0) continue;
            if (m.Crtc != 0 && byCrtc.TryGetValue(m.Crtc, out int existing))
            {
                if (m.IsPrimary && !merged[existing].IsPrimary)
                    merged[existing] = new X11MonitorInfo(m.Name, m.Crtc, merged[existing].X, merged[existing].Y,
                        merged[existing].Width, merged[existing].Height, isPrimary: true);
                continue;
            }
            if (m.Crtc != 0) byCrtc[m.Crtc] = merged.Count;
            merged.Add(m);
        }
        if (merged.Count == 0) return result;

        int primary = merged.FindIndex(m => m.IsPrimary);
        if (primary < 0) primary = merged.FindIndex(m => m.X <= 0 && m.Y <= 0 && m.X + m.Width > 0 && m.Y + m.Height > 0);
        if (primary < 0) primary = 0;

        bool hasWorkArea = !workAreaPx.IsEmpty && workAreaPx.IsFinite;
        var workLogical = hasWorkArea
            ? new Rect((float)(workAreaPx.X / scale), (float)(workAreaPx.Y / scale),
                (float)(workAreaPx.Width / scale), (float)(workAreaPx.Height / scale))
            : Rect.Empty;

        for (int i = 0; i < merged.Count; i++)
        {
            var m = merged[i];
            var bounds = new Rect((float)(m.X / scale), (float)(m.Y / scale), (float)(m.Width / scale), (float)(m.Height / scale));
            var work = hasWorkArea ? X11WindowGeometry.ClampWorkArea(bounds, workLogical) : bounds;
            string name = string.IsNullOrEmpty(m.Name) ? "screen" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) : m.Name;
            result.Add(new Screen(name, bounds, work, scale, isPrimary: i == primary));
        }
        primaryIndex = primary;
        return result;
    }

    /// <summary>RandR 输出连接状态 <c>RR_Connected</c>（randr.h）。</summary>
    public const ushort RRConnected = 0;

    /// <summary>输出是否应列为显示器：已连接且挂在某个 CRTC 上（关闭的输出 crtc 为 0）。</summary>
    public static bool IsActiveOutput(ushort connection, ulong crtc) => connection == RRConnected && crtc != 0;
}
