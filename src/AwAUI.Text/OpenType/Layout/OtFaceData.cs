using System;
using System.Collections.Generic;
using AwAUI.Text.Shaping;
using AwAUI.Unicode;

namespace AwAUI.Text.OpenType.Layout;

/// <summary>命中的 FeatureVariations 记录：序号 + 1，0 表示没有（default 即两张表都没有）。</summary>
internal readonly record struct FeatureVariationIndices(int Gsub, int Gpos)
{
    public override string ToString() => nameof(FeatureVariationIndices);
}

/// <summary>一个字型的 OpenType 布局数据（GDEF / GSUB / GPOS / kern）与整形计划缓存。损坏的表视为不存在。线程安全。</summary>
internal sealed class OtFaceData
{
    const int MaxPlans = 64;

    readonly Dictionary<PlanKey, ShapePlan> _plans = new();
    readonly object _lock = new();

    public OtFaceData(OpenTypeFace face)
    {
        Face = face;
        int axisCount = face.Fvar?.Axes.Length ?? 0;
        Gdef = TryParse(face, OpenTypeTag.Make("GDEF"), d => GdefTable.Parse(d, axisCount));
        Gsub = TryParse(face, OpenTypeTag.Make("GSUB"), d => LayoutTable.Parse(d, false));
        Gpos = TryParse(face, OpenTypeTag.Make("GPOS"), d => LayoutTable.Parse(d, true));
        // 默认实例也可能命中包含 0 的条件。FindFeatureVariation 将缺省坐标视为 0，无需分配轴数组。
        _defaultVariations = MatchVariations(default);
        Kern = face.Kern;
        Morx = face.Morx;
        Kerx = face.Kerx;
        face.TryGetGlyph(' ', out var sp);
        SpaceGlyph = sp;
    }

    public OpenTypeFace Face { get; }
    public GdefTable? Gdef { get; }
    public LayoutTable? Gsub { get; }
    public LayoutTable? Gpos { get; }
    public KernTable? Kern { get; }
    public MorxTable? Morx { get; }
    public KerxTable? Kerx { get; }
    public ushort SpaceGlyph { get; }
    public bool MayHaveKerning => Gpos is not null || Kern is not null || Kerx is not null;

    static T? TryParse<T>(OpenTypeFace face, uint tag, Func<ReadOnlyMemory<byte>, T> parse) where T : class
    {
        var data = face.GetTable(tag);
        if (data.IsEmpty) return null;
        try
        {
            return parse(data);
        }
        catch (InvalidFontException)
        {
            return null;
        }
    }

    readonly record struct PlanKey(Script Script, uint Lang, bool Rtl, string? Features, FeatureVariationIndices Variations)
    {
        public override string ToString() => nameof(PlanKey);
    }

    [ThreadStatic] static OtFaceData? t_lastData;
    [ThreadStatic] static PlanKey t_lastKey;
    [ThreadStatic] static ShapePlan? t_lastPlan;

    const int MaxFastFeatures = 8;
    [ThreadStatic] static OtFaceData? t_lastFeatData;
    [ThreadStatic] static Script t_lastFeatScript;
    [ThreadStatic] static uint t_lastFeatLang;
    [ThreadStatic] static bool t_lastFeatRtl;
    [ThreadStatic] static int t_lastFeatLen;
    [ThreadStatic] static (uint Tag, uint Value, bool Global)[]? t_lastFeats;
    [ThreadStatic] static ShapePlan? t_lastFeatPlan;
    [ThreadStatic] static FeatureVariationIndices t_lastFeatVariations;

    readonly FeatureVariationIndices _defaultVariations;

    FeatureVariationIndices MatchVariations(ReadOnlySpan<float> coords) => new(
        (Gsub?.FindFeatureVariation(coords) ?? -1) + 1,
        (Gpos?.FindFeatureVariation(coords) ?? -1) + 1);

    /// <summary>实例命中的 GSUB / GPOS 特性变化记录；null 表示各轴都在默认位置。</summary>
    public FeatureVariationIndices GetFeatureVariations(VariationInstance? instance)
    {
        if (instance is null) return _defaultVariations;
        if (instance.FeatureVariations is { } cached) return cached.Value;
        var result = MatchVariations(instance.Coords);
        instance.FeatureVariations = new(result);
        return result;
    }

    /// <summary>GDEF 1.3 ItemVariationStore 在给定实例上的区域标量；默认实例或无 VarStore 时返回 null（零开销）。</summary>
    public float[]? GetGdefVariationScalars(VariationInstance? instance)
    {
        if (instance is null || instance.IsDefault || Gdef?.VariationStore is not { } store)
            return null;
        return instance.GdefScalars ??= store.ComputeScalars(instance.Coords);
    }

    public ShapePlan GetPlan(Script script, uint langTag, bool rtl, ReadOnlySpan<(uint Tag, uint Value, bool Global)> features,
        FeatureVariationIndices variations)
    {
        // 快速路径：同一线程连续整形同一字型、同一设置（逐词整形的常见情况）不加锁、不查字典
        if (features.Length == 0)
        {
            if (ReferenceEquals(t_lastData, this) && t_lastKey == new PlanKey(script, langTag, rtl, null, variations) && t_lastPlan is { } last)
                return last;
            var plan0 = GetPlanSlow(script, langTag, rtl, features, variations);
            t_lastData = this;
            t_lastKey = new PlanKey(script, langTag, rtl, null, variations);
            t_lastPlan = plan0;
            return plan0;
        }
        if (features.Length <= MaxFastFeatures)
        {
            if (ReferenceEquals(t_lastFeatData, this) && t_lastFeatScript == script && t_lastFeatLang == langTag
                && t_lastFeatRtl == rtl && t_lastFeatLen == features.Length && t_lastFeatVariations == variations
                && t_lastFeatPlan is { } lastFeat && t_lastFeats is { } cachedFeats)
            {
                bool match = true;
                for (int i = 0; i < features.Length; i++)
                {
                    if (cachedFeats[i] != features[i]) { match = false; break; }
                }
                if (match) return lastFeat;
            }
            var planF = GetPlanSlow(script, langTag, rtl, features, variations);
            var buf = t_lastFeats ??= new (uint, uint, bool)[MaxFastFeatures];
            features.CopyTo(buf);
            t_lastFeatData = this;
            t_lastFeatScript = script;
            t_lastFeatLang = langTag;
            t_lastFeatRtl = rtl;
            t_lastFeatLen = features.Length;
            t_lastFeatPlan = planF;
            t_lastFeatVariations = variations;
            return planF;
        }
        return GetPlanSlow(script, langTag, rtl, features, variations);
    }

    ShapePlan GetPlanSlow(Script script, uint langTag, bool rtl, ReadOnlySpan<(uint Tag, uint Value, bool Global)> features,
        FeatureVariationIndices variations)
    {
        string? sig = null;
        if (features.Length > 0)
        {
            var sb = new System.Text.StringBuilder(features.Length * 12);
            foreach (var (tag, value, global) in features) sb.Append(tag).Append('=').Append(value).Append(global ? 'g' : 'r').Append(';');
            sig = sb.ToString();
        }
        var key = new PlanKey(script, langTag, rtl, sig, variations);
        lock (_lock)
            if (_plans.TryGetValue(key, out var p)) return p;
        ShapePlan plan;
        try
        {
            plan = ShapePlan.Create(this, script, langTag, rtl, features, variations);
        }
        catch (InvalidFontException)
        {
            plan = ShapePlan.Create(Empty, script, langTag, rtl, features);
        }
        lock (_lock)
        {
            if (_plans.Count >= MaxPlans) _plans.Clear();
            _plans[key] = plan;
        }
        return plan;
    }

    OtFaceData(OpenTypeFace face, bool empty)
    {
        Face = face;
        _ = empty;
    }

    OtFaceData? _empty;
    /// <summary>布局表损坏时使用的空数据（只做 cmap 映射与 hmtx 前进量）。</summary>
    OtFaceData Empty => _empty ??= new OtFaceData(Face, true);

    /// <summary>选择语言系统：首选文字标签 → 第二候选 → DFLT → dflt → latn。返回 LangSys 偏移，找不到时 −1。</summary>
    public int SelectLangSys(LayoutTable? table, uint scriptTag, uint scriptTag2, uint langTag)
    {
        if (table is null) return -1;
        int script = -1;
        if (scriptTag != 0) script = table.FindScript(scriptTag);
        if (script < 0 && scriptTag2 != 0) script = table.FindScript(scriptTag2);
        if (script < 0) script = table.FindScript(OpenTypeTag.Make("DFLT"));
        if (script < 0) script = table.FindScript(OpenTypeTag.Make("dflt"));
        if (script < 0) script = table.FindScript(OpenTypeTag.Make("latn"));
        if (script < 0) return -1;
        return table.FindLangSys(script, langTag);
    }

    [ThreadStatic] static List<int>? t_tmp;

    /// <summary>语言系统中具有给定标签的特性序号，没有时 −1。</summary>
    public int FindFeature(LayoutTable? table, int langSys, uint tag)
    {
        if (table is null || langSys < 0) return -1;
        var list = t_tmp ??= new List<int>();
        list.Clear();
        table.GetLangSysFeatures(langSys, list, out _);
        foreach (int fi in list)
            if (table.GetFeatureTag(fi) == tag) return fi;
        return -1;
    }

    public (int Index, uint Tag) RequiredFeature(LayoutTable? table, int langSys)
    {
        if (table is null || langSys < 0) return (-1, 0);
        var list = t_tmp ??= new List<int>();
        list.Clear();
        table.GetLangSysFeatures(langSys, list, out int required);
        return required < 0 ? (-1, 0) : (required, table.GetFeatureTag(required));
    }

    AsciiFastTable? _asciiDefault;
    uint _asciiAltLang;
    AsciiFastTable? _asciiAlt;

    public AsciiFastTable GetAsciiFastTable(string? locale)
    {
        uint langTag = LanguageTags.ToOpenType(locale);
        if (langTag == 0)
        {
            var def = System.Threading.Volatile.Read(ref _asciiDefault);
            if (def is not null) return def;
            def = new AsciiFastTable(this, 0);
            System.Threading.Volatile.Write(ref _asciiDefault, def);
            return def;
        }
        lock (_lock)
        {
            if (_asciiAlt is not null && _asciiAltLang == langTag) return _asciiAlt;
            var alt = new AsciiFastTable(this, langTag);
            _asciiAltLang = langTag;
            _asciiAlt = alt;
            return alt;
        }
    }
}
