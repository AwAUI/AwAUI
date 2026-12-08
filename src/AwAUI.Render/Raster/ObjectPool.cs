using System;
using System.Buffers;
using System.Collections.Generic;

namespace AwAUI.Render.Raster;

/// <summary>
/// 通用对象池（P1 优化）- 用于复用临时分配的对象，减少 GC 压力。
/// 特别是在描边、阴影等操作中产生的大量临时对象。
/// </summary>
internal sealed class ObjectPool<T> where T : class
{
    readonly Func<T> _factory;
    readonly Action<T>? _reset;
    readonly Stack<T> _pool = new();
    readonly int _maxCapacity;
    int _rentCount;

    public ObjectPool(Func<T> factory, Action<T>? reset = null, int maxCapacity = 16)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _reset = reset;
        _maxCapacity = maxCapacity;
    }

    /// <summary>从池中获取对象，或创建新对象。</summary>
    public T Rent()
    {
        var obj = _pool.Count > 0 ? _pool.Pop() : _factory();
        _rentCount++;
        return obj;
    }

    /// <summary>将对象返回到池中。</summary>
    public void Return(T obj)
    {
        if (obj is null) return;
        _reset?.Invoke(obj);
        if (_pool.Count < _maxCapacity)
            _pool.Push(obj);
    }

    /// <summary>清空池中的所有对象。</summary>
    public void Clear() => _pool.Clear();

    /// <summary>本次运行周期中累计租用的对象数。</summary>
    public int RentCount => _rentCount;

    /// <summary>重置统计信息。</summary>
    internal void ResetStats() => _rentCount = 0;
}

/// <summary>
/// 按大小分层的缓冲区池（P1 优化）- 用于复用覆盖率数组、临时位图等固定大小缓冲。
/// 避免频繁分配大量临时堆对象。
/// </summary>
internal sealed class SizedBufferPool<T> where T : class
{
    struct PoolKey : IEquatable<PoolKey>
    {
        public int Size;

        public override int GetHashCode() => Size.GetHashCode();
        public override bool Equals(object? obj) => obj is PoolKey other && Equals(other);
        public bool Equals(PoolKey other) => Size == other.Size;
    }

    readonly Func<int, T> _factory;
    readonly Action<T>? _reset;
    readonly Dictionary<PoolKey, Stack<T>> _pools = new();
    readonly int _maxPoolsPerSize;

    public SizedBufferPool(Func<int, T> factory, Action<T>? reset = null, int maxPoolsPerSize = 4)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _reset = reset;
        _maxPoolsPerSize = maxPoolsPerSize;
    }

    /// <summary>从池中获取指定大小的缓冲区，或创建新缓冲区。</summary>
    public T Rent(int size)
    {
        var key = new PoolKey { Size = size };
        if (_pools.TryGetValue(key, out var stack) && stack.Count > 0)
            return stack.Pop();
        return _factory(size);
    }

    /// <summary>将缓冲区返回到池中。</summary>
    public void Return(T buffer, int size)
    {
        if (buffer is null) return;
        _reset?.Invoke(buffer);

        var key = new PoolKey { Size = size };
        if (!_pools.TryGetValue(key, out var stack))
        {
            stack = new Stack<T>(_maxPoolsPerSize);
            _pools[key] = stack;
        }

        if (stack.Count < _maxPoolsPerSize)
            stack.Push(buffer);
    }

    /// <summary>清空所有池。</summary>
    public void Clear() => _pools.Clear();
}

/// <summary>
/// 覆盖率数组缓存池（P1 优化 2.2）- 专用于缓存 float[] 覆盖率数组。
/// 在光栅化过程中，大量临时覆盖率数组频繁分配，导致 GC 压力。
/// 此池将其复用，预期减少 50-70% 的覆盖率数组分配。
/// </summary>
internal sealed class CoverageArrayPool
{
    struct CoverageKey : IEquatable<CoverageKey>
    {
        public int Size;

        public override int GetHashCode() => Size.GetHashCode();
        public override bool Equals(object? obj) => obj is CoverageKey other && Equals(other);
        public bool Equals(CoverageKey other) => Size == other.Size;
    }

    readonly Dictionary<CoverageKey, Stack<float[]>> _pools = new();
    readonly int _maxPoolsPerSize;
    int _rentCount;

    /// <summary>最小保留的覆盖率数组大小（防止超小数组溅出）。</summary>
    const int MinSizeToPool = 32;

    public CoverageArrayPool(int maxPoolsPerSize = 4)
    {
        _maxPoolsPerSize = maxPoolsPerSize;
    }

    /// <summary>从池中获取指定大小的覆盖率数组，或分配新数组。</summary>
    public float[] Rent(int size)
    {
        // 只池化超过最小值的数组，小数组直接分配避免碎片
        if (size < MinSizeToPool)
            return new float[size];

        var key = new CoverageKey { Size = size };
        if (_pools.TryGetValue(key, out var stack) && stack.Count > 0)
        {
            _rentCount++;
            return stack.Pop();
        }

        _rentCount++;
        return new float[size];
    }

    /// <summary>将覆盖率数组返回到池中。</summary>
    public void Return(float[] array)
    {
        if (array is null || array.Length < MinSizeToPool)
            return;

        var key = new CoverageKey { Size = array.Length };
        if (!_pools.TryGetValue(key, out var stack))
        {
            stack = new Stack<float[]>(_maxPoolsPerSize);
            _pools[key] = stack;
        }

        if (stack.Count < _maxPoolsPerSize)
            stack.Push(array);
    }

    /// <summary>清空所有池。</summary>
    public void Clear() => _pools.Clear();

    /// <summary>本次运行周期中累计租用的覆盖率数组数。</summary>
    public int RentCount => _rentCount;

    /// <summary>重置统计信息。</summary>
    internal void ResetStats() => _rentCount = 0;
}
