using System;
using System.Collections.Generic;
using System.Numerics;

namespace AwAUI.Graphics;

/// <summary>画刷封闭基类。全部不可变。</summary>
public closed class Brush
{
}

public sealed class SolidColorBrush : Brush
{
    public SolidColorBrush(Color color) => Color = color;
    public Color Color { get; }
}

public readonly struct GradientStop
{
    public GradientStop(float offset, Color color) { Offset = offset; Color = color; }
    public float Offset { get; }
    public Color Color { get; }
}

/// <summary>渐变在 [0,1] 之外的扩展方式。</summary>
public enum SpreadMode : byte { Pad, Repeat, Reflect }

public closed class GradientBrush : Brush
{
    readonly GradientStop[] _stops;

    protected GradientBrush(ReadOnlySpan<GradientStop> stops, SpreadMode spread, Matrix3x2 transform)
    {
        if (stops.Length == 0) throw new ArgumentException("Gradient requires at least one stop.", nameof(stops));
        var s = new GradientStop[stops.Length];
        float last = float.MinValue;
        bool allOpaque = true;
        for (int i = 0; i < s.Length; i++)
        {
            var stop = stops[i];
            float o = stop.Offset;
            if (float.IsNaN(o)) o = i == 0 ? 0 : last;
            o = Math.Max(o, last);
            var c = stop.Color;
            if (c.A < 1f) allOpaque = false;
            s[i] = new GradientStop(o, c);
            last = o;
        }
        _stops = s;
        AllStopsOpaque = allOpaque;
        Spread = spread;
        Transform = transform;
    }

    protected GradientBrush(IReadOnlyList<GradientStop> stops, SpreadMode spread, Matrix3x2 transform)
    {
        if (stops.Count == 0) throw new ArgumentException("Gradient requires at least one stop.", nameof(stops));
        // 按 CSS 规则修正色标：偏移单调不减。NaN 偏移视为与前一个色标相同（第一个为 0）：
        // Math.Max 会传播 NaN，不处理的话一个 NaN 会让其后全部色标变成 NaN
        var s = new GradientStop[stops.Count];
        float last = float.MinValue;
        bool allOpaque = true;
        for (int i = 0; i < s.Length; i++)
        {
            var stop = stops[i];
            float o = stop.Offset;
            if (float.IsNaN(o)) o = i == 0 ? 0 : last;
            o = Math.Max(o, last);
            var c = stop.Color;
            if (c.A < 1f) allOpaque = false;
            s[i] = new GradientStop(o, c);
            last = o;
        }
        _stops = s;
        AllStopsOpaque = allOpaque;
        Spread = spread;
        Transform = transform;
    }

    public IReadOnlyList<GradientStop> Stops => _stops;

    /// <summary>修正后色标的连续只读切片（渲染热路径零虚调用访问）。</summary>
    public ReadOnlySpan<GradientStop> StopsSpan => _stops;

    /// <summary>所有色标的 alpha 分量是否均不低于 1（不透明渐变快路径判定）。</summary>
    public bool AllStopsOpaque { get; }

    public SpreadMode Spread { get; }

    /// <summary>渐变空间到绘制局部空间的附加变换。</summary>
    public Matrix3x2 Transform { get; }
}

public sealed class LinearGradientBrush : GradientBrush
{
    public LinearGradientBrush(Point start, Point end, ReadOnlySpan<GradientStop> stops,
        SpreadMode spread = SpreadMode.Pad, Matrix3x2? transform = null)
        : base(stops, spread, transform ?? Matrix3x2.Identity)
    {
        Start = start;
        End = end;
    }

    public LinearGradientBrush(Point start, Point end, IReadOnlyList<GradientStop> stops,
        SpreadMode spread = SpreadMode.Pad, Matrix3x2? transform = null)
        : base(stops, spread, transform ?? Matrix3x2.Identity)
    {
        Start = start;
        End = end;
    }

    public Point Start { get; }
    public Point End { get; }
}

/// <summary>
/// 径向渐变。简单形式：t = 到 <see cref="Center"/> 的距离 / <see cref="Radius"/>。
/// <para>
/// 带焦点的形式（双点锥形渐变，与 Canvas 2D 的 <c>createRadialGradient(fx, fy, fr, cx, cy, r)</c>、SVG 2 的 fx/fy/fr 相同）：
/// 起始圆（<see cref="FocalPoint"/>，<see cref="FocalRadius"/>）对应 t = 0，结束圆（<see cref="Center"/>，<see cref="Radius"/>）对应 t = 1，
/// 中间的圆心与半径随 t 线性插值。像素取「经过它且半径 ≥ 0 的圆」中最大的 t，再按扩展模式映射；没有这样的圆的像素不绘制（透明）。
/// 焦点在结束圆之外时结果是一个锥形（SVG 1.1 会把焦点移到圆上，那是标记语言一侧的规则）。两个圆完全相同时什么都不画。
/// </para>
/// </summary>
public sealed class RadialGradientBrush : GradientBrush
{
    public RadialGradientBrush(Point center, float radius, ReadOnlySpan<GradientStop> stops,
        SpreadMode spread = SpreadMode.Pad, Matrix3x2? transform = null)
        : this(center, radius, center, 0, stops, spread, transform)
    {
    }

    public RadialGradientBrush(Point center, float radius, Point focalPoint, float focalRadius, ReadOnlySpan<GradientStop> stops,
        SpreadMode spread = SpreadMode.Pad, Matrix3x2? transform = null)
        : base(stops, spread, transform ?? Matrix3x2.Identity)
    {
        Center = center;
        Radius = radius;
        FocalPoint = focalPoint;
        FocalRadius = focalRadius > 0 ? focalRadius : 0;
    }

    public RadialGradientBrush(Point center, float radius, IReadOnlyList<GradientStop> stops,
        SpreadMode spread = SpreadMode.Pad, Matrix3x2? transform = null)
        : this(center, radius, center, 0, stops, spread, transform)
    {
    }

    /// <param name="focalPoint">起始圆（t = 0）的圆心。</param>
    /// <param name="focalRadius">起始圆的半径；负值与 NaN 按 0 处理。</param>
    public RadialGradientBrush(Point center, float radius, Point focalPoint, float focalRadius, IReadOnlyList<GradientStop> stops,
        SpreadMode spread = SpreadMode.Pad, Matrix3x2? transform = null)
        : base(stops, spread, transform ?? Matrix3x2.Identity)
    {
        Center = center;
        Radius = radius;
        FocalPoint = focalPoint;
        FocalRadius = focalRadius > 0 ? focalRadius : 0;
    }

    /// <summary>结束圆（t = 1）的圆心。</summary>
    public Point Center { get; }

    /// <summary>结束圆的半径。</summary>
    public float Radius { get; }

    /// <summary>起始圆（t = 0）的圆心；简单径向渐变时等于 <see cref="Center"/>。</summary>
    public Point FocalPoint { get; }

    /// <summary>起始圆的半径；简单径向渐变时为 0。</summary>
    public float FocalRadius { get; }

    /// <summary>是否为带焦点的双点锥形渐变（焦点不在圆心，或起始圆半径不为 0）。</summary>
    public bool HasFocus =>
        !(FocalPoint.X.Equals(Center.X) && FocalPoint.Y.Equals(Center.Y)) || FocalRadius != 0;   // Equals：NaN 圆心的简单形式仍是简单形式
}

/// <summary>
/// 锥形渐变：u = 自起始角顺时针转过的角度 / 360°（∈ [0, 1)），t = (u − <see cref="SweepStart"/>) / (<see cref="SweepEnd"/> − <see cref="SweepStart"/>)，
/// 再按 <see cref="GradientBrush.Spread"/> 映射到 [0, 1] 查色标。默认区间 [0, 1] 时 t = u。
/// <para>
/// 区间用来表达 CSS 的锥形渐变（与 Skia 的 sweep gradient 的 startAngle / endAngle 相同）：色标位置可以落在整圈之外（负角度、超过 360°），
/// 色标按 [首色标, 末色标] 归一化后给出对应的区间；<c>repeating-conic-gradient()</c> 取 [首色标, 末色标] 并以 Repeat 展开。
/// 角度在起始角处回绕（u 从 1 跳回 0），与 CSS 相同。
/// </para>
/// </summary>
public sealed class ConicGradientBrush : GradientBrush
{
    public ConicGradientBrush(Point center, float startAngle, ReadOnlySpan<GradientStop> stops,
        Matrix3x2? transform = null)
        : this(center, startAngle, stops, SpreadMode.Pad, 0, 1, transform)
    {
    }

    public ConicGradientBrush(Point center, float startAngle, ReadOnlySpan<GradientStop> stops, SpreadMode spread,
        float sweepStart = 0, float sweepEnd = 1, Matrix3x2? transform = null)
        : base(stops, spread, transform ?? Matrix3x2.Identity)
    {
        Center = center;
        StartAngle = startAngle;
        SweepStart = sweepStart;
        SweepEnd = sweepEnd;
    }

    public ConicGradientBrush(Point center, float startAngle, IReadOnlyList<GradientStop> stops,
        Matrix3x2? transform = null)
        : this(center, startAngle, stops, SpreadMode.Pad, 0, 1, transform)
    {
    }

    /// <param name="sweepStart">t = 0 对应的转数（整圈为 1）。</param>
    /// <param name="sweepEnd">t = 1 对应的转数；与 <paramref name="sweepStart"/> 相同（或非有限）时整个渐变取 Pad 的端点色。</param>
    public ConicGradientBrush(Point center, float startAngle, IReadOnlyList<GradientStop> stops, SpreadMode spread,
        float sweepStart = 0, float sweepEnd = 1, Matrix3x2? transform = null)
        : base(stops, spread, transform ?? Matrix3x2.Identity)
    {
        Center = center;
        StartAngle = startAngle;
        SweepStart = sweepStart;
        SweepEnd = sweepEnd;
    }

    public Point Center { get; }

    /// <summary>起始角（弧度），0 指向 +x 方向。</summary>
    public float StartAngle { get; }

    /// <summary>t = 0 处的转数（自起始角顺时针，整圈为 1）。</summary>
    public float SweepStart { get; }

    /// <summary>t = 1 处的转数。</summary>
    public float SweepEnd { get; }

    /// <summary>
    /// 转数 → t 的仿射参数：t = (u − <paramref name="bias"/>) · <paramref name="scale"/>。区间退化（长度为 0、非有限）时 scale 为 0，
    /// t 恒为 −bias·0 = 0 再经展开模式（Pad 取首色标；与 CSS 退化渐变取最后色标不同，调用方应先处理退化的 CSS 渐变）。
    /// 软件与 GPU 后端共用。
    /// </summary>
    public void SweepParameters(out float bias, out float scale)
    {
        float span = SweepEnd - SweepStart;
        bias = float.IsNaN(SweepStart) || float.IsInfinity(SweepStart) ? 0 : SweepStart;
        scale = span > 1e-6f && !float.IsInfinity(span) ? 1 / span : 0;
    }
}
