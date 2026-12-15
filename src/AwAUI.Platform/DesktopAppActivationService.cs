using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Threading;

namespace AwAUI.Platform;

/// <summary>
/// 桌面端通用的 <see cref="IAppActivationService"/> 实现（design/59，D94）：
/// 统一处理命令行参数、Deep Link（URI Scheme）、外部文件关联与单实例副进程转发的激活负载。
/// </summary>
public sealed class DesktopAppActivationService : IAppActivationService
{
    readonly object _gate = new();
    IDispatcher? _dispatcher;
    AppActivationArgs? _initialActivation;

    public DesktopAppActivationService(IDispatcher? dispatcher = null, IReadOnlyList<string>? initialArguments = null)
    {
        _dispatcher = dispatcher;
        if (initialArguments is { Count: > 0 })
            _initialActivation = ParseArguments(initialArguments);
    }

    /// <summary>
    /// 绑定激活事件的派发线程（通常是主 UI 线程的调度器）；已绑定时忽略。
    /// 绑定后，从 IPC / 后台线程投递的激活会被 Post 回该线程再触发 <see cref="Activated"/>。
    /// </summary>
    public void AttachDispatcher(IDispatcher dispatcher)
    {
        if (dispatcher is null) throw new ArgumentNullException(nameof(dispatcher));
        lock (_gate) _dispatcher ??= dispatcher;
    }

    /// <summary>
    /// 用进程启动参数设置冷启动激活（<see cref="InitialActivation"/>）；已有初始激活时忽略。
    /// 返回参数中是否包含 URI 或文件。
    /// </summary>
    public bool SetInitialArguments(IReadOnlyList<string> args)
    {
        var parsed = ParseArguments(args);
        if (parsed is null) return false;
        lock (_gate) _initialActivation ??= parsed;
        return true;
    }

    /// <inheritdoc />
    public AppActivationArgs? InitialActivation
    {
        get { lock (_gate) return _initialActivation; }
    }

    /// <inheritdoc />
    public event Action<AppActivationArgs>? Activated;

    /// <summary>
    /// 投递一次外部 URI 唤起（例如 macOS <c>application:openURLs:</c> 或单实例转发）。
    /// 应用尚未订阅 <see cref="Activated"/> 且无初始激活时写入 <see cref="InitialActivation"/>（冷启动路径）。
    /// </summary>
    public void NotifyUri(Uri uri)
    {
        if (uri is null) throw new ArgumentNullException(nameof(uri));
        if (uri.IsFile && !string.IsNullOrEmpty(uri.LocalPath))
        {
            NotifyFiles([uri.LocalPath]);
            return;
        }
        DispatchActivation(new AppActivationArgs(AppActivationKind.Uri, uri: uri));
    }

    /// <summary>投递一次外部文件关联唤起（例如双击关联文件、拖到 Dock 图标或命令行路径参数）。</summary>
    public void NotifyFiles(IReadOnlyList<string> filePaths)
    {
        if (filePaths is null || filePaths.Count == 0) return;
        var files = new List<StorageFile>(filePaths.Count);
        for (int i = 0; i < filePaths.Count; i++)
        {
            string? path = filePaths[i];
            if (!string.IsNullOrWhiteSpace(path))
                files.Add(new LocalActivationStorageFile(path));
        }
        if (files.Count == 0) return;
        DispatchActivation(new AppActivationArgs(AppActivationKind.File, files: files));
    }

    /// <summary>解析一组命令行参数（如副实例转发的 <c>args</c>），若含 URI 或文件路径则触发 <see cref="Activated"/>。</summary>
    public bool NotifyCommandLine(IReadOnlyList<string> args)
    {
        var parsed = ParseArguments(args);
        if (parsed is null) return false;
        DispatchActivation(parsed);
        return true;
    }

    /// <summary>
    /// 将桌面启动或副实例转发的命令行参数解析为 <see cref="AppActivationArgs"/>。
    /// 跳过 <c>-</c>/<c>--</c> 选项开关；识别自定义 URI Scheme（<c>scheme://...</c>）为 <see cref="AppActivationKind.Uri"/>，
    /// 识别 <c>file://</c> URI 或本地文件路径为 <see cref="AppActivationKind.File"/>。
    /// </summary>
    public static AppActivationArgs? ParseArguments(IReadOnlyList<string>? args)
    {
        if (args is null || args.Count == 0) return null;

        List<StorageFile>? files = null;
        for (int i = 0; i < args.Count; i++)
        {
            string? raw = args[i];
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string trimmed = raw.Trim();
            if (trimmed.StartsWith('-')) continue;

            if (TryParseDeepLinkUri(trimmed, out var uri))
            {
                if (uri.IsFile && !string.IsNullOrEmpty(uri.LocalPath))
                {
                    files ??= new List<StorageFile>();
                    files.Add(new LocalActivationStorageFile(uri.LocalPath));
                    continue;
                }
                return new AppActivationArgs(AppActivationKind.Uri, uri: uri);
            }

            if (LooksLikeFilePath(trimmed))
            {
                files ??= new List<StorageFile>();
                files.Add(new LocalActivationStorageFile(trimmed));
            }
        }

        return files is { Count: > 0 }
            ? new AppActivationArgs(AppActivationKind.File, files: files)
            : null;
    }

    static bool TryParseDeepLinkUri(string text, out Uri uri)
    {
        int sep = text.IndexOf("://", StringComparison.Ordinal);
        if (sep > 1 && Uri.TryCreate(text, UriKind.Absolute, out var parsed) && !string.IsNullOrEmpty(parsed.Scheme))
        {
            uri = parsed;
            return true;
        }
        uri = null!;
        return false;
    }

    static bool LooksLikeFilePath(string text)
    {
        // Windows 盘符路径（C:\...）、UNC（\\...）、Unix 绝对路径（/...）或真实存在的文件/目录
        if (text.Length >= 3 && char.IsAsciiLetter(text[0]) && text[1] == ':' && (text[2] == '\\' || text[2] == '/'))
            return true;
        if (text.StartsWith(@"\\", StringComparison.Ordinal))
            return true;
        // Windows 上 /x 是常见的命令行开关，不按 Unix 绝对路径处理
        if (text.StartsWith('/') && !OperatingSystem.IsWindows())
            return true;
        try
        {
            return File.Exists(text) || Directory.Exists(text);
        }
        catch
        {
            return false;
        }
    }

    void DispatchActivation(AppActivationArgs args)
    {
        IDispatcher? dispatcher;
        lock (_gate)
        {
            dispatcher = _dispatcher;
            // 没有订阅者 = 应用还在启动（macOS 在 run loop 启动后才投递 openURLs:），按冷启动处理
            if (Activated is null)
            {
                _initialActivation ??= args;
                return;
            }
        }

        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.Post(() => Activated?.Invoke(args));
        else
            Activated?.Invoke(args);
    }

    sealed class LocalActivationStorageFile : StorageFile
    {
        readonly string _path;

        public LocalActivationStorageFile(string path) => _path = path;

        public override string Name => System.IO.Path.GetFileName(_path);
        public override string Path => _path;

        public override Task<Stream> OpenReadAsync() =>
            Task.FromResult<Stream>(File.OpenRead(_path));

        public override Task<Stream> OpenWriteAsync() =>
            Task.FromResult<Stream>(File.Open(_path, FileMode.Create, FileAccess.Write, FileShare.None));

        public override Task<long> GetSizeAsync()
        {
            var info = new FileInfo(_path);
            return Task.FromResult(info.Exists ? info.Length : -1L);
        }
    }
}
