using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AwAUI.Cli;

/// <summary><c>dev/watch</c> 识别的源文件变化类别。</summary>
public enum DevSourceChangeKind
{
    Style,
    Markup,
    CSharp,
    Project,
}

/// <summary>一次经防抖后的源文件变化。</summary>
internal sealed class DevSourceChange
{
    public DevSourceChange(string path, DevSourceChangeKind kind, bool deleted)
    {
        Path = path;
        Kind = kind;
        Deleted = deleted;
    }

    public string Path { get; }
    public DevSourceChangeKind Kind { get; }
    public bool Deleted { get; }
}

/// <summary>
/// 开发循环的源文件监视器：只负责产生 AwAUI 语义的终端提示；
/// 实际增量编译、热重载或重启仍由 dotnet watch 执行。
/// </summary>
internal sealed class DevChangeWatcher : IDisposable
{
    readonly string _rootDirectory;
    readonly int _debounceMs;
    readonly object _gate = new();
    readonly Dictionary<string, Timer> _timers = new(StringComparer.OrdinalIgnoreCase);
    readonly FileSystemWatcher _watcher;
    bool _started;
    bool _disposed;

    public DevChangeWatcher(string directoryPath, int debounceMs = 120)
    {
        if (string.IsNullOrEmpty(directoryPath))
            throw new ArgumentException("Directory path must not be null or empty.", nameof(directoryPath));
        if (debounceMs < 0)
            throw new ArgumentOutOfRangeException(nameof(debounceMs));

        _rootDirectory = Path.GetFullPath(directoryPath);
        _debounceMs = debounceMs;
        _watcher = new FileSystemWatcher(_rootDirectory)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.CreationTime | NotifyFilters.Size,
        };
        _watcher.Changed += OnFileEvent;
        _watcher.Created += OnFileEvent;
        _watcher.Deleted += OnFileEvent;
        _watcher.Renamed += OnRenamed;
    }

    public event Action<DevSourceChange>? ChangeDetected;

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(DevChangeWatcher));
            if (_started) return;
            _started = true;
            _watcher.EnableRaisingEvents = true;
        }
    }

    /// <summary>按扩展名分类；不关心的文件返回 null。</summary>
    internal static DevSourceChangeKind? Classify(string path)
    {
        if (path.EndsWith(".awaui", StringComparison.OrdinalIgnoreCase)) return DevSourceChangeKind.Markup;
        if (path.EndsWith(".css", StringComparison.OrdinalIgnoreCase)) return DevSourceChangeKind.Style;
        if (path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) return DevSourceChangeKind.CSharp;
        if (path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".props", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".targets", StringComparison.OrdinalIgnoreCase))
        {
            return DevSourceChangeKind.Project;
        }
        return null;
    }

    internal bool IsIgnoredPath(string fullPath)
    {
        string relative;
        try
        {
            relative = Path.GetRelativePath(_rootDirectory, fullPath);
        }
        catch (ArgumentException)
        {
            return true;
        }

        if (relative.StartsWith("..", StringComparison.Ordinal)) return true;
        string[] segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (string segment in segments)
        {
            if (string.Equals(segment, "bin", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, "obj", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, "node_modules", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(segment, ".git", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        Schedule(e.FullPath, deleted: e.ChangeType == WatcherChangeTypes.Deleted);
    }

    void OnRenamed(object sender, RenamedEventArgs e)
    {
        Schedule(e.FullPath, deleted: false);
    }

    void Schedule(string rawPath, bool deleted)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(rawPath);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            return;
        }

        if (IsIgnoredPath(fullPath)) return;
        DevSourceChangeKind? kind = Classify(fullPath);
        if (kind is null) return;

        lock (_gate)
        {
            if (_disposed) return;
            var change = new DevSourceChange(fullPath, kind.Value, deleted);
            if (_timers.TryGetValue(fullPath, out var existing))
            {
                existing.Dispose();
                _timers.Remove(fullPath);
            }
            _timers[fullPath] = new Timer(OnDebounceElapsed, change, _debounceMs, Timeout.Infinite);
        }
    }

    void OnDebounceElapsed(object? state)
    {
        if (state is not DevSourceChange change) return;
        lock (_gate)
        {
            if (_disposed) return;
            if (_timers.TryGetValue(change.Path, out var timer))
            {
                _timers.Remove(change.Path);
                timer.Dispose();
            }
        }
        ChangeDetected?.Invoke(change);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _watcher.EnableRaisingEvents = false;
            foreach (var timer in _timers.Values) timer.Dispose();
            _timers.Clear();
        }
        _watcher.Dispose();
    }
}
