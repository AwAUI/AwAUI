using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Linux.Shared;

/// <summary>一次 portal 请求的结局。</summary>
internal enum LinuxPortalRequestStatus
{
    /// <summary>portal 没有接受请求（服务、接口或方法不存在，建立请求超时）；调用方可以改走回退方案。</summary>
    Unavailable,

    /// <summary>portal 拒绝了请求（权限或用户拒绝）；不应再走回退方案。</summary>
    Denied,

    /// <summary>请求已被接受，但没有收到有效的 Response（portal 退出、连接断开、调用方取消）。</summary>
    Ended,

    /// <summary>收到了请求对象上的 <c>Response</c> 信号。</summary>
    Responded,
}

/// <summary>
/// portal 请求的结局；<see cref="Response"/> 只在 <see cref="LinuxPortalRequestStatus.Responded"/> 时非空，
/// <see cref="ErrorName"/> 是方法调用被错误回复拒绝时的错误名（例如 <c>org.freedesktop.portal.Error.InvalidArgument</c>）。
/// </summary>
internal readonly record struct LinuxPortalReply(LinuxPortalRequestStatus Status, LinuxDBusMessage? Response = null, string? ErrorName = null)
{
    /// <summary>Response 信号的结果码（0 成功、1 用户取消、2 其他）；没有响应时为 null。</summary>
    public uint? Code => Response is { Body: { Count: > 0 } body } && body[0].Signature == "u" ? body[0].AsUInt32() : null;
}

/// <summary>
/// xdg-desktop-portal 的请求 / 响应协议（FileChooser、Email 等共用）：方法调用返回 <c>org.freedesktop.portal.Request</c>
/// 对象路径，结果稍后经该对象的 <c>Response</c> 信号到达。调用方独占一条连接，不启动读线程，由 <see cref="ReadResponseAsync"/> 顺序读取。
/// </summary>
internal static class LinuxPortalRequest
{
    public const string Service = "org.freedesktop.portal.Desktop";
    public const string DesktopPath = "/org/freedesktop/portal/desktop";
    public const string RequestInterface = "org.freedesktop.portal.Request";
    const string Bus = "org.freedesktop.DBus";

    /// <summary>建立请求（直到方法返回请求句柄）的超时；之后用户可以任意长时间操作。</summary>
    public const int SetupTimeout = 5000;

    /// <summary>新的 <c>handle_token</c>。</summary>
    public static string NewToken() => "awaui_" + Guid.NewGuid().ToString("N");

    /// <summary>新版 portal 按 sender 与 handle_token 生成的请求对象路径（老版本可能返回别的路径）。</summary>
    public static string ExpectedHandle(string uniqueName, string token) =>
        DesktopPath + "/request/" + uniqueName.TrimStart(':').Replace('.', '_') + "/" + token;

    /// <summary>portal 拒绝请求的错误名：不应再走回退方案。</summary>
    public static bool IsDenied(string? error) => error is "org.freedesktop.portal.Error.NotAllowed"
        or "org.freedesktop.portal.Error.Cancelled" or "org.freedesktop.DBus.Error.AccessDenied";

    /// <summary>订阅 portal 的退出（NameOwnerChanged），请求进行中 portal 重启时据此结束等待。</summary>
    public static void WatchOwner(LinuxDBusClient client) =>
        client.AddMatch($"type='signal',sender='{Bus}',interface='{Bus}',member='NameOwnerChanged',arg0='{Service}'");

    /// <summary>订阅 Response 信号；必须在发起请求之前调用，避免极快的响应在方法返回前丢失。</summary>
    public static void WatchResponses(LinuxDBusClient client) =>
        client.AddMatch($"type='signal',sender='{Service}',interface='{RequestInterface}',member='Response'");

    /// <summary>
    /// 读取 <c>org.freedesktop.DBus.Properties.Get(iface, "version")</c> 的回复：返回版本号，接口不存在或回复异常时返回 null，
    /// 被拒绝时 <paramref name="denied"/> 为 true。<paramref name="owner"/> 是 portal 的唯一名（回复的 sender）。
    /// </summary>
    public static uint? ReadVersion(LinuxDBusMessage reply, out string? owner, out bool denied)
    {
        owner = null;
        denied = reply.Type == LinuxDBusMessageType.Error && IsDenied(reply.ErrorName);
        if (reply.Type != LinuxDBusMessageType.MethodReturn || string.IsNullOrEmpty(reply.Sender)
            || reply.Body.Count != 1 || reply.Body[0].Inner is not { Signature: "u" } number)
            return null;
        owner = reply.Sender;
        return number.AsUInt32();
    }

    /// <summary>查询 portal 接口的 version 属性（同步，适合连接阶段）。</summary>
    public static uint? GetVersion(LinuxDBusClient client, string iface, out string? owner, out bool denied) =>
        ReadVersion(client.Call(Service, DesktopPath, "org.freedesktop.DBus.Properties", "Get",
            LinuxDBusValue.String(iface), LinuxDBusValue.String("version")), out owner, out denied);

    /// <summary>
    /// 等待 <paramref name="serial"/> 对应请求的结局。只接受 <paramref name="owner"/> 发来的回复与信号；
    /// Response 可能先于方法回复到达（按 <paramref name="expected"/> 暂存）。取消时向已建立的请求发送 <c>Close</c>。
    /// </summary>
    public static async Task<LinuxPortalReply> ReadResponseAsync(
        LinuxDBusClient client, uint serial, string owner, string expected, CancellationToken cancellationToken)
    {
        using var setup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        setup.CancelAfter(SetupTimeout);
        string? handle = null;
        LinuxDBusMessage? early = null;
        try
        {
            while (true)
            {
                var msg = await client.ReadMessageAsync(setup.Token).ConfigureAwait(false);
                if (msg.Type == LinuxDBusMessageType.Signal && msg.Sender == Bus && msg.Interface == Bus
                    && msg.Member == "NameOwnerChanged" && msg.Body.Count == 3
                    && msg.Body[0].AsString() == Service && msg.Body[1].AsString() == owner)
                    return new(handle is null ? LinuxPortalRequestStatus.Unavailable : LinuxPortalRequestStatus.Ended);

                if (handle is null && msg.ReplySerial == serial && msg.Type == LinuxDBusMessageType.Error
                    && (msg.Sender == owner || msg.Sender == Bus))
                    return new(IsDenied(msg.ErrorName) ? LinuxPortalRequestStatus.Denied : LinuxPortalRequestStatus.Unavailable,
                        ErrorName: msg.ErrorName);
                if (msg.Sender != owner) continue;
                if (handle is null && msg.ReplySerial == serial && msg.Type == LinuxDBusMessageType.MethodReturn)
                {
                    if (msg.Body.Count != 1 || msg.Body[0].Signature != "o") return new(LinuxPortalRequestStatus.Ended);
                    handle = msg.Body[0].AsString();
                    // 只给建立请求设超时，用户可以任意长时间操作。旧服务可能返回不同的句柄。
                    setup.CancelAfter(Timeout.Infinite);
                    if (early?.Path == handle) return new(LinuxPortalRequestStatus.Responded, early);
                }
                if (msg.Type != LinuxDBusMessageType.Signal || msg.Interface != RequestInterface || msg.Member != "Response") continue;
                if (handle is null)
                {
                    if (msg.Path == expected) early = msg;
                }
                else if (msg.Path == handle) return new(LinuxPortalRequestStatus.Responded, msg);
            }
        }
        catch (OperationCanceledException)
        {
            if (handle is not null) client.SendCallNoReply(owner, handle, RequestInterface, "Close");
            return new(cancellationToken.IsCancellationRequested ? LinuxPortalRequestStatus.Ended : LinuxPortalRequestStatus.Unavailable);
        }
        catch (Exception ex) when (ex is IOException or LinuxDBusException)
        {
            return new(handle is null ? LinuxPortalRequestStatus.Unavailable : LinuxPortalRequestStatus.Ended);
        }
    }
}
