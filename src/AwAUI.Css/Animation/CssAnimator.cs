using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.Animation;

/// <summary>CSS 动画与过渡引擎裁剪开关（默认 <c>true</c>；不需要 CSS 动画/过渡的 NativeAOT 发布可设为 <c>false</c> 以整块裁剪动画引擎）。</summary>
public static class CssAnimationFeatures
{
    public const string SwitchName = "AwAUI.Css.Animation.Enabled";

    [FeatureSwitchDefinition(SwitchName)]
    public static bool IsEnabled { get; } =
        !AppContext.TryGetSwitch(SwitchName, out bool enabled) || enabled;
}

/// <summary>
/// CSS 动画引擎（CSS Transitions 1/2、CSS Animations 1、Web Animations 1 的时间模型）：在级联结果上叠加动画与过渡的值，维护每个元素的
/// <see cref="CssAnimationState"/>，并产生 <c>animation*</c> / <c>transition*</c> 事件。
/// <list type="bullet">
/// <item><b>级联位置</b>（CSS Cascade 5）：动画值位于普通作者 / 内联声明之上、<c>!important</c> 之下；过渡值位于全部普通与 <c>!important</c>
/// 声明之上，只低于 DevTools 覆盖。<c>font-size</c>、<c>line-height</c> 与自定义属性的动画值在级联计算中途替换，使 em、lh、<c>var()</c> 随之变化；
/// 其余属性直接覆盖计算值（只复制被改动的分组）。</item>
/// <item><b>过渡</b>：比较 before-change style（上一帧的结果，进行中的过渡按当前时间取值）与 after-change style（基础样式 + CSS 动画），按
/// CSS Transitions 1 §3 开始、保留、取消或反转（缩短系数）过渡；元素刚开始被渲染（首次得到样式或从 <c>display: none</c> 变为显示）时以
/// <c>@starting-style</c> 的结果作为起点，没有时不过渡。<c>transition-behavior: allow-discrete</c> 时离散属性也过渡（<c>display</c> 在两端之一为
/// <c>none</c> 时整个过渡期间取另一端）。</item>
/// <item><b>动画</b>：<c>animation-name</c> 按名称与已有动画对应（同名按出现次序），已有的动画保留开始时间、实时采用新的时间参数；关键帧在元素上
/// 求值（<c>var()</c>、em 按元素），缺少 0% / 100% 时用底层值；每个关键帧区间按该帧的 <c>animation-timing-function</c> 缓动；后出现的动画在
/// 合成顺序上更高，<c>add</c> / <c>accumulate</c> 叠加在底层值上。</item>
/// <item><b>时间</b>：<c>now</c> 由宿主给出（秒，单调）；<see cref="Instant"/> 为 true（宿主没有时钟）时过渡不运行，有限的动画立即结束
/// （仍产生 start / end 事件），无限的动画停在 0 时刻。</item>
/// </list>
/// 实例不是线程安全的；与 <see cref="StyleEngine"/> 一样每个 UI 线程一个。
/// </summary>
public sealed class CssAnimator
{
    readonly StyleEngine _engine;
    readonly CascadeLevelSink _levels = new();
    readonly List<KeyValuePair<CssPropertyId, AnimatedValue>> _values = new();
    ushort[]? _compositionSlots;
    readonly Dictionary<string, CustomPropertyValue> _currentCustom = new(StringComparer.Ordinal);
    readonly Dictionary<CssList<string>, TransitionPlan> _plans = new();
    readonly List<CssPropertyId> _candidates = new();
    LonghandSet _candidateSet;
    const int MaxCachedPlans = 256;

    public CssAnimator(StyleEngine engine) => _engine = engine ?? throw new ArgumentNullException(nameof(engine));

    public StyleEngine Engine => _engine;

    /// <summary>没有时间来源（宿主没有时钟）：过渡不运行，有限的动画立即结束，无限的动画停在 0 时刻。</summary>
    public bool Instant { get; set; }

    static bool HasDeclaredAnimationName(ComputedStyle style)
    {
        if (ReferenceEquals(style.AnimationGroup, ComputedStyle.Initial.AnimationGroup)) return false;
        var names = style.AnimationName;
        for (int i = 0; i < names.Count; i++)
            if (names[i].Length > 0) return true;
        return false;
    }

    const int PropertyGroupCount = 12;

    static uint DiffGroupMask(ComputedStyle a, ComputedStyle b)
    {
        if (ReferenceEquals(a, b)) return 0;
        uint mask = 0;
        if (!ReferenceEquals(a.BoxGroup, b.BoxGroup)) mask |= 1u << (int)CssPropertyGroup.Box;
        if (!ReferenceEquals(a.PositionGroup, b.PositionGroup)) mask |= 1u << (int)CssPropertyGroup.Position;
        if (!ReferenceEquals(a.FlexGroup, b.FlexGroup)) mask |= 1u << (int)CssPropertyGroup.Flex;
        if (!ReferenceEquals(a.BorderGroup, b.BorderGroup)) mask |= 1u << (int)CssPropertyGroup.Border;
        if (!ReferenceEquals(a.BackgroundGroup, b.BackgroundGroup)) mask |= 1u << (int)CssPropertyGroup.Background;
        if (!ReferenceEquals(a.EffectsGroup, b.EffectsGroup)) mask |= 1u << (int)CssPropertyGroup.Effects;
        if (!ReferenceEquals(a.TransformGroup, b.TransformGroup)) mask |= 1u << (int)CssPropertyGroup.Transform;
        if (!ReferenceEquals(a.AnimationGroup, b.AnimationGroup)) mask |= 1u << (int)CssPropertyGroup.Animation;
        if (!ReferenceEquals(a.BehaviorGroup, b.BehaviorGroup)) mask |= 1u << (int)CssPropertyGroup.Behavior;
        if (!ReferenceEquals(a.FontGroup, b.FontGroup)) mask |= 1u << (int)CssPropertyGroup.Font;
        if (!ReferenceEquals(a.TextGroup, b.TextGroup)) mask |= 1u << (int)CssPropertyGroup.Text;
        if (!ReferenceEquals(a.InteractionGroup, b.InteractionGroup)) mask |= 1u << (int)CssPropertyGroup.Interaction;
        return mask;
    }

    static readonly CssPropertyId[][] s_animatableByGroup = BuildAnimatableByGroup();

    static CssPropertyId[][] BuildAnimatableByGroup()
    {
        var lists = new List<CssPropertyId>[PropertyGroupCount];
        for (int g = 0; g < PropertyGroupCount; g++) lists[g] = new List<CssPropertyId>();
        for (int id = 0; id < CssProperties.LonghandCount; id++)
        {
            var prop = CssProperties.Get((CssPropertyId)id);
            if (prop.Animatable != CssAnimatable.No && prop.Group is { } grp)
                lists[(int)grp].Add((CssPropertyId)id);
        }
        var result = new CssPropertyId[PropertyGroupCount][];
        for (int g = 0; g < PropertyGroupCount; g++) result[g] = lists[g].ToArray();
        return result;
    }

    /// <summary>样式中是否声明了会运行的动画或过渡（没有时宿主不必为元素保存状态）。</summary>
    public static bool HasAnimationDeclarations(ComputedStyle style)
    {
        if (style is null) throw new ArgumentNullException(nameof(style));
        if (ReferenceEquals(style.AnimationGroup, ComputedStyle.Initial.AnimationGroup)) return false;
        var names = style.AnimationName;
        for (int i = 0; i < names.Count; i++)
            if (names[i].Length > 0) return true;
        return HasPositiveTransitionTime(style);
    }

    static bool HasPositiveTransitionTime(ComputedStyle style)
    {
        if (ReferenceEquals(style.AnimationGroup, ComputedStyle.Initial.AnimationGroup)) return false;
        var props = style.TransitionProperty;
        if (props.Count == 0) return false;
        var durations = style.TransitionDuration;
        var delays = style.TransitionDelay;
        for (int i = 0; i < props.Count; i++)
        {
            double d = durations.Count == 0 ? 0 : durations.GetRepeated(i);
            double delay = delays.Count == 0 ? 0 : delays.GetRepeated(i);
            if (Math.Max(d, 0) + delay > 0) return true;
        }
        return false;
    }

    // ================================================================ 公开入口

    /// <summary>
    /// 重算元素的样式（级联 + 动画 + 过渡）：等同于 <see cref="ResolveBase"/> 之后调用 <see cref="Animate"/>。
    /// </summary>
    public ComputedStyle Resolve(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudoElement, ComputedStyle? previousStyle,
        bool parentRendered, ref CssAnimationState? state, double now, List<CssAnimationEvent>? events)
    {
        var baseStyle = ResolveBase(element, parentStyle, pseudoElement);
        if (state is null && !HasAnimationDeclarations(baseStyle)) return baseStyle;
        return Animate(element, baseStyle, parentStyle, pseudoElement, previousStyle, parentRendered, ref state, now, events);
    }

    bool _baseValid;

    /// <summary>
    /// 级联得到不含动画的基础样式，并记录胜出层级高于动画 / 过渡槽的属性（供紧接着的 <see cref="Animate"/> 使用）。
    /// 结果与 <see cref="StyleEngine.Resolve(StyleElement, ComputedStyle?)"/> 相同。
    /// </summary>
    public ComputedStyle ResolveBase(StyleElement element, ComputedStyle? parentStyle, PseudoElementKind pseudoElement = PseudoElementKind.None)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        _baseValid = false;
        var s = _engine.ResolveForAnimation(element, parentStyle, pseudoElement, false, _levels, null);
        _baseValid = true;
        return s;
    }

    /// <summary>
    /// 在 <paramref name="baseStyle"/>（必须是紧挨着的 <see cref="ResolveBase"/> 对同一元素的结果）上叠加动画与过渡。<paramref name="previousStyle"/>
    /// 为上一帧的最终样式（首次为 null）；<paramref name="parentRendered"/> 为 false 表示祖先 <c>display: none</c>（此时动画与过渡全部取消）。
    /// <paramref name="state"/> 按需创建，没有任何动画与过渡时置为 null。事件追加到 <paramref name="events"/>。
    /// </summary>
    public ComputedStyle Animate(StyleElement element, ComputedStyle baseStyle, ComputedStyle? parentStyle, PseudoElementKind pseudoElement,
        ComputedStyle? previousStyle, bool parentRendered, ref CssAnimationState? state, double now, List<CssAnimationEvent>? events)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        if (baseStyle is null) throw new ArgumentNullException(nameof(baseStyle));
        if (!_baseValid) throw new InvalidOperationException("Animate 必须紧接在对同一元素的 ResolveBase 之后调用。");
        _baseValid = false;
        bool declared = HasAnimationDeclarations(baseStyle);
        if (state is null && !declared) return baseStyle;
        bool rendered = parentRendered && baseStyle.Display != CssDisplay.None;

        // 常见无状态纯过渡快路径：没有运行中的动画/过渡、没有声明 animation-name，且不会触发新过渡时，
        // 直接返回 baseStyle，避免为每个带 transition 声明的元素反复分配并丢弃 CssAnimationState。
        if (state is null && !HasDeclaredAnimationName(baseStyle))
        {
            if (!parentRendered) return baseStyle;
            bool newly = previousStyle is null || previousStyle.Display == CssDisplay.None;
            if (!rendered)
            {
                if (newly || Instant || !AllowsDiscreteDisplay(baseStyle)) return baseStyle;
            }
            else if (Instant)
            {
                return baseStyle;
            }
            else if (newly)
            {
                if (!_engine.HasStartingStyle(element, pseudoElement)) return baseStyle;
            }
            else if (ReferenceEquals(previousStyle, baseStyle))
            {
                return baseStyle;
            }
            else
            {
                var fastPlan = PlanFor(baseStyle.TransitionProperty);
                if ((DiffGroupMask(previousStyle!, baseStyle) & fastPlan.GroupMask) == 0
                    && (fastPlan.Custom.Count == 0 || ReferenceEquals(previousStyle!.CustomProperties, baseStyle.CustomProperties)))
                    return baseStyle;
            }
        }

        var st = state ?? new CssAnimationState();

        // Sample the previous cascade with its existing animations at this style change's time.
        // Reusing the last cascade's sampled value would restart a finished animation as a
        // transition on the next unrelated style change (for example, pointer hover).
        bool newlyRendered = previousStyle is null || previousStyle.Display == CssDisplay.None;
        bool canTransition = st.Transitions.Count > 0 || (!Instant && HasPositiveTransitionTime(baseStyle));
        ComputedStyle? before;
        if (newlyRendered)
            before = canTransition && _engine.HasStartingStyle(element, pseudoElement) ? _engine.ResolveStartingStyle(element, parentStyle, pseudoElement) : null;
        else if (st.Base is { } oldBase)
            before = canTransition && st.AnimationCount > 0
                ? ComputeAnimated(st, oldBase, now, null, null, includeTransitions: false, recordAnimatedProperties: false)
                : oldBase;
        else
            before = previousStyle;
        // Update the snapshots only after sampling the previous cascade, including its parent
        // and important declarations. The before sample neither advances events nor finishes transitions.
        st.Element = element;
        st.Pseudo = pseudoElement;
        st.Parent = parentStyle;
        st.AboveAnimation.Clear();
        foreach (var id in _levels.AboveAnimation) st.AboveAnimation.Add(id);
        st.AboveTransition.Clear();
        foreach (var id in _levels.AboveTransition) st.AboveTransition.Add(id);

        if (!parentRendered || (!rendered && st.Transitions.Count == 0 && !AllowsDiscreteDisplay(baseStyle)))
        {
            // 不被渲染（且没有可能保持显示的 display 过渡）：取消一切
            Cancel(st, now, events);
            state = null;
            return baseStyle;
        }

        st.Base = baseStyle;
        UpdateAnimations(st, baseStyle, now, events);
        var afterChange = ComputeAnimated(st, baseStyle, now, events, null, includeTransitions: false, recordAnimatedProperties: canTransition);
        if (canTransition)
        {
            UpdateTransitions(st, before, afterChange, baseStyle, now, events);
            st.TransitionMask = SharedTransitionMask(st.Transitions);
        }
        var final = st.Transitions.Count == 0 ? afterChange : ComputeAnimated(st, baseStyle, now, null, events, includeTransitions: true, recordAnimatedProperties: false);

        if (final.Display == CssDisplay.None)
        {
            Cancel(st, now, events);
            state = null;
            return baseStyle;
        }
        st.Final = final;
        state = st.IsEmpty ? null : st;
        return final;
    }

    /// <summary><c>display</c> 是否可以离散过渡（transition-property 匹配 display 且 allow-discrete）。</summary>
    bool AllowsDiscreteDisplay(ComputedStyle style)
    {
        var names = style.TransitionProperty;
        if (names.Count == 0) return false;
        int i = PlanFor(names).Index[(int)CssPropertyId.Display];
        return i >= 0 && Repeat(style.TransitionBehavior, i, CssTransitionBehavior.Normal) == CssTransitionBehavior.AllowDiscrete;
    }

    /// <summary>
    /// 时间前进而样式输入不变（元素没有被标记为需要重算样式）：按 <paramref name="now"/> 重新采样动画与过渡。返回新的最终样式（可能与上一帧相同的实例）。
    /// 宿主在元素的样式输入可能变化时必须改用 <see cref="Resolve"/>。
    /// </summary>
    public ComputedStyle Tick(CssAnimationState state, double now, List<CssAnimationEvent>? events)
    {
        if (state is null) throw new ArgumentNullException(nameof(state));
        if (state.Base is not { } baseStyle) throw new InvalidOperationException("状态还没有经过 Resolve。");
        var final = state.TransitionMask != 0 && state.Transitions.Count <= 2 && state.AnimationCount == 0 && state.AboveTransition.Count == 0
            ? TickShort(state, baseStyle, now, events)
            : ComputeAnimated(state, baseStyle, now, events, events, includeTransitions: true, recordAnimatedProperties: false);
        state.Final = final;
        return final;
    }

    /// <summary>
    /// 推进时间轴并直接返回常用动画值。单个 replace 动画的透明度、宽高、背景色与 transform 可跳过完整样式构造。
    /// 常用长属性的纯过渡也可延迟物化；多动画、混合合成和其他属性沿用 <see cref="Tick"/>。帧内只调用二者之一；事件仍按元素独立派发。
    /// </summary>
    public CssAnimationValues TickValues(CssAnimationState state, double now, List<CssAnimationEvent>? events)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Base is { } basis && CanSampleTransitions(state)
            ? TickTransitionValues(state, basis, now, events)
            : TickKeyframeValues(state, now, events);
    }

    // 纯过渡不需要关键帧采样器的大栈帧与局部变量清零。
    CssAnimationValues TickKeyframeValues(CssAnimationState state, double now, List<CssAnimationEvent>? events)
    {
        if (state.Base is not { } basis || state.Transitions.Count != 0 || state.AnimationCount != 1
            || state.Animations[0] is not { Composite: CssCompositeOperation.Replace, Keyframes: { CanSampleValues: true } kf } a)
            return new CssAnimationValues(Tick(state, now, events));

        var timing = Timing(a);
        var sample = SampleAt(a, timing, LocalTime(a, timing, now));
        if (events is not null) AnimationEvents(state, a, timing, sample, events);
        if (!sample.HasEffect)
        {
            state.Final = basis;
            return new CssAnimationValues(basis);
        }
        EnsureFrameStyles(state, a, kf, basis);
        bool share = state.AboveAnimation.Count == 0 && kf.CanShareSample;
        if (share && _shared.Style is null && _shared.Matches(a, sample))
        {
            state.DeferValues(_shared.Values);
            return _shared.Values;
        }

        float opacity = basis.Opacity;
        var width = basis.Width;
        var height = basis.Height;
        var color = basis.BackgroundColor;
        var from = basis.Transform;
        CssTransformList? to = null;
        double progress = 0;
        foreach (ref readonly var track in kf.Tracks.AsSpan())
        {
            var id = track.Id;
            if (state.AboveAnimation.Count != 0 && state.AboveAnimation.Contains(id)) continue;
            if (id == CssPropertyId.Transform)
            {
                if (!TrySampleTrackInterval(a, track.Frames, sample, out var start, out var end, out progress)) continue;
                from = start.Group < 0 ? basis.Transform : a.FrameStyles![start.Group]?.Transform ?? basis.Transform;
                to = end.Group < 0 ? basis.Transform : a.FrameStyles![end.Group]?.Transform ?? basis.Transform;
                if (progress == 1) from = to;
                if (progress is 0 or 1 || ReferenceEquals(from, to)) to = null;
                continue;
            }
            var value = SampleTrackReplace(a, track.Frames, id, basis, basis.InterpolateSize, sample);
            if (!value.HasValue) continue;
            switch (id)
            {
                case CssPropertyId.Opacity: opacity = value.AsFloat(); break;
                case CssPropertyId.Width: width = value.AsSize(); break;
                case CssPropertyId.Height: height = value.AsSize(); break;
                case CssPropertyId.BackgroundColor: color = value.AsColor(); break;
            }
        }
        var result = new CssAnimationValues(basis, opacity, width, height, color, from, to, progress);
        if (share)
        {
            _shared.Update(a, sample);
            _shared.Style = null;
            _shared.Values = result;
        }
        state.DeferValues(result);
        return result;
    }

    const byte OpacityMask = 1, TransformMask = 2, ForegroundMask = 4, BackgroundMask = 8, WidthMask = 16, HeightMask = 32;

    static bool CanSampleTransitions(CssAnimationState state) => state.TransitionMask != 0
        && (state.TransitionMask & ForegroundMask) == 0 && state.AnimationCount == 0 && state.AboveTransition.Count == 0;

    // UI 仅对合成属性使用现有二维叶子路径；尺寸和背景的失效仍由正常样式管线处理。
    internal static bool CanCompositeTransition(CssAnimationState state)
    {
        if ((state.TransitionMask & ~(OpacityMask | TransformMask)) != 0 || !CanSampleTransitions(state)) return false;
        // none 或 3D 端点可能改变层叠上下文；直接走 Tick，避免延迟后立刻构造样式。
        if ((state.TransitionMask & TransformMask) == 0) return true;
        var t = state.Transitions[0];
        if (t.Id != CssPropertyId.Transform) t = state.Transitions[1];
        var from = t.Start.AsClass<CssTransformList>();
        var to = t.End.AsClass<CssTransformList>();
        return !from.IsNone && !to.IsNone && !TransformInterpolation.Is3D(from) && !TransformInterpolation.Is3D(to);
    }

    CssAnimationValues TickTransitionValues(CssAnimationState state, ComputedStyle basis, double now, List<CssAnimationEvent>? events)
    {
        float opacity = basis.Opacity;
        var width = basis.Width;
        var height = basis.Height;
        var color = basis.BackgroundColor;
        var from = basis.Transform;
        CssTransformList? to = null;
        double progress = 0;
        var tracks = state.Transitions;
        int count = tracks.Count;
        for (int i = 0; i < tracks.Count; i++)
        {
            var t = tracks[i];
            var phase = AdvanceTransition(state, t, now, events, out double p);
            if (phase == AnimationPhase.After)
            {
                tracks.RemoveAt(i--);
                continue;
            }
            if (t.Id == CssPropertyId.Transform)
            {
                from = t.Start.AsClass<CssTransformList>();
                progress = p;
                // Even at progress 0/1, active transform interpolation can change the function list.
                if (phase == AnimationPhase.Active) to = t.End.AsClass<CssTransformList>();
                continue;
            }
            var v = phase == AnimationPhase.Before ? t.Start : Interpolate(t, p);
            switch (t.Id)
            {
                case CssPropertyId.Opacity: opacity = v.AsFloat(); break;
                case CssPropertyId.Width: width = v.AsSize(); break;
                case CssPropertyId.Height: height = v.AsSize(); break;
                case CssPropertyId.BackgroundColor: color = v.AsColor(); break;
            }
        }
        if (count != tracks.Count) state.TransitionMask = SharedTransitionMask(tracks);
        var result = new CssAnimationValues(basis, opacity, width, height, color, from, to, progress);
        if (tracks.Count == 0) state.Final = basis;
        else state.DeferValues(result);
        return result;
    }

    // 与 Tick 共用时间轴、事件与插值；即使帧内切回普通路径，也不重复采样。
    internal ComputedStyle? TickTranslation(CssAnimationState state, double now, List<CssAnimationEvent> events,
        out CssTransformList? translation)
    {
        translation = null;
        if (state.Base is not { } basis || state.Transitions.Count != 0 || state.AnimationCount != 1
            || state.Animations[0] is not { Composite: CssCompositeOperation.Replace, Keyframes: { IsFastComposited: true } kf } a
            || kf.Tracks.Length != 1 || kf.Tracks[0].Id != CssPropertyId.Transform)
            return Tick(state, now, events);

        var result = ComputeFastComposited(state, a, kf, basis, now, events, false, out translation, deferTranslation: true);
        if (translation is null) return state.Final = result;
        state.DeferTranslation(basis, translation);
        return null;
    }

    /// <summary>取消全部动画与过渡（元素被移除、变为 <c>display: none</c>）：处于 before / active 阶段的产生 cancel 事件。</summary>
    public void Cancel(CssAnimationState state, double now, List<CssAnimationEvent>? events)
    {
        if (state is null) throw new ArgumentNullException(nameof(state));
        foreach (var a in state.Animations) CancelAnimation(state, a, now, events);
        state.Animations = [];
        foreach (var t in state.Transitions) CancelTransition(state, t, now, events);
        state.Transitions.Clear();
        state.TransitionMask = 0;
    }

    /// <summary>
    /// 下一次需要重新采样的时间（秒）：进行中的动画 / 过渡返回 <paramref name="now"/>（每帧推进）；只有处于延迟阶段的返回其开始时间（宿主可以用定时器唤醒）；
    /// 全部静止（已结束、暂停或填充）时返回 +∞。
    /// </summary>
    public double NextUpdateTime(CssAnimationState state, double now)
    {
        if (state is null) throw new ArgumentNullException(nameof(state));
        double next = double.PositiveInfinity;
        if (Instant) return next;
        foreach (var t in state.Transitions)
        {
            double begin = t.StartTime + t.Delay;
            next = Math.Min(next, now < begin ? begin : now);
        }
        foreach (var a in state.Animations)
        {
            if (a.Keyframes is null || !double.IsNaN(a.HoldTime)) continue;
            var timing = Timing(a);
            double local = now - a.StartTime;
            var phase = PhaseAt(timing, local);
            if (phase == AnimationPhase.Active) return now;
            if (phase == AnimationPhase.Before) next = Math.Min(next, a.StartTime + timing.BeforeActive);
        }
        return next;
    }

    // ================================================================ 动画列表

    void UpdateAnimations(CssAnimationState st, ComputedStyle style, double now, List<CssAnimationEvent>? events)
    {
        var names = style.AnimationName;
        int gen = _engine.CompileGeneration;
        bool keyframesChanged = st.KeyframesGeneration != gen;
        st.KeyframesGeneration = gen;
        if (names.Count == 0 && st.AnimationCount == 0) return;

        var old = st.Animations;
        // 单动画原位更新，不为每个元素每次重算创建标记数组和替换列表。
        bool single = old.Length == 1 && names.Count == 1 && names[0] == old[0].Name;
        var used = old.Length == 0 || single ? null : new bool[old.Length];
        RunningAnimation[]? updated = null;
        int count = 0;
        for (int i = 0; i < names.Count; i++)
        {
            var name = names[i];
            if (name.Length == 0) continue;
            var keyframes = _engine.FindKeyframes(name);
            if (keyframes is null) continue;
            RunningAnimation? anim = single ? old[0] : null;
            for (int k = 0; anim is null && k < old.Length; k++)
            {
                if (used![k] || !string.Equals(old[k].Name, name, StringComparison.Ordinal)) continue;
                used[k] = true;
                anim = old[k];
                break;
            }
            bool paused = style.AnimationPlayState.Count > 0 && style.AnimationPlayState.GetRepeated(i) == CssAnimationPlayState.Paused;
            if (anim is null)
            {
                anim = new RunningAnimation(name, now);
                if (paused) anim.HoldTime = 0;
            }
            else if (paused && double.IsNaN(anim.HoldTime))
            {
                anim.HoldTime = Math.Max(0, now - anim.StartTime);
            }
            else if (!paused && !double.IsNaN(anim.HoldTime))
            {
                anim.StartTime = now - anim.HoldTime;
                anim.HoldTime = double.NaN;
            }
            if (!ReferenceEquals(anim.Keyframes, keyframes) || keyframesChanged)
            {
                anim.Keyframes = keyframes;
                anim.CacheBase = null;
                anim.FrameStyles = null;
            }
            float duration = Repeat(style.AnimationDuration, i, 0);
            anim.Duration = duration < 0 ? 0 : duration / 1000.0;
            anim.Delay = Repeat(style.AnimationDelay, i, 0) / 1000.0;
            anim.Iterations = Math.Max(0, Repeat(style.AnimationIterationCount, i, 1));
            anim.Direction = Repeat(style.AnimationDirection, i, CssAnimationDirection.Normal);
            anim.Fill = Repeat(style.AnimationFillMode, i, CssAnimationFillMode.None);
            anim.Easing = Repeat(style.AnimationTimingFunction, i, CssEasingFunction.Ease);
            anim.Composite = (CssCompositeOperation)(byte)Repeat(style.AnimationComposition, i, CssAnimationComposition.Replace);
            if (single) return;
            updated ??= new RunningAnimation[names.Count];
            updated[count++] = anim;
        }
        if (single)
        {
            // 同名规则由于 @media 或样式表变化不再可用。
            CancelAnimation(st, old[0], now, events);
            st.Animations = [];
            return;
        }
        if (used is not null)
        {
            for (int k = 0; k < old.Length; k++)
                if (!used[k]) CancelAnimation(st, old[k], now, events);
        }
        // none 或未匹配到 @keyframes 的名称不进入运行列表。
        if (updated is not null && count != updated.Length) Array.Resize(ref updated, count);
        st.Animations = updated ?? [];
    }

    static T Repeat<T>(CssList<T> list, int i, T fallback) => list.Count == 0 ? fallback : list.GetRepeated(i);

    // ================================================================ 时间模型（Web Animations §4）

    struct TimingInfo
    {
        public double Delay, Duration, Iterations, ActiveDuration, EndTime, BeforeActive, ActiveAfter;
    }

    static TimingInfo Timing(RunningAnimation a)
    {
        var t = new TimingInfo { Delay = a.Delay, Duration = a.Duration, Iterations = a.Iterations };
        t.ActiveDuration = a.Duration == 0 || a.Iterations == 0 ? 0 : a.Duration * a.Iterations;
        t.EndTime = Math.Max(a.Delay + t.ActiveDuration, 0);
        t.BeforeActive = Math.Max(Math.Min(a.Delay, t.EndTime), 0);
        t.ActiveAfter = Math.Max(Math.Min(a.Delay + t.ActiveDuration, t.EndTime), 0);
        return t;
    }

    static AnimationPhase PhaseAt(in TimingInfo t, double local)
    {
        if (local < t.BeforeActive) return AnimationPhase.Before;
        if (local >= t.ActiveAfter) return AnimationPhase.After;
        return AnimationPhase.Active;
    }

    double LocalTime(RunningAnimation a, in TimingInfo t, double now)
    {
        if (Instant) return double.IsInfinity(t.ActiveDuration) ? 0 : t.EndTime;
        return double.IsNaN(a.HoldTime) ? now - a.StartTime : a.HoldTime;
    }

    /// <summary>采样结果：迭代进度（已按方向处理）、before 标志、当前迭代；没有效果时 <c>HasEffect</c> 为 false。</summary>
    struct Sample
    {
        public bool HasEffect;
        public double Progress;
        public bool BeforeFlag;
        public double Iteration;
        public AnimationPhase Phase;
    }

    static Sample SampleAt(RunningAnimation a, in TimingInfo t, double local)
    {
        var s = new Sample { Phase = PhaseAt(t, local) };
        double? activeTime = s.Phase switch
        {
            AnimationPhase.Before => a.Fill is CssAnimationFillMode.Backwards or CssAnimationFillMode.Both ? Math.Max(local - t.Delay, 0) : null,
            AnimationPhase.Active => local - t.Delay,
            _ => a.Fill is CssAnimationFillMode.Forwards or CssAnimationFillMode.Both ? Math.Max(Math.Min(local - t.Delay, t.ActiveDuration), 0) : null,
        };
        double overall;
        if (activeTime is { } at)
        {
            if (t.Duration == 0) overall = s.Phase == AnimationPhase.Before ? 0 : t.Iterations;
            else overall = at / t.Duration;
        }
        else
        {
            // 没有效果，但事件仍需要当前迭代
            overall = t.Duration == 0 ? 0 : Math.Max(0, local - t.Delay) / t.Duration;
            if (!double.IsInfinity(t.Iterations)) overall = Math.Min(overall, t.Iterations);
        }
        double simple = double.IsInfinity(overall) ? 0 : overall - Math.Floor(overall);
        if (simple == 0 && s.Phase != AnimationPhase.Before && activeTime is { } a2 && a2 == t.ActiveDuration && t.Iterations != 0) simple = 1;
        double iteration = s.Phase == AnimationPhase.After && double.IsInfinity(t.Iterations) ? double.PositiveInfinity
            : simple == 1 ? Math.Floor(overall) - 1 : Math.Floor(overall);
        bool forwards = a.Direction switch
        {
            CssAnimationDirection.Reverse => false,
            CssAnimationDirection.Alternate => double.IsInfinity(iteration) || Math.IEEERemainder(iteration, 2) == 0,
            CssAnimationDirection.AlternateReverse => !double.IsInfinity(iteration) && Math.IEEERemainder(iteration, 2) != 0,
            _ => true,
        };
        s.HasEffect = activeTime is not null;
        s.Progress = forwards ? simple : 1 - simple;
        s.BeforeFlag = (s.Phase == AnimationPhase.Before && forwards) || (s.Phase == AnimationPhase.After && !forwards);
        s.Iteration = iteration;
        return s;
    }

    void AnimationEvents(CssAnimationState st, RunningAnimation a, in TimingInfo t, in Sample s, List<CssAnimationEvent>? events)
    {
        // 阶段和迭代都未变时不会产生事件，无须计算事件区间或回写轨道。
        if (a.LastPhase == s.Phase && a.LastIteration == s.Iteration) return;
        var prev = a.LastPhase;
        var cur = s.Phase;
        a.LastPhase = cur;
        double lastIteration = a.LastIteration;
        a.LastIteration = s.Iteration;
        if (events is null) return;
        double intervalStart = Math.Max(Math.Min(-t.Delay, t.ActiveDuration), 0);
        double intervalEnd = Math.Max(Math.Min(t.EndTime - t.Delay, t.ActiveDuration), 0);
        switch (prev)
        {
            case AnimationPhase.Idle:
            case AnimationPhase.Before:
                if (cur == AnimationPhase.Active) Add(CssAnimationEventType.AnimationStart, intervalStart);
                else if (cur == AnimationPhase.After)
                {
                    Add(CssAnimationEventType.AnimationStart, intervalStart);
                    Add(CssAnimationEventType.AnimationEnd, intervalEnd);
                }
                break;
            case AnimationPhase.Active:
                if (cur == AnimationPhase.After) Add(CssAnimationEventType.AnimationEnd, intervalEnd);
                else if (cur == AnimationPhase.Active && s.Iteration != lastIteration && !double.IsInfinity(s.Iteration))
                    Add(CssAnimationEventType.AnimationIteration, s.Iteration * t.Duration);
                else if (cur == AnimationPhase.Before) Add(CssAnimationEventType.AnimationEnd, intervalStart);
                break;
        }

        void Add(CssAnimationEventType type, double elapsed) => events.Add(new CssAnimationEvent(type, a.Name, elapsed, st.Pseudo));
    }

    void CancelAnimation(CssAnimationState st, RunningAnimation a, double now, List<CssAnimationEvent>? events)
    {
        if (a.LastPhase is AnimationPhase.Before or AnimationPhase.Active && events is not null)
        {
            var t = Timing(a);
            double local = LocalTime(a, t, now);
            double active = Math.Max(0, Math.Min(local - t.Delay, double.IsInfinity(t.ActiveDuration) ? double.MaxValue : t.ActiveDuration));
            events.Add(new CssAnimationEvent(CssAnimationEventType.AnimationCancel, a.Name, active, st.Pseudo));
        }
        a.LastPhase = AnimationPhase.Idle;
    }

    // ================================================================ 合成

    // 已计算的关键帧端点可能依赖 attr() 或容器尺寸。端点重算时比较，帧内只检查数组身份。
    // 仅保留最近一组。匹配只复用插值结果，时间轴与事件仍由各元素独立推进。
    struct SharedSample
    {
        public ComputedStyle?[]? Endpoints;
        public ComputedStyle? Basis;
        public CssKeyframes? Rule;
        public ComputedStyle? Style;
        public CssAnimationValues Values;
        CssEasingFunction? _easing;
        double _progress;
        bool _before;

        public readonly bool Matches(RunningAnimation a, in Sample sample) =>
            ReferenceEquals(Endpoints, a.FrameStyles) && ReferenceEquals(Basis, a.CacheBase) && ReferenceEquals(_easing, a.Easing)
            && _progress == sample.Progress && _before == sample.BeforeFlag;

        public void Update(RunningAnimation a, in Sample sample)
        {
            Endpoints = a.FrameStyles;
            Basis = a.CacheBase;
            Rule = a.Keyframes;
            _easing = a.Easing;
            _progress = sample.Progress;
            _before = sample.BeforeFlag;
        }
    }

    SharedSample _shared;
    ComputedStyle?[]? _frameEndpoints;
    ComputedStyle? _frameEndpointsBase;
    CssKeyframes? _frameEndpointsRule;

    static bool SameEndpoints(ComputedStyle?[] left, ComputedStyle?[] right)
    {
        if (left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
        {
            var a = left[i];
            var b = right[i];
            if (ReferenceEquals(a, b)) continue;
            if (a is null || b is null || !ComputedStyle.ValueEquals(a, b)) return false;
        }
        return true;
    }

    struct TransformSampleEntry
    {
        public CssTransformList? From;
        public CssTransformList? To;
        public double Progress;
        public CssTransformList? Result;
    }

    TransformSampleEntry[]? _transformCache;
    bool _transformCacheUsed;

    // 纯过渡按属性数选槽，命中还需相同的属性集合、基础样式和采样值。
    // 直接对照上次的不可变结果，避免为每个槽复制一份 AnimatedValue 列表。
    struct TransitionSample
    {
        public ComputedStyle? Basis, Result;
        public int Mask;
    }

    [InlineArray(4)]
    struct TransitionSamples { TransitionSample _first; }
    TransitionSamples _transitionSamples;
    bool _transitionSamplesUsed;

    // 反转会在同一时刻交替采样旧轨道和新轨道，按阶段各保留最近两项。
    TransformSampleEntry[]? _transitionTransforms;
    bool _transitionTransformsUsed;

    /// <summary>清空本帧用于同值兄弟共享的临时插值缓存，避免动画结束后保留任何样式引用。</summary>
    public void ClearFrameCaches()
    {
        if (_transformCacheUsed && _transformCache is not null)
        {
            Array.Clear(_transformCache, 0, _transformCache.Length);
            _transformCacheUsed = false;
        }
        if (_transitionTransformsUsed)
        {
            Array.Clear(_transitionTransforms!);
            _transitionTransformsUsed = false;
        }
        if (_transitionSamplesUsed)
        {
            _transitionSamples = default;
            _values.Clear(); // 直接采样路径的暂存列表也可能持有变换或延迟颜色。
            _transitionSamplesUsed = false;
        }
        if (_shared.Endpoints is not null) _shared = default;
        if (_frameEndpoints is not null)
        {
            _frameEndpoints = null;
            _frameEndpointsBase = null;
            _frameEndpointsRule = null;
        }
        _engine.ClearAnimationFrameCaches();
    }

    CssTransformList InterpolateTransformCached(CssTransformList from, CssTransformList to, double eased)
    {
        // 512 槽 2 路组相联（256 组 × 2 路），消除 20+ 相位兄弟动画在 64 槽直接映射下的生日悖论乒乓驱逐
        var cache = _transformCache ??= new TransformSampleEntry[512];
        _transformCacheUsed = true;
        uint h = unchecked((uint)RuntimeHelpers.GetHashCode(from) * 2654435761u
            ^ (uint)RuntimeHelpers.GetHashCode(to) * 2246822519u
            ^ (uint)BitConverter.DoubleToInt64Bits(eased).GetHashCode() * 3266489917u);
        int baseSlot = (int)((h >> 23) & 255u) << 1;
        return InterpolateTransform(ref cache[baseSlot], ref cache[baseSlot + 1], from, to, eased);
    }

    static CssTransformList InterpolateTransform(ref TransformSampleEntry e0, ref TransformSampleEntry e1,
        CssTransformList from, CssTransformList to, double eased)
    {
        if (ReferenceEquals(e0.From, from) && ReferenceEquals(e0.To, to) && e0.Progress.Equals(eased) && e0.Result is not null)
            return e0.Result;
        if (ReferenceEquals(e1.From, from) && ReferenceEquals(e1.To, to) && e1.Progress.Equals(eased) && e1.Result is not null)
            return e1.Result;
        var res = TransformInterpolation.Interpolate(from, to, eased);
        e1 = e0;
        e0.From = from;
        e0.To = to;
        e0.Progress = eased;
        e0.Result = res;
        return res;
    }

    /// <summary>按当前时间采样动画（与过渡），得到叠加后的样式。</summary>
    ComputedStyle ComputeAnimated(CssAnimationState st, ComputedStyle baseStyle, double now, List<CssAnimationEvent>? animationEvents,
        List<CssAnimationEvent>? transitionEvents, bool includeTransitions, bool recordAnimatedProperties)
    {
        if (recordAnimatedProperties) st.AnimatedProperties.Clear();

        if (st.AnimationCount == 0)
        {
            if (!includeTransitions || st.Transitions.Count == 0) return baseStyle;
            int mask = st.TransitionMask;
            if (mask != 0)
            {
                // 每个长属性至多一个过渡，无须经过动画合成索引。事件、结束和覆盖仍逐元素处理。
                int count = st.Transitions.Count;
                _values.Clear();
                ApplyTransitions(st, now, transitionEvents, direct: true);
                // 已结束或被覆盖的属性没有写入 _values，不能以原集合复用。
                return _values.Count == count
                    ? ApplyTransitionSample(baseStyle, mask)
                    : _engine.ApplyComputedValues(baseStyle, _values);
            }
        }

        if (st.AnimationCount == 1 && (!includeTransitions || st.Transitions.Count == 0))
        {
            var a0 = st.Animations[0];
            if (a0.Composite == CssCompositeOperation.Replace && a0.Keyframes is { } kf0)
            {
                if (kf0.IsFastComposited)
                    return ComputeFastComposited(st, a0, kf0, baseStyle, now, animationEvents, recordAnimatedProperties, out _);
                if (kf0.IsSimpleReplace)
                    return ComputeSingleReplace(st, a0, kf0, baseStyle, now, animationEvents, recordAnimatedProperties);
            }
        }

        _values.Clear();
        _currentCustom.Clear();
        foreach (var a in st.Animations) ApplyAnimation(st, a, baseStyle, now, animationEvents, recordAnimatedProperties);
        if (includeTransitions && st.Transitions.Count > 0) ApplyTransitions(st, now, transitionEvents, direct: false);
        if (_values.Count == 0 && _currentCustom.Count == 0) return baseStyle;

        // font-size、line-height 与自定义属性在级联中途替换（其他属性的计算依赖它们）
        EarlyAnimatedValues? early = null;
        // 合成结束后才移走早期值，其他属性仍保持首次写入顺序。
        for (int i = _values.Count - 1; i >= 0; i--)
        {
            ref readonly var kv = ref System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_values)[i];
            if (kv.Key == CssPropertyId.FontSize) (early ??= new EarlyAnimatedValues()).FontSize = kv.Value.AsFloat();
            else if (kv.Key == CssPropertyId.LineHeight) (early ??= new EarlyAnimatedValues()).LineHeight = kv.Value.AsLineHeight();
            else continue;
            _values.RemoveAt(i);
        }
        if (_currentCustom.Count > 0)
        {
            early ??= new EarlyAnimatedValues();
            early.Custom = new Dictionary<string, CustomPropertyValue>(_currentCustom, StringComparer.Ordinal);
        }
        var s0 = baseStyle;
        if (early is not null && st.Element is { } element)
            s0 = _engine.ResolveForAnimation(element, st.Parent, st.Pseudo, false, null, early);
        return _engine.ApplyComputedValues(s0, _values);
    }

    static byte SharedTransitionMask(List<RunningTransition> transitions)
    {
        if (transitions.Count > 4) return 0;
        byte mask = 0;
        for (int i = 0; i < transitions.Count; i++)
        {
            var t = transitions[i];
            if (t.Custom is not null) return 0;
            switch (t.Id)
            {
                case CssPropertyId.Opacity: mask |= OpacityMask; break;
                case CssPropertyId.Transform: mask |= TransformMask; break;
                case CssPropertyId.Color: mask |= ForegroundMask; break;
                case CssPropertyId.BackgroundColor: mask |= BackgroundMask; break;
                case CssPropertyId.Width: mask |= WidthMask; break;
                case CssPropertyId.Height: mask |= HeightMask; break;
                default: return 0;
            }
        }
        return mask;
    }

    ComputedStyle ApplyTransitionSample(ComputedStyle basis, int mask)
    {
        ref var sample = ref _transitionSamples[_values.Count - 1];
        if (sample.Mask == mask && ReferenceEquals(sample.Basis, basis)
            && sample.Result is { } cached && MatchesSample(cached)) return cached;
        return RememberSample(ref sample, basis, mask, _engine.ApplyComputedValues(basis, _values));
    }

    ComputedStyle RememberSample(ref TransitionSample sample, ComputedStyle basis, int mask, ComputedStyle result)
    {
        sample.Basis = basis;
        sample.Result = result;
        sample.Mask = mask;
        _transitionSamplesUsed = true;
        return result;
    }

    bool MatchesSample(ComputedStyle style)
    {
        for (int i = 0; i < _values.Count; i++)
        {
            var kv = _values[i];
            if (!MatchesValue(style, kv.Key, kv.Value)) return false;
        }
        return true;
    }

    static bool MatchesValue(ComputedStyle style, CssPropertyId id, in AnimatedValue value) => id switch
    {
        CssPropertyId.Opacity => style.Opacity == value.AsFloat(),
        CssPropertyId.Transform => style.Transform.Equals(value.AsClass<CssTransformList>()),
        CssPropertyId.Color => style.Color.Equals(value.AsColor()),
        CssPropertyId.BackgroundColor => style.BackgroundColor.Equals(value.AsColor()),
        CssPropertyId.Width => style.Width.Equals(value.AsSize()),
        CssPropertyId.Height => style.Height.Equals(value.AsSize()),
        _ => false,
    };

    ComputedStyle ComputeSingleReplace(CssAnimationState st, RunningAnimation a, CssKeyframes kf, ComputedStyle baseStyle, double now,
        List<CssAnimationEvent>? events, bool recordAnimatedProperties)
    {
        var t = Timing(a);
        double local = LocalTime(a, t, now);
        var s = SampleAt(a, t, local);
        if (events is not null) AnimationEvents(st, a, t, s, events);
        if (!s.HasEffect) return baseStyle;
        EnsureFrameStyles(st, a, kf, baseStyle);
        bool share = !recordAnimatedProperties && st.AboveAnimation.Count == 0 && kf.CanShareSample;
        if (share && _shared.Style is { } hit && _shared.Matches(a, s)) return hit;

        var tracks = kf.Tracks;
        var interpolateSize = baseStyle.InterpolateSize;
        bool checkAbove = st.AboveAnimation.Count > 0;
        EarlyAnimatedValues? early = null;
        _values.Clear();
        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly var track = ref tracks[i];
            var id = track.Id;
            if (checkAbove && st.AboveAnimation.Contains(id)) continue;
            if (recordAnimatedProperties) st.AnimatedProperties.Add(id);
            var value = SampleTrackReplace(a, track.Frames, id, baseStyle, interpolateSize, in s);
            if (!value.HasValue) continue;
            if (id == CssPropertyId.FontSize) (early ??= new EarlyAnimatedValues()).FontSize = value.AsFloat();
            else if (id == CssPropertyId.LineHeight) (early ??= new EarlyAnimatedValues()).LineHeight = value.AsLineHeight();
            else _values.Add(new KeyValuePair<CssPropertyId, AnimatedValue>(id, value));
        }
        if (early is null && _values.Count == 0) return baseStyle;
        var s0 = baseStyle;
        if (early is not null && st.Element is { } element)
            s0 = _engine.ResolveForAnimation(element, st.Parent, st.Pseudo, false, null, early);
        var result = _engine.ApplyComputedValues(s0, _values);
        if (share)
        {
            _shared.Update(a, s);
            if (_shared.Style is null) _shared.Values = default;
            _shared.Style = result;
        }
        return result;
    }

    static AnimatedValue SampleTrackReplace(RunningAnimation a, KeyframeIntervalEntry[] frames, CssPropertyId id, ComputedStyle baseStyle,
        CssInterpolateSize interpolateSize, in Sample s)
    {
        if (frames.Length == 0) return default;
        double q = s.Progress;
        int k = 0;
        while (k < frames.Length - 2 && q >= frames[k + 1].Offset) k++;
        ref readonly var start = ref frames[k];
        ref readonly var end = ref frames[k + 1];
        double span = end.Offset - start.Offset;
        double local = span <= 0 ? 1 : (q - start.Offset) / span;
        double eased = (start.Easing ?? a.Easing).Evaluate(local, s.BeforeFlag);
        var frameStyles = a.FrameStyles;
        if (eased == 0)
        {
            var ss = start.Group >= 0 && frameStyles?[start.Group] is { } st0 ? st0 : baseStyle;
            return AnimationDispatch.GetAnimatedValue(ss, id);
        }
        if (eased == 1)
        {
            var es = end.Group >= 0 && frameStyles?[end.Group] is { } st1 ? st1 : baseStyle;
            return AnimationDispatch.GetAnimatedValue(es, id);
        }
        var sStyle = start.Group >= 0 && frameStyles?[start.Group] is { } fs0 ? fs0 : baseStyle;
        var eStyle = end.Group >= 0 && frameStyles?[end.Group] is { } fs1 ? fs1 : baseStyle;
        var sv = AnimationDispatch.GetAnimatedValue(sStyle, id);
        var ev = AnimationDispatch.GetAnimatedValue(eStyle, id);
        CssInterpolation.Interpolate(id, in sv, in ev, eased, interpolateSize, out var r);
        return r;
    }

    ComputedStyle ComputeFastComposited(CssAnimationState st, RunningAnimation a, CssKeyframes kf, ComputedStyle baseStyle, double now,
        List<CssAnimationEvent>? events, bool recordAnimatedProperties, out CssTransformList? translation, bool deferTranslation = false)
    {
        translation = null;
        var t = Timing(a);
        double local = LocalTime(a, t, now);
        var s = SampleAt(a, t, local);
        if (events is not null) AnimationEvents(st, a, t, s, events);
        if (!s.HasEffect) return baseStyle;
        EnsureFrameStyles(st, a, kf, baseStyle);
        bool share = !deferTranslation && !recordAnimatedProperties && st.AboveAnimation.Count == 0 && kf.CanShareSample;
        if (share && _shared.Style is { } hit && _shared.Matches(a, s)) return hit;
        bool hasOpacity = false, hasTransform = false;
        float opacity = 1f;
        CssTransformList? transform = null;
        var tracks = kf.Tracks;
        bool checkAbove = st.AboveAnimation.Count > 0;
        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly var track = ref tracks[i];
            var id = track.Id;
            if (checkAbove && st.AboveAnimation.Contains(id)) continue;
            if (recordAnimatedProperties) st.AnimatedProperties.Add(id);
            if (id == CssPropertyId.Opacity)
            {
                if (TrySampleTrackInterval(a, track.Frames, in s, out var start, out var end, out double eased))
                {
                    float sv = start.Group < 0 || a.FrameStyles?[start.Group] is not { } ss ? baseStyle.EffectsGroup.Opacity : ss.EffectsGroup.Opacity;
                    float ev = end.Group < 0 || a.FrameStyles?[end.Group] is not { } es ? baseStyle.EffectsGroup.Opacity : es.EffectsGroup.Opacity;
                    opacity = eased == 0 ? sv : eased == 1 ? ev : (CssInterpolation.Alpha(sv, ev, eased, false, out var r) ? r : (eased < 0.5 ? sv : ev));
                    hasOpacity = true;
                }
            }
            else if (id == CssPropertyId.Transform)
            {
                if (TrySampleTrackInterval(a, track.Frames, in s, out var start, out var end, out double eased))
                {
                    var sv = start.Group < 0 || a.FrameStyles?[start.Group] is not { } ss ? baseStyle.TransformGroup.Transform : ss.TransformGroup.Transform;
                    var ev = end.Group < 0 || a.FrameStyles?[end.Group] is not { } es ? baseStyle.TransformGroup.Transform : es.TransformGroup.Transform;
                    transform = eased == 0 ? sv : eased == 1 ? ev : InterpolateTransformCached(sv, ev, eased);
                    hasTransform = true;
                }
            }
        }
        if (deferTranslation && !hasOpacity && transform?.Functions is { Count: 1 } functions
            && functions[0].Kind is CssTransformFunctionKind.Translate or CssTransformFunctionKind.TranslateX or CssTransformFunctionKind.TranslateY
            && !baseStyle.Transform.Equals(transform))
        {
            translation = transform;
            return baseStyle;
        }
        var result = _engine.ApplyCompositedValues(baseStyle, hasOpacity, opacity, hasTransform, transform);
        if (share)
        {
            _shared.Update(a, s);
            if (_shared.Style is null) _shared.Values = default;
            _shared.Style = result;
        }
        return result;
    }

    static bool TrySampleTrackInterval(RunningAnimation a, KeyframeIntervalEntry[] frames, in Sample s,
        out KeyframeIntervalEntry start, out KeyframeIntervalEntry end, out double eased)
    {
        if (frames.Length == 0)
        {
            start = default; end = default; eased = 0;
            return false;
        }
        double q = s.Progress;
        int k = 0;
        while (k < frames.Length - 2 && q >= frames[k + 1].Offset) k++;
        start = frames[k];
        end = frames[k + 1];
        double span = end.Offset - start.Offset;
        double local = span <= 0 ? 1 : (q - start.Offset) / span;
        eased = (start.Easing ?? a.Easing).Evaluate(local, s.BeforeFlag);
        return true;
    }

    // 只为多动画/非简单合成创建反向索引。每次从空的 _values 开始，检查槽位和键
    // 就能排除上一次采样留下的下标，无需逐帧清空整张表，也不再复制已合成的值。
    int CurrentIndex(CssPropertyId id)
    {
        int i = _compositionSlots is null ? 0 : _compositionSlots[(int)id];
        return i < _values.Count && _values[i].Key == id ? i : -1;
    }

    void SetCurrent(CssPropertyId id, int index, in AnimatedValue value)
    {
        if (index >= 0) _values[index] = new(id, value);
        else
        {
            (_compositionSlots ??= new ushort[CssProperties.LonghandCount])[(int)id] = (ushort)_values.Count;
            _values.Add(new(id, value));
        }
    }

    void ApplyAnimation(CssAnimationState st, RunningAnimation a, ComputedStyle baseStyle, double now, List<CssAnimationEvent>? events,
        bool recordAnimatedProperties)
    {
        if (a.Keyframes is not { } kf) return;
        var t = Timing(a);
        double local = LocalTime(a, t, now);
        var s = SampleAt(a, t, local);
        // 事件只在一遍采样中产生（Resolve 的第一遍、Tick）
        if (events is not null) AnimationEvents(st, a, t, s, events);
        if (!s.HasEffect) return;
        EnsureFrameStyles(st, a, kf, baseStyle);
        var groups = kf.Groups;
        var tracks = kf.Tracks;
        var interpolateSize = baseStyle.InterpolateSize;
        bool checkAbove = st.AboveAnimation.Count > 0;
        // 每个动画对同一长属性只有一条轨道。首个替换动画没有更早的合成值，
        // 缺失端点直接从基础样式取，无须先读取每个底值再丢弃。
        bool firstReplace = _values.Count == 0 && a.Composite == CssCompositeOperation.Replace && kf.IsSimpleReplace;
        for (int i = 0; i < tracks.Length; i++)
        {
            ref readonly var track = ref tracks[i];
            var id = track.Id;
            if (checkAbove && st.AboveAnimation.Contains(id)) continue;
            if (recordAnimatedProperties) st.AnimatedProperties.Add(id);
            if (firstReplace)
            {
                var replacement = SampleTrackReplace(a, track.Frames, id, baseStyle, interpolateSize, in s);
                if (replacement.HasValue) SetCurrent(id, -1, in replacement);
                continue;
            }
            int index = CurrentIndex(id);
            var underlying = index >= 0 ? _values[index].Value : AnimationDispatch.GetAnimatedValue(baseStyle, id);
            var value = SampleProperty(a, track.Frames, id, in underlying, interpolateSize, in s);
            if (value.HasValue) SetCurrent(id, index, value);
        }
        foreach (var name in kf.CustomProperties)
        {
            _currentCustom.TryGetValue(name, out var u);
            u ??= baseStyle.CustomProperties.TryGetValue(name, out var bv) ? bv : null;
            var value = SampleCustom(a, groups, name, u, s);
            if (value is not null) _currentCustom[name] = value;
        }
    }

    void EnsureFrameStyles(CssAnimationState st, RunningAnimation a, CssKeyframes kf, ComputedStyle baseStyle)
    {
        if (ReferenceEquals(a.CacheBase, baseStyle) && a.FrameStyles is not null) return;
        var groups = kf.Groups;
        var styles = new ComputedStyle?[groups.Count];
        for (int i = 0; i < groups.Count; i++)
        {
            if (groups[i].Frozen.Length == 0 || st.Element is null) continue;
            styles[i] = _engine.ComputeDeclarations(st.Element, baseStyle, st.Parent, groups[i].Frozen);
        }
        if (kf.CanShareSample)
        {
            if (ReferenceEquals(_frameEndpointsBase, baseStyle) && ReferenceEquals(_frameEndpointsRule, kf)
                && _frameEndpoints is { } previous && SameEndpoints(previous, styles))
            {
                styles = previous;
            }
            else
            {
                _frameEndpointsBase = baseStyle;
                _frameEndpointsRule = kf;
                _frameEndpoints = styles;
            }
        }
        a.FrameStyles = styles;
        a.CacheBase = baseStyle;
    }

    /// <summary>一个属性在一个动画中的值（Web Animations 关键帧效果的计算；CSS 动画的效果缓动为线性，缓动作用在关键帧区间上）。</summary>
    static AnimatedValue SampleProperty(RunningAnimation a, KeyframeIntervalEntry[] frames, CssPropertyId id, in AnimatedValue underlying, CssInterpolateSize interpolateSize, in Sample s)
    {
        if (frames.Length == 0) return default;
        // 区间：start 为位置 ≤ q 的最后一帧（但不是最后一帧），end 为其后一帧
        double q = s.Progress;
        int k = 0;
        while (k < frames.Length - 2 && q >= frames[k + 1].Offset) k++;
        ref readonly var start = ref frames[k];
        ref readonly var end = ref frames[k + 1];
        var sv = FrameValue(a, in start, id, in underlying, interpolateSize);
        var ev = FrameValue(a, in end, id, in underlying, interpolateSize);
        double span = end.Offset - start.Offset;
        double local = span <= 0 ? 1 : (q - start.Offset) / span;
        double eased = (start.Easing ?? a.Easing).Evaluate(local, s.BeforeFlag);
        if (eased == 0) return sv;
        if (eased == 1) return ev;
        CssInterpolation.Interpolate(id, in sv, in ev, eased, interpolateSize, out var r);
        return r;
    }

    static AnimatedValue FrameValue(RunningAnimation a, in KeyframeIntervalEntry f, CssPropertyId id, in AnimatedValue underlying, CssInterpolateSize interpolateSize)
    {
        if (f.Group < 0 || a.FrameStyles?[f.Group] is not { } style) return underlying;
        var v = AnimationDispatch.GetAnimatedValue(style, id);
        var composite = f.Composite ?? a.Composite;
        if (composite != CssCompositeOperation.Replace && CssInterpolation.TryAddCore(id, in underlying, in v, composite == CssCompositeOperation.Accumulate, interpolateSize, out var sum))
            return sum;
        return v;
    }

    readonly List<(double Offset, int Group, CssEasingFunction? Easing)> _customFrames = new();

    CustomPropertyValue? SampleCustom(RunningAnimation a, IReadOnlyList<KeyframeGroup> groups, string name, CustomPropertyValue? underlying, in Sample s)
    {
        _engine.Registry.TryGet(name, out var reg);
        // 与长属性相同的区间选择（帧的值可能为 null：guaranteed-invalid）
        var offsets = _customFrames;
        offsets.Clear();
        for (int i = 0; i < groups.Count; i++)
            if (groups[i].Declares(name)) offsets.Add((groups[i].Offset, i, groups[i].Easing));
        if (offsets.Count == 0) return null;
        if (offsets[0].Offset != 0) offsets.Insert(0, (0, -1, null));
        if (offsets[offsets.Count - 1].Offset != 1) offsets.Add((1, -1, null));
        double q = s.Progress;
        int k = 0;
        while (k < offsets.Count - 2 && q >= offsets[k + 1].Offset) k++;
        var start = offsets[k];
        var end = offsets[k + 1];
        var sv = CustomFrameValue(a, start.Group, name, underlying);
        var ev = CustomFrameValue(a, end.Group, name, underlying);
        double span = end.Offset - start.Offset;
        double local = span <= 0 ? 1 : (q - start.Offset) / span;
        double eased = (start.Easing ?? a.Easing).Evaluate(local, s.BeforeFlag);
        if (sv is null || ev is null) return eased < 0.5 ? sv : ev;
        CustomPropertyInterpolation.TryInterpolate(reg, sv, ev, eased, out var r);
        return r;
    }

    static CustomPropertyValue? CustomFrameValue(RunningAnimation a, int g, string name, CustomPropertyValue? underlying)
    {
        if (g < 0 || a.FrameStyles?[g] is not { } style) return underlying;
        return style.CustomProperties.TryGetValue(name, out var v) ? v : null;
    }

    // ================================================================ 过渡

    /// <summary><c>transition-property</c> 列表展开后的匹配表：长属性 → 列表下标（后出现的优先）。</summary>
    sealed class TransitionPlan
    {
        public readonly int[] Index = new int[CssProperties.LonghandCount];
        public readonly Dictionary<string, int> Custom = new(StringComparer.Ordinal);
        public readonly CssPropertyId[] Listed;
        public readonly byte[] ListedGroups;
        public readonly uint GroupMask;
        public readonly bool All;

        public TransitionPlan(CssList<string> names)
        {
            for (int i = 0; i < Index.Length; i++) Index[i] = -1;
            bool all = false;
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
                    all = true;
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
            All = all;
            int count = 0;
            uint groupMask = 0;
            for (int id = 0; id < Index.Length; id++)
            {
                if (Index[id] >= 0)
                {
                    count++;
                    if (CssProperties.Get((CssPropertyId)id).Group is { } grp) groupMask |= 1u << (int)grp;
                }
            }
            GroupMask = groupMask;
            if (all || count == 0)
            {
                Listed = Array.Empty<CssPropertyId>();
                ListedGroups = Array.Empty<byte>();
            }
            else
            {
                var listed = new CssPropertyId[count];
                var groups = new byte[count];
                int p = 0;
                for (int id = 0; id < Index.Length; id++)
                {
                    if (Index[id] < 0) continue;
                    listed[p] = (CssPropertyId)id;
                    groups[p] = (byte)CssProperties.Get((CssPropertyId)id).Group!.Value;
                    p++;
                }
                Listed = listed;
                ListedGroups = groups;
            }
        }
    }

    TransitionPlan PlanFor(CssList<string> names)
    {
        if (_plans.TryGetValue(names, out var plan)) return plan;
        if (_plans.Count >= MaxCachedPlans) _plans.Clear();
        plan = new TransitionPlan(names);
        _plans[names] = plan;
        return plan;
    }

    void UpdateTransitions(CssAnimationState st, ComputedStyle? before, ComputedStyle after, ComputedStyle style, double now, List<CssAnimationEvent>? events)
    {
        var names = style.TransitionProperty;
        var plan = names.Count == 0 ? null : PlanFor(names);

        // 不再匹配 transition-property 的进行中过渡：取消
        for (int i = st.Transitions.Count - 1; i >= 0; i--)
        {
            var t = st.Transitions[i];
            bool matched = plan is not null && (t.Custom is null ? plan.Index[(int)t.Id] >= 0 : plan.Custom.ContainsKey(t.Custom));
            if (matched) continue;
            CancelTransition(st, t, now, events);
            st.Transitions.RemoveAt(i);
        }
        if (plan is null) return;

        bool noRunning = st.Transitions.Count == 0;
        if (noRunning && (before is null || ReferenceEquals(before, after))) return;
        uint diffMask = before is null ? 0u : DiffGroupMask(before, after);

        // 无进行中过渡时直接按分组掩码扫描可能变化的属性，避免填充 _candidateSet / _candidates
        if (noRunning)
        {
            bool checkAnim = st.AnimatedProperties.Count > 0;
            uint activeGroups = diffMask & plan.GroupMask;
            if (activeGroups != 0)
            {
                if (plan.All)
                {
                    for (int g = 0; g < PropertyGroupCount; g++)
                    {
                        if (((activeGroups >> g) & 1u) == 0) continue;
                        var ids = s_animatableByGroup[g];
                        for (int k = 0; k < ids.Length; k++)
                        {
                            var id = ids[k];
                            int index = plan.Index[(int)id];
                            if (index < 0 || (checkAnim && st.AnimatedProperties.Contains(id)) || AnimationDispatch.ValueEquals(before!, after, id)) continue;
                            var afterVal = AnimationDispatch.GetAnimatedValue(after, id);
                            var beforeVal = AnimationDispatch.GetAnimatedValue(before!, id);
                            StartOrUpdate(st, id, null, index, style, null, in beforeVal, in afterVal, now, events);
                        }
                    }
                }
                else
                {
                    var listed = plan.Listed;
                    var groups = plan.ListedGroups;
                    for (int k = 0; k < listed.Length; k++)
                    {
                        if (((activeGroups >> groups[k]) & 1u) == 0) continue;
                        var id = listed[k];
                        if ((checkAnim && st.AnimatedProperties.Contains(id)) || AnimationDispatch.ValueEquals(before!, after, id)) continue;
                        var afterVal = AnimationDispatch.GetAnimatedValue(after, id);
                        var beforeVal = AnimationDispatch.GetAnimatedValue(before!, id);
                        StartOrUpdate(st, id, null, plan.Index[(int)id], style, null, in beforeVal, in afterVal, now, events);
                    }
                }
            }
            if (plan.Custom.Count > 0 && !ReferenceEquals(before!.CustomProperties, after.CustomProperties))
                UpdateCustomTransitions(st, before, after, style, plan, now, events);
            return;
        }

        // 候选属性：列表中的属性；all 时只看 before / after 中不同的分组（加上进行中的过渡）
        _candidates.Clear();
        _candidateSet.Clear();
        uint changedGroups = diffMask & plan.GroupMask;
        if (plan.All && changedGroups != 0)
        {
            for (int g = 0; g < PropertyGroupCount; g++)
            {
                if (((changedGroups >> g) & 1u) == 0) continue;
                var ids = s_animatableByGroup[g];
                for (int k = 0; k < ids.Length; k++)
                {
                    var id = ids[k];
                    if (plan.Index[(int)id] >= 0 && _candidateSet.Add(id)) _candidates.Add(id);
                }
            }
        }
        else if (!plan.All && changedGroups != 0)
        {
            var listed = plan.Listed;
            var groups = plan.ListedGroups;
            for (int k = 0; k < listed.Length; k++)
            {
                if (((changedGroups >> groups[k]) & 1u) == 0) continue;
                var id = listed[k];
                if (_candidateSet.Add(id)) _candidates.Add(id);
            }
        }
        foreach (var t in st.Transitions)
            if (t.Custom is null && _candidateSet.Add(t.Id)) _candidates.Add(t.Id);

        foreach (var id in _candidates)
        {
            int index = plan.Index[(int)id];
            if (index < 0) continue;
            var running = FindTransition(st, id, null);
            if (running is null)
            {
                if (before is null || st.AnimatedProperties.Contains(id) || AnimationDispatch.ValueEquals(before, after, id)) continue;
                var afterVal = AnimationDispatch.GetAnimatedValue(after, id);
                var beforeVal = AnimationDispatch.GetAnimatedValue(before, id);
                StartOrUpdate(st, id, null, index, style, null, in beforeVal, in afterVal, now, events);
                continue;
            }
            var afterValue = AnimationDispatch.GetAnimatedValue(after, id);
            if (running.End.Equals(afterValue)) continue;
            // 正被 CSS 动画驱动的属性：before / after 都是动画值，不开始过渡
            if (st.AnimatedProperties.Contains(id))
            {
                CancelTransition(st, running, now, events);
                st.Transitions.Remove(running);
                continue;
            }
            var beforeValue = TransitionValue(running, now);
            StartOrUpdate(st, id, null, index, style, running, in beforeValue, in afterValue, now, events);
        }

        if (plan.Custom.Count > 0) UpdateCustomTransitions(st, before, after, style, plan, now, events);
    }

    void UpdateCustomTransitions(CssAnimationState st, ComputedStyle? before, ComputedStyle after, ComputedStyle style, TransitionPlan plan, double now, List<CssAnimationEvent>? events)
    {
        foreach (var kv in plan.Custom)
        {
            var name = kv.Key;
            _engine.Registry.TryGet(name, out var reg);
            if (!CustomPropertyInterpolation.IsTyped(reg)) continue;
            after.CustomProperties.TryGetValue(name, out var av);
            var running = FindTransition(st, default, name);
            if (av is null)
            {
                if (running is not null)
                {
                    CancelTransition(st, running, now, events);
                    st.Transitions.Remove(running);
                }
                continue;
            }
            var avAnim = AnimatedValue.FromClass(av);
            if (running is not null && running.End.Equals(avAnim)) continue;
            AnimatedValue bv = running is not null ? TransitionValue(running, now)
                : before is not null && before.CustomProperties.TryGetValue(name, out var b0) && b0 is not null ? AnimatedValue.FromClass(b0) : default;
            StartOrUpdate(st, default, name, kv.Value, style, running, in bv, in avAnim, now, events);
        }
    }

    static RunningTransition? FindTransition(CssAnimationState st, CssPropertyId id, string? custom)
    {
        foreach (var t in st.Transitions)
        {
            if (custom is null ? t.Custom is null && t.Id == id : t.Custom == custom) return t;
        }
        return null;
    }

    /// <summary>CSS Transitions 1 §3 第 1、4 步（2 步：已完成的过渡不保留，before-change style 已等于结束值）。</summary>
    void StartOrUpdate(CssAnimationState st, CssPropertyId id, string? custom, int index, ComputedStyle style, RunningTransition? running,
        in AnimatedValue before, in AnimatedValue after, double now, List<CssAnimationEvent>? events)
    {
        double duration = Math.Max(0, Repeat(style.TransitionDuration, index, 0f)) / 1000.0;
        double delay = Repeat(style.TransitionDelay, index, 0f) / 1000.0;
        var easing = Repeat(style.TransitionTimingFunction, index, CssEasingFunction.Ease);
        bool allowDiscrete = Repeat(style.TransitionBehavior, index, CssTransitionBehavior.Normal) == CssTransitionBehavior.AllowDiscrete;
        var interpolateSize = style.InterpolateSize;
        double combined = duration + delay;

        if (running is null)
        {
            if (!before.HasValue || before.Equals(after) || combined <= 0 || Instant) return;
            if (!Transitionable(id, custom, in before, in after, allowDiscrete, interpolateSize, out bool discrete)) return;
            Begin(st, id, custom, in before, in after, in before, 1, now, delay, duration, easing, discrete, interpolateSize);
            return;
        }

        // 进行中的过渡结束值不同（相同的情况已在调用方跳过）
        var current = before;
        if (current.Equals(after) || !Transitionable(id, custom, in current, in after, allowDiscrete, interpolateSize, out bool disc) || combined <= 0 || Instant)
        {
            CancelTransition(st, running, now, events);
            st.Transitions.Remove(running);
            return;
        }
        CancelTransition(st, running, now, events);
        st.Transitions.Remove(running);
        if (running.ReversingAdjustedStart.Equals(after))
        {
            // 反转：缩短时长（CSS Transitions 1 §3 第 4.3 步）
            double oldProgress = running.Duration <= 0 ? 1
                : running.Easing.Evaluate(Math.Max(0, Math.Min(1, (now - running.StartTime - running.Delay) / running.Duration)));
            double factor = Math.Abs(oldProgress * running.ShorteningFactor + 1 - running.ShorteningFactor);
            factor = Math.Max(0, Math.Min(1, factor));
            double d = delay < 0 ? delay * factor : delay;
            Begin(st, id, custom, in current, in after, in running.End, factor, now, d, duration * factor, easing, disc, interpolateSize);
            return;
        }
        Begin(st, id, custom, in current, in after, in current, 1, now, delay, duration, easing, disc, interpolateSize);
    }

    void Begin(CssAnimationState st, CssPropertyId id, string? custom, in AnimatedValue start, in AnimatedValue end, in AnimatedValue reversingAdjustedStart, double factor,
        double styleChangeTime, double delay, double duration, CssEasingFunction easing, bool discrete, CssInterpolateSize interpolateSize)
    {
        st.Transitions.Add(new RunningTransition(id, custom)
        {
            ColorSlot = id is CssPropertyId.Color or CssPropertyId.BackgroundColor && !discrete
                ? PrepareColors(start.AsColor(), end.AsColor()) : (byte)0,
            Start = start,
            End = end,
            ReversingAdjustedStart = reversingAdjustedStart,
            ShorteningFactor = factor,
            StartTime = styleChangeTime,
            Delay = delay,
            Duration = duration,
            Easing = easing,
            Discrete = discrete,
            InterpolateSize = interpolateSize,
        });
    }

    bool Transitionable(CssPropertyId id, string? custom, in AnimatedValue a, in AnimatedValue b, bool allowDiscrete, CssInterpolateSize interpolateSize, out bool discrete)
    {
        discrete = false;
        if (custom is not null)
        {
            _engine.Registry.TryGet(custom, out var reg);
            if (CustomPropertyInterpolation.TryInterpolate(reg, a.AsClass<CustomPropertyValue>(), b.AsClass<CustomPropertyValue>(), 0.5, out _)) return true;
            discrete = true;
            return allowDiscrete;
        }
        // 合法的透明度和颜色总能插值；变换的分解失败由插值器内部离散处理。无需先计算一次中点。
        if (id is CssPropertyId.Transform or CssPropertyId.Opacity or CssPropertyId.Color or CssPropertyId.BackgroundColor) return true;
        if (AnimationDispatch.IsInterpolable(id) && CssInterpolation.TryInterpolateCore(id, in a, in b, 0.5, interpolateSize, out _)) return true;
        discrete = true;
        return allowDiscrete && CssProperties.Get(id).Animatable != CssAnimatable.No;
    }

    /// <summary>过渡在 <paramref name="now"/> 的值（延迟阶段取起点：过渡按 backwards 填充）。</summary>
    AnimatedValue TransitionValue(RunningTransition t, double now)
    {
        double active = now - t.StartTime - t.Delay;
        if (active <= 0) return t.Start;
        if (t.Duration <= 0 || active >= t.Duration) return t.End;
        double p = t.Easing.Evaluate(active / t.Duration);
        return Interpolate(t, p, beforeChange: true);
    }

    AnimatedValue Interpolate(RunningTransition t, double p, bool beforeChange = false)
    {
        if (t.Custom is not null)
        {
            _engine.Registry.TryGet(t.Custom, out var reg);
            if (t.Discrete) return p < 0.5 ? t.Start : t.End;
            CustomPropertyInterpolation.TryInterpolate(reg, t.Start.AsClass<CustomPropertyValue>(), t.End.AsClass<CustomPropertyValue>(), p, out var r);
            return AnimatedValue.FromClass(r);
        }
        if (t.Discrete) return CssInterpolation.Discrete(t.Id, in t.Start, in t.End, p);
        if (t.Id == CssPropertyId.Opacity)
        {
            CssInterpolation.Alpha(t.Start.AsFloat(), t.End.AsFloat(), p, false, out float opacity);
            return new AnimatedValue(opacity);
        }
        if (t.ColorSlot != 0) return SampleColors(t, p);
        if (t.Id == CssPropertyId.Transform)
        {
            var cache = _transitionTransforms ??= new TransformSampleEntry[4];
            _transitionTransformsUsed = true;
            int slot = beforeChange ? 2 : 0;
            return AnimatedValue.FromClass(InterpolateTransform(ref cache[slot], ref cache[slot + 1],
                t.Start.AsClass<CssTransformList>(), t.End.AsClass<CssTransformList>(), p));
        }
        if (t.Id is CssPropertyId.Width or CssPropertyId.Height)
        {
            var a = t.Start.AsSize();
            var b = t.End.AsSize();
            if (a.IsLengthPercentage && b.IsLengthPercentage && a.Value.IsFixed && b.Value.IsFixed)
                return new AnimatedValue(SizeValue.FromPx(Math.Max(0, CssInterpolation.LerpPixels(a.Value.Length, b.Value.Length, p))));
        }
        CssInterpolation.Interpolate(t.Id, in t.Start, in t.End, p, t.InterpolateSize, out var v);
        return v;
    }

    // 每个 animator 只为实际出现的纯色过渡准备有限数量的端点。槽可被覆盖，
    // 因此每次使用前仍校验两个原色；不保留元素、样式或依赖 currentColor 的表达式。
    struct ColorEndpoints
    {
        public Color From, To;
        public WideColor A, B;
        public double Progress;
        public Color Result;
    }

    ColorEndpoints[]? _colors;
    int _nextColor;

    byte PrepareColors(CssColor from, CssColor to)
    {
        if (from.DeferredExpr is not null || to.DeferredExpr is not null || from.Equals(to)) return 0;
        var colors = _colors ??= new ColorEndpoints[8];
        for (int i = 0; i < colors.Length; i++)
            if (colors[i].From.Equals(from.Value) && colors[i].To.Equals(to.Value)) return (byte)(i + 1);
        int slot = _nextColor;
        _nextColor = (slot + 1) % colors.Length;
        colors[slot] = new ColorEndpoints
        {
            From = from.Value, To = to.Value,
            A = CssColorMath.ConvertWide(WideColor.FromSrgb(from.Value), CssColorSpace.Oklab),
            B = CssColorMath.ConvertWide(WideColor.FromSrgb(to.Value), CssColorSpace.Oklab),
            Progress = double.NaN,
        };
        return (byte)(slot + 1);
    }

    AnimatedValue SampleColors(RunningTransition t, double p)
    {
        if (_colors is not null)
        {
            ref var pair = ref _colors[t.ColorSlot - 1];
            if (t.Start.MatchesSrgb(pair.From) && t.End.MatchesSrgb(pair.To))
            {
                if (pair.Progress != p)
                {
                    pair.Result = CssInterpolation.MixColor(in pair.A, in pair.B, p);
                    pair.Progress = p;
                }
                return new AnimatedValue(new CssColor(pair.Result));
            }
        }
        return new AnimatedValue(CssInterpolation.InterpolateColor(t.Start.AsColor(), t.End.AsColor(), p));
    }

    AnimationPhase AdvanceTransition(CssAnimationState st, RunningTransition t, double now, List<CssAnimationEvent>? events, out double p)
    {
        double active = now - t.StartTime - t.Delay;
        var phase = active < 0 ? AnimationPhase.Before : active >= t.Duration ? AnimationPhase.After : AnimationPhase.Active;
        if (phase != t.LastPhase) TransitionEvents(st, t, phase, active, events);
        p = phase == AnimationPhase.Active ? t.Easing.Evaluate(active / t.Duration) : 0;
        return phase;
    }

    // 一到两条常用轨道：在栈上取样，共享命中时不写临时列表。尺寸沿用 calc-size / 离散插值。
    ComputedStyle TickShort(CssAnimationState st, ComputedStyle basis, double now, List<CssAnimationEvent>? events)
    {
        var tracks = st.Transitions;
        var first = tracks[0];
        var phase = AdvanceTransition(st, first, now, events, out double p);
        if (phase == AnimationPhase.After)
        {
            tracks.RemoveAt(0);
            st.TransitionMask = SharedTransitionMask(tracks);
            return tracks.Count == 0 ? basis : TickShort(st, basis, now, events);
        }
        var a = phase == AnimationPhase.Before ? first.Start : Interpolate(first, p);
        RunningTransition? second = null;
        AnimatedValue b = default;
        if (tracks.Count == 2)
        {
            var other = tracks[1];
            phase = AdvanceTransition(st, other, now, events, out p);
            if (phase == AnimationPhase.After)
            {
                tracks.RemoveAt(1);
                st.TransitionMask = SharedTransitionMask(tracks);
            }
            else
            {
                second = other;
                b = phase == AnimationPhase.Before ? other.Start : Interpolate(other, p);
            }
        }
        ref var sample = ref _transitionSamples[tracks.Count - 1];
        if (sample.Mask == st.TransitionMask && ReferenceEquals(sample.Basis, basis)
            && sample.Result is { } cached && MatchesValue(cached, first.Id, in a)
            && (second is null || MatchesValue(cached, second.Id, in b))) return cached;
        var result = _engine.ApplyTransitionPair(basis, first.Id, in a, second, in b);
        return RememberSample(ref sample, basis, st.TransitionMask, result);
    }

    void ApplyTransitions(CssAnimationState st, double now, List<CssAnimationEvent>? events, bool direct)
    {
        int count = st.Transitions.Count;
        for (int i = 0; i < st.Transitions.Count; i++)
        {
            var t = st.Transitions[i];
            var phase = AdvanceTransition(st, t, now, events, out double p);
            if (phase == AnimationPhase.After)
            {
                st.Transitions.RemoveAt(i--);
                continue;
            }
            AnimatedValue value = phase == AnimationPhase.Before ? t.Start : Interpolate(t, p);
            if (t.Custom is not null)
            {
                _currentCustom[t.Custom] = value.AsClass<CustomPropertyValue>();
                continue;
            }
            if (st.AboveTransition.Contains(t.Id)) continue;
            if (direct) _values.Add(new(t.Id, value));
            else SetCurrent(t.Id, CurrentIndex(t.Id), value);
        }
        if (count != st.Transitions.Count) st.TransitionMask = SharedTransitionMask(st.Transitions);
    }

    void TransitionEvents(CssAnimationState st, RunningTransition t, AnimationPhase cur, double active, List<CssAnimationEvent>? events)
    {
        var prev = t.LastPhase;
        t.LastPhase = cur;
        if (events is null || prev == cur) return;
        // 经过时间：开始为 max(min(−delay, 时长), 0)，结束为时长
        double start = Math.Max(Math.Min(-t.Delay, t.Duration), 0), end = t.Duration;
        if (prev == AnimationPhase.Idle) Add(CssAnimationEventType.TransitionRun, start);
        if (prev is AnimationPhase.Idle or AnimationPhase.Before && cur is AnimationPhase.Active or AnimationPhase.After)
            Add(CssAnimationEventType.TransitionStart, start);
        if (cur == AnimationPhase.After) Add(CssAnimationEventType.TransitionEnd, end);

        void Add(CssAnimationEventType type, double elapsed) => events.Add(new CssAnimationEvent(type, t.Name, elapsed, st.Pseudo));
    }

    void CancelTransition(CssAnimationState st, RunningTransition t, double now, List<CssAnimationEvent>? events)
    {
        if (t.LastPhase is AnimationPhase.Before or AnimationPhase.Active && events is not null)
        {
            double active = Math.Max(0, Math.Min(now - t.StartTime - t.Delay, t.Duration));
            events.Add(new CssAnimationEvent(CssAnimationEventType.TransitionCancel, t.Name, active, st.Pseudo));
        }
        t.LastPhase = AnimationPhase.Idle;
    }
}
