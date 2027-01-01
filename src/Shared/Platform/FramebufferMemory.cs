using System;
using System.Runtime.InteropServices;

namespace AwAUI.Graphics;

/// <summary>软件呈现和滚动位块搬移共用。源、目标都可能是同一帧缓冲的切片。</summary>
internal static class FramebufferMemory
{
    // Android Mono AOT 的大块 Span.CopyTo/Buffer.MemoryCopy 热路径明显慢于 bionic。
    // 小块避免跨托管边界；其他运行时继续使用其内置实现。不能用 memcpy：滚动区域可重叠。
    public static unsafe void Move(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (!OperatingSystem.IsAndroid() || source.Length < 256)
        {
            source.CopyTo(destination);
            return;
        }
        destination = destination[..source.Length];
        fixed (byte* src = source)
        fixed (byte* dst = destination)
            Memmove(dst, src, (nuint)source.Length);
    }

    [DllImport("libc", EntryPoint = "memmove", ExactSpelling = true)]
    static extern unsafe void* Memmove(void* destination, void* source, nuint bytes);
}
