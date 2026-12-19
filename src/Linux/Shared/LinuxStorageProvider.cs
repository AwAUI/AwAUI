using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Threading;

namespace AwAUI.Linux.Shared;

/// <summary>
/// portal 对话框（文件选择、邮件撰写）的父窗口：只能在窗口线程导出和撤销句柄（<c>x11:&lt;xid&gt;</c> / <c>wayland:&lt;handle&gt;</c>）。
/// 层窗口或缺少协议时不指定父窗口。
/// </summary>
internal interface ILinuxFileChooserParent
{
    IDispatcher Dispatcher { get; }
    bool TryExport(TaskCompletionSource<string> ready);
    void Unexport();
}

/// <summary>portal 父窗口句柄的导出辅助。</summary>
internal static class LinuxPortalParent
{
    /// <summary>
    /// 在窗口线程上导出句柄并等待结果（最多 1 秒）。导出是可选的：合成器不响应时返回空串，绝不从后台线程驱动窗口的事件循环。
    /// <c>Exported</c> 为 true 时调用方用完后应在窗口线程上调用 <see cref="ILinuxFileChooserParent.Unexport"/>。
    /// </summary>
    public static async ValueTask<(string Handle, bool Exported)> ExportAsync(ILinuxFileChooserParent owner, CancellationToken cancellationToken)
    {
        var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool exported = false;
        owner.Dispatcher.Post(() =>
        {
            if (cancellationToken.IsCancellationRequested || ready.Task.IsCompleted) return;
            exported = owner.TryExport(ready);
            if (!exported) ready.TrySetResult("");
        });
        try
        {
            string handle = await ready.Task.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            return (handle, Volatile.Read(ref exported));
        }
        catch (TimeoutException)
        {
            ready.TrySetResult("");
            return ("", Volatile.Read(ref exported));
        }
    }

    /// <summary>不需要导出的固定句柄（X11 的 <c>x11:&lt;xid&gt;</c>）。</summary>
    public static ILinuxFileChooserParent Fixed(IDispatcher dispatcher, string handle) => new FixedParent(dispatcher, handle);

    /// <summary>选择父窗口：优先活动且可见的窗口，否则第一个可见窗口；须在窗口线程上调用。</summary>
    public static T? PickWindow<T>(IEnumerable<T> windows) where T : WindowImpl
    {
        T? visible = null;
        foreach (var window in windows)
        {
            if (!window.IsVisible) continue;
            if (window.IsActive) return window;
            visible ??= window;
        }
        return visible;
    }

    sealed class FixedParent(IDispatcher dispatcher, string handle) : ILinuxFileChooserParent
    {
        public IDispatcher Dispatcher => dispatcher;
        public bool TryExport(TaskCompletionSource<string> ready) => ready.TrySetResult(handle);
        public void Unexport() { }
    }
}

/// <summary>原生 Wayland、X11 与 GTK 宿主共用的桌面文件选择器。关闭所属窗口时撤销尚未完成的请求。</summary>
internal sealed class LinuxStorageProvider : StorageProvider, IDisposable
{
    readonly string _parent;
    readonly ILinuxFileChooserParent? _owner;
    readonly CancellationTokenSource _lifetime = new();
    readonly CancellationToken _closed;
    int _active;

    public LinuxStorageProvider(string parent = "", ILinuxFileChooserParent? owner = null)
    {
        _parent = parent;
        _owner = owner;
        _closed = _lifetime.Token;
    }

    public void Dispose()
    {
        if (_closed.IsCancellationRequested) return;
        _lifetime.Cancel();
        _owner?.Unexport();
        _lifetime.Dispose();
    }

    public override async Task<IReadOnlyList<StorageFile>> OpenFilesAsync(FilePickerOptions options)
    {
        var paths = await PickAsync(LinuxFileDialogKind.Open, options).ConfigureAwait(false);
        var result = new List<StorageFile>(paths.Count);
        foreach (string path in paths)
            if (Normalize(path) is { } full && File.Exists(full)) result.Add(new LinuxStorageFile(full));
        return result;
    }

    public override async Task<StorageFile?> SaveFileAsync(FilePickerOptions options)
    {
        var paths = await PickAsync(LinuxFileDialogKind.Save, options).ConfigureAwait(false);
        // 仅使用用户确认且 portal 授权的路径。默认扩展名只参与建议文件名，不修改返回路径。
        return paths.Count > 0 && Normalize(paths[0]) is { } path && !Directory.Exists(path) ? new LinuxStorageFile(path) : null;
    }

    public override async Task<StorageFolder?> OpenFolderAsync(FilePickerOptions options)
    {
        var paths = await PickAsync(LinuxFileDialogKind.Folder, options).ConfigureAwait(false);
        return paths.Count > 0 && Normalize(paths[0]) is { } path && Directory.Exists(path) ? new LinuxStorageFolder(path) : null;
    }

    public override Task<StorageFile?> TryGetFileFromPathAsync(string path) =>
        Task.FromResult<StorageFile?>(Normalize(path) is { } full && File.Exists(full) ? new LinuxStorageFile(full) : null);

    public override Task<StorageFolder?> TryGetFolderFromPathAsync(string path) =>
        Task.FromResult<StorageFolder?>(Normalize(path) is { } full && Directory.Exists(full) ? new LinuxStorageFolder(full) : null);

    async Task<IReadOnlyList<string>> PickAsync(LinuxFileDialogKind kind, FilePickerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_closed.IsCancellationRequested || Interlocked.CompareExchange(ref _active, 1, 0) != 0) return [];
        try
        {
            // 连接、认证与工具查找均不占用 UI 线程；等待用户选择时没有阻塞线程。
            var paths = await Task.Run(async () =>
            {
                _closed.ThrowIfCancellationRequested();
                var result = await LinuxFileChooserPortal.TryPickAsync(kind, options, GetParentAsync, _closed).ConfigureAwait(false);
                if (result is not null) return result;
                _closed.ThrowIfCancellationRequested();
                return await RunToolAsync(kind, options, _closed).ConfigureAwait(false);
            }).ConfigureAwait(false);
            return _closed.IsCancellationRequested ? [] : paths;
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            return [];
        }
        finally
        {
            if (_owner is not null && !_closed.IsCancellationRequested) _owner.Dispatcher.Post(_owner.Unexport);
            Volatile.Write(ref _active, 0);
        }
    }

    async ValueTask<string> GetParentAsync()
    {
        if (_owner is null) return _parent;
        // 导出是可选的。合成器不响应时仍可显示选择器，绝不从后台线程驱动窗口的事件循环。
        return (await LinuxPortalParent.ExportAsync(_owner, _closed).ConfigureAwait(false)).Handle;
    }

    static async Task<IReadOnlyList<string>> RunToolAsync(LinuxFileDialogKind kind, FilePickerOptions options, CancellationToken cancellationToken)
    {
        bool kde = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")?.Contains("KDE", StringComparison.OrdinalIgnoreCase) == true;
        string[] tools = kde ? ["kdialog", "zenity"] : ["zenity", "kdialog"];
        foreach (string tool in tools)
        {
            if (FindExecutable(tool) is not { } executable) continue;
            var command = LinuxFileDialogArguments.Build(tool, kind, options);
            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (string argument in command.Arguments) info.ArgumentList.Add(argument);
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.Start(info);
                if (process is null) continue;
                LinuxDiagnosticsLog.Write("FileChooser", $"Using {tool} fallback.");
                using var registration = cancellationToken.Register(() =>
                {
                    try { process.Kill(); }
                    catch (Exception ex) when (ex is ExternalException or InvalidOperationException or NotSupportedException) { }
                });
                // 并行排空两个管道。多取一个字符，确保超限时不会返回截断的路径。
                var stdout = LinuxFileDialogArguments.ReadCappedAsync(process.StandardOutput, LinuxFileDialogArguments.MaxOutputLength + 1, cancellationToken);
                var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, 4096, cancellationToken);
                await Task.WhenAll(stdout, stderr, process.WaitForExitAsync()).ConfigureAwait(false);
                if (process.ExitCode != 0) return [];
                return LinuxFileDialogArguments.ParseOutput(await stdout.ConfigureAwait(false),
                    kind == LinuxFileDialogKind.Open && options.AllowMultiple);
            }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException or NotSupportedException or IOException)
            {
                LinuxDiagnosticsLog.Write("FileChooser", $"{tool} unavailable ({ex.GetType().Name}).");
            }
        }
        LinuxDiagnosticsLog.Write("FileChooser", "No desktop portal, zenity or kdialog available.");
        return [];
    }

    internal static string? FindExecutable(string name)
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path)) return null;
        foreach (string directory in path.Split(Path.PathSeparator))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            string candidate = Path.Combine(directory, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    static string? Normalize(string? path)
    {
        if (!LinuxStoragePath.IsSafePath(path)) return null;
        try { return Path.GetFullPath(path!); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>基于 System.IO 的文件句柄。</summary>
internal sealed class LinuxStorageFile : StorageFile
{
    public LinuxStorageFile(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        if (Name.Length == 0) Name = path;
    }

    public override string Name { get; }
    public override string Path { get; }

    public override Task<Stream> OpenReadAsync() =>
        Task.FromResult<Stream>(new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));

    public override Task<Stream> OpenWriteAsync() =>
        Task.FromResult<Stream>(new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.None));

    public override Task<long> GetSizeAsync()
    {
        try { return Task.FromResult(new FileInfo(Path).Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Task.FromResult(-1L);
        }
    }
}

/// <summary>基于 System.IO 的目录句柄；枚举上限 10000 项。</summary>
internal sealed class LinuxStorageFolder : StorageFolder
{
    const int MaxEntries = 10000;

    public LinuxStorageFolder(string path)
    {
        Path = path;
        Name = System.IO.Path.GetFileName(path);
        if (Name.Length == 0) Name = path;
    }

    public override string Name { get; }
    public override string Path { get; }

    public override Task<IReadOnlyList<StorageFile>> GetFilesAsync()
    {
        var files = new List<StorageFile>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(Path))
            {
                files.Add(new LinuxStorageFile(path));
                if (files.Count >= MaxEntries) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return Task.FromResult<IReadOnlyList<StorageFile>>(files);
    }

    public override Task<IReadOnlyList<StorageFolder>> GetFoldersAsync()
    {
        var folders = new List<StorageFolder>();
        try
        {
            foreach (var path in Directory.EnumerateDirectories(Path))
            {
                folders.Add(new LinuxStorageFolder(path));
                if (folders.Count >= MaxEntries) break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
        return Task.FromResult<IReadOnlyList<StorageFolder>>(folders);
    }
}
