using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using Value = AwAUI.Linux.Shared.LinuxDBusValue;

namespace AwAUI.Linux.Shared;

/// <summary>
/// Linux（X11 / Wayland）的默认程序启动器。URI 与路径先经过 <see cref="LinuxLaunchRules"/> 的严格校验，然后：
/// <list type="number">
/// <item>交给 <c>xdg-open</c>（不经过 shell，参数逐个传递）；</item>
/// <item>没有 <c>xdg-open</c>（精简系统、部分沙盒）时，URI 改走 xdg-desktop-portal 的 <c>org.freedesktop.portal.OpenURI</c>。</item>
/// </list>
/// <see cref="RevealAsync"/> 经 <c>org.freedesktop.FileManager1.ShowItems</c> 在文件管理器中选中条目，不可用时打开所在目录。
/// 失败时返回 false，不抛异常。
/// </summary>
internal sealed class LinuxLauncher : Launcher
{
    const string Portal = "org.freedesktop.portal.Desktop";
    const string PortalPath = "/org/freedesktop/portal/desktop";
    const string FileManager = "org.freedesktop.FileManager1";
    const string FileManagerPath = "/org/freedesktop/FileManager1";
    const int BusTimeout = 3000;

    public override bool CanLaunchUri(Uri? uri) => LinuxLaunchRules.CanLaunch(uri);

    public override Task<bool> LaunchUriAsync(Uri uri)
    {
        if (!LinuxLaunchRules.CanLaunch(uri)) return Task.FromResult(false);
        if (Start(uri.AbsoluteUri)) return Task.FromResult(true);
        // OpenURI 不接受 file:（需要文件描述符的 OpenFile），本地文件只走 xdg-open
        return uri.IsFile ? Task.FromResult(false) : Task.Run(() => PortalOpenUri(uri.AbsoluteUri));
    }

    public override Task<bool> LaunchFileAsync(StorageFile file)
    {
        string? path = file?.Path;
        if (!LinuxLaunchRules.IsSafePath(path) || !Exists(path!, directory: false)) return Task.FromResult(false);
        return Task.FromResult(Start(path!));
    }

    public override Task<bool> LaunchFolderAsync(StorageFolder folder)
    {
        string? path = folder?.Path;
        if (!LinuxLaunchRules.IsSafePath(path) || !Exists(path!, directory: true)) return Task.FromResult(false);
        return Task.FromResult(Start(path!));
    }

    public override Task<bool> RevealAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.FromResult(false);
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return Task.FromResult(false); }
        if (!LinuxLaunchRules.IsSafePath(full)) return Task.FromResult(false);
        bool isDirectory = Exists(full, directory: true);
        if (!isDirectory && !Exists(full, directory: false)) return Task.FromResult(false);

        return Task.Run(() =>
        {
            if (ShowItems(new Uri(full).AbsoluteUri)) return true;
            string? parent = isDirectory ? full : Path.GetDirectoryName(full);
            return parent is not null && Start(parent);
        }, cancellationToken);
    }

    static bool Exists(string path, bool directory)
    {
        try { return directory ? Directory.Exists(path) : File.Exists(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static bool ShowItems(string fileUri)
    {
        try
        {
            using var client = LinuxDBusTransport.TryConnectSessionBus(BusTimeout);
            if (client is null) return false;
            var reply = client.Call(FileManager, FileManagerPath, FileManager, "ShowItems",
                Value.Array("s", new[] { Value.String(fileUri) }), Value.String(""));
            return reply.Type == LinuxDBusMessageType.MethodReturn;
        }
        catch (Exception e) when (e is IOException or LinuxDBusException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static bool PortalOpenUri(string uri)
    {
        try
        {
            using var client = LinuxDBusTransport.TryConnectSessionBus(BusTimeout);
            if (client is null) return false;
            var reply = client.Call(Portal, PortalPath, "org.freedesktop.portal.OpenURI", "OpenURI",
                Value.String(""), Value.String(uri), Value.EmptyArray("{sv}"));
            return reply.Type == LinuxDBusMessageType.MethodReturn;
        }
        catch (Exception e) when (e is IOException or LinuxDBusException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static bool Start(string argument)
    {
        var info = new ProcessStartInfo
        {
            FileName = "xdg-open",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info);
            return process is not null;
        }
        // xdg-open 不存在时抛 Win32Exception；按基类捕获，避免 Wayland 程序集额外引用 Microsoft.Win32.Primitives
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return false;
        }
    }
}
