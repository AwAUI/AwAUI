using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace AwAUI.Graphics;

/// <summary>混合模式：CSS 的 mix-blend-mode 全集 + 常用的 Porter-Duff 模式。</summary>
public enum BlendMode : byte
{
    SrcOver, Src, Clear, DstIn, DstOut, Plus,
    Multiply, Screen, Overlay, Darken, Lighten, ColorDodge, ColorBurn, HardLight, SoftLight,
    Difference, Exclusion, Hue, Saturation, Color, Luminosity,
    SrcIn, SrcOut, SrcAtop, DstOver, DstAtop, Xor,
}

/// <summary>画刷（或内联纯色）+ 混合模式 + 抗锯齿（零装箱 C# 15 自定义联合体）。不可变。</summary>
[Union]
public readonly struct Paint : IUnion
{
    const byte TagEmpty = 0;
    const byte TagColor = 1;
    const byte TagBrush = 2;

    readonly Brush? _brush;
    readonly Color _color;
    readonly BlendMode _blendMode;
    readonly byte _tag;
    readonly bool _antiAlias;

    public Paint(Color color)
    {
        _brush = null;
        _color = color;
        _blendMode = BlendMode.SrcOver;
        _tag = TagColor;
        _antiAlias = true;
    }

    public Paint(Brush brush)
    {
        _brush = brush ?? throw new ArgumentNullException(nameof(brush));
        _color = brush is SolidColorBrush s ? s.Color : default;
        _blendMode = BlendMode.SrcOver;
        _tag = TagBrush;
        _antiAlias = true;
    }

    public Paint(Brush brush, BlendMode blendMode = BlendMode.SrcOver, bool antiAlias = true)
    {
        _brush = brush ?? throw new ArgumentNullException(nameof(brush));
        _color = brush is SolidColorBrush s ? s.Color : default;
        _blendMode = blendMode;
        _tag = TagBrush;
        _antiAlias = antiAlias;
    }

    public Paint(Color color, BlendMode blendMode = BlendMode.SrcOver, bool antiAlias = true)
    {
        _brush = null;
        _color = color;
        _blendMode = blendMode;
        _tag = TagColor;
        _antiAlias = antiAlias;
    }

    public bool HasValue => _tag != TagEmpty;

    public object? Value => _tag switch
    {
        TagColor => _color,
        TagBrush => _brush,
        _ => null,
    };

    public bool TryGetValue(out Color color)
    {
        if (_tag == TagColor) { color = _color; return true; }
        color = default;
        return false;
    }

    public bool TryGetValue(out Brush brush)
    {
        if (_tag == TagBrush) { brush = _brush!; return true; }
        brush = null!;
        return false;
    }

    /// <summary>纯色快速提取（内联 <see cref="Color"/> 或 <see cref="SolidColorBrush"/> 均无需分配即可取得颜色）。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetSolidColor(out Color color)
    {
        if (_tag == TagColor) { color = _color; return true; }
        if (_brush is SolidColorBrush s) { color = s.Color; return true; }
        color = default;
        return false;
    }

    public Brush Brush => _brush ?? (_tag == TagColor ? new SolidColorBrush(_color) : throw new InvalidOperationException("Paint is uninitialized."));
    public BlendMode BlendMode => _blendMode;
    public bool AntiAlias => _antiAlias;

    public static implicit operator Paint(Color color) => new(color);
    public static implicit operator Paint(Brush? brush) => brush is null ? default : new(brush);
}

/// <summary>
/// 抗锯齿边缘的覆盖度补偿（可选，默认关闭），用于小尺寸、细描边的矢量图标。覆盖度仍在 sRGB 编码值上混合，
/// 这里只调整部分覆盖像素的覆盖度，使结果向线性光混合靠近；全覆盖与零覆盖像素不变。
/// </summary>
public enum EdgeCompensation : byte
{
    /// <summary>不补偿（默认）。</summary>
    None,

    /// <summary>
    /// 按前景色亮度（sRGB 编码值的加权和）决定：不高于 0.40 按 <see cref="DarkOnLight"/>，不低于 0.75 按 <see cref="LightOnDark"/>，
    /// 介于两者之间以及非纯色画刷不补偿。录制时看不到背景，深色图标画在更深的背景上时应显式指定方向。
    /// </summary>
    Auto,

    /// <summary>深色前景、浅色背景：降低部分覆盖度，边缘变亮、变细。</summary>
    DarkOnLight,

    /// <summary>浅色前景、深色背景：提高部分覆盖度，边缘变亮、变粗。</summary>
    LightOnDark,
}

public enum StrokeCap : byte { Butt, Round, Square }
public enum StrokeJoin : byte { Miter, Round, Bevel }

/// <summary>描边参数。不可变。</summary>
public sealed class Stroke
{
    public Stroke(float width, StrokeCap cap = StrokeCap.Butt, StrokeJoin join = StrokeJoin.Miter,
        float miterLimit = 4f, IReadOnlyList<float>? dashes = null, float dashOffset = 0)
    {
        Width = width;
        Cap = cap;
        Join = join;
        MiterLimit = Math.Max(1f, miterLimit);
        if (dashes is { Count: > 0 })
        {
            // SVG 规则：奇数个时重复一遍；全为 0 或含负数时视为无虚线
            var list = new List<float>(dashes);
            if (list.Count % 2 == 1) list.AddRange(dashes);
            float sum = 0;
            bool valid = true;
            foreach (var d in list) { if (d < 0) valid = false; sum += d; }
            if (valid && sum > 0) Dashes = list.ToArray();
        }
        DashOffset = dashOffset;
    }

    public float Width { get; }
    public StrokeCap Cap { get; }
    public StrokeJoin Join { get; }
    public float MiterLimit { get; }
    public IReadOnlyList<float>? Dashes { get; }
    public float DashOffset { get; }

    /// <summary>描边相对于几何的最大外扩距离（保守），用于包围盒。</summary>
    public float Outset
    {
        get
        {
            float hw = Width * 0.5f;
            float f = 1f;
            if (Join == StrokeJoin.Miter) f = Math.Max(f, MiterLimit);
            if (Cap == StrokeCap.Square) f = Math.Max(f, 1.4142136f);
            return hw * f;
        }
    }
}

/// <summary>盒阴影（CSS box-shadow）。</summary>
public readonly struct BoxShadow
{
    public BoxShadow(float offsetX, float offsetY, float blur, float spread, Color color, bool inset = false)
    {
        OffsetX = offsetX; OffsetY = offsetY; Blur = Math.Max(0, blur); Spread = spread; Color = color; Inset = inset;
    }

    public float OffsetX { get; }
    public float OffsetY { get; }

    /// <summary>CSS 模糊半径；对应高斯标准差 σ = Blur / 2。</summary>
    public float Blur { get; }
    public float Spread { get; }
    public Color Color { get; }
    public bool Inset { get; }
}

/// <summary>离屏图层参数（组透明度、混合模式、滤镜）。</summary>
public readonly struct LayerOptions
{
    public LayerOptions(float opacity, BlendMode blendMode = BlendMode.SrcOver, Rect? bounds = null)
    {
        Opacity = opacity; BlendMode = blendMode; Bounds = bounds; Filter = null;
    }

    /// <summary>带滤镜的图层：组内容先经 <paramref name="filter"/> 处理，再以不透明度与混合模式合成。</summary>
    public LayerOptions(float opacity, BlendMode blendMode, Rect? bounds, Filter? filter)
    {
        Opacity = opacity; BlendMode = blendMode; Bounds = bounds; Filter = filter is { IsEmpty: false } ? filter : null;
    }

    public float Opacity { get; }
    public BlendMode BlendMode { get; }

    /// <summary>
    /// 图层内容的范围提示（局部坐标）。为空表示不限制。有滤镜时它是滤镜的输入范围：范围之外的内容不参与滤镜
    /// （滤镜的输出可以超出它，最多到 <see cref="Graphics.Filter.Inflate"/> 的范围）。
    /// </summary>
    public Rect? Bounds { get; }

    /// <summary>
    /// 作用于组内容的滤镜（CSS <c>filter</c>；空链等于 null）。有滤镜的图层总是离屏：内容在不受外层裁剪限制的离屏表面上绘制
    /// （模糊需要裁剪区之外的像素），滤镜之后再以外层裁剪合成。见 design/13 的 PushLayer。
    /// </summary>
    public Filter? Filter { get; }
}
