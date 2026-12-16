using AwAUI.Css;
using AwAUI.Css.Animation;
using AwAUI.Css.Cascade;
using AwAUI.Css.Selectors;
using BenchmarkDotNet.Attributes;

namespace AwAUI.Performance;

/// <summary>
/// 真实 CssAnimator：多个元素同时跑关键帧动画 / 过渡，按 60fps 推进。
/// 覆盖 P0.1（关键帧帧样式缓存）、P0.2（过渡计划缓存）、P1.3（采样循环）。
/// </summary>
public class AnimationBenchmarks
{
    const string Css = """
        @keyframes pulse {
          from { opacity: 0.2; transform: translateX(0px) scale(1); background-color: red; width: 10px; }
          50%  { opacity: 0.6; transform: translateX(50px) scale(1.1); background-color: orange; width: 20px; }
          to   { opacity: 1;   transform: translateX(100px) scale(1.2); background-color: blue; width: 30px; }
        }
        .a { animation: pulse 1s linear infinite; color: black; }
        .t1 { transition: opacity 200ms, transform 200ms; }
        .t2 { transition: background-color 150ms, color 150ms, opacity 150ms; }
        .t3 { transition: all 300ms; }
        .on { opacity: 0.5; transform: translateY(10px); background-color: green; color: white; }
        """;

    const int Elements = 200;
    const double Frame = 1.0 / 60;

    StyleEngine _engine = null!;
    CssAnimator _animator = null!;
    BenchElement _root = null!;
    BenchElement[] _targets = null!;
    CssAnimationState?[] _states = null!;
    ComputedStyle?[] _styles = null!;
    ComputedStyle _parent = null!;
    readonly List<CssAnimationEvent> _events = new();
    double _now;
    bool _on;

    void Build(Func<int, string> classes)
    {
        _engine = new StyleEngine();
        _engine.AddStyleSheet(StyleSheet.Parse(Css));
        _animator = new CssAnimator(_engine);
        _root = new BenchElement("body");
        _targets = new BenchElement[Elements];
        for (int i = 0; i < Elements; i++) _root.Add(_targets[i] = new BenchElement("div", classes(i)));
        _states = new CssAnimationState?[Elements];
        _styles = new ComputedStyle?[Elements];
        _parent = _engine.Resolve(_root, null);
        _now = 0;
        ResolveAll();
    }

    void ResolveAll()
    {
        for (int i = 0; i < Elements; i++)
            _styles[i] = _animator.Resolve(_targets[i], _parent, PseudoElementKind.None, _styles[i], true, ref _states[i], _now, _events);
        _events.Clear();
    }

#if AWAUI_ANIMATION_VALUES
    readonly CssAnimationValues[] _samples = new CssAnimationValues[Elements];

    [GlobalSetup(Targets = new[] { nameof(KeyframeValues), nameof(KeyframeValuesStaggered) })]
    public void SetupValues() => Build(_ => "a");

    [Benchmark] public double KeyframeValues() => AdvanceValues(0);
    [Benchmark] public double KeyframeValuesStaggered() => AdvanceValues(0.001);

    double AdvanceValues(double phaseStep)
    {
        _now += Frame;
        double checksum = 0;
        for (int i = 0; i < Elements; i++)
        {
            var sample = _animator.TickValues(_states[i]!, _now + i * phaseStep, _events);
            _samples[i] = sample;
            var matrix = sample.GetTransformMatrix(202, 129);
            checksum += sample.Opacity + sample.Width.Value.Length + sample.BackgroundColor.Value.R + matrix.M41 + matrix.M11;
        }
        _events.Clear();
        _animator.ClearFrameCaches();
        return checksum;
    }
#endif

    [GlobalSetup(Targets = new[] { nameof(KeyframeTick), nameof(KeyframeRecalc) })]
    public void SetupKeyframes() => Build(_ => "a");

    [GlobalSetup(Target = nameof(TransitionToggle))]
    public void SetupTransitions() => Build(i => "t" + (i % 3 + 1));

    /// <summary>纯时间推进：200 个关键帧动画各推进一帧（宿主的常规动画帧）。</summary>
    [Benchmark]
    public void KeyframeTick()
    {
        _now += Frame;
        for (int i = 0; i < Elements; i++)
            if (_states[i] is { } s) _styles[i] = _animator.Tick(s, _now, _events);
        _events.Clear();
    }

    /// <summary>动画进行中每帧整体重算样式（例如父级样式变化导致的级联重算）。</summary>
    [Benchmark]
    public void KeyframeRecalc()
    {
        _now += Frame;
        ResolveAll();
    }

    /// <summary>200 个元素切换 class，触发三种 transition-property 组合的过渡，再推进 5 帧。</summary>
    [Benchmark]
    public void TransitionToggle()
    {
        _on = !_on;
        for (int i = 0; i < Elements; i++) _targets[i].SetClasses("t" + (i % 3 + 1) + (_on ? " on" : ""));
        _now += Frame;
        ResolveAll();
        for (int f = 0; f < 5; f++)
        {
            _now += Frame;
            for (int i = 0; i < Elements; i++)
                if (_states[i] is { } s) _styles[i] = _animator.Tick(s, _now, _events);
        }
        _events.Clear();
    }
}

/// <summary>最小的 <see cref="StyleElement"/> 实现。</summary>
sealed class BenchElement : StyleElement
{
    readonly List<string> _classes = new();
    readonly List<BenchElement> _children = new();
    BenchElement? _parent;
    int _index;

    public BenchElement(string tag, string? classes = null)
    {
        Tag = tag;
        if (classes is not null) SetClasses(classes);
    }

    public void SetClasses(string classes)
    {
        _classes.Clear();
        _classes.AddRange(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public BenchElement Add(BenchElement child)
    {
        child._parent = this;
        child._index = _children.Count;
        _children.Add(child);
        return this;
    }

    public override string Tag { get; }
    public override string? Id => null;
    public override IReadOnlyList<string> Classes => _classes;
    public override string? GetAttribute(string name) => null;
    public override StyleElement? Parent => _parent;
    public override StyleElement? PreviousSibling => _parent is { } p && _index > 0 ? p._children[_index - 1] : null;
    public override StyleElement? NextSibling => _parent is { } p && _index + 1 < p._children.Count ? p._children[_index + 1] : null;
    public override PseudoStates States => default;
    public override bool IsEmpty => _children.Count == 0;
    public override StyleElement? FirstChild => _children.Count > 0 ? _children[0] : null;
}
