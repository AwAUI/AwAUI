using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace AwAUI.Interop;

/// <summary>
/// Objective-C 的类与选择器在进程中地址稳定。保留 NativeAOT 字面量的按引用快速查找，
/// 冷启动注册新名称时只插入对应的条目，避免每次发布都复制整张表。
/// </summary>
internal sealed class ObjCNameCache
{
    const int MaxReferences = 2048;
    readonly ConcurrentDictionary<string, IntPtr> _references = new(1, 31, ReferenceComparer.Instance);
    readonly ConcurrentDictionary<string, IntPtr> _names = new(1, 31, StringComparer.Ordinal);
    readonly Func<string, IntPtr> _resolve;
    int _referenceCount;

    public ObjCNameCache(Func<string, IntPtr> resolve) => _resolve = resolve;

    public IntPtr Get(string name)
    {
        if (_references.TryGetValue(name, out var value)) return value;
        if (_names.TryGetValue(name, out value) && Volatile.Read(ref _referenceCount) >= MaxReferences)
            return value;
        return Register(name);
    }

    IntPtr Register(string name)
    {
        lock (_names)
        {
            if (!_names.TryGetValue(name, out var value))
            {
                value = _resolve(name);
                // 框架可能稍后才加载，不能缓存 objc_getClass 的失败结果。
                if (value == IntPtr.Zero) return value;
                _names.TryAdd(name, value);
            }
            if (_referenceCount < MaxReferences && _references.TryAdd(name, value))
                Volatile.Write(ref _referenceCount, _referenceCount + 1);
            return value;
        }
    }

    sealed class ReferenceComparer : IEqualityComparer<string>
    {
        public static readonly ReferenceComparer Instance = new();
        public bool Equals(string? x, string? y) => ReferenceEquals(x, y);
        public int GetHashCode(string obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
