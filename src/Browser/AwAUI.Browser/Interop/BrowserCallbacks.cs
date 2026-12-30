using System.Runtime.InteropServices.JavaScript;
using AwAUI.Browser.Accessibility;

namespace AwAUI.Browser.Interop;

/// <summary>
/// JS → C#：DOM 事件的入口（[JSExport]，JS 端经 getAssemblyExports("AwAUI.Browser") 取得）。
/// 每个方法按句柄找到窗口后交给它处理；句柄已失效（窗口关闭后仍在途的事件）时静默忽略。
/// 参数编码见 <see cref="DomProtocol"/>。
/// </summary>
internal static partial class BrowserCallbacks
{
    static BrowserWindow? Find(int handle) => BrowserPlatform.Current?.FindWindow(handle);

    [JSExport]
    internal static void OnFrame(int handle, double timeMs) => Find(handle)?.HandleAnimationFrame(timeMs);

    [JSExport]
    internal static void OnResize(int handle, double cssWidth, double cssHeight, double devicePixelRatio, double deviceWidth, double deviceHeight) =>
        Find(handle)?.HandleResize(cssWidth, cssHeight, devicePixelRatio, deviceWidth, deviceHeight);

    [JSExport]
    internal static void OnPointer(int handle, int kind, int device, int pointerId, double offsetX, double offsetY, double rectWidth,
        double rectHeight, int button, int buttons, double pressure, int modifiers, double timeMs) =>
        Find(handle)?.HandlePointer(new DomPointerSample(kind, device, pointerId, offsetX, offsetY, rectWidth, rectHeight,
            button, buttons, pressure, modifiers, timeMs));

    [JSExport]
    internal static void OnWheel(int handle, double offsetX, double offsetY, double rectWidth, double rectHeight, double deltaX,
        double deltaY, int deltaMode, double legacyWheelDeltaY, int buttons, int modifiers, double timeMs) =>
        Find(handle)?.HandleWheel(new DomWheelSample(offsetX, offsetY, rectWidth, rectHeight, deltaX, deltaY, deltaMode,
            legacyWheelDeltaY, buttons, modifiers, timeMs));

    [JSExport]
    internal static void OnGesture(int handle, int kind, int phase, double offsetX, double offsetY, double rectWidth,
        double rectHeight, double scale, double deltaScale, double rotation, double deltaRotation, int modifiers, double timeMs) =>
        Find(handle)?.HandleGesture(new DomGestureSample(kind, phase, offsetX, offsetY, rectWidth, rectHeight,
            scale, deltaScale, rotation, deltaRotation, modifiers, timeMs));

    /// <summary>返回 true 时 JS 端对该 keydown/keyup 调用 preventDefault。</summary>
    [JSExport]
    internal static bool OnKey(int handle, bool down, string code, string key, int keyCode, int modifiers, bool repeat,
        bool composing, double timeMs) =>
        Find(handle)?.HandleKey(down, code, key, keyCode, modifiers, repeat, composing, timeMs) ?? false;

    /// <summary>返回 true 时 JS 端对该 beforeinput 调用 preventDefault。</summary>
    [JSExport]
    internal static bool OnBeforeInput(int handle, string inputType, string? data, bool composing) =>
        Find(handle)?.HandleBeforeInput(inputType, data, composing) ?? false;

    /// <summary>不支持可取消 beforeinput 的浏览器的后备路径：代理文本框里出现的非组合文本。</summary>
    [JSExport]
    internal static void OnTextInput(int handle, string text) => Find(handle)?.HandleText(text);

    [JSExport]
    internal static void OnComposition(int handle, int kind, string? data, int selectionStart, int selectionEnd) =>
        Find(handle)?.HandleComposition(kind, data, selectionStart, selectionEnd);

    [JSExport]
    internal static void OnFocus(int handle, bool focused) => Find(handle)?.HandleFocus(focused);

    [JSExport]
    internal static void OnVisibility(int handle, bool visible) => Find(handle)?.HandleVisibility(visible);

    /// <summary>window 的 focus / blur（页面级激活，与代理文本框的焦点不同）。</summary>
    [JSExport]
    internal static void OnActivation(int handle, bool active) => Find(handle)?.HandleActivation(active);

    /// <summary>visibilitychange / pagehide / pageshow 的 AppLifecycle 数值（见 AppLifecycle）。</summary>
    [JSExport]
    internal static void OnLifecycle(int handle, int state) => Find(handle)?.HandleLifecycle(state);

    /// <summary>document 进入 / 退出全屏。</summary>
    [JSExport]
    internal static void OnFullscreen(int handle, bool fullscreen) => Find(handle)?.HandleFullscreen(fullscreen);

    /// <summary>显示器布局 / 缩放 / 方向变化（全局，不针对某个窗口）。</summary>
    [JSExport]
    internal static void OnScreensChanged() => BrowserPlatform.Current?.RefreshScreens();

    [JSExport]
    internal static void OnPaste(int handle, string text, string files) => Find(handle)?.HandlePaste(text, files);

    /// <summary>copy / cut 事件：返回要写入剪贴板的文本；null 表示不处理（不阻止浏览器默认行为）。</summary>
    [JSExport]
    internal static string? OnCopy(int handle, bool cut) => Find(handle)?.HandleCopy(cut);

    // ---------------------------------------------------------------- 拖放 / 系统偏好

    /// <summary>
    /// HTML5 拖放目标事件。种类见 <see cref="BrowserDragCodec"/>：0 进入、1 悬停、2 离开、3 放下。
    /// 进入 / 悬停只送格式列表；放下时送完整数据（文件已注册在 JS 文件表中，按 BrowserStorageCodec 编码）。
    /// 返回要设置的 <c>dataTransfer.dropEffect</c>（"none" 表示拒绝，JS 不调用 preventDefault）。
    /// </summary>
    [JSExport]
    internal static string OnDrag(int handle, int kind, double offsetX, double offsetY, string? effectAllowed, int modifiers,
        string? formats, string? text, string? html, string? uriList, string? custom, string? files) =>
        Find(handle)?.HandleDrag(kind, offsetX, offsetY, effectAllowed, modifiers, formats, text, html, uriList, custom, files) ?? "none";

    /// <summary>系统外观 / 减少动态效果偏好变化：0 = 深色外观，1 = 减少动态效果。</summary>
    [JSExport]
    internal static void OnPreference(int kind, bool value) => BrowserPlatform.Current?.Preferences.HandleChange(kind, value);

    /// <summary>强制颜色 / 对比度媒体查询变化：重新读取平台设置（<see cref="BrowserPlatform.Settings"/>）。</summary>
    [JSExport]
    internal static void OnPlatformSettingsChanged() => BrowserPlatform.Current?.BrowserSettings.Refresh();

    // ---------------------------------------------------------------- 影子 ARIA DOM

    static BrowserAccessibilityBridge? A11y(int handle) => Find(handle)?.Accessibility as BrowserAccessibilityBridge;

    /// <summary>DOM 侧发起动作（点击、键盘或 contenteditable 输入）；编号见 <see cref="BrowserAriaCodec"/>。</summary>
    [JSExport]
    internal static void OnA11yAction(int handle, string nodeId, int kind, string? value) =>
        A11y(handle)?.HandleAction(nodeId, kind, value);

    /// <summary>DOM 焦点移动到 ARIA 节点，转成框架的 Focus 动作。</summary>
    [JSExport]
    internal static void OnA11yFocus(int handle, string nodeId) => A11y(handle)?.HandleFocus(nodeId);

    [JSExport]
    internal static void OnNotificationActivated(string id) => BrowserPlatform.Current?.NotificationsService.HandleActivated(id);

    [JSExport]
    internal static void OnNotificationClosed(string id) => BrowserPlatform.Current?.NotificationsService.HandleClosed(id);

    [JSExport]
    internal static void OnHistoryLocationChanged(string location) =>
        BrowserPlatform.Current?.LocationHistoryServiceInstance.HandleExternalLocationChanged(location);

    /// <summary>原生子视图槽位（iframe / video 的裁剪容器）内的焦点进出，见 <see cref="BrowserNativeViewHostManager"/>。</summary>
    [JSExport]
    internal static void OnNativeViewFocus(int handle, int slotId, bool focused) => Find(handle)?.HandleNativeViewFocus(slotId, focused);

    [JSExport]
    internal static void Drain() => BrowserPlatform.Current?.DrainDispatcher();
}
