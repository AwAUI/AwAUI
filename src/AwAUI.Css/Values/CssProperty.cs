using System;
using System.Collections.Generic;
using System.Text;

namespace AwAUI.Css.Values;

/// <summary>可动画性。</summary>
public enum CssAnimatable : byte
{
    /// <summary>不可动画。</summary>
    No,
    /// <summary>离散：在进度 50% 处切换。</summary>
    Discrete,
    /// <summary>按计算值插值。</summary>
    ByComputedValue,
}

/// <summary>
/// 计算样式的差异：变化影响帧管线的哪些阶段（design/16「影响阶段」，design/05 的脏标记表）。
/// </summary>
[Flags]
public enum StyleDifference
{
    None = 0,
    /// <summary>—：不产生视觉变化，只更新行为状态（如 <c>cursor</c>）。</summary>
    Behavior = 1 << 0,
    /// <summary>C：只改变合成层属性（如 <c>opacity</c>）。</summary>
    Composite = 1 << 1,
    /// <summary>P：只改变外观，重录该元素的 DisplayList。</summary>
    Paint = 1 << 2,
    /// <summary>L：改变盒子尺寸或位置，重排。</summary>
    Layout = 1 << 3,
    /// <summary>S：改变盒树结构或层叠上下文，重建布局对象。</summary>
    Structure = 1 << 4,
    /// <summary>自定义属性发生变化（本身不影响绘制，但依赖它的后代需要重算样式）。</summary>
    CustomProperties = 1 << 5,
}

/// <summary>属性元数据（由 Properties.json 生成），供级联、DevTools 与编译期校验使用。</summary>
public sealed class CssProperty
{
    internal CssProperty(CssPropertyId id, string name, bool inherited, CssAnimatable animatable, StyleDifference affects,
        CssPropertyGroup? group, int phase, string? initial, CssPropertyId[] longhands)
    {
        Id = id;
        Name = name;
        Inherited = inherited;
        Animatable = animatable;
        Affects = affects;
        Group = group;
        Phase = phase;
        InitialText = initial;
        LonghandIds = longhands;
    }

    public CssPropertyId Id { get; }

    /// <summary>属性名（ASCII 小写）。</summary>
    public string Name { get; }

    public bool IsShorthand => (int)Id >= CssProperties.LonghandCount;

    /// <summary>是否继承（简写为 false）。</summary>
    public bool Inherited { get; }

    public CssAnimatable Animatable { get; }

    /// <summary>值变化时影响的阶段；简写为 None。</summary>
    public StyleDifference Affects { get; }

    /// <summary>所在的 <see cref="ComputedStyle"/> 分组；简写为 null。</summary>
    public CssPropertyGroup? Group { get; }

    /// <summary>实现分期（design/16）。</summary>
    public int Phase { get; }

    /// <summary>初始值的 CSS 文本；简写为 null。</summary>
    public string? InitialText { get; }

    /// <summary>简写展开后的长属性；长属性为空。</summary>
    public IReadOnlyList<CssPropertyId> Longhands => LonghandIds;

    internal CssPropertyId[] LonghandIds { get; }

    public override string ToString() => Name;
}

/// <summary>属性表：按 ID 或名称查找属性元数据，以及未支持属性的提示。</summary>
public static partial class CssProperties
{
    static CssProperty[] BuildAllProperties(string[] names, string initialsBlob, ReadOnlySpan<byte> meta, ReadOnlySpan<byte> longhandPool)
    {
        var initials = initialsBlob.Split('\0');
        var all = new CssProperty[Count];
        for (int i = 0; i < Count; i++)
        {
            int o = i * 8;
            byte flags = meta[o];
            bool inherited = (flags & 1) != 0;
            var animatable = (CssAnimatable)((flags >> 1) & 3);
            int phase = flags >> 3;
            var affects = (StyleDifference)meta[o + 1];
            byte groupByte = meta[o + 2];
            CssPropertyGroup? group = groupByte == 0xFF ? null : (CssPropertyGroup)groupByte;
            int lhStart = meta[o + 4] | (meta[o + 5] << 8);
            int lhCount = meta[o + 6] | (meta[o + 7] << 8);
            CssPropertyId[] longhands;
            if (lhCount == 0)
            {
                longhands = Array.Empty<CssPropertyId>();
            }
            else
            {
                longhands = new CssPropertyId[lhCount];
                int pOff = lhStart * 2;
                for (int j = 0; j < lhCount; j++)
                {
                    int idx = pOff + j * 2;
                    longhands[j] = (CssPropertyId)(longhandPool[idx] | (longhandPool[idx + 1] << 8));
                }
            }
            string? initial = i < LonghandCount ? initials[i] : null;
            all[i] = new CssProperty((CssPropertyId)i, names[i], inherited, animatable, affects, group, phase, initial, longhands);
        }
        return all;
    }

    /// <summary>全部属性（长属性在前），下标即 <see cref="CssPropertyId"/>。</summary>
    public static IReadOnlyList<CssProperty> All => s_all;

    public static CssProperty Get(CssPropertyId id) => s_all[(int)id];

    /// <summary>按名称（ASCII 大小写不敏感）查找已支持的属性。</summary>
    public static bool TryGet(string name, out CssProperty property)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        int index = IndexOf(name);
        property = index >= 0 ? s_all[index] : null!;
        return index >= 0;
    }

    // 内省元数据和样式引擎使用相同的清单顺序，下标即 CssPropertyId。
    internal static int IndexOf(ReadOnlySpan<char> name) => CssNameIndex.Find(name, s_names, NameSlots);

    /// <summary>属性是否在清单中计划于后续某期支持；返回期号。</summary>
    public static bool TryGetPlannedPhase(string name, out int phase)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var item in s_planned)
        {
            if (Ascii.EqualsIgnoreCase(name, item.Name))
            {
                phase = item.Phase;
                return true;
            }
        }
        phase = 0;
        return false;
    }

    /// <summary>明确不支持的属性及其替代写法。</summary>
    public static bool TryGetUnsupportedHint(string name, out string hint)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var (n, h) in s_unsupported)
        {
            if (Ascii.EqualsIgnoreCase(name, n))
            {
                hint = h;
                return true;
            }
        }
        hint = string.Empty;
        return false;
    }

    /// <summary>与 <paramref name="name"/> 编辑距离最近的已支持属性名（距离不超过 2 或长度的三分之一）；没有则返回 null。</summary>
    public static string? SuggestName(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        // 与属性表的长度上限一致，查询串的每个 UTF-16 码元占一位。
        if (name.Length == 0 || name.Length > 64) return null;
        Span<ulong> matches = stackalloc ulong[128];
        matches.Clear();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if ((uint)(c - 'A') <= 'Z' - 'A') c = (char)(c | 32);
            // 清单只有小写 ASCII 名称。非 ASCII 码元仍占一位，但永远不能匹配。
            if (c < matches.Length) matches[c] |= 1UL << i;
        }

        string? best = null;
        int bestDistance = Math.Max(2, name.Length / 3) + 1;
        foreach (string candidate in s_names)
        {
            // 严格更近才更新，在等距时保留清单中的第一个属性。
            if (Math.Abs(candidate.Length - name.Length) >= bestDistance) continue;
            int distance = EditDistance(matches, name.Length, candidate);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
                if (distance == 0) break;
            }
        }
        return best;
    }

    // Myers 位向量 Levenshtein：positive / negative 分别记录当前列相邻行的 +1 / -1。
    // 每次推进一列，最高有效位决定最后一行的距离增量。加法的进位（含回绕）是算法的一部分。
    static int EditDistance(ReadOnlySpan<ulong> matches, int length, string candidate)
    {
        ulong positive = ulong.MaxValue, negative = 0;
        ulong last = 1UL << (length - 1);
        int distance = length;
        foreach (char c in candidate)
        {
            ulong equal = matches[c];
            ulong vertical = equal | negative;
            ulong horizontal = (unchecked((equal & positive) + positive) ^ positive) | equal;
            ulong plus = negative | ~(horizontal | positive);
            ulong minus = positive & horizontal;
            if ((plus & last) != 0) distance++;
            if ((minus & last) != 0) distance--;
            plus = (plus << 1) | 1;
            minus <<= 1;
            positive = minus | ~(vertical | plus);
            negative = plus & vertical;
        }
        return distance;
    }
}

/// <summary>生成的关键字表：start/count 指向规范名称，offset/length 指向该枚举的查找槽（含别名）。</summary>
internal readonly struct KeywordTable(int start, int count, int offset, int length)
{
    public string NameOf(int value) => (uint)value < (uint)count ? KeywordTables.Names[start + value] : string.Empty;

    public bool TryGet(string ident, out int value)
    {
        var slots = KeywordTables.Index.Slice(offset, length);
        int i = CssNameIndex.Find(ident, KeywordTables.Names, slots);
        value = i >= 0 ? KeywordTables.Values[i] : 0;
        return i >= 0;
    }
}
