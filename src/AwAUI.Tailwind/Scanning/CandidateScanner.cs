using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AwAUI.Tailwind;

/// <summary>
/// 候选类名提取（与 Tailwind v4 的扫描器同一思路：按文本切分，不理解语言）。适用于 <c>.awaui</c>、<c>.cs</c>、<c>.css</c>、HTML 等任意文本：
/// <c>class="..."</c> 属性、C# 字符串字面量与插值字符串（<c>$"p-{x} m-4"</c> 中的 <c>m-4</c>）、<c>@apply</c> 参数都能被提取。
/// 提取结果是「可能的类名」，由 <see cref="TailwindCompiler"/> 决定哪些真正生成样式。
/// </summary>
/// <remarks>
/// 单遍线性扫描、不回溯；单个候选超过 <see cref="MaxCandidateLength"/> 个字符即丢弃，任意值内的括号与引号有深度上限，
/// 因此对任意（含恶意）输入的时间与内存都与输入长度成线性关系。
/// </remarks>
public static class CandidateScanner
{
    /// <summary>单个候选的最大长度。</summary>
    public const int MaxCandidateLength = 1024;

    const int MaxNesting = 64;

    const byte FlagStart = 1 << 0;
    const byte FlagChar = 1 << 1;
    const byte FlagSpace = 1 << 2;
    const byte FlagTrim = 1 << 3;

    // 128 字节 ASCII 字符分类查找表（全 TFM 含 netstandard2.0 通用，替代热循环中的多分支区间比较）
    static readonly byte[] s_ascii = BuildAsciiTable();

    static byte[] BuildAsciiTable()
    {
        var t = new byte[128];
        for (int c = 'a'; c <= 'z'; c++) t[c] |= FlagStart | FlagChar;
        for (int c = 'A'; c <= 'Z'; c++) t[c] |= FlagStart | FlagChar;
        for (int c = '0'; c <= '9'; c++) t[c] |= FlagStart | FlagChar;
        t['-'] |= FlagStart | FlagChar;
        t['!'] |= FlagStart | FlagChar;
        t['['] |= FlagStart;
        t['*'] |= FlagStart | FlagChar;
        t['@'] |= FlagStart | FlagChar;
        t['_'] |= FlagStart | FlagChar;
        t[':'] |= FlagChar | FlagTrim;
        t['/'] |= FlagChar | FlagTrim;
        t['.'] |= FlagChar | FlagTrim;
        t['%'] |= FlagChar;
        t['#'] |= FlagChar;
        t['&'] |= FlagChar;
        t[','] |= FlagTrim;
        t['\\'] |= FlagTrim;
        t[' '] |= FlagSpace;
        t['\t'] |= FlagSpace;
        t['\n'] |= FlagSpace;
        t['\r'] |= FlagSpace;
        t['\f'] |= FlagSpace;
        t['\v'] |= FlagSpace;
        return t;
    }

    /// <summary>提取并去重（保持首次出现的顺序）。</summary>
    public static List<string> Extract(string content)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Extract(content, seen, result);
        return result;
    }

    /// <summary>提取到已有集合中（跨文件去重）；<paramref name="ordered"/> 可为 null。</summary>
    public static void Extract(string content, HashSet<string> seen, List<string>? ordered)
    {
        if (content == null) throw new ArgumentNullException(nameof(content));
        if (seen == null) throw new ArgumentNullException(nameof(seen));
        int len = content.Length;
        if (len == 0) return;

        var ascii = s_ascii;
        Span<char> stack = stackalloc char[MaxNesting];
#if NET9_0_OR_GREATER
        bool useAlt = seen.TryGetAlternateLookup<ReadOnlySpan<char>>(out var altLookup);
#else
        // netstandard2.0（Roslyn 源生成器）没有 AlternateLookup：对较长输入用直映缓存跳过重复子串的 Substring 分配
        // 文件大小决定槽位数（2 的幂），碰撞仍逐字符验证；常见的几 KB 组件无需分配 32 KB 的表。
        int cacheMask = len < 4096 ? 127 : len < 16384 ? 511 : 4095;
        string?[]? seenCache = len >= 1024 && Equals(seen.Comparer, StringComparer.Ordinal) ? new string?[cacheMask + 1] : null;
#endif

        int i = 0;
        while (i < len)
        {
            char c = content[i];
            if ((uint)c >= 128u || (ascii[c] & FlagStart) == 0)
            {
                i++;
                continue;
            }
            int start = i;
            int depth = 0;
            bool valid = true;
            int j = i;
            while (j < len)
            {
                char ch = content[j];
                if (depth > 0)
                {
                    if ((uint)ch < 128u && (ascii[ch] & FlagSpace) != 0) break;
                    if (ch == '\'' || ch == '"' || ch == '`')
                    {
                        // 任意值内的字符串：必须在同一行、遇到空白前闭合
                        int k = j + 1;
                        while (k < len && content[k] != ch && !IsWhitespace(ascii, content[k]) && k - start < MaxCandidateLength)
                        {
                            if (content[k] == '\\') k++;
                            k++;
                        }
                        if (k >= len || content[k] != ch)
                        {
                            valid = false;
                            j = k;
                            break;
                        }
                        j = k + 1;
                        continue;
                    }
                    if (ch == '[' || ch == '(')
                    {
                        if (depth >= MaxNesting)
                        {
                            valid = false;
                            break;
                        }
                        stack[depth++] = ch == '[' ? ']' : ')';
                    }
                    else if (ch == ']' || ch == ')')
                    {
                        if (stack[depth - 1] != ch)
                        {
                            valid = false;
                            break;
                        }
                        depth--;
                    }
                    j++;
                }
                else
                {
                    if (ch == '[')
                    {
                        stack[depth++] = ']';
                        j++;
                    }
                    else if (ch == '(')
                    {
                        // 只有 bg-(--x)、/(--x) 这种「-(」「/(」开头的括号属于类名
                        char prev = j > start ? content[j - 1] : '\0';
                        if (prev != '-' && prev != '/') break;
                        stack[depth++] = ')';
                        j++;
                    }
                    else if ((uint)ch < 128u && (ascii[ch] & FlagChar) != 0) j++;
                    else break;
                }
                if (j - start > MaxCandidateLength)
                {
                    valid = false;
                    break;
                }
            }
            if (depth > 0) valid = false;
            if (valid)
            {
                int end = j;
                // 去掉不可能出现在类名末尾的字符（句号、冒号、逗号等）
                while (end > start)
                {
                    char last = content[end - 1];
                    if ((uint)last < 128u && (ascii[last] & FlagTrim) != 0) end--;
                    else break;
                }
                if (end > start)
                {
#if NET9_0_OR_GREATER
                    if (useAlt)
                    {
                        var span = content.AsSpan(start, end - start);
                        if (ordered is null)
                        {
                            altLookup.Add(span);
                        }
                        else if (!altLookup.Contains(span))
                        {
                            string candidate = span.ToString();
                            if (seen.Add(candidate)) ordered.Add(candidate);
                        }
                    }
                    else
                    {
                        string candidate = content.Substring(start, end - start);
                        if (seen.Add(candidate)) ordered?.Add(candidate);
                    }
#else
                    if (seenCache != null)
                    {
                        int sliceLen = end - start;
                        int slot = (int)(HashSlice(content, start, sliceLen) & cacheMask);
                        string? cached = seenCache[slot];
                        if (cached == null || !SliceEquals(cached, content, start, sliceLen))
                        {
                            string candidate = content.Substring(start, sliceLen);
                            seenCache[slot] = candidate;
                            if (seen.Add(candidate)) ordered?.Add(candidate);
                        }
                    }
                    else
                    {
                        string candidate = content.Substring(start, end - start);
                        if (seen.Add(candidate)) ordered?.Add(candidate);
                    }
#endif
                }
            }
            // 丢弃的长候选：跳到下一个边界，避免从其内部重新开始（保持线性）
            if (!valid)
            {
                while (j < len && !IsWhitespace(ascii, content[j]) && content[j] != '"' && content[j] != '\'' && content[j] != '`') j++;
            }
            i = j > start ? j : start + 1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool IsWhitespace(byte[] ascii, char c) => (uint)c < 128u && (ascii[c] & FlagSpace) != 0;

#if !NET9_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static uint HashSlice(string s, int start, int length)
    {
        unchecked
        {
            uint h = 2166136261u;
            int end = start + length;
            for (int i = start; i < end; i++)
                h = (h ^ s[i]) * 16777619u;
            return h ^ (h >> 16);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static bool SliceEquals(string a, string b, int bStart, int length)
    {
        if (a.Length != length) return false;
        for (int i = 0; i < length; i++)
            if (a[i] != b[bStart + i]) return false;
        return true;
    }
#endif
}
