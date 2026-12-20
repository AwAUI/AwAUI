using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Threading;
using Microsoft.Win32.SafeHandles;

namespace AwAUI.Linux.Shared;

/// <summary>
/// Linux 桌面分享（X11 / Wayland / GTK 共用）。Linux 没有通用的分享面板，这里把分享映射成撰写邮件：
/// <list type="number">
/// <item>xdg-desktop-portal 的 <c>org.freedesktop.portal.Email.ComposeEmail</c>：标题 → subject，文本与链接 → body，
/// 文件 → <c>attachment_fds</c>（在协商了 UNIX_FD 的独占连接上经 SCM_RIGHTS 发送只读 fd）；</item>
/// <item>portal 或其 Email 接口不可用、或无法传 fd 而请求带文件时，运行 xdg-utils 的 <c>xdg-email</c>（参数逐个传递，不经过 shell）；</item>
/// <item>两者都没有时 <see cref="IsSupported"/> 为 false。</item>
/// </list>
/// portal 已接受的请求（包括用户取消）不再回退到 xdg-email，避免弹出第二个撰写窗口。
/// Flatpak 与 snap 沙箱里 portal 无法在宿主上找到应用私有路径（例如沙箱的 <c>/tmp</c>）下的附件，以 InvalidArgument 拒绝请求：
/// 这时把附件复制到沙箱与宿主路径相同、应用可写的目录（见 <see cref="SandboxStagingRoot"/>）的
/// <c>awaui-share/</c> 下再试一次；副本留给邮件程序读取，超过一天的在下次复制时清理。
/// <see cref="ShareAsync"/> 仅在 portal 响应 0 或 xdg-email 退出码 0 时返回 true；xdg-email 只表示邮件程序已启动，无法得知是否真的发送。
/// </summary>
internal sealed class LinuxShareService : IShareService, IDisposable
{
    const string Tool = "xdg-email";
    const int ProbeTimeout = 1000;
    internal const string StagingDirectoryName = "awaui-share";

    /// <summary>附件副本保留的时间：邮件程序在撰写期间按路径读取，不能在分享返回后立即删除。</summary>
    static readonly TimeSpan StagingLifetime = TimeSpan.FromDays(1);

    /// <summary>xdg-email 在这段时间内没有退出（有的邮件程序前台运行直到关闭），视为已成功启动。</summary>
    static readonly TimeSpan XdgEmailLaunchGrace = TimeSpan.FromSeconds(10);

    readonly Func<ILinuxFileChooserParent?>? _findParent;
    readonly IDispatcher? _dispatcher;
    readonly Func<string?> _findXdgEmail;
    readonly bool _usePortal;
    readonly CancellationTokenSource _lifetime = new();
    readonly CancellationToken _closed;
    int _portalProbe; // 0 未探测，1 可用，2 不可用

    /// <param name="dispatcher">窗口线程调度器；与 <paramref name="findParent"/> 一起用于取得 portal 的父窗口句柄。</param>
    /// <param name="findParent">在窗口线程上调用，返回当前活动窗口（没有时为 null，portal 对话框不指定父窗口）。</param>
    /// <param name="findXdgEmail">测试用：查找 xdg-email 的可执行文件路径。</param>
    /// <param name="usePortal">测试用：false 时不连接会话总线，只走 xdg-email。</param>
    public LinuxShareService(IDispatcher? dispatcher = null, Func<ILinuxFileChooserParent?>? findParent = null,
        Func<string?>? findXdgEmail = null, bool usePortal = true)
    {
        _dispatcher = dispatcher;
        _findParent = findParent;
        _findXdgEmail = findXdgEmail ?? (() => LinuxStorageProvider.FindExecutable(Tool));
        _usePortal = usePortal;
        _closed = _lifetime.Token;
    }

    /// <summary>只在 Linux 上连接会话总线；<c>AWAUI_NO_PORTAL=1</c> 时跳过 portal。</summary>
    bool PortalEnabled =>
        _usePortal && RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
        && !string.Equals(Environment.GetEnvironmentVariable("AWAUI_NO_PORTAL"), "1", StringComparison.Ordinal);

    /// <summary>
    /// 有 xdg-email，或会话总线上的 portal 提供 Email 接口。portal 以 1 秒超时同步探测：得到明确答复后缓存；
    /// 超时（portal 可能正被 D-Bus 激活）不缓存，下次查询重试。
    /// </summary>
    public bool IsSupported
    {
        get
        {
            if (_closed.IsCancellationRequested) return false;
            if (_findXdgEmail() is not null) return true;
            int probe = Volatile.Read(ref _portalProbe);
            if (probe != 0) return probe == 1;
            bool? available = ProbePortal();
            if (available is { } known) Volatile.Write(ref _portalProbe, known ? 1 : 2);
            return available == true;
        }
    }

    bool? ProbePortal()
    {
        if (!PortalEnabled) return false;
        try
        {
            using var client = LinuxDBusTransport.TryConnectSessionBus(ProbeTimeout);
            return client is not null
                && LinuxPortalRequest.GetVersion(client, LinuxShareLogic.EmailInterface, out _, out _) >= LinuxShareLogic.MinimumPortalVersion;
        }
        catch (Exception ex) when (ex is IOException or LinuxDBusException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public Task<bool> ShareAsync(ShareRequest request)
    {
        if (!LinuxShareLogic.CanShare(request) || _closed.IsCancellationRequested) return Task.FromResult(false);
        // 连接总线、打开附件与等待用户都不占用 UI 线程
        return Task.Run(async () =>
        {
            try
            {
                var result = await ShareCoreAsync(request).ConfigureAwait(false);
                LinuxDiagnosticsLog.Write("Share", $"Result: {result}.");
                return result == LinuxShareResult.Shared;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        });
    }

    async Task<LinuxShareResult> ShareCoreAsync(ShareRequest request)
    {
        var content = LinuxShareLogic.BuildContent(request, FileExists);
        // 文件都不存在且没有文本 / 链接时没有可分享的内容
        if (!content.HasBody && content.Attachments.Count == 0) return LinuxShareResult.Failed;
        string? xdgEmail = _findXdgEmail();

        if (PortalEnabled)
        {
            var (portal, rejected) = await TryPortalAsync(content, xdgEmail is not null).ConfigureAwait(false);
            if (portal is { } result) return result;
            // 沙箱（Flatpak / snap）里 portal 由 fd 反查不到宿主上的文件：复制到沙箱内外路径相同的目录后重试一次
            if (rejected && SandboxStagingRoot(Environment.GetEnvironmentVariable, FileExists) is { } root
                && StageAttachments(content, root, DateTime.UtcNow) is { } staged)
            {
                (portal, _) = await TryPortalAsync(staged, xdgEmail is not null).ConfigureAwait(false);
                if (portal is { } retried) return retried;
            }
        }
        if (xdgEmail is not null) return await RunXdgEmailAsync(xdgEmail, content).ConfigureAwait(false);
        LinuxDiagnosticsLog.Write("Share", "No Email portal or xdg-email available.");
        return LinuxShareResult.Failed;
    }

    /// <summary>
    /// 走 Email portal；portal 不可用（或应改走 xdg-email）时结果为 null。<c>AttachmentsRejected</c>：portal 以 InvalidArgument
    /// 拒绝了带附件 fd 的请求（见 <see cref="LinuxShareLogic.AttachmentsRejected"/>）。
    /// </summary>
    async Task<(LinuxShareResult? Result, bool AttachmentsRejected)> TryPortalAsync(LinuxShareContent content, bool xdgEmailAvailable)
    {
        var files = new List<SafeFileHandle>();
        ILinuxFileChooserParent? exportedParent = null;
        try
        {
            using var client = LinuxDBusTransport.TryConnectSessionBus(LinuxPortalRequest.SetupTimeout,
                negotiateUnixFds: content.Attachments.Count > 0);
            if (client is null) return (null, false);
            LinuxPortalRequest.WatchOwner(client);
            uint? version = LinuxPortalRequest.GetVersion(client, LinuxShareLogic.EmailInterface, out string? owner, out bool denied);
            if (denied) return (LinuxShareResult.Cancelled, false);
            if (version is not { } number || number < LinuxShareLogic.MinimumPortalVersion || owner is null) return (null, false);

            bool canPassFds = client.UnixFdsNegotiated && content.Attachments.Count <= LinuxDBusUnixFds.MaxFdsPerMessage;
            if (canPassFds)
            {
                foreach (string path in content.Attachments)
                {
                    // 只读打开；portal 由 fd 反查路径并交给邮件程序。打不开的文件交给 xdg-email 处理（它会报告错误）。
                    if (TryOpen(path) is { } handle) files.Add(handle);
                    else { canPassFds = false; break; }
                }
            }
            var route = LinuxShareLogic.ChooseRoute(portalAvailable: true, canPassFds, content.Attachments.Count > 0, content.HasBody, xdgEmailAvailable);
            if (route is not (LinuxShareRoute.Portal or LinuxShareRoute.PortalWithoutAttachments)) return (null, false);
            if (route == LinuxShareRoute.PortalWithoutAttachments)
            {
                LinuxDiagnosticsLog.Write("Share", "Cannot pass attachment fds and no xdg-email; sharing text only.");
                foreach (var file in files) file.Dispose();
                files.Clear();
            }

            string token = LinuxPortalRequest.NewToken();
            string expected = LinuxPortalRequest.ExpectedHandle(client.UniqueName!, token);
            var (parent, parentOwner) = await ResolveParentAsync().ConfigureAwait(false);
            exportedParent = parentOwner;
            var call = LinuxShareLogic.CreatePortalRequest(content, parent, token, files.Count);
            LinuxPortalRequest.WatchResponses(client);
            _closed.ThrowIfCancellationRequested();
            client.SendWithUnixFds(call, files);
            // fd 在 sendmsg 时已复制进总线，立即关闭本地副本
            foreach (var file in files) file.Dispose();
            files.Clear();
            LinuxDiagnosticsLog.Write("Share", $"Email portal v{number} (attachments={call.UnixFds}, parent={parent.Length != 0}).");

            var reply = await LinuxPortalRequest.ReadResponseAsync(client, call.Serial, owner, expected, _closed).ConfigureAwait(false);
            if (LinuxShareLogic.AttachmentsRejected(reply, (int)call.UnixFds))
            {
                LinuxDiagnosticsLog.Write("Share", "Email portal rejected the attachment fds (InvalidArgument).");
                return (null, true);
            }
            return (LinuxShareLogic.MapPortalReply(reply), false);
        }
        catch (Exception ex) when (ex is IOException or LinuxDBusException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            LinuxDiagnosticsLog.Write("Share", $"Email portal unavailable ({ex.GetType().Name}).");
            return (null, false);
        }
        finally
        {
            foreach (var file in files) file.Dispose();
            if (exportedParent is not null && !_closed.IsCancellationRequested) exportedParent.Dispatcher.Post(exportedParent.Unexport);
        }
    }

    /// <summary>在窗口线程上找到活动窗口并导出句柄；没有窗口或导出失败时返回空串（portal 允许不指定父窗口）。</summary>
    async ValueTask<(string Handle, ILinuxFileChooserParent? Exported)> ResolveParentAsync()
    {
        if (_dispatcher is null || _findParent is null) return ("", null);
        var found = new TaskCompletionSource<ILinuxFileChooserParent?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatcher.Post(() =>
        {
            try { found.TrySetResult(_closed.IsCancellationRequested ? null : _findParent()); }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { found.TrySetResult(null); }
        });
        ILinuxFileChooserParent? owner;
        try { owner = await found.Task.WaitAsync(TimeSpan.FromSeconds(1), _closed).ConfigureAwait(false); }
        catch (TimeoutException) { return ("", null); }
        if (owner is null) return ("", null);
        var (handle, exported) = await LinuxPortalParent.ExportAsync(owner, _closed).ConfigureAwait(false);
        return (handle, exported ? owner : null);
    }

    async Task<LinuxShareResult> RunXdgEmailAsync(string executable, LinuxShareContent content)
    {
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string argument in LinuxShareLogic.BuildXdgEmailArguments(content)) info.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(info);
            if (process is null) return LinuxShareResult.Failed;
            LinuxDiagnosticsLog.Write("Share", $"Using {Tool} fallback (attachments={content.Attachments.Count}).");
            try
            {
                await process.WaitForExitAsync(_closed).WaitAsync(XdgEmailLaunchGrace, _closed).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 部分邮件程序由 xdg-email 前台启动，直到关闭才退出：已经启动即视为成功
                return LinuxShareResult.Shared;
            }
            return LinuxShareLogic.MapXdgEmailExitCode(process.ExitCode);
        }
        // xdg-email 不存在或不可执行时抛 Win32Exception；按基类捕获，避免额外引用 Microsoft.Win32.Primitives
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or NotSupportedException or IOException)
        {
            LinuxDiagnosticsLog.Write("Share", $"{Tool} failed ({ex.GetType().Name}).");
            return LinuxShareResult.Failed;
        }
    }

    /// <summary>
    /// 沙箱里重试 portal 时放附件副本的根目录：沙箱内外路径相同、应用可写、宿主上的邮件程序能读。不在沙箱里时为 null（不重试）。
    /// <list type="bullet">
    /// <item>Flatpak（沙箱根目录有 <c>/.flatpak-info</c>）：应用缓存目录 <c>$XDG_CACHE_HOME</c>（Flatpak 设为 <c>~/.var/app/&lt;id&gt;/cache</c>），
    /// 没有时为 <c>~/.cache</c>；</item>
    /// <item>snap（<c>snap run</c> 设置 <c>$SNAP</c>）：<c>$SNAP_USER_COMMON</c>（<c>~/snap/&lt;名字&gt;/common</c>），没有时为
    /// <c>$SNAP_USER_DATA</c>。snap 的 <c>/tmp</c> 是私有的，严格约束下也不能写 <c>~/.cache</c> 这类隐藏目录。</item>
    /// </list>
    /// </summary>
    internal static string? SandboxStagingRoot(Func<string, string?> getEnvironment, Func<string, bool> fileExists)
    {
        if (fileExists("/.flatpak-info"))
        {
            string? cache = getEnvironment("XDG_CACHE_HOME");
            if (IsAbsolute(cache)) return cache;
            string? home = getEnvironment("HOME");
            return IsAbsolute(home) ? Path.Combine(home!, ".cache") : null;
        }
        if (IsAbsolute(getEnvironment("SNAP")))
        {
            string? common = getEnvironment("SNAP_USER_COMMON");
            if (IsAbsolute(common)) return common;
            string? data = getEnvironment("SNAP_USER_DATA");
            return IsAbsolute(data) ? data : null;
        }
        return null;
    }

    static bool IsAbsolute(string? path) => !string.IsNullOrEmpty(path) && Path.IsPathRooted(path);

    /// <summary>
    /// 把附件复制到 <paramref name="root"/>/awaui-share/&lt;随机名&gt;/ 下（保留文件名，邮件程序显示它；同名文件放进编号子目录），
    /// 返回换成副本路径的内容。先清理该目录下超过一天的旧副本。任何一个文件复制失败时删除本次副本并返回 null。
    /// </summary>
    internal static LinuxShareContent? StageAttachments(LinuxShareContent content, string? root, DateTime utcNow)
    {
        if (string.IsNullOrEmpty(root) || content.Attachments.Count == 0) return null;
        string staging = Path.Combine(root, StagingDirectoryName);
        string directory = Path.Combine(staging, Guid.NewGuid().ToString("N"));
        try
        {
            DeleteExpiredStaging(staging, utcNow);
            Directory.CreateDirectory(directory);
            var copies = new List<string>(content.Attachments.Count);
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string path in content.Attachments)
            {
                string name = Path.GetFileName(path);
                string target = names.Add(name)
                    ? Path.Combine(directory, name)
                    : Path.Combine(Directory.CreateDirectory(Path.Combine(directory, copies.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))).FullName, name);
                File.Copy(path, target);
                copies.Add(target);
            }
            LinuxDiagnosticsLog.Write("Share", $"Retrying the Email portal with {copies.Count} attachment copies in {root}.");
            return content with { Attachments = copies };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            LinuxDiagnosticsLog.Write("Share", $"Could not copy attachments for the Email portal ({ex.GetType().Name}).");
            try { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return null;
        }
    }

    static void DeleteExpiredStaging(string staging, DateTime utcNow)
    {
        if (!Directory.Exists(staging)) return;
        foreach (string old in Directory.EnumerateDirectories(staging))
        {
            try
            {
                if (utcNow - Directory.GetLastWriteTimeUtc(old) > StagingLifetime) Directory.Delete(old, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static bool FileExists(string path)
    {
        try { return File.Exists(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static SafeFileHandle? TryOpen(string path)
    {
        try { return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        if (_closed.IsCancellationRequested) return;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }
}
