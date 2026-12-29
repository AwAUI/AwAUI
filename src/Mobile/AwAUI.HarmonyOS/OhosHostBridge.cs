using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS;

/// <summary>鸿蒙窗口背景材质 / 玻璃模糊效果（对应 ArkUI <c>useEffect</c> / <c>backgroundBlurStyle</c> / <c>ImmersiveMaterial</c>）。</summary>
public enum OhosWindowBackdrop
{
    None = 0,
    WindowEffect = 1,
    ThinGlass = 2,
    RegularGlass = 3,
    ThickGlass = 4,
    UltraThickGlass = 5,
    ImmersiveGlass = 6,
}

/// <summary>鸿蒙设备形态（对应 <c>@ohos.deviceInfo</c> <c>deviceType</c>）。</summary>
public enum OhosDeviceType
{
    Phone = 0,
    Tablet = 1,
    TwoInOne = 2,
    Wearable = 3,
    Tv = 4,
}

/// <summary>鸿蒙软键盘激活配置（通过宿主桥传递给 ArkTS <c>@ohos.inputMethod</c>）。</summary>
public readonly struct OhosSoftKeyboardConfig
{
    public OhosSoftKeyboardConfig(
        OhosKeyboardType keyboardType,
        OhosEnterKeyType enterKeyType,
        TextInputOptions options,
        Rect cursorRect)
    {
        KeyboardType = keyboardType;
        EnterKeyType = enterKeyType;
        Options = options;
        CursorRect = cursorRect;
    }

    public OhosKeyboardType KeyboardType { get; }
    public OhosEnterKeyType EnterKeyType { get; }
    public TextInputOptions Options { get; }
    public Rect CursorRect { get; }
}

/// <summary>鸿蒙文本上下文菜单请求（通过宿主桥显示 ArkUI 浮动复制/粘贴菜单）。</summary>
public readonly struct OhosTextEditMenuRequest
{
    public OhosTextEditMenuRequest(Rect anchor, bool canCut, bool canCopy, bool canPaste, bool canSelectAll)
    {
        Anchor = anchor;
        CanCut = canCut;
        CanCopy = canCopy;
        CanPaste = canPaste;
        CanSelectAll = canSelectAll;
    }

    public Rect Anchor { get; }
    public bool CanCut { get; }
    public bool CanCopy { get; }
    public bool CanPaste { get; }
    public bool CanSelectAll { get; }
}

/// <summary>鸿蒙单帧原生子视图槽位布局快照（经单次 NAPI 批量提交给 ArkUI Overlay 容器）。</summary>
public readonly struct OhosNativeViewSlotLayout
{
    public OhosNativeViewSlotLayout(NativeViewHandle handle, NativeViewLayout layout)
    {
        Handle = handle;
        Layout = layout;
    }

    public NativeViewHandle Handle { get; }
    public NativeViewLayout Layout { get; }
}

/// <summary>鸿蒙子窗口创建请求（对应 ArkTS <c>WindowStage.createSubWindow</c> / <c>createSubWindowWithOptions</c>）。</summary>
public readonly struct OhosSubWindowRequest
{
    public OhosSubWindowRequest(
        int windowId,
        string name,
        string title,
        Size sizeDip,
        Point? positionDip = null,
        bool decorEnabled = true,
        bool transparentBackground = false,
        bool isModal = false,
        bool topmost = false,
        OhosWindowBackdrop backdrop = OhosWindowBackdrop.None,
        double? cornerRadiusDip = null,
        double? shadowRadiusPx = null,
        int ownerWindowId = -1)
    {
        WindowId = windowId;
        Name = name ?? string.Empty;
        Title = title ?? string.Empty;
        SizeDip = sizeDip;
        PositionDip = positionDip;
        DecorEnabled = decorEnabled;
        TransparentBackground = transparentBackground;
        IsModal = isModal;
        Topmost = topmost;
        Backdrop = backdrop;
        CornerRadiusDip = cornerRadiusDip;
        ShadowRadiusPx = shadowRadiusPx;
        OwnerWindowId = ownerWindowId;
    }

    public int WindowId { get; }
    public string Name { get; }
    public string Title { get; }
    public Size SizeDip { get; }
    public Point? PositionDip { get; }
    public bool DecorEnabled { get; }
    public bool TransparentBackground { get; }
    public bool IsModal { get; }
    public bool Topmost { get; }
    public OhosWindowBackdrop Backdrop { get; }
    public double? CornerRadiusDip { get; }
    public double? ShadowRadiusPx { get; }
    public int OwnerWindowId { get; }
}

/// <summary>鸿蒙物理显示器描述（对应 <c>@ohos.display</c> <c>Display</c>）。</summary>
public readonly struct OhosDisplayInfo
{
    public OhosDisplayInfo(
        int displayId,
        string name,
        bool isPrimary,
        int pixelWidth,
        int pixelHeight,
        double density,
        double refreshRate = 60.0,
        Rect workingAreaDip = default)
    {
        DisplayId = displayId;
        Name = name ?? string.Empty;
        IsPrimary = isPrimary;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Density = density;
        RefreshRate = refreshRate;
        WorkingAreaDip = workingAreaDip;
    }

    public int DisplayId { get; }
    public string Name { get; }
    public bool IsPrimary { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public double Density { get; }
    public double RefreshRate { get; }
    public Rect WorkingAreaDip { get; }
}

/// <summary>鸿蒙系统栏外观与可见性请求（通过宿主桥映射到 ArkTS <c>window.Window.setWindowSystemBarProperties</c>）。</summary>
public readonly struct OhosSystemBarsState
{
    public OhosSystemBarsState(
        SystemBarStyle statusBarStyle,
        SystemBarStyle navigationBarStyle,
        bool isStatusBarVisible,
        bool isNavigationBarVisible)
    {
        StatusBarStyle = statusBarStyle;
        NavigationBarStyle = navigationBarStyle;
        IsStatusBarVisible = isStatusBarVisible;
        IsNavigationBarVisible = isNavigationBarVisible;
    }

    public SystemBarStyle StatusBarStyle { get; }
    public SystemBarStyle NavigationBarStyle { get; }
    public bool IsStatusBarVisible { get; }
    public bool IsNavigationBarVisible { get; }
}

/// <summary>
/// HarmonyOS / OpenHarmony ArkTS/NAPI 宿主桥抽象基类（遵守 AwAUI 架构规范：公开扩展点使用抽象类而非接口）。
/// <para>
/// NDK 原生层无法直接访问的 ArkTS Kit 能力（剪贴板 <c>@ohos.pasteboard</c>、文件选择器 <c>@ohos.file.picker</c>、
/// 链接拉起 <c>UIAbilityContext.openLink</c>、软键盘 <c>@ohos.inputMethod</c>、系统分享 <c>systemShare</c>、
/// 震动 <c>@ohos.vibrator</c>、消息框 <c>promptAction.showDialog</c> 与系统栏设置）均通过本桥路由到 ArkTS 宿主，同时在桌面单元测试中可直接派生替身实现。
/// </para>
/// </summary>
public abstract class OhosHostBridge
{
    /// <summary>为 true 时跳过 <c>OH_NativeVSync</c>，改为调用 <see cref="RequestVSync"/> 由宿主主线程（例如 ArkTS DisplaySync 或 uv_async）驱动帧钟。</summary>
    public virtual bool PreferHostVSync => false;

    /// <summary>请求唤醒鸿蒙主线程消息循环（例如 NAPI <c>uv_async_send</c>），使宿主尽快调用 <see cref="OhosPlatform.DrainDispatcher"/>。</summary>
    public virtual void RequestWakeup() { }

    /// <summary>请求下一帧 VSync（当 <c>libnative_vsync.so</c> 不可用或由 ArkTS DisplaySync 驱动时使用）。</summary>
    public virtual void RequestVSync() { }

    /// <summary>请求退出当前 UIAbility（对应 <c>UIAbilityContext.terminateSelf()</c>）。</summary>
    public virtual void ExitApplication() { }

    /// <summary>设置窗口标题（平板/2-in-1 自由多窗模式）。</summary>
    public virtual void SetWindowTitle(string title) { }

    /// <summary>切换沉浸式全屏状态。</summary>
    public virtual void SetFullScreen(bool fullScreen) { }

    /// <summary>控制窗口系统装饰栏（标题栏与默认窗口按钮）显隐（对应 <c>Window.setWindowDecorVisible</c>）。</summary>
    public virtual void SetWindowDecorVisible(bool visible) { }

    /// <summary>启用或关闭逐像素透明窗口背景（对应 <c>Window.setWindowBackgroundColor('#00000000')</c>）。</summary>
    public virtual void SetTransparentBackground(bool transparent) { }

    /// <summary>设置窗口背景毛玻璃 / 系统材质效果。</summary>
    public virtual void SetWindowBackdrop(OhosWindowBackdrop backdrop) { }

    /// <summary>启动窗口拖动（无边框自绘标题栏按下拖动，对应 <c>Window.startMoving()</c>）。</summary>
    public virtual void BeginWindowDragMove() { }

    /// <summary>最小化窗口（对应 <c>Window.minimize()</c>）。</summary>
    public virtual void MinimizeWindow() { }

    /// <summary>最大化窗口（对应 <c>Window.maximize()</c>）。</summary>
    public virtual void MaximizeWindow() { }

    /// <summary>从最大化/最小化/全屏还原窗口（对应 <c>Window.recover()</c>）。</summary>
    public virtual void RecoverWindow() { }

    /// <summary>调整自由窗口尺寸（逻辑像素，对应 <c>Window.resize</c>）。</summary>
    public virtual void SetWindowSize(double widthDip, double heightDip) { }

    /// <summary>移动自由窗口位置（屏幕逻辑像素，对应 <c>Window.moveWindowTo</c>）。</summary>
    public virtual void SetWindowPosition(double xDip, double yDip) { }

    /// <summary>设置窗口置顶状态（对应 <c>Window.setWindowTopmost</c>）。</summary>
    public virtual void SetWindowTopmost(bool topmost) { }

    /// <summary>激活窗口并置于前台获得焦点（对应 <c>Window.showWindow</c>）。</summary>
    public virtual void ActivateWindow() { }

    /// <summary>设置鼠标指针外观（对应 <c>@ohos.multimodalInput.pointer</c> <c>setPointerStyle</c>）。</summary>
    public virtual void SetCursor(CursorShape shape) { }

    /// <summary>请求宿主创建子窗口（对应 ArkTS <c>WindowStage.createSubWindow</c> / <c>createSubWindowWithOptions</c>）。</summary>
    public virtual void CreateSubWindow(OhosSubWindowRequest request) { }

    /// <summary>请求宿主销毁指定子窗口（对应 <c>SubWindow.destroyWindow()</c>）。</summary>
    public virtual void DestroySubWindow(int windowId) { }

    /// <summary>按窗口 ID 控制窗口系统装饰栏显隐（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetWindowDecorVisible(int windowId, bool visible)
    {
        if (windowId == 0) SetWindowDecorVisible(visible);
    }

    /// <summary>按窗口 ID 启用或关闭逐像素透明窗口背景（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetTransparentBackground(int windowId, bool transparent)
    {
        if (windowId == 0) SetTransparentBackground(transparent);
    }

    /// <summary>按窗口 ID 设置窗口背景毛玻璃 / 系统材质效果（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetWindowBackdrop(int windowId, OhosWindowBackdrop backdrop)
    {
        if (windowId == 0) SetWindowBackdrop(backdrop);
    }

    /// <summary>按窗口 ID 设置窗口圆角半径（逻辑像素，对应 <c>Window.setWindowCornerRadius</c>）。</summary>
    public virtual void SetWindowCornerRadius(int windowId, double radiusDip) { }

    /// <summary>按窗口 ID 设置窗口阴影半径（物理像素，对应 <c>Window.setWindowShadowRadius</c>）。</summary>
    public virtual void SetWindowShadowRadius(int windowId, double radiusPx) { }

    /// <summary>按窗口 ID 覆写窗口原生外框与系统材质的浅色 / 深色外观（design/58，D98）。</summary>
    public virtual void SetWindowTheme(int windowId, AwAUI.Platform.WindowTheme theme) { }

    /// <summary>按窗口 ID 定制原生标题栏 / 系统栏背景色与文字色（对应 ArkUI <c>Window.setWindowSystemBarProperties</c>）。</summary>
    public virtual void SetWindowTitleBarColors(int windowId, Color? backgroundColor, Color? textColor) { }

    /// <summary>按窗口 ID 启动无边框窗口拖动（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void BeginWindowDragMove(int windowId)
    {
        if (windowId == 0) BeginWindowDragMove();
    }

    /// <summary>按窗口 ID 最小化窗口（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void MinimizeWindow(int windowId)
    {
        if (windowId == 0) MinimizeWindow();
    }

    /// <summary>按窗口 ID 最大化窗口（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void MaximizeWindow(int windowId)
    {
        if (windowId == 0) MaximizeWindow();
    }

    /// <summary>按窗口 ID 还原窗口（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void RecoverWindow(int windowId)
    {
        if (windowId == 0) RecoverWindow();
    }

    /// <summary>按窗口 ID 设置窗口标题（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetWindowTitle(int windowId, string title)
    {
        if (windowId == 0) SetWindowTitle(title);
    }

    /// <summary>按窗口 ID 调整窗口逻辑尺寸（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetWindowSize(int windowId, double widthDip, double heightDip)
    {
        if (windowId == 0) SetWindowSize(widthDip, heightDip);
    }

    /// <summary>按窗口 ID 移动窗口位置（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetWindowPosition(int windowId, double xDip, double yDip)
    {
        if (windowId == 0) SetWindowPosition(xDip, yDip);
    }

    /// <summary>按窗口 ID 设置窗口置顶状态（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetWindowTopmost(int windowId, bool topmost)
    {
        if (windowId == 0) SetWindowTopmost(topmost);
    }

    /// <summary>按窗口 ID 激活窗口并置于前台（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void ActivateWindow(int windowId)
    {
        if (windowId == 0) ActivateWindow();
    }

    /// <summary>按窗口 ID 设置鼠标指针外观（<c>windowId == 0</c> 时回退到主窗口重载）。</summary>
    public virtual void SetCursor(int windowId, CursorShape shape)
    {
        if (windowId == 0) SetCursor(shape);
    }

    /// <summary>应用状态栏/导航栏前景色与可见性。</summary>
    public virtual void ApplySystemBars(OhosSystemBarsState state) { }

    /// <summary>弹出或更新软键盘配置。</summary>
    public virtual void ShowSoftKeyboard(OhosSoftKeyboardConfig config) { }

    /// <summary>隐藏软键盘。</summary>
    public virtual void HideSoftKeyboard() { }

    /// <summary>更新当前输入光标矩形（逻辑像素），用于系统 IME 候选框与编辑菜单定位。</summary>
    public virtual void UpdateCursorRect(Rect cursorRect) { }

    /// <summary>显示文本长按编辑菜单（剪切/复制/粘贴/全选）。</summary>
    public virtual void ShowTextEditMenu(OhosTextEditMenuRequest request) { }

    /// <summary>隐藏文本编辑菜单。</summary>
    public virtual void HideTextEditMenu() { }

    /// <summary>从系统剪贴板读取纯文本。</summary>
    public virtual Task<string?> GetClipboardTextAsync() => Task.FromResult<string?>(null);

    /// <summary>向系统剪贴板写入纯文本。</summary>
    public virtual Task<bool> SetClipboardTextAsync(string text) => Task.FromResult(false);

    /// <summary>从系统剪贴板读取 HTML 片段。</summary>
    public virtual Task<string?> GetClipboardHtmlAsync() => Task.FromResult<string?>(null);

    /// <summary>向系统剪贴板写入 HTML 片段。</summary>
    public virtual Task<bool> SetClipboardHtmlAsync(string html) => Task.FromResult(false);

    /// <summary>清空系统剪贴板。</summary>
    public virtual Task<bool> ClearClipboardAsync() => Task.FromResult(false);

    /// <summary>拉起系统文件选择器（<c>DocumentViewPicker.select</c>）。</summary>
    public virtual Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options) =>
        Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

    /// <summary>拉起系统保存文件选择器（<c>DocumentViewPicker.save</c>）。</summary>
    public virtual Task<StorageFile?> SaveFileAsync(FilePickerOptions options) =>
        Task.FromResult<StorageFile?>(null);

    /// <summary>拉起系统目录选择器。</summary>
    public virtual Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options) =>
        Task.FromResult<StorageFolder?>(null);

    /// <summary>使用系统默认应用打开已校验的 URI（<c>UIAbilityContext.openLink</c>）。</summary>
    public virtual Task<bool> LaunchUriAsync(Uri uri) => Task.FromResult(false);

    /// <summary>使用系统默认应用打开文件。</summary>
    public virtual Task<bool> LaunchFileAsync(StorageFile file) => Task.FromResult(false);

    /// <summary>使用文件管理器打开目录。</summary>
    public virtual Task<bool> LaunchFolderAsync(StorageFolder folder) => Task.FromResult(false);

    /// <summary>触发触觉反馈（<c>@ohos.vibrator</c>）。</summary>
    public virtual void PerformHaptics(HapticFeedbackKind kind) { }

    /// <summary>宿主是否实现了系统分享面板（<see cref="ShareAsync"/>）；为 false 时 <see cref="IShareService.IsSupported"/> 为 false。</summary>
    public virtual bool SupportsShare => false;

    /// <summary>拉起系统分享面板（<c>systemShare.ShareController</c>）。</summary>
    public virtual Task<bool> ShareAsync(ShareRequest request) => Task.FromResult(false);

    /// <summary>宿主是否实现了原生消息框（<see cref="ShowMessageBox"/>）；为 false 时 <see cref="DialogService.IsSupported"/> 为 false。</summary>
    public virtual bool SupportsMessageBox => false;

    /// <summary>
    /// 在主线程请求宿主显示原生消息框（ArkTS <c>UIContext.getPromptAction().showDialog</c>）；未能发起时返回 false。
    /// 用户选择或关闭后，宿主经 <c>awaui_ohos_message_box_result(requestId, buttonIndex)</c> 回传
    /// （<paramref name="request"/> 中按钮数组的下标，-1 表示被返回手势 / 点遮罩关闭）。
    /// </summary>
    public virtual bool ShowMessageBox(OhosMessageBoxRequest request) => false;

    /// <summary>
    /// 在主线程请求宿主关闭仍在显示的消息框（调用方取消了 <c>CancellationToken</c>）。
    /// 宿主 API 不支持代码关闭时可忽略：C# 侧已经以取消结束等待，之后回传的结果会被丢弃。
    /// </summary>
    public virtual void DismissMessageBox(int requestId) { }

    /// <summary>屏幕朗读播报（无障碍 LiveRegion 通知）。</summary>
    public virtual void AnnounceAccessibility(string text, bool assertive) { }

    /// <summary>通知 ArkUI 无障碍树已更新。</summary>
    public virtual void NotifyAccessibilityTreeChanged() { }

    /// <summary>将原生子视图槽位挂接到 ArkUI 覆盖容器（design/31 §4.6）。</summary>
    public virtual void AttachNativeView(NativeViewHandle handle) { }

    /// <summary>批量提交本帧发生变化的原生子视图布局/裁剪/圆角/可见性快照（单次 NAPI 调用）。</summary>
    public virtual void CommitNativeViewLayouts(IReadOnlyList<OhosNativeViewSlotLayout> batch) { }

    /// <summary>请求原生子视图获得焦点。</summary>
    public virtual void FocusNativeView(NativeViewHandle handle) { }

    /// <summary>请求原生子视图放弃焦点并将焦点交还 XComponent。</summary>
    public virtual void BlurNativeView(NativeViewHandle handle) { }

    /// <summary>从 ArkUI 覆盖容器摘除原生子视图槽位。</summary>
    public virtual void DetachNativeView(NativeViewHandle handle) { }

    /// <summary>发起跨应用系统拖放（ArkTS <c>dragController</c> / UDMF）；启动成功返回 true。</summary>
    public virtual bool StartDragDrop(OhosDragStartRequest request) => false;

    /// <summary>设置指定窗口的原生菜单栏（JSON 序列化的菜单树，用于 HarmonyOS PC / 2-in-1）。</summary>
    public virtual void SetWindowMenuBar(int windowId, string menuJson) { }

    /// <summary>显示系统托盘 / 状态栏图标（HarmonyOS PC / 2-in-1）。</summary>
    public virtual void ShowTrayIcon(int trayId, string tooltip, string? menuJson) { }

    /// <summary>更新系统托盘图标提示文本、可见性与上下文菜单。</summary>
    public virtual void UpdateTrayIcon(int trayId, string tooltip, bool visible, string? menuJson) { }

    /// <summary>隐藏并移除系统托盘图标。</summary>
    public virtual void HideTrayIcon(int trayId) { }

    /// <summary>
    /// 设置系统托盘图标位图（非预乘 RGBA8888 像素，宿主可用 <c>image.createPixelMap</c> 构造 PixelMap）；
    /// <paramref name="image"/> 为 null 表示恢复应用默认图标。
    /// </summary>
    public virtual void SetTrayIconImage(int trayId, OhosImagePayload? image) { }

    /// <summary>查询通知授权状态（ArkTS <c>notificationManager.isNotificationEnabled</c>）；不支持时返回 Unsupported。</summary>
    public virtual Task<NotificationPermission> GetNotificationPermissionAsync() =>
        Task.FromResult(NotificationPermission.Unsupported);

    /// <summary>请求通知授权（ArkTS <c>notificationManager.requestEnableNotification</c>）。</summary>
    public virtual Task<NotificationPermission> RequestNotificationPermissionAsync() => GetNotificationPermissionAsync();

    /// <summary>发布或按 <see cref="OhosNotificationPayload.NativeId"/> 原地更新系统通知（ArkTS <c>notificationManager.publish</c>）；成功返回 true。</summary>
    public virtual bool PublishNotification(OhosNotificationPayload notification) => false;

    /// <summary>撤回指定数值 ID 的通知（ArkTS <c>notificationManager.cancel</c>）。</summary>
    public virtual void CancelNotification(int nativeId) { }

    /// <summary>撤回本应用全部通知（ArkTS <c>notificationManager.cancelAll</c>）。</summary>
    public virtual void CancelAllNotifications() { }
}

/// <summary>跨 NAPI 传递的位图载荷（非预乘 RGBA8888，行紧密排列）。</summary>
public sealed class OhosImagePayload
{
    public OhosImagePayload(int width, int height, byte[] rgba)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (rgba is null) throw new ArgumentNullException(nameof(rgba));
        if (rgba.Length < width * height * 4) throw new ArgumentException("RGBA buffer is too small.", nameof(rgba));
        Width = width;
        Height = height;
        Rgba = rgba;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Rgba { get; }

    /// <summary>从引擎位图生成载荷；位图为空或已释放时返回 null。</summary>
    public static OhosImagePayload? FromBitmap(AwAUI.Graphics.Bitmap? bitmap)
    {
        if (bitmap is not { IsDisposed: false, Width: > 0, Height: > 0 }) return null;
        return new OhosImagePayload(bitmap.Width, bitmap.Height, bitmap.ToRgbaUnpremultiplied());
    }
}

/// <summary>一条待发布的 HarmonyOS 系统通知（映射 <c>notificationManager.NotificationRequest</c>）。</summary>
public sealed class OhosNotificationPayload
{
    public OhosNotificationPayload(int nativeId, string notificationId)
    {
        NativeId = nativeId;
        NotificationId = notificationId ?? throw new ArgumentNullException(nameof(notificationId));
    }

    /// <summary>系统通知数值 ID（ArkTS <c>NotificationRequest.id</c>）；相同 ID 原地更新。</summary>
    public int NativeId { get; }

    /// <summary>引擎侧字符串通知 ID；宿主在点击 / 关闭回调中可原样回传或回传 <see cref="NativeId"/>。</summary>
    public string NotificationId { get; }

    public string Title { get; init; } = string.Empty;
    public string? Subtitle { get; init; }
    public string Body { get; init; } = string.Empty;
    public NotificationUrgency Urgency { get; init; } = NotificationUrgency.Normal;
    public bool Silent { get; init; }

    /// <summary>自动删除时长（毫秒，ArkTS <c>autoDeletedTime</c>）；0 表示跟随系统。</summary>
    public long AutoDeleteMilliseconds { get; init; }

    /// <summary>透传载荷（随 WantAgent 参数回传，进程重建后仍可恢复）。</summary>
    public string? Payload { get; init; }

    /// <summary>可选大图标（ArkTS <c>largeIcon</c> PixelMap）。</summary>
    public OhosImagePayload? LargeIcon { get; init; }

    /// <summary>操作按钮（ArkTS <c>actionButtons</c>，系统最多显示 3 个）。</summary>
    public IReadOnlyList<NotificationAction> Actions { get; init; } = Array.Empty<NotificationAction>();

    /// <summary>
    /// 零反射 JSON 序列化（不含图标像素，像素单独以 RGBA 缓冲跨 NAPI 传递）：
    /// <c>{"nativeId","notificationId","title","subtitle","body","urgency":0|1|2,"silent","autoDeletedTime","payload","actions":[{"id","title","destructive"}]}</c>。
    /// </summary>
    public string ToJson()
    {
        var sb = new System.Text.StringBuilder(128);
        sb.Append("{\"nativeId\":").Append(NativeId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        AppendString(sb, "notificationId", NotificationId);
        AppendString(sb, "title", Title);
        if (Subtitle is not null) AppendString(sb, "subtitle", Subtitle);
        AppendString(sb, "body", Body);
        sb.Append(",\"urgency\":").Append(((int)Urgency).ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.Append(",\"silent\":").Append(Silent ? "true" : "false");
        sb.Append(",\"autoDeletedTime\":").Append(AutoDeleteMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (Payload is not null) AppendString(sb, "payload", Payload);
        sb.Append(",\"actions\":[");
        for (int i = 0; i < Actions.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"id\":\"");
            OhosMenuTreeState.AppendJsonEscaped(sb, Actions[i].Id);
            sb.Append("\",\"title\":\"");
            OhosMenuTreeState.AppendJsonEscaped(sb, Actions[i].Title);
            sb.Append("\",\"destructive\":").Append(Actions[i].IsDestructive ? "true" : "false").Append('}');
        }
        sb.Append("]}");
        return sb.ToString();
    }

    static void AppendString(System.Text.StringBuilder sb, string name, string value)
    {
        sb.Append(",\"").Append(name).Append("\":\"");
        OhosMenuTreeState.AppendJsonEscaped(sb, value);
        sb.Append('"');
    }
}

/// <summary>默认空操作宿主桥（提供内存剪贴板回退，适合纯 NDK 最小启动或离线测试）。</summary>
public sealed class DefaultOhosHostBridge : OhosHostBridge
{
    readonly object _clipboardLock = new();
    string? _text;
    string? _html;

    public override Task<string?> GetClipboardTextAsync()
    {
        lock (_clipboardLock) return Task.FromResult(_text);
    }

    public override Task<bool> SetClipboardTextAsync(string text)
    {
        lock (_clipboardLock)
        {
            _text = text;
            _html = null;
        }
        return Task.FromResult(true);
    }

    public override Task<string?> GetClipboardHtmlAsync()
    {
        lock (_clipboardLock) return Task.FromResult(_html);
    }

    public override Task<bool> SetClipboardHtmlAsync(string html)
    {
        lock (_clipboardLock)
        {
            _html = html;
            _text = html;
        }
        return Task.FromResult(true);
    }

    public override Task<bool> ClearClipboardAsync()
    {
        lock (_clipboardLock)
        {
            _text = null;
            _html = null;
        }
        return Task.FromResult(true);
    }
}

/// <summary>基于 HarmonyOS 沙箱路径或自定义流委托的 <see cref="StorageFile"/> 实现。</summary>
public sealed class OhosStorageFile : StorageFile
{
    readonly Func<Task<Stream>>? _openRead;
    readonly Func<Task<Stream>>? _openWrite;
    readonly Func<Task<long>>? _getSize;

    public OhosStorageFile(
        string path,
        string? name = null,
        Func<Task<Stream>>? openRead = null,
        Func<Task<Stream>>? openWrite = null,
        Func<Task<long>>? getSize = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path cannot be empty.", nameof(path));
        Path = path;
        Name = string.IsNullOrEmpty(name) ? System.IO.Path.GetFileName(path) : name;
        _openRead = openRead;
        _openWrite = openWrite;
        _getSize = getSize;
    }

    public override string Name { get; }
    public override string Path { get; }

    public override Task<Stream> OpenReadAsync()
    {
        if (_openRead is not null) return _openRead();
        return Task.FromResult<Stream>(File.OpenRead(Path));
    }

    public override Task<Stream> OpenWriteAsync()
    {
        if (_openWrite is not null) return _openWrite();
        return Task.FromResult<Stream>(File.Create(Path));
    }

    public override Task<long> GetSizeAsync()
    {
        if (_getSize is not null) return _getSize();
        try
        {
            var info = new FileInfo(Path);
            return Task.FromResult(info.Exists ? info.Length : -1L);
        }
        catch
        {
            return Task.FromResult(-1L);
        }
    }
}

/// <summary>基于 HarmonyOS 沙箱目录路径的 <see cref="StorageFolder"/> 实现。</summary>
public sealed class OhosStorageFolder : StorageFolder
{
    public OhosStorageFolder(string path, string? name = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path cannot be empty.", nameof(path));
        Path = path;
        Name = string.IsNullOrEmpty(name)
            ? System.IO.Path.GetFileName(path.TrimEnd('/', '\\'))
            : name;
    }

    public override string Name { get; }
    public override string Path { get; }

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        if (!Directory.Exists(Path))
            return Task.FromResult<IReadOnlyList<StorageFile>>(Array.Empty<StorageFile>());

        var result = new List<StorageFile>();
        foreach (string file in Directory.EnumerateFiles(Path))
            result.Add(new OhosStorageFile(file));
        return Task.FromResult<IReadOnlyList<StorageFile>>(result);
    }

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync()
    {
        if (!Directory.Exists(Path))
            return Task.FromResult<IReadOnlyList<StorageFolder>>(Array.Empty<StorageFolder>());

        var result = new List<StorageFolder>();
        foreach (string dir in Directory.EnumerateDirectories(Path))
            result.Add(new OhosStorageFolder(dir));
        return Task.FromResult<IReadOnlyList<StorageFolder>>(result);
    }
}
