using System;
using System.Collections.Generic;

namespace AwAUI.Graphics;

/// <summary>
/// 冻结后的绘制命令流（design/13）。不可变、可跨线程读取。
/// 由 <see cref="DrawingContext"/> 录制产生。
/// </summary>
public sealed class DisplayList
{
    /// <summary>格式版本：2 = PushLayer 滤镜 + DrawBackdrop；新增操作码（如 39/52/53/54）属于纯增量扩展，不破坏既有命令编码。</summary>
    public const int FormatVersion = 2;

    readonly byte[] _commands;
    int _commandLength;
    readonly int _commandOffset;
    readonly bool _borrowedCommands;
    // 帧槽独占期间可原地更新；一旦暴露给外部或切片，就只能换表，不能覆写旧引用。
    bool _resourcesShared;
    object[] _resources;
    /// <summary>与 <see cref="_resources"/> 对齐的位图版本快照（只含位图位置；没有位图时为 null）。哈希惰性计算也必须使用录制时的版本。</summary>
    readonly long[]? _bitmapVersions;
    ulong _contentHash;
    bool _contentHashComputed;

    internal DisplayList(byte[] commands, object[] resources, Rect bounds, int commandCount, bool hasBackdrop = false)
        : this(commands, commands.Length, resources, bounds, commandCount, hasBackdrop)
    {
    }

    internal DisplayList(byte[] commands, int commandLength, object[] resources, Rect bounds, int commandCount,
        bool hasBackdrop = false, bool borrowedCommands = false, bool hasVisualSlot = false, bool hasBitmap = true)
    {
        _commands = commands;
        _borrowedCommands = borrowedCommands;
        _commandLength = commandLength;
        _resources = resources;
        Bounds = bounds;
        CommandCount = commandCount;
        HasBackdrop = hasBackdrop;
        HasVisualSlot = hasVisualSlot;
        long[]? versions = null;
        if (hasBitmap)
        {
            for (int i = 0; i < resources.Length; i++)
            {
                if (resources[i] is Bitmap bitmap)
                {
                    versions ??= new long[resources.Length];
                    versions[i] = bitmap.Version;
                }
            }
        }
        _bitmapVersions = versions;
    }

    // 切片的资源索引与原列表一致，连同录制时的位图版本一起共享，避免再次遍历整个资源表。
    internal DisplayList(DisplayList source, byte[] commands, int offset, int length, Rect bounds, int count, bool hasBackdrop)
    {
        _commands = commands;
        _commandOffset = offset;
        _commandLength = length;
        _resources = source.ShareResources();
        _bitmapVersions = source._bitmapVersions;
        Bounds = bounds;
        CommandCount = count;
        HasBackdrop = hasBackdrop;
        HasVisualSlot = source.HasVisualSlot;
    }

    /// <summary>借用的帧命令被重写时递增。按对象身份缓存解析结果的后端须同时比较此版本。</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public uint CommandRevision { get; private set; }

    internal bool RefreshBorrowed(byte[] commands, int length, Rect bounds, int count, bool hasBackdrop, bool hasVisualSlot, List<object> resources, DrawingContext owner)
    {
        if (!_borrowedCommands || !ReferenceEquals(commands, _commands) || HasBackdrop != hasBackdrop
            || _bitmapVersions is not null) return false;
        // 滚动时即使命令布局相同，可见子列表也会更换。借用期结束后，只有未共享的
        // 等长资源表可以覆写。位图由调用方走新建路径，以重新快照版本。
        if (_resources.Length != resources.Count)
        {
            _resources = owner.CopyFrameResources(_resourcesShared ? null : _resources);
            _resourcesShared = false;
        }
        else
        {
            for (int i = 0; i < _resources.Length; i++)
            {
                if (ReferenceEquals(_resources[i], resources[i])) continue;
                if (_resourcesShared)
                {
                    _resources = owner.CopyFrameResources(null);
                    _resourcesShared = false;
                }
                else resources.CopyTo(i, _resources, i, resources.Count - i);
                break;
            }
        }
        _commandLength = length;
        Bounds = bounds;
        CommandCount = count;
        HasVisualSlot = hasVisualSlot;
        _contentHashComputed = false;
        CommandRevision = unchecked(CommandRevision + 1);
        return true;
    }

    internal DisplayList SnapshotCommands() => _borrowedCommands
        ? SliceCommands(0, _commandLength, Bounds, CommandCount, HasBackdrop) : this;

    internal DisplayList SliceCommands(int offset, int length, Rect bounds, int count, bool hasBackdrop)
    {
        // 双缓冲由调用方覆写，小切片也不应长期钉住整帧。嵌套切片按底层数组长度判断。
        if (_borrowedCommands || length < _commands.Length / 2)
            return new DisplayList(this, CommandBytes.Slice(offset, length).ToArray(), 0, length, bounds, count, hasBackdrop);
        return new DisplayList(this, _commands, _commandOffset + offset, length, bounds, count, hasBackdrop);
    }

    /// <summary>保守包围盒（局部坐标），含描边、阴影外扩。</summary>
    public Rect Bounds { get; private set; }
    public int CommandCount { get; private set; }

    /// <summary>
    /// 列表（含嵌套的 DisplayList）中是否有背景滤镜（<see cref="DrawingContext.DrawBackdrop"/>）。录制时确定。
    /// 背景滤镜读取绘制范围之外已经画好的像素，后端据此判断能否把一帧切成互不依赖的区域并行光栅。
    /// </summary>
    public bool HasBackdrop { get; }

    /// <summary>
    /// 列表（含嵌套的 DisplayList）中是否有间接合成槽（<see cref="DrawingContext.PushVisualSlot"/>）；切片沿用原列表的值。
    /// 槽的变换在回放时才读取，内容可以移到录制时的 <see cref="Bounds"/> 之外，后端不能据此跳过整个列表。
    /// </summary>
    public bool HasVisualSlot { get; private set; }

    public bool IsEmpty => CommandCount == 0;

    /// <summary>
    /// 内容哈希：命令字节 + 资源标识（位图另含录制时的 <see cref="Bitmap.Version"/>）。用于缓存与 DevTools diff。
    /// 首次读取时才计算并缓存（录制热路径不读取它）；多线程首次读取会各自算一遍，结果相同。
    /// 位图的版本在构造时快照，所以录制之后再被改写（<see cref="Bitmap.Invalidate"/>，例如动画图片复用同一位图）不会改变哈希；
    /// 按 ContentHash 缓存渲染结果的代码（保留层等）还必须比较所引用位图的当前版本。
    /// </summary>
    public ulong ContentHash
    {
        get
        {
            if (!System.Threading.Volatile.Read(ref _contentHashComputed))
            {
                _contentHash = ComputeHash(CommandBytes, _resources, _bitmapVersions);
                System.Threading.Volatile.Write(ref _contentHashComputed, true);
            }
            return _contentHash;
        }
    }

    public ReadOnlySpan<byte> CommandBytes => _commands.AsSpan(_commandOffset, _commandLength);
    public IReadOnlyList<object> Resources => ShareResources();

    object[] ShareResources()
    {
        if (_borrowedCommands) _resourcesShared = true;
        return _resources;
    }

    public DisplayListReader GetReader() => new(CommandBytes, _resources);

    public static DisplayList Empty { get; } = new(Array.Empty<byte>(), 0, Array.Empty<object>(), Rect.Empty, 0);

    static ulong ComputeHash(ReadOnlySpan<byte> bytes, object[] resources, long[]? bitmapVersions)
    {
        ulong h = 14695981039346656037UL ^ (ulong)bytes.Length;
        unchecked
        {
            var words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(bytes);
            for (int i = 0; i < words.Length; i++)
                h = (h ^ words[i]) * 1099511628211UL;
            for (int i = words.Length << 3; i < bytes.Length; i++)
                h = (h ^ bytes[i]) * 1099511628211UL;
            for (int i = 0; i < resources.Length; i++)
            {
                var r = resources[i];
                ulong v = r is DisplayList child ? child.ContentHash : (ulong)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(r);
                // 位图按对象引用，像素在渲染时读取：录制时的内容版本也进入哈希（同一位图在不同版本下录制的列表哈希不同）
                if (r is Bitmap bitmap) v ^= (ulong)(bitmapVersions?[i] ?? bitmap.Version) * 0x9E3779B97F4A7C15UL;
                h = (h ^ v) * 1099511628211UL;
            }
        }
        return h;
    }
}
