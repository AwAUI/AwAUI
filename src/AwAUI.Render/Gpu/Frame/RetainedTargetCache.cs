using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AwAUI.Graphics;
using AwAUI.Render.Rhi;

namespace AwAUI.Render.Gpu.Frame;

/// <summary>
/// 离屏结果的内容签名：决定其像素的全部输入（实例字节、裁剪形状、图集页代数……）按顺序写成一段字节，外加按引用比较的对象。
/// 两个签名逐字节相等即可断定渲染结果相同；比较的是原始内容而不是哈希，不存在碰撞。
/// </summary>
internal sealed class RetainedSignature
{
    /// <summary>签名的字节上限：超出时放弃缓存（内容过多，比较的收益不再明显）。</summary>
    public const int MaxBytes = 256 << 10;

    // 普通窗口不会用到全部离屏缓存槽，只给实际记录签名的槽分配缓冲区。
    byte[] _bytes = Array.Empty<byte>();
    int _length;
    readonly List<object> _references = new();

    /// <summary>按值（<see cref="object.Equals(object)"/>）比较的附加键，例如滤镜。</summary>
    public object? Key { get; private set; }

    public int Length => _length;

    public void Reset(object? key = null)
    {
        _length = 0;
        _references.Clear();
        Key = key;
    }

    /// <summary>追加一个值；超出 <see cref="MaxBytes"/> 时返回 false。</summary>
    public bool Write<T>(in T value) where T : unmanaged
    {
        int size = Unsafe.SizeOf<T>();
        if (_length + size > MaxBytes) return false;
        if (_length + size > _bytes.Length)
            Array.Resize(ref _bytes, Math.Min(MaxBytes, Math.Max(_length + size, _bytes.Length == 0 ? 4096 : _bytes.Length * 2)));
        Unsafe.WriteUnaligned(ref _bytes[_length], value);
        _length += size;
        return true;
    }

    /// <summary>追加一个按引用比较的对象。</summary>
    public bool WriteReference(object value)
    {
        _references.Add(value);
        return Write(_references.Count);
    }

    public bool Matches(RetainedSignature other)
    {
        if (_length != other._length || _references.Count != other._references.Count || !Equals(Key, other.Key)) return false;
        for (int i = 0; i < _references.Count; i++)
            if (!ReferenceEquals(_references[i], other._references[i])) return false;
        return new ReadOnlySpan<byte>(_bytes, 0, _length).SequenceEqual(new ReadOnlySpan<byte>(other._bytes, 0, other._length));
    }

    public void CopyFrom(RetainedSignature other)
    {
        if (_bytes.Length < other._length) _bytes = new byte[other._bytes.Length];
        new ReadOnlySpan<byte>(other._bytes, 0, other._length).CopyTo(_bytes);
        _length = other._length;
        _references.Clear();
        _references.AddRange(other._references);
        Key = other.Key;
    }
}

/// <summary>
/// 跨帧复用的离屏结果（背景滤镜的模糊结果、大阴影的覆盖率）。条目以 <see cref="RetainedSignature"/> 为键并独占一张纹理：
/// 内容没变的帧直接采样上次的纹理，不拷贝目标、不打断渲染通道、不重新执行滤镜。
/// <para>
/// 条目只有在渲染它的那次编码成功之后才可命中（<see cref="Commit"/>）；丢帧、异常或命令未提交时作废，因此不会读到没有写入的纹理。
/// </para>
/// </summary>
internal sealed class RetainedTargetCache : IDisposable
{
    /// <summary>未命中超过这么多帧的条目被淘汰。</summary>
    public const long MaxAgeFrames = 30;

    /// <summary>纹理淘汰后延迟释放的帧数（覆盖在途帧）。</summary>
    const long RetiredDelayFrames = 4;

    internal enum State : byte
    {
        Empty,
        /// <summary>只记录了签名：下一帧再次出现才值得占用纹理。</summary>
        Seen,
        /// <summary>本次录制将重新渲染，编码成功后转为 <see cref="Valid"/>。</summary>
        Pending,
        Valid,
    }

    public sealed class Entry
    {
        internal readonly RetainedTargetCache Owner;
        internal readonly RetainedSignature Signature = new();
        internal State EntryState;
        internal int Hint;
        internal long LastUsedFrame;
        internal long LastUsedRecord;
        internal bool RenderedInFrame;

        internal Entry(RetainedTargetCache owner) => Owner = owner;

        public GpuTexture? Texture { get; internal set; }

        /// <summary>纹理内容对应的设备像素区域（纹理左上角 = 区域左上角）。</summary>
        public PixelRect Rect { get; internal set; }

        /// <summary>内容每次重新渲染时递增：引用本条目的其他签名据此失效。</summary>
        public long Version { get; internal set; }

        /// <summary>背景滤镜：读取范围与融合到合成阶段的末尾步骤。</summary>
        public PixelRect InputRect;
        public FrameRecorder.FusedLayerTail Tail;

        /// <summary>编码器开始渲染本条目：给出足够大的纹理。</summary>
        public GpuTexture BeginRender(GpuDevice device, int width, int height, GpuTextureFormat format) =>
            Owner.BeginRender(this, device, width, height, format);

        /// <summary>整帧编码成功：渲染过的条目从下一次录制起可以命中。</summary>
        public void Commit()
        {
            if (EntryState != State.Pending) return;
            EntryState = RenderedInFrame ? State.Valid : State.Empty;
        }
    }

    readonly Entry[] _entries;
    readonly long _budgetBytes;
    readonly List<(GpuTexture Texture, long Frame)> _retired = new();
    long _frame;
    long _record;
    long _versions;

    public RetainedTargetCache(int maxEntries, long budgetBytes)
    {
        _entries = new Entry[maxEntries];
        for (int i = 0; i < maxEntries; i++) _entries[i] = new Entry(this);
        _budgetBytes = budgetBytes;
    }

    public long Hits { get; private set; }

    /// <summary>重新渲染条目内容的次数。</summary>
    public long Renders { get; private set; }

    public int Count
    {
        get
        {
            int n = 0;
            foreach (var e in _entries)
                if (e.EntryState == State.Valid) n++;
            return n;
        }
    }

    public long Bytes
    {
        get
        {
            long n = 0;
            foreach (var e in _entries)
                if (e.Texture is { } t) n += TextureBytes(t);
            return n;
        }
    }

    /// <summary>一次录制开始：上一次录制遗留的未提交条目作废，淘汰长期未用的条目。</summary>
    public void BeginRecord(long frame)
    {
        _frame = frame;
        _record++;
        foreach (var e in _entries)
        {
            if (e.EntryState == State.Pending) e.EntryState = State.Empty;
            if (frame - e.LastUsedFrame <= MaxAgeFrames) continue;
            e.EntryState = State.Empty;
            e.Signature.Reset();
            Retire(e);
        }
        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            if (frame - _retired[i].Frame < RetiredDelayFrames) continue;
            _retired[i].Texture.Dispose();
            _retired.RemoveAt(i);
        }
    }

    /// <summary>内容与 <paramref name="signature"/> 相同、可以直接采样的条目。</summary>
    public Entry? TryHit(RetainedSignature signature)
    {
        foreach (var e in _entries)
        {
            if (e.EntryState != State.Valid || !e.Signature.Matches(signature)) continue;
            Touch(e);
            Hits++;
            return e;
        }
        return null;
    }

    /// <summary>
    /// 为本次录制要渲染的内容占用一个条目。优先沿用同一 <paramref name="hint"/>（同一窗口中同一次序的绘制）的条目：
    /// 背景持续变化（滚动）时始终改写同一张纹理，不会轮流占满全部条目。本次录制用过的条目不会被改写。
    /// </summary>
    public Entry? Reserve(RetainedSignature signature, int hint, PixelRect rect)
    {
        Entry? best = null;
        foreach (var e in _entries)
        {
            if (e.LastUsedRecord == _record && e.EntryState != State.Empty) continue;
            if (e.Hint == hint && e.EntryState != State.Empty) { best = e; break; }
            if (best is null || Rank(e) < Rank(best) || (Rank(e) == Rank(best) && e.LastUsedFrame < best.LastUsedFrame)) best = e;
        }
        if (best is null) return null;
        Occupy(best, signature, hint);
        best.Rect = rect;
        return best;

        static int Rank(Entry e) => e.EntryState switch { State.Empty => 0, State.Seen => 1, _ => 2 };
    }

    /// <summary>
    /// 只有跨帧重复出现的内容才值得缓存时使用：第一次出现只记录签名并返回 null；之后的帧里再次出现时返回要渲染的条目。
    /// 可命中的条目不会被新出现的内容挤掉。
    /// </summary>
    public Entry? ReserveOnRepeat(RetainedSignature signature, PixelRect rect)
    {
        Entry? free = null;
        foreach (var e in _entries)
        {
            if (e.EntryState == State.Seen && e.Signature.Matches(signature))
            {
                if (e.LastUsedRecord == _record) return null;
                Occupy(e, signature, hint: 0);
                e.Rect = rect;
                return e;
            }
            if (e.EntryState is State.Valid or State.Pending || (e.EntryState == State.Seen && e.LastUsedRecord == _record)) continue;
            if (free is null || e.LastUsedFrame < free.LastUsedFrame) free = e;
        }
        if (free is null) return null;
        free.Signature.CopyFrom(signature);
        free.EntryState = State.Seen;
        Touch(free);
        return null;
    }

    void Occupy(Entry e, RetainedSignature signature, int hint)
    {
        if (!ReferenceEquals(e.Signature, signature)) e.Signature.CopyFrom(signature);
        e.EntryState = State.Pending;
        e.Hint = hint;
        e.RenderedInFrame = false;
        e.Version = ++_versions;
        Touch(e);
    }

    void Touch(Entry e)
    {
        e.LastUsedFrame = _frame;
        e.LastUsedRecord = _record;
    }

    GpuTexture BeginRender(Entry e, GpuDevice device, int width, int height, GpuTextureFormat format)
    {
        if (e.Texture is not { } t || t.Format != format || t.Width < width || t.Height < height
            || (long)t.Width * t.Height > 4L * Math.Max(1, Align(width)) * Align(height))
        {
            Retire(e);
            int max = device.Capabilities.MaxTextureSize;
            int w = Math.Min(max, Math.Max(width, Align(width))), h = Math.Min(max, Math.Max(height, Align(height)));
            TrimToBudget((long)w * h * GpuTexture.BytesPerPixel(format));
            e.Texture = device.CreateTexture(new GpuTextureDesc(w, h, format, GpuTextureUsage.RenderTarget | GpuTextureUsage.Sampled, "AwAUI retained target"));
        }
        e.RenderedInFrame = true;
        Renders++;
        return e.Texture!;
    }

    static int Align(int v) => (Math.Max(1, v) + 63) & ~63;

    /// <summary>为新纹理腾出预算：从最久未用的条目开始淘汰，本次录制用到的条目除外（预算可因此短暂超出）。</summary>
    void TrimToBudget(long incoming)
    {
        while (Bytes + incoming > _budgetBytes)
        {
            Entry? oldest = null;
            foreach (var e in _entries)
                if (e.Texture is not null && e.LastUsedRecord != _record && (oldest is null || e.LastUsedFrame < oldest.LastUsedFrame)) oldest = e;
            if (oldest is null) return;
            oldest.EntryState = State.Empty;
            Retire(oldest);
        }
    }

    void Retire(Entry e)
    {
        if (e.Texture is not { } t) return;
        e.Texture = null;
        _retired.Add((t, _frame));
    }

    static long TextureBytes(GpuTexture t) => (long)t.Width * t.Height * GpuTexture.BytesPerPixel(t.Format);

    /// <summary>作废全部内容但保留纹理（编码失败、命令未提交：纹理里可能没有签名所说的内容）。</summary>
    public void Invalidate()
    {
        foreach (var e in _entries)
        {
            e.EntryState = State.Empty;
            e.Signature.Reset();
        }
    }

    /// <summary>释放全部纹理。调用方保证 GPU 已空闲或设备已丢失。</summary>
    public void Clear()
    {
        Invalidate();
        foreach (var e in _entries)
        {
            e.Texture?.Dispose();
            e.Texture = null;
        }
        foreach (var (texture, _) in _retired) texture.Dispose();
        _retired.Clear();
    }

    public void Dispose() => Clear();
}
