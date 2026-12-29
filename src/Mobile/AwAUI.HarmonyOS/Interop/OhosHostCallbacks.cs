using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;

namespace AwAUI.HarmonyOS.Interop;

/// <summary>
/// HostShell（<c>HostShell/cpp/awaui_ohos_napi.cpp</c>，项目模板 <c>awaui-harmony-app</c> 使用同一份）传给
/// <c>awaui_ohos_app_init</c> 的宿主回调函数指针表，与 C++ <c>struct OhosHostCallbacks</c> 逐字段一一对应。
/// <para>
/// 字段只允许在末尾追加，既有字段的顺序、签名与偏移不能变；宿主未实现的字段为 null，<see cref="OhosHostCallbacksBridge"/>
/// 对应的服务按「不支持」处理。所有回调（<see cref="Wakeup"/> 除外）都必须在鸿蒙主线程（ArkTS UI 线程）调用。
/// </para>
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct OhosHostCallbacks
{
    /// <summary>唤醒主线程事件循环（<c>uv_async_send</c>，可在任意线程调用）。</summary>
    public delegate* unmanaged[Cdecl]<void> Wakeup;
    public delegate* unmanaged[Cdecl]<int, int, float, float, float, float, void> ShowSoftKeyboard;
    public delegate* unmanaged[Cdecl]<void> HideSoftKeyboard;
    public delegate* unmanaged[Cdecl]<float, float, float, float, void> UpdateCursorRect;
    public delegate* unmanaged[Cdecl]<float, float, float, float, byte, byte, byte, byte, void> ShowTextEditMenu;
    public delegate* unmanaged[Cdecl]<void> HideTextEditMenu;
    public delegate* unmanaged[Cdecl]<int, void> SetCursor;
    public delegate* unmanaged[Cdecl]<byte*, int, void> SetWindowTitle;
    public delegate* unmanaged[Cdecl]<byte, void> SetWindowDecorVisible;
    public delegate* unmanaged[Cdecl]<byte, void> SetTransparentBackground;
    public delegate* unmanaged[Cdecl]<int, void> SetWindowBackdrop;
    public delegate* unmanaged[Cdecl]<void> BeginWindowDragMove;
    public delegate* unmanaged[Cdecl]<void> MinimizeWindow;
    public delegate* unmanaged[Cdecl]<void> MaximizeWindow;
    public delegate* unmanaged[Cdecl]<void> RecoverWindow;
    public delegate* unmanaged[Cdecl]<byte, void> SetFullScreen;
    public delegate* unmanaged[Cdecl]<double, double, void> SetWindowSize;
    public delegate* unmanaged[Cdecl]<double, double, void> SetWindowPosition;
    public delegate* unmanaged[Cdecl]<byte, void> SetWindowTopmost;
    public delegate* unmanaged[Cdecl]<void> ActivateWindow;
    public delegate* unmanaged[Cdecl]<int, int, byte, byte, void> ApplySystemBars;
    public delegate* unmanaged[Cdecl]<int, void> PerformHaptics;
    public delegate* unmanaged[Cdecl]<byte*, int, void> SetClipboardText;
    /// <summary>异步读取剪贴板文本，宿主读取后经 <c>awaui_ohos_clipboard_text_result</c> 回传。</summary>
    public delegate* unmanaged[Cdecl]<void> RequestClipboardText;
    public delegate* unmanaged[Cdecl]<byte*, int, void> LaunchUri;
    public delegate* unmanaged[Cdecl]<void> ExitApplication;
    public delegate* unmanaged[Cdecl]<byte*, int, byte*, int, byte*, int, int, byte> StartDragDrop;
    public delegate* unmanaged[Cdecl]<byte*, int, byte*, int, byte, void> OpenFiles;
    public delegate* unmanaged[Cdecl]<byte*, int, byte*, int, byte*, int, void> SaveFile;
    public delegate* unmanaged[Cdecl]<byte*, int, void> OpenFolder;
    public delegate* unmanaged[Cdecl]<byte*, int, byte*, int, byte*, int, byte*, int, void> Share;
    public delegate* unmanaged[Cdecl]<long, byte*, int, void> AttachNativeView;
    public delegate* unmanaged[Cdecl]<OhosNativeViewSlotLayoutNative*, int, void> CommitNativeViewLayouts;
    public delegate* unmanaged[Cdecl]<long, byte*, int, void> FocusNativeView;
    public delegate* unmanaged[Cdecl]<long, byte*, int, void> BlurNativeView;
    public delegate* unmanaged[Cdecl]<long, byte*, int, void> DetachNativeView;
    public delegate* unmanaged[Cdecl]<int, byte*, int, void> SetWindowMenuBar;
    public delegate* unmanaged[Cdecl]<int, byte*, int, byte*, int, void> ShowTrayIcon;
    public delegate* unmanaged[Cdecl]<int, byte*, int, byte, byte*, int, void> UpdateTrayIcon;
    public delegate* unmanaged[Cdecl]<int, void> HideTrayIcon;
    // ---- 追加：托盘图标像素与系统通知 ----
    public delegate* unmanaged[Cdecl]<int, int, int, byte*, int, void> SetTrayIconImage;
    public delegate* unmanaged[Cdecl]<int, void> QueryNotificationPermission;
    public delegate* unmanaged[Cdecl]<int, void> RequestNotificationPermission;
    public delegate* unmanaged[Cdecl]<byte*, int, int, int, byte*, int, byte> PublishNotification;
    public delegate* unmanaged[Cdecl]<int, void> CancelNotification;
    public delegate* unmanaged[Cdecl]<void> CancelAllNotifications;
    // ---- 追加：原生消息框 ----
    public delegate* unmanaged[Cdecl]<byte*, int, byte> ShowMessageBox;
    public delegate* unmanaged[Cdecl]<int, void> DismissMessageBox;
}

/// <summary>与 C++ <c>OhosNativeViewSlotLayoutNative</c> 对应的单个原生子视图槽位布局（88 字节）。</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct OhosNativeViewSlotLayoutNative
{
    public long Handle;
    public byte* TagUtf8;
    public int TagLength;
    public float X;
    public float Y;
    public float Width;
    public float Height;
    public float ClipX;
    public float ClipY;
    public float ClipWidth;
    public float ClipHeight;
    public float RadiusTopLeft;
    public float RadiusTopRight;
    public float RadiusBottomRight;
    public float RadiusBottomLeft;
    public int ZOrder;
    public byte IsVisible;
    fixed byte _padding[7];
    public double RenderScale;
}

/// <summary>
/// 把 <see cref="OhosHostBridge"/> 映射到 HostShell 的 <see cref="OhosHostCallbacks"/> 函数指针表：
/// 消息框、剪贴板、分享、链接拉起、触觉反馈、系统栏、软键盘、文本编辑菜单、窗口装饰、原生子视图、
/// 跨应用拖放、菜单栏 / 托盘与系统通知。宿主没有提供的回调按「不支持」处理（返回 false / null / 空操作）。
/// <para>
/// 文件 / 目录选择器暂不经此桥：HostShell 的 <c>DocumentViewPicker</c> 只把结果写入 ArkTS <c>AppStorage</c>，
/// 没有回传 C# 的通道，因此这里不调用 <see cref="OhosHostCallbacks.OpenFiles"/> 等字段，选择器返回空结果。
/// </para>
/// </summary>
public sealed unsafe class OhosHostCallbacksBridge : OhosHostBridge
{
    // 最近一次发起剪贴板读取的桥：awaui_ohos_clipboard_text_result 不带请求 ID，结果交给它
    static OhosHostCallbacksBridge? s_clipboardReader;

    readonly OhosHostCallbacks _callbacks;
    readonly object _clipboardGate = new();
    TaskCompletionSource<string?>? _pendingClipboardRead;
    OhosDispatcher? _dispatcher;

    /// <summary>复制 <paramref name="callbacks"/> 指向的函数指针表（宿主可随后释放该结构体）。</summary>
    public OhosHostCallbacksBridge(OhosHostCallbacks* callbacks)
    {
        if (callbacks == null) throw new ArgumentNullException(nameof(callbacks));
        _callbacks = *callbacks;
    }

    /// <summary>以函数指针表副本创建。</summary>
    public OhosHostCallbacksBridge(in OhosHostCallbacks callbacks) => _callbacks = callbacks;

    /// <summary>由 <see cref="OhosPlatform"/> 绑定主线程调度器：后台线程调用的异步 API 投递到主线程再调用 NAPI。</summary>
    internal void BindDispatcher(OhosDispatcher dispatcher) => _dispatcher = dispatcher;

    /// <summary>宿主没有经 <c>awaui_ohos_clipboard_text_result</c> 回传时，剪贴板读取在此时长后以 null 结束（兼容未实现回传的旧宿主）。</summary>
    internal TimeSpan ClipboardReadTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public override void RequestWakeup()
    {
        if (_callbacks.Wakeup != null) _callbacks.Wakeup();
    }

    public override void ExitApplication()
    {
        if (_callbacks.ExitApplication != null) _callbacks.ExitApplication();
    }

    // ---------- 窗口 ----------

    public override void SetWindowTitle(string title)
    {
        if (_callbacks.SetWindowTitle == null) return;
        byte[] utf8 = Utf8(title);
        fixed (byte* p = utf8) _callbacks.SetWindowTitle(p, utf8.Length);
    }

    public override void SetFullScreen(bool fullScreen)
    {
        if (_callbacks.SetFullScreen != null) _callbacks.SetFullScreen(Bool(fullScreen));
    }

    public override void SetWindowDecorVisible(bool visible)
    {
        if (_callbacks.SetWindowDecorVisible != null) _callbacks.SetWindowDecorVisible(Bool(visible));
    }

    public override void SetTransparentBackground(bool transparent)
    {
        if (_callbacks.SetTransparentBackground != null) _callbacks.SetTransparentBackground(Bool(transparent));
    }

    public override void SetWindowBackdrop(OhosWindowBackdrop backdrop)
    {
        if (_callbacks.SetWindowBackdrop != null) _callbacks.SetWindowBackdrop((int)backdrop);
    }

    public override void BeginWindowDragMove()
    {
        if (_callbacks.BeginWindowDragMove != null) _callbacks.BeginWindowDragMove();
    }

    public override void MinimizeWindow()
    {
        if (_callbacks.MinimizeWindow != null) _callbacks.MinimizeWindow();
    }

    public override void MaximizeWindow()
    {
        if (_callbacks.MaximizeWindow != null) _callbacks.MaximizeWindow();
    }

    public override void RecoverWindow()
    {
        if (_callbacks.RecoverWindow != null) _callbacks.RecoverWindow();
    }

    public override void SetWindowSize(double widthDip, double heightDip)
    {
        if (_callbacks.SetWindowSize != null) _callbacks.SetWindowSize(widthDip, heightDip);
    }

    public override void SetWindowPosition(double xDip, double yDip)
    {
        if (_callbacks.SetWindowPosition != null) _callbacks.SetWindowPosition(xDip, yDip);
    }

    public override void SetWindowTopmost(bool topmost)
    {
        if (_callbacks.SetWindowTopmost != null) _callbacks.SetWindowTopmost(Bool(topmost));
    }

    public override void ActivateWindow()
    {
        if (_callbacks.ActivateWindow != null) _callbacks.ActivateWindow();
    }

    public override void SetCursor(CursorShape shape)
    {
        if (_callbacks.SetCursor != null) _callbacks.SetCursor((int)shape);
    }

    public override void ApplySystemBars(OhosSystemBarsState state)
    {
        if (_callbacks.ApplySystemBars == null) return;
        _callbacks.ApplySystemBars(
            (int)state.StatusBarStyle,
            (int)state.NavigationBarStyle,
            Bool(state.IsStatusBarVisible),
            Bool(state.IsNavigationBarVisible));
    }

    // ---------- 文本输入 ----------

    public override void ShowSoftKeyboard(OhosSoftKeyboardConfig config)
    {
        if (_callbacks.ShowSoftKeyboard == null) return;
        var r = config.CursorRect;
        _callbacks.ShowSoftKeyboard((int)config.KeyboardType, (int)config.EnterKeyType, r.X, r.Y, r.Width, r.Height);
    }

    public override void HideSoftKeyboard()
    {
        if (_callbacks.HideSoftKeyboard != null) _callbacks.HideSoftKeyboard();
    }

    public override void UpdateCursorRect(Rect cursorRect)
    {
        if (_callbacks.UpdateCursorRect != null)
            _callbacks.UpdateCursorRect(cursorRect.X, cursorRect.Y, cursorRect.Width, cursorRect.Height);
    }

    public override void ShowTextEditMenu(OhosTextEditMenuRequest request)
    {
        if (_callbacks.ShowTextEditMenu == null) return;
        var a = request.Anchor;
        _callbacks.ShowTextEditMenu(a.X, a.Y, a.Width, a.Height,
            Bool(request.CanCut), Bool(request.CanCopy), Bool(request.CanPaste), Bool(request.CanSelectAll));
    }

    public override void HideTextEditMenu()
    {
        if (_callbacks.HideTextEditMenu != null) _callbacks.HideTextEditMenu();
    }

    // ---------- 剪贴板 / 链接 / 触觉 / 分享 ----------

    public override Task<bool> SetClipboardTextAsync(string text)
    {
        if (_callbacks.SetClipboardText == null) return Task.FromResult(false);
        byte[] utf8 = Utf8(text);
        RunOnMainThread(() =>
        {
            fixed (byte* p = utf8) _callbacks.SetClipboardText(p, utf8.Length);
        });
        return Task.FromResult(true);
    }

    /// <summary>
    /// 请求宿主读取系统剪贴板（ArkTS <c>pasteboard.getData</c>），结果经 <c>awaui_ohos_clipboard_text_result</c> 回传；
    /// 并发读取合并为一次；宿主在 <see cref="ClipboardReadTimeout"/> 内没有回传时返回 null。
    /// </summary>
    public override Task<string?> GetClipboardTextAsync()
    {
        if (_callbacks.RequestClipboardText == null) return Task.FromResult<string?>(null);
        TaskCompletionSource<string?> tcs;
        lock (_clipboardGate)
        {
            if (_pendingClipboardRead is { } inFlight) return inFlight.Task;
            tcs = _pendingClipboardRead = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        Volatile.Write(ref s_clipboardReader, this);
        _ = ExpireClipboardReadAsync(tcs);
        RunOnMainThread(() => _callbacks.RequestClipboardText());
        return tcs.Task;
    }

    /// <summary>把宿主回传的剪贴板文本交给最近发起读取的桥；没有挂起的读取时返回 false。</summary>
    internal static bool CompletePendingClipboardRead(string? text) =>
        Volatile.Read(ref s_clipboardReader)?.CompleteClipboardRead(text) == true;

    /// <summary>宿主回传剪贴板读取结果（null 表示没有文本或读取失败）；没有挂起的读取时返回 false。</summary>
    internal bool CompleteClipboardRead(string? text)
    {
        TaskCompletionSource<string?>? tcs;
        lock (_clipboardGate)
        {
            tcs = _pendingClipboardRead;
            _pendingClipboardRead = null;
        }
        return tcs is not null && tcs.TrySetResult(text);
    }

    async Task ExpireClipboardReadAsync(TaskCompletionSource<string?> tcs)
    {
        await Task.Delay(ClipboardReadTimeout).ConfigureAwait(false);
        lock (_clipboardGate)
        {
            if (ReferenceEquals(_pendingClipboardRead, tcs)) _pendingClipboardRead = null;
        }
        tcs.TrySetResult(null);
    }

    public override Task<bool> LaunchUriAsync(Uri uri)
    {
        if (_callbacks.LaunchUri == null || uri is null) return Task.FromResult(false);
        byte[] utf8 = Utf8(uri.AbsoluteUri);
        RunOnMainThread(() =>
        {
            fixed (byte* p = utf8) _callbacks.LaunchUri(p, utf8.Length);
        });
        return Task.FromResult(true);
    }

    public override void PerformHaptics(HapticFeedbackKind kind)
    {
        if (_callbacks.PerformHaptics != null) _callbacks.PerformHaptics((int)kind);
    }

    public override bool SupportsShare => _callbacks.Share != null;

    /// <summary>拉起系统分享面板（<c>systemShare</c>）；只携带第一个文件。宿主不回传分享结果，发起即返回 true。</summary>
    public override Task<bool> ShareAsync(ShareRequest request)
    {
        if (_callbacks.Share == null || request is null || request.IsEmpty) return Task.FromResult(false);
        byte[] title = Utf8(request.Title);
        byte[] text = Utf8(request.Text);
        byte[] uri = Utf8(request.Uri?.AbsoluteUri);
        byte[] file = Utf8(request.Files.Count > 0 ? request.Files[0].Path : null);
        RunOnMainThread(() =>
        {
            fixed (byte* pTitle = title)
            fixed (byte* pText = text)
            fixed (byte* pUri = uri)
            fixed (byte* pFile = file)
            {
                _callbacks.Share(pTitle, title.Length, pText, text.Length, pUri, uri.Length, pFile, file.Length);
            }
        });
        return Task.FromResult(true);
    }

    // ---------- 消息框 ----------

    public override bool SupportsMessageBox => _callbacks.ShowMessageBox != null;

    public override bool ShowMessageBox(OhosMessageBoxRequest request)
    {
        if (_callbacks.ShowMessageBox == null || request is null) return false;
        byte[] json = Utf8(request.ToJson());
        fixed (byte* p = json) return _callbacks.ShowMessageBox(p, json.Length) != 0;
    }

    public override void DismissMessageBox(int requestId)
    {
        if (_callbacks.DismissMessageBox != null) _callbacks.DismissMessageBox(requestId);
    }

    // ---------- 原生子视图 ----------

    public override void AttachNativeView(NativeViewHandle handle) => CallNativeView(_callbacks.AttachNativeView, handle);

    public override void FocusNativeView(NativeViewHandle handle) => CallNativeView(_callbacks.FocusNativeView, handle);

    public override void BlurNativeView(NativeViewHandle handle) => CallNativeView(_callbacks.BlurNativeView, handle);

    public override void DetachNativeView(NativeViewHandle handle) => CallNativeView(_callbacks.DetachNativeView, handle);

    static void CallNativeView(delegate* unmanaged[Cdecl]<long, byte*, int, void> fn, NativeViewHandle handle)
    {
        if (fn == null) return;
        byte[] tag = Utf8(handle.Tag);
        fixed (byte* p = tag) fn((long)handle.Handle, p, tag.Length);
    }

    public override void CommitNativeViewLayouts(IReadOnlyList<OhosNativeViewSlotLayout> batch)
    {
        if (_callbacks.CommitNativeViewLayouts == null || batch is null || batch.Count == 0) return;

        // 所有 tag 拼进一块缓冲区，一次固定即可得到各自的指针
        var tags = new byte[batch.Count][];
        int total = 0;
        for (int i = 0; i < batch.Count; i++)
        {
            tags[i] = Utf8(batch[i].Handle.Tag);
            total += tags[i].Length;
        }
        var tagBuffer = new byte[Math.Max(1, total)];
        var items = new OhosNativeViewSlotLayoutNative[batch.Count];
        fixed (byte* tagBase = tagBuffer)
        fixed (OhosNativeViewSlotLayoutNative* pItems = items)
        {
            int offset = 0;
            for (int i = 0; i < batch.Count; i++)
            {
                var slot = batch[i];
                var layout = slot.Layout;
                tags[i].CopyTo(tagBuffer, offset);
                ref var item = ref pItems[i];
                item.Handle = (long)slot.Handle.Handle;
                item.TagUtf8 = tags[i].Length > 0 ? tagBase + offset : null;
                item.TagLength = tags[i].Length;
                item.X = layout.Bounds.X;
                item.Y = layout.Bounds.Y;
                item.Width = layout.Bounds.Width;
                item.Height = layout.Bounds.Height;
                item.ClipX = layout.ClipRect.X;
                item.ClipY = layout.ClipRect.Y;
                item.ClipWidth = layout.ClipRect.Width;
                item.ClipHeight = layout.ClipRect.Height;
                item.RadiusTopLeft = layout.ClipRadius.TopLeft;
                item.RadiusTopRight = layout.ClipRadius.TopRight;
                item.RadiusBottomRight = layout.ClipRadius.BottomRight;
                item.RadiusBottomLeft = layout.ClipRadius.BottomLeft;
                item.ZOrder = layout.ZOrder;
                item.IsVisible = Bool(layout.IsVisible);
                item.RenderScale = layout.RenderScale;
                offset += tags[i].Length;
            }
            _callbacks.CommitNativeViewLayouts(pItems, items.Length);
        }
    }

    // ---------- 拖放 ----------

    public override bool StartDragDrop(OhosDragStartRequest request)
    {
        if (_callbacks.StartDragDrop == null) return false;
        byte[] text = Utf8(request.Text);
        byte[] html = Utf8(request.Html);
        byte[] files = Utf8(request.FilePaths.Count > 0 ? string.Join('\n', request.FilePaths) : null);
        fixed (byte* pText = text)
        fixed (byte* pHtml = html)
        fixed (byte* pFiles = files)
        {
            return _callbacks.StartDragDrop(
                text.Length > 0 ? pText : null, text.Length,
                html.Length > 0 ? pHtml : null, html.Length,
                files.Length > 0 ? pFiles : null, files.Length,
                (int)request.AllowedEffects) != 0;
        }
    }

    // ---------- 菜单栏 / 托盘 ----------

    public override void SetWindowMenuBar(int windowId, string menuJson)
    {
        if (_callbacks.SetWindowMenuBar == null) return;
        byte[] json = Utf8(menuJson);
        fixed (byte* p = json) _callbacks.SetWindowMenuBar(windowId, p, json.Length);
    }

    public override void ShowTrayIcon(int trayId, string tooltip, string? menuJson)
    {
        if (_callbacks.ShowTrayIcon == null) return;
        byte[] tip = Utf8(tooltip);
        byte[] menu = Utf8(menuJson);
        fixed (byte* pTip = tip)
        fixed (byte* pMenu = menu)
        {
            _callbacks.ShowTrayIcon(trayId, pTip, tip.Length, menu.Length > 0 ? pMenu : null, menu.Length);
        }
    }

    public override void UpdateTrayIcon(int trayId, string tooltip, bool visible, string? menuJson)
    {
        if (_callbacks.UpdateTrayIcon == null) return;
        byte[] tip = Utf8(tooltip);
        byte[] menu = Utf8(menuJson);
        fixed (byte* pTip = tip)
        fixed (byte* pMenu = menu)
        {
            _callbacks.UpdateTrayIcon(trayId, pTip, tip.Length, Bool(visible), menu.Length > 0 ? pMenu : null, menu.Length);
        }
    }

    public override void HideTrayIcon(int trayId)
    {
        if (_callbacks.HideTrayIcon != null) _callbacks.HideTrayIcon(trayId);
    }

    public override void SetTrayIconImage(int trayId, OhosImagePayload? image)
    {
        if (_callbacks.SetTrayIconImage == null) return;
        if (image is null)
        {
            _callbacks.SetTrayIconImage(trayId, 0, 0, null, 0);
            return;
        }
        fixed (byte* p = image.Rgba) _callbacks.SetTrayIconImage(trayId, image.Width, image.Height, p, image.Rgba.Length);
    }

    // ---------- 系统通知 ----------

    public override Task<NotificationPermission> GetNotificationPermissionAsync() =>
        BeginNotificationPermission(_callbacks.QueryNotificationPermission);

    public override Task<NotificationPermission> RequestNotificationPermissionAsync() =>
        BeginNotificationPermission(_callbacks.RequestNotificationPermission);

    Task<NotificationPermission> BeginNotificationPermission(delegate* unmanaged[Cdecl]<int, void> fn)
    {
        if (fn == null) return Task.FromResult(NotificationPermission.Unsupported);
        var (requestId, task) = OhosNotificationPermissionRequests.Begin();
        IntPtr fnPtr = (IntPtr)fn;
        RunOnMainThread(() => ((delegate* unmanaged[Cdecl]<int, void>)fnPtr)(requestId));
        return task;
    }

    public override bool PublishNotification(OhosNotificationPayload notification)
    {
        if (_callbacks.PublishNotification == null || notification is null) return false;
        byte[] json = Utf8(notification.ToJson());
        var icon = notification.LargeIcon;
        fixed (byte* pJson = json)
        fixed (byte* pIcon = icon?.Rgba)
        {
            return _callbacks.PublishNotification(
                pJson, json.Length,
                icon?.Width ?? 0, icon?.Height ?? 0,
                pIcon, icon?.Rgba.Length ?? 0) != 0;
        }
    }

    public override void CancelNotification(int nativeId)
    {
        if (_callbacks.CancelNotification != null) _callbacks.CancelNotification(nativeId);
    }

    public override void CancelAllNotifications()
    {
        if (_callbacks.CancelAllNotifications != null) _callbacks.CancelAllNotifications();
    }

    // ---------- 工具 ----------

    static byte Bool(bool value) => value ? (byte)1 : (byte)0;

    static byte[] Utf8(string? value) => string.IsNullOrEmpty(value) ? Array.Empty<byte>() : Encoding.UTF8.GetBytes(value);

    /// <summary>NAPI 只能在主线程调用：异步 API 可能在后台线程被调用，此时投递到鸿蒙主线程。</summary>
    void RunOnMainThread(Action action)
    {
        var dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Post(action);
    }
}

/// <summary>NativeAOT C ABI 导出函数：接收 <see cref="OhosHostCallbacks.RequestClipboardText"/> 的读取结果。</summary>
public static class OhosClipboardExports
{
    /// <summary>
    /// 宿主读取系统剪贴板后调用：<paramref name="hasText"/> 为 0 表示没有文本或读取失败。
    /// 已结束挂起的读取返回 1；没有挂起的读取返回 0。
    /// </summary>
    [UnmanagedCallersOnly(EntryPoint = "awaui_ohos_clipboard_text_result", CallConvs = new[] { typeof(CallConvCdecl) })]
    public static unsafe byte ClipboardTextResult(byte* utf8, int byteLength, byte hasText)
    {
        string? text = hasText == 0
            ? null
            : utf8 != null && byteLength > 0 ? Encoding.UTF8.GetString(utf8, byteLength) : string.Empty;
        return OhosHostCallbacksBridge.CompletePendingClipboardRead(text) ? (byte)1 : (byte)0;
    }
}
