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

/// <summary>
/// NativeAOT C ABI 导出函数：接收 ArkTS <c>@ohos.notificationManager</c> 授权结果与通知点击 / 删除回调。
/// </summary>
public static class OhosNotificationExports
{
    /// <summary>
    /// 授权查询 / 请求结果回传。<paramref name="status"/>：0 Unsupported、1 NotDetermined、2 Denied、3 Granted。
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_notification_permission_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte PermissionResult(int requestId, int status) =>
        OhosNotificationPermissionRequests.Complete(requestId, MapPermission(status)) ? (byte)1 : (byte)0;

    /// <summary>用户点击通知主体（actionId 为空）或操作按钮；字符串均为 UTF-8，可为空指针。</summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_notification_activated", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte Activated(
        int nativeId,
        System.IntPtr notificationIdUtf8, int notificationIdLen,
        System.IntPtr actionIdUtf8, int actionIdLen,
        System.IntPtr payloadUtf8, int payloadLen)
    {
        var service = OhosNativeHost.CurrentPlatform?.NotificationService;
        if (service is null) return 0;
        service.HandleActivated(
            nativeId,
            ReadUtf8(notificationIdUtf8, notificationIdLen),
            ReadUtf8(actionIdUtf8, actionIdLen),
            ReadUtf8(payloadUtf8, payloadLen));
        return 1;
    }

    /// <summary>通知被删除。<paramref name="reason"/>：0 Unknown、1 User、2 Expired、3 Programmatic。</summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_notification_dismissed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte Dismissed(int nativeId, int reason)
    {
        var service = OhosNativeHost.CurrentPlatform?.NotificationService;
        if (service is null) return 0;
        service.HandleDismissed(nativeId, reason is >= 0 and <= 3 ? (AwAUI.Platform.NotificationDismissReason)reason : AwAUI.Platform.NotificationDismissReason.Unknown);
        return 1;
    }

    internal static AwAUI.Platform.NotificationPermission MapPermission(int status) => status switch
    {
        1 => AwAUI.Platform.NotificationPermission.NotDetermined,
        2 => AwAUI.Platform.NotificationPermission.Denied,
        3 => AwAUI.Platform.NotificationPermission.Granted,
        _ => AwAUI.Platform.NotificationPermission.Unsupported,
    };

    static string? ReadUtf8(System.IntPtr ptr, int len) =>
        ptr == System.IntPtr.Zero || len <= 0 ? null : Marshal.PtrToStringUTF8(ptr, len);
}
