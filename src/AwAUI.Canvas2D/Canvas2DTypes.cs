using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Graphics;

namespace AwAUI.Canvas2D;

/// <summary>Fill winding rule matching HTML5 Canvas 2D (<c>"nonzero"</c> / <c>"evenodd"</c>).</summary>
public enum CanvasFillRule : byte
{
    NonZero = 0,
    EvenOdd = 1,
}

/// <summary>Horizontal text alignment matching HTML5 Canvas 2D <c>textAlign</c>.</summary>
public enum CanvasTextAlign : byte
{
    Start = 0,
    End = 1,
    Left = 2,
    Right = 3,
    Center = 4,
}

/// <summary>Vertical text baseline alignment matching HTML5 Canvas 2D <c>textBaseline</c>.</summary>
public enum CanvasTextBaseline : byte
{
    Top = 0,
    Hanging = 1,
    Middle = 2,
    Alphabetic = 3,
    Ideographic = 4,
    Bottom = 5,
}

/// <summary>Pattern tiling mode matching HTML5 Canvas 2D <c>createPattern</c>.</summary>
public enum CanvasPatternRepetition : byte
{
    Repeat = 0,
    RepeatX = 1,
    RepeatY = 2,
    NoRepeat = 3,
}

/// <summary>Composite and blend operations matching HTML5 Canvas 2D <c>globalCompositeOperation</c>.</summary>
public enum CanvasCompositeOperation : byte
{
    SourceOver = 0,
    SourceIn = 1,
    SourceOut = 2,
    SourceAtop = 3,
    DestinationOver = 4,
    DestinationIn = 5,
    DestinationOut = 6,
    DestinationAtop = 7,
    Lighter = 8,
    Copy = 9,
    Xor = 10,
    Multiply = 11,
    Screen = 12,
    Overlay = 13,
    Darken = 14,
    Lighten = 15,
    ColorDodge = 16,
    ColorBurn = 17,
    HardLight = 18,
    SoftLight = 19,
    Difference = 20,
    Exclusion = 21,
    Hue = 22,
    Saturation = 23,
    Color = 24,
    Luminosity = 25,
}

/// <summary>Text measurement result matching HTML5 Canvas 2D <c>TextMetrics</c>.</summary>
public readonly struct CanvasTextMetrics
{
    public float Width { get; init; }
    public float ActualBoundingBoxLeft { get; init; }
    public float ActualBoundingBoxRight { get; init; }
    public float ActualBoundingBoxAscent { get; init; }
    public float ActualBoundingBoxDescent { get; init; }
    public float FontBoundingBoxAscent { get; init; }
    public float FontBoundingBoxDescent { get; init; }
}

internal enum CanvasGradientKind : byte
{
    Linear = 0,
    Radial = 1,
    Conic = 2,
}

/// <summary>Mutable gradient builder matching HTML5 Canvas 2D <c>CanvasGradient</c>.</summary>
public sealed class CanvasGradient
{
    readonly CanvasGradientKind _kind;
    readonly Point _p0;
    readonly float _r0;
    readonly Point _p1;
    readonly float _r1;
    readonly float _startAngle;
    readonly List<GradientStop> _stops = new(4);
    Brush? _cachedBrush;

    internal CanvasGradient(Point start, Point end)
    {
        _kind = CanvasGradientKind.Linear;
        _p0 = start;
        _p1 = end;
    }

    internal CanvasGradient(Point focal, float focalRadius, Point center, float radius)
    {
        _kind = CanvasGradientKind.Radial;
        _p0 = focal;
        _r0 = focalRadius;
        _p1 = center;
        _r1 = radius;
    }

    internal CanvasGradient(float startAngle, Point center)
    {
        _kind = CanvasGradientKind.Conic;
        _startAngle = startAngle;
        _p1 = center;
    }

    public IReadOnlyList<GradientStop> Stops => _stops;

    public CanvasGradient AddColorStop(float offset, Color color)
    {
        if (float.IsNaN(offset) || offset < 0f || offset > 1f)
            throw new ArgumentOutOfRangeException(nameof(offset), "Gradient stop offset must be in [0, 1].");
        _stops.Add(new GradientStop(offset, color));
        _cachedBrush = null;
        return this;
    }

    public CanvasGradient AddColorStop(float offset, string cssColor)
    {
        if (!Canvas2DStyleParser.TryParseColor(cssColor, out var color))
            throw new FormatException($"Invalid CSS color '{cssColor}'.");
        return AddColorStop(offset, color);
    }

    internal Brush ToBrush()
    {
        if (_cachedBrush is not null) return _cachedBrush;
        if (_stops.Count == 0)
            return _cachedBrush = new SolidColorBrush(Color.Transparent);

        var ordered = new GradientStop[_stops.Count];
        _stops.CopyTo(ordered);
        Array.Sort(ordered, static (a, b) => a.Offset.CompareTo(b.Offset));

        _cachedBrush = _kind switch
        {
            CanvasGradientKind.Linear => new LinearGradientBrush(_p0, _p1, ordered, SpreadMode.Pad),
            CanvasGradientKind.Radial => new RadialGradientBrush(_p1, _r1, _p0, _r0, ordered, SpreadMode.Pad),
            _ => new ConicGradientBrush(_p1, _startAngle, ordered),
        };
        return _cachedBrush;
    }
}

/// <summary>Tiled bitmap pattern matching HTML5 Canvas 2D <c>CanvasPattern</c>.</summary>
public sealed class CanvasPattern
{
    public CanvasPattern(Bitmap image, CanvasPatternRepetition repetition = CanvasPatternRepetition.Repeat)
    {
        Image = image ?? throw new ArgumentNullException(nameof(image));
        Repetition = repetition;
        Transform = Matrix3x2.Identity;
    }

    public Bitmap Image { get; }
    public CanvasPatternRepetition Repetition { get; }
    public Matrix3x2 Transform { get; private set; }

    public void SetTransform(in Matrix3x2 transform) => Transform = transform;
}

internal enum CanvasStyleKind : byte
{
    Color = 0,
    Gradient = 1,
    Pattern = 2,
    Brush = 3,
    Invalid = 4,
}

/// <summary>
/// Discriminated paint style value for <see cref="Canvas2DContext.FillStyle"/> and
/// <see cref="Canvas2DContext.StrokeStyle"/>. Supports zero-allocation typed <see cref="Color"/> /
/// <see cref="CanvasGradient"/> / <see cref="CanvasPattern"/> / <see cref="Brush"/> as well as CSS color strings.
/// </summary>
public readonly struct CanvasStyle
{
    internal readonly CanvasStyleKind Kind;
    internal readonly Color ColorValue;
    internal readonly CanvasGradient? GradientValue;
    internal readonly CanvasPattern? PatternValue;
    internal readonly Brush? BrushValue;

    CanvasStyle(CanvasStyleKind kind)
    {
        Kind = kind;
        ColorValue = Color.Transparent;
        GradientValue = null;
        PatternValue = null;
        BrushValue = null;
    }

    public CanvasStyle(Color color)
    {
        Kind = CanvasStyleKind.Color;
        ColorValue = color;
        GradientValue = null;
        PatternValue = null;
        BrushValue = null;
    }

    public CanvasStyle(CanvasGradient gradient)
    {
        Kind = CanvasStyleKind.Gradient;
        ColorValue = Color.Transparent;
        GradientValue = gradient ?? throw new ArgumentNullException(nameof(gradient));
        PatternValue = null;
        BrushValue = null;
    }

    public CanvasStyle(CanvasPattern pattern)
    {
        Kind = CanvasStyleKind.Pattern;
        ColorValue = Color.Transparent;
        GradientValue = null;
        PatternValue = pattern ?? throw new ArgumentNullException(nameof(pattern));
        BrushValue = null;
    }

    public CanvasStyle(Brush brush)
    {
        Kind = CanvasStyleKind.Brush;
        ColorValue = Color.Transparent;
        GradientValue = null;
        PatternValue = null;
        BrushValue = brush ?? throw new ArgumentNullException(nameof(brush));
    }

    /// <summary>Sentinel returned by <see cref="FromCss"/> when a CSS color string cannot be parsed.</summary>
    public static CanvasStyle Invalid => new(CanvasStyleKind.Invalid);

    /// <summary>True when this value represents a valid paint style (not <see cref="Invalid"/>).</summary>
    public bool IsValid => Kind != CanvasStyleKind.Invalid;

    public static bool TryFromCss(string cssColor, out CanvasStyle style)
    {
        if (Canvas2DStyleParser.TryParseColor(cssColor, out var c))
        {
            style = new CanvasStyle(c);
            return true;
        }
        style = Invalid;
        return false;
    }

    public static CanvasStyle FromCss(string cssColor) =>
        TryFromCss(cssColor, out var style) ? style : Invalid;

    public static implicit operator CanvasStyle(Color color) => new(color);
    public static implicit operator CanvasStyle(CanvasGradient gradient) => new(gradient);
    public static implicit operator CanvasStyle(CanvasPattern pattern) => new(pattern);
    public static implicit operator CanvasStyle(Brush brush) => new(brush);
    public static implicit operator CanvasStyle(string cssColor) => FromCss(cssColor);
}
