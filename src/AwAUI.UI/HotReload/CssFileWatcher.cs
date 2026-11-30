using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AwAUI.UI.HotReload;

/// <summary>
/// 轻量级 CSS 文件监视器：基于 <see cref="FileSystemWatcher"/> 监听 <c>.css</c> 文件变更，
/// 经防抖后读取文本并调用 <see cref="HotReloadManager.ApplyStyleUpdate"/>。
/// </summary>
public sealed class CssFileWatcher : IDisposable
{
    readonly FileSystemWatcher _watcher;
    readonly string? _fixedStyleKey;
    readonly int _debounceMs;
    readonly object _gate = new();
    readonly Dictionary<string, Timer> _timers = new(StringComparer.OrdinalIgnoreCase);
    bool _disposed;

    CssFileWatcher(string directoryPath, string filter, bool includeSubdirectories, string? fixedStyleKey, int debounceMs)
    {
        if (string.IsNullOrEmpty(directoryPath))
            throw new ArgumentException("Directory path must not be null or empty.", nameof(directoryPath));
        if (debounceMs < 0)
            throw new ArgumentOutOfRangeException(nameof(debounceMs));

        _fixedStyleKey = fixedStyleKey;
        _debounceMs = debounceMs;

        _watcher = new FileSystemWatcher(directoryPath, filter)
        {
            IncludeSubdirectories = includeSubdirectories,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
        };
        _watcher.Changed += OnFileEvent;
        _watcher.Created += OnFileEvent;
        _watcher.Renamed += OnRenamed;
        _watcher.Deleted += OnDeleted;
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>当某个 CSS 文件防抖重载完成后触发（参数为传入 <see cref="HotReloadManager"/> 的样式键）。</summary>
    public event Action<string>? StyleReloaded;

    /// <summary>监视单个 <c>.css</c> 文件的修改并在防抖后热更新。</summary>
    public static CssFileWatcher WatchCssFile(string filePath, string? styleKey = null, int debounceMs = 100)
    {
        if (string.IsNullOrEmpty(filePath))
            throw new ArgumentException("File path must not be null or empty.", nameof(filePath));

        string fullPath = Path.GetFullPath(filePath);
        string directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Cannot determine parent directory for file path.", nameof(filePath));
        string fileName = Path.GetFileName(fullPath);

        return new CssFileWatcher(directory, fileName, includeSubdirectories: false, styleKey ?? fullPath, debounceMs);
    }

    /// <summary>监视目录下所有 <c>.css</c> 文件的修改并在防抖后热更新。</summary>
    public static CssFileWatcher WatchDirectory(string directoryPath, bool includeSubdirectories = true, int debounceMs = 100)
    {
        string fullDir = Path.GetFullPath(directoryPath);
        return new CssFileWatcher(fullDir, "*.css", includeSubdirectories, fixedStyleKey: null, debounceMs);
    }

    void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        ScheduleReload(e.FullPath);
    }

    void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (_disposed) return;
        if (e.FullPath.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            ScheduleReload(e.FullPath);
        else if (_fixedStyleKey is null && e.OldFullPath.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
            HotReloadManager.RemoveStyle(Path.GetFullPath(e.OldFullPath));
    }

    void OnDeleted(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        string fullPath = Path.GetFullPath(e.FullPath);
        CancelTimer(fullPath);
        HotReloadManager.RemoveStyle(_fixedStyleKey ?? fullPath);
    }

    void ScheduleReload(string rawPath)
    {
        string fullPath = Path.GetFullPath(rawPath);
        lock (_gate)
        {
            if (_disposed) return;
            if (_timers.TryGetValue(fullPath, out var existing))
            {
                existing.Change(_debounceMs, Timeout.Infinite);
                return;
            }

            var timer = new Timer(OnDebounceElapsed, fullPath, _debounceMs, Timeout.Infinite);
            _timers[fullPath] = timer;
        }
    }

    void CancelTimer(string fullPath)
    {
        lock (_gate)
        {
            if (_timers.TryGetValue(fullPath, out var timer))
            {
                _timers.Remove(fullPath);
                timer.Dispose();
            }
        }
    }

    void OnDebounceElapsed(object? state)
    {
        if (state is not string fullPath) return;

        lock (_gate)
        {
            if (_disposed) return;
            if (_timers.TryGetValue(fullPath, out var timer))
            {
                _timers.Remove(fullPath);
                timer.Dispose();
            }
        }

        string? cssText = TryReadAllText(fullPath);
        if (cssText is null) return;

        string key = _fixedStyleKey ?? fullPath;
        HotReloadManager.ApplyStyleUpdate(key, cssText);
        StyleReloaded?.Invoke(key);
    }

    static string? TryReadAllText(string path)
    {
        const int MaxAttempts = 4;
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return null;
                return File.ReadAllText(path);
            }
            catch (IOException) when (attempt < MaxAttempts - 1)
            {
                Thread.Sleep(15);
            }
            catch (UnauthorizedAccessException) when (attempt < MaxAttempts - 1)
            {
                Thread.Sleep(15);
            }
            catch (IOException)
            {
                return null;
            }
        }
        return null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watcher.EnableRaisingEvents = false;
            foreach (var timer in _timers.Values)
                timer.Dispose();
            _timers.Clear();
        }
        _watcher.Dispose();
    }
}
