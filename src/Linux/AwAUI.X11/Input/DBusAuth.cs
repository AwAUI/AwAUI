using System;
using System.Text;

namespace AwAUI.X11;

/// <summary>SASL 握手回复的种类。</summary>
internal enum DBusAuthReplyKind
{
    Ok,
    Rejected,
    Error,
    Data,
    Unknown,
}

/// <summary>一条 SASL 服务器回复。</summary>
internal sealed class DBusAuthReply
{
    public DBusAuthReply(DBusAuthReplyKind kind, string? guid, string? mechanisms)
    {
        Kind = kind;
        Guid = guid;
        Mechanisms = mechanisms;
    }

    public DBusAuthReplyKind Kind { get; }

    /// <summary><c>OK</c> 后面的服务器 GUID。</summary>
    public string? Guid { get; }

    /// <summary><c>REJECTED</c> 后面的可用机制列表。</summary>
    public string? Mechanisms { get; }
}

/// <summary>
/// D-Bus 的 SASL EXTERNAL 认证（本机 uid 由内核 socket 凭证验证）：纯字符串构造与回复解析，
/// 单测覆盖；真正的行读写由 <see cref="DBusClient"/> 完成。
/// </summary>
internal static class DBusAuth
{
    /// <summary>发送给服务器的首包：一个 NUL 字节 + <c>AUTH EXTERNAL &lt;hex(uid)&gt;</c>。</summary>
    public static byte[] BuildExternalInitialBytes(string uid)
    {
        if (uid is null) throw new ArgumentNullException(nameof(uid));
        string command = "AUTH EXTERNAL " + HexEncode(uid) + "\r\n";
        byte[] commandBytes = Encoding.ASCII.GetBytes(command);
        var result = new byte[commandBytes.Length + 1];
        Array.Copy(commandBytes, 0, result, 1, commandBytes.Length);
        return result;
    }

    /// <summary><c>BEGIN</c> 指令；认证成功后服务器不再发送行。</summary>
    public static byte[] BuildBeginBytes() => Encoding.ASCII.GetBytes("BEGIN\r\n");

    /// <summary>ASCII 字符串的十六进制（D-Bus 的 EXTERNAL 机制要求）。</summary>
    public static string HexEncode(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        var sb = new StringBuilder(bytes.Length * 2);
        for (int i = 0; i < bytes.Length; i++)
        {
            sb.Append("0123456789abcdef"[bytes[i] >> 4]);
            sb.Append("0123456789abcdef"[bytes[i] & 0xF]);
        }
        return sb.ToString();
    }

    /// <summary>解析一行（可带 <c>\r\n</c>）SASL 回复。</summary>
    public static DBusAuthReply ParseReply(string? line)
    {
        if (line is null) return new DBusAuthReply(DBusAuthReplyKind.Unknown, null, null);
        string trimmed = line.TrimEnd('\r', '\n');
        if (trimmed.Length == 0) return new DBusAuthReply(DBusAuthReplyKind.Unknown, null, null);

        string? arguments = null;
        string command;
        int space = trimmed.IndexOf(' ');
        if (space >= 0)
        {
            command = trimmed.Substring(0, space);
            arguments = trimmed.Substring(space + 1).Trim();
        }
        else
        {
            command = trimmed;
        }

        switch (command.ToUpperInvariant())
        {
            case "OK":
                return new DBusAuthReply(DBusAuthReplyKind.Ok, string.IsNullOrEmpty(arguments) ? null : arguments, null);
            case "REJECTED":
                return new DBusAuthReply(DBusAuthReplyKind.Rejected, null, arguments);
            case "ERROR":
                return new DBusAuthReply(DBusAuthReplyKind.Error, null, arguments);
            case "DATA":
                return new DBusAuthReply(DBusAuthReplyKind.Data, null, arguments);
            default:
                return new DBusAuthReply(DBusAuthReplyKind.Unknown, null, arguments);
        }
    }
}
