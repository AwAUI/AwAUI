using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>
/// NativeAOT C ABI 宿主注册表与导出函数：
/// 允许鸿蒙 ArkTS / C++ NAPI 壳层（<c>awaui_ohos_napi.cpp</c>）直接通过纯 C 函数指针
/// 将 <c>XComponent</c> 表面、触摸/键鼠、VSync、IME、安全区、生命周期与返回事件推送到 C# 引擎。
/// </summary>
public static class OhosNativeHost
{
    static readonly object s_gate = new();
    static OhosPlatform? s_platform;

    /// <summary>绑定当前进程活跃的 <see cref="OhosPlatform"/> 实例。</summary>
    public static void Attach(OhosPlatform platform)
    {
        if (platform is null) throw new ArgumentNullException(nameof(platform));
        lock (s_gate) s_platform = platform;
    }

    /// <summary>解绑当前活跃平台实例。</summary>
    public static void Detach(OhosPlatform platform)
    {
        lock (s_gate)
        {
            if (ReferenceEquals(s_platform, platform)) s_platform = null;
        }
    }

    internal static OhosPlatform? CurrentPlatform
    {
        get { lock (s_gate) return s_platform; }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_surface_created", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SurfaceCreated(IntPtr ohNativeWindow, int pixelWidth, int pixelHeight, double density) =>
        CurrentPlatform?.CurrentWindow?.NotifySurfaceCreated(ohNativeWindow, pixelWidth, pixelHeight, density);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_surface_changed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SurfaceChanged(int pixelWidth, int pixelHeight, double density) =>
        CurrentPlatform?.CurrentWindow?.NotifySurfaceChanged(pixelWidth, pixelHeight, density);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_surface_destroyed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SurfaceDestroyed() =>
        CurrentPlatform?.CurrentWindow?.NotifySurfaceDestroyed();

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_vsync", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void VSync(long timestampNanoseconds) =>
        CurrentPlatform?.CurrentWindow?.NotifyVSync(timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_drain_dispatcher", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int DrainDispatcher() =>
        CurrentPlatform?.DrainDispatcher() ?? 0;

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_touch", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void Touch(
        int type,
        int tool,
        long pointerId,
        float physicalX,
        float physicalY,
        float pressure,
        long timestampNanoseconds,
        byte isPredicted) =>
        CurrentPlatform?.CurrentWindow?.NotifyTouch(
            (OhosTouchEventType)type,
            (OhosTouchSourceTool)tool,
            pointerId,
            physicalX,
            physicalY,
            pressure,
            timestampNanoseconds,
            isPredicted != 0);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_mouse", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void Mouse(
        int action,
        int changedButton,
        int pressedButtons,
        float physicalX,
        float physicalY,
        int modifiers,
        long timestampNanoseconds) =>
        CurrentPlatform?.CurrentWindow?.NotifyMouse(
            (OhosMouseEventAction)action,
            (OhosMouseEventButton)changedButton,
            (OhosMouseEventButton)pressedButtons,
            physicalX,
            physicalY,
            (OhosKeyModifierFlags)modifiers,
            timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_wheel", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void Wheel(
        float physicalX,
        float physicalY,
        float deltaX,
        float deltaY,
        byte precise,
        int phase,
        int momentumPhase,
        int pressedButtons,
        int modifiers,
        long timestampNanoseconds) =>
        CurrentPlatform?.CurrentWindow?.NotifyWheel(
            physicalX,
            physicalY,
            deltaX,
            deltaY,
            precise != 0,
            (ScrollPhase)phase,
            (ScrollPhase)momentumPhase,
            (OhosMouseEventButton)pressedButtons,
            (OhosKeyModifierFlags)modifiers,
            timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_gesture", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void Gesture(
        int kind,
        int phase,
        float physicalX,
        float physicalY,
        float scale,
        float deltaScale,
        float rotationDegrees,
        float deltaRotationDegrees,
        float deltaX,
        float deltaY,
        byte fingerCount,
        int modifiers,
        long timestampNanoseconds) =>
        CurrentPlatform?.CurrentWindow?.NotifyGesture(
            (RawGestureKind)kind,
            (RawGesturePhase)phase,
            physicalX,
            physicalY,
            scale,
            deltaScale,
            rotationDegrees,
            deltaRotationDegrees,
            deltaX,
            deltaY,
            fingerCount,
            (OhosKeyModifierFlags)modifiers,
            timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_key", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte Key(
        int action,
        int keyCode,
        int modifiers,
        byte isRepeat,
        long timestampNanoseconds) =>
        (CurrentPlatform?.CurrentWindow?.NotifyKey(
            (OhosKeyAction)action,
            keyCode,
            (OhosKeyModifierFlags)modifiers,
            isRepeat != 0,
            timestampNanoseconds) ?? false) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_safe_area", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void SafeArea(double leftPx, double topPx, double rightPx, double bottomPx, double keyboardHeightPx) =>
        CurrentPlatform?.CurrentWindow?.NotifySafeAreaChanged(leftPx, topPx, rightPx, bottomPx, keyboardHeightPx);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_lifecycle", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void Lifecycle(int state) =>
        CurrentPlatform?.CurrentWindow?.NotifyLifecycle((AppLifecycle)state);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_memory_pressure", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void MemoryPressure(int level) =>
        CurrentPlatform?.CurrentWindow?.NotifyMemoryPressure((OhosMemoryLevel)level);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_back_pressed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte BackPressed() =>
        (CurrentPlatform?.HandleBackPressed() ?? false) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_commit", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeCommit(IntPtr utf8Ptr, int byteLength, int newCursorPosition)
    {
        try
        {
            var ime = CurrentPlatform?.CurrentWindow?.OhosTextInput;
            if (ime is null || utf8Ptr == IntPtr.Zero || byteLength < 0) return 0;
            string text = Marshal.PtrToStringUTF8(utf8Ptr, byteLength);
            return ime.CommitText(text, newCursorPosition) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_composing", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeComposing(IntPtr utf8Ptr, int byteLength, int newCursorPosition)
    {
        try
        {
            var ime = CurrentPlatform?.CurrentWindow?.OhosTextInput;
            if (ime is null || utf8Ptr == IntPtr.Zero || byteLength < 0) return 0;
            string text = Marshal.PtrToStringUTF8(utf8Ptr, byteLength);
            return ime.SetComposingText(text, newCursorPosition) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_delete_backward", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeDeleteBackward()
    {
        try
        {
            return (CurrentPlatform?.CurrentWindow?.OhosTextInput.DeleteBackward() ?? false) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_mouse_hover", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void MouseHover(byte isHover, float physicalX, float physicalY, long timestampNanoseconds) =>
        CurrentPlatform?.CurrentWindow?.NotifyMouseHover(isHover != 0, physicalX, physicalY, timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_key_ex", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte KeyEx(
        int action,
        int keyCode,
        int modifiers,
        byte capsLock,
        byte isRepeat,
        long timestampNanoseconds) =>
        (CurrentPlatform?.CurrentWindow?.NotifyKey(
            (OhosKeyAction)action,
            keyCode,
            (OhosKeyModifierFlags)modifiers,
            isRepeat != 0,
            timestampNanoseconds,
            logicalKey: null,
            capsLock: capsLock != 0) ?? false) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_delete_forward", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeDeleteForward()
    {
        try
        {
            return (CurrentPlatform?.CurrentWindow?.OhosTextInput.DeleteForward() ?? false) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_finish_composing", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeFinishComposing()
    {
        try
        {
            return (CurrentPlatform?.CurrentWindow?.OhosTextInput.FinishComposingText() ?? false) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_editor_action", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeEditorAction(int action)
    {
        try
        {
            return (CurrentPlatform?.CurrentWindow?.OhosTextInput.PerformEditorAction((OhosEnterKeyType)action) ?? false) ? (byte)1 : (byte)0;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_ime_text_menu_action", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte ImeTextMenuAction(int action)
    {
        try
        {
            var ime = CurrentPlatform?.CurrentWindow?.OhosTextInput;
            if (ime is null) return 0;
            var menuAction = (OhosTextMenuAction)action;
            if (menuAction is < OhosTextMenuAction.Cut or > OhosTextMenuAction.SelectAll)
                return 0;

            Task<bool> task = ime.PerformContextMenuActionAsync(menuAction);
            if (task.IsCompletedSuccessfully)
                return task.Result ? (byte)1 : (byte)0;
            if (task.IsFaulted || task.IsCanceled)
                return 0;

            _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return 1;
        }
        catch
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_config_changed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void ConfigChanged(byte prefersDark, double fontScale, byte prefersReducedMotion, byte highContrast)
    {
        double? normalizedFontScale = fontScale > 0 && !double.IsNaN(fontScale) && !double.IsInfinity(fontScale)
            ? fontScale
            : null;
        CurrentPlatform?.NotifyConfigurationChanged(
            prefersDark: prefersDark != 0,
            fontScale: normalizedFontScale,
            prefersReducedMotion: prefersReducedMotion != 0,
            highContrast: highContrast != 0);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_device_type", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void DeviceType(int deviceType) =>
        CurrentPlatform?.NotifyDeviceTypeChanged((OhosDeviceType)deviceType);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_window_state", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WindowStateChanged(int state) =>
        CurrentPlatform?.CurrentWindow?.NotifyWindowStateChanged((WindowState)state);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_window_activated", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WindowActivated(byte activated) =>
        CurrentPlatform?.CurrentWindow?.NotifyActivated(activated != 0);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_focus_changed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void FocusChanged(byte focused) =>
        CurrentPlatform?.CurrentWindow?.NotifyFocusChanged(focused != 0);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_close_requested", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte CloseRequested() =>
        (CurrentPlatform?.CurrentWindow?.NotifyCloseRequested() ?? false) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_activation_uri", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void ActivationUri(IntPtr utf8Ptr, int byteLength)
    {
        var platform = CurrentPlatform;
        if (platform is null || utf8Ptr == IntPtr.Zero || byteLength <= 0) return;
        string uri = Marshal.PtrToStringUTF8(utf8Ptr, byteLength);
        platform.NotifyWantUri(uri);
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_title_button_rect", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void TitleButtonRect(double leftPx, double topPx, double widthPx, double heightPx) =>
        CurrentPlatform?.CurrentWindow?.NotifyTitleButtonRectChanged(leftPx, topPx, widthPx, heightPx);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_accessibility_hit_test", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static int AccessibilityHitTest(float physicalX, float physicalY)
    {
        var window = CurrentPlatform?.CurrentWindow;
        if (window is null) return -1;
        var a11y = window.OhosAccessibility;
        if (a11y.Snapshot is null && a11y.SnapshotFactory is null) return -1;
        var pos = OhosInputMapping.PixelsToDip(physicalX, physicalY, window.RenderScale);
        long elementId = a11y.HitTestElementId(pos.X, pos.Y);
        return elementId >= 0 && elementId <= int.MaxValue ? (int)elementId : -1;
    }

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_accessibility_perform_action", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte AccessibilityPerformAction(int nodeId, int action)
    {
        var window = CurrentPlatform?.CurrentWindow;
        if (window is null || nodeId < 0) return 0;
        var actionKind = (AccessibilityActionKind)action;
        if (actionKind is < AccessibilityActionKind.Invoke or > AccessibilityActionKind.Collapse)
            return 0;
        return window.OhosAccessibility.PerformAction(nodeId, actionKind) ? (byte)1 : (byte)0;
    }

    // ---- Multi-Window (SubWindow + Multi-XComponent) per-window routing exports ----

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_surface_created", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinSurfaceCreated(int windowId, IntPtr ohNativeWindow, int pixelWidth, int pixelHeight, double density) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifySurfaceCreated(ohNativeWindow, pixelWidth, pixelHeight, density);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_surface_changed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinSurfaceChanged(int windowId, int pixelWidth, int pixelHeight, double density) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifySurfaceChanged(pixelWidth, pixelHeight, density);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_surface_destroyed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinSurfaceDestroyed(int windowId) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifySurfaceDestroyed();

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_vsync", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinVSync(int windowId, long timestampNanoseconds) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyVSync(timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_touch", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinTouch(
        int windowId,
        int type,
        int tool,
        long pointerId,
        float physicalX,
        float physicalY,
        float pressure,
        long timestampNanoseconds,
        byte isPredicted) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyTouch(
            (OhosTouchEventType)type,
            (OhosTouchSourceTool)tool,
            pointerId,
            physicalX,
            physicalY,
            pressure,
            timestampNanoseconds,
            isPredicted != 0);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_mouse", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinMouse(
        int windowId,
        int action,
        int changedButton,
        int pressedButtons,
        float physicalX,
        float physicalY,
        int modifiers,
        long timestampNanoseconds) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyMouse(
            (OhosMouseEventAction)action,
            (OhosMouseEventButton)changedButton,
            (OhosMouseEventButton)pressedButtons,
            physicalX,
            physicalY,
            (OhosKeyModifierFlags)modifiers,
            timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_mouse_hover", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinMouseHover(
        int windowId,
        byte isHover,
        float physicalX,
        float physicalY,
        long timestampNanoseconds) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyMouseHover(isHover != 0, physicalX, physicalY, timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_wheel", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinWheel(
        int windowId,
        float physicalX,
        float physicalY,
        float deltaX,
        float deltaY,
        byte precise,
        int phase,
        int momentumPhase,
        int pressedButtons,
        int modifiers,
        long timestampNanoseconds) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyWheel(
            physicalX,
            physicalY,
            deltaX,
            deltaY,
            precise != 0,
            (ScrollPhase)phase,
            (ScrollPhase)momentumPhase,
            (OhosMouseEventButton)pressedButtons,
            (OhosKeyModifierFlags)modifiers,
            timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_gesture", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinGesture(
        int windowId,
        int kind,
        int phase,
        float physicalX,
        float physicalY,
        float scale,
        float deltaScale,
        float rotationDegrees,
        float deltaRotationDegrees,
        float deltaX,
        float deltaY,
        byte fingerCount,
        int modifiers,
        long timestampNanoseconds) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyGesture(
            (RawGestureKind)kind,
            (RawGesturePhase)phase,
            physicalX,
            physicalY,
            scale,
            deltaScale,
            rotationDegrees,
            deltaRotationDegrees,
            deltaX,
            deltaY,
            fingerCount,
            (OhosKeyModifierFlags)modifiers,
            timestampNanoseconds);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_key_ex", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte WinKeyEx(
        int windowId,
        int action,
        int keyCode,
        int modifiers,
        byte capsLock,
        byte isRepeat,
        long timestampNanoseconds) =>
        (CurrentPlatform?.FindWindow(windowId)?.NotifyKey(
            (OhosKeyAction)action,
            keyCode,
            (OhosKeyModifierFlags)modifiers,
            isRepeat != 0,
            timestampNanoseconds,
            logicalKey: null,
            capsLock: capsLock != 0) ?? false) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_activated", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinActivated(int windowId, byte activated) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyActivated(activated != 0);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_focus_changed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinFocusChanged(int windowId, byte focused) =>
        CurrentPlatform?.FindWindow(windowId)?.NotifyFocusChanged(focused != 0);

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_close_requested", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static byte WinCloseRequested(int windowId) =>
        (CurrentPlatform?.FindWindow(windowId)?.NotifyCloseRequested() ?? false) ? (byte)1 : (byte)0;

    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_win_closed", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void WinClosed(int windowId) =>
        CurrentPlatform?.FindWindow(windowId)?.Close();
}
