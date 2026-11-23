using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using AwAUI.Graphics;

namespace AwAUI.Scene;

/// <summary>UI 各阶段的耗时（design/18）。单位毫秒；随帧带到渲染线程汇总。</summary>
public readonly struct FrameTimings
{
    public FrameTimings(
        double inputMs = 0,
        double animateMs = 0,
        double buildMs = 0,
        double styleMs = 0,
        double layoutMs = 0,
        double paintMs = 0,
        double commitMs = 0)
    {
        InputMs = inputMs;
        AnimateMs = animateMs;
        BuildMs = buildMs;
        StyleMs = styleMs;
        LayoutMs = layoutMs;
        PaintMs = paintMs;
        CommitMs = commitMs;
    }

    public double InputMs { get; }
    public double AnimateMs { get; }
    public double BuildMs { get; }
    public double StyleMs { get; }
    public double LayoutMs { get; }
    public double PaintMs { get; }
    public double CommitMs { get; }

    public double TotalMs => InputMs + AnimateMs + BuildMs + StyleMs + LayoutMs + PaintMs + CommitMs;
}

/// <summary>
/// 本帧新启动或取消的合成器动画（design/18）。第一版只携带交接所需的描述；动画求值仍由 UI 线程 / 后续的合成器实现。
/// </summary>
public sealed class CompositorAnimation
{
    public CompositorAnimation(LayerId layer, string property, uint generation = 0, bool cancel = false)
    {
        Layer = layer;
        Property = property ?? throw new ArgumentNullException(nameof(property));
        Generation = generation;
        Cancel = cancel;
    }

    public LayerId Layer { get; }

    /// <summary>属性名（如 <c>transform</c>、<c>opacity</c>、<c>scroll</c>）。</summary>
    public string Property { get; }

    /// <summary>UI 线程改写时的代数；合成器丢弃更旧的动画。</summary>
    public uint Generation { get; }

    /// <summary>true 表示取消该层上的动画。</summary>
    public bool Cancel { get; }
}

/// <summary>发给合成器的滚动命令（design/18：scrollTo、平滑滚动、吸附）。</summary>
public sealed class ScrollCommand
{
    public ScrollCommand(LayerId layer, Point target, uint generation = 0, bool smooth = false, bool snap = false)
    {
        Layer = layer;
        Target = target;
        Generation = generation;
        Smooth = smooth;
        Snap = snap;
    }

    public LayerId Layer { get; }

    /// <summary>目标滚动偏移（逻辑像素）。</summary>
    public Point Target { get; }

    /// <summary>UI 线程改写滚动时的代数；合成器看到更大的代数即放弃自己的值。</summary>
    public uint Generation { get; }

    /// <summary>是否平滑滚动。</summary>
    public bool Smooth { get; }

    /// <summary>是否吸附到最近的吸附点。</summary>
    public bool Snap { get; }
}

/// <summary>
/// 一次提交给渲染线程的场景帧（design/18）：不可变快照，包含根层、相对上一个已提交帧的损伤、动画与滚动命令以及 UI 阶段耗时。
/// 提交之后帧及其引用的 DisplayList 只读。
/// </summary>
public sealed class SceneFrame
{
    readonly ReadOnlyCollection<CompositorAnimation> _animations;
    readonly ReadOnlyCollection<ScrollCommand> _scrollCommands;

    public SceneFrame(
        long frameId,
        PixelSize viewportSize,
        double scale,
        LayerNode root,
        DamageRegion? damage = null,
        IReadOnlyList<CompositorAnimation>? animations = null,
        IReadOnlyList<ScrollCommand>? scrollCommands = null,
        FrameTimings uiTimings = default)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        if (!(scale > 0) || double.IsNaN(scale) || double.IsInfinity(scale))
            throw new ArgumentOutOfRangeException(nameof(scale), "Scale must be a positive finite number.");

        FrameId = frameId;
        ViewportSize = viewportSize;
        Scale = scale;
        Root = root;
        Damage = damage ?? new DamageRegion();
        UiTimings = uiTimings;

        _animations = Copy(animations);
        _scrollCommands = Copy(scrollCommands);
    }

    public long FrameId { get; }

    /// <summary>视口尺寸（设备像素）。</summary>
    public PixelSize ViewportSize { get; }

    /// <summary>设备像素 / 逻辑像素。</summary>
    public double Scale { get; }

    public LayerNode Root { get; }

    /// <summary>相对上一个已提交帧的受损区域。</summary>
    public DamageRegion Damage { get; }

    public IReadOnlyList<CompositorAnimation> Animations => _animations;

    public IReadOnlyList<ScrollCommand> ScrollCommands => _scrollCommands;

    /// <summary>各 UI 阶段耗时。</summary>
    public FrameTimings UiTimings { get; }

    /// <summary>把根层树压平成一份 DisplayList（参考实现 / 后端不支持层缓存时的回退路径）。</summary>
    public DisplayList Flatten() => SceneFlattener.Flatten(Root);

    static ReadOnlyCollection<T> Copy<T>(IReadOnlyList<T>? items) where T : class
    {
        if (items is null || items.Count == 0) return new ReadOnlyCollection<T>(Array.Empty<T>());
        var copy = new T[items.Count];
        for (int i = 0; i < copy.Length; i++) copy[i] = items[i];
        return new ReadOnlyCollection<T>(copy);
    }
}
