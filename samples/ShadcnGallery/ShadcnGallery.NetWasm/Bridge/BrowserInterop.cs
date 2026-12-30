using System;
using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;
using ShadcnGallery.NetWasm.Bridge;

namespace AwAUI.Browser.Interop;

/// <summary>
/// NetWasm 适配版 <c>BrowserInterop</c>：签名与 <c>AwAUI.Browser.Interop.BrowserInterop</c> 完全一致，
/// 模块通过 <c>NetWasmJavaScriptModule</c> 静态绑定到 <c>wwwroot/netwasm-browser.mjs</c>。
/// </summary>
internal static partial class BrowserInterop
{
    public const string ModuleName = "AwAUI.Browser";
    public const string DefaultModuleUrl = "";

    [JSImport("init", ModuleName)]
    public static partial Task Init();

    [JSImport("getLocationSearch", ModuleName)]
    public static partial string GetLocationSearch();

    [JSImport("attachCanvas", ModuleName)]
    public static partial double[]? AttachCanvas(int handle, string canvasId, bool transparent, int flags);

    [JSImport("createCanvas", ModuleName)]
    public static partial string CreateCanvas(double cssWidth, double cssHeight);

    [JSImport("detach", ModuleName)]
    public static partial void Detach(int handle, bool removeCanvas);

    [JSImport("requestFrame", ModuleName)]
    public static partial void RequestFrame(int handle);

    [JSImport("cancelFrame", ModuleName)]
    public static partial void CancelFrame(int handle);

    [JSImport("present", ModuleName)]
    private static partial double PresentRaw(int handle, int address, int width, int height);

    public static double Present(int handle, int address, int width, int height)
    {
        NetWasmHeap.EnsureSynced();
        return PresentRaw(handle, address, width, height);
    }

    [JSImport("ensure2DContext", ModuleName)]
    public static partial bool Ensure2DContext(int handle, bool transparent);

    [JSImport("setCursor", ModuleName)]
    public static partial void SetCursor(int handle, string css);

    [JSImport("setTitle", ModuleName)]
    public static partial void SetTitle(string title);

    [JSImport("focus", ModuleName)]
    public static partial void Focus(int handle);

    [JSImport("setTextInputEnabled", ModuleName)]
    public static partial void SetTextInputEnabled(int handle, bool enabled);

    [JSImport("setTextInputRect", ModuleName)]
    public static partial void SetTextInputRect(int handle, double x, double y, double width, double height);

    [JSImport("resetComposition", ModuleName)]
    public static partial void ResetComposition(int handle);

    [JSImport("clipboardReadText", ModuleName)]
    public static partial Task<string?> ClipboardReadText();

    [JSImport("clipboardWriteText", ModuleName)]
    public static partial Task<bool> ClipboardWriteText(string text);

    [JSImport("clipboardReadHtml", ModuleName)]
    public static partial Task<string?> ClipboardReadHtml();

    [JSImport("clipboardWriteHtml", ModuleName)]
    public static partial Task<bool> ClipboardWriteHtml(string html);

    [JSImport("clipboardReadImageInfo", ModuleName)]
    public static partial Task<string?> ClipboardReadImageInfo();

    [JSImport("clipboardTakeImage", ModuleName)]
    private static partial bool ClipboardTakeImageRaw(int id, int address, int length);

    public static bool ClipboardTakeImage(int id, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return ClipboardTakeImageRaw(id, address, length);
    }

    [JSImport("clipboardDiscardImage", ModuleName)]
    public static partial void ClipboardDiscardImage(int id);

    [JSImport("clipboardStageImage", ModuleName)]
    private static partial int ClipboardStageImageRaw(int width, int height, int address, int length);

    public static int ClipboardStageImage(int width, int height, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return ClipboardStageImageRaw(width, height, address, length);
    }

    [JSImport("clipboardWriteStagedImage", ModuleName)]
    public static partial Task<bool> ClipboardWriteStagedImage(int id);

    [JSImport("hasFocus", ModuleName)]
    public static partial bool HasFocus();

    [JSImport("isFullscreen", ModuleName)]
    public static partial bool IsFullscreen();

    [JSImport("requestFullscreen", ModuleName)]
    public static partial Task<bool> RequestFullscreen(int handle);

    [JSImport("exitFullscreen", ModuleName)]
    public static partial Task<bool> ExitFullscreen();

    [JSImport("activateWindow", ModuleName)]
    public static partial void ActivateWindow(int handle);

    [JSImport("applyWindowOptions", ModuleName)]
    public static partial void ApplyWindowOptions(int handle, int startupLocation, bool hasPosition, double x, double y,
        bool fullscreen, double minWidth, double minHeight, double maxWidth, double maxHeight);

    [JSImport("safeArea", ModuleName)]
    public static partial double[]? SafeArea(int handle);

    [JSImport("screensInfo", ModuleName)]
    public static partial string? ScreensInfo();

    [JSImport("watchScreens", ModuleName)]
    public static partial void WatchScreens();

    [JSImport("launcherOpen", ModuleName)]
    public static partial bool LauncherOpen(string url);

    [JSImport("storageOpenFiles", ModuleName)]
    public static partial Task<string?> StorageOpenFiles(string? accept, bool multiple);

    [JSImport("storageSaveFile", ModuleName)]
    public static partial Task<string?> StorageSaveFile(string suggestedName);

    [JSImport("storageFolderChildren", ModuleName)]
    public static partial Task<string> StorageFolderChildren(int handle);

    [JSImport("storageFileSize", ModuleName)]
    public static partial Task<double> StorageFileSize(int handle);

    [JSImport("storageReadFileInto", ModuleName)]
    private static partial Task<bool> StorageReadFileIntoRaw(int handle, int address, int length);

    public static Task<bool> StorageReadFileInto(int handle, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return StorageReadFileIntoRaw(handle, address, length);
    }

    [JSImport("storageFinishWrite", ModuleName)]
    private static partial Task<bool> StorageFinishWriteRaw(int handle, int address, int length);

    public static Task<bool> StorageFinishWrite(int handle, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return StorageFinishWriteRaw(handle, address, length);
    }

    [JSImport("a11yAttach", ModuleName)]
    public static partial bool A11yAttach(int handle);

    [JSImport("a11yUpdate", ModuleName)]
    public static partial bool A11yUpdate(int handle, string json);

    [JSImport("a11yDetach", ModuleName)]
    public static partial void A11yDetach(int handle);

    [JSImport("preferencesInit", ModuleName)]
    public static partial double[]? PreferencesInit();

    [JSImport("platformSettingsInit", ModuleName)]
    public static partial string? PlatformSettingsInit();

    [JSImport("platformSettingsRead", ModuleName)]
    public static partial string? PlatformSettingsRead();

    [JSImport("scheduleDrain", ModuleName)]
    public static partial void ScheduleDrain();

    [JSImport("now", ModuleName)]
    public static partial double Now();

    [JSImport("notificationGetPermission", ModuleName)]
    public static partial string NotificationGetPermission();

    [JSImport("notificationRequestPermission", ModuleName)]
    public static partial Task<string> NotificationRequestPermission();

    [JSImport("notificationShow", ModuleName)]
    private static partial bool NotificationShowRaw(string id, string title, string body, bool silent,
        int iconWidth, int iconHeight, int iconAddress, int iconLength);

    public static bool NotificationShow(string id, string title, string body, bool silent,
        int iconWidth, int iconHeight, int iconAddress, int iconLength)
    {
        NetWasmHeap.EnsureSynced();
        return NotificationShowRaw(id, title, body, silent, iconWidth, iconHeight, iconAddress, iconLength);
    }

    [JSImport("notificationClose", ModuleName)]
    public static partial void NotificationClose(string id);

    [JSImport("notificationClearAll", ModuleName)]
    public static partial void NotificationClearAll();

    // ---------------------------------------------------------------- Browser History / Location API

    [JSImport("historyInit", ModuleName)]
    public static partial void HistoryInit();

    [JSImport("historyGetLocation", ModuleName)]
    public static partial string? HistoryGetLocation();

    [JSImport("historyPush", ModuleName)]
    public static partial void HistoryPush(string location);

    [JSImport("historyReplace", ModuleName)]
    public static partial void HistoryReplace(string location);

    [JSImport("historyGo", ModuleName)]
    public static partial void HistoryGo(int delta);

    // ---------------------------------------------------------------- 窗口主题 / PWA 标题栏定制（design/58，D99）

    [JSImport("setColorScheme", ModuleName)]
    public static partial void SetColorScheme(string scheme);

    [JSImport("setThemeColor", ModuleName)]
    public static partial void SetThemeColor(string? cssColor);

    [JSImport("windowControlsOverlay", ModuleName)]
    public static partial double[]? WindowControlsOverlay();

    [JSImport("showAlert", ModuleName)]
    public static partial bool ShowAlert(string title, string? message);

    /// <summary>1 = 确认，0 = 取消，-1 = 页面不支持 / 被浏览器阻止。</summary>
    [JSImport("showConfirm", ModuleName)]
    public static partial int ShowConfirm(string title, string? message);

    [JSImport("canShare", ModuleName)]
    public static partial bool CanShare();

    /// <summary>Web Share API：1 = 已分享，0 = 用户取消，-1 = 不支持 / 被拒绝。</summary>
    [JSImport("share", ModuleName)]
    public static partial Task<int> Share(string? title, string? text, string? url);
}
