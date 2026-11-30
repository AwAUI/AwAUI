using System;
using System.Text;

namespace AwAUI.Text.Shaping;

/// <summary>Unicode 规范分解（NFD / 韩文音节算法分解）与规范组合（NFC）辅助工具。</summary>
public static class UnicodeNormalization
{
    const int HangulSBase = 0xAC00;
    const int HangulLBase = 0x1100;
    const int HangulVBase = 0x1161;
    const int HangulTBase = 0x11A7;
    const int HangulLCount = 19;
    const int HangulVCount = 21;
    const int HangulTCount = 28;
    const int HangulNCount = HangulVCount * HangulTCount; // 588
    const int HangulSCount = HangulLCount * HangulNCount; // 11172

    public static string Normalize(string text, NormalizationForm form)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return text.Normalize(form);
    }

    public static string DecomposeNfd(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return text.Normalize(NormalizationForm.FormD);
    }

    public static string ComposeNfc(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        return text.Normalize(NormalizationForm.FormC);
    }

    /// <summary>算法分解韩文音节（U+AC00..U+D7A3）为 L、V 与可选的 T（无尾音时 T = 0）。</summary>
    public static bool TryDecomposeHangul(int codePoint, out int l, out int v, out int t)
    {
        int sIndex = codePoint - HangulSBase;
        if ((uint)sIndex >= HangulSCount)
        {
            l = v = t = 0;
            return false;
        }
        l = HangulLBase + sIndex / HangulNCount;
        v = HangulVBase + (sIndex % HangulNCount) / HangulTCount;
        int tIndex = sIndex % HangulTCount;
        t = tIndex > 0 ? HangulTBase + tIndex : 0;
        return true;
    }

    /// <summary>算法组合韩文字母（L + V 或 LV + T）。</summary>
    public static bool TryComposeHangul(int first, int second, out int composed)
    {
        int lIndex = first - HangulLBase;
        int vIndex = second - HangulVBase;
        if ((uint)lIndex < HangulLCount && (uint)vIndex < HangulVCount)
        {
            composed = HangulSBase + (lIndex * HangulVCount + vIndex) * HangulTCount;
            return true;
        }
        int sIndex = first - HangulSBase;
        int tIndex = second - HangulTBase;
        if ((uint)sIndex < HangulSCount && (sIndex % HangulTCount) == 0 && tIndex > 0 && tIndex < HangulTCount)
        {
            composed = first + tIndex;
            return true;
        }
        composed = 0;
        return false;
    }

    /// <summary>把单个码点按 NFD 规范分解到 <paramref name="destination"/>；若不可分解则返回 false。</summary>
    public static bool TryDecompose(int codePoint, Span<int> destination, out int count)
    {
        if (TryDecomposeHangul(codePoint, out int l, out int v, out int t))
        {
            count = t != 0 ? 3 : 2;
            if (destination.Length < count) return false;
            destination[0] = l;
            destination[1] = v;
            if (t != 0) destination[2] = t;
            return true;
        }

        if ((uint)codePoint > 0x10FFFF || (uint)(codePoint - 0xD800) <= 0x7FF)
        {
            count = 0;
            return false;
        }

        string s = char.ConvertFromUtf32(codePoint);
        string nfd = s.Normalize(NormalizationForm.FormD);
        if (nfd == s)
        {
            count = 0;
            return false;
        }

        count = 0;
        for (int i = 0; i < nfd.Length;)
        {
            int cp = char.ConvertToUtf32(nfd, i);
            i += cp > 0xFFFF ? 2 : 1;
            if (count < destination.Length) destination[count] = cp;
            count++;
        }
        return count <= destination.Length && count > 0;
    }
}
