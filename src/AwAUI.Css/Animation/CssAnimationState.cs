using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Css.Selectors;
using AwAUI.Css.Values;

namespace AwAUI.Css.Animation;

/// <summary>动画与过渡事件的种类（CSS Animations 1 §4.2、CSS Transitions 1 §6 / 2 §4）。</summary>
public enum CssAnimationEventType : byte
{
    AnimationStart,
    AnimationIteration,
    AnimationEnd,
    AnimationCancel,
    TransitionRun,
    TransitionStart,
    TransitionEnd,
    TransitionCancel,
}

/// <summary>动画引擎产生的事件：由宿主（AwAUI.UI）派发给元素。</summary>
public readonly struct CssAnimationEvent
{
    public CssAnimationEvent(CssAnimationEventType type, string name, double elapsedTime, PseudoElementKind pseudoElement)
    {
        Type = type;
        Name = name;
        ElapsedTime = elapsedTime;
        PseudoElement = pseudoElement;
    }

    public CssAnimationEventType Type { get; }

    /// <summary>动画事件为 <c>animation-name</c>；过渡事件为属性名（如 <c>opacity</c>、<c>--x</c>）。</summary>
    public string Name { get; }

    /// <summary>事件对应的动画时间（秒，不含延迟，CSS Animations 1 §4.2 / CSS Transitions 1 §6.1 的 <c>elapsedTime</c>）。</summary>
    public double ElapsedTime { get; }

    public PseudoElementKind PseudoElement { get; }

    /// <summary>是否为动画（而不是过渡）事件。</summary>
    public bool IsAnimationEvent => Type <= CssAnimationEventType.AnimationCancel;

    public override string ToString() => Type + "(" + Name + ", " + ElapsedTime.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "s)";
}

/// <summary>A pending CSS animation or transition. Equality identifies the same runtime instance across style updates.</summary>
public readonly struct CssPendingMotion : IEquatable<CssPendingMotion>
{
    readonly object _identity;

    internal CssPendingMotion(object identity, double endTime)
    {
        _identity = identity;
        EndTime = endTime;
    }

    /// <summary>Expected end time in seconds on the animation clock, including delay and iterations.</summary>
    public double EndTime { get; }

    public bool Equals(CssPendingMotion other) => ReferenceEquals(_identity, other._identity);

    public override bool Equals(object? obj) => obj is CssPendingMotion other && Equals(other);

    public override int GetHashCode() => _identity?.GetHashCode() ?? 0;
}

/// <summary>动画或过渡所处的阶段（Web Animations §4.5.? 的 before / active / after；Idle 表示尚未报告过事件）。</summary>
internal enum AnimationPhase : byte { Idle, Before, Active, After }

// 长属性 ID 连续且范围由清单确定。直接内嵌位集，空动画状态也不需要分配哈希表。
internal struct LonghandSet
{
    const int WordCount = (CssProperties.LonghandCount + 63) / 64;
    [InlineArray(WordCount)]
    struct Words { ulong _first; }

    Words _words;
    public int Count { get; private set; }

    public void Clear() => this = default;

    public readonly bool Contains(CssPropertyId id) => (_words[(int)id >> 6] & (1UL << (int)id)) != 0;

    public bool Add(CssPropertyId id)
    {
        ref ulong word = ref _words[(int)id >> 6];
        ulong bit = 1UL << (int)id;
        if ((word & bit) != 0) return false;
        word |= bit;
        Count++;
        return true;
    }

    public readonly List<CssPropertyId> ToSortedList()
    {
        List<CssPropertyId> ids = [with(capacity: Count)];
        for (int i = 0; i < WordCount; i++)
            for (ulong word = _words[i]; word != 0; word &= word - 1)
                ids.Add((CssPropertyId)((i << 6) + BitOperations.TrailingZeroCount(word)));
        return ids;
    }
}

/// <summary>
/// 一个元素（或伪元素）上的 CSS 动画与过渡状态，由 <see cref="CssAnimator"/> 维护。宿主按元素保存它，并在每次重算样式或时间前进时交回动画引擎。
/// 实例只能在 UI 线程上使用。
/// </summary>
public sealed class CssAnimationState
{
    // 重算时整批替换，单轨道同名更新只改元素。空状态和纯过渡不分配动画列表。
    internal RunningAnimation[] Animations = [];
    internal readonly List<RunningTransition> Transitions = new();
    internal LonghandSet AboveAnimation;
    internal LonghandSet AboveTransition;
    internal LonghandSet AnimatedProperties;

    /// <summary>不含动画的级联结果（最近一次重算样式）。</summary>
    internal ComputedStyle? Base;

    /// <summary>最近一次的最终样式（含动画与过渡）。</summary>
    ComputedStyle? _final;
    CssTransformList? _deferredTranslation;
    // 只有使用 TickValues 的元素才需要这块存储；不增加常规动画的值快照大小。
    sealed class PendingValues { public CssAnimationValues Sample; }
    PendingValues? _pending;

    internal void DeferValues(in CssAnimationValues sample)
    {
        (_pending ??= new PendingValues()).Sample = sample;
        _final = null;
        _deferredTranslation = null;
    }

    internal ComputedStyle? Final
    {
        get
        {
            if (_final is null && _pending is not null)
            {
                _final = _pending.Sample.ToComputedStyle();
                _pending.Sample = default;
            }
            if (_deferredTranslation is { } transform)
            {
                _final = _final!.WithAnimatedTransform(transform);
                _deferredTranslation = null;
            }
            return _final;
        }
        set
        {
            if (_final is null && _pending is not null) _pending.Sample = default;
            _final = value;
            _deferredTranslation = null;
        }
    }

    internal void DeferTranslation(ComputedStyle basis, CssTransformList transform)
    {
        Final = basis;
        _deferredTranslation = transform;
    }

    internal ComputedStyle? Parent;
    internal StyleElement? Element;
    internal PseudoElementKind Pseudo;
    // 更新过渡列表时一次分类，逐帧采样不再遍历两遍。
    internal byte TransitionMask;
    internal int KeyframesGeneration = -1;

    /// <summary>不含动画与过渡的级联结果（最近一次重算样式时）。</summary>
    public ComputedStyle? BaseStyle => Base;

    /// <summary>最近一次计算得到的最终样式。</summary>
    public ComputedStyle? CurrentStyle => Final;

    /// <summary>CSS 动画的个数（含已结束但仍在 <c>animation-name</c> 中的）。</summary>
    public int AnimationCount => Animations.Length;

    /// <summary>进行中（含延迟阶段）的过渡个数。</summary>
    public int TransitionCount => Transitions.Count;

    /// <summary>正在过渡的属性名。</summary>
    public IEnumerable<string> TransitioningProperties
    {
        get
        {
            foreach (var t in Transitions) yield return t.Name;
        }
    }

    /// <summary>Finite motion that is active or delayed. Paused and finished animations are excluded.</summary>
    public IEnumerable<CssPendingMotion> PendingFiniteMotion
    {
        get
        {
            foreach (var a in Animations)
            {
                if (a.LastPhase is not (AnimationPhase.Before or AnimationPhase.Active) || !double.IsNaN(a.HoldTime)
                    || double.IsInfinity(a.Iterations)) continue;
                double end = a.StartTime + Math.Max(0, a.Delay + a.Duration * a.Iterations);
                if (end < double.PositiveInfinity) yield return new CssPendingMotion(a, end);
            }
            foreach (var t in Transitions)
            {
                double end = t.StartTime + t.Delay + t.Duration;
                if (end < double.PositiveInfinity) yield return new CssPendingMotion(t, end);
            }
        }
    }

    /// <summary>没有任何动画与过渡记录（宿主可以丢弃本状态）。</summary>
    public bool IsEmpty => AnimationCount == 0 && Transitions.Count == 0;
}

/// <summary>一个 CSS 动画（<c>animation-name</c> 中的一项）。</summary>
internal sealed class RunningAnimation
{
    public RunningAnimation(string name, double startTime)
    {
        Name = name;
        StartTime = startTime;
    }

    public string Name { get; }
    public CssKeyframes? Keyframes;
    public double StartTime;

    /// <summary>暂停时保持的本地时间；运行中为 NaN。</summary>
    public double HoldTime = double.NaN;

    public double Delay, Duration, Iterations = 1;
    public CssAnimationDirection Direction;
    public CssAnimationFillMode Fill;
    public CssEasingFunction Easing = CssEasingFunction.Ease;
    public CssCompositeOperation Composite;

    public AnimationPhase LastPhase;
    public double LastIteration;

    // 关键帧在元素上的计算值（按基础样式缓存）
    public ComputedStyle? CacheBase;
    public ComputedStyle?[]? FrameStyles;
}

/// <summary>一个进行中的过渡（CSS Transitions 1 §3）。</summary>
internal sealed class RunningTransition
{
    public RunningTransition(CssPropertyId id, string? custom)
    {
        Id = id;
        Custom = custom;
    }

    public CssPropertyId Id { get; }

    /// <summary>自定义属性名（已注册的带类型属性）；长属性为 null。</summary>
    public string? Custom { get; }

    public string Name => Custom ?? CssProperties.Get(Id).Name;

    public AnimatedValue Start, End, ReversingAdjustedStart;
    public double ShorteningFactor = 1;
    public double StartTime, Delay, Duration;
    public CssEasingFunction Easing = CssEasingFunction.Ease;

    /// <summary>按离散方式过渡（<c>transition-behavior: allow-discrete</c> 下的不可插值值）。</summary>
    public bool Discrete;

    /// <summary>过渡开始时元素的 <c>interpolate-size</c> 模式（CSS Values 5）。</summary>
    public CssInterpolateSize InterpolateSize;

    public AnimationPhase LastPhase;
    public byte ColorSlot; // 0: 常规插值；否则为动画引擎内的端点槽号 + 1
}
