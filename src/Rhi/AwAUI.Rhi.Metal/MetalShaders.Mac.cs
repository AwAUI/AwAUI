using System;
using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace AwAUI.Rhi.Metal;

internal static partial class MetalShaders
{
    // LZFSE is built into macOS. The decoder stops at destination capacity, so the generic
    // variant only needs the prefix of the Apple library that fits in its own output array.
    [DllImport("/usr/lib/libcompression.dylib")]
    static extern unsafe nuint compression_decode_buffer(byte* dst, nuint capacity, byte* src, nuint length, void* scratch, uint algorithm);

    static unsafe bool Decode(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        const uint Lzfse = 0x801;
        fixed (byte* src = source)
        fixed (byte* dst = destination)
            return compression_decode_buffer(dst, (nuint)destination.Length, src, (nuint)source.Length, null, Lzfse) == (nuint)destination.Length;
    }

    internal static byte[]? UnpackApple()
    {
        var result = new byte[AppleLength];
        return Decode(AppleMetallib, result) ? result : null;
    }

    internal static byte[]? UnpackGeneric()
    {
        var result = new byte[GenericLength];
        int prefix = Math.Min(AppleLength, GenericLength);
        if (!Decode(AppleMetallib, result.AsSpan(0, prefix))) return null;
        return ApplyPatch(result, prefix, GenericPatch) ? result : null;
    }

    // Each compressed block contains whole records: literal length, copy length, forward
    // source offset and literal bytes. Only the untouched suffix can be a copy source.
    internal static bool ApplyPatch(Span<byte> output, int prefix, ReadOnlySpan<byte> patch)
    {
        if ((uint)prefix > (uint)output.Length) return false;
        Span<byte> scratch = stackalloc byte[PatchBlockSize];
        int pos = 0;
        while (!patch.IsEmpty)
        {
            if (patch.Length < 4) return false;
            int packed = BinaryPrimitives.ReadUInt16LittleEndian(patch);
            int size = BinaryPrimitives.ReadUInt16LittleEndian(patch.Slice(2));
            patch = patch.Slice(4);
            if (packed == 0 || packed > patch.Length || size == 0 || size > scratch.Length) return false;
            var block = scratch.Slice(0, size);
            if (!Decode(patch.Slice(0, packed), block)) return false;
            patch = patch.Slice(packed);
            while (!block.IsEmpty)
            {
                if (block.Length < 8) return false;
                int literal = BinaryPrimitives.ReadUInt16LittleEndian(block);
                int count = BinaryPrimitives.ReadUInt16LittleEndian(block.Slice(2));
                int distance = BinaryPrimitives.ReadInt32LittleEndian(block.Slice(4));
                block = block.Slice(8);
                if (literal > block.Length || literal > output.Length - pos) return false;
                block.Slice(0, literal).CopyTo(output.Slice(pos));
                block = block.Slice(literal);
                pos += literal;
                if (count == 0) continue;
                if (pos > prefix || distance < 0 || distance > prefix - pos - count) return false;
                output.Slice(pos + distance, count).CopyTo(output.Slice(pos)); // overlapping memmove
                pos += count;
            }
        }
        return pos == output.Length;
    }
}
