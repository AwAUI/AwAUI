using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Animation;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.UI;

/// <summary>
/// CSS 过渡与 <c>@keyframes</c> 动画在帧管线中的接入（design/05「动画」、design/08「级联」的动画 / 过渡槽）：
/// <list type="bullet">
/// <item><b>时间</b>：每帧开始时读取一次 <see cref="UIRoot.Clock"/>（测试用 <see cref="ManualUIClock"/>，确定性）。没有时钟时（无窗口、没有调度器的根）
/// 动画引擎按「瞬时」模式工作：过渡不运行（直接取终值），有限的动画在开始的同一帧结束（仍派发 start / end 事件，供等待退出动画的组件使用），
/// 无限的动画停在 0 时刻 —— 与动画图片「没有时钟时停在第一帧」一致：时间不前进，也不因此请求帧。</item>
/// <item><b>重算</b>：样式阶段对需要重算的元素经 <see cref="CssAnimator"/> 叠加动画与过渡（开始、反转、取消过渡，增删动画）；
/// 只有时间前进的元素不重新级联，而是在样式阶段之前从缓存的基础样式重新采样（<see cref="AnimationTickPass"/>）。</item>
/// <item><b>失效</b>：新旧样式照常经 <see cref="ComputedStyle.Diff"/> 转成脏标记 —— 只改变 <c>transform</c> / <c>opacity</c> / 颜色等绘制类属性的帧
/// 只重绘（局部损伤），改变尺寸类属性（width、height、padding …）的帧重新布局；改变继承属性（color、font-size …）的元素按完整的样式重算处理，
/// 以便子元素与文本节点继承新值。</item>
/// <item><b>帧请求</b>：只在有进行中的动画 / 过渡时请求下一帧；只处于延迟阶段时用时钟定时器在开始时刻唤醒；全部结束、暂停或保持填充时不请求帧。</item>
/// <item><b>事件</b>：<c>animation*</c> / <c>transition*</c> 事件在帧末（绘制之后）按发生顺序派发给元素（冒泡）。被移除的元素上的动画静默丢弃。</item>
/// <item><b>伪元素</b>：<c>::before</c> / <c>::after</c> 的动画状态保存在生成的内容上；事件派发给原始元素，
/// 事件的 <c>pseudoElement</c> 指示伪元素。</item>
/// </list>
/// </summary>
public sealed partial class RenderPipeline
{
    sealed class AnimationEntry
    {
        public AnimationEntry(CssAnimationState state) => State = state;

        public CssAnimationState State;

        /// <summary>下一次需要重新采样的时间（秒）；+∞ 表示静止。</summary>
        public double WakeAt;
    }

    CssAnimator? _animator;
    readonly Dictionary<Element, AnimationEntry> _cssAnimations = new();
    readonly List<CssAnimationEvent> _animationEventScratch = new();
    readonly List<KeyValuePair<Element, CssAnimationEvent>> _pendingAnimationEvents = new();
    readonly List<Element> _animationScratch = new();
    double _animationTime;
    double _animationTimeScale = 1.0;
    bool _animationTimePaused;
    bool _virtualAnimationClockActive;
    double _lastRealAnimationTime;
    double _virtualAnimationTime;
    double _pendingAnimationStepSeconds;
    IDisposable? _animationWake;
    double _animationWakeAt = double.PositiveInfinity;
    bool _hasRunningAnimations;
    // 本帧有到期的动画或过渡（AnimationTickPass 需要为它采样，或交给样式阶段）。记录仍在但已结束、
    // 或还在延迟阶段的动画不算：它们本帧不产生任何样式变化。
    bool _animationsDue;

    /// <summary>DevTools 渲染慢放：当前动画时间倍率（1.0 为原速，&lt;1.0 为慢放）。</summary>
    internal double AnimationTimeScale => _animationTimeScale;

    /// <summary>DevTools 渲染慢放：动画虚拟时钟是否暂停。</summary>
    internal bool AnimationTimePaused => _animationTimePaused;

    /// <summary>DevTools 渲染慢放：设置动画虚拟时钟倍率与暂停状态，平滑衔接当前时钟避免跳变。</summary>
    internal void SetAnimationTimePacing(double timeScale, bool paused)
    {
        double clamped = double.IsFinite(timeScale) ? Math.Clamp(timeScale, 0.01, 2.0) : 1.0;
        // 先以旧倍率结算已流逝时间；已有延迟唤醒的实际截止时间也要随倍率重算。
        _virtualAnimationTime = CurrentAnimationTime();
        if (!_virtualAnimationClockActive) _lastRealAnimationTime = _virtualAnimationTime;
        if (paused || clamped != _animationTimeScale) CancelAnimationWake();
        _animationTimeScale = clamped;
        _animationTimePaused = paused;
        if (paused || clamped != 1.0) _virtualAnimationClockActive = true;
    }

    internal double CurrentAnimationTime() => ResolveAnimationTime(_root?.Clock, consumeStep: false);

    /// <summary>暂停中单帧步进，在下一次帧采样时推进虚拟时间（秒）。</summary>
    internal void QueueAnimationStep(double stepSeconds) => _pendingAnimationStepSeconds += stepSeconds;

    double ResolveAnimationTime(UIClock? clock, bool consumeStep)
    {
        if (clock is null) return 0;
        double real = clock.Now.TotalSeconds;
        if (!_virtualAnimationClockActive)
            return real;

        double delta = Math.Max(0, real - _lastRealAnimationTime);
        _lastRealAnimationTime = real;
        if (!_animationTimePaused)
            _virtualAnimationTime += delta * _animationTimeScale;
        if (consumeStep && _pendingAnimationStepSeconds > 0)
        {
            _virtualAnimationTime += _pendingAnimationStepSeconds;
            _pendingAnimationStepSeconds = 0;
        }
        return _virtualAnimationTime;
    }

    /// <summary>CSS 动画引擎（过渡与 <c>@keyframes</c> 动画）。</summary>
    public CssAnimator Animator => _animator ??= new CssAnimator(_engine);

    /// <summary>有动画或过渡记录的元素数（含已结束但保持填充的动画）。</summary>
    public int AnimatedElementCount => _cssAnimations.Count;

    /// <summary>是否有需要在下一帧推进的动画或过渡（不含只在延迟阶段、由定时器唤醒的）。</summary>
    public bool HasRunningAnimations => _hasRunningAnimations;

    /// <summary>元素上的动画状态（测试与 DevTools 使用）；没有动画与过渡时为 null。</summary>
    public CssAnimationState? GetAnimationState(Element element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        return _cssAnimations.TryGetValue(element, out var e) ? e.State : null;
    }

    /// <summary>帧开始（样式阶段之前）：读取时钟，推进只有时间变化的 CSS 动画与内置 VSync MotionEngine 轨道。</summary>
    void BeginAnimationFrame(UIRoot root)
    {
        var clock = root.Clock;
        _animationTime = ResolveAnimationTime(clock, consumeStep: true);
        _animationsDue = false;
        root.TickMotion(_animationTime);
        if (!CssAnimationFeatures.IsEnabled) return;
        var animator = Animator;
        animator.Instant = clock is null;
        if (_cssAnimations.Count > 0) AnimationTickPass();
    }

    /// <summary>样式阶段为一个元素重算样式：级联，然后（有动画声明或状态时）叠加动画与过渡。</summary>
    ComputedStyle ResolveStyle(Element e, RenderBox box, ComputedStyle? parent, out AwAUI.Css.Cascade.StyleEngine.VariablePlan? plan)
    {
        var view = box.GetView(this);
        if (!CssAnimationFeatures.IsEnabled)
        {
            var style = _engine.Resolve(view, parent);
            plan = _engine.LastVariablePlan;
            return style;
        }
        var animator = Animator;
        var baseStyle = animator.ResolveBase(view, parent);
        plan = _engine.LastVariablePlan;
        AnimationEntry? entry = null;
        if (_cssAnimations.Count > 0) _cssAnimations.TryGetValue(e, out entry);
        if (entry is null && !CssAnimator.HasAnimationDeclarations(baseStyle)) return baseStyle;
        var state = entry?.State;
        _animationEventScratch.Clear();
        var result = animator.Animate(view, baseStyle, parent, PseudoElementKind.None, box.Style, IsParentRendered(e), ref state, _animationTime,
            _animationEventScratch);
        if (state is null)
        {
            if (entry is not null) _cssAnimations.Remove(e);
        }
        else if (entry is null) _cssAnimations[e] = new AnimationEntry(state) { WakeAt = _animationTime };
        else
        {
            entry.State = state;
            entry.WakeAt = _animationTime;
        }
        QueueAnimationEvents(e);
        return result;
    }

    /// <summary>祖先中没有 <c>display: none</c>（按祖先当前的样式，样式阶段自上而下，祖先已是本帧的结果）。</summary>
    static bool IsParentRendered(Element e)
    {
        for (var p = e.Parent; p is not null; p = p.Parent)
            if (p.Render?.Style is { Display: Css.Values.CssDisplay.None }) return false;
        return true;
    }

    void QueueAnimationEvents(Element e)
    {
        foreach (var ev in _animationEventScratch) _pendingAnimationEvents.Add(new KeyValuePair<Element, CssAnimationEvent>(e, ev));
        _animationEventScratch.Clear();
    }

    readonly List<(Element Element, RenderBox Box, ComputedStyle Old, ComputedStyle Next, AnimationEntry Entry, CssTransformList? Translation)> _ticked = new();

    // 祖先的采样可能触发整棵子树重新级联，因此和普通 tick 一样，第二遍再发布数值。
    readonly List<(RenderBox Box, CssAnimationValues Values)> _leafTicks = new();

    bool CanTickLeaf(Element e, RenderBox box, ComputedStyle style, CssAnimationState state) =>
        _incremental && ReuseRootDisplayListBuffer && !_buildLayerTree && ComputedStyleChanged is null
        && e is not GeneratedContentElement && e.Parent is not null && e.ChildCount == 0 && !e.HasVisualSlotOrOverride
        && box.HasBox && box.Layout is not null && box.TranslationSlot == 0 && box.Marker is null
        && !box.HasParentPerspective && !IsParentPreserve3D(box) && style.Perspective < 0
        && style.TransformStyle != CssTransformStyle.Preserve3d && !style.Transform.IsNone
        && style.Translate.IsNone && style.Rotate.IsNone && style.Scale.IsNone
        && style.Filter.IsNone && style.BackdropFilter.IsNone && style.ClipPath.Kind == CssClipPathKind.None
        && (state.Transitions.Count != 0 ? CssAnimator.CanCompositeTransition(state)
            : state.AnimationCount == 1 && state.Animations[0] is
                { Composite: CssCompositeOperation.Replace, Keyframes: { CanSampleValues: true, IsFastComposited: false } })
        && CanFoldLeaf(box, style);

    /// <summary>
    /// 只有时间前进的元素：从缓存的基础样式重新采样，按与样式阶段相同的规则把差异转成脏标记。本帧本来就要重算样式的元素跳过（由样式阶段处理）；
    /// 继承属性或 <c>display</c> 变化时改为标记重算样式（子元素与文本节点需要继承新值）。
    /// <para>
    /// 分两步：先采样全部元素并决定哪些改走完整的样式重算，再应用其余的结果 —— 祖先本帧要重算样式时后代也走完整路径，
    /// 使同一帧里祖先与后代的变化按样式阶段的顺序进入绘制（损伤按祖先的旧墨迹计算）。
    /// </para>
    /// </summary>
    void AnimationTickPass()
    {
        var animator = Animator;
        _animationScratch.Clear();
        _ticked.Clear();
        _leafTicks.Clear();
        foreach (var kv in _cssAnimations) _animationScratch.Add(kv.Key);
        foreach (var e in _animationScratch)
        {
            if (!_cssAnimations.TryGetValue(e, out var entry)) continue;
            if (!e.IsAttached || !ReferenceEquals(e.Root, _root))
            {
                animator.Cancel(entry.State, _animationTime, null);
                _cssAnimations.Remove(e);
                continue;
            }
            if (entry.WakeAt > _animationTime) continue;
            _animationsDue = true;
            if (_fullRestyle) continue;
            if (e.Render is not { TranslationBasis: { } basis } box) continue;
            if (AncestorOrSelfNeedsRestyle(e) || !IsParentRendered(e))
            {
                // 由样式阶段按本帧的祖先样式采样或取消，避免先派发基于旧样式的事件。伪元素不在子树里，
                // 不能靠自身的脏标记进入样式阶段；原始元素标脏时 UpdatePseudoElements 会重新采样它。
                if (e is not GeneratedContentElement) e.MarkDirty(ElementDirtyFlags.Style);
                continue;
            }
            _animationEventScratch.Clear();
            CssTransformList? translation = null;
            bool defer = box.TranslationSlot != 0 && box.TranslationSerial == _visualPaintSerial
                && _incremental && ReuseRootDisplayListBuffer && !_buildLayerTree && ComputedStyleChanged is null
                && e is not GeneratedContentElement && e.Parent is not null && IsTranslationLeaf(box);
            ComputedStyle? sample;
            if (!defer && CanTickLeaf(e, box, basis, entry.State))
            {
                var values = animator.TickValues(entry.State, _animationTime, _animationEventScratch);
                if (!entry.State.IsEmpty && values.HasAffineTransform && values.Opacity is > 0f and <= 1f)
                {
                    QueueAnimationEvents(e);
                    _leafTicks.Add((box, values));
                    continue;
                }
                // 已采样并生成事件，退出数值路径时不可再 Tick 一次。
                sample = entry.State.CurrentStyle;
            }
            else sample = defer ? animator.TickTranslation(entry.State, _animationTime, _animationEventScratch, out translation)
                : animator.Tick(entry.State, _animationTime, _animationEventScratch);
            QueueAnimationEvents(e is GeneratedContentElement generated ? generated.Originating : e);
            if (translation is not null)
            {
                if (!(box.PendingTranslation ?? basis.Transform).Equals(translation))
                    _ticked.Add((e, box, basis, basis, entry, translation));
                continue;
            }
            var old = box.MaterializeLeaf()!;
            var next = sample!;
            if (ReferenceEquals(next, old))
            {
                if (entry.State.IsEmpty) _cssAnimations.Remove(e);
                continue;
            }
            if (e is GeneratedContentElement)
            {
                // 生成的内容没有子元素，样式差异由伪元素路径直接转成原始元素上的布局 / 绘制失效。
                _ticked.Add((e, box, old, next, entry, null));
                continue;
            }
            if (InheritedChanged(old, next) || next.Display != old.Display || DecorationChanged(old, next))
            {
                e.MarkDirty(ElementDirtyFlags.Style);
                continue;
            }
            _ticked.Add((e, box, old, next, entry, null));
        }
        foreach (var (box, values) in _leafTicks)
        {
            if (AncestorOrSelfNeedsRestyle(box.Element)) box.Element.MarkDirty(ElementDirtyFlags.Style);
            else box.ApplyLeafValues(values);
        }
        _leafTicks.Clear();
        foreach (var (e, box, old, next, entry, translation) in _ticked)
        {
            if (AncestorOrSelfNeedsRestyle(e))
            {
                // 样式阶段会以同样的时间重新计算它（事件已在上面产生，不会重复）
                if (e is not GeneratedContentElement) e.MarkDirty(ElementDirtyFlags.Style);
                continue;
            }
            if (translation is not null)
            {
                QueueCompositeChange(e, box);
                box.DeferTranslation(translation);
                if (entry.State.IsEmpty) _cssAnimations.Remove(e);
                continue;
            }
            if (e is GeneratedContentElement generated)
            {
                ApplyGeneratedStyle(generated, old, next);
                if (entry.State.IsEmpty) _cssAnimations.Remove(e);
                continue;
            }
            box.Style = next;
            if (next.Display != CssDisplay.None) box.HiddenSettled = false;
            ComputedStyleChanged?.Invoke(e);
            var diff = ComputedStyle.Diff(old, next);
            ApplyStyleDifference(e, box, diff, old, next);
            if (AffectsLayering(old, next)) LayeringChanged();
            // 仅时间推进且非继承/布局/结构属性不变、且元素当前没有已挂载伪元素时，跳过 ::before / ::after 等伪元素重算。
            if (NeedsPseudoUpdateOnAnimationTick(e, box, old, next, diff))
                UpdatePseudoElements(e, box);
            if (entry.State.IsEmpty) _cssAnimations.Remove(e);
        }
        _ticked.Clear();
        animator.ClearFrameCaches();
    }

    internal bool NeedsPseudoUpdateOnAnimationTick(Element e, RenderBox box, ComputedStyle old, ComputedStyle next, Css.Values.StyleDifference diff)
    {
        if (box.Before is not null || box.After is not null || box.Marker is not null) return true;
        if (e is InputElement || _inlinePseudo.Count > 0) return true;
        if ((diff & (Css.Values.StyleDifference.Layout | Css.Values.StyleDifference.Structure | Css.Values.StyleDifference.CustomProperties)) != 0) return true;
        if (old.ContainerType != next.ContainerType) return true;
        if (old.OverflowX != next.OverflowX || old.OverflowY != next.OverflowY
            || old.ScrollbarGutter != next.ScrollbarGutter || old.ScrollbarWidth != next.ScrollbarWidth) return true;
        if (!ReferenceEquals(old.Content, next.Content)) return true;
        return false;
    }

    static bool AncestorOrSelfNeedsRestyle(Element e)
    {
        for (Element? x = e; x is not null; x = x.Parent)
        {
            if ((x.DirtyFlags & ElementDirtyFlags.Style) != 0) return true;
            if (x.Render is { } b && (b.RestyleSubtree || b.RestyleChildren)) return true;
        }
        return false;
    }

    /// <summary>帧末（绘制之后）：派发事件，并为下一次需要采样的时刻请求帧或安排定时器。</summary>
    void EndAnimationFrame(UIRoot root)
    {
        if (!CssAnimationFeatures.IsEnabled) return;
        if (_pendingAnimationEvents.Count > 0) DispatchAnimationEvents(root);
        _hasRunningAnimations = false;
        if (_cssAnimations.Count == 0)
        {
            CancelAnimationWake();
            return;
        }
        var animator = Animator;
        double next = double.PositiveInfinity;
        _animationScratch.Clear();
        foreach (var kv in _cssAnimations)
        {
            var e = kv.Key;
            if (!e.IsAttached || !ReferenceEquals(e.Root, root))
            {
                _animationScratch.Add(e);
                continue;
            }
            var entry = kv.Value;
            entry.WakeAt = animator.NextUpdateTime(entry.State, _animationTime);
            if (entry.WakeAt <= _animationTime) _hasRunningAnimations = true;
            else if (entry.WakeAt < next) next = entry.WakeAt;
        }
        foreach (var e in _animationScratch)
        {
            if (_cssAnimations.TryGetValue(e, out var entry)) animator.Cancel(entry.State, _animationTime, null);
            _cssAnimations.Remove(e);
        }
        if (double.IsPositiveInfinity(next) || root.Clock is not { } clock || _animationTimePaused)
        {
            CancelAnimationWake();
            return;
        }
        if (_animationWake is not null && _animationWakeAt == next) return;
        CancelAnimationWake();
        _animationWakeAt = next;
        double currentVirtual = ResolveAnimationTime(clock, consumeStep: false);
        double virtualDelay = Math.Max(0, next - currentVirtual);
        double realDelay = virtualDelay / _animationTimeScale;
        _animationWake = clock.Schedule(TimeSpan.FromSeconds(realDelay), OnAnimationWake);
    }

    void CancelAnimationWake()
    {
        _animationWake?.Dispose();
        _animationWake = null;
        _animationWakeAt = double.PositiveInfinity;
    }

    /// <summary>延迟阶段结束：请求一帧以采样到期的动画，是否重绘由采样后的样式差异决定。</summary>
    void OnAnimationWake()
    {
        _animationWake = null;
        _animationWakeAt = double.PositiveInfinity;
        if (_root is not { Clock: { } clock } root || _animationTimePaused) return;
        double now = ResolveAnimationTime(clock, consumeStep: false);
        foreach (var kv in _cssAnimations)
        {
            if (kv.Value.WakeAt > now || !ReferenceEquals(kv.Key.Root, root)) continue;
            _hasRunningAnimations = true;
            root.OnElementDirty();
            break;
        }
    }

    void DispatchAnimationEvents(UIRoot root)
    {
        // 只派发进入时已有的事件，回调追加的留到下一帧。按各自派发时的冒泡路径判断监听器。
        int count = _pendingAnimationEvents.Count;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var kv = _pendingAnimationEvents[i];
                var e = kv.Key;
                if (!e.IsAttached || !ReferenceEquals(e.Root, root)) continue;
                var ev = kv.Value;
                var (kind, name) = ev.Type switch
                {
                    CssAnimationEventType.AnimationStart => (EventKind.AnimationStart, "animationstart"),
                    CssAnimationEventType.AnimationIteration => (EventKind.AnimationIteration, "animationiteration"),
                    CssAnimationEventType.AnimationEnd => (EventKind.AnimationEnd, "animationend"),
                    CssAnimationEventType.AnimationCancel => (EventKind.AnimationCancel, "animationcancel"),
                    CssAnimationEventType.TransitionRun => (EventKind.TransitionRun, "transitionrun"),
                    CssAnimationEventType.TransitionStart => (EventKind.TransitionStart, "transitionstart"),
                    CssAnimationEventType.TransitionEnd => (EventKind.TransitionEnd, "transitionend"),
                    CssAnimationEventType.TransitionCancel => (EventKind.TransitionCancel, "transitioncancel"),
                    _ => throw new ArgumentOutOfRangeException(),
                };
                if (!InputManager.HasHandlerOnPath(e, kind)) continue;
                string pseudo = ev.PseudoElement == PseudoElementKind.None ? string.Empty : "::" + ev.PseudoElement.ToString().ToLowerInvariant();
                if (ev.IsAnimationEvent)
                    root.Input.Dispatch(e, new AnimationEvent(name, ev.Name, ev.ElapsedTime, pseudo), kind, null);
                else
                    root.Input.Dispatch(e, new TransitionEvent(name, ev.Name, ev.ElapsedTime, pseudo), kind, null);
            }
        }
        finally { _pendingAnimationEvents.RemoveRange(0, count); }
    }
}
