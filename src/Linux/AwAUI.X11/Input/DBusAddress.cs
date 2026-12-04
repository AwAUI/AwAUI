using System;
using System.Collections.Generic;
using System.Text;

namespace AwAUI.X11;

/// <summary>解析后的 D-Bus 服务器地址（C# 15 封闭继承层次）。</summary>
internal closed record class DBusAddress(string Value, string? Guid)
{
    public sealed override string ToString() => this switch
    {
        DBusUnixPathAddress => "unix:path=" + Value,
        DBusUnixAbstractAddress => "unix:abstract=" + Value,
    };
}

/// <summary><c>unix:path=...</c> 文件系统路径套接字。</summary>
internal sealed record class DBusUnixPathAddress(string Value, string? Guid) : DBusAddress(Value, Guid);

/// <summary><c>unix:abstract=...</c> Linux 抽象命名空间套接字。</summary>
internal sealed record class DBusUnixAbstractAddress(string Value, string? Guid) : DBusAddress(Value, Guid);

/// <summary>
/// 解析 <c>DBUS_SESSION_BUS_ADDRESS</c> / <c>AT_SPI_BUS_ADDRESS</c> 形式的多段地址：
/// 分号分隔，每段 <c>transport:key=value,...</c>，值按 <c>%xx</c> 转义。只接受 unix 传输。
/// 纯逻辑，单测覆盖。
/// </summary>
internal static class DBusAddressParser
{
    /// <summary>
    /// 选择第一个可用的 unix 地址。没有 unix 段、或缺少 path/abstract 时返回 false 并给出原因。
    /// </summary>
    public static bool TryParse(string? address, out DBusAddress? result, out string? error)
    {
        result = null;
        error = null;
        if (string.IsNullOrEmpty(address))
        {
            error = "The D-Bus address is empty.";
            return false;
        }

        var entries = address!.Split(';');
        for (int i = 0; i < entries.Length; i++)
        {
            string entry = entries[i].Trim();
            if (entry.Length == 0) continue;

            int colon = entry.IndexOf(':');
            if (colon <= 0)
            {
                error ??= $"Invalid D-Bus address entry '{entry}'.";
                continue;
            }
            string transport = entry.Substring(0, colon);
            if (!string.Equals(transport, "unix", StringComparison.Ordinal))
                continue; // tcp / nonce-tcp / launchd 等不支持，继续找下一段

            string? path = null;
            string? abstractName = null;
            string? guid = null;
            string options = entry.Substring(colon + 1);
            var pairs = options.Split(',');
            for (int p = 0; p < pairs.Length; p++)
            {
                string pair = pairs[p].Trim();
                if (pair.Length == 0) continue;
                int equals = pair.IndexOf('=');
                if (equals <= 0)
                {
                    error ??= $"Invalid D-Bus address option '{pair}'.";
                    continue;
                }
                string key = pair.Substring(0, equals);
                string value = PercentDecode(pair.Substring(equals + 1));
                if (string.Equals(key, "path", StringComparison.Ordinal)) path = value;
                else if (string.Equals(key, "abstract", StringComparison.Ordinal)) abstractName = value;
                else if (string.Equals(key, "guid", StringComparison.Ordinal)) guid = value;
            }

            if (!string.IsNullOrEmpty(path))
            {
                result = new DBusUnixPathAddress(path!, guid);
                return true;
            }
            if (!string.IsNullOrEmpty(abstractName))
            {
                result = new DBusUnixAbstractAddress(abstractName!, guid);
                return true;
            }
            error ??= $"Unix D-Bus address entry '{entry}' has neither 'path' nor 'abstract'.";
        }

        error ??= "The D-Bus address has no supported unix transport.";
        return false;
    }

    /// <summary>
    /// 解析地址里的 <c>%xx</c>；不合法的转义保留原样（与 libdbus 的宽松行为一致）。
    /// </summary>
    public static string PercentDecode(string value)
    {
        if (value is null) throw new ArgumentNullException(nameof(value));
        if (value.IndexOf('%') < 0) return value;
        var bytes = new List<byte>(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '%' && i + 2 < value.Length
                && TryHex(value[i + 1], out int hi) && TryHex(value[i + 2], out int lo))
            {
                bytes.Add((byte)((hi << 4) | lo));
                i += 2;
            }
            else
            {
                // 地址里的百分号转义针对字节；非转义字符按 UTF-8 编码
                if (c < 0x80) bytes.Add((byte)c);
                else
                {
                    byte[] encoded = Encoding.UTF8.GetBytes(c.ToString());
                    bytes.AddRange(encoded);
                }
            }
        }
        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    static bool TryHex(char c, out int value)
    {
        if (c >= '0' && c <= '9') { value = c - '0'; return true; }
        if (c >= 'a' && c <= 'f') { value = c - 'a' + 10; return true; }
        if (c >= 'A' && c <= 'F') { value = c - 'A' + 10; return true; }
        value = 0;
        return false;
    }
}
