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
        if (maxCommands >= list.CommandCount) return list;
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
                    depth++;
                    break;
                case DrawOp.Restore:
                case DrawOp.PopLayer:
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
        var commands = new byte[end];
        bytes.Slice(0, end).CopyTo(commands);
        var resources = new object[list.Resources.Count];
        for (int i = 0; i < resources.Length; i++) resources[i] = list.Resources[i];
        return new DisplayList(commands, resources, list.Bounds, kept, list.HasBackdrop);
    }
}
