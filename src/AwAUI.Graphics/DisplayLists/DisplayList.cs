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
    readonly int _commandLength;
    readonly object[] _resources;
    /// <summary>与 <see cref="_resources"/> 对齐的位图版本快照（只含位图位置；没有位图时为 null）。哈希惰性计算也必须使用录制时的版本。</summary>
    readonly long[]? _bitmapVersions;
    ulong _contentHash;
    int _contentHashComputed;

    internal DisplayList(byte[] commands, object[] resources, Rect bounds, int commandCount, bool hasBackdrop = false)
        : this(commands, commands.Length, resources, bounds, commandCount, hasBackdrop)
    {
    }

    internal DisplayList(byte[] commands, int commandLength, object[] resources, Rect bounds, int commandCount, bool hasBackdrop = false)
    {
        _commands = commands;
        _commandLength = commandLength;
        _resources = resources;
        Bounds = bounds;
        CommandCount = commandCount;
        HasBackdrop = hasBackdrop;
        long[]? versions = null;
        for (int i = 0; i < resources.Length; i++)
        {
            if (resources[i] is Bitmap bitmap)
            {
                versions ??= new long[resources.Length];
                versions[i] = bitmap.Version;
            }
        }
        _bitmapVersions = versions;
    }

    /// <summary>保守包围盒（局部坐标），含描边、阴影外扩。</summary>
    public Rect Bounds { get; }
    public int CommandCount { get; }

    /// <summary>
    /// 列表（含嵌套的 DisplayList）中是否有背景滤镜（<see cref="DrawingContext.DrawBackdrop"/>）。录制时确定。
    /// 背景滤镜读取绘制范围之外已经画好的像素，后端据此判断能否把一帧切成互不依赖的区域并行光栅。
    /// </summary>
    public bool HasBackdrop { get; }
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
            if (System.Threading.Volatile.Read(ref _contentHashComputed) == 0)
            {
                _contentHash = ComputeHash(_commands.AsSpan(0, _commandLength), _resources, _bitmapVersions);
                System.Threading.Volatile.Write(ref _contentHashComputed, 1);
            }
            return _contentHash;
        }
    }

    public ReadOnlySpan<byte> CommandBytes => _commands.AsSpan(0, _commandLength);
    public IReadOnlyList<object> Resources => _resources;

    public DisplayListReader GetReader() => new(_commands.AsSpan(0, _commandLength), _resources);

    public static DisplayList Empty { get; } = new(Array.Empty<byte>(), 0, Array.Empty<object>(), Rect.Empty, 0);

    static ulong ComputeHash(ReadOnlySpan<byte> bytes, object[] resources, long[]? bitmapVersions)
    {
        ulong h = 14695981039346656037UL;
        unchecked
        {
            foreach (var b in bytes) h = (h ^ b) * 1099511628211UL;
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
