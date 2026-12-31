using System;
using System.Collections.Generic;
using AwAUI.Css.Animation;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.Cascade;

/// <summary>一条 <c>@keyframes</c> 规则及其在级联中的位置（同名规则按来源、层、出现顺序取最后一条，CSS Animations 1 §3 / Cascade 5 §6.4）。</summary>
internal sealed class KeyframesCandidate
{
    public KeyframesCandidate(CssKeyframesRule rule, CascadeStyleSheet sheet, LayerNode layer, MediaGate? media, int order)
    {
        Rule = rule;
        Sheet = sheet;
        Layer = layer;
        Media = media;
        Order = order;
    }

    public CssKeyframesRule Rule { get; }
    public CascadeStyleSheet Sheet { get; }
    public LayerNode Layer { get; }
    public MediaGate? Media { get; }
    public int Order { get; }
    public CssKeyframes? Compiled;
}

public sealed partial class StyleEngine
{
    int _compileGeneration;

    /// <summary>每次重新编译样式表（增删、替换样式表或层序变化）加一；动画引擎据此重新查找 <c>@keyframes</c>。</summary>
    public int CompileGeneration
    {
        get
        {
            EnsureCompiled();
            return _compileGeneration;
        }
    }

    /// <summary>
    /// 按名称查找生效的 <c>@keyframes</c>（名称区分大小写）：当前 <c>@media</c> 条件成立的同名规则中，来源更高、层更高、出现更晚的胜出。
    /// 没有时返回 null（该动画不运行，也不产生事件）。
    /// </summary>
    public CssKeyframes? FindKeyframes(string name)
    {
        if (name is null) throw new ArgumentNullException(nameof(name));
        EnsureCompiled();
        if (!_keyframes.TryGetValue(name, out var list)) return null;
        KeyframesCandidate? best = null;
        foreach (var c in list)
        {
            if (c.Media is { } gate && !gate.Evaluate(_mediaGeneration, Environment.Media)) continue;
            if (best is null || Compare(c, best) > 0) best = c;
        }
        if (best is null) return null;
        return best.Compiled ??= new CssKeyframes(best.Rule, best.Sheet._diagnostics);

        static int Compare(KeyframesCandidate a, KeyframesCandidate b)
        {
            if (a.Sheet.Origin != b.Sheet.Origin) return a.Sheet.Origin.CompareTo(b.Sheet.Origin);
            if (a.Layer.Rank != b.Layer.Rank) return a.Layer.Rank.CompareTo(b.Layer.Rank);
            return a.Order.CompareTo(b.Order);
        }
    }

    /// <summary>
    /// 在元素已计算的样式 <paramref name="baseStyle"/> 之上计算一组声明（关键帧）：<c>var()</c> 取元素的自定义属性，em / lh / 容器单位按元素求值，
    /// <c>inherit</c> 取父样式。返回的样式中只有 <paramref name="declarations"/> 声明的属性有意义。
    /// </summary>
    internal ComputedStyle ComputeDeclarations(StyleElement element, ComputedStyle baseStyle, ComputedStyle? parentStyle, ParsedDeclaration[] declarations)
    {
        EnsureCompiled();
        try
        {
            // 后出现的声明优先
            for (int i = declarations.Length - 1; i >= 0; i--)
            {
                var d = declarations[i];
                if (d.IsCustom)
                {
                    if (!_customSlots.ContainsKey(d.CustomName!))
                        _customSlots[d.CustomName!] = new Slot { Value = d.Value, State = SlotState.Decided, Level = LevelAnimation };
                    continue;
                }
                ref var slot = ref _slots[(int)d.Id];
                if (slot.State != SlotState.Free) continue;
                _touched.Add((int)d.Id);
                slot.State = SlotState.Decided;
                slot.Value = d.Value;
                slot.Level = LevelAnimation;
            }
            return ComputeOnto(element, baseStyle, parentStyle);
        }
        finally
        {
            ResetSlots();
        }
    }

    ComputedStyle ComputeOnto(StyleElement element, ComputedStyle baseStyle, ComputedStyle? parentStyle)
    {
        bool isRoot = parentStyle is null;
        var parent = parentStyle ?? ComputedStyle.Initial;
        var c = _computer;
        c.Begin(isRoot ? null : parent, isRoot);
        if (!isRoot) c.SetRootFont(_rootFamily, _rootWeight, _rootStyle);
        c.Element = element;
        _containerSource.Begin(element, PseudoElementKind.None);
        c.Containers = _containerSource;
        _vars.Begin(baseStyle.CustomProperties, Environment, _registry, c, ownMap: true);
        foreach (var kv in _customSlots)
            if (kv.Value.Value is not null) _vars.Declare(kv.Key, kv.Value.Value);

        _explicitBorderWidths = 0;
        _inheritsNonInherited = false;
        var b = _builder;
        b.ResetGroupsFrom(baseStyle);

        ApplySlot(CssPropertyId.FontSize, ref _slots[(int)CssPropertyId.FontSize], parent);
        c.FontSize = b.Font.FontSize;
        if (isRoot) c.RootFontSize = b.Font.FontSize;
        // 关键帧中的 ex / ch 等按元素（含关键帧覆盖后）的字体换算
        ApplySlot(CssPropertyId.FontFamily, ref _slots[(int)CssPropertyId.FontFamily], parent);
        ApplySlot(CssPropertyId.FontWeight, ref _slots[(int)CssPropertyId.FontWeight], parent);
        ApplySlot(CssPropertyId.FontStyle, ref _slots[(int)CssPropertyId.FontStyle], parent);
        c.SetFont(b.Font.FontFamily, b.Font.FontWeight, b.Font.FontStyle);
        if (isRoot) c.SetRootFont(b.Font.FontFamily, b.Font.FontWeight, b.Font.FontStyle);
        ApplySlot(CssPropertyId.LineHeight, ref _slots[(int)CssPropertyId.LineHeight], parent);
        c.LineHeight = b.Font.LineHeight.Resolve(b.Font.FontSize);
        if (isRoot) c.RootLineHeight = c.LineHeight;

        var customMap = _vars.NeedsMap ? _vars.BuildMap() : baseStyle.CustomProperties;
        // color-scheme 先于颜色属性（light-dark() 按它选分支）
        ApplySlot(CssPropertyId.ColorScheme, ref _slots[(int)CssPropertyId.ColorScheme], parent);
        c.ColorScheme = b.Text.ColorScheme;
        foreach (int i in _touched)
        {
            if (i is (int)CssPropertyId.FontSize or (int)CssPropertyId.LineHeight or (int)CssPropertyId.ColorScheme
                or (int)CssPropertyId.FontFamily or (int)CssPropertyId.FontWeight or (int)CssPropertyId.FontStyle) continue;
            ApplySlot((CssPropertyId)i, ref _slots[i], parent);
        }
        b.CustomProperties = customMap;
        b.RootFontSize = baseStyle.RootFontSize;
        b.RootLineHeight = baseStyle.RootLineHeight;
        b.Flags = baseStyle.Flags;
        c.Element = null;
        c.Containers = null;
        return new ComputedStyle(b) { IsAnimatedSample = true };
    }

    readonly StyleBuilder _overrideBuilder = new();

    struct AnimEffectsCacheEntry
    {
        public EffectsStyleGroup? Base;
        public float Opacity;
        public EffectsStyleGroup? Result;
    }

    struct AnimTransformCacheEntry
    {
        public TransformStyleGroup? Base;
        public CssTransformList? Transform;
        public TransformStyleGroup? Result;
    }

    struct AnimCompositedStyleCacheEntry
    {
        public ComputedStyle? Base;
        public EffectsStyleGroup? Effects;
        public TransformStyleGroup? Transform;
        public ComputedStyle? Result;
    }

    AnimEffectsCacheEntry[]? _animEffectsCache;
    AnimTransformCacheEntry[]? _animTransformCache;
    AnimCompositedStyleCacheEntry[]? _animStyleCache;
    bool _animCachesUsed;

    internal void ClearAnimationFrameCaches()
    {
        if (!_animCachesUsed) return;
        _animCachesUsed = false;
        if (_animEffectsCache is not null) Array.Clear(_animEffectsCache, 0, _animEffectsCache.Length);
        if (_animTransformCache is not null) Array.Clear(_animTransformCache, 0, _animTransformCache.Length);
        if (_animStyleCache is not null) Array.Clear(_animStyleCache, 0, _animStyleCache.Length);
    }

    /// <summary>
    /// 合成动画快路径（<c>opacity</c> / <c>transform</c>）：零装箱、跳过字典与列表拷贝，并在同帧同值兄弟元素间共享不可变样式分组与不可变 <see cref="ComputedStyle"/>。
    /// </summary>
    internal ComputedStyle ApplyCompositedValues(ComputedStyle baseStyle, bool hasOpacity, float opacity, bool hasTransform, CssTransformList? transform)
    {
        bool opChanged = hasOpacity && !baseStyle.EffectsGroup.Opacity.Equals(opacity);
        bool tfChanged = hasTransform && transform is not null && !baseStyle.TransformGroup.Transform.Equals(transform);
        if (!opChanged && !tfChanged) return baseStyle;

        var b = _overrideBuilder;
        b.ResetGroupsFrom(baseStyle);

        if (opChanged)
        {
            var cache = _animEffectsCache ??= new AnimEffectsCacheEntry[512];
            _animCachesUsed = true;
            var baseEff = baseStyle.EffectsGroup;
            uint h = unchecked((uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(baseEff) * 2654435761u
                ^ (uint)BitConverter.SingleToInt32Bits(opacity) * 2246822519u);
            int baseSlot = (int)((h >> 23) & 255u) << 1;
            ref var e0 = ref cache[baseSlot];
            if (ReferenceEquals(e0.Base, baseEff) && e0.Opacity.Equals(opacity) && e0.Result is not null)
            {
                b.Effects = e0.Result;
            }
            else
            {
                ref var e1 = ref cache[baseSlot + 1];
                if (ReferenceEquals(e1.Base, baseEff) && e1.Opacity.Equals(opacity) && e1.Result is not null)
                {
                    b.Effects = e1.Result;
                }
                else
                {
                    var eff = b.MutableEffects();
                    eff.Opacity = opacity;
                    e1 = e0;
                    e0.Base = baseEff;
                    e0.Opacity = opacity;
                    e0.Result = eff;
                }
            }
        }

        if (tfChanged)
        {
            var cache = _animTransformCache ??= new AnimTransformCacheEntry[512];
            _animCachesUsed = true;
            var baseTf = baseStyle.TransformGroup;
            uint h = unchecked((uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(baseTf) * 2654435761u
                ^ (uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(transform!) * 2246822519u);
            int baseSlot = (int)((h >> 23) & 255u) << 1;
            ref var e0 = ref cache[baseSlot];
            if (ReferenceEquals(e0.Base, baseTf) && ReferenceEquals(e0.Transform, transform) && e0.Result is not null)
            {
                b.Transform = e0.Result;
            }
            else
            {
                ref var e1 = ref cache[baseSlot + 1];
                if (ReferenceEquals(e1.Base, baseTf) && ReferenceEquals(e1.Transform, transform) && e1.Result is not null)
                {
                    b.Transform = e1.Result;
                }
                else
                {
                    var tf = b.MutableTransform();
                    tf.Transform = transform!;
                    e1 = e0;
                    e0.Base = baseTf;
                    e0.Transform = transform;
                    e0.Result = tf;
                }
            }
        }

        var styleCache = _animStyleCache ??= new AnimCompositedStyleCacheEntry[512];
        _animCachesUsed = true;
        uint sh = unchecked((uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(baseStyle) * 2654435761u
            ^ (uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(b.Effects) * 2246822519u
            ^ (uint)System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(b.Transform) * 3266489917u);
        int sSlot = (int)((sh >> 23) & 255u) << 1;
        ref var s0 = ref styleCache[sSlot];
        if (ReferenceEquals(s0.Base, baseStyle) && ReferenceEquals(s0.Effects, b.Effects) && ReferenceEquals(s0.Transform, b.Transform) && s0.Result is not null)
            return s0.Result;
        ref var s1 = ref styleCache[sSlot + 1];
        if (ReferenceEquals(s1.Base, baseStyle) && ReferenceEquals(s1.Effects, b.Effects) && ReferenceEquals(s1.Transform, b.Transform) && s1.Result is not null)
            return s1.Result;

        b.CustomProperties = baseStyle.CustomProperties;
        b.RootFontSize = baseStyle.RootFontSize;
        b.RootLineHeight = baseStyle.RootLineHeight;
        b.Flags = baseStyle.Flags;
        var result = new ComputedStyle(b) { IsAnimatedSample = true };
        s1 = s0;
        s0.Base = baseStyle;
        s0.Effects = b.Effects;
        s0.Transform = b.Transform;
        s0.Result = result;
        return result;
    }

    static ComputedStyle FinishOverride(ComputedStyle baseStyle, StyleBuilder b)
    {
        if (!b.AnyGroupOwned) return baseStyle;
        b.CustomProperties = baseStyle.CustomProperties;
        b.RootFontSize = baseStyle.RootFontSize;
        b.RootLineHeight = baseStyle.RootLineHeight;
        b.Flags = baseStyle.Flags;
        return new ComputedStyle(b) { IsAnimatedSample = true };
    }

    // 纯过渡只有一两条时，直接写入覆盖构造器，不把含引用的 AnimatedValue 拷进临时 List。
    internal ComputedStyle ApplyTransitionPair(ComputedStyle basis, CssPropertyId first, in AnimatedValue a,
        RunningTransition? second, in AnimatedValue b)
    {
        var builder = _overrideBuilder;
        builder.ResetGroupsFrom(basis);
        if (first == CssPropertyId.Opacity) builder.SetOpacity(a.AsFloat());
        else if (first == CssPropertyId.Transform) builder.SetTransform(a.AsClass<CssTransformList>());
        else AnimationDispatch.SetAnimatedValue(builder, first, in a);
        if (second != null) AnimationDispatch.SetAnimatedValue(builder, second.Id, in b);
        return FinishOverride(basis, builder);
    }

    /// <summary>
    /// 在 <paramref name="baseStyle"/> 上覆盖若干属性的计算值（动画与过渡的结果）。没有任何值与基础样式不同时返回 <paramref name="baseStyle"/> 本身。
    /// </summary>
    internal ComputedStyle ApplyComputedValues(ComputedStyle baseStyle, List<KeyValuePair<CssPropertyId, AnimatedValue>> values)
    {
        if (values.Count == 0) return baseStyle;
        var b = _overrideBuilder;
        b.ResetGroupsFrom(baseStyle);
        for (int i = 0; i < values.Count; i++)
        {
            var kv = values[i];
            AnimationDispatch.SetAnimatedValue(b, kv.Key, kv.Value);
        }
        return FinishOverride(baseStyle, b);
    }

    internal ComputedStyle ApplyComputedValues(ComputedStyle baseStyle, List<KeyValuePair<CssPropertyId, object>> values)
    {
        if (values.Count == 0) return baseStyle;
        var b = _overrideBuilder;
        b.ResetGroupsFrom(baseStyle);
        foreach (var kv in values) AnimationDispatch.SetValue(b, kv.Key, kv.Value);
        return FinishOverride(baseStyle, b);
    }
}
