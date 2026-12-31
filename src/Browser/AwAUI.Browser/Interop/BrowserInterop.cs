using System.Runtime.InteropServices.JavaScript;
using System.Threading.Tasks;

namespace AwAUI.Browser.Interop;

/// <summary>
/// C# → JS：wwwroot/awaui-browser.js 导出的函数。全部用编译期生成的 [JSImport] 封送代码，无反射。
/// 参数只用数字、布尔与字符串；每个窗口由一个整数句柄标识，JS 端用 Map 保存它的 DOM 状态。
/// </summary>
internal static partial class BrowserInterop
{
    public const string ModuleName = "AwAUI.Browser";

    /// <summary>静态 Web 资产的默认位置。JSHost.ImportAsync 的相对 URL 以 _framework/dotnet.runtime.js 为基准解析。</summary>
    public const string DefaultModuleUrl = "../_content/AwAUI.Browser/awaui-browser.js";

    /// <summary>取得运行时与本程序集的 [JSExport] 表，建立调度通道。</summary>
    [JSImport("init", ModuleName)]
    public static partial Task Init();

    /// <summary>读取当前页面 <c>location.search</c>（不依赖 <c>JSHost.GlobalThis</c>，兼容 Mono 与 NetWasm）。</summary>
    [JSImport("getLocationSearch", ModuleName)]
    public static partial string GetLocationSearch();

    /// <summary>读取当前页面 <c>location.href</c>（不依赖 <c>JSHost.GlobalThis</c>，兼容 Mono 与 NetWasm）。</summary>
    [JSImport("getLocationHref", ModuleName)]
    public static partial string GetLocationHref();

    /// <summary>
    /// 把句柄绑定到 id 为 <paramref name="canvasId"/> 的 &lt;canvas&gt;，挂上事件监听、ResizeObserver、代理文本框。
    /// 返回 [CSS 宽, CSS 高, devicePixelRatio, 设备像素宽, 设备像素高]；找不到 canvas 时返回 null。
    /// </summary>
    [JSImport("attachCanvas", ModuleName)]
#if !NETWASM && !AWAUI_NETWASM
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
#endif
    public static partial double[]? AttachCanvas(int handle, string canvasId, bool transparent, int flags);

    /// <summary>在 body 末尾创建一个给定 CSS 尺寸的 canvas，返回它的 id。</summary>
    [JSImport("createCanvas", ModuleName)]
    public static partial string CreateCanvas(double cssWidth, double cssHeight);

    [JSImport("detach", ModuleName)]
    public static partial void Detach(int handle, bool removeCanvas);

    [JSImport("requestFrame", ModuleName)]
    public static partial void RequestFrame(int handle);

    [JSImport("cancelFrame", ModuleName)]
    public static partial void CancelFrame(int handle);

    /// <summary>
    /// 把 WASM 线性内存中 <paramref name="address"/> 处的 RGBA 帧缓冲呈现到 canvas（putImageData，必要时先调整 canvas 尺寸）。
    /// JS 端直接在 HEAPU8 上建视图，跨边界不复制；返回呈现耗时（毫秒）。
    /// </summary>
#if NETWASM || AWAUI_NETWASM
    [JSImport("present", ModuleName)]
    private static partial double PresentRaw(int handle, int address, int width, int height);

    public static double Present(int handle, int address, int width, int height)
    {
        NetWasmHeap.EnsureSynced();
        return PresentRaw(handle, address, width, height);
    }
#else
    [JSImport("present", ModuleName)]
    public static partial double Present(int handle, int address, int width, int height);
#endif

    /// <summary>
    /// WebGL opt-in 窗口的软件回退：为 canvas 获取 2D 上下文（attachCanvas 在 WebGL 模式下跳过了它）。
    /// 已有 WebGL 上下文时浏览器返回 null，此时返回 false（不能再用软件呈现）。
    /// </summary>
    [JSImport("ensure2DContext", ModuleName)]
    public static partial bool Ensure2DContext(int handle, bool transparent);

    [JSImport("setCursor", ModuleName)]
    public static partial void SetCursor(int handle, string css);

    [JSImport("setTitle", ModuleName)]
    public static partial void SetTitle(string title);

    /// <summary>让代理文本框获得焦点（键盘与输入法事件都从它进入）。</summary>
    [JSImport("focus", ModuleName)]
    public static partial void Focus(int handle);

    /// <summary>移动端软键盘：通过 inputmode 切换 "text" / "none"。</summary>
    [JSImport("setTextInputEnabled", ModuleName)]
    public static partial void SetTextInputEnabled(int handle, bool enabled);

    /// <summary>把代理文本框移到光标处（逻辑坐标），让候选窗跟随光标。</summary>
    [JSImport("setTextInputRect", ModuleName)]
    public static partial void SetTextInputRect(int handle, double x, double y, double width, double height);

    /// <summary>放弃代理文本框上进行中的输入法组合（失焦再聚焦；期间的焦点与组合事件被忽略）。</summary>
    [JSImport("resetComposition", ModuleName)]
    public static partial void ResetComposition(int handle);

    [JSImport("clipboardReadText", ModuleName)]
    public static partial Task<string?> ClipboardReadText();

    [JSImport("clipboardWriteText", ModuleName)]
    public static partial Task<bool> ClipboardWriteText(string text);

    // ---------------------------------------------------------------- 富剪贴板（HTML / 图片）

    [JSImport("clipboardReadHtml", ModuleName)]
    public static partial Task<string?> ClipboardReadHtml();

    [JSImport("clipboardWriteHtml", ModuleName)]
    public static partial Task<bool> ClipboardWriteHtml(string html);

    /// <summary>读取剪贴板图片并暂存在 JS 端；返回 "width,height,id"，没有图片或权限被拒绝时返回 null。</summary>
    [JSImport("clipboardReadImageInfo", ModuleName)]
    public static partial Task<string?> ClipboardReadImageInfo();

    /// <summary>把 JS 暂存的图片像素复制到 WASM 堆中 <paramref name="address"/> 处的 RGBA 缓冲。</summary>
#if NETWASM || AWAUI_NETWASM
    [JSImport("clipboardTakeImage", ModuleName)]
    private static partial bool ClipboardTakeImageRaw(int id, int address, int length);

    public static bool ClipboardTakeImage(int id, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return ClipboardTakeImageRaw(id, address, length);
    }
#else
    [JSImport("clipboardTakeImage", ModuleName)]
    public static partial bool ClipboardTakeImage(int id, int address, int length);
#endif

    /// <summary>丢弃未被取走的暂存图片（尺寸被 C# 拒绝时）。</summary>
    [JSImport("clipboardDiscardImage", ModuleName)]
    public static partial void ClipboardDiscardImage(int id);

    /// <summary>把 WASM 堆中的 RGBA 像素同步复制到 JS 暂存区；返回暂存 id（0 表示失败）。</summary>
#if NETWASM || AWAUI_NETWASM
    [JSImport("clipboardStageImage", ModuleName)]
    private static partial int ClipboardStageImageRaw(int width, int height, int address, int length);

    public static int ClipboardStageImage(int width, int height, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return ClipboardStageImageRaw(width, height, address, length);
    }
#else
    [JSImport("clipboardStageImage", ModuleName)]
    public static partial int ClipboardStageImage(int width, int height, int address, int length);
#endif

    /// <summary>把暂存的图片编码为 PNG 并写入剪贴板。</summary>
    [JSImport("clipboardWriteStagedImage", ModuleName)]
    public static partial Task<bool> ClipboardWriteStagedImage(int id);

    // ---------------------------------------------------------------- 窗口状态 / 生命周期 / 显示器

    [JSImport("hasFocus", ModuleName)]
    public static partial bool HasFocus();

    [JSImport("isFullscreen", ModuleName)]
    public static partial bool IsFullscreen();

    [JSImport("requestFullscreen", ModuleName)]
    public static partial Task<bool> RequestFullscreen(int handle);

    [JSImport("exitFullscreen", ModuleName)]
    public static partial Task<bool> ExitFullscreen();

    /// <summary>聚焦代理文本框并尽力把页面窗口提到前台。</summary>
    [JSImport("activateWindow", ModuleName)]
    public static partial void ActivateWindow(int handle);

    /// <summary>把 WindowOptions 中浏览器能表达的部分（最小/最大尺寸、启动位置滚动、全屏）应用到 canvas。</summary>
    [JSImport("applyWindowOptions", ModuleName)]
    public static partial void ApplyWindowOptions(int handle, int startupLocation, bool hasPosition, double x, double y,
        bool fullscreen, double minWidth, double minHeight, double maxWidth, double maxHeight);

    /// <summary>安全区（CSS env(safe-area-inset-*)），顺序为 left, top, right, bottom。</summary>
    [JSImport("safeArea", ModuleName)]
#if !NETWASM && !AWAUI_NETWASM
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
#endif
    public static partial double[]? SafeArea(int handle);

    /// <summary>主显示器信息："orientation|width|height|availWidth|availHeight|availLeft|availTop|devicePixelRatio"。</summary>
    [JSImport("screensInfo", ModuleName)]
    public static partial string? ScreensInfo();

    [JSImport("watchScreens", ModuleName)]
    public static partial void WatchScreens();

    // ---------------------------------------------------------------- Launcher

    /// <summary>在带 noopener,noreferrer 的新浏览上下文中打开 URI；非白名单方案或被拦截时返回 false。</summary>
    [JSImport("launcherOpen", ModuleName)]
    public static partial bool LauncherOpen(string url);

    // ---------------------------------------------------------------- 文件选择器

    /// <summary>显示隐藏的 &lt;input type=file&gt;；返回编码后的文件元数据（见 BrowserStorageCodec），取消时为空串。</summary>
    [JSImport("storageOpenFiles", ModuleName)]
    public static partial Task<string?> StorageOpenFiles(string? accept, bool multiple);

    /// <summary>显示保存对话框（或下载回退）；返回编码后的文件元数据，取消时为 null。</summary>
    [JSImport("storageSaveFile", ModuleName)]
    public static partial Task<string?> StorageSaveFile(string suggestedName);

    /// <summary>文件字节数；未知或取不到时返回 -1。</summary>
    [JSImport("storageFileSize", ModuleName)]
    public static partial Task<double> StorageFileSize(int handle);

    [JSImport("storageFolderChildren", ModuleName)]
    public static partial Task<string> StorageFolderChildren(int handle);

    /// <summary>把文件内容读入 WASM 堆中 <paramref name="address"/> 处的缓冲；文件更大或读取失败时返回 false。</summary>
#if NETWASM || AWAUI_NETWASM
    [JSImport("storageReadFileInto", ModuleName)]
    private static partial Task<bool> StorageReadFileIntoRaw(int handle, int address, int length);

    public static Task<bool> StorageReadFileInto(int handle, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return StorageReadFileIntoRaw(handle, address, length);
    }
#else
    [JSImport("storageReadFileInto", ModuleName)]
    public static partial Task<bool> StorageReadFileInto(int handle, int address, int length);
#endif

    /// <summary>把 WASM 堆中 <paramref name="address"/> 处的缓冲写入文件（File System Access）或触发下载。</summary>
#if NETWASM || AWAUI_NETWASM
    [JSImport("storageFinishWrite", ModuleName)]
    private static partial Task<bool> StorageFinishWriteRaw(int handle, int address, int length);

    public static Task<bool> StorageFinishWrite(int handle, int address, int length)
    {
        NetWasmHeap.EnsureSynced();
        return StorageFinishWriteRaw(handle, address, length);
    }
#else
    [JSImport("storageFinishWrite", ModuleName)]
    public static partial Task<bool> StorageFinishWrite(int handle, int address, int length);
#endif

    // ---------------------------------------------------------------- 影子 ARIA DOM

    /// <summary>
    /// 为窗口创建覆盖 canvas 的不可见 ARIA 容器；返回 false 表示页面禁用（AWAUI_BROWSER_A11Y=0）或窗口不存在。
    /// 容器用 opacity:0、pointer-events:none 隐藏，不能用 display/visibility/aria-hidden。
    /// </summary>
    [JSImport("a11yAttach", ModuleName)]
    public static partial bool A11yAttach(int handle);

    /// <summary>把 <see cref="BrowserAriaCodec"/> 编码的语义树快照交给 JS；模型非法或窗口不存在时返回 false。</summary>
    [JSImport("a11yUpdate", ModuleName)]
    public static partial bool A11yUpdate(int handle, string json);

    /// <summary>移除影子树与 DOM 监听器。</summary>
    [JSImport("a11yDetach", ModuleName)]
    public static partial void A11yDetach(int handle);

    // ---------------------------------------------------------------- 系统偏好 / 平台设置

    /// <summary>
    /// 读取 <c>prefers-color-scheme: dark</c> 与 <c>prefers-reduced-motion: reduce</c>，并登记 change 监听
    /// （变化经 <see cref="BrowserCallbacks.OnPreference"/> 回到 C#）。返回 [深色 0/1, 减少动态效果 0/1]。
    /// </summary>
    [JSImport("preferencesInit", ModuleName)]
#if !NETWASM && !AWAUI_NETWASM
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
#endif
    public static partial double[]? PreferencesInit();

    /// <summary>
    /// 读取 <c>forced-colors: active</c> / <c>prefers-contrast: more</c> 与 CSS 系统色 <c>AccentColor</c>，
    /// 并登记 change 监听（变化经 <see cref="BrowserCallbacks.OnPlatformSettingsChanged"/> 通知 C#）。
    /// 编码为 <c>"强制颜色(0/1)|强调色可用(0/1)|CSS 颜色"</c>，见 <see cref="BrowserPreferenceCodec"/>。
    /// </summary>
    [JSImport("platformSettingsInit", ModuleName)]
    public static partial string? PlatformSettingsInit();

    /// <summary>重新读取平台设置（不重复登记监听）；编码同 <see cref="PlatformSettingsInit"/>。</summary>
    [JSImport("platformSettingsRead", ModuleName)]
    public static partial string? PlatformSettingsRead();

    /// <summary>投递一次宏任务（MessageChannel），回调 <see cref="BrowserCallbacks.Drain"/>。</summary>
    [JSImport("scheduleDrain", ModuleName)]
    public static partial void ScheduleDrain();

    /// <summary>performance.now()。</summary>
    [JSImport("now", ModuleName)]
    public static partial double Now();

    // ---------------------------------------------------------------- Web Notifications API

    [JSImport("notificationGetPermission", ModuleName)]
    public static partial string NotificationGetPermission();

    [JSImport("notificationRequestPermission", ModuleName)]
    public static partial Task<string> NotificationRequestPermission();

#if NETWASM || AWAUI_NETWASM
    [JSImport("notificationShow", ModuleName)]
    private static partial bool NotificationShowRaw(string id, string title, string body, bool silent,
        int iconWidth, int iconHeight, int iconAddress, int iconLength);

    public static bool NotificationShow(string id, string title, string body, bool silent,
        int iconWidth, int iconHeight, int iconAddress, int iconLength)
    {
        NetWasmHeap.EnsureSynced();
        return NotificationShowRaw(id, title, body, silent, iconWidth, iconHeight, iconAddress, iconLength);
    }
#else
    [JSImport("notificationShow", ModuleName)]
    public static partial bool NotificationShow(string id, string title, string body, bool silent,
        int iconWidth, int iconHeight, int iconAddress, int iconLength);
#endif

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

    // ---------------------------------------------------------------- 窗口主题 / PWA 标题栏定制（design/58，D99）

    /// <summary>设置根文档 CSS <c>color-scheme</c>（<c>"light"</c> / <c>"dark"</c> / <c>""</c>）。</summary>
    [JSImport("setColorScheme", ModuleName)]
    public static partial void SetColorScheme(string scheme);

    /// <summary>设置或移除 <c>&lt;meta name="theme-color"&gt;</c>（同步移动浏览器地址栏与桌面 PWA 标题栏背景色）。</summary>
    [JSImport("setThemeColor", ModuleName)]
    public static partial void SetThemeColor(string? cssColor);

    /// <summary>
    /// 读取桌面 PWA <c>navigator.windowControlsOverlay</c> 标题栏安全矩形；
    /// 不可见或浏览器不支持时返回 null，否则返回 [viewportWidth, x, y, width, height]。
    /// </summary>
    [JSImport("windowControlsOverlay", ModuleName)]
#if !NETWASM && !AWAUI_NETWASM
    [return: JSMarshalAs<JSType.Array<JSType.Number>>]
#endif
    public static partial double[]? WindowControlsOverlay();
}
