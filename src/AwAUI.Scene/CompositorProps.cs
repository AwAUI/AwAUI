using System;
using System.Numerics;

namespace AwAUI.Scene;

/// <summary>
/// 可由合成器独立驱动的层属性（design/18）。值类型、不可变；UI 线程每次主动改写时递增 <see cref="Generation"/>，
/// 合成器看到更大的代数就放弃自己推算的值。
/// </summary>
public readonly struct CompositorProps : IEquatable<CompositorProps>
{
    public CompositorProps(Matrix3x2 transform, float opacity, Point scrollOffset, uint generation)
    {
        Transform = transform;
        Opacity = opacity;
        ScrollOffset = scrollOffset;
        Generation = generation;
    }

    /// <summary>层局部坐标到父层坐标的仿射变换（第一版软件合成器只支持轴对齐缩放 + 平移）。</summary>
    public Matrix3x2 Transform { get; }

    /// <summary>组不透明度。0 表示完全透明，1 表示不透明；合成器按 [0,1] 截断。</summary>
    public float Opacity { get; }

    /// <summary>滚动内容的位移（逻辑像素）。层内容与子层整体平移 <c>-ScrollOffset</c>；裁剪不受影响。</summary>
    public Point ScrollOffset { get; }

    /// <summary>UI 线程每主动改写一次递增；合成器回传的值带着它所基于的代数。</summary>
    public uint Generation { get; }

    /// <summary>恒等变换、不透明、无滚动、代数 0。</summary>
    public static CompositorProps Identity => new(Matrix3x2.Identity, 1f, Point.Zero, 0);

    public CompositorProps WithTransform(Matrix3x2 transform) => new(transform, Opacity, ScrollOffset, Generation);
    public CompositorProps WithOpacity(float opacity) => new(Transform, opacity, ScrollOffset, Generation);
    public CompositorProps WithScrollOffset(Point scrollOffset) => new(Transform, Opacity, scrollOffset, Generation);
    public CompositorProps WithGeneration(uint generation) => new(Transform, Opacity, ScrollOffset, generation);

    public static bool operator ==(CompositorProps a, CompositorProps b) => a.Equals(b);
    public static bool operator !=(CompositorProps a, CompositorProps b) => !a.Equals(b);

    public bool Equals(CompositorProps other) =>
        Transform == other.Transform && Opacity == other.Opacity &&
        ScrollOffset == other.ScrollOffset && Generation == other.Generation;

    public override bool Equals(object? obj) => obj is CompositorProps p && Equals(p);

    public override int GetHashCode() =>
        HashCodeCompat.Combine(Transform.GetHashCode(), Opacity.GetHashCode(),
            ScrollOffset.GetHashCode(), Generation.GetHashCode());

    public override string ToString() =>
        FormattableString.Invariant($"opacity={Opacity}, scroll=({ScrollOffset.X}, {ScrollOffset.Y}), gen={Generation}");
}
