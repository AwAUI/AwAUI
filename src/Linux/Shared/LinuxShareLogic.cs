using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Platform;
using Value = AwAUI.Linux.Shared.LinuxDBusValue;

namespace AwAUI.Linux.Shared;

/// <summary>分享请求映射成的邮件内容：主题、正文与附件的本机绝对路径。</summary>
internal sealed record LinuxShareContent(string Subject, string Body, IReadOnlyList<string> Attachments)
{
    /// <summary>是否有正文（文本或链接）。</summary>
    public bool HasBody => Body.Length > 0;
}

/// <summary>一次分享的结果（Email portal 的 Response 码，或 xdg-email 的退出码）。</summary>
internal enum LinuxShareResult
{
    /// <summary>已交给邮件程序（portal 响应 0，或 xdg-email 退出码 0）。</summary>
    Shared,

    /// <summary>用户取消（portal 响应 1）。</summary>
    Cancelled,

    /// <summary>失败（portal 响应 2 / 其他，或 xdg-email 非 0 退出码）。</summary>
    Failed,
}

/// <summary>这次分享走哪条路。</summary>
internal enum LinuxShareRoute
{
    /// <summary>没有可用的方式。</summary>
    None,

    /// <summary>Email portal，附件经 <c>attachment_fds</c> 传 fd。</summary>
    Portal,

    /// <summary><c>xdg-email</c>（xdg-utils），附件经 <c>--attach</c> 传路径。</summary>
    XdgEmail,

    /// <summary>Email portal，但无法传 fd 且没有 xdg-email：只发主题与正文，丢弃附件（与 Windows 忽略文件的行为一致）。</summary>
    PortalWithoutAttachments,
}

/// <summary>
/// Linux 分享（xdg-desktop-portal <c>org.freedesktop.portal.Email</c> 与 <c>xdg-email</c>）的纯逻辑：
/// 请求 → 邮件内容、portal 请求消息、Response 码、xdg-email 参数与路线选择。不访问文件系统与总线，可在任何系统上单测。
/// </summary>
internal static class LinuxShareLogic
{
    public const string EmailInterface = "org.freedesktop.portal.Email";

    /// <summary>
    /// 需要的最低 Email portal 版本。<c>subject</c>、<c>body</c>、<c>attachment_fds</c> 自 v1 起就有；
    /// v3 的 addresses / cc / bcc 与 v4 的 activation_token 没有对应的分享字段，不发送。
    /// </summary>
    public const uint MinimumPortalVersion = 1;

    /// <summary>xdg-utils 的公共参数检查会扫描全部参数：值恰好等于这些开关时会打印帮助 / 版本并以 0 退出，而不是撰写邮件。</summary>
    static readonly string[] XdgCommonSwitches = ["--help", "--manual", "--version"];

    /// <summary>有文本、绝对 URI 或至少一个合法本机路径的文件时可以分享。文件是否存在由服务在分享时检查。</summary>
    public static bool CanShare(ShareRequest? request)
    {
        if (request is null) return false;
        if (!string.IsNullOrEmpty(request.Text) || request.Uri is { IsAbsoluteUri: true }) return true;
        foreach (var file in request.Files)
            if (LinuxStoragePath.IsSafePath(file?.Path)) return true;
        return false;
    }

    /// <summary>
    /// 主题：显式标题、链接主机名、正文首行（截断到 60 字符），都没有时取第一个附件的文件名，最后是 "Share"；
    /// 换行与控制字符折叠为空格（portal 拒绝多行主题）。正文：文本在前，链接单独一行（文本里已包含该链接时不重复）。
    /// 附件：通过 <see cref="LinuxStoragePath.IsSafePath"/> 且 <paramref name="fileExists"/> 为 true 的路径，按顺序去重。
    /// </summary>
    public static LinuxShareContent BuildContent(ShareRequest request, Func<string, bool>? fileExists = null)
    {
        if (request is null) throw new ArgumentNullException(nameof(request));
        var attachments = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in request.Files)
        {
            string? path = file?.Path;
            if (!LinuxStoragePath.IsSafePath(path) || !seen.Add(path!)) continue;
            if (fileExists is null || fileExists(path!)) attachments.Add(path!);
        }

        string? subject = ShareRequestText.TitleOrNull(request);
        if (string.IsNullOrWhiteSpace(subject) && attachments.Count > 0) subject = System.IO.Path.GetFileName(attachments[0]);
        subject = SingleLine(subject);
        if (subject.Length == 0) subject = ShareRequestText.DefaultTitle;

        string text = StripNul(request.Text ?? "").TrimEnd();
        string body = text;
        if (request.Uri is { IsAbsoluteUri: true } uri)
        {
            string link = StripNul(uri.AbsoluteUri);
            bool mentioned = text.Contains(link, StringComparison.Ordinal)
                || (uri.OriginalString.Length > 0 && text.Contains(uri.OriginalString, StringComparison.Ordinal));
            if (!mentioned) body = text.Length == 0 ? link : text + "\n" + link;
        }
        return new LinuxShareContent(subject, body, attachments);
    }

    /// <summary>portal Response 码：0 成功、1 用户取消、其他（2 = 以其他方式结束）为失败。</summary>
    public static LinuxShareResult MapPortalResponse(uint code) => code switch
    {
        0 => LinuxShareResult.Shared,
        1 => LinuxShareResult.Cancelled,
        _ => LinuxShareResult.Failed,
    };

    /// <summary>
    /// portal 请求的结局 → 分享结果；<see cref="LinuxPortalRequestStatus.Unavailable"/>（portal 没接受请求）返回 null，由调用方改走 xdg-email。
    /// 已被接受或被拒绝的请求不再回退，避免弹出第二个撰写窗口。
    /// </summary>
    public static LinuxShareResult? MapPortalReply(LinuxPortalReply reply) => reply.Status switch
    {
        LinuxPortalRequestStatus.Unavailable => null,
        LinuxPortalRequestStatus.Responded => reply.Code is { } code ? MapPortalResponse(code) : LinuxShareResult.Failed,
        LinuxPortalRequestStatus.Denied => LinuxShareResult.Cancelled,
        _ => LinuxShareResult.Failed,
    };

    /// <summary>portal 拒绝参数的错误名；对 Email 来说包括无法在宿主上解析的附件 fd（"Invalid attachment fd passed"）。</summary>
    public const string InvalidArgumentError = "org.freedesktop.portal.Error.InvalidArgument";

    /// <summary>
    /// portal 是否因附件 fd 拒绝了请求：带了附件，且方法调用以 <see cref="InvalidArgumentError"/> 错误回复（请求未被接受）。
    /// Flatpak 沙箱里的应用私有路径（例如沙箱的 <c>/tmp</c>）在宿主上不存在，portal 由 fd 反查路径失败时就这样答复。
    /// </summary>
    public static bool AttachmentsRejected(LinuxPortalReply reply, int attachmentCount) =>
        attachmentCount > 0 && reply.Status == LinuxPortalRequestStatus.Unavailable
        && string.Equals(reply.ErrorName, InvalidArgumentError, StringComparison.Ordinal);

    /// <summary>xdg-email 的退出码：0 表示已启动邮件程序（无法得知用户是否真的发送），其余为失败。</summary>
    public static LinuxShareResult MapXdgEmailExitCode(int exitCode) => exitCode == 0 ? LinuxShareResult.Shared : LinuxShareResult.Failed;

    /// <summary>
    /// 选择路线：portal 可用且（没有附件或能传 fd）时走 portal；否则有 xdg-email 就用它（它按路径附加文件）；
    /// 再否则 portal 只发主题与正文（有正文时）；都不行返回 <see cref="LinuxShareRoute.None"/>。
    /// </summary>
    public static LinuxShareRoute ChooseRoute(bool portalAvailable, bool canPassFds, bool hasAttachments, bool hasBody, bool xdgEmailAvailable)
    {
        if (portalAvailable && (!hasAttachments || canPassFds)) return LinuxShareRoute.Portal;
        if (xdgEmailAvailable) return LinuxShareRoute.XdgEmail;
        if (portalAvailable && hasBody) return LinuxShareRoute.PortalWithoutAttachments;
        return LinuxShareRoute.None;
    }

    /// <summary>
    /// <c>ComposeEmail(s parent_window, a{sv} options)</c>：<c>handle_token</c>、<c>subject</c>、非空时的 <c>body</c>，
    /// 以及 <paramref name="attachmentCount"/> 个 fd 的 <c>attachment_fds</c>（<c>ah</c>，值为随消息发送的 fd 列表下标 0..n-1）。
    /// </summary>
    public static LinuxDBusMessage CreatePortalRequest(LinuxShareContent content, string parent, string token, int attachmentCount)
    {
        if (content is null) throw new ArgumentNullException(nameof(content));
        if (attachmentCount < 0) throw new ArgumentOutOfRangeException(nameof(attachmentCount));
        var fields = new List<Value>();
        void Add(string key, Value value) => fields.Add(Value.DictEntry(Value.String(key), Value.Variant(value)));

        Add("handle_token", Value.String(token));
        Add("subject", Value.String(content.Subject));
        if (content.HasBody) Add("body", Value.String(content.Body));
        if (attachmentCount > 0)
        {
            var fds = new Value[attachmentCount];
            for (int i = 0; i < fds.Length; i++) fds[i] = Value.UnixFd((uint)i);
            Add("attachment_fds", Value.Array("h", fds));
        }
        return LinuxDBusMessage.MethodCall(LinuxPortalRequest.Service, LinuxPortalRequest.DesktopPath, EmailInterface, "ComposeEmail",
            Value.String(parent ?? ""), Value.Array("{sv}", fields));
    }

    /// <summary>
    /// <c>xdg-email --utf8 --subject S [--body B] [--attach F]...</c>，逐个交给 <c>ProcessStartInfo.ArgumentList</c>（不经过 shell）。
    /// 选项的值紧跟在开关后被 xdg-email 原样取走，以 "-" 开头的值也安全；空的 body 会被 xdg-email 判为语法错误，因此省略。
    /// 唯一的例外是值恰好等于 <c>--help</c> / <c>--manual</c> / <c>--version</c>：xdg-utils 会先扫描所有参数并直接退出，
    /// 这时把主题与正文改写进一个百分号编码的 <c>mailto:?subject=…&amp;body=…</c> 参数。
    /// </summary>
    public static IReadOnlyList<string> BuildXdgEmailArguments(LinuxShareContent content, bool includeAttachments = true)
    {
        if (content is null) throw new ArgumentNullException(nameof(content));
        var args = new List<string> { "--utf8" };
        bool viaMailto = IsXdgCommonSwitch(content.Subject) || IsXdgCommonSwitch(content.Body);
        if (!viaMailto)
        {
            args.Add("--subject");
            args.Add(content.Subject);
            if (content.HasBody)
            {
                args.Add("--body");
                args.Add(content.Body);
            }
        }
        if (includeAttachments)
        {
            foreach (string path in content.Attachments)
            {
                args.Add("--attach");
                args.Add(path);
            }
        }
        if (viaMailto)
        {
            var mailto = new StringBuilder("mailto:?subject=").Append(Uri.EscapeDataString(content.Subject));
            if (content.HasBody) mailto.Append("&body=").Append(Uri.EscapeDataString(content.Body));
            args.Add(mailto.ToString());
        }
        return args;
    }

    static bool IsXdgCommonSwitch(string value) => Array.IndexOf(XdgCommonSwitches, value) >= 0;

    /// <summary>D-Bus 字符串与 argv 都不能包含 NUL。</summary>
    static string StripNul(string value) => value.IndexOf('\0') < 0 ? value : value.Replace("\0", "", StringComparison.Ordinal);

    static string SingleLine(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value!.Length);
        bool pending = false;
        foreach (char c in value)
        {
            if (c < 0x20 || c == 0x7F || c is (char)0x2028 or (char)0x2029)
            {
                if (c != '\0') pending = true;
                continue;
            }
            // 一串换行 / 控制字符只折叠成一个空格，且不与已有空格相邻
            if (pending && sb.Length > 0 && sb[^1] != ' ' && c != ' ') sb.Append(' ');
            pending = false;
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
