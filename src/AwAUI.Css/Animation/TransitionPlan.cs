using System;
using System.Collections.Generic;
using AwAUI.Css.Values;

namespace AwAUI.Css.Animation;

/// <summary><c>transition-property</c> 列表展开后的匹配表：长属性 → 列表下标（后出现的优先）。</summary>
internal sealed class TransitionPlan
{
    public readonly int[] Index = new int[CssProperties.LonghandCount];
    public readonly Dictionary<string, int> Custom = new(StringComparer.Ordinal);
    public readonly List<CssPropertyId> Listed = new();
    public bool All;

    public TransitionPlan(CssList<string> names)
    {
        for (int i = 0; i < Index.Length; i++) Index[i] = -1;
        for (int i = 0; i < names.Count; i++)
        {
            var n = names[i];
            if (n.StartsWith("--", StringComparison.Ordinal))
            {
                Custom[n] = i;
                continue;
            }
            if (string.Equals(n, "all", StringComparison.OrdinalIgnoreCase))
            {
                All = true;
                for (int id = 0; id < Index.Length; id++)
                    if (CssProperties.Get((CssPropertyId)id).Animatable != CssAnimatable.No) Index[id] = i;
                continue;
            }
            if (!CssProperties.TryGet(n, out var prop)) continue;
            if (prop.IsShorthand)
            {
                foreach (var l in prop.LonghandIds)
                    if (CssProperties.Get(l).Animatable != CssAnimatable.No) Index[(int)l] = i;
            }
            else if (prop.Animatable != CssAnimatable.No) Index[(int)prop.Id] = i;
        }
        for (int id = 0; id < Index.Length; id++)
            if (Index[id] >= 0) Listed.Add((CssPropertyId)id);
    }
}
