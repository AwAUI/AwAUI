using System;
using System.Globalization;

namespace AwAUI;

/// <summary>
/// 远程检查（<see cref="AppBuilder{TSelf}.UseRemoteDevTools"/>）的端口转发说明：设备上的 DevTools Agent 只监听设备自己的回环地址，
/// 电脑上的 DevTools 面板经各平台工具把本机端口转发过去，再连接 <see cref="Endpoint"/>。
/// </summary>
public static class RemoteDevToolsForwarding
{
    /// <summary>Agent 的 WebSocket 路径（<see cref="UI.UIDevToolsOptions.Path"/> 的默认值）。</summary>
    public const string DefaultPath = "/devtools";

    /// <summary>电脑上连接的端点（端口转发之后）：<c>ws://127.0.0.1:端口/devtools</c>。</summary>
    public static Uri Endpoint(int port, string path = DefaultPath)
    {
        CheckPort(port);
        if (string.IsNullOrEmpty(path) || path[0] != '/') throw new ArgumentException("Path must start with '/'.", nameof(path));
        return new Uri("ws://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + path);
    }

    /// <summary>Android 模拟器与真机：<c>adb forward tcp:端口 tcp:端口</c>。</summary>
    public static string Adb(int port) => Same("adb forward tcp:", port, " tcp:");

    /// <summary>HarmonyOS 模拟器与真机：<c>hdc fport tcp:端口 tcp:端口</c>。</summary>
    public static string Hdc(int port) => Same("hdc fport tcp:", port, " tcp:");

    /// <summary>iOS 真机（libimobiledevice 的 USB 转发）：<c>iproxy 端口 端口</c>。iOS 模拟器与电脑共用回环地址，不需要转发。</summary>
    public static string IProxy(int port) => Same("iproxy ", port, " ");

    static string Same(string prefix, int port, string separator)
    {
        CheckPort(port);
        string p = port.ToString(CultureInfo.InvariantCulture);
        return prefix + p + separator + p;
    }

    static void CheckPort(int port)
    {
        if (port is <= 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port), "Port must be between 1 and 65535.");
    }
}
