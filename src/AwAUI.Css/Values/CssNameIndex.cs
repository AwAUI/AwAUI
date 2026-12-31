using System;
using System.Text;

namespace AwAUI.Css.Values;

/// <summary>与 CssPropertyGen 共享槽位算法。槽内为名称下标 + 1，0 表示查找结束。</summary>
internal static class CssNameIndex
{
    // 只采样首、次、中、尾字符和长度。| 32 仅用于选桶，是否匹配仍由完整 ASCII 比较决定。
    // 这组奇数权重按清单选取以减少碰撞，不要求无冲突。修改后需重新生成表。
    internal static int Hash(ReadOnlySpan<char> name) => name.Length < 2 ? name.Length :
        (name[0] | 32) + (name[1] | 32) * 145 + (name[name.Length >> 1] | 32) * 101
        + (name[^1] | 32) * 93 + name.Length * 231;

    internal static int Find(ReadOnlySpan<char> name, string[] names, ReadOnlySpan<ushort> slots)
    {
        if (name.IsEmpty || name.Length > 64) return -1;
        int mask = slots.Length - 1;
        int slot = Hash(name) & mask;
        while (true)
        {
            int index = slots[slot] - 1;
            if (index < 0) return -1;
            var key = names[index].AsSpan();
            if (name.Length == key.Length && (name.SequenceEqual(key) || Ascii.EqualsIgnoreCase(name, key))) return index;
            slot = (slot + 1) & mask;
        }
    }
}
