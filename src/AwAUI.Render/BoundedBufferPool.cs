using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace AwAUI.Render;

/// <summary>
/// 有界且可主动清空的数组缓冲池：用于替代不会随 GC 或 <c>TrimMemory</c> 回收的
/// <see cref="System.Buffers.ArrayPool{T}.Create(int, int)"/>（<c>ConfigurableArrayPool</c>），
/// 既在常规尺寸下复用缓冲、避免逐帧 LOH 分配，又把静态总驻留字节严格限制在 <c>maxTotalBytes</c> 以内，
/// 并支持空闲或内存收缩时一键释放回 GC。
/// </summary>
internal sealed class BoundedBufferPool<T> where T : unmanaged
{
    const int MinBucketShift = 4; // 16 elements
    const int MinBucketLength = 1 << MinBucketShift;

    readonly object _gate = new();
    readonly int _maxArrayLength;
    readonly long _maxTotalBytes;
    readonly int _maxArraysPerBucket;
    readonly T[]?[][] _buckets;
    readonly int[] _counts;
    long _totalBytes;

    public BoundedBufferPool(int maxArrayLength, long maxTotalBytes, int maxArraysPerBucket = 4)
    {
        if (maxArrayLength < MinBucketLength)
            throw new ArgumentOutOfRangeException(nameof(maxArrayLength));
        if (maxTotalBytes < 0)
            throw new ArgumentOutOfRangeException(nameof(maxTotalBytes));
        if (maxArraysPerBucket < 1)
            throw new ArgumentOutOfRangeException(nameof(maxArraysPerBucket));

        _maxArrayLength = (int)BitOperations.RoundUpToPowerOf2((uint)maxArrayLength);
        _maxTotalBytes = maxTotalBytes;
        _maxArraysPerBucket = maxArraysPerBucket;

        int bucketCount = BitOperations.Log2((uint)_maxArrayLength) - MinBucketShift + 1;
        _buckets = new T[]?[bucketCount][];
        _counts = new int[bucketCount];
    }

    public int MaxArrayLength => _maxArrayLength;
    public long MaxTotalBytes => _maxTotalBytes;

    public long PooledBytes
    {
        get
        {
            lock (_gate) return _totalBytes;
        }
    }

    public T[] Rent(int minimumLength)
    {
        if (minimumLength <= 0) return Array.Empty<T>();
        if (minimumLength > _maxArrayLength) return new T[minimumLength];

        uint rounded = BitOperations.RoundUpToPowerOf2((uint)Math.Max(MinBucketLength, minimumLength));
        if (rounded > (uint)_maxArrayLength) return new T[minimumLength];

        int bucketIndex = BitOperations.Log2(rounded) - MinBucketShift;
        lock (_gate)
        {
            int count = _counts[bucketIndex];
            if (count > 0)
            {
                var bucket = _buckets[bucketIndex]!;
                int idx = count - 1;
                var array = bucket[idx]!;
                bucket[idx] = null;
                _counts[bucketIndex] = idx;
                _totalBytes -= (long)array.Length * Unsafe.SizeOf<T>();
                return array;
            }
        }

        return new T[(int)rounded];
    }

    public void Return(T[]? array)
    {
        if (array is null || array.Length < MinBucketLength || array.Length > _maxArrayLength)
            return;
        if (!BitOperations.IsPow2(array.Length))
            return;

        long bytes = (long)array.Length * Unsafe.SizeOf<T>();
        if (bytes > _maxTotalBytes)
            return;

        int bucketIndex = BitOperations.Log2((uint)array.Length) - MinBucketShift;
        lock (_gate)
        {
            int count = _counts[bucketIndex];
            if (count >= _maxArraysPerBucket || _totalBytes + bytes > _maxTotalBytes)
                return;

            var bucket = _buckets[bucketIndex] ??= new T[]?[_maxArraysPerBucket];
            bucket[count] = array;
            _counts[bucketIndex] = count + 1;
            _totalBytes += bytes;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (_totalBytes == 0) return;
            for (int i = 0; i < _buckets.Length; i++)
            {
                int count = _counts[i];
                if (count > 0 && _buckets[i] is { } bucket)
                {
                    Array.Clear(bucket, 0, count);
                    _counts[i] = 0;
                }
            }
            _totalBytes = 0;
        }
    }
}
