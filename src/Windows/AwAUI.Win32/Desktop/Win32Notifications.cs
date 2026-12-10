using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.Win32.Interop;
using static AwAUI.Win32.Interop.Const;

namespace AwAUI.Win32;

/// <summary>Windows 系统通知纯逻辑（Toast XML 生成/转义、动作解析、气泡降级标志映射，跨平台可单测）。</summary>
internal static class Win32NotificationLogic
{
    public const int MaxBalloonTitleChars = 63;
    public const int MaxBalloonBodyChars = 255;
    public const int MaxToastTagChars = 64;

    public static string NormalizeId(string? requestedId, ref int sequence)
    {
        string raw = string.IsNullOrWhiteSpace(requestedId)
            ? "awaui-win-notif-" + Interlocked.Increment(ref sequence).ToString(CultureInfo.InvariantCulture)
            : requestedId!;
        return raw.Length <= MaxToastTagChars ? raw : raw.Substring(0, MaxToastTagChars);
    }

    public static string EscapeXml(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var sb = new StringBuilder(text!.Length + 16);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&apos;"); break;
                default:
                    if (c >= 0x20 || c == '\t' || c == '\n' || c == '\r')
                        sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }

    public static string BuildLaunchArguments(string notificationId, string? actionId = null)
    {
        string idEnc = Uri.EscapeDataString(notificationId ?? "");
        if (string.IsNullOrEmpty(actionId))
            return "awaui:id=" + idEnc;
        return "awaui:id=" + idEnc + "&action=" + Uri.EscapeDataString(actionId!);
    }

    public static (string NotificationId, string? ActionId) ParseActivationArguments(string? args)
    {
        if (string.IsNullOrWhiteSpace(args) || !args!.StartsWith("awaui:", StringComparison.Ordinal))
            return (string.Empty, null);

        string query = args.Substring("awaui:".Length);
        string id = string.Empty;
        string? action = null;
        foreach (string part in query.Split('&'))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string key = part.Substring(0, eq);
            string val = Uri.UnescapeDataString(part.Substring(eq + 1));
            if (key == "id") id = val;
            else if (key == "action" && val.Length > 0) action = val;
        }
        return (id, action);
    }

    public static string BuildToastXml(string notificationId, NotificationRequest request, string? iconFileUri = null)
    {
        var sb = new StringBuilder(256);
        string launch = EscapeXml(BuildLaunchArguments(notificationId));
        sb.Append("<toast launch=\"").Append(launch).Append('"');
        if (request.Urgency == NotificationUrgency.Critical)
            sb.Append(" scenario=\"reminder\"");
        sb.Append("><visual><binding template=\"ToastGeneric\">");

        if (!string.IsNullOrEmpty(request.Title))
            sb.Append("<text>").Append(EscapeXml(request.Title)).Append("</text>");
        if (!string.IsNullOrEmpty(request.Subtitle))
            sb.Append("<text>").Append(EscapeXml(request.Subtitle)).Append("</text>");
        if (!string.IsNullOrEmpty(request.Body))
            sb.Append("<text>").Append(EscapeXml(request.Body)).Append("</text>");

        if (!string.IsNullOrEmpty(iconFileUri))
        {
            sb.Append("<image placement=\"appLogoOverride\" src=\"")
              .Append(EscapeXml(iconFileUri))
              .Append("\"/>");
        }

        sb.Append("</binding></visual>");

        if (request.Actions.Count > 0)
        {
            sb.Append("<actions>");
            int count = Math.Min(request.Actions.Count, 5); // Windows Toast 最多支持 5 个按钮
            for (int i = 0; i < count; i++)
            {
                var act = request.Actions[i];
                sb.Append("<action content=\"")
                  .Append(EscapeXml(act.Title))
                  .Append("\" arguments=\"")
                  .Append(EscapeXml(BuildLaunchArguments(notificationId, act.Id)))
                  .Append("\" activationType=\"foreground\"/>");
            }
            sb.Append("</actions>");
        }

        if (request.Silent)
            sb.Append("<audio silent=\"true\"/>");

        sb.Append("</toast>");
        return sb.ToString();
    }

    public static uint MapBalloonFlags(NotificationRequest request)
    {
        uint flags = request.Urgency switch
        {
            NotificationUrgency.Critical => NIIF_ERROR,
            NotificationUrgency.Low => NIIF_NONE,
            _ => NIIF_INFO,
        };
        if (request.Silent) flags |= NIIF_NOSOUND;
        return flags;
    }

    public static string Truncate(string? text, int maxChars)
    {
        if (string.IsNullOrEmpty(text) || maxChars <= 0) return string.Empty;
        return text!.Length <= maxChars ? text : text.Substring(0, maxChars);
    }

    /// <summary>将非预乘 RGBA8 编码为 32-bit BGRA BMP（用于 Toast 本地临时图标，零外部编解码依赖）。</summary>
    public static byte[] EncodeBmp32(Bitmap bitmap)
    {
        int w = bitmap.Width;
        int h = bitmap.Height;
        byte[] rgba = bitmap.ToRgbaUnpremultiplied();
        int pixelBytes = checked(w * h * 4);
        int fileSize = 54 + pixelBytes;
        var bmp = new byte[fileSize];

        // BITMAPFILEHEADER (14 bytes)
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        WriteInt32Le(bmp, 2, fileSize);
        WriteInt32Le(bmp, 10, 54);

        // BITMAPINFOHEADER (40 bytes)
        WriteInt32Le(bmp, 14, 40);
        WriteInt32Le(bmp, 18, w);
        WriteInt32Le(bmp, 22, -h); // top-down
        bmp[26] = 1; // planes
        bmp[28] = 32; // bpp
        WriteInt32Le(bmp, 34, pixelBytes);

        int dst = 54;
        for (int i = 0; i < pixelBytes; i += 4)
        {
            bmp[dst++] = rgba[i + 2]; // B
            bmp[dst++] = rgba[i + 1]; // G
            bmp[dst++] = rgba[i];     // R
            bmp[dst++] = rgba[i + 3]; // A
        }
        return bmp;
    }

    static void WriteInt32Le(byte[] buf, int offset, int value)
    {
        buf[offset] = (byte)(value & 0xFF);
        buf[offset + 1] = (byte)((value >> 8) & 0xFF);
        buf[offset + 2] = (byte)((value >> 16) & 0xFF);
        buf[offset + 3] = (byte)((value >> 24) & 0xFF);
    }
}

/// <summary>
/// Windows 系统通知实现：
/// <list type="bullet">
/// <item>主路径：纯 COM / WinRT ABI 调用 <c>Windows.UI.Notifications.ToastNotificationManager</c>（零反射、NativeAOT 安全）；</item>
/// <item>降级路径：未打包进程无有效 AUMID 或 WinRT 不可用时自动无感降级为 <c>Shell_NotifyIconW</c>（<c>NIF_INFO</c>）气泡通知，
/// 并经 <see cref="Win32Platform.BalloonCallback"/> 回传点击与超时关闭事件。</item>
/// </list>
/// </summary>
internal sealed unsafe class Win32NotificationService : NotificationService, IDisposable
{
    const string ToastGroup = "AwAUI";
    const int BalloonIdBase = 0x50000;

    // WinRT IIDs
    static readonly Guid IID_IXmlDocumentIO = new("6CD0E74E-EE65-4489-9EBF-CA43E87BA637");
    static readonly Guid IID_IToastNotificationManagerStatics = new("50AC103F-D235-4598-BBEF-98FE4D1A3AD4");
    static readonly Guid IID_IToastNotificationManagerStatics2 = new("7AB93C52-0E48-4750-BA9D-1A4113981847");
    static readonly Guid IID_IToastNotificationFactory = new("04124B20-82C6-4229-B109-FD9ED4662B53");
    static readonly Guid IID_IToastNotification2 = new("9DFB9FD1-143A-490E-90BF-B9FBA7132DE7");

    readonly Win32Platform _platform;
    readonly object _gate = new();
    readonly Dictionary<int, BalloonEntry> _balloons = new();
    readonly Dictionary<string, int> _idToBalloon = new(StringComparer.Ordinal);
    readonly List<string> _tempIconFiles = new();
    string? _appUserModelId;
    int _nextId;
    int _nextBalloonId = BalloonIdBase;
    bool _disposed;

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
        _platform.BalloonCallback = OnBalloonCallback;
    }

    /// <summary>可选覆盖当前进程的 Application User Model ID（未设置时优先取打包 AUMID，再回退进程名）。</summary>
    public string? AppUserModelId
    {
        get => _appUserModelId;
        set => _appUserModelId = value;
    }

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

        TryRemoveWinRtToast(notificationId);
        RemoveBalloonById(notificationId, emitDismissed: true);
        return Task.CompletedTask;
    }

    public override Task ClearAllAsync()
    {
        if (_disposed || !RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return Task.CompletedTask;

        TryClearWinRtToasts();
        string[] ids;
        lock (_gate)
            ids = new List<string>(_idToBalloon.Keys).ToArray();
        for (int i = 0; i < ids.Length; i++)
            RemoveBalloonById(ids[i], emitDismissed: true);
        return Task.CompletedTask;
    }

    string ResolveAumid()
    {
        if (!string.IsNullOrWhiteSpace(_appUserModelId)) return _appUserModelId!;
        try
        {
            uint len = 256;
            char* buf = stackalloc char[(int)len];
            int hr = GetCurrentApplicationUserModelId(&len, buf);
            if (hr == 0 && len > 1)
                return new string(buf, 0, (int)len - 1);
        }
        catch
        {
        }

        string name = AppDomain.CurrentDomain.FriendlyName;
        return string.IsNullOrWhiteSpace(name) ? "AwAUI.App" : name;
    }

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

    bool TryShowWinRtToast(string notificationId, NotificationRequest request, string? iconFileUri)
    {
        IntPtr xmlDoc = IntPtr.Zero;
        IntPtr xmlDocIo = IntPtr.Zero;
        IntPtr toastFactory = IntPtr.Zero;
        IntPtr toast = IntPtr.Zero;
        IntPtr toast2 = IntPtr.Zero;
        IntPtr mgrStatics = IntPtr.Zero;
        IntPtr notifier = IntPtr.Zero;
        try
        {
            _ = RoInitialize(0); // RO_INIT_SINGLETHREADED (RPC_E_CHANGED_MODE 也可继续)

            if (!TryActivate("Windows.Data.Xml.Dom.XmlDocument", out xmlDoc)) return false;
            if (!TryQueryInterface(xmlDoc, IID_IXmlDocumentIO, out xmlDocIo)) return false;

            string xml = Win32NotificationLogic.BuildToastXml(notificationId, request, iconFileUri);
            IntPtr hXml = CreateHString(xml);
            try
            {
                // IXmlDocumentIO::LoadXml is vtable slot 6
                var loadXml = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)xmlDocIo)[6];
                if (loadXml(xmlDocIo, hXml) < 0) return false;
            }
            finally { DeleteHString(hXml); }

            if (!TryGetActivationFactory("Windows.UI.Notifications.ToastNotification", IID_IToastNotificationFactory, out toastFactory))
                return false;

            // IToastNotificationFactory::CreateToastNotification is vtable slot 6
            var createToast = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)toastFactory)[6];
            if (createToast(toastFactory, xmlDoc, &toast) < 0 || toast == IntPtr.Zero) return false;

            if (TryQueryInterface(toast, IID_IToastNotification2, out toast2))
            {
                // IToastNotification2::put_Tag (slot 6), put_Group (slot 8)
                IntPtr hTag = CreateHString(notificationId);
                IntPtr hGroup = CreateHString(ToastGroup);
                try
                {
                    var putTag = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)toast2)[6];
                    var putGroup = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)toast2)[8];
                    _ = putTag(toast2, hTag);
                    _ = putGroup(toast2, hGroup);
                }
                finally
                {
                    DeleteHString(hGroup);
                    DeleteHString(hTag);
                }
            }

            if (!TryGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", IID_IToastNotificationManagerStatics, out mgrStatics))
                return false;

            // IToastNotificationManagerStatics::CreateToastNotifierWithId is vtable slot 7
            IntPtr hAumid = CreateHString(ResolveAumid());
            try
            {
                var createNotifier = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)(*(IntPtr**)mgrStatics)[7];
                if (createNotifier(mgrStatics, hAumid, &notifier) < 0 || notifier == IntPtr.Zero) return false;
            }
            finally { DeleteHString(hAumid); }

            // IToastNotifier::Show is vtable slot 6
            var show = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)notifier)[6];
            return show(notifier, toast) >= 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(notifier);
            ReleaseCom(mgrStatics);
            ReleaseCom(toast2);
            ReleaseCom(toast);
            ReleaseCom(toastFactory);
            ReleaseCom(xmlDocIo);
            ReleaseCom(xmlDoc);
        }
    }

    void TryRemoveWinRtToast(string notificationId)
    {
        IntPtr statics2 = IntPtr.Zero;
        IntPtr history = IntPtr.Zero;
        try
        {
            if (!TryGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", IID_IToastNotificationManagerStatics2, out statics2))
                return;
            var getHistory = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)statics2)[6];
            if (getHistory(statics2, &history) < 0 || history == IntPtr.Zero) return;

            IntPtr hTag = CreateHString(notificationId);
            IntPtr hGroup = CreateHString(ToastGroup);
            IntPtr hAumid = CreateHString(ResolveAumid());
            try
            {
                // IToastNotificationHistory::RemoveGroupedTagWithId is vtable slot 10
                var remove = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, IntPtr, int>)(*(IntPtr**)history)[10];
                _ = remove(history, hTag, hGroup, hAumid);
            }
            finally
            {
                DeleteHString(hAumid);
                DeleteHString(hGroup);
                DeleteHString(hTag);
            }
        }
        catch { }
        finally
        {
            ReleaseCom(history);
            ReleaseCom(statics2);
        }
    }

    void TryClearWinRtToasts()
    {
        IntPtr statics2 = IntPtr.Zero;
        IntPtr history = IntPtr.Zero;
        try
        {
            if (!TryGetActivationFactory("Windows.UI.Notifications.ToastNotificationManager", IID_IToastNotificationManagerStatics2, out statics2))
                return;
            var getHistory = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)(*(IntPtr**)statics2)[6];
            if (getHistory(statics2, &history) < 0 || history == IntPtr.Zero) return;

            IntPtr hAumid = CreateHString(ResolveAumid());
            try
            {
                // IToastNotificationHistory::ClearWithId is vtable slot 12
                var clearWithId = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)(*(IntPtr**)history)[12];
                _ = clearWithId(history, hAumid);
            }
            finally { DeleteHString(hAumid); }
        }
        catch { }
        finally
        {
            ReleaseCom(history);
            ReleaseCom(statics2);
        }
    }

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

    static IntPtr CreateHString(string value)
    {
        IntPtr h;
        fixed (char* p = value)
        {
            int hr = WindowsCreateString(p, (uint)value.Length, &h);
            return hr >= 0 ? h : IntPtr.Zero;
        }
    }

    static void DeleteHString(IntPtr h)
    {
        if (h != IntPtr.Zero) _ = WindowsDeleteString(h);
    }

    static bool TryActivate(string activatableClassId, out IntPtr instance)
    {
        instance = IntPtr.Zero;
        IntPtr h = CreateHString(activatableClassId);
        if (h == IntPtr.Zero) return false;
        try
        {
            IntPtr ptr;
            int hr = RoActivateInstance(h, &ptr);
            if (hr >= 0 && ptr != IntPtr.Zero) { instance = ptr; return true; }
            return false;
        }
        finally { DeleteHString(h); }
    }

    static bool TryGetActivationFactory(string activatableClassId, Guid iid, out IntPtr factory)
    {
        factory = IntPtr.Zero;
        IntPtr h = CreateHString(activatableClassId);
        if (h == IntPtr.Zero) return false;
        try
        {
            IntPtr ptr;
            int hr = RoGetActivationFactory(h, &iid, &ptr);
            if (hr >= 0 && ptr != IntPtr.Zero) { factory = ptr; return true; }
            return false;
        }
        finally { DeleteHString(h); }
    }

    static bool TryQueryInterface(IntPtr unk, Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (unk == IntPtr.Zero) return false;
        var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)unk)[0];
        IntPtr ptr;
        if (qi(unk, &iid, &ptr) >= 0 && ptr != IntPtr.Zero) { result = ptr; return true; }
        return false;
    }

    static void ReleaseCom(IntPtr unk)
    {
        if (unk == IntPtr.Zero) return;
        var rel = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)unk)[2];
        _ = rel(unk);
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int RoInitialize(int initType);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int WindowsCreateString(char* sourceString, uint length, IntPtr* hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int RoActivateInstance(IntPtr activatableClassId, IntPtr* instance);

    [DllImport("combase.dll", ExactSpelling = true)]
    static extern int RoGetActivationFactory(IntPtr activatableClassId, Guid* iid, IntPtr* factory);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern int GetCurrentApplicationUserModelId(uint* applicationUserModelIdLength, char* applicationUserModelId);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _platform.BalloonCallback = null;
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
