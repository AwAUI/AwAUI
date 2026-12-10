using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.MacOS.Interop;
using AwAUI.Platform;
using static AwAUI.MacOS.Interop.ObjC;

namespace AwAUI.MacOS;

/// <summary>macOS 通知纯逻辑辅助（跨平台可单测，不依赖 AppKit / UserNotifications 运行时）。</summary>
internal static class MacNotificationLogic
{
    public const string DefaultActionIdentifier = "com.apple.UNNotificationDefaultActionIdentifier";
    public const string DismissActionIdentifier = "com.apple.UNNotificationDismissActionIdentifier";
    public const string PayloadUserInfoKey = "awaui_payload";

    public static string NormalizeIdentifier(string? requestedId, ref int sequence) =>
        string.IsNullOrWhiteSpace(requestedId)
            ? "awaui-mac-notif-" + Interlocked.Increment(ref sequence).ToString(CultureInfo.InvariantCulture)
            : requestedId!;

    /// <summary>解析 UNNotificationResponse 的 actionIdentifier：区分关闭、点击主体与自定义按钮。</summary>
    public static (bool IsDismiss, string? ActionId) ClassifyResponseAction(string? actionIdentifier)
    {
        if (string.Equals(actionIdentifier, DismissActionIdentifier, StringComparison.Ordinal))
            return (true, null);
        if (string.IsNullOrEmpty(actionIdentifier) ||
            string.Equals(actionIdentifier, DefaultActionIdentifier, StringComparison.Ordinal))
            return (false, null);
        return (false, actionIdentifier);
    }

    /// <summary>将 UNAuthorizationStatus（0=NotDetermined, 1=Denied, 2=Authorized, 3=Provisional, 4=Ephemeral）映射为统一枚举。</summary>
    public static NotificationPermission MapAuthorizationStatus(long status) => status switch
    {
        0 => NotificationPermission.NotDetermined,
        1 => NotificationPermission.Denied,
        2 or 3 or 4 => NotificationPermission.Granted,
        _ => NotificationPermission.Unsupported,
    };
}

/// <summary>
/// macOS 系统通知实现：直接通过 ObjC Runtime 调用 <c>UNUserNotificationCenter</c>（UserNotifications.framework）。
/// <para>
/// 在无 <c>.app</c> Bundle 标识的裸 CLI 进程中自动跳过中心初始化并返回 <see cref="NotificationPermission.Unsupported"/>，
/// 避免 Apple 框架抛出不可捕获的 <c>NSInternalInconsistencyException</c>。
/// </para>
/// </summary>
internal sealed unsafe class MacNotificationService : NotificationService, IDisposable
{
    const string FrameworkPath = "/System/Library/Frameworks/UserNotifications.framework/UserNotifications";
    const string DelegateClassName = "AwAUIUNNotificationDelegate";
    const ulong AuthOptions = (1UL << 0) | (1UL << 1) | (1UL << 2); // Badge | Sound | Alert
    const ulong PresentOptions = (1UL << 0) | (1UL << 1) | (1UL << 3) | (1UL << 4); // Badge | Sound | List | Banner
    const ulong ActionOptionDestructive = 1UL << 1;
    const ulong ActionOptionForeground = 1UL << 2;
    const ulong CategoryOptionCustomDismiss = 1UL << 0;
    const long NSBitmapImageFileTypePNG = 4;

    [StructLayout(LayoutKind.Sequential)]
    struct BlockDescriptor
    {
        public UIntPtr Reserved;
        public UIntPtr Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BlockLiteral
    {
        public IntPtr Isa;
        public int Flags;
        public int Reserved;
        public IntPtr Invoke;
        public IntPtr Descriptor;
    }

    static readonly object s_initGate = new();
    static bool s_frameworkAttempted;
    static bool s_frameworkLoaded;
    static bool s_delegateClassRegistered;
    static IntPtr s_globalBlockIsa;
    static IntPtr s_blockDescriptor;
    static MacNotificationService? s_activeService;

    // 供异步授权/状态查询块使用的全局单发完成源（按顺序序列化调用）
    static readonly object s_authGate = new();
    static TaskCompletionSource<NotificationPermission>? s_pendingPermissionTcs;
    static TaskCompletionSource<NotificationPermission>? s_pendingRequestTcs;

    readonly MacPlatform _platform;
    readonly object _gate = new();
    readonly Dictionary<string, string?> _payloads = new(StringComparer.Ordinal);
    readonly Dictionary<string, IntPtr> _categories = new(StringComparer.Ordinal);
    readonly List<string> _tempIconFiles = new();
    readonly bool _supported;
    readonly IntPtr _center;
    readonly IntPtr _delegate;
    int _nextId;
    bool _disposed;

    public MacNotificationService(MacPlatform platform)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.OSX) || !HasValidAppBundle() || !EnsureFrameworkLoaded())
        {
            _supported = false;
            return;
        }

        var pool = objc_autoreleasePoolPush();
        try
        {
            var centerCls = TryClass("UNUserNotificationCenter");
            if (centerCls == IntPtr.Zero) return;
            _center = Retain(Send(centerCls, Sel("currentNotificationCenter")));
            if (_center == IntPtr.Zero) return;

            EnsureDelegateClass();
            s_activeService = this;
            var delCls = TryClass(DelegateClassName);
            if (delCls != IntPtr.Zero)
            {
                _delegate = Send(Send(delCls, Sel("alloc")), Sel("init"));
                if (_delegate != IntPtr.Zero)
                    SendVoid(_center, Sel("setDelegate:"), _delegate);
            }
            _supported = true;
        }
        catch
        {
            _supported = false;
        }
        finally
        {
            objc_autoreleasePoolPop(pool);
        }
    }

    public override NotificationCapabilities Capabilities => _supported
        ? NotificationCapabilities.Actions |
          NotificationCapabilities.Icon |
          NotificationCapabilities.Subtitle |
          NotificationCapabilities.Silent |
          NotificationCapabilities.UpdateById |
          NotificationCapabilities.CloseById |
          NotificationCapabilities.PermissionRequest
        : NotificationCapabilities.None;

    public override Task<NotificationPermission> GetPermissionAsync()
    {
        if (!_supported || _disposed || _center == IntPtr.Zero || s_globalBlockIsa == IntPtr.Zero)
            return Task.FromResult(NotificationPermission.Unsupported);

        var tcs = new TaskCompletionSource<NotificationPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (s_authGate)
            s_pendingPermissionTcs = tcs;

        var block = new BlockLiteral
        {
            Isa = s_globalBlockIsa,
            Flags = 1 << 28, // BLOCK_IS_GLOBAL
            Reserved = 0,
            Invoke = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>)&OnNotificationSettingsCallback,
            Descriptor = s_blockDescriptor,
        };
        SendVoid(_center, Sel("getNotificationSettingsWithCompletionHandler:"), (IntPtr)(&block));
        return tcs.Task;
    }

    public override Task<NotificationPermission> RequestPermissionAsync()
    {
        if (!_supported || _disposed || _center == IntPtr.Zero || s_globalBlockIsa == IntPtr.Zero)
            return Task.FromResult(NotificationPermission.Unsupported);

        var tcs = new TaskCompletionSource<NotificationPermission>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (s_authGate)
            s_pendingRequestTcs = tcs;

        var block = new BlockLiteral
        {
            Isa = s_globalBlockIsa,
            Flags = 1 << 28,
            Reserved = 0,
            Invoke = (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, byte, IntPtr, void>)&OnAuthorizationRequestCallback,
            Descriptor = s_blockDescriptor,
        };
        SendVoidULongPtr(_center, Sel("requestAuthorizationWithOptions:completionHandler:"), AuthOptions, (IntPtr)(&block));
        return tcs.Task;
    }

    public override Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        if (!_supported || _disposed || _center == IntPtr.Zero)
            return Task.FromResult<string?>(null);

        string id = MacNotificationLogic.NormalizeIdentifier(request.Id, ref _nextId);
        lock (_gate)
            _payloads[id] = request.Payload;

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void PostNative()
        {
            if (_disposed) { tcs.TrySetResult(null); return; }
            var pool = objc_autoreleasePoolPush();
            try
            {
                var contentCls = Class("UNMutableNotificationContent");
                if (contentCls == IntPtr.Zero) { tcs.TrySetResult(null); return; }

                IntPtr content = Send(Send(contentCls, Sel("alloc")), Sel("init"));
                try
                {
                    SetNsString(content, "setTitle:", request.Title ?? "");
                    if (!string.IsNullOrEmpty(request.Subtitle))
                        SetNsString(content, "setSubtitle:", request.Subtitle!);
                    SetNsString(content, "setBody:", request.Body ?? "");

                    if (!request.Silent)
                    {
                        var soundCls = Class("UNNotificationSound");
                        if (soundCls != IntPtr.Zero)
                        {
                            IntPtr sound = Send(soundCls, Sel("defaultSound"));
                            if (sound != IntPtr.Zero) SendVoid(content, Sel("setSound:"), sound);
                        }
                    }

                    if (request.Payload is not null)
                    {
                        IntPtr key = NewString(MacNotificationLogic.PayloadUserInfoKey);
                        IntPtr val = NewString(request.Payload);
                        IntPtr dict = Send(Class("NSDictionary"), Sel("dictionaryWithObject:forKey:"), val, key);
                        if (dict != IntPtr.Zero) SendVoid(content, Sel("setUserInfo:"), dict);
                        Release(val);
                        Release(key);
                    }

                    if (request.Actions.Count > 0)
                    {
                        string categoryId = RegisterCategory(id, request.Actions);
                        SetNsString(content, "setCategoryIdentifier:", categoryId);
                    }

                    if (request.Icon is { IsDisposed: false, Width: > 0, Height: > 0 } bmp)
                        AttachIcon(content, id, bmp);

                    IntPtr nsId = NewString(id);
                    try
                    {
                        IntPtr reqObj = Send(Class("UNNotificationRequest"),
                            Sel("requestWithIdentifier:content:trigger:"), nsId, content, IntPtr.Zero);
                        if (reqObj == IntPtr.Zero) { tcs.TrySetResult(null); return; }
                        SendVoid(_center, Sel("addNotificationRequest:withCompletionHandler:"), reqObj, IntPtr.Zero);
                        tcs.TrySetResult(id);
                    }
                    finally
                    {
                        Release(nsId);
                    }
                }
                finally
                {
                    Release(content);
                }
            }
            catch
            {
                tcs.TrySetResult(null);
            }
            finally
            {
                objc_autoreleasePoolPop(pool);
            }
        }

        if (_platform.Dispatcher.CheckAccess()) PostNative();
        else _platform.Dispatcher.Post(PostNative);
        return tcs.Task;
    }

    public override Task CloseAsync(string notificationId)
    {
        if (!_supported || _disposed || _center == IntPtr.Zero || string.IsNullOrEmpty(notificationId))
            return Task.CompletedTask;

        lock (_gate) _payloads.Remove(notificationId);

        void Remove()
        {
            if (_disposed) return;
            var pool = objc_autoreleasePoolPush();
            try
            {
                IntPtr nsId = NewString(notificationId);
                IntPtr arr = Send(Class("NSArray"), Sel("arrayWithObject:"), nsId);
                SendVoid(_center, Sel("removeDeliveredNotificationsWithIdentifiers:"), arr);
                SendVoid(_center, Sel("removePendingNotificationRequestsWithIdentifiers:"), arr);
                Release(nsId);
            }
            catch { }
            finally { objc_autoreleasePoolPop(pool); }
        }

        if (_platform.Dispatcher.CheckAccess()) Remove();
        else _platform.Dispatcher.Post(Remove);
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        if (!_supported || _disposed || _center == IntPtr.Zero) return Task.CompletedTask;
        lock (_gate) _payloads.Clear();

        void Clear()
        {
            if (_disposed) return;
            var pool = objc_autoreleasePoolPush();
            try
            {
                Send(_center, Sel("removeAllDeliveredNotifications"));
                Send(_center, Sel("removeAllPendingNotificationRequests"));
            }
            catch { }
            finally { objc_autoreleasePoolPop(pool); }
        }

        if (_platform.Dispatcher.CheckAccess()) Clear();
        else _platform.Dispatcher.Post(Clear);
        return Task.CompletedTask;
    }

    string RegisterCategory(string notificationId, IList<NotificationAction> actions)
    {
        string catId = "awaui.cat." + notificationId;
        var actionCls = Class("UNNotificationAction");
        var catCls = Class("UNNotificationCategory");
        if (actionCls == IntPtr.Zero || catCls == IntPtr.Zero) return catId;

        IntPtr actionArr = Send(Class("NSMutableArray"), Sel("arrayWithCapacity:"), (IntPtr)actions.Count);
        for (int i = 0; i < actions.Count; i++)
        {
            var act = actions[i];
            IntPtr aid = NewString(act.Id);
            IntPtr title = NewString(act.Title);
            ulong opts = ActionOptionForeground | (act.IsDestructive ? ActionOptionDestructive : 0UL);
            IntPtr unAction = SendPtrPtrULong(actionCls, Sel("actionWithIdentifier:title:options:"), aid, title, opts);
            if (unAction != IntPtr.Zero) SendVoid(actionArr, Sel("addObject:"), unAction);
            Release(title);
            Release(aid);
        }

        IntPtr emptyArr = Send(Class("NSArray"), Sel("array"));
        IntPtr nsCatId = NewString(catId);
        IntPtr category = SendPtrPtrPtrULong(catCls,
            Sel("categoryWithIdentifier:actions:intentIdentifiers:options:"),
            nsCatId, actionArr, emptyArr, CategoryOptionCustomDismiss);
        Release(nsCatId);

        if (category != IntPtr.Zero)
        {
            lock (_gate)
            {
                if (_categories.TryGetValue(catId, out var old) && old != IntPtr.Zero) Release(old);
                _categories[catId] = Retain(category);
                IntPtr set = Send(Class("NSMutableSet"), Sel("setWithCapacity:"), (IntPtr)_categories.Count);
                foreach (var c in _categories.Values) SendVoid(set, Sel("addObject:"), c);
                SendVoid(_center, Sel("setNotificationCategories:"), set);
            }
        }
        return catId;
    }

    void AttachIcon(IntPtr content, string notificationId, Bitmap bitmap)
    {
        IntPtr cg = MacImages.CreateCGImage(bitmap);
        if (cg == IntPtr.Zero) return;
        try
        {
            IntPtr rep = Send(Send(Class("NSBitmapImageRep"), Sel("alloc")), Sel("initWithCGImage:"), cg);
            if (rep == IntPtr.Zero) return;
            try
            {
                IntPtr pngData = Send(rep, Sel("representationUsingType:properties:"), NSBitmapImageFileTypePNG, IntPtr.Zero);
                if (pngData == IntPtr.Zero) return;
                ulong len = SendULong(pngData, Sel("length"));
                IntPtr bytesPtr = Send(pngData, Sel("bytes"));
                if (len == 0 || bytesPtr == IntPtr.Zero) return;

                var bytes = new byte[(int)Math.Min(len, int.MaxValue)];
                Marshal.Copy(bytesPtr, bytes, 0, bytes.Length);
                string tempPath = Path.Combine(Path.GetTempPath(), $"awaui-notif-{Guid.NewGuid():N}.png");
                File.WriteAllBytes(tempPath, bytes);
                lock (_gate) _tempIconFiles.Add(tempPath);

                IntPtr nsPath = NewString(tempPath);
                IntPtr url = Send(Class("NSURL"), Sel("fileURLWithPath:"), nsPath);
                Release(nsPath);
                if (url == IntPtr.Zero) return;

                IntPtr attId = NewString(notificationId + "-icon");
                IntPtr attachment = Send(Class("UNNotificationAttachment"),
                    Sel("attachmentWithIdentifier:URL:options:error:"), attId, url, IntPtr.Zero, IntPtr.Zero);
                Release(attId);
                if (attachment != IntPtr.Zero)
                {
                    IntPtr arr = Send(Class("NSArray"), Sel("arrayWithObject:"), attachment);
                    SendVoid(content, Sel("setAttachments:"), arr);
                }
            }
            finally { Release(rep); }
        }
        catch { }
        finally { CG.CGImageRelease(cg); }
    }

    static void SetNsString(IntPtr target, string selector, string value)
    {
        IntPtr ns = NewString(value);
        SendVoid(target, Sel(selector), ns);
        Release(ns);
    }

    static bool HasValidAppBundle()
    {
        try
        {
            IntPtr mainBundle = Send(Class("NSBundle"), Sel("mainBundle"));
            if (mainBundle == IntPtr.Zero) return false;
            IntPtr bid = Send(mainBundle, Sel("bundleIdentifier"));
            return bid != IntPtr.Zero && !string.IsNullOrEmpty(GetString(bid));
        }
        catch
        {
            return false;
        }
    }

    static bool EnsureFrameworkLoaded()
    {
        lock (s_initGate)
        {
            if (s_frameworkAttempted) return s_frameworkLoaded;
            s_frameworkAttempted = true;
            s_frameworkLoaded = NativeLibrary.TryLoad(FrameworkPath, out _);
            if (s_frameworkLoaded && NativeLibrary.TryLoad("/usr/lib/libSystem.B.dylib", out var sysLib))
            {
                if (NativeLibrary.TryGetExport(sysLib, "_NSConcreteGlobalBlock", out var globalIsa))
                    s_globalBlockIsa = globalIsa;
                s_blockDescriptor = Marshal.AllocHGlobal(sizeof(BlockDescriptor));
                *(BlockDescriptor*)s_blockDescriptor = new BlockDescriptor
                {
                    Reserved = UIntPtr.Zero,
                    Size = (UIntPtr)sizeof(BlockLiteral),
                };
            }
            return s_frameworkLoaded;
        }
    }

    static void EnsureDelegateClass()
    {
        lock (s_initGate)
        {
            if (s_delegateClassRegistered) return;
            DefineClass(
                DelegateClassName,
                "NSObject",
                new (string Selector, IntPtr Imp, string Types)[]
                {
                    ("userNotificationCenter:willPresentNotification:withCompletionHandler:",
                        (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&WillPresentImpl, "v@:@@@"),
                    ("userNotificationCenter:didReceiveNotificationResponse:withCompletionHandler:",
                        (IntPtr)(delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, IntPtr, void>)&DidReceiveResponseImpl, "v@:@@@"),
                },
                new[] { "UNUserNotificationCenterDelegate" });
            s_delegateClassRegistered = true;
        }
    }

    void HandleResponse(string notificationId, string? actionIdentifier, string? userInfoPayload)
    {
        if (_disposed) return;
        string? payload = userInfoPayload;
        if (payload is null)
        {
            lock (_gate) _payloads.TryGetValue(notificationId, out payload);
        }

        var (isDismiss, actionId) = MacNotificationLogic.ClassifyResponseAction(actionIdentifier);
        if (isDismiss)
        {
            lock (_gate) _payloads.Remove(notificationId);
            PostToUi(() => OnDismissed(new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.User)));
        }
        else
        {
            PostToUi(() => OnActivated(new NotificationActivatedEventArgs(notificationId, actionId, payload)));
        }
    }

    void PostToUi(Action action)
    {
        if (_disposed) return;
        if (_platform.Dispatcher.CheckAccess()) action();
        else _platform.Dispatcher.Post(() => { if (!_disposed) action(); });
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void WillPresentImpl(IntPtr self, IntPtr sel, IntPtr center, IntPtr notification, IntPtr completionHandler)
    {
        try
        {
            if (completionHandler != IntPtr.Zero)
            {
                IntPtr invokePtr = *(IntPtr*)((byte*)completionHandler + 16);
                if (invokePtr != IntPtr.Zero)
                    ((delegate* unmanaged[Cdecl]<IntPtr, ulong, void>)invokePtr)(completionHandler, PresentOptions);
            }
        }
        catch { }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void DidReceiveResponseImpl(IntPtr self, IntPtr sel, IntPtr center, IntPtr response, IntPtr completionHandler)
    {
        try
        {
            var svc = s_activeService;
            if (svc is not null && response != IntPtr.Zero)
            {
                IntPtr actionNs = Send(response, Sel("actionIdentifier"));
                string? actionId = actionNs != IntPtr.Zero ? GetString(actionNs) : null;
                IntPtr notification = Send(response, Sel("notification"));
                IntPtr req = notification != IntPtr.Zero ? Send(notification, Sel("request")) : IntPtr.Zero;
                IntPtr idNs = req != IntPtr.Zero ? Send(req, Sel("identifier")) : IntPtr.Zero;
                string notifId = (idNs != IntPtr.Zero ? GetString(idNs) : null) ?? "";

                string? payload = null;
                IntPtr content = req != IntPtr.Zero ? Send(req, Sel("content")) : IntPtr.Zero;
                IntPtr userInfo = content != IntPtr.Zero ? Send(content, Sel("userInfo")) : IntPtr.Zero;
                if (userInfo != IntPtr.Zero)
                {
                    IntPtr key = NewString(MacNotificationLogic.PayloadUserInfoKey);
                    IntPtr val = Send(userInfo, Sel("objectForKey:"), key);
                    if (val != IntPtr.Zero) payload = GetString(val);
                    Release(key);
                }

                svc.HandleResponse(notifId, actionId, payload);
            }
        }
        catch { }
        finally
        {
            try
            {
                if (completionHandler != IntPtr.Zero)
                {
                    IntPtr invokePtr = *(IntPtr*)((byte*)completionHandler + 16);
                    if (invokePtr != IntPtr.Zero)
                        ((delegate* unmanaged[Cdecl]<IntPtr, void>)invokePtr)(completionHandler);
                }
            }
            catch { }
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnNotificationSettingsCallback(IntPtr block, IntPtr settings)
    {
        TaskCompletionSource<NotificationPermission>? tcs;
        lock (s_authGate)
        {
            tcs = s_pendingPermissionTcs;
            s_pendingPermissionTcs = null;
        }
        if (tcs is null) return;
        try
        {
            long status = settings != IntPtr.Zero ? unchecked((long)SendULong(settings, Sel("authorizationStatus"))) : -1;
            tcs.TrySetResult(MacNotificationLogic.MapAuthorizationStatus(status));
        }
        catch
        {
            tcs.TrySetResult(NotificationPermission.Unsupported);
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void OnAuthorizationRequestCallback(IntPtr block, byte granted, IntPtr error)
    {
        TaskCompletionSource<NotificationPermission>? tcs;
        lock (s_authGate)
        {
            tcs = s_pendingRequestTcs;
            s_pendingRequestTcs = null;
        }
        tcs?.TrySetResult(granted != 0 ? NotificationPermission.Granted : NotificationPermission.Denied);
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern void SendVoidULongPtr(IntPtr self, IntPtr sel, ulong a, IntPtr b);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr SendPtrPtrULong(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, ulong c);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    static extern IntPtr SendPtrPtrPtrULong(IntPtr self, IntPtr sel, IntPtr a, IntPtr b, IntPtr c, ulong d);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (ReferenceEquals(s_activeService, this)) s_activeService = null;
        if (_center != IntPtr.Zero)
        {
            try { SendVoid(_center, Sel("setDelegate:"), IntPtr.Zero); } catch { }
            Release(_center);
        }
        if (_delegate != IntPtr.Zero) Release(_delegate);
        lock (_gate)
        {
            foreach (var c in _categories.Values)
                if (c != IntPtr.Zero) Release(c);
            _categories.Clear();
            foreach (var path in _tempIconFiles)
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            _tempIconFiles.Clear();
            _payloads.Clear();
        }
    }
}
