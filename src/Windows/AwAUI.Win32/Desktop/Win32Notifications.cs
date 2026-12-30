using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>
/// Windows 系统通知实现：
/// <list type="bullet">
/// <item>主路径：纯 COM / WinRT ABI 调用 <c>Windows.UI.Notifications.ToastNotificationManager</c>（零反射、NativeAOT 安全）；
/// 对未打包桌面应用自动注册 <c>HKCU\Software\Classes\AppUserModelId\&lt;aumid&gt;</c>（<c>DisplayName</c> / <c>CustomActivator</c> / 可选 <c>IconUri</c>）
/// 并通过 <c>CoRegisterClassObject</c> 注册 <c>INotificationActivationCallback</c>，同时挂接 <c>IToastNotification</c> 的
/// <c>Activated</c> / <c>Dismissed</c> / <c>Failed</c> 事件；</item>
/// <item>降级路径：未打包进程无法注册有效 AUMID 或 WinRT 不可用时自动无感降级为 <c>Shell_NotifyIconW</c>（<c>NIF_INFO</c>）气泡通知，
/// 并经 <see cref="Win32Platform.BalloonCallback"/> 回传点击与超时关闭事件。</item>
/// </list>
/// </summary>
internal sealed unsafe class Win32NotificationService : NotificationService, IDisposable
{
    const string ToastGroup = "AwAUI";
    const int BalloonIdBase = 0x50000;

    readonly Win32Platform _platform;
    readonly object _gate = new();
    readonly Win32ToastTracker _toastTracker = new();
    readonly Dictionary<string, ActiveToastHandle> _activeToasts = new(StringComparer.Ordinal);
    readonly Dictionary<int, BalloonEntry> _balloons = new();
    readonly Dictionary<string, int> _idToBalloon = new(StringComparer.Ordinal);
    readonly List<string> _tempIconFiles = new();
    readonly ActivatorCallbackSink _activatorSink;

    string? _appUserModelId;
    string? _appDisplayName;
    string? _appIconUri;
    string? _registeredAumid;
    string? _registeredDisplayName;
    bool _registeredExplicitDisplayName;
    string? _registeredIconUri;
    bool _aumidRegistryReady;

    // COM CustomActivator 状态（仅在 UI 线程注册/撤销）
    IntPtr _activatorFactory;
    uint _activatorCookie;
    Guid _registeredActivatorClsid;
    bool _activatorRegistered;

    int _nextId;
    int _nextBalloonId = BalloonIdBase;
    volatile bool _disposed;

    sealed class ActivatorCallbackSink
    {
        volatile Win32NotificationService? _owner;

        public ActivatorCallbackSink(Win32NotificationService owner) => _owner = owner;

        public void Detach() => _owner = null;

        public void Invoke(string? appUserModelId, string? invokedArgs)
        {
            _owner?.OnComActivated(appUserModelId, invokedArgs);
        }
    }

    sealed class ActiveToastHandle
    {
        IntPtr _toast;
        long _activatedToken;
        long _dismissedToken;
        long _failedToken;
        int _detached;

        public ActiveToastHandle(string notificationId, long generation, IntPtr toast, long activatedToken, long dismissedToken, long failedToken)
        {
            NotificationId = notificationId;
            Generation = generation;
            _toast = toast;
            _activatedToken = activatedToken;
            _dismissedToken = dismissedToken;
            _failedToken = failedToken;
        }

        public string NotificationId { get; }
        public long Generation { get; }

        public void DetachAndRelease()
        {
            if (Interlocked.Exchange(ref _detached, 1) != 0) return;
            IntPtr toast = _toast;
            _toast = IntPtr.Zero;
            if (toast == IntPtr.Zero) return;

            try
            {
                if (_activatedToken != 0)
                {
                    var removeActivated = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(IntPtr**)toast)[Win32NotificationLogic.SlotToastRemoveActivated];
                    _ = removeActivated(toast, _activatedToken);
                    _activatedToken = 0;
                }
                if (_dismissedToken != 0)
                {
                    var removeDismissed = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(IntPtr**)toast)[Win32NotificationLogic.SlotToastRemoveDismissed];
                    _ = removeDismissed(toast, _dismissedToken);
                    _dismissedToken = 0;
                }
                if (_failedToken != 0)
                {
                    var removeFailed = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)(*(IntPtr**)toast)[Win32NotificationLogic.SlotToastRemoveFailed];
                    _ = removeFailed(toast, _failedToken);
                    _failedToken = 0;
                }
            }
            catch { }
            finally
            {
                WinRt.Release(toast);
            }
        }
    }

    sealed class BalloonEntry
    {
        public BalloonEntry(int balloonId, string notificationId, string? payload)
        {
            BalloonId = balloonId;
            NotificationId = notificationId;
            Payload = payload;
        }

        public int BalloonId { get; }
        public string NotificationId { get; }
        public string? Payload { get; }
    }

    public Win32NotificationService(Win32Platform platform)
    {
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _activatorSink = new ActivatorCallbackSink(this);
        _platform.BalloonCallback = OnBalloonCallback;

        // 尽早完成未打包应用的 AUMID 注册与 COM CustomActivator 登记：
        // Windows 操作中心异步读取 HKCU\Software\Classes\AppUserModelId\<aumid>，越早写入首条通知越能正确显示应用名称。
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            try { _ = EnsureAumidAndActivatorReady(out _, out _); }
            catch { }
        }
    }

    /// <summary>可选覆盖当前进程的 Application User Model ID（未设置时优先取打包 AUMID、进程显式 AUMID 或 <see cref="DesktopServices.AppId"/>）。</summary>
    public string? AppUserModelId
    {
        get => _appUserModelId;
        set => _appUserModelId = value;
    }

    /// <summary>可选覆盖未打包应用注册到注册表的 <c>DisplayName</c>（未设置时取 <see cref="DesktopServices.AppDisplayName"/> 或程序集名）。</summary>
    public string? AppDisplayName
    {
        get => _appDisplayName;
        set => _appDisplayName = value;
    }

    /// <summary>可选覆盖未打包应用注册到注册表的 <c>IconUri</c>（未设置时取 <see cref="DesktopServices.AppIconUri"/>）。</summary>
    public string? AppIconUri
    {
        get => _appIconUri;
        set => _appIconUri = value;
    }

    /// <summary>诊断与冒烟测试：COM CustomActivator 是否已通过 <c>CoRegisterClassObject</c> 注册。</summary>
    internal bool IsActivatorRegistered => _activatorRegistered;

    /// <summary>诊断与冒烟测试：当前解析出的通知 AUMID 与打包标志。</summary>
    internal (string Aumid, bool IsPackaged) ResolveIdentity() => ResolveAumidAndPackageState();

    public override NotificationCapabilities Capabilities =>
        NotificationCapabilities.Actions |
        NotificationCapabilities.Icon |
        NotificationCapabilities.Subtitle |
        NotificationCapabilities.Silent |
        NotificationCapabilities.UpdateById |
        NotificationCapabilities.CloseById;

    public override Task<NotificationPermission> GetPermissionAsync() =>
        Task.FromResult(RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? NotificationPermission.Granted
            : NotificationPermission.Unsupported);

    public override Task<string?> ShowAsync(NotificationRequest request, CancellationToken cancellationToken = default)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return Task.FromResult<string?>(null);

        string id = Win32NotificationLogic.NormalizeId(request.Id, ref _nextId);
        string? iconUri = TryWriteTempIcon(request.Icon);

        if (TryShowWinRtToast(id, request, iconUri))
            return Task.FromResult<string?>(id);

        // 无有效 AUMID 或 WinRT 不可用时，无感降级为 Shell_NotifyIconW 气泡通知
        return ShowBalloonFallbackAsync(id, request);
    }

    public override Task CloseAsync(string notificationId)
    {
        if (_disposed || string.IsNullOrEmpty(notificationId) || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return Task.CompletedTask;

        _ = TryRemoveWinRtToast(notificationId);
        DetachActiveToastById(notificationId);
        if (_toastTracker.TryDismissProgrammatic(notificationId) is { } dismissed)
            DispatchDismissed(dismissed);
        RemoveBalloonById(notificationId, emitDismissed: true);
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        if (_disposed || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return Task.CompletedTask;

        TryClearWinRtToasts();
        DetachAllActiveToasts();
        foreach (var dismissed in _toastTracker.ClearAll())
            DispatchDismissed(dismissed);

        string[] ids;
        lock (_gate)
            ids = new List<string>(_idToBalloon.Keys).ToArray();
        for (int i = 0; i < ids.Length; i++)
            RemoveBalloonById(ids[i], emitDismissed: true);
        return Task.CompletedTask;
    }

    // ------------------------------------------------------------ AUMID 与 COM 激活器注册

    (string Aumid, bool IsPackaged) ResolveAumidAndPackageState()
    {
        string? packagedAumid = null;
        if (string.IsNullOrWhiteSpace(_appUserModelId))
            packagedAumid = TryGetPackagedAumid();

        string? explicitProcessAumid = null;
        if (string.IsNullOrWhiteSpace(_appUserModelId) && string.IsNullOrWhiteSpace(packagedAumid))
            explicitProcessAumid = TryGetProcessExplicitAumid();

        string? desktopAppId = null;
        try { desktopAppId = DesktopServices.AppId; } catch { }

        return Win32NotificationLogic.ResolveAumid(
            _appUserModelId,
            packagedAumid,
            explicitProcessAumid,
            desktopAppId,
            ResolveDefaultDisplayName());
    }

    static string? TryGetPackagedAumid()
    {
        try
        {
            uint len = 256;
            char* buf = stackalloc char[(int)len];
            int hr = GetCurrentApplicationUserModelId(&len, buf);
            if (hr == 0 && len > 1)
                return new string(buf, 0, (int)len - 1);
        }
        catch { }
        return null;
    }

    static string? TryGetProcessExplicitAumid()
    {
        char* appId = null;
        try
        {
            if (Shell32.GetCurrentProcessExplicitAppUserModelID(out appId) >= 0 && appId != null)
            {
                string value = new string(appId);
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }
        catch { }
        finally
        {
            if (appId != null)
            {
                try { Ole32.CoTaskMemFree((IntPtr)appId); } catch { }
            }
        }
        return null;
    }

    static string? ResolveDefaultDisplayName()
    {
        try
        {
            string? name = Assembly.GetEntryAssembly()?.GetName().Name;
            if (!string.IsNullOrWhiteSpace(name)) return name;
        }
        catch { }
        try
        {
            string? proc = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(proc)) return proc;
        }
        catch { }
        string friendly = AppDomain.CurrentDomain.FriendlyName;
        return string.IsNullOrWhiteSpace(friendly) ? null : friendly;
    }

    /// <summary>
    /// 确保未打包应用已在 HKCU 注册 AUMID 与 <c>CustomActivator</c> 并向 COM 登记 <c>IClassFactory</c>。
    /// 打包应用直接返回 true（由 MSIX 清单提供身份）。未打包应用注册失败且系统未预先注册该 AUMID 时返回 false，
    /// 使 <see cref="TryShowWinRtToast"/> 退回托盘气泡通知而不是静默吞掉。
    /// </summary>
    bool EnsureAumidAndActivatorReady(out string aumid, out bool isPackaged)
    {
        (aumid, isPackaged) = ResolveAumidAndPackageState();
        if (isPackaged)
            return true;

        var (displayName, isExplicitDisplayName) = Win32NotificationLogic.ResolveDisplayName(
            _appDisplayName,
            DesktopServices.AppDisplayName,
            ResolveDefaultDisplayName(),
            aumid);
        string? iconUri = !string.IsNullOrWhiteSpace(_appIconUri) ? _appIconUri!.Trim() : DesktopServices.AppIconUri;
        Guid clsid = Win32NotificationLogic.ComputeActivatorClsid(aumid);

        bool needRegistryUpdate;
        lock (_gate)
        {
            needRegistryUpdate = !_aumidRegistryReady
                || !string.Equals(_registeredAumid, aumid, StringComparison.Ordinal)
                || !string.Equals(_registeredDisplayName, displayName, StringComparison.Ordinal)
                || _registeredExplicitDisplayName != isExplicitDisplayName
                || !string.Equals(_registeredIconUri, iconUri, StringComparison.Ordinal);
        }

        bool registryOk;
        if (needRegistryUpdate)
        {
            registryOk = EnsureAumidRegistryKey(aumid, displayName, isExplicitDisplayName, clsid, iconUri)
                || HasExistingAumidRegistration(aumid);

            lock (_gate)
            {
                _registeredAumid = aumid;
                _registeredDisplayName = displayName;
                _registeredExplicitDisplayName = isExplicitDisplayName;
                _registeredIconUri = iconUri;
                _aumidRegistryReady = registryOk;
            }
        }
        else
        {
            lock (_gate) registryOk = _aumidRegistryReady;
        }

        if (registryOk)
            EnsureComActivatorRegistered(clsid);

        return registryOk;
    }

    static bool EnsureAumidRegistryKey(string aumid, string displayName, bool isExplicitDisplayName, Guid activatorClsid, string? iconUri)
    {
        string subKey = Win32NotificationLogic.AumidRegistrySubKey(aumid);
        IntPtr key = IntPtr.Zero;
        try
        {
            fixed (char* pSubKey = subKey)
            {
                int rc = Advapi32.RegCreateKeyExW(
                    Advapi32.HKEY_CURRENT_USER,
                    pSubKey,
                    0,
                    null,
                    0,
                    Advapi32.KEY_READ | Advapi32.KEY_WRITE,
                    IntPtr.Zero,
                    out key,
                    out _);
                if (rc != 0 || key == IntPtr.Zero)
                    return false;
            }

            string? existingDisplayName = TryReadRegistryString(key, "DisplayName");
            bool shouldWriteDisplayName = string.IsNullOrWhiteSpace(existingDisplayName)
                || (isExplicitDisplayName && !string.Equals(existingDisplayName, displayName, StringComparison.Ordinal));
            if (shouldWriteDisplayName && !TryWriteRegistryString(key, "DisplayName", displayName))
                return false;

            string clsidText = Win32NotificationLogic.FormatClsid(activatorClsid);
            string? existingActivator = TryReadRegistryString(key, "CustomActivator");
            // Preserve a custom activator registered by the application installer.
            if (string.IsNullOrWhiteSpace(existingActivator))
                _ = TryWriteRegistryString(key, "CustomActivator", clsidText);

            if (!string.IsNullOrWhiteSpace(iconUri))
            {
                string? existingIcon = TryReadRegistryString(key, "IconUri");
                if (!string.Equals(existingIcon, iconUri, StringComparison.Ordinal))
                    _ = TryWriteRegistryString(key, "IconUri", iconUri!);
            }

            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (key != IntPtr.Zero)
                _ = Advapi32.RegCloseKey(key);
        }
    }

    static bool HasExistingAumidRegistration(string aumid)
    {
        string subKey = Win32NotificationLogic.AumidRegistrySubKey(aumid);
        return HasDisplayNameInRoot(Advapi32.HKEY_CURRENT_USER, subKey)
            || HasDisplayNameInRoot(Advapi32.HKEY_LOCAL_MACHINE, subKey);
    }

    static bool HasDisplayNameInRoot(IntPtr root, string subKey)
    {
        IntPtr key = IntPtr.Zero;
        try
        {
            fixed (char* pSubKey = subKey)
            {
                if (Advapi32.RegOpenKeyExW(root, pSubKey, 0, Advapi32.KEY_READ, out key) != 0 || key == IntPtr.Zero)
                    return false;
            }
            return !string.IsNullOrWhiteSpace(TryReadRegistryString(key, "DisplayName"));
        }
        catch
        {
            return false;
        }
        finally
        {
            if (key != IntPtr.Zero) _ = Advapi32.RegCloseKey(key);
        }
    }

    static string? TryReadRegistryString(IntPtr key, string valueName)
    {
        fixed (char* pName = valueName)
        {
            uint size = 0;
            if (Advapi32.RegQueryValueExW(key, pName, IntPtr.Zero, out uint type, null, ref size) != 0)
                return null;
            if ((type != Advapi32.REG_SZ && type != Advapi32.REG_EXPAND_SZ) || size < sizeof(char) || size > 65536)
                return null;

            byte[] buffer = new byte[size];
            fixed (byte* pBuf = buffer)
            {
                if (Advapi32.RegQueryValueExW(key, pName, IntPtr.Zero, out type, pBuf, ref size) != 0)
                    return null;
                int chars = (int)(size / sizeof(char));
                while (chars > 0 && ((char*)pBuf)[chars - 1] == '\0')
                    chars--;
                return chars > 0 ? new string((char*)pBuf, 0, chars) : string.Empty;
            }
        }
    }

    static bool TryWriteRegistryString(IntPtr key, string valueName, string value)
    {
        fixed (char* pName = valueName)
        fixed (char* pValue = value)
        {
            uint byteCount = checked((uint)((value.Length + 1) * sizeof(char)));
            return Advapi32.RegSetValueExW(key, pName, 0, Advapi32.REG_SZ, (byte*)pValue, byteCount) == 0;
        }
    }

    void EnsureComActivatorRegistered(Guid clsid)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_activatorRegistered && _registeredActivatorClsid == clsid) return;
        }

        if (_platform.Dispatcher.CheckAccess())
            RegisterComActivatorOnUiThread(clsid);
        else
            _platform.Dispatcher.Post(() => RegisterComActivatorOnUiThread(clsid));
    }

    void RegisterComActivatorOnUiThread(Guid clsid)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_activatorRegistered && _registeredActivatorClsid == clsid) return;
        }

        RevokeComActivator();

        IntPtr factory = IntPtr.Zero;
        uint cookie = 0;
        try
        {
            // UI 线程运行 Win32 消息循环，初始化 STA 后 COM 会通过该线程消息泵派发跨进程激活请求
            _ = _platform.EnsureOleInitialized();

            factory = Win32NotificationComObjects.CreateActivatorClassFactory(_activatorSink.Invoke);
            Guid targetClsid = clsid;
            int hr = Ole32.CoRegisterClassObject(ref targetClsid, factory, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE, out cookie);
            if (hr < 0)
            {
                Win32NotificationComObjects.Release(factory);
                return;
            }

            bool racedWithDispose;
            lock (_gate)
            {
                racedWithDispose = _disposed;
                if (!racedWithDispose)
                {
                    _activatorFactory = factory;
                    _activatorCookie = cookie;
                    _registeredActivatorClsid = clsid;
                    _activatorRegistered = true;
                }
            }

            if (racedWithDispose)
            {
                try { _ = Ole32.CoRevokeClassObject(cookie); } catch { }
                try { Win32NotificationComObjects.Release(factory); } catch { }
            }
        }
        catch
        {
            if (cookie != 0)
                try { _ = Ole32.CoRevokeClassObject(cookie); } catch { }
            if (factory != IntPtr.Zero)
                try { Win32NotificationComObjects.Release(factory); } catch { }
        }
    }

    void RevokeComActivator()
    {
        uint cookie;
        IntPtr factory;
        lock (_gate)
        {
            cookie = _activatorCookie;
            factory = _activatorFactory;
            _activatorCookie = 0;
            _activatorFactory = IntPtr.Zero;
            _activatorRegistered = false;
            _registeredActivatorClsid = Guid.Empty;
        }

        if (cookie != 0)
        {
            try { _ = Ole32.CoRevokeClassObject(cookie); } catch { }
        }
        if (factory != IntPtr.Zero)
        {
            try { Win32NotificationComObjects.Release(factory); } catch { }
        }
    }

    // ------------------------------------------------------------ WinRT Toast 主路径

    string? TryWriteTempIcon(Bitmap? bitmap)
    {
        if (bitmap is null || bitmap.IsDisposed || bitmap.Width <= 0 || bitmap.Height <= 0)
            return null;
        try
        {
            byte[] bmp = Win32NotificationLogic.EncodeBmp32(bitmap);
            string path = Path.Combine(Path.GetTempPath(), $"awaui-toast-{Guid.NewGuid():N}.bmp");
            File.WriteAllBytes(path, bmp);
            lock (_gate) _tempIconFiles.Add(path);
            return new Uri(path).AbsoluteUri;
        }
        catch
        {
            return null;
        }
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern void RoUninitialize();

    bool TryShowWinRtToast(string notificationId, NotificationRequest request, string? iconFileUri)
    {
        if (!EnsureAumidAndActivatorReady(out string aumid, out bool isPackaged))
            return false;

        IntPtr xmlDoc = IntPtr.Zero;
        IntPtr xmlDocIo = IntPtr.Zero;
        IntPtr toastFactory = IntPtr.Zero;
        IntPtr toast = IntPtr.Zero;
        IntPtr toast2 = IntPtr.Zero;
        IntPtr mgrStatics = IntPtr.Zero;
        IntPtr notifier = IntPtr.Zero;
        ActiveToastHandle? handle = null;
        long generation = 0;
        bool initialized = false;
        try
        {
            initialized = WinRt.RoInitialize(0) >= 0; // RO_INIT_SINGLETHREADED (RPC_E_CHANGED_MODE 也可继续)

            if (!WinRt.TryActivate("Windows.Data.Xml.Dom.XmlDocument", out xmlDoc)) return false;
            if (!WinRt.TryQueryInterface(xmlDoc, Win32NotificationLogic.IID_IXmlDocumentIO, out xmlDocIo)) return false;

            string xml = Win32NotificationLogic.BuildToastXml(notificationId, request, iconFileUri);
            IntPtr hXml = WinRt.CreateHString(xml);
            try
            {
                // IXmlDocumentIO::LoadXml is vtable slot 6
                var loadXml = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)xmlDocIo)[6];
                if (loadXml(xmlDocIo, hXml) < 0) return false;
            }
            finally { WinRt.DeleteHString(hXml); }

            if (!WinRt.TryGetActivationFactory("Windows.UI.Notifications.ToastNotification", Win32NotificationLogic.IID_IToastNotificationFactory, out toastFactory))
                return false;

            // IToastNotificationFactory::CreateToastNotification is vtable slot 6
            var createToast = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)toastFactory)[6];
            if (createToast(toastFactory, xmlDoc, &toast) < 0 || toast == IntPtr.Zero) return false;

            if (WinRt.TryQueryInterface(toast, Win32NotificationLogic.IID_IToastNotification2, out toast2))
            {
                IntPtr hTag = WinRt.CreateHString(notificationId);
                IntPtr hGroup = WinRt.CreateHString(ToastGroup);
                try
                {
                    var putTag = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)toast2)[Win32NotificationLogic.SlotToastPutTag];
                    var putGroup = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)toast2)[Win32NotificationLogic.SlotToastPutGroup];
                    if (putTag(toast2, hTag) < 0 || putGroup(toast2, hGroup) < 0) return false;
                }
                finally
                {
                    WinRt.DeleteHString(hGroup);
                    WinRt.DeleteHString(hTag);
                }
            }

            if (!WinRt.TryGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", Win32NotificationLogic.IID_IToastNotificationManagerStatics, out mgrStatics))
                return false;

            if (isPackaged)
            {
                var createNotifier = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)mgrStatics)[Win32NotificationLogic.SlotCreateToastNotifier];
                if (createNotifier(mgrStatics, &notifier) < 0 || notifier == IntPtr.Zero) return false;
            }
            else
            {
                IntPtr hAumid = WinRt.CreateHString(aumid);
                try
                {
                    var createNotifierWithId = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)mgrStatics)[Win32NotificationLogic.SlotCreateToastNotifierWithId];
                    if (createNotifierWithId(mgrStatics, hAumid, &notifier) < 0 || notifier == IntPtr.Zero) return false;
                }
                finally { WinRt.DeleteHString(hAumid); }
            }

            // 在 Show 之前登记状态并挂接 WinRT Activated / Dismissed / Failed 事件，避免竞态丢事件
            generation = _toastTracker.Register(notificationId, request.Payload);
            handle = AttachToastEvents(notificationId, generation, toast);
            // Keep the factory reference until Show returns. Concurrent Close/replace
            // can release the handle as soon as it is published.
            var addRef = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)toast)[1];
            _ = addRef(toast);

            ActiveToastHandle? replaced = null;
            lock (_gate)
            {
                if (_activeToasts.TryGetValue(notificationId, out var prev))
                    replaced = prev;
                _activeToasts[notificationId] = handle;
            }
            replaced?.DetachAndRelease();

            var show = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)notifier)[Win32NotificationLogic.SlotToastNotifierShow];
            if (show(notifier, toast) >= 0)
                return true;

            // Show 失败：回滚句柄与状态记录
            _toastTracker.MarkFailed(notificationId, generation);
            DetachActiveToast(notificationId, generation, asyncCleanup: false);
            return false;
        }
        catch
        {
            if (generation != 0)
            {
                _toastTracker.MarkFailed(notificationId, generation);
                DetachActiveToast(notificationId, generation, asyncCleanup: false);
            }
            else
            {
                handle?.DetachAndRelease();
            }
            return false;
        }
        finally
        {
            WinRt.Release(notifier);
            WinRt.Release(mgrStatics);
            WinRt.Release(toast2);
            WinRt.Release(toast);
            WinRt.Release(toastFactory);
            WinRt.Release(xmlDocIo);
            WinRt.Release(xmlDoc);
            if (initialized) RoUninitialize();
        }
    }

    ActiveToastHandle AttachToastEvents(string notificationId, long generation, IntPtr toast)
    {
        long activatedToken = 0;
        long dismissedToken = 0;
        long failedToken = 0;

        IntPtr activatedHandler = IntPtr.Zero;
        IntPtr dismissedHandler = IntPtr.Zero;
        IntPtr failedHandler = IntPtr.Zero;
        try
        {
            activatedHandler = Win32NotificationComObjects.CreateTypedEventHandler(
                Win32NotificationLogic.IID_ToastActivatedHandler,
                (_, args) => OnWinRtActivated(notificationId, generation, args));
            var addActivated = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)(*(IntPtr**)toast)[Win32NotificationLogic.SlotToastAddActivated];
            if (addActivated(toast, activatedHandler, &activatedToken) < 0)
                activatedToken = 0;

            dismissedHandler = Win32NotificationComObjects.CreateTypedEventHandler(
                Win32NotificationLogic.IID_ToastDismissedHandler,
                (_, args) => OnWinRtDismissed(notificationId, generation, args));
            var addDismissed = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)(*(IntPtr**)toast)[Win32NotificationLogic.SlotToastAddDismissed];
            if (addDismissed(toast, dismissedHandler, &dismissedToken) < 0)
                dismissedToken = 0;

            failedHandler = Win32NotificationComObjects.CreateTypedEventHandler(
                Win32NotificationLogic.IID_ToastFailedHandler,
                (_, _) => OnWinRtFailed(notificationId, generation));
            var addFailed = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)(*(IntPtr**)toast)[Win32NotificationLogic.SlotToastAddFailed];
            if (addFailed(toast, failedHandler, &failedToken) < 0)
                failedToken = 0;
        }
        catch { }
        finally
        {
            Win32NotificationComObjects.Release(failedHandler);
            Win32NotificationComObjects.Release(dismissedHandler);
            Win32NotificationComObjects.Release(activatedHandler);
        }

        return new ActiveToastHandle(notificationId, generation, toast, activatedToken, dismissedToken, failedToken);
    }

    internal bool TryRemoveWinRtToast(string notificationId)
    {
        IntPtr statics2 = IntPtr.Zero;
        IntPtr history = IntPtr.Zero;
        bool initialized = false;
        try
        {
            initialized = WinRt.RoInitialize(0) >= 0;
            if (!WinRt.TryGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", Win32NotificationLogic.IID_IToastNotificationManagerStatics2, out statics2))
                return false;
            var getHistory = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)statics2)[Win32NotificationLogic.SlotManagerGetHistory];
            if (getHistory(statics2, &history) < 0 || history == IntPtr.Zero) return false;

            var (aumid, isPackaged) = ResolveAumidAndPackageState();
            IntPtr hTag = WinRt.CreateHString(notificationId);
            IntPtr hGroup = WinRt.CreateHString(ToastGroup);
            IntPtr hAumid = isPackaged ? IntPtr.Zero : WinRt.CreateHString(aumid);
            try
            {
                if (isPackaged)
                {
                    var removeGrouped = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)history)[Win32NotificationLogic.SlotHistoryRemoveGroupedTag];
                    return removeGrouped(history, hTag, hGroup) >= 0;
                }
                else
                {
                    // IToastNotificationHistory::RemoveGroupedTagWithId 是 vtable 槽位 8（槽位 10 是单参数 Remove(tag)）
                    var removeWithId = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)history)[Win32NotificationLogic.SlotHistoryRemoveGroupedTagWithId];
                    return removeWithId(history, hTag, hGroup, hAumid) >= 0;
                }
            }
            finally
            {
                WinRt.DeleteHString(hAumid);
                WinRt.DeleteHString(hGroup);
                WinRt.DeleteHString(hTag);
            }
        }
        catch { return false; }
        finally
        {
            WinRt.Release(history);
            WinRt.Release(statics2);
            if (initialized) RoUninitialize();
        }
    }

    internal bool TryClearWinRtToasts()
    {
        IntPtr statics2 = IntPtr.Zero;
        IntPtr history = IntPtr.Zero;
        bool initialized = false;
        try
        {
            initialized = WinRt.RoInitialize(0) >= 0;
            if (!WinRt.TryGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", Win32NotificationLogic.IID_IToastNotificationManagerStatics2, out statics2))
                return false;
            var getHistory = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)statics2)[Win32NotificationLogic.SlotManagerGetHistory];
            if (getHistory(statics2, &history) < 0 || history == IntPtr.Zero) return false;

            var (aumid, isPackaged) = ResolveAumidAndPackageState();
            if (isPackaged)
            {
                var clear = (delegate* unmanaged[Stdcall]<IntPtr, int>)(*(IntPtr**)history)[Win32NotificationLogic.SlotHistoryClear];
                return clear(history) >= 0;
            }

            IntPtr hAumid = WinRt.CreateHString(aumid);
            try
            {
                var clearWithId = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)history)[Win32NotificationLogic.SlotHistoryClearWithId];
                return clearWithId(history, hAumid) >= 0;
            }
            finally { WinRt.DeleteHString(hAumid); }
        }
        catch { return false; }
        finally
        {
            WinRt.Release(history);
            WinRt.Release(statics2);
            if (initialized) RoUninitialize();
        }
    }

    // ------------------------------------------------------------ WinRT / COM 回调路由

    void OnComActivated(string? appUserModelId, string? invokedArgs)
    {
        if (_disposed) return;
        var args = _toastTracker.TryActivateFromCom(invokedArgs);
        if (args is null) return;

        DetachActiveToastById(args.NotificationId, asyncCleanup: true);
        DispatchActivated(args);
    }

    void OnWinRtActivated(string notificationId, long generation, IntPtr argsPtr)
    {
        if (_disposed) return;
        string? invokedArgs = null;
        if (argsPtr != IntPtr.Zero && WinRt.TryQueryInterface(argsPtr, Win32NotificationLogic.IID_IToastActivatedEventArgs, out IntPtr activatedArgs))
        {
            try { invokedArgs = WinRt.GetHString(activatedArgs, Win32NotificationLogic.SlotToastActivatedGetArguments); }
            finally { WinRt.Release(activatedArgs); }
        }

        var args = _toastTracker.TryActivateFromWinRt(notificationId, generation, invokedArgs);
        DetachActiveToast(notificationId, generation, asyncCleanup: true);
        if (args is not null)
            DispatchActivated(args);
    }

    void OnWinRtDismissed(string notificationId, long generation, IntPtr argsPtr)
    {
        if (_disposed) return;
        int rawReason = -1;
        if (argsPtr != IntPtr.Zero)
        {
            try
            {
                var getReason = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)(*(IntPtr**)argsPtr)[Win32NotificationLogic.SlotToastDismissedGetReason];
                int r;
                if (getReason(argsPtr, &r) >= 0) rawReason = r;
            }
            catch { }
        }

        var reason = Win32NotificationLogic.MapToastDismissalReason(rawReason);
        var args = _toastTracker.TryDismissFromWinRt(notificationId, generation, reason);
        DetachActiveToast(notificationId, generation, asyncCleanup: true);
        if (args is not null)
            DispatchDismissed(args);
    }

    void OnWinRtFailed(string notificationId, long generation)
    {
        if (_disposed) return;
        _toastTracker.MarkFailed(notificationId, generation);
        DetachActiveToast(notificationId, generation, asyncCleanup: true);
    }

    void DispatchActivated(NotificationActivatedEventArgs args)
    {
        if (_disposed) return;
        void Raise()
        {
            if (!_disposed) OnActivated(args);
        }
        if (_platform.Dispatcher.CheckAccess()) Raise();
        else _platform.Dispatcher.Post(Raise);
    }

    void DispatchDismissed(NotificationDismissedEventArgs args)
    {
        if (_disposed) return;
        void Raise()
        {
            if (!_disposed) OnDismissed(args);
        }
        if (_platform.Dispatcher.CheckAccess()) Raise();
        else _platform.Dispatcher.Post(Raise);
    }

    void DetachActiveToast(string notificationId, long generation, bool asyncCleanup)
    {
        ActiveToastHandle? handle = null;
        lock (_gate)
        {
            if (_activeToasts.TryGetValue(notificationId, out var existing) && existing.Generation == generation)
            {
                _activeToasts.Remove(notificationId);
                handle = existing;
            }
        }
        if (handle is null) return;
        if (asyncCleanup) ScheduleDetach(handle);
        else handle.DetachAndRelease();
    }

    void DetachActiveToastById(string notificationId, bool asyncCleanup = false)
    {
        ActiveToastHandle? handle = null;
        lock (_gate)
        {
            if (_activeToasts.TryGetValue(notificationId, out var existing))
            {
                _activeToasts.Remove(notificationId);
                handle = existing;
            }
        }
        if (handle is null) return;
        if (asyncCleanup) ScheduleDetach(handle);
        else handle.DetachAndRelease();
    }

    void DetachAllActiveToasts()
    {
        ActiveToastHandle[] handles;
        lock (_gate)
        {
            if (_activeToasts.Count == 0) return;
            handles = new ActiveToastHandle[_activeToasts.Count];
            _activeToasts.Values.CopyTo(handles, 0);
            _activeToasts.Clear();
        }
        for (int i = 0; i < handles.Length; i++)
            handles[i].DetachAndRelease();
    }

    void ScheduleDetach(ActiveToastHandle handle)
    {
        if (_disposed)
        {
            handle.DetachAndRelease();
            return;
        }
        // 避免在 WinRT 回调栈上同步 remove_* / Release 触发内部事件锁重入
        _platform.Dispatcher.Post(handle.DetachAndRelease);
    }

    // ------------------------------------------------------------ Shell_NotifyIconW 气泡降级路径

    Task<string?> ShowBalloonFallbackAsync(string notificationId, NotificationRequest request)
    {
        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        void PostBalloon()
        {
            if (_disposed) { tcs.TrySetResult(null); return; }
            try
            {
                IntPtr hwnd = _platform.TrayWindow;
                if (hwnd == IntPtr.Zero) { tcs.TrySetResult(null); return; }

                int balloonId;
                bool existed;
                lock (_gate)
                {
                    if (_idToBalloon.TryGetValue(notificationId, out balloonId))
                    {
                        existed = true;
                    }
                    else
                    {
                        balloonId = Interlocked.Increment(ref _nextBalloonId);
                        _idToBalloon[notificationId] = balloonId;
                        existed = false;
                    }
                    _balloons[balloonId] = new BalloonEntry(balloonId, notificationId, request.Payload);
                }

                string title = Win32NotificationLogic.Truncate(request.Title, Win32NotificationLogic.MaxBalloonTitleChars);
                string bodyRaw = string.IsNullOrWhiteSpace(request.Subtitle)
                    ? (request.Body ?? "")
                    : request.Subtitle + "\n" + (request.Body ?? "");
                string body = Win32NotificationLogic.Truncate(bodyRaw, Win32NotificationLogic.MaxBalloonBodyChars);

                var data = default(NOTIFYICONDATAW);
                data.cbSize = (uint)sizeof(NOTIFYICONDATAW);
                data.hWnd = hwnd;
                data.uID = (uint)balloonId;
                data.uCallbackMessage = WM_AWAUI_TRAY;
                data.hIcon = User32.LoadIconW(IntPtr.Zero, new IntPtr(IDI_APPLICATION));
                data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_INFO;
                data.dwInfoFlags = Win32NotificationLogic.MapBalloonFlags(request);
                CopyChars(data.szInfoTitle, 64, title);
                CopyChars(data.szInfo, 256, body);

                int ok = Shell32.Shell_NotifyIconW(existed ? NIM_MODIFY : NIM_ADD, &data);
                tcs.TrySetResult(ok != 0 ? notificationId : null);
            }
            catch
            {
                tcs.TrySetResult(null);
            }
        }

        if (_platform.Dispatcher.CheckAccess()) PostBalloon();
        else _platform.Dispatcher.Post(PostBalloon);
        return tcs.Task;
    }

    void OnBalloonCallback(int balloonId, int code)
    {
        if (_disposed) return;
        BalloonEntry? entry;
        lock (_gate)
            _balloons.TryGetValue(balloonId, out entry);
        if (entry is null) return;

        switch ((uint)code)
        {
            case NIN_BALLOONUSERCLICK:
                RemoveBalloonById(entry.NotificationId, emitDismissed: false);
                OnActivated(new NotificationActivatedEventArgs(entry.NotificationId, null, entry.Payload));
                break;
            case NIN_BALLOONTIMEOUT:
                RemoveBalloonById(entry.NotificationId, emitDismissed: false);
                OnDismissed(new NotificationDismissedEventArgs(entry.NotificationId, NotificationDismissReason.Expired));
                break;
            case NIN_BALLOONHIDE:
                RemoveBalloonById(entry.NotificationId, emitDismissed: false);
                OnDismissed(new NotificationDismissedEventArgs(entry.NotificationId, NotificationDismissReason.User));
                break;
        }
    }

    void RemoveBalloonById(string notificationId, bool emitDismissed)
    {
        int balloonId;
        lock (_gate)
        {
            if (!_idToBalloon.TryGetValue(notificationId, out balloonId)) return;
            _idToBalloon.Remove(notificationId);
            _balloons.Remove(balloonId);
        }

        void Delete()
        {
            try
            {
                var data = default(NOTIFYICONDATAW);
                data.cbSize = (uint)sizeof(NOTIFYICONDATAW);
                data.hWnd = _platform.TrayWindow;
                data.uID = (uint)balloonId;
                Shell32.Shell_NotifyIconW(NIM_DELETE, &data);
            }
            catch { }
            if (emitDismissed && !_disposed)
                OnDismissed(new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.Programmatic));
        }

        if (_platform.Dispatcher.CheckAccess()) Delete();
        else _platform.Dispatcher.Post(Delete);
    }

    static void CopyChars(char* dst, int capacity, string text)
    {
        int len = Math.Min(text.Length, capacity - 1);
        for (int i = 0; i < len; i++) dst[i] = text[i];
        dst[len] = '\0';
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern int GetCurrentApplicationUserModelId(uint* applicationUserModelIdLength, char* applicationUserModelId);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activatorSink.Detach();
        _platform.BalloonCallback = null;
        RevokeComActivator();
        DetachAllActiveToasts();
        lock (_gate)
        {
            foreach (string path in _tempIconFiles)
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            _tempIconFiles.Clear();
            _balloons.Clear();
            _idToBalloon.Clear();
        }
    }
}
