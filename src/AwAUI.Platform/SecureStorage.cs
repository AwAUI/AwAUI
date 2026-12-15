using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AwAUI.Platform;

/// <summary>
/// 操作系统安全凭证存储抽象（design/59，D96）：
/// 用于安全保存 OAuth Token、API Key、连接口令等敏感信息。
/// 对应 Windows Credential Manager、macOS/iOS Keychain、Linux 用户隔离存储、Android Keystore / HarmonyOS HUKS。
/// 经 <see cref="PlatformBackend.GetService{T}"/> 查询；遵循 D23 使用抽象类。
/// </summary>
public abstract class SecureStorage
{
    /// <summary>当前平台是否具备安全存储实现。</summary>
    public virtual bool IsSupported => true;

    /// <summary>读取指定键对应的机密值；不存在时返回 null。</summary>
    public abstract Task<string?> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>写入或覆盖指定键对应的机密值。</summary>
    public abstract Task SetAsync(string key, string value, CancellationToken cancellationToken = default);

    /// <summary>删除指定键；若键存在且已删除返回 true。</summary>
    public abstract Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>清空当前应用命名空间下由本服务写入的全部机密项。</summary>
    public abstract Task ClearAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// 基于内存字典的 <see cref="SecureStorage"/> 实现（供无头测试与自定义测试宿主使用）。
/// </summary>
public sealed class MemorySecureStorage : SecureStorage
{
    readonly object _gate = new();
    readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);

    public override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        lock (_gate)
            return Task.FromResult(_entries.TryGetValue(key, out var v) ? v : null);
    }

    public override Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (value is null) throw new ArgumentNullException(nameof(value));
        lock (_gate) _entries[key] = value;
        return Task.CompletedTask;
    }

    public override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        lock (_gate) return Task.FromResult(_entries.Remove(key));
    }

    public override Task ClearAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) _entries.Clear();
        return Task.CompletedTask;
    }
}

/// <summary>
/// 用户独占权限（Unix <c>0600</c>）文件隔离的 <see cref="SecureStorage"/> 回退实现（Linux 无 Keyring 服务或容器环境使用）。
/// </summary>
public sealed class UserIsolatedFileSecureStorage : SecureStorage
{
    readonly object _gate = new();
    readonly string _filePath;
    Dictionary<string, string>? _cache;

    public UserIsolatedFileSecureStorage(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path must not be null or whitespace.", nameof(filePath));
        _filePath = filePath;
    }

    public static string GetDefaultPath(string appId) =>
        JsonFilePreferencesStore.GetDefaultPath(appId, "secrets.json");

    public override Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        lock (_gate)
        {
            var map = EnsureLoaded();
            return Task.FromResult(map.TryGetValue(key, out var v) ? v : null);
        }
    }

    public override Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        if (value is null) throw new ArgumentNullException(nameof(value));
        lock (_gate)
        {
            var map = EnsureLoaded();
            map[key] = value;
            SaveLocked(map);
        }
        return Task.CompletedTask;
    }

    public override Task<bool> RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key)) throw new ArgumentException("Key must not be null or empty.", nameof(key));
        lock (_gate)
        {
            var map = EnsureLoaded();
            if (!map.Remove(key)) return Task.FromResult(false);
            SaveLocked(map);
            return Task.FromResult(true);
        }
    }

    public override Task ClearAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _cache = new Dictionary<string, string>(StringComparer.Ordinal);
            try { if (File.Exists(_filePath)) File.Delete(_filePath); } catch { }
        }
        return Task.CompletedTask;
    }

    Dictionary<string, string> EnsureLoaded()
    {
        if (_cache is not null) return _cache;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_filePath))
            {
                using var stream = File.OpenRead(_filePath);
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in doc.RootElement.EnumerateObject())
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String)
                            map[prop.Name] = prop.Value.GetString() ?? string.Empty;
                    }
                }
            }
        }
        catch { }
        _cache = map;
        return map;
    }

    void SaveLocked(Dictionary<string, string> map)
    {
        string? dir = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
            if (!OperatingSystem.IsWindows())
            {
                try { File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
                catch { }
            }
        }

        string tempPath = _filePath + ".tmp";
        // 先删除可能残留的临时文件：UnixCreateMode 只在新建文件时生效，必须保证文件从创建起就是 0600
        try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var stream = new FileStream(tempPath, options))
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var kv in map) writer.WriteString(kv.Key, kv.Value);
            writer.WriteEndObject();
            writer.Flush();
        }
        File.Move(tempPath, _filePath, overwrite: true);
    }
}
