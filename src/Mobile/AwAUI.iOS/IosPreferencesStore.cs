using System;
using AwAUI.Mobile;
using AwAUI.Platform;
using Foundation;

namespace AwAUI.iOS;

/// <summary>
/// iOS 原生持久化首选项存储（基于 <see cref="NSUserDefaults"/>）。
/// 所有键使用统一命名空间前缀写入，确保 <see cref="Clear"/> 只删除本存储管理的键而不影响系统默认项或宿主自有键。
/// </summary>
public sealed class IosPreferencesStore : PreferencesStore
{
    static readonly object s_sharedGate = new();
    static IosPreferencesStore? s_shared;

    readonly object _gate = new();
    readonly NSUserDefaults _defaults;
    readonly string _keyPrefix;

    public IosPreferencesStore(
        NSUserDefaults? defaults = null,
        string keyPrefix = MobileStorageNaming.IosPreferencesKeyPrefix)
    {
        if (string.IsNullOrEmpty(keyPrefix))
            throw new ArgumentException("Key prefix must not be null or empty.", nameof(keyPrefix));
        _defaults = defaults ?? NSUserDefaults.StandardUserDefaults;
        _keyPrefix = keyPrefix;
    }

    internal static IosPreferencesStore Shared
    {
        get
        {
            lock (s_sharedGate)
                return s_shared ??= new IosPreferencesStore();
        }
    }

    public override bool ContainsKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        string storageKey = MobileStorageNaming.BuildIosPreferenceKey(key, _keyPrefix);
        lock (_gate)
            return _defaults[storageKey] is not null;
    }

    public override string? GetString(string key, string? defaultValue = null)
    {
        if (string.IsNullOrEmpty(key)) return defaultValue;
        string storageKey = MobileStorageNaming.BuildIosPreferenceKey(key, _keyPrefix);
        lock (_gate)
        {
            if (_defaults[storageKey] is null)
                return defaultValue;
            return _defaults.StringForKey(storageKey) ?? defaultValue;
        }
    }

    public override void SetString(string key, string value)
    {
        string storageKey = MobileStorageNaming.BuildIosPreferenceKey(key, _keyPrefix);
        string normalized = value ?? string.Empty;
        lock (_gate)
        {
            _defaults.SetString(normalized, storageKey);
            SynchronizeLocked();
        }
        RaiseChanged(key);
    }

    public override bool Remove(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        string storageKey = MobileStorageNaming.BuildIosPreferenceKey(key, _keyPrefix);
        lock (_gate)
        {
            if (_defaults[storageKey] is null)
                return false;
            _defaults.RemoveObject(storageKey);
            SynchronizeLocked();
        }
        RaiseChanged(key);
        return true;
    }

    public override void Clear()
    {
        lock (_gate)
        {
            using var snapshot = _defaults.ToDictionary();
            NSObject[] keys = snapshot.Keys;
            for (int i = 0; i < keys.Length; i++)
            {
                string? rawKey = (keys[i] as NSString)?.ToString() ?? keys[i]?.ToString();
                if (MobileStorageNaming.IsManagedIosPreferenceKey(rawKey, _keyPrefix))
                    _defaults.RemoveObject(rawKey!);
            }
            SynchronizeLocked();
        }
        RaiseChanged(null);
    }

    public override void Flush()
    {
        lock (_gate)
            SynchronizeLocked();
    }

    void SynchronizeLocked()
    {
#pragma warning disable CA1422 // 进程立即终止场景下显式刷新 cfprefsd 缓存
        _defaults.Synchronize();
#pragma warning restore CA1422
    }
}
