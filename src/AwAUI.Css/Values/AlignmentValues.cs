namespace AwAUI.Css.Values;

/// <summary>CSS Box Alignment 3 的溢出保护修饰符（<c>&lt;overflow-position&gt;</c>）。</summary>
public enum CssAlignmentOverflow : byte
{
    Default = 0,
    Safe = 0x40,
    Unsafe = 0x80,
}

/// <summary>
/// CSS Box Alignment 3 枚举（<see cref="CssJustifyContent"/>、<see cref="CssAlignContent"/>、<see cref="CssAlignItems"/>、
/// <see cref="CssAlignSelf"/>、<see cref="CssJustifyItems"/>、<see cref="CssJustifySelf"/>）的溢出保护位辅助方法。
/// 基础关键字存在低 6 位（<c>0x3F</c>），<c>safe</c> / <c>unsafe</c> 存在高 2 位（<c>0x40</c> / <c>0x80</c>），
/// 未带修饰符的值与原有枚举值完全一致。
/// </summary>
public static class CssAlignment
{
    public const int ValueMask = 0x3F;
    public const int SafeFlag = 0x40;
    public const int UnsafeFlag = 0x80;
    public const int OverflowMask = SafeFlag | UnsafeFlag;

    public static CssAlignmentOverflow GetOverflow(CssJustifyContent v) => (CssAlignmentOverflow)((int)v & OverflowMask);
    public static CssAlignmentOverflow GetOverflow(CssAlignContent v) => (CssAlignmentOverflow)((int)v & OverflowMask);
    public static CssAlignmentOverflow GetOverflow(CssAlignItems v) => (CssAlignmentOverflow)((int)v & OverflowMask);
    public static CssAlignmentOverflow GetOverflow(CssAlignSelf v) => (CssAlignmentOverflow)((int)v & OverflowMask);
    public static CssAlignmentOverflow GetOverflow(CssJustifyItems v) => (CssAlignmentOverflow)((int)v & OverflowMask);
    public static CssAlignmentOverflow GetOverflow(CssJustifySelf v) => (CssAlignmentOverflow)((int)v & OverflowMask);

    public static bool IsSafe(CssJustifyContent v) => ((int)v & OverflowMask) == SafeFlag;
    public static bool IsSafe(CssAlignContent v) => ((int)v & OverflowMask) == SafeFlag;
    public static bool IsSafe(CssAlignItems v) => ((int)v & OverflowMask) == SafeFlag;
    public static bool IsSafe(CssAlignSelf v) => ((int)v & OverflowMask) == SafeFlag;
    public static bool IsSafe(CssJustifyItems v) => ((int)v & OverflowMask) == SafeFlag;
    public static bool IsSafe(CssJustifySelf v) => ((int)v & OverflowMask) == SafeFlag;

    public static bool IsUnsafe(CssJustifyContent v) => ((int)v & OverflowMask) == UnsafeFlag;
    public static bool IsUnsafe(CssAlignContent v) => ((int)v & OverflowMask) == UnsafeFlag;
    public static bool IsUnsafe(CssAlignItems v) => ((int)v & OverflowMask) == UnsafeFlag;
    public static bool IsUnsafe(CssAlignSelf v) => ((int)v & OverflowMask) == UnsafeFlag;
    public static bool IsUnsafe(CssJustifyItems v) => ((int)v & OverflowMask) == UnsafeFlag;
    public static bool IsUnsafe(CssJustifySelf v) => ((int)v & OverflowMask) == UnsafeFlag;

    public static CssJustifyContent Position(CssJustifyContent v) => (CssJustifyContent)((int)v & ValueMask);
    public static CssAlignContent Position(CssAlignContent v) => (CssAlignContent)((int)v & ValueMask);
    public static CssAlignItems Position(CssAlignItems v) => (CssAlignItems)((int)v & ValueMask);
    public static CssAlignSelf Position(CssAlignSelf v) => (CssAlignSelf)((int)v & ValueMask);
    public static CssJustifyItems Position(CssJustifyItems v) => (CssJustifyItems)((int)v & ValueMask);
    public static CssJustifySelf Position(CssJustifySelf v) => (CssJustifySelf)((int)v & ValueMask);
}

/// <summary>
/// CSS Box Alignment 3 属性解析与序列化：支持 <c>safe &lt;position&gt;</c> / <c>unsafe &lt;position&gt;</c>
/// 与 <c>first baseline</c> / <c>last baseline</c>。
/// </summary>
internal static class AlignmentParsers
{
    static readonly ulong s_justifyContentPos = Mask(KeywordTables.CssJustifyContent,
        "flex-start", "flex-end", "start", "end", "center", "left", "right");
    static readonly ulong s_alignContentPos = Mask(KeywordTables.CssAlignContent,
        "flex-start", "flex-end", "start", "end", "center");
    static readonly ulong s_alignItemsPos = Mask(KeywordTables.CssAlignItems,
        "flex-start", "flex-end", "start", "end", "center", "self-start", "self-end");
    static readonly ulong s_alignSelfPos = Mask(KeywordTables.CssAlignSelf,
        "flex-start", "flex-end", "start", "end", "center", "self-start", "self-end");
    static readonly ulong s_justifyItemsPos = Mask(KeywordTables.CssJustifyItems,
        "start", "end", "center", "left", "right", "flex-start", "flex-end", "self-start", "self-end");
    static readonly ulong s_justifySelfPos = Mask(KeywordTables.CssJustifySelf,
        "start", "end", "center", "left", "right", "flex-start", "flex-end", "self-start", "self-end");

    static ulong Mask(KeywordTable table, params string[] names)
    {
        ulong m = 0;
        foreach (var n in names)
            if (table.TryGet(n, out int idx)) m |= 1UL << idx;
        return m;
    }

    public static CssValue? CssJustifyContent(ref ValueReader r) => Parse(ref r, KeywordTables.CssJustifyContent, s_justifyContentPos);
    public static CssValue? CssAlignContent(ref ValueReader r) => Parse(ref r, KeywordTables.CssAlignContent, s_alignContentPos);
    public static CssValue? CssAlignItems(ref ValueReader r) => Parse(ref r, KeywordTables.CssAlignItems, s_alignItemsPos);
    public static CssValue? CssAlignSelf(ref ValueReader r) => Parse(ref r, KeywordTables.CssAlignSelf, s_alignSelfPos);
    public static CssValue? CssJustifyItems(ref ValueReader r) => Parse(ref r, KeywordTables.CssJustifyItems, s_justifyItemsPos);
    public static CssValue? CssJustifySelf(ref ValueReader r) => Parse(ref r, KeywordTables.CssJustifySelf, s_justifySelfPos);

    /// <summary>按属性 ID 解析一个对齐值（供 <c>place-content / place-items / place-self</c> 简写消费多记号值）。</summary>
    public static CssValue? ParseProperty(CssPropertyId id, ref ValueReader r) => id switch
    {
        CssPropertyId.JustifyContent => CssJustifyContent(ref r),
        CssPropertyId.AlignContent => CssAlignContent(ref r),
        CssPropertyId.AlignItems => CssAlignItems(ref r),
        CssPropertyId.AlignSelf => CssAlignSelf(ref r),
        CssPropertyId.JustifyItems => CssJustifyItems(ref r),
        CssPropertyId.JustifySelf => CssJustifySelf(ref r),
        _ => null,
    };

    static CssValue? Parse(ref ValueReader r, KeywordTable table, ulong positionalMask)
    {
        int save = r.Position;
        var first = r.PeekIdentLower();
        if (first is null) return null;

        if (first is "safe" or "unsafe")
        {
            int flag = first == "safe" ? CssAlignment.SafeFlag : CssAlignment.UnsafeFlag;
            r.Advance();
            var pos = r.PeekIdentLower();
            if (pos is not null && pos != "last-baseline" && table.TryGet(pos, out int idx) && ((1UL << idx) & positionalMask) != 0)
            {
                r.Advance();
                return KeywordValue.Of(idx | flag);
            }
            r.Position = save;
            return null;
        }

        if (first is "first" or "last")
        {
            r.Advance();
            if (r.TryIdent("baseline"))
            {
                string key = first == "last" ? "last-baseline" : "baseline";
                if (table.TryGet(key, out int idx)) return KeywordValue.Of(idx);
            }
            r.Position = save;
            return null;
        }

        // last-baseline 只能写作两个关键字 "last baseline"，拒绝带连字符的单个标识符
        if (first == "last-baseline" || !table.TryGet(first, out int val)) return null;
        r.Advance();
        return KeywordValue.Of(val);
    }

    public static string Format(int value, KeywordTable table)
    {
        int ov = value & CssAlignment.OverflowMask;
        string name = table.NameOf(value & CssAlignment.ValueMask);
        if (name == "last-baseline") name = "last baseline";
        return ov switch
        {
            CssAlignment.SafeFlag => "safe " + name,
            CssAlignment.UnsafeFlag => "unsafe " + name,
            _ => name,
        };
    }
}
