using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics;

namespace AwAUI.UI;

/// <summary>
/// 命中测试的坐标空间：每个带变换或 <c>clip-path</c> 的层叠上下文一个。表项的形状与裁剪位于所属空间（该元素未变换的布局坐标）；
/// 空间记录从父空间到本空间的逆变换（2D 仿射或 3D 透视单应性逆矩阵）、进入本空间之前（父空间中）累积的裁剪，以及本空间中的裁剪路径。
/// 一次命中测试中每个空间只把点变换一次（按查询序号缓存）。
/// </summary>
internal sealed class HitSpace
{
    sealed class Data3D
    {
        public Matrix4x4 Transform3D;
        public Matrix4x4 Inverse3D;
    }

    Data3D? _data3D;

    public HitSpace(HitSpace? parent, in Matrix3x2 inverse, bool hasInverse, Rect parentClip, in RoundRect parentClipShape, VectorPath? clipPath)
    {
        Parent = parent;
        Inverse = inverse;
        HasInverse = hasInverse;
        ParentClip = parentClip;
        ParentClipShape = parentClipShape;
        ClipPath = clipPath;
        Context3DId = parent?.Context3DId ?? 0;
    }

    public HitSpace(HitSpace? parent, in Matrix4x4 transform3D, in Matrix4x4 inverse3D, int context3DId,
        Rect parentClip, in RoundRect parentClipShape, VectorPath? clipPath)
    {
        _data3D = new Data3D { Transform3D = transform3D, Inverse3D = inverse3D };
        Parent = parent;
        Inverse = Matrix3x2.Identity;
        HasInverse = false;
        Context3DId = context3DId != 0 ? context3DId : (parent?.Context3DId ?? 0);
        ParentClip = parentClip;
        ParentClipShape = parentClipShape;
        ClipPath = clipPath;
    }

    internal void Reset2D(HitSpace? parent, in Matrix3x2 inverse, bool hasInverse, Rect parentClip, in RoundRect parentClipShape, VectorPath? clipPath)
    {
        _data3D = null;
        Parent = parent;
        Inverse = inverse;
        HasInverse = hasInverse;
        Context3DId = parent?.Context3DId ?? 0;
        ParentClip = parentClip;
        ParentClipShape = parentClipShape;
        ClipPath = clipPath;
        QueryId = 0;
        LocalPoint = default;
        Inside = false;
        HitZ = 0f;
    }

    internal void Reset3D(HitSpace? parent, in Matrix4x4 transform3D, in Matrix4x4 inverse3D, int context3DId,
        Rect parentClip, in RoundRect parentClipShape, VectorPath? clipPath)
    {
        var d = _data3D ??= new Data3D();
        d.Transform3D = transform3D;
        d.Inverse3D = inverse3D;
        Parent = parent;
        Inverse = Matrix3x2.Identity;
        HasInverse = false;
        Context3DId = context3DId != 0 ? context3DId : (parent?.Context3DId ?? 0);
        ParentClip = parentClip;
        ParentClipShape = parentClipShape;
        ClipPath = clipPath;
        QueryId = 0;
        LocalPoint = default;
        Inside = false;
        HitZ = 0f;
    }

    internal void UpdateInverse2D(in Matrix3x2 inverse, bool hasInverse)
    {
        Inverse = inverse;
        HasInverse = hasInverse;
        QueryId = 0;
    }

    public HitSpace? Parent { get; private set; }

    /// <summary>父空间 → 本空间（2D 仿射快速路径）。</summary>
    public Matrix3x2 Inverse { get; private set; }
    public bool HasInverse { get; private set; }

    /// <summary>本空间 → 父空间（3D 透视正变换，用于计算射线交点深度 zHit 与近平面检验）。</summary>
    public Matrix4x4? Transform3D => _data3D is { } d ? d.Transform3D : null;

    /// <summary>父空间 → 本空间 z = 0 局部平面的 3×3 逆单应性矩阵（存于 M11/M12/M14、M21/M22/M24、M41/M42/M44）。</summary>
    public Matrix4x4? Inverse3D => _data3D is { } d ? d.Inverse3D : null;

    internal ref readonly Matrix4x4 Transform3DRef => ref _data3D!.Transform3D;
    internal ref readonly Matrix4x4 Inverse3DRef => ref _data3D!.Inverse3D;

    public bool HasInverse3D => _data3D is not null;

    /// <summary>所属 <c>preserve-3d</c> 3D 渲染上下文的帧内编号（0 表示非 preserve-3d 平面）；同一编号内的命中按最近深度裁决。</summary>
    public int Context3DId { get; private set; }

    /// <summary>进入本空间之前（父空间中）全部祖先裁剪的轴对齐交集与最内层的圆角裁剪。</summary>
    public Rect ParentClip { get; private set; }
    public RoundRect ParentClipShape { get; private set; }

    /// <summary>本空间中的 <c>clip-path</c>（没有时为 null）。</summary>
    public VectorPath? ClipPath { get; private set; }

    // 每次查询的缓存
    internal long QueryId;
    internal Point LocalPoint;
    internal bool Inside;
    internal float HitZ;
}

public sealed partial class RenderPipeline
{
    /// <summary>
    /// 曾经出现过几何效果（变换、滤镜）：之后损伤矩形与几何查询要沿祖先链映射到根空间。没有任何效果的界面不付出这部分代价。
    /// </summary>
    bool _effectsSeen;

    /// <summary>当前录制所在的命中空间（null 为根空间）。</summary>
    HitSpace? _hitSpace;

    /// <summary>当前所在的变换上下文层数：大于 0 时录制单元按绝对坐标录制（见 <see cref="PaintUnit"/>）。</summary>
    int _transformDepth;

    long _hitQuery;

    /// <summary>沿祖先链映射损伤 / 几何时的步数上限；超出时整帧重画（极深的树）。</summary>
    const int MaxMapSteps = 100_000;

    /// <summary>
    /// 最近一轮绘制中的背景滤镜：元素、元素空间中的读取范围（形状外扩滤镜范围）及其根空间映射。用于把损伤扩大到整个读取范围。
    /// </summary>
    readonly List<(Element Element, Rect Read, Rect Root)> _backdrops = new();

    void AddBackdrop(Element e, Rect read) => _backdrops.Add((e, read, MapDamageToRoot(e, read)));

    /// <summary>纯合成帧没有重新绘制：背景滤镜可能随自身或祖先的槽移动了，按当前位置重新映射读取范围。</summary>
    void RemapBackdrops()
    {
        for (int i = 0; i < _backdrops.Count; i++)
        {
            var (e, read, _) = _backdrops[i];
            _backdrops[i] = (e, read, MapDamageToRoot(e, read));
        }
    }

    // ------------------------------------------------------------ 样式判定

    // 从根向下遍历时，此盒或其后代是否可能需要非恒等的窗口变换。
    internal static bool MayTransformBounds(Element e) =>
        e.HasVisualOverride || e.Render?.Style is { } style && (style.Perspective >= 0 || HasTransformStyle(style));

    /// <summary>元素的变换属性（transform / translate / rotate / scale）是否不为 none。</summary>
    static bool HasTransformStyle(ComputedStyle s) => !s.Transform.IsNone || !s.Translate.IsNone || !s.Rotate.IsNone || !s.Scale.IsNone;

    /// <summary>
    /// 除 z-index、opacity、fixed / sticky 之外建立层叠上下文的属性（CSS 2.1 附录 E 之后各规范的补充）：变换、perspective、
    /// transform-style: preserve-3d、filter、backdrop-filter、clip-path、mix-blend-mode、isolation: isolate、contain: layout / paint，
    /// 以及 will-change 中提到其中任何一个。
    /// </summary>
    internal static bool CreatesEffectContext(ComputedStyle s) =>
        HasTransformStyle(s) || s.Perspective >= 0 || s.TransformStyle == CssTransformStyle.Preserve3d
        || !s.Filter.IsNone || !s.BackdropFilter.IsNone || s.ClipPath.Kind != CssClipPathKind.None
        || s.MixBlendMode != CssBlendMode.Normal || s.Isolation == CssIsolation.Isolate || !s.MaskImage.IsNone
        || (s.Contain & (CssContain.Layout | CssContain.Paint)) != 0 || WillChangeCreatesContext(s.WillChange);

    static bool WillChangeCreatesContext(CssList<string> list)
    {
        for (int i = 0; i < list.Count; i++)
        {
            switch (list[i])
            {
                case "transform": case "translate": case "rotate": case "scale": case "perspective": case "opacity":
                case "filter": case "backdrop-filter": case "clip-path": case "mix-blend-mode": case "isolation": case "mask": case "mask-image":
                    return true;
            }
        }
        return false;
    }

    /// <summary>元素的几何效果（变换、perspective、preserve-3d、clip-path、filter）是否把它变成一个独立的裁剪作用域：这样的上下文不按「逃逸」处理（见 <see cref="ComputeClipEscapes"/>）。</summary>
    static bool HasGeometryEffects(ComputedStyle s) =>
        HasTransformStyle(s) || s.Perspective >= 0 || s.TransformStyle == CssTransformStyle.Preserve3d
        || s.ClipPath.Kind != CssClipPathKind.None || !s.Filter.IsNone || !s.BackdropFilter.IsNone;

    /// <summary>
    /// CSS Transforms 2 §5：以下分组 / 隔离属性会强制把 <c>transform-style: preserve-3d</c> 的实际使用值扁平化为 <c>flat</c>。
    /// </summary>
    internal static bool FlattensPreserve3D(ComputedStyle s) =>
        ClipsOverflow(s)
        || s.Opacity < 1f
        || !s.Filter.IsNone
        || !s.BackdropFilter.IsNone
        || s.ClipPath.Kind != CssClipPathKind.None
        || s.MixBlendMode != CssBlendMode.Normal
        || s.Isolation == CssIsolation.Isolate
        || !s.MaskImage.IsNone
        || (s.Contain & CssContain.Paint) != 0;

    /// <summary>元素实际是否建立或延续 3D 渲染上下文（<c>transform-style: preserve-3d</c> 且无强制扁平化属性）。</summary>
    internal static bool UsedPreserve3D(RenderBox b) =>
        b.HasBox && b.Kind == BoxKind.Container && b.TranslationBasis is { } s
        && s.Display != CssDisplay.Contents
        && s.TransformStyle == CssTransformStyle.Preserve3d
        && !FlattensPreserve3D(s);

    static bool IsParentPreserve3D(RenderBox b) =>
        b.Element.Parent?.Render is { } pb && UsedPreserve3D(pb);

    /// <summary>元素是否为一个 3D 渲染上下文的根节点（自身实际为 preserve-3d 且父元素不是）。</summary>
    internal static bool Is3DContextRoot(RenderBox b) =>
        UsedPreserve3D(b) && !IsParentPreserve3D(b);

    static bool TryGetParentPerspectiveStyle(RenderBox b, out ComputedStyle? parentStyle, out Rect parentBorder)
    {
        var pb = b.Element.Parent?.Render;
        if (pb is { HasBox: true, Style: { Perspective: >= 0 } ps } && pb.Kind != BoxKind.Inline && ps.Display != CssDisplay.Contents)
        {
            parentStyle = ps;
            parentBorder = pb.Border;
            return true;
        }
        parentStyle = null;
        parentBorder = default;
        return false;
    }

    internal static BlendMode ToBlendMode(CssBlendMode m) => m switch
    {
        CssBlendMode.Multiply => BlendMode.Multiply,
        CssBlendMode.Screen => BlendMode.Screen,
        CssBlendMode.Overlay => BlendMode.Overlay,
        CssBlendMode.Darken => BlendMode.Darken,
        CssBlendMode.Lighten => BlendMode.Lighten,
        CssBlendMode.ColorDodge => BlendMode.ColorDodge,
        CssBlendMode.ColorBurn => BlendMode.ColorBurn,
        CssBlendMode.HardLight => BlendMode.HardLight,
        CssBlendMode.SoftLight => BlendMode.SoftLight,
        CssBlendMode.Difference => BlendMode.Difference,
        CssBlendMode.Exclusion => BlendMode.Exclusion,
        CssBlendMode.Hue => BlendMode.Hue,
        CssBlendMode.Saturation => BlendMode.Saturation,
        CssBlendMode.Color => BlendMode.Color,
        CssBlendMode.Luminosity => BlendMode.Luminosity,
        CssBlendMode.PlusLighter => BlendMode.Plus,
        _ => BlendMode.SrcOver,
    };

    // ------------------------------------------------------------ 效果缓存

    /// <summary>
    /// 按当前计算样式与几何（重新）计算盒的效果缓存（<see cref="RenderBox.Transform"/>、<see cref="RenderBox.Transform3D"/>、
    /// <see cref="RenderBox.Filter"/> 等）。样式与几何都没变时直接返回。
    /// </summary>
    internal void EnsureEffects(RenderBox b)
    {
        var s = b.Kind == BoxKind.AnonymousText ? null : b.TranslationBasis;
        if (b.TranslationSlot != 0 && (s is not { IsAnimatedSample: true } || !b.HasBox || !HasTransformStyle(s)))
            ReleaseTranslationSlot(b);
        bool hasParentPersp = TryGetParentPerspectiveStyle(b, out var parentStyle, out var parentBorder);
        // 绝大多数元素无任何几何/滤镜/裁剪效果：直接清空并返回，不分配 BoxEffects 附加对象
        if (!hasParentPersp && (s is null || !b.HasBox || b.Kind == BoxKind.Inline || s.Display == CssDisplay.Contents
            || (!HasTransformStyle(s) && s.Filter.IsNone && s.BackdropFilter.IsNone
                && s.ClipPath.Kind is not (CssClipPathKind.Shape or CssClipPathKind.Box)
                && !UsedPreserve3D(b) && !(s.Perspective >= 0))))
        {
            b.ClearEffects();
            return;
        }
        if (ReferenceEquals(b.EffectsStyle, s) && b.EffectsBorder.Equals(b.Border) && b.EffectsScale == _scale
            && (!hasParentPersp && !b.HasParentPerspective
                || (hasParentPersp && b.HasParentPerspective
                    && ReferenceEquals(b.EffectsParentStyle, parentStyle)
                    && b.EffectsParentBorder.Equals(parentBorder))))
            return;

        b.EffectsStyle = s;
        b.EffectsBorder = b.Border;
        b.EffectsScale = _scale;
        b.HasParentPerspective = hasParentPersp;
        b.EffectsParentStyle = parentStyle;
        b.EffectsParentBorder = parentBorder;
        b.HasTransform = false;
        b.Transform = b.InverseTransform = Matrix3x2.Identity;
        b.HasLocalTransform3D = false;
        b.LocalTransform3D = Matrix4x4.Identity;
        b.HasPerspectiveTransform = false;
        b.Transform3D = b.InverseHomography = Matrix4x4.Identity;
        b.EffectsInvisible = false;
        b.Filter = b.BackdropFilter = null;
        b.ClipPath = null;
        b.HasEffects = false;
        // display: contents 没有盒，变换、滤镜与裁剪都不适用（CSS Transforms 1 的「可变换元素」）
        if (s is null || !b.HasBox || b.Kind == BoxKind.Inline || s.Display == CssDisplay.Contents) return;

        if (HasTransformStyle(s))
        {
            var m4 = BoxTransform(b, s);
            b.HasLocalTransform3D = true;
            b.LocalTransform3D = m4;
            if (hasParentPersp && CssTransforms.GetChildPerspective(parentStyle!, parentBorder) is { } pm)
                m4 *= pm;

            if (!IsFinite(in m4))
            {
                b.EffectsInvisible = true;
            }
            else if (!IsAffine2D(in m4))
            {
                // 真实 3D / 透视变换：保留完整 4×4 矩阵与逆单应性，绘制时经 PushPerspectiveLayer 录制
                if (IsCompletelyBehindCamera(in m4, b.Border)
                    || !TryInvertHomography(in m4, out var invH, out double detH)
                    || (s.BackfaceVisibility == CssBackfaceVisibility.Hidden && IsBackface(in m4, b.Border, detH)))
                {
                    b.EffectsInvisible = true;
                }
                else
                {
                    b.HasPerspectiveTransform = true;
                    b.Transform3D = m4;
                    b.InverseHomography = invH;
                }
            }
            else
            {
                // 纯 2D 仿射变换（含无透视正交投影的平面）：严格保留原有 Matrix3x2 零开销 2D 快路径
                var m = CssTransforms.To2D(m4);
                double detH = HomographyDeterminant(in m4);
                if (!IsFinite(m) || (s.BackfaceVisibility == CssBackfaceVisibility.Hidden && IsBackface(in m4, b.Border, detH)))
                {
                    b.EffectsInvisible = true;
                }
                else if (!m.IsIdentity)
                {
                    b.HasTransform = true;
                    b.Transform = m;
                    if (Matrix3x2.Invert(m, out var inv) && IsFinite(inv)) b.InverseTransform = inv;
                    else b.EffectsInvisible = true;
                }
            }
        }
        // 液态玻璃的形状（边框外轮廓）在这里绑定：随 (样式, 边框盒, 缩放) 缓存，绘制时不再逐帧分配
        if (!s.Filter.IsNone && !s.Filter.HasUrl) b.Filter = ToFilter(s, s.Filter) is { } f ? BindFilterShape(f, s, b.Border) : null;
        if (!s.BackdropFilter.IsNone && !s.BackdropFilter.HasUrl) b.BackdropFilter = ToFilter(s, s.BackdropFilter);
        if (s.ClipPath.Kind is CssClipPathKind.Shape or CssClipPathKind.Box)
        {
            b.ClipPath = BuildClipPath(b, s, s.ClipPath);
            // 无法构造的形状（path() 等）不裁剪
        }
        b.HasEffects = b.HasTransform || b.HasPerspectiveTransform || b.EffectsInvisible
            || b.Filter is not null || b.BackdropFilter is not null || b.ClipPath is not null
            || UsedPreserve3D(b) || s.Perspective >= 0;
        if (b.HasEffects) _effectsSeen = true;
    }

    static Matrix4x4 BoxTransform(RenderBox b, ComputedStyle s)
    {
        var reference = s.TransformBox is CssTransformBox.ContentBox or CssTransformBox.FillBox
            ? new Rect(b.ContentX, b.ContentY, b.ContentWidth, b.ContentHeight)
            : b.Border;
        if (b.AnimatedLeaf is { } leaf)
            return CssTransforms.GetTransform(s, reference, leaf.Values.GetTransformMatrix(reference.Width, reference.Height));
        return CssTransforms.GetTransform(s, reference, b.PendingTranslation ?? s.Transform);
    }

    /// <summary>
    /// 判定 4×4 变换矩阵在局部平面 z = 0 上是否为纯 2D 仿射映射（无透视分量：M14 = M24 = 0 且 M44 = 1）。
    /// 不处于 <c>preserve-3d</c> 3D 上下文且满足此条件时，走零开销 <see cref="Matrix3x2"/> 2D 快路径。
    /// </summary>
    internal static bool IsAffine2D(in Matrix4x4 m)
    {
        const float eps = 1e-7f;
        return MathF.Abs(m.M14) <= eps
            && MathF.Abs(m.M24) <= eps
            && MathF.Abs(m.M44 - 1f) <= eps;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsFinite(in Matrix4x4 m) =>
        IsFinite(m.M11) && IsFinite(m.M12) && IsFinite(m.M13) && IsFinite(m.M14)
        && IsFinite(m.M21) && IsFinite(m.M22) && IsFinite(m.M23) && IsFinite(m.M24)
        && IsFinite(m.M31) && IsFinite(m.M32) && IsFinite(m.M33) && IsFinite(m.M34)
        && IsFinite(m.M41) && IsFinite(m.M42) && IsFinite(m.M43) && IsFinite(m.M44);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsFinite(in Matrix3x2 m) =>
        IsFinite(m.M11) && IsFinite(m.M12) && IsFinite(m.M21) && IsFinite(m.M22) && IsFinite(m.M31) && IsFinite(m.M32);

    static bool IsFinite(float v) => float.IsFinite(v);

    /// <summary>
    /// 计算局部平面 z = 0 上 3×3 单应性矩阵 H = [M11 M12 M14; M21 M22 M24; M41 M42 M44] 的行列式（双精度防大坐标抵消）。
    /// </summary>
    internal static double HomographyDeterminant(in Matrix4x4 m)
    {
        double a = m.M11, b = m.M12, c = m.M14;
        double d = m.M21, e = m.M22, f = m.M24;
        double g = m.M41, h = m.M42, i = m.M44;
        return a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
    }

    /// <summary>
    /// 求局部平面 z = 0 上 3×3 单应性矩阵 H 的精确逆矩阵（存储在返回的 <see cref="Matrix4x4"/> 的 1/2/4 行列中）。
    /// 矩阵退化（如侧视 90° 或缩放为 0）时返回 false。
    /// </summary>
    internal static bool TryInvertHomography(in Matrix4x4 m, out Matrix4x4 inv, out double det)
    {
        double a = m.M11, b = m.M12, c = m.M14;
        double d = m.M21, e = m.M22, f = m.M24;
        double g = m.M41, h = m.M42, i = m.M44;

        double c00 = e * i - f * h;
        double c01 = -(d * i - f * g);
        double c02 = d * h - e * g;
        double c10 = -(b * i - c * h);
        double c11 = a * i - c * g;
        double c12 = -(a * h - b * g);
        double c20 = b * f - c * e;
        double c21 = -(a * f - c * d);
        double c22 = a * e - b * d;

        det = a * c00 + b * c01 + c * c02;
        if (!double.IsFinite(det) || Math.Abs(det) <= 1e-12)
        {
            inv = Matrix4x4.Identity;
            return false;
        }
        double r = 1.0 / det;
        inv = new Matrix4x4(
            (float)(c00 * r), (float)(c10 * r), 0f, (float)(c20 * r),
            (float)(c01 * r), (float)(c11 * r), 0f, (float)(c21 * r),
            0f, 0f, 1f, 0f,
            (float)(c02 * r), (float)(c12 * r), 0f, (float)(c22 * r));
        return IsFinite(in inv);
    }

    /// <summary>元素边框盒四角（或中心点）是否全部落在相机近平面之后（w &lt;= 1e-4f）。</summary>
    static bool IsCompletelyBehindCamera(in Matrix4x4 m, Rect rect)
    {
        const float NearW = 1e-4f;
        if (rect.Width > 0 || rect.Height > 0)
        {
            return rect.Left * m.M14 + rect.Top * m.M24 + m.M44 <= NearW
                && rect.Right * m.M14 + rect.Top * m.M24 + m.M44 <= NearW
                && rect.Right * m.M14 + rect.Bottom * m.M24 + m.M44 <= NearW
                && rect.Left * m.M14 + rect.Bottom * m.M24 + m.M44 <= NearW;
        }
        return rect.X * m.M14 + rect.Y * m.M24 + m.M44 <= NearW;
    }

    /// <summary>
    /// 透视投影下的准确背面判定（基于屏幕空间有符号面积 / 单应性雅可比行列式 det(H)/w³，并按 4×4 行列式手性修正镜像缩放）：
    /// 不会像单纯检查 M33 &lt; 0 那样在强偏心透视下误判。
    /// </summary>
    internal static bool IsBackface(in Matrix4x4 m, Rect rect, double detH)
    {
        if (IsCompletelyBehindCamera(in m, rect)) return true;
        if (!double.IsFinite(detH)) return true;
        // 屏幕空间有符号面积：当四角都在相机前方时，四点构成的屏幕多边形有符号面积符号与 detH 一致；
        // 若存在镜像负缩放（det(M4) < 0），按 CSS Transforms 2 §11（inv(M).M33 = detH / det(M4)）抵消手性翻转。
        double det4 = m.GetDeterminant();
        double orient = Math.Abs(det4) > 1e-12 && det4 < 0 ? -detH : detH;
        return orient <= 1e-12;
    }

    /// <summary>
    /// 将父空间（屏幕）坐标 <paramref name="p"/> 经 3×3 逆单应性反投影到元素局部平面 z = 0，
    /// 同时校验近平面 w &gt; 1e-4f 并输出齐次深度 <paramref name="zHit"/> = pz / pw（越大越靠近相机）。
    /// </summary>
    internal static bool TryUnproject3D(in Matrix4x4 transform3D, in Matrix4x4 inverse3D, Point p, out Point local, out float zHit)
    {
        float u = p.X * inverse3D.M11 + p.Y * inverse3D.M21 + inverse3D.M41;
        float v = p.X * inverse3D.M12 + p.Y * inverse3D.M22 + inverse3D.M42;
        float t = p.X * inverse3D.M14 + p.Y * inverse3D.M24 + inverse3D.M44;
        if (MathF.Abs(t) <= 1e-7f)
        {
            local = default;
            zHit = float.NegativeInfinity;
            return false;
        }
        float lx = u / t;
        float ly = v / t;
        float pw = lx * transform3D.M14 + ly * transform3D.M24 + transform3D.M44;
        if (pw <= 1e-4f || !IsFinite(lx) || !IsFinite(ly) || !IsFinite(pw))
        {
            local = default;
            zHit = float.NegativeInfinity;
            return false;
        }
        float pz = lx * transform3D.M13 + ly * transform3D.M23 + transform3D.M43;
        zHit = pz / pw;
        if (!IsFinite(zHit))
        {
            local = default;
            zHit = float.NegativeInfinity;
            return false;
        }
        local = new Point(lx, ly);
        return true;
    }

    /// <summary>
    /// 用 4×4 透视矩阵投影矩形的四个角（对跨越近平面 w &lt;= 1e-4f 的边做齐次裁剪并钳制到有限范围，防止损伤/墨迹爆炸）。
    /// </summary>
    internal static Rect ProjectBounds4x4(Rect r, in Matrix4x4 m)
    {
        if (r.Width <= 0 && r.Height <= 0) return default;
        const float NearW = 1e-4f;
        const float MaxCoord = 1e6f;

        Span<Vector4> corners = stackalloc Vector4[4];
        corners[0] = Project4(r.Left, r.Top, in m);
        corners[1] = Project4(r.Right, r.Top, in m);
        corners[2] = Project4(r.Right, r.Bottom, in m);
        corners[3] = Project4(r.Left, r.Bottom, in m);

        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        bool any = false;

        for (int i = 0; i < 4; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) & 3];
            bool aIn = a.W >= NearW;
            bool bIn = b.W >= NearW;
            if (aIn) IncludePoint(a.X / a.W, a.Y / a.W, ref minX, ref minY, ref maxX, ref maxY, ref any);
            if (aIn != bIn)
            {
                float dw = b.W - a.W;
                if (MathF.Abs(dw) > 1e-12f)
                {
                    float t = (NearW - a.W) / dw;
                    float ix = (a.X + (b.X - a.X) * t) / NearW;
                    float iy = (a.Y + (b.Y - a.Y) * t) / NearW;
                    IncludePoint(ix, iy, ref minX, ref minY, ref maxX, ref maxY, ref any);
                }
            }
        }
        if (!any) return default;
        minX = Math.Clamp(minX, -MaxCoord, MaxCoord);
        minY = Math.Clamp(minY, -MaxCoord, MaxCoord);
        maxX = Math.Clamp(maxX, -MaxCoord, MaxCoord);
        maxY = Math.Clamp(maxY, -MaxCoord, MaxCoord);
        return Rect.FromLTRB(minX, minY, maxX, maxY);

        static Vector4 Project4(float x, float y, in Matrix4x4 m) => new(
            x * m.M11 + y * m.M21 + m.M41,
            x * m.M12 + y * m.M22 + m.M42,
            x * m.M13 + y * m.M23 + m.M43,
            x * m.M14 + y * m.M24 + m.M44);

        static void IncludePoint(float x, float y, ref float minX, ref float minY, ref float maxX, ref float maxY, ref bool any)
        {
            if (!IsFinite(x) || !IsFinite(y)) return;
            any = true;
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
        }
    }

    /// <summary>CSS 滤镜函数 → 渲染器的滤镜链。drop-shadow 的模糊半径是标准差的两倍；颜色按 currentColor 解析。</summary>
    static Filter? ToFilter(ComputedStyle s, CssFilterList list)
    {
        var ops = new List<FilterOperation>(list.Functions.Count);
        foreach (var f in list.Functions)
        {
            switch (f.Kind)
            {
                case CssFilterKind.Blur: ops.Add(FilterOperation.Blur(f.Amount)); break;
                case CssFilterKind.Brightness: ops.Add(FilterOperation.Brightness(f.Amount)); break;
                case CssFilterKind.Contrast: ops.Add(FilterOperation.Contrast(f.Amount)); break;
                case CssFilterKind.Grayscale: ops.Add(FilterOperation.Grayscale(f.Amount)); break;
                case CssFilterKind.HueRotate: ops.Add(FilterOperation.HueRotate(f.Amount)); break;
                case CssFilterKind.Invert: ops.Add(FilterOperation.Invert(f.Amount)); break;
                case CssFilterKind.Opacity: ops.Add(FilterOperation.Opacity(f.Amount)); break;
                case CssFilterKind.Saturate: ops.Add(FilterOperation.Saturate(f.Amount)); break;
                case CssFilterKind.Sepia: ops.Add(FilterOperation.Sepia(f.Amount)); break;
                case CssFilterKind.DropShadow:
                    ops.Add(FilterOperation.DropShadow(f.OffsetX, f.OffsetY, f.Amount / 2, s.ResolveColor(f.Color)));
                    break;
                // 液态玻璃：背景滤镜的形状取 DrawBackdrop 的形状；filter 的形状在 EnsureEffects 中经 BindFilterShape 绑定
                case CssFilterKind.Refract: ops.Add(FilterOperation.Refract(f.OffsetX, f.Amount, f.OffsetY)); break;
                case CssFilterKind.Specular: ops.Add(FilterOperation.Specular(f.Amount, f.OffsetX, f.OffsetY)); break;
            }
        }
        return ops.Count == 0 ? null : new Filter(ops);
    }

    /// <summary>
    /// CSS <c>filter</c> 中的液态玻璃操作（refract / specular）以元素的边框外轮廓（含圆角）为玻璃形状；
    /// 不含这类操作时原样返回。
    /// </summary>
    static Filter BindFilterShape(Filter filter, ComputedStyle s, Rect border) =>
        filter.IsShapeDependent ? filter.WithShape(BoxPainter.OuterShape(s, border)) : filter;

    /// <summary>
    /// 滤镜让内容扩展的保守距离（逻辑像素）：与渲染器的实际半径（3σ，加上降采样的对齐与双线性放大）相比留有余量，
    /// 墨迹与损伤据此计算。
    /// </summary>
    Rect InflateForFilter(Filter f, Rect r)
    {
        if (r.Width <= 0 && r.Height <= 0) return r;
        float slack = 4f / Math.Max(0.25f, _scale) + 1;
        float l = 0, t = 0, ri = 0, bo = 0;
        // 按下标遍历：foreach 经 IReadOnlyList 接口会装箱枚举器（墨迹计算每帧都要调用）
        var ops = f.Operations;
        for (int i = 0; i < ops.Count; i++)
        {
            switch (ops[i])
            {
                case ColorMatrixFilterOperation:
                    break;
                case BlurFilterOperation blur:
                {
                    float ex = blur.StdDeviationX > 0 ? 4 * blur.StdDeviationX + slack : 0;
                    float ey = blur.StdDeviationY > 0 ? 4 * blur.StdDeviationY + slack : 0;
                    l += ex; ri += ex; t += ey; bo += ey;
                    break;
                }
                case DropShadowFilterOperation shadow:
                {
                    float ex = shadow.StdDeviationX > 0 ? 4 * shadow.StdDeviationX + slack : 0;
                    float ey = shadow.StdDeviationY > 0 ? 4 * shadow.StdDeviationY + slack : 0;
                    l += Math.Max(0, ex - shadow.OffsetX) + 1;
                    ri += Math.Max(0, ex + shadow.OffsetX) + 1;
                    t += Math.Max(0, ey - shadow.OffsetY) + 1;
                    bo += Math.Max(0, ey + shadow.OffsetY) + 1;
                    break;
                }
                case RefractFilterOperation refract when refract.IsEffective:
                {
                    // 读取范围：最大位移（含色散）+ 双线性的一个像素 + 设备像素取整余量
                    float e = Math.Abs(refract.Displacement) * (1 + refract.Dispersion) + slack;
                    l += e; ri += e; t += e; bo += e;
                    break;
                }
            }
        }
        const float max = 1e6f;
        return Rect.FromLTRB(r.Left - Math.Min(l, max), r.Top - Math.Min(t, max), r.Right + Math.Min(ri, max), r.Bottom + Math.Min(bo, max));
    }

    /// <summary>
    /// 由内容墨迹（元素自己的未变换坐标）得到 <see cref="RenderBox.Ink"/>：按滤镜外扩、按变换（含 4×4 透视与 3D 渲染上下文）映射；
    /// 不可见（奇异变换 / 背面隐藏）时为空。
    /// </summary>
    void FinishInk(RenderBox b, Rect contentInk, bool visualSynced = false)
    {
        b.ContentInkLocal = contentInk.Width <= 0 && contentInk.Height <= 0 ? default : contentInk.Offset(-b.Border.X, -b.Border.Y);
        if (visualSynced && !b.HasEffects && !Is3DContextRoot(b) && _inlineFilterAtomics.Count == 0)
        {
            if (!b.HasVisualMatrix)
            {
                b.Ink = contentInk;
                return;
            }
            var rFast = contentInk.Width > 0 || contentInk.Height > 0 ? contentInk.TransformBounds(b.VisualMatrix) : contentInk;
            b.Ink = rFast.IsFinite ? rFast : Rect.FromLTRB(-1e7f, -1e7f, 1e7f, 1e7f);
            return;
        }
        EnsureEffects(b);
        if (!visualSynced && b.Element.HasVisualSlotOrOverride) SyncVisualMatrixOnly(b);
        if (Is3DContextRoot(b))
        {
            var r3d = Compute3DContextInk(b);
            if (_inlineFilterAtomics.Count > 0) r3d = InflateForInlineGroups(b, r3d);
            if (!r3d.IsFinite) r3d = Rect.FromLTRB(-1e7f, -1e7f, 1e7f, 1e7f);
            b.Ink = r3d;
            return;
        }
        if (!b.HasEffects && !b.HasVisualMatrix)
        {
            // 行内元素图层组中的原子行内盒：按组的滤镜外扩（RenderPipeline.InlineEffects.cs；没有这样的盒时不查表）
            b.Ink = _inlineFilterAtomics.Count > 0 ? InflateForInlineGroups(b, contentInk) : contentInk;
            return;
        }
        if (b.EffectsInvisible)
        {
            b.Ink = default;
            return;
        }
        var r = EffectsInk(b, contentInk);
        if (b.HasVisualMatrix && (r.Width > 0 || r.Height > 0)) r = r.TransformBounds(b.VisualMatrix);
        if (_inlineFilterAtomics.Count > 0) r = InflateForInlineGroups(b, r);
        if (!r.IsFinite) r = Rect.FromLTRB(-1e7f, -1e7f, 1e7f, 1e7f);
        b.Ink = r;
    }

    /// <summary>内容墨迹经元素自身的滤镜与 CSS 变换之后的范围（不含合成槽的变换）。</summary>
    Rect EffectsInk(RenderBox b, Rect ink)
    {
        if (b.Filter is { } f) ink = InflateForFilter(f, ink);
        if (ink.Width <= 0 && ink.Height <= 0) return ink;
        if (b.HasPerspectiveTransform) return ProjectBounds4x4(ink, b.Transform3D);
        return b.HasTransform ? ink.TransformBounds(b.Transform) : ink;
    }

    // ------------------------------------------------------------ clip-path

    /// <summary>clip-path 的参考盒（绝对、未变换的布局坐标）及其圆角形状。</summary>
    RoundRect ReferenceBox(RenderBox b, ComputedStyle s, CssGeometryBox box)
    {
        var outer = BoxPainter.OuterShape(s, b.Border);
        switch (box)
        {
            case CssGeometryBox.PaddingBox:
                return BoxPainter.InnerShape(outer, BoxPainter.GetBorderWidths(s, _scale));
            case CssGeometryBox.ContentBox:
            case CssGeometryBox.FillBox:
            {
                var bw = BoxPainter.GetBorderWidths(s, _scale);
                var r = b.Border;
                float l = b.ContentX - r.Left, t = b.ContentY - r.Top;
                float rr = r.Right - (b.ContentX + b.ContentWidth), bb = r.Bottom - (b.ContentY + b.ContentHeight);
                return BoxPainter.InnerShape(outer, new BoxPainter.BorderWidths(Math.Max(bw.Top, t), Math.Max(bw.Right, rr), Math.Max(bw.Bottom, bb), Math.Max(bw.Left, l)));
            }
            case CssGeometryBox.MarginBox:
            {
                var m = b.Layout?.Margin;
                if (m is null) return outer;
                var r = b.Border;
                var grown = Rect.FromLTRB(r.Left - Math.Max(0, m.Value.Left), r.Top - Math.Max(0, m.Value.Top), r.Right + Math.Max(0, m.Value.Right), r.Bottom + Math.Max(0, m.Value.Bottom));
                return new RoundRect(grown, outer.TopLeft, outer.TopRight, outer.BottomRight, outer.BottomLeft);
            }
            default:
                return outer;
        }
    }

    /// <summary>clip-path 的基本形状 → 路径（绝对坐标）。<c>path()</c> 与无效的形状返回 null（不裁剪）。</summary>
    VectorPath? BuildClipPath(RenderBox b, ComputedStyle s, CssClipPath cp)
    {
        var refShape = ReferenceBox(b, s, cp.GeometryBox);
        var box = refShape.Rect;
        if (cp.Kind == CssClipPathKind.Box)
            return refShape.IsRect ? VectorPath.FromRect(box) : VectorPath.FromRoundRect(refShape);
        float w = box.Width, h = box.Height;
        switch (cp.ShapeKind)
        {
            case CssBasicShapeKind.Inset:
            {
                float t = cp.InsetTop.Resolve(h), r = cp.InsetRight.Resolve(w), bo = cp.InsetBottom.Resolve(h), l = cp.InsetLeft.Resolve(w);
                // 两侧之和超过盒的尺寸时按比例缩小（CSS Shapes 1）
                if (l + r > w && l + r > 0) { float k = w / (l + r); l *= k; r *= k; }
                if (t + bo > h && t + bo > 0) { float k = h / (t + bo); t *= k; bo *= k; }
                var rect = Rect.FromLTRB(box.Left + l, box.Top + t, Math.Max(box.Left + l, box.Right - r), Math.Max(box.Top + t, box.Bottom - bo));
                if (!rect.IsFinite) return null;
                var radii = cp.InsetRadii;
                if (radii.Count == 4)
                {
                    Size Corner(CornerRadius c)
                    {
                        float x = c.Horizontal.Resolve(rect.Width), y = c.Vertical.Resolve(rect.Height);
                        return x > 0 && y > 0 && IsFinite(x) && IsFinite(y) ? new Size(x, y) : default;
                    }
                    var rr = new RoundRect(rect, Corner(radii[0]), Corner(radii[1]), Corner(radii[2]), Corner(radii[3]));
                    if (!rr.IsRect) return VectorPath.FromRoundRect(rr);
                }
                return VectorPath.FromRect(rect);
            }
            case CssBasicShapeKind.Circle:
            {
                float cx = box.Left + cp.Center.X.Resolve(w), cy = box.Top + cp.Center.Y.Resolve(h);
                float dl = cx - box.Left, dr = box.Right - cx, dt = cy - box.Top, db = box.Bottom - cy;
                float radius = cp.RadiusXKind switch
                {
                    CssShapeRadiusKind.ClosestSide => Math.Min(Math.Min(Math.Abs(dl), Math.Abs(dr)), Math.Min(Math.Abs(dt), Math.Abs(db))),
                    CssShapeRadiusKind.FarthestSide => Math.Max(Math.Max(Math.Abs(dl), Math.Abs(dr)), Math.Max(Math.Abs(dt), Math.Abs(db))),
                    _ => cp.RadiusX.Resolve((float)Math.Sqrt((w * w + h * h) / 2)),
                };
                if (!(radius > 0) || !IsFinite(radius) || !IsFinite(cx) || !IsFinite(cy)) return EmptyClip(box);
                return VectorPath.FromEllipse(new Rect(cx - radius, cy - radius, 2 * radius, 2 * radius));
            }
            case CssBasicShapeKind.Ellipse:
            {
                float cx = box.Left + cp.Center.X.Resolve(w), cy = box.Top + cp.Center.Y.Resolve(h);
                float dl = Math.Abs(cx - box.Left), dr = Math.Abs(box.Right - cx), dt = Math.Abs(cy - box.Top), db = Math.Abs(box.Bottom - cy);
                float rx = cp.RadiusXKind switch
                {
                    CssShapeRadiusKind.ClosestSide => Math.Min(dl, dr),
                    CssShapeRadiusKind.FarthestSide => Math.Max(dl, dr),
                    _ => cp.RadiusX.Resolve(w),
                };
                float ry = cp.RadiusYKind switch
                {
                    CssShapeRadiusKind.ClosestSide => Math.Min(dt, db),
                    CssShapeRadiusKind.FarthestSide => Math.Max(dt, db),
                    _ => cp.RadiusY.Resolve(h),
                };
                if (!(rx > 0) || !(ry > 0) || !IsFinite(rx) || !IsFinite(ry) || !IsFinite(cx) || !IsFinite(cy)) return EmptyClip(box);
                return VectorPath.FromEllipse(new Rect(cx - rx, cy - ry, 2 * rx, 2 * ry));
            }
            case CssBasicShapeKind.Polygon:
            {
                var pts = cp.Points;
                if (pts.Count < 3) return EmptyClip(box);
                var pb = new PathBuilder();
                for (int i = 0; i < pts.Count; i++)
                {
                    var p = new Point(box.Left + pts[i].X.Resolve(w), box.Top + pts[i].Y.Resolve(h));
                    if (!IsFinite(p.X) || !IsFinite(p.Y)) return EmptyClip(box);
                    if (i == 0) pb.MoveTo(p); else pb.LineTo(p);
                }
                pb.Close();
                var path = pb.ToPath();
                return cp.FillRule == CssFillRule.EvenOdd ? path.WithFillRule(FillRule.EvenOdd) : path;
            }
            default:
                return null;
        }
    }

    /// <summary>面积为 0 的形状：裁掉全部内容（与浏览器一致：半径为 0 的圆什么都不显示）。</summary>
    static VectorPath EmptyClip(Rect box) => VectorPath.FromRect(new Rect(box.Left, box.Top, 0, 0));

    // ------------------------------------------------------------ 坐标映射

    /// <summary>
    /// 以当前墨迹使用的变换和滤镜，把损伤从 <paramref name="from"/> 的未变换空间映射到根。
    /// </summary>
    Rect MapDamageToRoot(Element? from, Rect r)
    {
        int steps = 0;
        bool hasAcc3D = false;
        var acc3D = Matrix4x4.Identity;
        for (var x = from; x is not null; x = x.Parent)
        {
            if (++steps > MaxMapSteps) return Rect.FromLTRB(-1e7f, -1e7f, 1e7f, 1e7f);
            var xb = x.Render;
            if (xb is null) continue;
            if (UsedPreserve3D(xb))
            {
                var s = xb.Style!;
                if (s.Perspective >= 0 && CssTransforms.GetChildPerspective(s, xb.Border) is { } pm)
                {
                    acc3D = hasAcc3D ? acc3D * pm : pm;
                    hasAcc3D = true;
                }
                if (HasTransformStyle(s))
                {
                    var lm = BoxTransform(xb, s);
                    acc3D = hasAcc3D ? acc3D * lm : lm;
                    hasAcc3D = true;
                }
                if (!IsParentPreserve3D(xb))
                {
                    if (TryGetParentPerspectiveStyle(xb, out var pps, out var ppb) && CssTransforms.GetChildPerspective(pps!, ppb) is { } ppm)
                    {
                        acc3D = hasAcc3D ? acc3D * ppm : ppm;
                        hasAcc3D = true;
                    }
                    if (hasAcc3D && (r.Width > 0 || r.Height > 0)) r = ProjectBounds4x4(r, in acc3D);
                    hasAcc3D = false;
                    acc3D = Matrix4x4.Identity;
                }
                continue;
            }
            if (hasAcc3D)
            {
                if (r.Width > 0 || r.Height > 0) r = ProjectBounds4x4(r, in acc3D);
                hasAcc3D = false;
                acc3D = Matrix4x4.Identity;
            }
            // 祖先处于越界拉伸态时，内容坐标在自身 CSS 变换之前先经过拉伸变换（且被裁剪在视口内）。
            if (x._scroll is { HasStretch: true } xs && (r.Width > 0 || r.Height > 0))
            {
                var vp = ScrollViewportRect(x);
                if (!vp.IsEmpty) r = r.TransformBounds(StretchMatrix(xs, vp)).Intersect(vp.Inflate(1));
            }
            if (!xb.HasEffects && !xb.HasVisualMatrix) continue;
            if (xb.Filter is { } f) r = InflateForFilter(f, r);
            if (xb.HasPerspectiveTransform && (r.Width > 0 || r.Height > 0)) r = ProjectBounds4x4(r, xb.Transform3D);
            else if (xb.HasTransform && (r.Width > 0 || r.Height > 0)) r = r.TransformBounds(xb.Transform);
            if (xb.HasVisualMatrix && (r.Width > 0 || r.Height > 0)) r = r.TransformBounds(xb.VisualMatrix);
        }
        if (hasAcc3D && (r.Width > 0 || r.Height > 0)) r = ProjectBounds4x4(r, in acc3D);
        return r;
    }

    /// <summary>位于 <paramref name="space"/>（某元素的子元素坐标空间）中的损伤矩形计入根空间的损伤。</summary>
    void AddDamageIn(Element? space, Rect r)
    {
        if (r.Width <= 0 || r.Height <= 0) return;
        if ((_effectsSeen || _stretchSpaceCount > 0) && space is not null) r = MapDamageToRoot(space, r);
        AddDamage(r);
    }

    /// <summary>盒的墨迹（位于其父元素的空间）映射到根空间。</summary>
    Rect InkInRoot(RenderBox b)
    {
        if (!_effectsSeen && _stretchSpaceCount == 0) return b.Ink;
        if (IsParentPreserve3D(b) && b.Style is { } s)
        {
            // preserve-3d 上下文内的子平面带有自身 3D 变换（含 translateZ）：先以完整 4×4 累积至 3D 根再一次性投影
            var r = b.ContentInk;
            if (b.Filter is { } f) r = InflateForFilter(f, r);
            var m = HasTransformStyle(s) ? BoxTransform(b, s) : Matrix4x4.Identity;
            Element? cur = b.Element.Parent;
            int steps = 0;
            while (cur is not null && ++steps <= MaxMapSteps)
            {
                var cb = cur.Render;
                if (cb is null || !UsedPreserve3D(cb)) break;
                var cs = cb.Style!;
                if (cs.Perspective >= 0 && CssTransforms.GetChildPerspective(cs, cb.Border) is { } pm) m *= pm;
                if (HasTransformStyle(cs)) m *= BoxTransform(cb, cs);
                if (!IsParentPreserve3D(cb))
                {
                    if (TryGetParentPerspectiveStyle(cb, out var pps, out var ppb) && CssTransforms.GetChildPerspective(pps!, ppb) is { } ppm)
                        m *= ppm;
                    cur = cur.Parent;
                    break;
                }
                cur = cur.Parent;
            }
            r = ProjectBounds4x4(r, in m);
            return MapDamageToRoot(cur, r);
        }
        return MapDamageToRoot(b.Element.Parent, b.Ink);
    }

    /// <summary>
    /// 元素边框盒（逻辑像素）在窗口中的包围盒：计入自身与祖先的 CSS 变换（含 3D 透视与 <c>preserve-3d</c>）与滚动偏移。
    /// 没有变换时等于 <see cref="Element.BoundingRect"/>。供 <c>getBoundingClientRect</c>、浮层定位与 DevTools 使用；
    /// 在 <see cref="UIRoot.LayoutCompleted"/> 中调用得到本帧的结果（变换按当前计算样式即时求出）。
    /// </summary>
    public Rect GetTransformedBounds(Element element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        return MapRectToWindow(element, element.BoundingRect);
    }

    /// <summary>把元素未变换布局坐标系中的矩形（与 <see cref="Element.BoundingRect"/> 同坐标系）映射到窗口坐标包围盒。</summary>
    internal Rect MapRectToWindow(Element element, Rect layoutRect)
    {
        if (TryGetElementTransform4x4(element, out var m4, out bool hasPerspective, out bool transformed))
        {
            if (!transformed) return layoutRect;
            if (hasPerspective) return ProjectBounds4x4(layoutRect, in m4);
        }
        // 合成后再取一次包围盒：相邻的旋转可以互相抵消。
        var transform = GetElementTransform(element);
        return transform.IsIdentity ? layoutRect : layoutRect.TransformBounds(transform);
    }

    /// <summary>
    /// 从元素自己未变换的布局坐标（与 <see cref="Element.BoundingRect"/> 同一坐标系）到窗口坐标的 2D 变换（自身与祖先的变换之积）。
    /// 没有变换时为单位矩阵。
    /// </summary>
    public Matrix3x2 GetElementTransform(Element element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        var m = Matrix3x2.Identity;
        int steps = 0;
        for (var x = element; x is not null && ++steps <= MaxMapSteps; x = x.Parent)
        {
            if (x.Render is not { HasBox: true, Style: { } s } box || box.Kind is BoxKind.Inline or BoxKind.AnonymousText
                || s.Display == CssDisplay.Contents) continue;
            if (HasTransformStyle(s))
            {
                // 布局完成回调需要本帧的变换；绘制仍需要上一帧的效果缓存来映射旧墨迹。
                var local = CssTransforms.To2D(BoxTransform(box, s));
                if (IsFinite(local)) m *= local;
            }
            if (x.HasVisualOverride)
            {
                var vm = x.VisualOverride.ComputeMatrix(box.Border);
                if (IsFinite(vm)) m *= vm;
            }
        }
        return m;
    }

    /// <summary>
    /// 计算元素到窗口坐标的 4×4 变换矩阵（遵循 CSS Transforms 2 的 preserve-3d 累积与扁平化规则）。
    /// 若整个链上没有任何透视分量，则 <paramref name="hasPerspective"/> 为 false。
    /// </summary>
    bool TryGetElementTransform4x4(Element element, out Matrix4x4 result, out bool hasPerspective, out bool transformed)
    {
        result = Matrix4x4.Identity;
        hasPerspective = transformed = false;
        int steps = 0;
        for (var x = element; x is not null && ++steps <= MaxMapSteps; x = x.Parent)
        {
            if (x.Render is not { HasBox: true, Style: { } s } box || box.Kind is BoxKind.Inline or BoxKind.AnonymousText
                || s.Display == CssDisplay.Contents) continue;

            if (HasTransformStyle(s))
            {
                transformed = true;
                var local = BoxTransform(box, s);
                if (!IsFinite(in local)) return false;
                result *= local;
            }
            if (x.HasVisualOverride)
            {
                var vm = x.VisualOverride.ComputeMatrix(box.Border);
                transformed = true;
                if (IsFinite(vm)) result *= new Matrix4x4(vm);
            }

            if (TryGetParentPerspectiveStyle(box, out var pps, out var ppb)
                && CssTransforms.GetChildPerspective(pps!, ppb) is { } pm)
            {
                transformed = true;
                result *= pm;
            }

            // 没有变换时，单位矩阵无需逐级扁平化，调用方也无需再次遍历整条祖先链。
            if (!transformed) continue;
            if (!IsAffine2D(in result)) hasPerspective = true;

            if (!IsParentPreserve3D(box))
            {
                // 跨越非 preserve-3d 边界：沿 z = 0 平面扁平化（保留 X/Y/W 齐次投影分量，避免更高层无关 perspective 渗入）
                result.M13 = 0;
                result.M23 = 0;
                result.M31 = 0;
                result.M32 = 0;
                result.M33 = 1;
                result.M34 = 0;
                result.M43 = 0;
            }
        }
        return !transformed || IsFinite(in result);
    }

    /// <summary>
    /// 把窗口坐标的点映射到元素自己未变换的布局坐标（支持 2D 仿射与 3D 透视单应性逆映射）。变换不可逆时返回 false。
    /// </summary>
    public bool TryMapToElement(Element element, Point windowPoint, out Point local)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        bool mapped = TryGetElementTransform4x4(element, out var m4, out bool hasPerspective, out bool transformed);
        if (mapped && !transformed)
        {
            local = Transform(windowPoint, Matrix3x2.Identity);
            return true;
        }
        if (mapped && hasPerspective)
        {
            if (TryInvertHomography(in m4, out var invH, out _) && TryUnproject3D(in m4, in invH, windowPoint, out local, out _))
                return true;
            local = default;
            return false;
        }
        var m = GetElementTransform(element);
        if (!Matrix3x2.Invert(m, out var inv))
        {
            local = default;
            return false;
        }
        local = Transform(windowPoint, inv);
        return true;
    }

    static Point Transform(Point p, in Matrix3x2 m) => new(p.X * m.M11 + p.Y * m.M21 + m.M31, p.X * m.M12 + p.Y * m.M22 + m.M32);

    // ------------------------------------------------------------ 绘制

    /// <summary>
    /// 进入层叠上下文的几何效果（在外部裁剪链之后、录制单元之外）：变换、clip-path、背景滤镜。命中空间与剔除矩形随之切换。
    /// 返回 false 表示元素不可见（奇异变换、背面隐藏），调用方跳过它与它的后代。
    /// </summary>
    bool EnterEffects(RenderBox ctx, ref EffectsScope scope) =>
        EnterEffects(ctx, ref scope, out _, out _);

    bool EnterEffects(RenderBox ctx, ref EffectsScope scope, out int fxStart, out int fxEnd, bool translation = false)
    {
        scope = new EffectsScope(_hitSpace, _cull, _hitClip, _hitClipShape, entered: false, transformed: false, perspectiveLayerPushed: false, visualSlotPushed: false);
        fxStart = fxEnd = _dc?.CommandByteLength ?? 0;
        EnsureEffects(ctx);
        bool hasVisualSlot = ctx.Element.HasVisualSlotOrOverride;
        if (!translation && ctx.TranslationSlot != 0)
        {
            // 子树快照和缓存复用的命中遍历都会把 _dc 置空。这时屏幕上的 DisplayList 仍引用该槽，不能释放。
            if (!_incremental) ctx.TranslationSerial = 0;
            else if (_dc is not null) ReleaseTranslationSlot(ctx);
        }
        if (!ctx.HasEffects && !hasVisualSlot && !translation) return true;
        if (ctx.EffectsInvisible) return false;
        var s = ctx.Style!;
        // 变换矩阵、裁剪路径与背景滤镜的形状都按绝对坐标录制在外层单元里（见 RenderBox.CacheAbsoluteContent）
        if (translation || hasVisualSlot || ctx.HasTransform || ctx.HasPerspectiveTransform || ctx.ClipPath is not null || ctx.BackdropFilter is not null) _absoluteContentSerial++;

        bool visualSlotPushed = false;
        if (translation)
        {
            RecordTranslation(ctx);
            visualSlotPushed = true;
            _slotDepth++;
        }
        else if (hasVisualSlot)
        {
            SyncVisualSlotForPaint(ctx, out uint slotId, out uint slotGen);
            _dc?.PushVisualSlot(slotId, slotGen, ctx.Border, canNeedLayer: true);
            ctx.VisualRecordedPaintSerial = _visualPaintSerial;
            visualSlotPushed = true;
            // 槽之后可以不重录就移动：四周多录一个视口，常见的滑入不必中途重录。嵌套的槽共用最外层的余量
            if (_slotDepth++ == 0) _cull = _cull.Inflate(_cull.Width, _cull.Height);
            if (ctx.HasVisualMatrix)
            {
                var vc = _cull.TransformBounds(ctx.VisualInverseMatrix);
                _cull = vc.IsFinite ? vc : new Rect(-1e7f, -1e7f, 2e7f, 2e7f);
            }
        }

        bool perspectivePushed = false;
        bool perspectiveBackdropPainted = false;
        if (ctx.HasPerspectiveTransform)
        {
            // 若同时存在 3D 透视变换与 backdrop-filter：必须在 PushPerspectiveLayer（切换到空透明离屏表面）之前，
            // 先在父表面上按透视投影后的圆角轮廓执行 DrawBackdrop，避免采样到透明离屏表面。
            if (ctx.BackdropFilter is { } perspBackdrop && s.Opacity > 0 && _suppress == 0 && s.Visibility == CssVisibility.Visible)
            {
                var shape = BoxPainter.OuterShape(s, ctx.Border);
                if (TryProjectRoundRect3D(in shape, ctx.Transform3D, out var projectedPath, out var projectedBounds) && projectedPath is not null && _dc is { } bdc)
                {
                    bdc.Save();
                    bdc.ClipPath(projectedPath);
                    bdc.DrawBackdrop(new RoundRect(projectedBounds, 0f), perspBackdrop, Math.Min(1f, s.Opacity));
                    bdc.Restore();
                    var read = InflateForFilter(perspBackdrop, projectedBounds);
                    AddBackdrop(ctx.Element, read);
                    perspectiveBackdropPainted = true;
                }
            }
            _transformDepth++;
            if (_suppress == 0 && s.Opacity > 0 && _dc is { } pdc)
            {
                var contentBounds = RecordLayerInk(ctx);
                if (contentBounds.Width <= 0 && contentBounds.Height <= 0) contentBounds = ctx.Border;
                if (ctx.Filter is { } flt) contentBounds = InflateForFilter(flt, contentBounds);
                var blend = ToBlendMode(s.MixBlendMode);
                float opacity = Math.Min(1f, Math.Max(0f, s.Opacity));
                bool backfaceHidden = s.BackfaceVisibility == CssBackfaceVisibility.Hidden;
                pdc.PushPerspectiveLayer(ctx.Transform3D, new LayerOptions(opacity, blend, contentBounds), backfaceHidden);
                perspectivePushed = true;
            }
            scope = new EffectsScope(scope.Space, scope.Cull, scope.HitClip, scope.HitClipShape, entered: false, transformed: true, perspectiveLayerPushed: perspectivePushed, visualSlotPushed: visualSlotPushed);
            // 透视层内部在元素局部 2D 表面录制，外层已通过投影墨迹完成视口剔除，这里放宽剔除以避免近平面反投影失真误裁子元素
            _cull = s_noClip;
        }
        else if (ctx.HasTransform)
        {
            var m = ctx.Transform;
            // 精确整数纯平移（如虚拟化列表行的 translateY(Npx)）下局部原点录制与合成平移可精确抵消，无需禁止子单元缓存复用
            bool exactIntTranslation = m.M11 == 1f && m.M12 == 0f && m.M21 == 0f && m.M22 == 1f
                                       && MathF.Floor(m.M31) == m.M31 && MathF.Floor(m.M32) == m.M32;
            if (!exactIntTranslation) _transformDepth++;
            scope = new EffectsScope(scope.Space, scope.Cull, scope.HitClip, scope.HitClipShape, entered: false, transformed: !exactIntTranslation, perspectiveLayerPushed: false, visualSlotPushed: visualSlotPushed);
            if (!translation) _dc?.Transform(m);
            var c = _cull.TransformBounds(ctx.InverseTransform);
            _cull = c.IsFinite ? c : new Rect(-1e7f, -1e7f, 2e7f, 2e7f);
        }
        else if (visualSlotPushed)
        {
            scope = new EffectsScope(scope.Space, scope.Cull, scope.HitClip, scope.HitClipShape, entered: false, transformed: false, perspectiveLayerPushed: false, visualSlotPushed: true);
        }
        if (hasVisualSlot && !translation) RecordSlotCull(ctx);
        fxStart = _dc?.CommandByteLength ?? 0;
        if (ctx.ClipPath is { } clip) _dc?.ClipPath(clip);
        if (ctx.HasPerspectiveTransform)
        {
            var t3d = ctx.Transform3D;
            var inv3d = ctx.InverseHomography;
            _hitSpace = ctx.Reuse3DHitSpace(_hitSpace, in t3d, in inv3d, _hitSpace?.Context3DId ?? 0, _hitClip, in _hitClipShape, ctx.ClipPath);
            _hitClip = s_noClip;
            _hitClipShape = default;
            scope = new EffectsScope(scope.Space, scope.Cull, scope.HitClip, scope.HitClipShape, entered: true, scope.Transformed, scope.PerspectiveLayerPushed, scope.VisualSlotPushed);
        }
        else if (ctx.HasTransform || ctx.ClipPath is not null || visualSlotPushed)
        {
            Matrix3x2 inv2d;
            if (ctx.HasTransform && ctx.HasVisualMatrix)
                inv2d = ctx.VisualInverseMatrix * ctx.InverseTransform;
            else if (ctx.HasVisualMatrix)
                inv2d = ctx.VisualInverseMatrix;
            else if (ctx.HasTransform)
                inv2d = ctx.InverseTransform;
            else
                inv2d = Matrix3x2.Identity;
            _hitSpace = ctx.Reuse2DHitSpace(_hitSpace, in inv2d, IsFinite(inv2d), _hitClip, in _hitClipShape, ctx.ClipPath);
            _hitClip = s_noClip;
            _hitClipShape = default;
            scope = new EffectsScope(scope.Space, scope.Cull, scope.HitClip, scope.HitClipShape, entered: true, scope.Transformed, scope.PerspectiveLayerPushed, scope.VisualSlotPushed);
        }
        if (!perspectiveBackdropPainted && ctx.BackdropFilter is { } backdrop && s.Opacity > 0 && _suppress == 0 && s.Visibility == CssVisibility.Visible)
        {
            var shape = BoxPainter.OuterShape(s, ctx.Border);
            _dc?.DrawBackdrop(shape, backdrop, Math.Min(1, s.Opacity));
            // 读取范围（根空间）：损伤一旦触及就扩大到整个范围（见 ExpandBackdropDamage）
            var read = InflateForFilter(backdrop, shape.Rect);
            if (ctx.ClipPath is { } cp) read = read.Intersect(InflateForFilter(backdrop, cp.Bounds));
            AddBackdrop(ctx.Element, read);
        }
        fxEnd = _dc?.CommandByteLength ?? 0;
        return true;
    }

    static bool TryProjectRoundRect3D(in RoundRect shape, in Matrix4x4 m, out VectorPath? path, out Rect bounds)
    {
        var r = shape.Rect;
        if (r.IsEmpty || !r.IsFinite)
        {
            path = null;
            bounds = Rect.Empty;
            return false;
        }
        var mat = m;
        var pb = new PathBuilder();
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        bool started = false;

        void Emit(float x, float y)
        {
            float px = x * mat.M11 + y * mat.M21 + mat.M41;
            float py = x * mat.M12 + y * mat.M22 + mat.M42;
            float pw = x * mat.M14 + y * mat.M24 + mat.M44;
            if (pw <= 1e-4f) pw = 1e-4f;
            float sx = px / pw;
            float sy = py / pw;
            if (!float.IsFinite(sx) || !float.IsFinite(sy)) return;
            if (!started) { pb.MoveTo(sx, sy); started = true; }
            else pb.LineTo(sx, sy);
            if (sx < minX) minX = sx;
            if (sy < minY) minY = sy;
            if (sx > maxX) maxX = sx;
            if (sy > maxY) maxY = sy;
        }

        void EmitArc(float cx, float cy, float rx, float ry, float a0, float a1)
        {
            if (rx <= 0.01f && ry <= 0.01f) { Emit(cx, cy); return; }
            const int segs = 6;
            for (int i = 0; i <= segs; i++)
            {
                float a = a0 + (a1 - a0) * (i / (float)segs);
                Emit(cx + MathF.Cos(a) * rx, cy + MathF.Sin(a) * ry);
            }
        }

        float maxRx = r.Width * 0.5f, maxRy = r.Height * 0.5f;
        float tlx = MathF.Min(shape.TopLeft.Width, maxRx), tly = MathF.Min(shape.TopLeft.Height, maxRy);
        float trx = MathF.Min(shape.TopRight.Width, maxRx), try_ = MathF.Min(shape.TopRight.Height, maxRy);
        float brx = MathF.Min(shape.BottomRight.Width, maxRx), bry = MathF.Min(shape.BottomRight.Height, maxRy);
        float blx = MathF.Min(shape.BottomLeft.Width, maxRx), bly = MathF.Min(shape.BottomLeft.Height, maxRy);

        EmitArc(r.Right - trx, r.Top + try_, trx, try_, -MathF.PI * 0.5f, 0f);
        EmitArc(r.Right - brx, r.Bottom - bry, brx, bry, 0f, MathF.PI * 0.5f);
        EmitArc(r.Left + blx, r.Bottom - bly, blx, bly, MathF.PI * 0.5f, MathF.PI);
        EmitArc(r.Left + tlx, r.Top + tly, tlx, tly, MathF.PI, MathF.PI * 1.5f);

        if (!started || !(maxX > minX) || !(maxY > minY))
        {
            path = null;
            bounds = Rect.Empty;
            return false;
        }
        pb.Close();
        path = pb.ToPath();
        bounds = Rect.FromLTRB(minX, minY, maxX, maxY);
        return true;
    }

    void LeaveEffects(in EffectsScope scope)
    {
        if (scope.PerspectiveLayerPushed) _dc?.PopLayer();
        if (scope.VisualSlotPushed)
        {
            _dc?.PopVisualSlot();
            _slotDepth--;
        }
        _cull = scope.Cull;
        if (scope.Transformed) _transformDepth--;
        if (!scope.Entered) return;
        _hitSpace = scope.Space;
        _hitClip = scope.HitClip;
        _hitClipShape = scope.HitClipShape;
    }

    readonly struct EffectsScope
    {
        public EffectsScope(HitSpace? space, Rect cull, Rect hitClip, in RoundRect hitClipShape, bool entered, bool transformed, bool perspectiveLayerPushed, bool visualSlotPushed = false)
        {
            Space = space;
            Cull = cull;
            HitClip = hitClip;
            HitClipShape = hitClipShape;
            Entered = entered;
            Transformed = transformed;
            PerspectiveLayerPushed = perspectiveLayerPushed;
            VisualSlotPushed = visualSlotPushed;
        }

        /// <summary>进入时增加了 <see cref="_transformDepth"/>。</summary>
        public bool Transformed { get; }

        /// <summary>进入时向 <see cref="DrawingContext"/> 压入了 <see cref="DrawOp.PushPerspectiveLayer"/>，离开时需配对 PopLayer。</summary>
        public bool PerspectiveLayerPushed { get; }

        /// <summary>进入时向 <see cref="DrawingContext"/> 压入了 <see cref="DrawOp.PushVisualSlot"/>，离开时需配对 PopVisualSlot。</summary>
        public bool VisualSlotPushed { get; }

        public HitSpace? Space { get; }
        public Rect Cull { get; }
        public Rect HitClip { get; }
        public RoundRect HitClipShape { get; }
        public bool Entered { get; }
    }

    /// <summary>
    /// 背景滤镜读取它下面已经画好的像素（不受裁剪限制）：损伤触及某个背景滤镜的读取范围时，整个读取范围都要重画，
    /// 否则局部重绘会读到上一帧（含元素自身）的像素。反复扩大直到稳定（损伤只增不减，至多每个背景滤镜一次）。
    /// </summary>
    void ExpandBackdropDamage()
    {
        if (_backdrops.Count == 0 || _damageAll) return;
        if (_backdrops.Count > 4096)
        {
            _damageAll = true;
            return;
        }
        for (int round = 0; round <= _backdrops.Count; round++)
        {
            bool changed = false;
            foreach (var (_, _, r) in _backdrops)
            {
                if (_damage.Width <= 0 && _damage.Height <= 0) return;
                if (!r.Intersects(_damage) || ContainsRect(_damage, r)) continue;
                _damage = Union(_damage, r);
                changed = true;
            }
            if (!changed) return;
        }
    }

    // ------------------------------------------------------------ 只改合成属性的样式变化

    /// <summary>本帧只改了合成属性（变换、不透明度、滤镜……）的盒：绘制前更新它们的墨迹（见 <see cref="OnCompositeOnlyChange"/>）。</summary>
    readonly List<RenderBox> _compositeChanged = new();

    /// <summary>
    /// 样式变化只涉及合成属性（变换类、opacity、filter、backdrop-filter、clip-path、mix-blend-mode）时：元素自己的录制单元不受影响
    /// （这些效果在单元之外施加，见 <see cref="PaintStackingContext"/>），所以不给元素打绘制脏标记，而是只作废外层的缓存（重新合成）、
    /// 把旧墨迹计入损伤，并在绘制前按新效果更新墨迹。返回 false 表示不适用（调用方按普通的绘制变化处理）。
    /// 不需要重新布局：<see cref="FrameTimings.LayoutRan"/> 为 false，元素的 DisplayList 被复用。
    /// </summary>
    bool OnCompositeOnlyChange(Element e, RenderBox box, ComputedStyle? old, ComputedStyle next)
    {
        if (!_incremental || old is null || e.Parent is null || !box.HasBox || box.Kind is BoxKind.Inline or BoxKind.AnonymousText) return false;
        if (!CompositeOnlyChange(old, next)) return false;
        QueueCompositeChange(e, box);
        return true;
    }

    void QueueCompositeChange(Element e, RenderBox box)
    {
        DamageBox(box);
        // 合成进父盒的录制单元：块中行内的块级盒的父元素是行内元素（没有盒），要作废最近的有盒的祖先
        var parent = e.Parent;
        while (parent?.Render is { Kind: BoxKind.Inline }) parent = parent.Parent;
        if (parent?.Render is { } pb) InvalidateCache(pb);
        _compositeChanged.Add(box);
        _scrollRepaint = true;   // 没有脏标记也要重画（与滚动的几何平移相同的机制；样式阶段在帧内，本帧就会绘制）
    }

    /// <summary>
    /// 两个计算样式是否只在合成属性上不同：其余分组的值相等（分组对象不一定共享，按值比较）、效果分组中的其他属性相等，
    /// 且变换分组或效果分组确实变了。
    /// </summary>
    static bool CompositeOnlyChange(ComputedStyle a, ComputedStyle b)
    {
        static bool Same<T>(T x, T y) where T : class, IEquatable<T> => ReferenceEquals(x, y) || x.Equals(y);
        if (!Same(a.BoxGroup, b.BoxGroup) || !Same(a.PositionGroup, b.PositionGroup) || !Same(a.FlexGroup, b.FlexGroup)
            || !Same(a.BorderGroup, b.BorderGroup) || !Same(a.BackgroundGroup, b.BackgroundGroup)
            || !Same(a.AnimationGroup, b.AnimationGroup) || !Same(a.BehaviorGroup, b.BehaviorGroup)
            || !Same(a.FontGroup, b.FontGroup) || !Same(a.TextGroup, b.TextGroup)
            || !Same(a.InteractionGroup, b.InteractionGroup) || !ReferenceEquals(a.CustomProperties, b.CustomProperties))
            return false;
        bool transform = !Same(a.TransformGroup, b.TransformGroup);
        if (transform && (a.Perspective != b.Perspective || !a.PerspectiveOrigin.Equals(b.PerspectiveOrigin) || a.TransformStyle != b.TransformStyle))
            return false;
        var x = a.EffectsGroup;
        var y = b.EffectsGroup;
        if (Same(x, y)) return transform;
        return x.BoxShadow.Equals(y.BoxShadow) && x.TextOverflow == y.TextOverflow && x.OutlineWidth.Equals(y.OutlineWidth)
               && x.OutlineStyle == y.OutlineStyle && x.OutlineColor.Equals(y.OutlineColor) && x.OutlineOffset.Equals(y.OutlineOffset)
               && x.ObjectFit == y.ObjectFit && x.ObjectPosition.Equals(y.ObjectPosition)
               && x.TextDecorationLine == y.TextDecorationLine && x.TextDecorationStyle == y.TextDecorationStyle
               && x.TextDecorationColor.Equals(y.TextDecorationColor) && x.TextDecorationThickness.Equals(y.TextDecorationThickness)
               && x.MaskImage.Equals(y.MaskImage) && x.MaskMode.Equals(y.MaskMode) && x.MaskRepeat == y.MaskRepeat && x.MaskPosition == y.MaskPosition
               && x.MaskClip.Equals(y.MaskClip) && x.MaskOrigin.Equals(y.MaskOrigin) && x.MaskSize == y.MaskSize
               && x.MaskComposite.Equals(y.MaskComposite) && x.MaskType == y.MaskType;
    }

    readonly HashSet<Element> _compositeParents = new();

    /// <summary>绘制前：只改了合成属性的盒按新效果更新墨迹（内容墨迹不变），祖先的墨迹按父节点去重后合并（避免同父多动画 O(N²)）。</summary>
    void ApplyCompositeChanges() => ApplyCompositeChanges(preparedTranslations: false);

    void ApplyCompositeChanges(bool preparedTranslations)
    {
        int count = _compositeChanged.Count;
        if (count == 0) return;
        if (count == 1)
        {
            var b = _compositeChanged[0];
            _compositeChanged.Clear();
            var e = b.Element;
            if (!e.IsAttached || !ReferenceEquals(e.Root, _root) || !b.HasBox) return;
            FinishCompositeInk(b, preparedTranslations);
            if (e.Parent is { } p) RecomputeInkUpward(p);
            return;
        }
        Element? singleParent = null;
        bool multiParent = false;
        for (int i = 0; i < count; i++)
        {
            var b = _compositeChanged[i];
            var e = b.Element;
            if (!e.IsAttached || !ReferenceEquals(e.Root, _root) || !b.HasBox) continue;
            FinishCompositeInk(b, preparedTranslations);
            if (e.Parent is { } p)
            {
                if (!multiParent)
                {
                    if (singleParent is null) singleParent = p;
                    else if (!ReferenceEquals(singleParent, p))
                    {
                        multiParent = true;
                        _compositeParents.Clear();
                        _compositeParents.Add(singleParent);
                        _compositeParents.Add(p);
                    }
                }
                else _compositeParents.Add(p);
            }
        }
        _compositeChanged.Clear();
        if (!multiParent)
        {
            if (singleParent is not null) RecomputeInkUpward(singleParent);
            return;
        }
        foreach (var p in _compositeParents) RecomputeInkUpward(p);
        _compositeParents.Clear();
    }

    void FinishCompositeInk(RenderBox box, bool preparedTranslations)
    {
        var ink = box.ContentInk;
        if (!preparedTranslations || _inlineFilterAtomics.Count != 0 || box.HasVisualMatrix)
        {
            FinishInk(box, ink);
            return;
        }
        // 预检已更新效果。保留原来 ContentInkLocal，避免再次进入完整的特效与 3D 检查。
        if (box.HasTransform && (ink.Width > 0 || ink.Height > 0)) ink = ink.TransformBounds(box.Transform);
        box.Ink = ink.IsFinite ? ink : Rect.FromLTRB(-1e7f, -1e7f, 1e7f, 1e7f);
    }

    // ------------------------------------------------------------ 命中测试

    readonly List<HitSpace> _spaceChain = new();

    /// <summary>
    /// 点是否通过命中表项所在空间链上的全部裁剪；<paramref name="local"/> 为点在表项空间中的坐标。
    /// 从最外层未求过的空间开始逐层求（显式列表，不递归：嵌套的变换可以很深），每个空间按查询序号缓存结果。
    /// </summary>
    bool PassesSpaces(HitSpace space, Point root, out Point local)
    {
        var chain = _spaceChain;
        chain.Clear();
        for (var s = space; s is not null && s.QueryId != _hitQuery; s = s.Parent) chain.Add(s);
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            var s = chain[i];
            bool inside = true;
            var p = root;
            if (s.Parent is { } parent)
            {
                inside = parent.Inside;
                p = parent.LocalPoint;
            }
            if (inside)
            {
                if (!s.ParentClip.Contains(p)) inside = false;
                else if (!s.ParentClipShape.IsRect && !Contains(s.ParentClipShape, p)) inside = false;
            }
            var lp = p;
            float hitZ = s.Parent?.HitZ ?? 0f;
            if (s.HasInverse3D)
            {
                if (inside)
                {
                    if (TryUnproject3D(in s.Transform3DRef, in s.Inverse3DRef, p, out lp, out float z))
                        hitZ = z;
                    else
                        inside = false;
                }
            }
            else if (s.HasInverse)
            {
                lp = Transform(p, s.Inverse);
            }
            if (inside && s.ClipPath is { } cp && !PathContains(cp, lp)) inside = false;
            s.QueryId = _hitQuery;
            s.LocalPoint = lp;
            s.Inside = inside;
            s.HitZ = hitZ;
        }
        chain.Clear();
        local = space.LocalPoint;
        return space.Inside;
    }

    /// <summary>点是否在路径内（按填充规则；曲线展平为折线）。</summary>
    internal static bool PathContains(VectorPath path, Point p)
    {
        if (!path.Bounds.Contains(p)) return false;
        int winding = 0;
        var verbs = path.Verbs;
        var pts = path.Points;
        int pi = 0;
        Point start = default, cur = default;
        bool open = false;
        void Edge(Point a, Point b)
        {
            if (a.Y <= p.Y)
            {
                if (b.Y > p.Y && Cross(a, b, p) > 0) winding++;
            }
            else if (b.Y <= p.Y && Cross(a, b, p) < 0) winding--;
        }
        for (int i = 0; i < verbs.Length; i++)
        {
            switch (verbs[i])
            {
                case PathVerb.Move:
                    if (open) Edge(cur, start);
                    start = cur = pts[pi++];
                    open = true;
                    break;
                case PathVerb.Line:
                {
                    var n = pts[pi++];
                    Edge(cur, n);
                    cur = n;
                    break;
                }
                case PathVerb.Quad:
                {
                    Point c = pts[pi], e = pts[pi + 1];
                    pi += 2;
                    var prev = cur;
                    for (int k = 1; k <= 16; k++)
                    {
                        float t = k / 16f, u = 1 - t;
                        var q = new Point(u * u * cur.X + 2 * u * t * c.X + t * t * e.X, u * u * cur.Y + 2 * u * t * c.Y + t * t * e.Y);
                        Edge(prev, q);
                        prev = q;
                    }
                    cur = e;
                    break;
                }
                case PathVerb.Cubic:
                {
                    Point c1 = pts[pi], c2 = pts[pi + 1], e = pts[pi + 2];
                    pi += 3;
                    var prev = cur;
                    for (int k = 1; k <= 16; k++)
                    {
                        float t = k / 16f, u = 1 - t;
                        float a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
                        var q = new Point(a * cur.X + b * c1.X + c * c2.X + d * e.X, a * cur.Y + b * c1.Y + c * c2.Y + d * e.Y);
                        Edge(prev, q);
                        prev = q;
                    }
                    cur = e;
                    break;
                }
                case PathVerb.Close:
                    if (open) Edge(cur, start);
                    cur = start;
                    open = false;
                    break;
            }
        }
        if (open) Edge(cur, start);
        return path.FillRule == FillRule.EvenOdd ? (winding & 1) != 0 : winding != 0;
    }

    static float Cross(Point a, Point b, Point p) => (b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y);

    // ------------------------------------------------------------ 输入相关的计算值

    /// <summary>
    /// 元素实际生效的 <c>user-select</c>（CSS UI 4）：<c>auto</c> 在可编辑元素（输入框）上为 <c>contain</c>，
    /// 否则取父元素的实际值为 <c>all</c> / <c>none</c> 时的值，其余为 <c>text</c>。文本选择与拖选的起点据此判断（<c>none</c> 不开始选择）。
    /// </summary>
    public CssUserSelect GetUsedUserSelect(Element element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        int steps = 0;
        for (var e = element.IsTextNode ? element.Parent : element; e is not null && ++steps <= MaxMapSteps; e = e.Parent)
        {
            var s = e.Render?.Style;
            if (s is null) continue;
            var v = s.UserSelect;
            if (v != CssUserSelect.Auto) return v;
            if (e is InputElement) return CssUserSelect.Contain;
            var parent = e.Parent?.Render?.Style;
            if (parent is null || parent.UserSelect is not (CssUserSelect.All or CssUserSelect.None or CssUserSelect.Auto)) return CssUserSelect.Text;
        }
        return CssUserSelect.Text;
    }

    /// <summary>
    /// 元素上触摸手势允许的操作（CSS <c>touch-action</c> 的实际值）：从元素到最近的可由用户滚动的容器（含，<c>overflow: hidden</c> 不算），各元素的取值求交
    /// （Pointer Events 3 §「Determining supported touch behavior」）。<c>auto</c> 为全部允许；结果含 <see cref="CssTouchAction.None"/> 时不做任何默认手势。
    /// </summary>
    public CssTouchAction GetEffectiveTouchAction(Element element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));
        const CssTouchAction all = CssTouchAction.PanX | CssTouchAction.PanY | CssTouchAction.PinchZoom;
        var allowed = all;
        int steps = 0;
        for (var e = element.IsTextNode ? element.Parent : element; e is not null && ++steps <= MaxMapSteps; e = e.Parent)
        {
            var s = e.Render?.Style;
            if (s is not null) allowed &= Normalize(s.TouchAction);
            if (allowed == 0) return CssTouchAction.None;
            if ((ScrollAxes(e) & (UserScrollX | UserScrollY)) != 0) break;
        }
        return allowed == all ? CssTouchAction.Auto : allowed;

        static CssTouchAction Normalize(CssTouchAction v)
        {
            if (v == CssTouchAction.Auto) return all;
            if ((v & CssTouchAction.None) != 0) return 0;
            if ((v & CssTouchAction.Manipulation) != 0) return all;
            var r = (CssTouchAction)0;
            if ((v & (CssTouchAction.PanX | CssTouchAction.PanLeft | CssTouchAction.PanRight)) != 0) r |= CssTouchAction.PanX;
            if ((v & (CssTouchAction.PanY | CssTouchAction.PanUp | CssTouchAction.PanDown)) != 0) r |= CssTouchAction.PanY;
            if ((v & CssTouchAction.PinchZoom) != 0) r |= CssTouchAction.PinchZoom;
            return r;
        }
    }

    // ------------------------------------------------------------ transform-style: preserve-3d 3D 渲染上下文

    /// <summary>3D 渲染上下文中收集到的一个参与平面（含投影后的屏幕多边形与深度信息，值类型零堆分配）。</summary>
    struct Plane3D
    {
        public RenderBox Box;
        public Matrix4x4 WorldTransform;
        public Matrix4x4 InverseHomography;
        public bool IsOwnPlane;
        public bool IsRoot;
        public int PaintOrder;
        public Rect ScreenBounds;
        public float CenterZ, MinZ, MaxZ;
        public Vector3 V0, V1, V2, V3, V4;
        public int VertexCount;

        public Vector3 GetVertex(int index) => index switch
        {
            0 => V0,
            1 => V1,
            2 => V2,
            3 => V3,
            _ => V4,
        };

        public void SetVertex(int index, Vector3 v)
        {
            switch (index)
            {
                case 0: V0 = v; break;
                case 1: V1 = v; break;
                case 2: V2 = v; break;
                case 3: V3 = v; break;
                default: V4 = v; break;
            }
        }
    }

    readonly Stack<List<Plane3D>> _plane3DPool = new();
    Plane3D[] _sortedPlanes3D = Array.Empty<Plane3D>();

    List<Plane3D> RentPlane3DList() => _plane3DPool.Count > 0 ? _plane3DPool.Pop() : new List<Plane3D>();

    void ReturnPlane3DList(List<Plane3D> list)
    {
        list.Clear();
        _plane3DPool.Push(list);
    }

    Matrix4x4 CachedBoxTransform(RenderBox b, ComputedStyle s)
    {
        EnsureEffects(b);
        return b.HasLocalTransform3D ? b.LocalTransform3D : Matrix4x4.Identity;
    }

    /// <summary>计算 3D 渲染上下文根的精确投影墨迹包围盒：沿 preserve-3d 树累积 4×4 矩阵并合并全部参与平面的投影包围盒。</summary>
    Rect Compute3DContextInk(RenderBox root)
    {
        var s = root.Style!;
        var world = HasTransformStyle(s) ? CachedBoxTransform(root, s) : Matrix4x4.Identity;
        if (TryGetParentPerspectiveStyle(root, out var pps, out var ppb) && CssTransforms.GetChildPerspective(pps!, ppb) is { } pm)
            world *= pm;
        if (!IsFinite(in world)) return default;
        var ink = Rect.Empty;
        Accumulate3DContextInk(root, in world, ref ink);
        return ink;
    }

    void Accumulate3DContextInk(RenderBox node, in Matrix4x4 world, ref Rect acc)
    {
        var s = node.Style!;
        double ownDet = HomographyDeterminant(in world);
        if (!(s.BackfaceVisibility == CssBackfaceVisibility.Hidden && IsBackface(in world, node.Border, ownDet)))
        {
            var own = OwnPlaneBounds(node);
            if (own.Width > 0 || own.Height > 0) acc = Union(acc, ProjectBounds4x4(own, in world));
        }

        var childBase = world;
        if (s.Perspective >= 0 && CssTransforms.GetChildPerspective(s, node.Border) is { } pm)
            childBase = pm * world;

        var ch = BoxChildrenOf(node.Element);
        for (int i = 0; i < ch.Count; i++)
            Accumulate3DChildInk(ch[i], in childBase, ref acc);
        var (before, after) = GetGenerated(node.Element);
        if (before is not null) Accumulate3DChildInk(before, in childBase, ref acc);
        if (after is not null) Accumulate3DChildInk(after, in childBase, ref acc);
        if (_markers.Count > 0 && GetMarker(node.Element) is { } marker)
            Accumulate3DChildInk(marker, in childBase, ref acc);
    }

    void Accumulate3DChildInk(Element e, in Matrix4x4 parentWorld, ref Rect acc)
    {
        var cb = e.Render;
        if (cb is null || !cb.HasBox || cb.Style is not { } cs || cb.Kind is BoxKind.Inline or BoxKind.AnonymousText) return;
        EnsureEffects(cb);
        var local = cb.HasLocalTransform3D ? cb.LocalTransform3D : Matrix4x4.Identity;
        var childWorld = local * parentWorld;
        if (!IsFinite(in childWorld)) return;
        if (UsedPreserve3D(cb))
        {
            Accumulate3DContextInk(cb, in childWorld, ref acc);
            return;
        }
        var geom = cb.ContentInk;
        if (geom.Width <= 0 && geom.Height <= 0) geom = cb.Border;
        if (cb.Filter is { } f) geom = InflateForFilter(f, geom);
        double detH = HomographyDeterminant(in childWorld);
        if (cs.BackfaceVisibility == CssBackfaceVisibility.Hidden && IsBackface(in childWorld, geom, detH)) return;
        if (geom.Width > 0 || geom.Height > 0) acc = Union(acc, ProjectBounds4x4(geom, in childWorld));
    }

    /// <summary>收集 <paramref name="node"/> 所在 3D 渲染上下文中的全部参与平面（按 CSS 层叠顺序编号）。</summary>
    void Collect3DPlanes(RenderBox node, in Matrix4x4 worldTransform, bool isRoot, List<Plane3D> planes, ref int order)
    {
        EnsureEffects(node);
        var s = node.Style!;
        if (IsFinite(in worldTransform) && !IsCompletelyBehindCamera(in worldTransform, node.Border))
        {
            if (TryInvertHomography(in worldTransform, out var ownInvH, out double ownDetH)
                && !(s.BackfaceVisibility == CssBackfaceVisibility.Hidden && IsBackface(in worldTransform, node.Border, ownDetH))
                && (HasOwnVisuals(node) || (s.Visibility == CssVisibility.Visible && s.Display != CssDisplay.Contents)))
            {
                if (TryBuildPlane(node, in worldTransform, in ownInvH, isOwnPlane: true, isRoot, order++, out var ownPlane))
                    planes.Add(ownPlane);
            }
        }

        var childBase = worldTransform;
        if (s.Perspective >= 0 && CssTransforms.GetChildPerspective(s, node.Border) is { } pm)
            childBase = pm * worldTransform;

        EnsureLayered(node);
        if (node.Negative is { } negative)
        {
            for (int i = 0; i < negative.Count; i++)
                Collect3DChild(negative[i].Box, in childBase, planes, ref order);
        }

        var scratch = RentOrderScratch();
        var ch = LayoutMapper.PaintOrder(node.Element, scratch);
        for (int i = 0; i < ch.Count; i++)
        {
            var cb = ch[i].Render;
            if (cb is null || !cb.HasBox || cb.Style is null || cb.Kind is BoxKind.AnonymousText or BoxKind.Inline) continue;
            if (IsLayered(cb)) continue;
            Collect3DChild(cb, in childBase, planes, ref order);
        }
        ReturnOrderScratch(scratch);

        if (node.Zero is { } zero)
        {
            for (int i = 0; i < zero.Count; i++)
                Collect3DChild(zero[i], in childBase, planes, ref order);
        }
        if (node.Positive is { } positive)
        {
            for (int i = 0; i < positive.Count; i++)
                Collect3DChild(positive[i].Box, in childBase, planes, ref order);
        }
    }

    void Collect3DChild(RenderBox child, in Matrix4x4 parentWorld, List<Plane3D> planes, ref int order)
    {
        var s = child.Style!;
        EnsureEffects(child);
        var local = child.HasLocalTransform3D ? child.LocalTransform3D : Matrix4x4.Identity;
        var childWorld = local * parentWorld;
        if (!IsFinite(in childWorld)) return;
        if (UsedPreserve3D(child))
        {
            Collect3DPlanes(child, in childWorld, isRoot: false, planes, ref order);
            return;
        }
        var geom = child.Border.Width > 0 && child.Border.Height > 0 ? child.Border : child.ContentInk;
        if (IsCompletelyBehindCamera(in childWorld, geom)) return;
        if (!TryInvertHomography(in childWorld, out var invH, out double detH)) return;
        if (s.BackfaceVisibility == CssBackfaceVisibility.Hidden && IsBackface(in childWorld, geom, detH)) return;
        if (TryBuildPlane(child, in childWorld, in invH, isOwnPlane: false, isRoot: false, order++, out var plane))
            planes.Add(plane);
    }

    static bool TryBuildPlane(RenderBox box, in Matrix4x4 m, in Matrix4x4 invH, bool isOwnPlane, bool isRoot, int paintOrder, out Plane3D plane)
    {
        const float NearW = 1e-4f;
        const float MaxCoord = 1e6f;
        plane = new Plane3D
        {
            Box = box,
            WorldTransform = m,
            InverseHomography = invH,
            IsOwnPlane = isOwnPlane,
            IsRoot = isRoot,
            PaintOrder = paintOrder,
        };

        var geom = box.Border.Width > 0 && box.Border.Height > 0 ? box.Border : box.ContentInk;
        if (geom.Width <= 0 && geom.Height <= 0)
        {
            float px = box.Border.X * m.M11 + box.Border.Y * m.M21 + m.M41;
            float py = box.Border.X * m.M12 + box.Border.Y * m.M22 + m.M42;
            float pz = box.Border.X * m.M13 + box.Border.Y * m.M23 + m.M43;
            float pw = box.Border.X * m.M14 + box.Border.Y * m.M24 + m.M44;
            if (pw <= NearW || !IsFinite(px) || !IsFinite(py) || !IsFinite(pz) || !IsFinite(pw)) return false;
            float sx = Math.Clamp(px / pw, -MaxCoord, MaxCoord);
            float sy = Math.Clamp(py / pw, -MaxCoord, MaxCoord);
            float sz = pz / pw;
            plane.ScreenBounds = new Rect(sx, sy, 0, 0);
            plane.CenterZ = plane.MinZ = plane.MaxZ = sz;
            plane.VertexCount = 0;
            return true;
        }

        Span<Vector4> corners = stackalloc Vector4[4];
        corners[0] = Project4(geom.Left, geom.Top, in m);
        corners[1] = Project4(geom.Right, geom.Top, in m);
        corners[2] = Project4(geom.Right, geom.Bottom, in m);
        corners[3] = Project4(geom.Left, geom.Bottom, in m);

        float minX = float.PositiveInfinity, minY = float.PositiveInfinity, minZ = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity, maxZ = float.NegativeInfinity;
        float sumZ = 0;
        int vc = 0;

        for (int i = 0; i < 4; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) & 3];
            bool aIn = a.W >= NearW;
            bool bIn = b.W >= NearW;
            if (aIn)
            {
                AddClipped(a.X / a.W, a.Y / a.W, a.Z / a.W, ref plane, ref vc, ref minX, ref minY, ref maxX, ref maxY, ref minZ, ref maxZ, ref sumZ);
            }
            if (aIn != bIn)
            {
                float dw = b.W - a.W;
                if (MathF.Abs(dw) > 1e-12f)
                {
                    float t = (NearW - a.W) / dw;
                    float ix = (a.X + (b.X - a.X) * t) / NearW;
                    float iy = (a.Y + (b.Y - a.Y) * t) / NearW;
                    float iz = (a.Z + (b.Z - a.Z) * t) / NearW;
                    AddClipped(ix, iy, iz, ref plane, ref vc, ref minX, ref minY, ref maxX, ref maxY, ref minZ, ref maxZ, ref sumZ);
                }
            }
        }
        if (vc == 0) return false;

        plane.VertexCount = vc;
        plane.ScreenBounds = Rect.FromLTRB(
            Math.Clamp(minX, -MaxCoord, MaxCoord),
            Math.Clamp(minY, -MaxCoord, MaxCoord),
            Math.Clamp(maxX, -MaxCoord, MaxCoord),
            Math.Clamp(maxY, -MaxCoord, MaxCoord));
        plane.MinZ = minZ;
        plane.MaxZ = maxZ;

        // 优先取矩形中心投影后的精确深度；中心落在近平面之后时取裁剪顶点的平均深度
        float cx = geom.Left + geom.Width * 0.5f;
        float cy = geom.Top + geom.Height * 0.5f;
        float cpw = cx * m.M14 + cy * m.M24 + m.M44;
        if (cpw >= NearW)
        {
            float cpz = cx * m.M13 + cy * m.M23 + m.M43;
            plane.CenterZ = IsFinite(cpz / cpw) ? cpz / cpw : sumZ / vc;
        }
        else
        {
            plane.CenterZ = sumZ / vc;
        }
        return true;

        static Vector4 Project4(float x, float y, in Matrix4x4 m) => new(
            x * m.M11 + y * m.M21 + m.M41,
            x * m.M12 + y * m.M22 + m.M42,
            x * m.M13 + y * m.M23 + m.M43,
            x * m.M14 + y * m.M24 + m.M44);

        static void AddClipped(float x, float y, float z, ref Plane3D p, ref int vc,
            ref float minX, ref float minY, ref float maxX, ref float maxY, ref float minZ, ref float maxZ, ref float sumZ)
        {
            if (!IsFinite(x) || !IsFinite(y) || !IsFinite(z) || vc >= 5) return;
            p.SetVertex(vc++, new Vector3(x, y, z));
            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x > maxX) maxX = x;
            if (y > maxY) maxY = y;
            if (z < minZ) minZ = z;
            if (z > maxZ) maxZ = z;
            sumZ += z;
        }
    }

    static bool EvaluatePlaneZ(in Plane3D plane, float sx, float sy, out float z)
    {
        var inv = plane.InverseHomography;
        float u = sx * inv.M11 + sy * inv.M21 + inv.M41;
        float v = sx * inv.M12 + sy * inv.M22 + inv.M42;
        float t = sx * inv.M14 + sy * inv.M24 + inv.M44;
        if (MathF.Abs(t) <= 1e-7f)
        {
            z = 0;
            return false;
        }
        float lx = u / t, ly = v / t;
        var m = plane.WorldTransform;
        float pw = lx * m.M14 + ly * m.M24 + m.M44;
        if (pw <= 1e-4f || !IsFinite(lx) || !IsFinite(ly) || !IsFinite(pw))
        {
            z = 0;
            return false;
        }
        float pz = lx * m.M13 + ly * m.M23 + m.M43;
        z = pz / pw;
        return IsFinite(z);
    }

    /// <summary>
    /// 判断两个屏幕包围盒相交的 3D 平面前后遮挡关系：返回 -1 表示 a 严格在 b 之后（应先画 a），+1 表示 b 严格在 a 之后，0 表示无关/共面。
    /// </summary>
    static int ComparePlaneOcclusion(in Plane3D a, in Plane3D b)
    {
        if (!a.ScreenBounds.Intersects(b.ScreenBounds)) return 0;
        const float ZEps = 1e-3f;
        if (a.MaxZ <= b.MinZ - ZEps) return -1;
        if (b.MaxZ <= a.MinZ - ZEps) return 1;

        // 平面前后测试：检查 b 的全部顶点相对于平面 a 的深度差
        if (b.VertexCount > 0)
        {
            bool allInFront = true, allBehind = true, anyStrongFront = false, anyStrongBehind = false;
            for (int i = 0; i < b.VertexCount; i++)
            {
                var v = b.GetVertex(i);
                if (!EvaluatePlaneZ(in a, v.X, v.Y, out float az))
                {
                    allInFront = allBehind = false;
                    break;
                }
                float diff = v.Z - az;
                if (diff < -ZEps) { allInFront = false; anyStrongBehind = true; }
                else if (diff > ZEps) { allBehind = false; anyStrongFront = true; }
            }
            if (allInFront && anyStrongFront) return -1;
            if (allBehind && anyStrongBehind) return 1;
        }

        // 对称测试：检查 a 的全部顶点相对于平面 b 的深度差
        if (a.VertexCount > 0)
        {
            bool allInFront = true, allBehind = true, anyStrongFront = false, anyStrongBehind = false;
            for (int i = 0; i < a.VertexCount; i++)
            {
                var v = a.GetVertex(i);
                if (!EvaluatePlaneZ(in b, v.X, v.Y, out float bz))
                {
                    allInFront = allBehind = false;
                    break;
                }
                float diff = v.Z - bz;
                if (diff < -ZEps) { allInFront = false; anyStrongBehind = true; }
                else if (diff > ZEps) { allBehind = false; anyStrongFront = true; }
            }
            if (allBehind && anyStrongBehind) return -1;
            if (allInFront && anyStrongFront) return 1;
        }

        // 兜底：比较屏幕相交区域中心点的深度
        var overlap = a.ScreenBounds.Intersect(b.ScreenBounds);
        float ox = overlap.Left + overlap.Width * 0.5f;
        float oy = overlap.Top + overlap.Height * 0.5f;
        if (EvaluatePlaneZ(in a, ox, oy, out float oaz) && EvaluatePlaneZ(in b, ox, oy, out float obz))
        {
            if (oaz < obz - ZEps) return -1;
            if (oaz > obz + ZEps) return 1;
        }
        return 0;
    }

    /// <summary>
    /// 按相机空间深度由远到近排序参与平面：先按 (CenterZ, PaintOrder) 稳定排序，若深度区间互不重叠直接 O(n) 返回，
    /// 否则对屏幕相交平面执行前后测试与零堆分配拓扑精排（遇环安全回退）。
    /// </summary>
    void Sort3DPlanes(List<Plane3D> planes)
    {
        int n = planes.Count;
        if (n <= 1) return;

        planes.Sort(static (a, b) =>
        {
            float dz = a.CenterZ - b.CenterZ;
            if (MathF.Abs(dz) > 1e-4f) return dz < 0 ? -1 : 1;
            return a.PaintOrder.CompareTo(b.PaintOrder);
        });

        if (n > 128) return;

        // O(n) 快路径：若按 CenterZ 排好后各平面的 Z 区间互不重叠（每一项 MinZ >= 前序最大 MaxZ），
        // 画家顺序已严格唯一，直接跳过 O(n²) 拓扑精排
        const float ZEps = 1e-3f;
        float runningMaxZ = planes[0].MaxZ;
        bool anyZOverlap = false;
        for (int i = 1; i < n; i++)
        {
            var pi = planes[i];
            if (pi.MinZ < runningMaxZ - ZEps)
            {
                anyZOverlap = true;
                break;
            }
            if (pi.MaxZ > runningMaxZ) runningMaxZ = pi.MaxZ;
        }
        if (!anyZOverlap) return;

        // 对中小型 3D 场景（翻转卡片、立方体、轮播等）按平面前后关系做零堆分配拓扑排序，避免非传递比较破坏快排稳定性
        Span<int> inDegree = stackalloc int[n];
        Span<ulong> adjLo = stackalloc ulong[n];
        Span<ulong> adjHi = stackalloc ulong[n];
        inDegree.Clear();
        adjLo.Clear();
        adjHi.Clear();
        bool hasConstraint = false;

        for (int i = 0; i < n; i++)
        {
            var pi = planes[i];
            for (int j = i + 1; j < n; j++)
            {
                var pj = planes[j];
                int rel = ComparePlaneOcclusion(in pi, in pj);
                if (rel < 0)
                {
                    if (j < 64) adjLo[i] |= 1UL << j; else adjHi[i] |= 1UL << (j - 64);
                    inDegree[j]++;
                    hasConstraint = true;
                }
                else if (rel > 0)
                {
                    if (i < 64) adjLo[j] |= 1UL << i; else adjHi[j] |= 1UL << (i - 64);
                    inDegree[i]++;
                    hasConstraint = true;
                }
            }
        }
        if (!hasConstraint) return;

        Span<bool> used = stackalloc bool[n];
        used.Clear();
        if (_sortedPlanes3D.Length < n)
            _sortedPlanes3D = new Plane3D[Math.Max(n, 32)];
        var sorted = _sortedPlanes3D;

        for (int step = 0; step < n; step++)
        {
            int pick = -1;
            for (int i = 0; i < n; i++)
            {
                if (!used[i] && inDegree[i] == 0) { pick = i; break; }
            }
            if (pick < 0)
            {
                for (int i = 0; i < n; i++)
                {
                    if (!used[i]) { pick = i; break; }
                }
            }
            used[pick] = true;
            sorted[step] = planes[pick];
            ulong lo = adjLo[pick], hi = adjHi[pick];
            for (int k = 0; k < n; k++)
            {
                bool edge = k < 64 ? ((lo >> k) & 1UL) != 0 : ((hi >> (k - 64)) & 1UL) != 0;
                if (edge) inDegree[k]--;
            }
        }
        for (int i = 0; i < n; i++) planes[i] = sorted[i];
        Array.Clear(sorted, 0, n);
    }

    bool HasOwnVisuals(RenderBox b)
    {
        var s = b.Style;
        if (s is null || s.Display == CssDisplay.Contents || s.Visibility != CssVisibility.Visible) return false;
        if (!s.ResolveColor(s.BackgroundColor).IsTransparent || !s.BackgroundImage.IsNone || !s.BoxShadow.IsNone || BoxPainter.HasBorderImage(s))
            return true;
        if (!BoxPainter.GetBorderWidths(s, _scale).IsZero) return true;
        if (s.OutlineStyle is not (CssLineStyle.None or CssLineStyle.Hidden) && s.OutlineWidth > 0) return true;
        var ch = BoxChildrenOf(b.Element);
        for (int i = 0; i < ch.Count; i++)
            if (ch[i].Render is { HasBox: true, Kind: BoxKind.AnonymousText }) return true;
        return false;
    }

    Rect OwnPlaneBounds(RenderBox b)
    {
        var r = OwnInk(b);
        var ch = BoxChildrenOf(b.Element);
        for (int i = 0; i < ch.Count; i++)
            if (ch[i].Render is { HasBox: true, Kind: BoxKind.AnonymousText } ab)
                r = Union(r, OwnInk(ab));
        return r;
    }

    /// <summary>绘制一个 3D 渲染上下文根：收集并按深度排序全部参与平面，逐一经 <see cref="DrawingContext.PushPerspectiveLayer"/> 录制。</summary>
    void Paint3DRenderingContextBody(RenderBox root, bool isRoot)
    {
        var savedSpace = _hitSpace;
        var savedCull = _cull;
        var savedHitClip = _hitClip;
        var savedHitClipShape = _hitClipShape;
        var savedScope = _clipScope;

        var s = root.Style!;
        var rootWorld = HasTransformStyle(s) ? CachedBoxTransform(root, s) : Matrix4x4.Identity;
        if (TryGetParentPerspectiveStyle(root, out var pps, out var ppb) && CssTransforms.GetChildPerspective(pps!, ppb) is { } pm)
            rootWorld *= pm;

        var planes = RentPlane3DList();
        try
        {
            int order = 0;
            if (IsFinite(in rootWorld))
                Collect3DPlanes(root, in rootWorld, isRoot, planes, ref order);

            if (planes.Count == 0) return;

            Sort3DPlanes(planes);

            int context3DId = ++_next3DContextId;
            _has3DHits = true;
            _absoluteContentSerial++;
            _transformDepth++;
            _clipScope = root.Element;
            try
            {
                for (int i = 0; i < planes.Count; i++)
                    Paint3DPlane(planes[i], context3DId, savedSpace, savedHitClip, in savedHitClipShape);
            }
            finally
            {
                _transformDepth--;
            }
        }
        finally
        {
            ReturnPlane3DList(planes);
            _hitSpace = savedSpace;
            _cull = savedCull;
            _hitClip = savedHitClip;
            _hitClipShape = savedHitClipShape;
            _clipScope = savedScope;
        }
    }

    void Paint3DPlane(in Plane3D plane, int context3DId, HitSpace? rootSpace, Rect rootHitClip, in RoundRect rootHitClipShape)
    {
        var b = plane.Box;
        var s = b.Style!;
        if (plane.IsOwnPlane)
        {
            _hitSpace = b.Reuse3DHitSpace(rootSpace, in plane.WorldTransform, in plane.InverseHomography, context3DId, rootHitClip, in rootHitClipShape, null);
            _hitClip = s_noClip;
            _hitClipShape = default;
            _cull = s_noClip;
            if (HasOwnVisuals(b))
            {
                bool pushed = false;
                if (_suppress == 0 && _dc is { } dc)
                {
                    var bounds = OwnPlaneBounds(b);
                    if (bounds.Width <= 0 && bounds.Height <= 0) bounds = b.Border;
                    dc.PushPerspectiveLayer(plane.WorldTransform, new LayerOptions(1f, BlendMode.SrcOver, bounds),
                        s.BackfaceVisibility == CssBackfaceVisibility.Hidden);
                    pushed = true;
                }
                try
                {
                    PaintDecorations(b, plane.IsRoot);
                    var ch = BoxChildrenOf(b.Element);
                    for (int i = 0; i < ch.Count; i++)
                        if (ch[i].Render is { HasBox: true, Kind: BoxKind.AnonymousText } ab)
                            PaintParagraph(ab, s);
                    PaintOutline(b);
                }
                finally
                {
                    if (pushed) _dc?.PopLayer();
                }
            }
            else if (s.Visibility == CssVisibility.Visible && s.Display != CssDisplay.Contents)
            {
                var shape = plane.IsRoot ? new RoundRect(new Rect(0, 0, _viewport.Width, _viewport.Height), 0) : BoxPainter.OuterShape(s, b.Border);
                AddHit(b.Element, in shape, s.PointerEvents == CssPointerEvents.None);
            }
            return;
        }

        EnsureEffects(b);
        bool hiddenOpacity = s.Opacity <= 0;
        bool pushedPerspective = false;
        bool pushedInnerGroup = false;
        _hitSpace = b.Reuse3DHitSpace(rootSpace, in plane.WorldTransform, in plane.InverseHomography, context3DId, rootHitClip, in rootHitClipShape, b.ClipPath);
        _hitClip = s_noClip;
        _hitClipShape = default;
        _cull = s_noClip;

        if (hiddenOpacity)
        {
            _suppress++;
        }
        else if (_suppress == 0 && _dc is { } dc)
        {
            var bounds = RecordLayerInk(b);
            if (bounds.Width <= 0 && bounds.Height <= 0) bounds = b.Border;
            if (b.Filter is { } flt) bounds = InflateForFilter(flt, bounds);
            var blend = ToBlendMode(s.MixBlendMode);
            float opacity = Math.Min(1f, Math.Max(0f, s.Opacity));
            dc.PushPerspectiveLayer(plane.WorldTransform, new LayerOptions(opacity, blend, bounds),
                s.BackfaceVisibility == CssBackfaceVisibility.Hidden);
            pushedPerspective = true;
        }

        try
        {
            if (b.ClipPath is { } cp) _dc?.ClipPath(cp);
            if (b.BackdropFilter is { } backdrop && !hiddenOpacity && _suppress == 0 && s.Visibility == CssVisibility.Visible)
            {
                var shape = BoxPainter.OuterShape(s, b.Border);
                _dc?.DrawBackdrop(shape, backdrop, Math.Min(1, s.Opacity));
                var read = InflateForFilter(backdrop, shape.Rect);
                if (b.ClipPath is { } cp2) read = read.Intersect(InflateForFilter(backdrop, cp2.Bounds));
                AddBackdrop(b.Element, read);
            }
            if (!hiddenOpacity && (b.Filter is not null || !s.MaskImage.IsNone))
            {
                if (_suppress == 0) _dc?.PushLayer(new LayerOptions(1f, BlendMode.SrcOver, LayerInkBounds(b), b.Filter));
                pushedInnerGroup = true;
            }
            if (IsStackingContext(b)) PaintContextBody(b, isRoot: false, escape: false, group: false);
            else PaintElementBody(b);
        }
        finally
        {
            if (pushedInnerGroup && _suppress == 0 && _dc is { } dcEnd)
            {
                if (!s.MaskImage.IsNone)
                {
                    var images = BackgroundImagesFor(b, s);
                    var bg = new BackgroundContext(LocalContentRect(b), images, _cull);
                    float rootFontSize = _root?.RootElement.Render?.Style?.FontSize ?? s.FontSize;
                    var lengths = new LengthContext(s.FontSize, rootFontSize, _engine.Environment);
                    BoxPainter.PaintCssMask(dcEnd, s, BoxPainter.OuterShape(s, b.Border), BoxPainter.GetBorderWidths(s, _scale),
                        _scale, bg, LayerInkBounds(b), lengths);
                }
                dcEnd.PopLayer();
            }
            if (hiddenOpacity) _suppress--;
            if (pushedPerspective) _dc?.PopLayer();
        }
    }
}
