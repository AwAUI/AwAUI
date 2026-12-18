using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>
/// 用系统默认程序打开 URI、文件或目录（design/04「Launcher」）。
/// 实现必须校验 URI：只允许明确的绝对 URI/受支持方案，拒绝把任意字符串拼进命令行。
/// </summary>
public abstract class Launcher
{
    /// <summary>平台是否真正提供这项服务；<see cref="PlatformServices"/> 在平台缺失时返回的占位实现为 false。</summary>
    public virtual bool IsSupported => true;

    /// <summary>用默认处理程序打开 URI；成功启动返回 true。</summary>
    public abstract Task<bool> LaunchUriAsync(Uri uri);

    /// <summary>用默认程序打开文件；成功启动返回 true。默认不支持。</summary>
    public virtual Task<bool> LaunchFileAsync(StorageFile file) => Task.FromResult(false);

    /// <summary>用文件管理器显示目录；成功启动返回 true。默认不支持。</summary>
    public virtual Task<bool> LaunchFolderAsync(StorageFolder folder) => Task.FromResult(false);

    /// <summary>用默认处理程序打开 URI；<paramref name="cancellationToken"/> 取消时不再等待结果（已发起的启动无法撤回）。</summary>
    public Task<bool> LaunchUriAsync(Uri uri, CancellationToken cancellationToken) =>
        cancellationToken.CanBeCanceled ? LaunchUriAsync(uri).WaitAsync(cancellationToken) : LaunchUriAsync(uri);

    /// <summary>
    /// 在系统文件管理器中显示并选中文件或目录（Windows 资源管理器、macOS Finder、Linux <c>org.freedesktop.FileManager1</c>）。
    /// 成功返回 true；路径不存在或平台不支持时返回 false。默认实现退回到打开所在目录。
    /// </summary>
    public virtual async Task<bool> RevealAsync(string path, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full;
        try { full = Path.GetFullPath(path); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
        string? directory = Directory.Exists(full) ? full : File.Exists(full) ? Path.GetDirectoryName(full) : null;
        if (directory is null) return false;
        return await LaunchUriAsync(new Uri(directory), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>平台是否能处理该 URI。默认只接受 http/https/mailto。</summary>
    public virtual bool CanLaunchUri(Uri? uri) =>
        uri is { IsAbsoluteUri: true } &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "mailto");
}
