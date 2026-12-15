using System;

namespace AwAUI.Platform;

/// <summary>
/// 平台原生窗口句柄描述符（例如 Win32 <c>HWND</c>、X11 <c>XID</c> + <c>Display*</c>、macOS <c>NSWindow</c>、
/// Wayland <c>wl_surface</c> + <c>wl_display</c>）。用于系统互操作（平板键盘查询、原生渲染/视频嵌入、COM/Win32 扩展等）。
/// </summary>
public readonly record struct PlatformHandle(IntPtr Handle, string HandleDescriptor, IntPtr DisplayHandle = default)
{
    /// <summary>句柄是否有效（非零）。</summary>
    public bool IsValid => Handle != IntPtr.Zero;
}
