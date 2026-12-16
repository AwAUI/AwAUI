using System.Numerics;
using AwAUI.Css.Values;

namespace AwAUI.Css.Animation;

/// <summary>
/// 一次动画采样的不可变值。读取常用属性无需生成完整样式；其他属性可通过 <see cref="ToComputedStyle"/> 读取。
/// 后续 Tick 不会修改已返回的值。由 <see cref="CssAnimator.TickValues"/> 创建。
/// </summary>
public readonly struct CssAnimationValues
{
    readonly ComputedStyle _basis;
    readonly CssTransformList _from;
    readonly CssTransformList? _to;
    readonly double _progress;

    internal CssAnimationValues(ComputedStyle style)
        : this(style, style.Opacity, style.Width, style.Height, style.BackgroundColor, style.Transform, null, 0) { }

    internal CssAnimationValues(ComputedStyle basis, float opacity, SizeValue width, SizeValue height,
        CssColor backgroundColor, CssTransformList from, CssTransformList? to, double progress)
    {
        _basis = basis;
        Opacity = opacity;
        Width = width;
        Height = height;
        BackgroundColor = backgroundColor;
        _from = from;
        _to = to;
        _progress = progress;
    }

    // 直接绘制要求变换在整个采样区间都建立同一个二维层叠上下文。
    internal bool HasAffineTransform => !_from.IsNone && !TransformInterpolation.Is3D(_from)
        && (_to is null || (!_to.IsNone && !TransformInterpolation.Is3D(_to)));

    public float Opacity { get; }
    public SizeValue Width { get; }
    public SizeValue Height { get; }
    public CssColor BackgroundColor { get; }

    /// <summary>仅合成 transform 函数列表，与 CssTransformList.ToMatrix 相同，不含 transform-origin 及独立变换属性。</summary>
    public Matrix4x4 GetTransformMatrix(float referenceWidth, float referenceHeight) => _to is null
        ? _from.ToMatrix(referenceWidth, referenceHeight)
        : TransformInterpolation.InterpolateToMatrix(_from, _to, _progress, referenceWidth, referenceHeight);

    /// <summary>按需构造完整样式；需要多次读取时可使用 CssAnimationState.CurrentStyle 复用本帧快照。</summary>
    public ComputedStyle ToComputedStyle()
    {
        var transform = _to is null ? _from : TransformInterpolation.Interpolate(_from, _to, _progress);
        var basis = _basis;
        if (basis.Opacity == Opacity && basis.Width == Width && basis.Height == Height
            && basis.BackgroundColor.Equals(BackgroundColor) && basis.Transform.Equals(transform)) return basis;
        var b = new StyleBuilder();
        b.ResetGroupsFrom(basis);
        AnimationDispatch.SetAnimatedValue(b, CssPropertyId.Opacity, new AnimatedValue(Opacity));
        AnimationDispatch.SetAnimatedValue(b, CssPropertyId.Width, new AnimatedValue(Width));
        AnimationDispatch.SetAnimatedValue(b, CssPropertyId.Height, new AnimatedValue(Height));
        AnimationDispatch.SetAnimatedValue(b, CssPropertyId.BackgroundColor, new AnimatedValue(BackgroundColor));
        AnimationDispatch.SetAnimatedValue(b, CssPropertyId.Transform, AnimatedValue.FromClass(transform));
        b.CustomProperties = basis.CustomProperties;
        b.RootFontSize = basis.RootFontSize;
        b.RootLineHeight = basis.RootLineHeight;
        b.Flags = basis.Flags;
        return new ComputedStyle(b) { IsAnimatedSample = true };
    }
}
