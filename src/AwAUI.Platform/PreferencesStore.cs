using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace AwAUI.Platform;

/// <summary>
/// 跨平台轻量键值偏好存储抽象（design/59，D97）：
/// 用于持久化主题、语言、字号、窗口位置、最近工作区等非敏感配置；全强类型、零反射且 NativeAOT 安全。
/// </summary>
public abstract class PreferencesStore
{
    /// <summary>平台是否真正提供这项服务；<see cref="PlatformServices"/> 在平台缺失时返回的占位实现为 false。</summary>
    public virtual bool IsSupported => true;

    /// <summary>键被写入、删除或清空时触发；清空全部时参数为 null。</summary>
    public event Action<string?>? Changed;

    public abstract bool ContainsKey(string key);
    public abstract string? GetString(string key, string? defaultValue = null);
    public abstract void SetString(string key, string value);

    // 强类型读写默认以不变区域性的字符串形式存放；自定义存储只需实现字符串原语，也可按需覆盖为原生类型。
    public virtual int GetInt(string key, int defaultValue = 0) =>
        int.TryParse(GetString(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : defaultValue;

    public virtual void SetInt(string key, int value) =>
        SetString(key, value.ToString(CultureInfo.InvariantCulture));

    public virtual long GetLong(string key, long defaultValue = 0) =>
        long.TryParse(GetString(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : defaultValue;

    public virtual void SetLong(string key, long value) =>
        SetString(key, value.ToString(CultureInfo.InvariantCulture));

    public virtual double GetDouble(string key, double defaultValue = 0) =>
        double.TryParse(GetString(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : defaultValue;

    public virtual void SetDouble(string key, double value) =>
        SetString(key, value.ToString("R", CultureInfo.InvariantCulture));

    public virtual bool GetBool(string key, bool defaultValue = false) =>
        bool.TryParse(GetString(key), out bool v) ? v : defaultValue;

    public virtual void SetBool(string key, bool value) =>
        SetString(key, value ? "true" : "false");

    public abstract bool Remove(string key);
    public abstract void Clear();

    /// <summary>立即把内存更改落盘（内存实现为空操作）。</summary>
    public virtual void Flush() { }

    protected void RaiseChanged(string? key) => Changed?.Invoke(key);
}

/// <summary>基于内存字典的 <see cref="PreferencesStore"/>（无头测试与临时会话使用）。</summary>
public sealed class MemoryPreferencesStore : PreferencesStore
{
    readonly object _gate = new();
    readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public override bool ContainsKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        lock (_gate) return _values.ContainsKey(key);
    }

    public override string? GetString(string key, string? defaultValue = null)
    {
        if (string.IsNullOrEmpty(key)) return defaultValue;
        lock (_gate) return _values.TryGetValue(key, out var v) ? v : defaultValue;
    }

    public override void SetString(string key, string value)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        lock (_gate) _values[key] = value ?? string.Empty;
        RaiseChanged(key);
    }

    public override bool Remove(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        bool removed;
        lock (_gate) removed = _values.Remove(key);
        if (removed) RaiseChanged(key);
        return removed;
    }

    public override void Clear()
    {
        lock (_gate) _values.Clear();
        RaiseChanged(null);
    }
}

/// <summary>
/// 原子落盘的 JSON 文件首选项存储（design/59，D97）：
/// 基于 <see cref="Utf8JsonWriter"/> 与 <see cref="JsonDocument"/>，零反射、NativeAOT 安全，写入时走 <c>.tmp</c> 原子替换。
/// </summary>
public sealed class JsonFilePreferencesStore : PreferencesStore
{
    readonly object _gate = new();
    readonly string _filePath;
    readonly bool _autoFlush;
    readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    bool _loaded;

    public JsonFilePreferencesStore(string filePath, bool autoFlush = true)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path must not be null or whitespace.", nameof(filePath));
        _filePath = filePath;
        _autoFlush = autoFlush;
    }

    /// <summary>底层持久化文件路径。</summary>
    public string FilePath => _filePath;

    /// <summary>
    /// 按操作系统规范计算默认配置目录路径（Windows <c>%LOCALAPPDATA%</c>、macOS <c>~/Library/Application Support</c>、
    /// Linux <c>$XDG_CONFIG_HOME</c> / <c>~/.config</c>）。
    /// </summary>
    public static string GetDefaultPath(string appId, string fileName = "preferences.json")
    {
        if (string.IsNullOrWhiteSpace(appId))
            throw new ArgumentException("AppId must not be null or whitespace.", nameof(appId));

        string safeAppId = SanitizePathSegment(appId.Trim());
        string baseDir;
        if (OperatingSystem.IsWindows())
        {
            baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        }
        else if (OperatingSystem.IsMacOS())
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            baseDir = Path.Combine(home, "Library", "Application Support");
        }
        else
        {
            string? xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            baseDir = !string.IsNullOrWhiteSpace(xdg)
                ? xdg
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        if (string.IsNullOrWhiteSpace(baseDir))
            baseDir = Path.GetTempPath();

        return Path.Combine(baseDir, safeAppId, fileName);
    }

    internal static string SanitizePathSegment(string input)
    {
        Span<char> buffer = input.Length <= 128 ? stackalloc char[input.Length] : new char[input.Length];
        for (int i = 0; i < input.Length; i++)
        {
            char c = input[i];
            buffer[i] = char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_';
        }
        return new string(buffer);
    }

    public override bool ContainsKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _values.ContainsKey(key);
        }
    }

    public override string? GetString(string key, string? defaultValue = null)
    {
        if (string.IsNullOrEmpty(key)) return defaultValue;
        lock (_gate)
        {
            EnsureLoadedLocked();
            return _values.TryGetValue(key, out var v) ? v : defaultValue;
        }
    }

    public override void SetString(string key, string value)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        lock (_gate)
        {
            EnsureLoadedLocked();
            _values[key] = value ?? string.Empty;
            if (_autoFlush) SaveLocked();
        }
        RaiseChanged(key);
    }

    public override bool Remove(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        bool removed;
        lock (_gate)
        {
            EnsureLoadedLocked();
            removed = _values.Remove(key);
            if (removed && _autoFlush) SaveLocked();
        }
        if (removed) RaiseChanged(key);
        return removed;
    }

    public override void Clear()
    {
        lock (_gate)
        {
            _loaded = true;
            _values.Clear();
            if (_autoFlush) SaveLocked();
        }
        RaiseChanged(null);
    }

    public override void Flush()
    {
        lock (_gate)
        {
            EnsureLoadedLocked();
            SaveLocked();
        }
    }

    void EnsureLoadedLocked()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(_filePath)) return;
            using var stream = File.OpenRead(_filePath);
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                _values[prop.Name] = prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString() ?? string.Empty,
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => prop.Value.GetRawText(),
                    _ => prop.Value.GetRawText(),
                };
            }
        }
        catch { }
    }

    void SaveLocked()
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        string tempPath = _filePath + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (var kv in _values) writer.WriteString(kv.Key, kv.Value);
            writer.WriteEndObject();
            writer.Flush();
        }
        File.Move(tempPath, _filePath, overwrite: true);
    }
}

/// <summary>用于持久化的窗口几何与状态快照（逻辑像素，design/59，D97）。</summary>
public readonly record struct WindowBoundsSnapshot(Point Position, Size Size, WindowState State);

/// <summary>窗口几何状态持久化与多显示器防脱屏钳制辅助工具。</summary>
public static class WindowBoundsPersistence
{
    public static void Save(PreferencesStore store, string keyPrefix, WindowBoundsSnapshot snapshot)
    {
        if (store is null) throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(keyPrefix)) throw new ArgumentException("Key prefix must not be empty.", nameof(keyPrefix));

        store.SetDouble(keyPrefix + ".x", snapshot.Position.X);
        store.SetDouble(keyPrefix + ".y", snapshot.Position.Y);
        store.SetDouble(keyPrefix + ".w", snapshot.Size.Width);
        store.SetDouble(keyPrefix + ".h", snapshot.Size.Height);
        store.SetInt(keyPrefix + ".state", (int)snapshot.State);
    }

    public static bool TryLoad(PreferencesStore store, string keyPrefix, out WindowBoundsSnapshot snapshot)
    {
        snapshot = default;
        if (store is null || string.IsNullOrWhiteSpace(keyPrefix)) return false;
        if (!store.ContainsKey(keyPrefix + ".w") || !store.ContainsKey(keyPrefix + ".h")) return false;

        double w = store.GetDouble(keyPrefix + ".w");
        double h = store.GetDouble(keyPrefix + ".h");
        if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0) return false;

        double x = store.GetDouble(keyPrefix + ".x");
        double y = store.GetDouble(keyPrefix + ".y");
        if (!double.IsFinite(x) || !double.IsFinite(y)) x = y = 0;

        int rawState = store.GetInt(keyPrefix + ".state");
        var state = rawState is >= (int)WindowState.Normal and <= (int)WindowState.FullScreen
            ? (WindowState)rawState
            : WindowState.Normal;
        // 不应把最小化直接恢复成启动态
        if (state == WindowState.Minimized) state = WindowState.Normal;

        snapshot = new WindowBoundsSnapshot(new Point((float)x, (float)y), new Size((float)w, (float)h), state);
        return true;
    }

    /// <summary>将恢复的窗口几何钳制到当前可用显示器工作区内，防止拔掉外接屏后窗口出现在屏幕外。</summary>
    public static WindowBoundsSnapshot ClampToScreens(WindowBoundsSnapshot snapshot, Screens? screens)
    {
        if (screens is null || screens.All.Count == 0) return snapshot;

        var rect = new Rect(snapshot.Position.X, snapshot.Position.Y, snapshot.Size.Width, snapshot.Size.Height);
        Screen target = screens.Primary;
        double bestOverlap = -1;

        foreach (var screen in screens.All)
        {
            var wa = screen.WorkingArea;
            double ox = Math.Max(0, Math.Min(rect.Right, wa.Right) - Math.Max(rect.X, wa.X));
            double oy = Math.Max(0, Math.Min(rect.Bottom, wa.Bottom) - Math.Max(rect.Y, wa.Y));
            double area = ox * oy;
            if (area > bestOverlap)
            {
                bestOverlap = area;
                target = screen;
            }
        }

        var work = target.WorkingArea;
        float w = Math.Min(snapshot.Size.Width, Math.Max(100f, work.Width));
        float h = Math.Min(snapshot.Size.Height, Math.Max(100f, work.Height));
        float x = Math.Clamp(snapshot.Position.X, work.X, Math.Max(work.X, work.Right - w));
        float y = Math.Clamp(snapshot.Position.Y, work.Y, Math.Max(work.Y, work.Bottom - h));
        return new WindowBoundsSnapshot(new Point(x, y), new Size(w, h), snapshot.State);
    }
}
