using System;
using System.Runtime.InteropServices;
using AwAUI.Graphics.Commands;

namespace AwAUI.Graphics;

/// <summary>
/// 按命令前缀截取 <see cref="DisplayList"/>（DevTools 的逐命令回放，design/13「读取 API」）。
/// 只保留命令流的前缀，资源表沿用原列表（资源被前缀引用的部分仍然可见）。
/// </summary>
public static class DisplayListSlicing
{
    /// <summary>
    /// 保留前 <paramref name="maxCommands"/> 条命令，并向下取整到最近的状态栈平衡边界：
    /// 不会在 <c>Save</c>/<c>Restore</c> 或 <c>PushLayer</c>/<c>PopLayer</c> 中间截断（否则重放会破坏状态栈）。
    /// 包围盒沿用原列表（保守值，只会多剔除、不会少绘制）。
    /// </summary>
    public static DisplayList TruncateBalanced(DisplayList list, int maxCommands)
    {
        if (list is null) throw new ArgumentNullException(nameof(list));
        if (maxCommands >= list.CommandCount) return list.SnapshotCommands();
        if (maxCommands <= 0) return DisplayList.Empty;

        var bytes = list.CommandBytes;
        int pos = 0;
        int count = 0;
        int depth = 0;
        int end = 0;
        int kept = 0;
        while (pos + 4 <= bytes.Length && count < list.CommandCount)
        {
            var header = MemoryMarshal.Read<CommandHeader>(bytes.Slice(pos));
            int size = header.Size4 * 4;
            if (size < 4 || pos + size > bytes.Length) break;

            switch (header.Op)
            {
                case DrawOp.Save:
                case DrawOp.PushLayer:
                case DrawOp.PushPerspectiveLayer:
                case DrawOp.PushVisualSlot:
                    depth++;
                    break;
                case DrawOp.Restore:
                case DrawOp.PopLayer:
                case DrawOp.PopVisualSlot:
                    if (depth > 0) depth--;
                    break;
            }
            pos += size;
            count++;
            if (depth == 0)
            {
                end = pos;
                kept = count;
            }
            if (count >= maxCommands) break;
        }

        if (end == 0) return DisplayList.Empty;
        return list.SliceCommands(0, end, list.Bounds, kept, list.HasBackdrop);
    }

    /// <summary>
    /// 从单个 <c>[startByte, endByte)</c> 命令字节区间切片物化出一份 <see cref="DisplayList"/>。
    /// 区间必须落在命令边界上；资源表沿用原列表。
    /// </summary>
    public static DisplayList Slice(DisplayList list, int startByte, int endByte, Rect? bounds = null)
    {
        ReadOnlySpan<CommandInterval> single = stackalloc CommandInterval[1] { new CommandInterval(startByte, endByte) };
        return Slice(list, single, bounds);
    }

    /// <summary>
    /// 从一个或多个 <c>[startByte, endByte)</c> 命令字节区间按顺序拼接物化出一份 <see cref="DisplayList"/>。
    /// 每个区间必须落在命令边界上；资源表沿用原列表。
    /// </summary>
    public static DisplayList Slice(DisplayList list, ReadOnlySpan<CommandInterval> intervals, Rect? bounds = null)
    {
        if (list is null) throw new ArgumentNullException(nameof(list));
        if (intervals.IsEmpty) return DisplayList.Empty;

        var bytes = list.CommandBytes;
        int totalBytes = 0;
        int first = -1;
        bool contiguous = true;
        for (int i = 0; i < intervals.Length; i++)
        {
            var iv = intervals[i];
            if (iv.StartByte < 0 || iv.EndByte < iv.StartByte || iv.EndByte > bytes.Length)
                throw new ArgumentOutOfRangeException(nameof(intervals), $"Invalid command interval [{iv.StartByte}, {iv.EndByte}) for length {bytes.Length}.");
            if (iv.Length == 0) continue;
            if (first < 0) first = iv.StartByte;
            else if (iv.StartByte - first != totalBytes) contiguous = false;
            totalBytes = checked(totalBytes + iv.Length);
        }

        if (totalBytes == 0) return DisplayList.Empty;
        if (intervals.Length == 1 && intervals[0].StartByte == 0 && intervals[0].EndByte == bytes.Length && bounds is null)
            return list.SnapshotCommands();

        // 相邻片段可以共用命令视图；仍逐段验证边界，不能把截断命令拼回去当成有效输入。
        var commands = contiguous ? null : new byte[totalBytes];
        int dstOffset = 0;
        int commandCount = 0;
        bool hasBackdrop = false;

        for (int i = 0; i < intervals.Length; i++)
        {
            var iv = intervals[i];
            int len = iv.Length;
            if (len == 0) continue;

            var slice = bytes.Slice(iv.StartByte, len);
            if (commands is not null)
            {
                slice.CopyTo(commands.AsSpan(dstOffset));
                dstOffset += len;
            }

            int pos = 0;
            while (pos + 4 <= slice.Length)
            {
                var header = MemoryMarshal.Read<CommandHeader>(slice.Slice(pos));
                int size = header.Size4 * 4;
                if (size < 4 || pos + size > slice.Length)
                    throw new InvalidOperationException($"Corrupt command interval [{iv.StartByte}, {iv.EndByte}) at relative offset {pos}.");

                if (header.Op == DrawOp.DrawBackdrop)
                {
                    hasBackdrop = true;
                }
                else if (header.Op == DrawOp.DrawDisplayList && size >= 4 + 4)
                {
                    var cmd = MemoryMarshal.Read<DrawDisplayListCmd>(slice.Slice(pos + 4));
                    if ((uint)cmd.DisplayListRef < (uint)list.Resources.Count &&
                        list.Resources[cmd.DisplayListRef] is DisplayList child && child.HasBackdrop)
                    {
                        hasBackdrop = true;
                    }
                }

                pos += size;
                commandCount++;
            }

            if (pos != slice.Length)
                throw new InvalidOperationException($"Incomplete command in interval [{iv.StartByte}, {iv.EndByte}).");
        }

        return commands is null
            ? list.SliceCommands(first, totalBytes, bounds ?? list.Bounds, commandCount, hasBackdrop)
            : new DisplayList(list, commands, 0, totalBytes, bounds ?? list.Bounds, commandCount, hasBackdrop);
    }
}

/// <summary>表示 <see cref="DisplayList.CommandBytes"/> 中的一个半开字节区间 <c>[StartByte, EndByte)</c>。</summary>
public readonly struct CommandInterval
{
    public CommandInterval(int startByte, int endByte)
    {
        StartByte = startByte;
        EndByte = endByte;
    }

    public int StartByte { get; }
    public int EndByte { get; }
    public int Length => EndByte - StartByte;
}
