using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.Platform;

namespace AwAUI.Win32;

/// <summary>
/// Windows 系统通知纯逻辑与手写 COM / WinRT 回调对象（Toast XML、AUMID 解析/规范化、
/// 确定性 CustomActivator CLSID、vtable 槽位常量、Toast 生命周期去重状态机，可在任意平台单测）。
/// </summary>
internal static class Win32NotificationLogic
{
    public const int MaxBalloonTitleChars = 63;
    public const int MaxBalloonBodyChars = 255;
    public const int MaxToastTagChars = 64;
    public const int MaxAumidChars = 128;

    public const string DefaultAumid = "AwAUI.App";
    public const string AumidRegistryPrefix = @"Software\Classes\AppUserModelId\";

    // Shell_NotifyIconW dwInfoFlags（与 Interop/Native.cs 中 NIIF_* 保持一致，便于在跨平台单测项目中独立编译）
    public const uint BalloonFlagNone = 0x00000000;
    public const uint BalloonFlagInfo = 0x00000001;
    public const uint BalloonFlagError = 0x00000003;
    public const uint BalloonFlagNoSound = 0x00000010;

    // ------------------------------------------------------------ WinRT / COM IIDs

    public static readonly Guid IID_IUnknown = new("00000000-0000-0000-C000-000000000046");
    public static readonly Guid IID_IClassFactory = new("00000001-0000-0000-C000-000000000046");
    public static readonly Guid IID_IAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");
    public static readonly Guid IID_INotificationActivationCallback = new("53E31837-6600-4A81-9395-75CFFE746F94");

    public static readonly Guid IID_IXmlDocumentIO = new("6CD0E74E-EE65-4489-9EBF-CA43E87BA637");
    public static readonly Guid IID_IToastNotificationManagerStatics = new("50AC103F-D235-4598-BBEF-98FE4D1A3AD4");
    public static readonly Guid IID_IToastNotificationManagerStatics2 = new("7AB93C52-0E48-4750-BA9D-1A4113981847");
    public static readonly Guid IID_IToastNotificationFactory = new("04124B20-82C6-4229-B109-FD9ED4662B53");
    public static readonly Guid IID_IToastNotification = new("997E2675-059E-4E60-8B06-1760917C8B80");
    public static readonly Guid IID_IToastNotification2 = new("9DFB9FD1-143A-490E-90BF-B9FBA7132DE7");
    public static readonly Guid IID_IToastActivatedEventArgs = new("E3BF92F3-C197-436F-8265-0625824F8DAC");
    public static readonly Guid IID_IToastDismissedEventArgs = new("3F89D935-D9CB-4538-A0F0-FFE7659938F8");
    public static readonly Guid IID_IToastFailedEventArgs = new("35176862-CFD4-44F8-AD64-F500FD896C3B");

    /// <summary>
    /// <c>TypedEventHandler&lt;ToastNotification, Object&gt;</c> 的 IID（WinRT 参数化接口 UUID v5）。
    /// </summary>
    public static readonly Guid IID_ToastActivatedHandler = new("AB54DE2D-97D9-5528-B6AD-105AFE156530");
    public const string ToastActivatedHandlerSignature =
        "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};"
        + "rc(Windows.UI.Notifications.ToastNotification;{997e2675-059e-4e60-8b06-1760917c8b80});"
        + "cinterface(IInspectable))";

    /// <summary>
    /// <c>TypedEventHandler&lt;ToastNotification, ToastDismissedEventArgs&gt;</c> 的 IID（WinRT 参数化接口 UUID v5）。
    /// </summary>
    public static readonly Guid IID_ToastDismissedHandler = new("61C2402F-0ED0-5A18-AB69-59F4AA99A368");
    public const string ToastDismissedHandlerSignature =
        "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};"
        + "rc(Windows.UI.Notifications.ToastNotification;{997e2675-059e-4e60-8b06-1760917c8b80});"
        + "rc(Windows.UI.Notifications.ToastDismissedEventArgs;{3f89d935-d9cb-4538-a0f0-ffe7659938f8}))";

    /// <summary>
    /// <c>TypedEventHandler&lt;ToastNotification, ToastFailedEventArgs&gt;</c> 的 IID（WinRT 参数化接口 UUID v5）。
    /// </summary>
    public static readonly Guid IID_ToastFailedHandler = new("95E3E803-C969-5E3A-9753-EA2AD22A9A33");
    public const string ToastFailedHandlerSignature =
        "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};"
        + "rc(Windows.UI.Notifications.ToastNotification;{997e2675-059e-4e60-8b06-1760917c8b80});"
        + "rc(Windows.UI.Notifications.ToastFailedEventArgs;{35176862-cfd4-44f8-ad64-f500fd896c3b}))";

    // AwAUI 通知 CustomActivator CLSID 的固定 UUID v5 命名空间（不同 AUMID 派生互不冲突的确定性 CLSID）
    static readonly Guid s_activatorNamespace = new("8C4F6B2E-5D91-4E3A-A71C-3F9B2D8E1A40");

    // ------------------------------------------------------------ WinRT vtable 槽位常量（Windows.UI.winmd）

    // IToastNotificationManagerStatics (IInspectable = 0..5)
    public const int SlotCreateToastNotifier = 6;
    public const int SlotCreateToastNotifierWithId = 7;

    // IToastNotifier (IInspectable = 0..5)
    public const int SlotToastNotifierShow = 6;

    // IToastNotification (IInspectable = 0..5)
    public const int SlotToastAddDismissed = 9;
    public const int SlotToastRemoveDismissed = 10;
    public const int SlotToastAddActivated = 11;
    public const int SlotToastRemoveActivated = 12;
    public const int SlotToastAddFailed = 13;
    public const int SlotToastRemoveFailed = 14;

    // IToastNotification2 (IInspectable = 0..5)
    public const int SlotToastPutTag = 6;
    public const int SlotToastPutGroup = 8;

    // IToastActivatedEventArgs / IToastDismissedEventArgs (IInspectable = 0..5)
    public const int SlotToastActivatedGetArguments = 6;
    public const int SlotToastDismissedGetReason = 6;

    // IToastNotificationManagerStatics2 (IInspectable = 0..5)
    public const int SlotManagerGetHistory = 6;

    // IToastNotificationHistory (IInspectable = 0..5)
    // 6: RemoveGroup(group)
    // 7: RemoveGroup(group, applicationId)
    // 8: Remove(tag, group, applicationId)  <-- RemoveGroupedTagWithId
    // 9: Remove(tag, group)                 <-- RemoveGroupedTag
    // 10: Remove(tag)
    // 11: Clear()
    // 12: Clear(applicationId)              <-- ClearWithId
    public const int SlotHistoryRemoveGroupedTagWithId = 8;
    public const int SlotHistoryRemoveGroupedTag = 9;
    public const int SlotHistoryClear = 11;
    public const int SlotHistoryClearWithId = 12;

    // ------------------------------------------------------------ AUMID / DisplayName / CLSID

    /// <summary>
    /// 规范化未打包应用 AUMID：去除首尾空白、替换注册表键/AUMID 非法字符并限制在 128 字符内。
    /// 常规反向 DNS 标识（如 <c>com.example.app</c>）与程序集名保持原样。
    /// </summary>
    public static string SanitizeAumid(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return DefaultAumid;

        string trimmed = candidate!.Trim();
        var sb = new StringBuilder(Math.Min(trimmed.Length, MaxAumidChars));
        for (int i = 0; i < trimmed.Length && sb.Length < MaxAumidChars; i++)
        {
            char c = trimmed[i];
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\' || c == '/')
                sb.Append('.');
            else
                sb.Append(c);
        }

        string cleaned = sb.ToString().Trim('.');
        return cleaned.Length == 0 ? DefaultAumid : cleaned;
    }

    /// <summary>
    /// 解析当前进程用于系统通知的 AUMID 与是否处于 MSIX/AppX 打包环境。
    /// 优先级：显式服务覆盖 &gt; 打包应用 AUMID &gt; 进程显式 AUMID &gt; <see cref="DesktopServices.AppId"/> &gt; 兜底名称。
    /// </summary>
    public static (string Aumid, bool IsPackaged) ResolveAumid(
        string? explicitOverride,
        string? packagedAumid,
        string? processExplicitAumid,
        string? desktopAppId,
        string? fallbackName)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride))
            return (SanitizeAumid(explicitOverride), false);

        if (!string.IsNullOrWhiteSpace(packagedAumid))
            return (packagedAumid!.Trim(), true);

        if (!string.IsNullOrWhiteSpace(processExplicitAumid))
            return (SanitizeAumid(processExplicitAumid), false);

        if (!string.IsNullOrWhiteSpace(desktopAppId))
            return (SanitizeAumid(desktopAppId), false);

        return (SanitizeAumid(fallbackName), false);
    }

    /// <summary>
    /// 解析未打包应用注册表 <c>DisplayName</c>；返回名称以及是否来自调用方显式配置。
    /// 非显式配置时，若注册表中已有非空 <c>DisplayName</c>（例如安装包写入），则保留原值。
    /// </summary>
    public static (string DisplayName, bool IsExplicit) ResolveDisplayName(
        string? explicitOverride,
        string? desktopDisplayName,
        string? fallbackName,
        string aumid)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride))
            return (explicitOverride!.Trim(), true);

        if (!string.IsNullOrWhiteSpace(desktopDisplayName))
            return (desktopDisplayName!.Trim(), true);

        if (!string.IsNullOrWhiteSpace(fallbackName))
            return (fallbackName!.Trim(), false);

        return (string.IsNullOrWhiteSpace(aumid) ? DefaultAumid : aumid.Trim(), false);
    }

    /// <summary>返回当前用户在 HKCU 下注册 AUMID 的子键路径。</summary>
    public static string AumidRegistrySubKey(string aumid) => AumidRegistryPrefix + SanitizeAumid(aumid);

    /// <summary>
    /// 由 AUMID 派生确定性的 <c>CustomActivator</c> CLSID（RFC 4122 UUID v5 / SHA-1，大小写无关）。
    /// 不同 AwAUI 应用各自拥有独立 CLSID，避免同时运行时 COM 激活路由冲突。
    /// </summary>
    public static Guid ComputeActivatorClsid(string aumid)
    {
        string normalized = SanitizeAumid(aumid).ToLowerInvariant();
        byte[] nsBytes = s_activatorNamespace.ToByteArray(bigEndian: true);
        byte[] nameBytes = Encoding.UTF8.GetBytes(normalized);
        byte[] input = new byte[nsBytes.Length + nameBytes.Length];
        Buffer.BlockCopy(nsBytes, 0, input, 0, nsBytes.Length);
        Buffer.BlockCopy(nameBytes, 0, input, nsBytes.Length, nameBytes.Length);

        Span<byte> hash = stackalloc byte[20];
        SHA1.HashData(input, hash);
        Span<byte> guidBytes = hash[..16];
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50); // version 5
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(guidBytes, bigEndian: true);
    }

    /// <summary>将 CLSID 格式化为 Windows 注册表 <c>CustomActivator</c> 要求的带花括号大写字符串。</summary>
    public static string FormatClsid(Guid clsid) => clsid.ToString("B").ToUpperInvariant();

    /// <summary>将 WinRT <c>ToastDismissalReason</c> 枚举值映射为跨平台 <see cref="NotificationDismissReason"/>。</summary>
    public static NotificationDismissReason MapToastDismissalReason(int winRtReason) => winRtReason switch
    {
        0 => NotificationDismissReason.User,         // ToastDismissalReason.UserCanceled
        1 => NotificationDismissReason.Programmatic, // ToastDismissalReason.ApplicationHidden
        2 => NotificationDismissReason.Expired,      // ToastDismissalReason.TimedOut
        _ => NotificationDismissReason.Unknown,
    };

    // ------------------------------------------------------------ Toast XML / 编解码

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
            NotificationUrgency.Critical => BalloonFlagError,
            NotificationUrgency.Low => BalloonFlagNone,
            _ => BalloonFlagInfo,
        };
        if (request.Silent) flags |= BalloonFlagNoSound;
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
/// WinRT Toast 生命周期与事件去重状态机：
/// 协调 COM <c>INotificationActivationCallback</c>、WinRT <c>IToastNotification.Activated / Dismissed / Failed</c>
/// 以及 <c>CloseAsync / ClearAllAsync</c>，保证每条通知的激活与关闭事件不重复、跨代不串台，且横幅超时进入操作中心后点击仍保留 <c>Payload</c>。
/// </summary>
internal sealed class Win32ToastTracker
{
    const int MaxRetainedRecords = 256;

    readonly object _gate = new();
    readonly Dictionary<string, ToastRecord> _records = new(StringComparer.Ordinal);
    long _nextGeneration;

    sealed class ToastRecord
    {
        public ToastRecord(string notificationId, string? payload, long generation)
        {
            NotificationId = notificationId;
            Payload = payload;
            Generation = generation;
        }

        public string NotificationId { get; }
        public string? Payload { get; }
        public long Generation { get; }
        public bool Activated { get; set; }
        public bool Dismissed { get; set; }
        public bool InActionCenter { get; set; }
    }

    public int TrackedCount
    {
        get { lock (_gate) return _records.Count; }
    }

    /// <summary>登记一次新发送（或按同 ID 更新）的 Toast，返回唯一代际编号。</summary>
    public long Register(string notificationId, string? payload)
    {
        lock (_gate)
        {
            long gen = ++_nextGeneration;
            _records[notificationId] = new ToastRecord(notificationId, payload, gen);
            PruneLocked();
            return gen;
        }
    }

    /// <summary>处理来自 COM <c>INotificationActivationCallback::Activate</c> 的点击事件。</summary>
    public NotificationActivatedEventArgs? TryActivateFromCom(string? invokedArgs)
    {
        var (id, actionId) = Win32NotificationLogic.ParseActivationArguments(invokedArgs);
        if (string.IsNullOrEmpty(id))
            return null;

        lock (_gate)
        {
            if (_records.TryGetValue(id, out var rec))
            {
                if (rec.Activated)
                    return null;
                rec.Activated = true;
                rec.InActionCenter = false;
                return new NotificationActivatedEventArgs(id, actionId, rec.Payload);
            }
            // 允许激活此前会话遗留在操作中心里的通知（Payload 不可知，传 null）
            return new NotificationActivatedEventArgs(id, actionId, null);
        }
    }

    /// <summary>处理来自 WinRT <c>IToastNotification.Activated</c> 的点击事件。</summary>
    public NotificationActivatedEventArgs? TryActivateFromWinRt(string notificationId, long generation, string? invokedArgs)
    {
        var (parsedId, actionId) = Win32NotificationLogic.ParseActivationArguments(invokedArgs);
        string effectiveId = string.IsNullOrEmpty(parsedId) ? notificationId : parsedId;

        lock (_gate)
        {
            if (!_records.TryGetValue(notificationId, out var rec) || rec.Generation != generation)
                return null;
            if (rec.Activated)
                return null;
            rec.Activated = true;
            rec.InActionCenter = false;
            return new NotificationActivatedEventArgs(effectiveId, actionId, rec.Payload);
        }
    }

    /// <summary>处理来自 WinRT <c>IToastNotification.Dismissed</c> 的关闭/过期事件。</summary>
    public NotificationDismissedEventArgs? TryDismissFromWinRt(string notificationId, long generation, NotificationDismissReason reason)
    {
        lock (_gate)
        {
            if (!_records.TryGetValue(notificationId, out var rec) || rec.Generation != generation)
                return null;
            if (rec.Activated || rec.Dismissed)
                return null;

            rec.Dismissed = true;
            if (reason == NotificationDismissReason.Expired)
                rec.InActionCenter = true; // 超时进入操作中心：保留记录以便后续点击仍能找回 Payload 并去重
            else
                _records.Remove(notificationId);

            return new NotificationDismissedEventArgs(notificationId, reason);
        }
    }

    /// <summary>处理来自 WinRT <c>IToastNotification.Failed</c> 的失败通知。</summary>
    public void MarkFailed(string notificationId, long generation)
    {
        lock (_gate)
        {
            if (_records.TryGetValue(notificationId, out var rec) && rec.Generation == generation)
                _records.Remove(notificationId);
        }
    }

    /// <summary>处理 <c>CloseAsync</c> 主动撤回；若该通知尚未激活或关闭，返回程序关闭事件参数。</summary>
    public NotificationDismissedEventArgs? TryDismissProgrammatic(string notificationId)
    {
        lock (_gate)
        {
            if (!_records.TryGetValue(notificationId, out var rec))
                return null;
            _records.Remove(notificationId);
            if (rec.Activated || rec.Dismissed)
                return null;
            rec.Dismissed = true;
            return new NotificationDismissedEventArgs(notificationId, NotificationDismissReason.Programmatic);
        }
    }

    /// <summary>处理 <c>ClearAllAsync</c> 全部清空，返回所有仍处于活跃状态的通知的程序关闭事件。</summary>
    public List<NotificationDismissedEventArgs> ClearAll()
    {
        var dismissed = new List<NotificationDismissedEventArgs>();
        lock (_gate)
        {
            foreach (var rec in _records.Values)
            {
                if (!rec.Activated && !rec.Dismissed)
                {
                    rec.Dismissed = true;
                    dismissed.Add(new NotificationDismissedEventArgs(rec.NotificationId, NotificationDismissReason.Programmatic));
                }
            }
            _records.Clear();
        }
        return dismissed;
    }

    void PruneLocked()
    {
        if (_records.Count <= MaxRetainedRecords) return;

        // 优先回收已激活或已关闭的旧记录
        string? oldestKey = null;
        long oldestGen = long.MaxValue;
        foreach (var kv in _records)
        {
            if ((kv.Value.Activated || kv.Value.Dismissed) && kv.Value.Generation < oldestGen)
            {
                oldestGen = kv.Value.Generation;
                oldestKey = kv.Key;
            }
        }
        if (oldestKey is not null)
            _records.Remove(oldestKey);
    }
}

/// <summary>
/// 通知子系统使用的手写 COM / WinRT 对象（零反射、NativeAOT 安全、跨平台可验证 vtable 协议）：
/// <list type="bullet">
/// <item><see cref="CreateActivatorClassFactory"/>：<c>IClassFactory</c>（注册到 <c>CoRegisterClassObject</c>）；</item>
/// <item><see cref="CreateNotificationActivator"/>：<c>INotificationActivationCallback</c>；</item>
/// <item><see cref="CreateTypedEventHandler"/>：WinRT <c>TypedEventHandler&lt;TSender, TArgs&gt;</c>。</item>
/// </list>
/// </summary>
internal static unsafe class Win32NotificationComObjects
{
    public const int S_OK = 0;
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_POINTER = unchecked((int)0x80004003);
    public const int E_FAIL = unchecked((int)0x80004005);
    public const int CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);

    public static IntPtr CreateActivatorClassFactory(Action<string?, string?> onActivated)
        => ClassFactoryCom.Create(onActivated);

    public static IntPtr CreateNotificationActivator(Action<string?, string?> onActivated)
        => NotificationActivatorCom.Create(onActivated);

    public static IntPtr CreateTypedEventHandler(Guid handlerIid, Action<IntPtr, IntPtr> onInvoke)
        => TypedEventHandlerCom.Create(handlerIid, onInvoke);

    public static void Release(IntPtr unk)
    {
        if (unk == IntPtr.Zero) return;
        var rel = (delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)unk)[2];
        _ = rel(unk);
    }

    static class NotificationActivatorCom
    {
        struct Object
        {
            public IntPtr* Vtbl;
            public int RefCount;
            public IntPtr State;
        }

        static readonly IntPtr* s_vtbl = CreateVtbl();

        static IntPtr* CreateVtbl()
        {
            var v = (IntPtr*)NativeMemory.Alloc((nuint)(4 * sizeof(IntPtr)));
            v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
            v[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRef;
            v[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Release;
            v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, char*, char*, IntPtr, uint, int>)&Activate;
            return v;
        }

        public static IntPtr Create(Action<string?, string?> onActivated)
        {
            var obj = (Object*)NativeMemory.Alloc((nuint)sizeof(Object));
            obj->Vtbl = s_vtbl;
            obj->RefCount = 1;
            obj->State = GCHandle.ToIntPtr(GCHandle.Alloc(onActivated));
            return (IntPtr)obj;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int QueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
        {
            if (ppv == null) return E_POINTER;
            if (iid == null) { *ppv = IntPtr.Zero; return E_POINTER; }
            if (*iid == Win32NotificationLogic.IID_IUnknown
                || *iid == Win32NotificationLogic.IID_INotificationActivationCallback)
            {
                Interlocked.Increment(ref ((Object*)self)->RefCount);
                *ppv = self;
                return S_OK;
            }
            *ppv = IntPtr.Zero;
            return E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint AddRef(IntPtr self) => (uint)Interlocked.Increment(ref ((Object*)self)->RefCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint Release(IntPtr self)
        {
            var obj = (Object*)self;
            int count = Interlocked.Decrement(ref obj->RefCount);
            if (count == 0)
            {
                if (obj->State != IntPtr.Zero) GCHandle.FromIntPtr(obj->State).Free();
                NativeMemory.Free(obj);
            }
            return (uint)count;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int Activate(IntPtr self, char* appUserModelId, char* invokedArgs, IntPtr data, uint count)
        {
            try
            {
                IntPtr state = ((Object*)self)->State;
                if (state != IntPtr.Zero && GCHandle.FromIntPtr(state).Target is Action<string?, string?> callback)
                {
                    string? aumid = appUserModelId != null ? new string(appUserModelId) : null;
                    string? args = invokedArgs != null ? new string(invokedArgs) : null;
                    callback(aumid, args);
                }
            }
            catch
            {
                // 禁止把托管异常抛过 COM 边界
            }
            return S_OK;
        }
    }

    static class ClassFactoryCom
    {
        struct Object
        {
            public IntPtr* Vtbl;
            public int RefCount;
            public IntPtr State;
        }

        static readonly IntPtr* s_vtbl = CreateVtbl();

        static IntPtr* CreateVtbl()
        {
            var v = (IntPtr*)NativeMemory.Alloc((nuint)(5 * sizeof(IntPtr)));
            v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
            v[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRef;
            v[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Release;
            v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)&CreateInstance;
            v[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, int, int>)&LockServer;
            return v;
        }

        public static IntPtr Create(Action<string?, string?> onActivated)
        {
            var obj = (Object*)NativeMemory.Alloc((nuint)sizeof(Object));
            obj->Vtbl = s_vtbl;
            obj->RefCount = 1;
            obj->State = GCHandle.ToIntPtr(GCHandle.Alloc(onActivated));
            return (IntPtr)obj;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int QueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
        {
            if (ppv == null) return E_POINTER;
            if (iid == null) { *ppv = IntPtr.Zero; return E_POINTER; }
            if (*iid == Win32NotificationLogic.IID_IUnknown
                || *iid == Win32NotificationLogic.IID_IClassFactory)
            {
                Interlocked.Increment(ref ((Object*)self)->RefCount);
                *ppv = self;
                return S_OK;
            }
            *ppv = IntPtr.Zero;
            return E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint AddRef(IntPtr self) => (uint)Interlocked.Increment(ref ((Object*)self)->RefCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint Release(IntPtr self)
        {
            var obj = (Object*)self;
            int count = Interlocked.Decrement(ref obj->RefCount);
            if (count == 0)
            {
                if (obj->State != IntPtr.Zero) GCHandle.FromIntPtr(obj->State).Free();
                NativeMemory.Free(obj);
            }
            return (uint)count;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int CreateInstance(IntPtr self, IntPtr pUnkOuter, Guid* riid, IntPtr* ppvObject)
        {
            if (ppvObject == null) return E_POINTER;
            *ppvObject = IntPtr.Zero;
            if (pUnkOuter != IntPtr.Zero) return CLASS_E_NOAGGREGATION;
            if (riid == null) return E_POINTER;

            try
            {
                IntPtr state = ((Object*)self)->State;
                if (state == IntPtr.Zero || GCHandle.FromIntPtr(state).Target is not Action<string?, string?> callback)
                    return E_FAIL;

                IntPtr instance = NotificationActivatorCom.Create(callback);
                var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(IntPtr**)instance)[0];
                int hr = qi(instance, riid, ppvObject);
                Win32NotificationComObjects.Release(instance);
                return hr;
            }
            catch
            {
                *ppvObject = IntPtr.Zero;
                return E_FAIL;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int LockServer(IntPtr self, int fLock) => S_OK;
    }

    static class TypedEventHandlerCom
    {
        struct Object
        {
            public IntPtr* Vtbl;
            public int RefCount;
            public Guid HandlerIid;
            public IntPtr State;
        }

        static readonly IntPtr* s_vtbl = CreateVtbl();

        static IntPtr* CreateVtbl()
        {
            var v = (IntPtr*)NativeMemory.Alloc((nuint)(4 * sizeof(IntPtr)));
            v[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
            v[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&AddRef;
            v[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, uint>)&Release;
            v[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)&Invoke;
            return v;
        }

        public static IntPtr Create(Guid handlerIid, Action<IntPtr, IntPtr> onInvoke)
        {
            var obj = (Object*)NativeMemory.Alloc((nuint)sizeof(Object));
            obj->Vtbl = s_vtbl;
            obj->RefCount = 1;
            obj->HandlerIid = handlerIid;
            obj->State = GCHandle.ToIntPtr(GCHandle.Alloc(onInvoke));
            return (IntPtr)obj;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int QueryInterface(IntPtr self, Guid* iid, IntPtr* ppv)
        {
            if (ppv == null) return E_POINTER;
            if (iid == null) { *ppv = IntPtr.Zero; return E_POINTER; }
            var obj = (Object*)self;
            if (*iid == Win32NotificationLogic.IID_IUnknown
                || *iid == obj->HandlerIid
                || *iid == Win32NotificationLogic.IID_IAgileObject)
            {
                Interlocked.Increment(ref obj->RefCount);
                *ppv = self;
                return S_OK;
            }
            *ppv = IntPtr.Zero;
            return E_NOINTERFACE;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint AddRef(IntPtr self) => (uint)Interlocked.Increment(ref ((Object*)self)->RefCount);

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static uint Release(IntPtr self)
        {
            var obj = (Object*)self;
            int count = Interlocked.Decrement(ref obj->RefCount);
            if (count == 0)
            {
                if (obj->State != IntPtr.Zero) GCHandle.FromIntPtr(obj->State).Free();
                NativeMemory.Free(obj);
            }
            return (uint)count;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
        static int Invoke(IntPtr self, IntPtr sender, IntPtr args)
        {
            try
            {
                IntPtr state = ((Object*)self)->State;
                if (state != IntPtr.Zero && GCHandle.FromIntPtr(state).Target is Action<IntPtr, IntPtr> callback)
                    callback(sender, args);
            }
            catch
            {
                // 禁止把托管异常抛过 WinRT 回调边界
            }
            return S_OK;
        }
    }
}
