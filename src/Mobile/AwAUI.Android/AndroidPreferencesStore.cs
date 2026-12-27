using System;
using Android.Content;
using AwAUI.Mobile;
using AwAUI.Platform;

namespace AwAUI.Android;

/// <summary>
/// Android 原生持久化首选项存储（基于应用私有 <see cref="ISharedPreferences"/>）。
/// 所有强类型读写通过基类不变区域性字符串原语存储，避免 <c>SharedPreferences</c> 缺少 <c>double</c>
/// 以及跨类型读取抛出 <see cref="Java.Lang.ClassCastException"/> 的问题。
/// </summary>
public sealed class AndroidPreferencesStore : PreferencesStore
{
    static readonly object s_sharedGate = new();
    static AndroidPreferencesStore? s_shared;

    readonly object _gate = new();
    readonly ISharedPreferences _preferences;
    readonly bool _autoFlush;

    public AndroidPreferencesStore(
        Context context,
        string preferencesName = MobileStorageNaming.AndroidPreferencesName,
        bool autoFlush = true)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        if (string.IsNullOrWhiteSpace(preferencesName))
            throw new ArgumentException("Preferences name must not be null or whitespace.", nameof(preferencesName));

        Context appContext = context.ApplicationContext ?? context;
        _preferences = appContext.GetSharedPreferences(preferencesName.Trim(), FileCreationMode.Private)
            ?? throw new InvalidOperationException($"Android SharedPreferences '{preferencesName}' is unavailable.");
        _autoFlush = autoFlush;
    }

    internal static AndroidPreferencesStore GetShared(Context context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        lock (s_sharedGate)
            return s_shared ??= new AndroidPreferencesStore(context);
    }

    public override bool ContainsKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        lock (_gate)
            return _preferences.Contains(key);
    }

    public override string? GetString(string key, string? defaultValue = null)
    {
        if (string.IsNullOrEmpty(key)) return defaultValue;
        lock (_gate)
        {
            if (!_preferences.Contains(key)) return defaultValue;
            try
            {
                return _preferences.GetString(key, defaultValue) ?? defaultValue;
            }
            catch (Java.Lang.ClassCastException)
            {
                return defaultValue;
            }
        }
    }

    public override void SetString(string key, string value)
    {
        if (string.IsNullOrEmpty(key))
            throw new ArgumentException("Key must not be null or empty.", nameof(key));

        string normalized = value ?? string.Empty;
        lock (_gate)
        {
            using var editor = _preferences.Edit()
                ?? throw new InvalidOperationException("Android SharedPreferences editor is unavailable.");
            editor.PutString(key, normalized);
            PersistLocked(editor);
        }
        RaiseChanged(key);
    }

    public override bool Remove(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        lock (_gate)
        {
            if (!_preferences.Contains(key)) return false;
            using var editor = _preferences.Edit()
                ?? throw new InvalidOperationException("Android SharedPreferences editor is unavailable.");
            editor.Remove(key);
            PersistLocked(editor);
        }
        RaiseChanged(key);
        return true;
    }

    public override void Clear()
    {
        lock (_gate)
        {
            using var editor = _preferences.Edit()
                ?? throw new InvalidOperationException("Android SharedPreferences editor is unavailable.");
            editor.Clear();
            PersistLocked(editor);
        }
        RaiseChanged(null);
    }

    public override void Flush()
    {
        lock (_gate)
        {
            using var editor = _preferences.Edit();
            if (editor is not null && !editor.Commit())
                throw new InvalidOperationException("Failed to flush Android SharedPreferences.");
        }
    }

    void PersistLocked(ISharedPreferencesEditor editor)
    {
        if (_autoFlush)
        {
            if (!editor.Commit())
                throw new InvalidOperationException("Failed to commit Android SharedPreferences.");
        }
        else
        {
            editor.Apply();
        }
    }
}
