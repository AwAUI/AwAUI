using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>
/// NativeAOT C ABI 导出函数：接收 HarmonyOS PC / 2-in-1 原生菜单栏与系统托盘图标的点击回调。
/// </summary>
public static class OhosMenuAndTrayExports
{
    /// <summary>由 ArkTS / NAPI 壳层在用户点击指定窗口菜单项时调用；已派发返回 1，否则返回 0。</summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_menu_item_clicked", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte MenuItemClicked(int windowId, int itemId)
    {
        var window = OhosNativeHost.CurrentPlatform?.FindWindow(windowId);
        if (window is null) return 0;
        var menuBar = window.ExistingMenuBar;
        if (menuBar is null) return 0;
        return menuBar.InvokeItem(itemId) ? (byte)1 : (byte)0;
    }

    /// <summary>由 ArkTS / NAPI 壳层在用户左键点击系统托盘图标时调用；已派发返回 1，否则返回 0。</summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_tray_clicked", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte TrayClicked(int trayId)
    {
        var tray = OhosNativeHost.CurrentPlatform?.TrayIconProvider.FindTrayIcon(trayId);
        if (tray is null) return 0;
        return tray.InvokeClick() ? (byte)1 : (byte)0;
    }

    /// <summary>由 ArkTS / NAPI 壳层在用户点击系统托盘上下文菜单项时调用；已派发返回 1，否则返回 0。</summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_tray_menu_item_clicked", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte TrayMenuItemClicked(int trayId, int itemId)
    {
        var tray = OhosNativeHost.CurrentPlatform?.TrayIconProvider.FindTrayIcon(trayId);
        if (tray is null) return 0;
        return tray.InvokeMenuItem(itemId) ? (byte)1 : (byte)0;
    }
}
