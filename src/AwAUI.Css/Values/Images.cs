using System;
using System.Collections.Generic;
using System.Text;
using AwAUI.Css.Syntax;

namespace AwAUI.Css.Values;

/// <summary>图像计算值：<c>url()</c> 或渐变（<c>background-image</c> 的一层）。</summary>
public abstract class CssImage : IEquatable<CssImage>
{
    private protected CssImage() { }

    public abstract bool Equals(CssImage? other);
    public override bool Equals(object? obj) => obj is CssImage i && Equals(i);
    public abstract override int GetHashCode();
}

/// <summary><c>url(...)</c> 图像。加载由上层负责，这里只保留 URL 文本作为计算值。</summary>
public sealed class UrlImage : CssImage
{
    public UrlImage(string url) => Url = url ?? throw new ArgumentNullException(nameof(url));

    public string Url { get; }

    public override bool Equals(CssImage? other) => other is UrlImage u && u.Url == Url;
    public override int GetHashCode() => Url.GetHashCode();
    public override string ToString() => "url(" + CssSerializer.SerializeString(Url) + ")";
}

/// <summary>渐变色标：颜色 + 可选位置；<see cref="IsHint"/> 为真表示颜色插值提示（只有位置）。</summary>
public readonly struct ColorStop : IEquatable<ColorStop>
{
    public ColorStop(CssColor color, LengthPercentage? position)
    {
        Color = color;
        Position = position;
        IsHint = false;
    }

    ColorStop(LengthPercentage hint)
    {
        Color = default;
        Position = hint;
        IsHint = true;
    }

    public static ColorStop Hint(LengthPercentage position) => new(position);

    public CssColor Color { get; }

    /// <summary>位置；未指定时为 null（按规范在相邻色标间均分）。百分比相对渐变线长度。</summary>
    public LengthPercentage? Position { get; }

    public bool IsHint { get; }

    public bool Equals(ColorStop other) => IsHint == other.IsHint && Color.Equals(other.Color) && Nullable.Equals(Position, other.Position);
    public override bool Equals(object? obj) => obj is ColorStop s && Equals(s);
    public override int GetHashCode() => HashCodeCompat.Combine(Color.GetHashCode(), Position.GetHashCode(), IsHint ? 1 : 0);

    public override string ToString()
    {
        if (IsHint) return Position!.Value.ToString();
        return Position is { } p ? Color + " " + p : Color.ToString();
    }
}

/// <summary><c>to &lt;corner&gt;</c> 方向（角度取决于盒子宽高比，绘制时计算）。</summary>
public enum GradientCorner : byte
{
    None,
    TopLeft,
    TopRight,
    BottomRight,
    BottomLeft,
}

/// <summary>渐变公共部分。</summary>
public abstract class Gradient : CssImage
{
    private protected Gradient(bool repeating, IReadOnlyList<ColorStop> stops)
    {
        Repeating = repeating;
        Stops = stops;
    }

    /// <summary><c>repeating-*-gradient()</c>。</summary>
    public bool Repeating { get; }

    /// <summary>色标与插值提示，按书写顺序（双位置色标已展开为两个色标）。</summary>
    public IReadOnlyList<ColorStop> Stops { get; }

    /// <summary>
    /// 书写的颜色插值空间（<c>linear-gradient(in oklab, …)</c>）；省略为 null —— 按 CSS Images 4，此时全部色标为旧式颜色语法
    /// 则在 sRGB 中插值，否则在 OkLab 中插值（由绘制一侧决定）。
    /// </summary>
    public CssColorSpace? Interpolation { get; internal set; }

    /// <summary>极坐标插值空间的色相插值方法。</summary>
    public CssHueInterpolation HueInterpolation { get; internal set; }

    private protected bool StopsEqual(Gradient other)
    {
        if (Repeating != other.Repeating || Stops.Count != other.Stops.Count || Interpolation != other.Interpolation || HueInterpolation != other.HueInterpolation) return false;
        for (int i = 0; i < Stops.Count; i++)
            if (!Stops[i].Equals(other.Stops[i])) return false;
        return true;
    }

    private protected int StopsHash()
    {
        int h = Repeating ? 1 : 0;
        for (int i = 0; i < Stops.Count; i++) h = HashCodeCompat.Combine(h, Stops[i].GetHashCode());
        return h;
    }

    private protected void WriteStops(StringBuilder sb)
    {
        for (int i = 0; i < Stops.Count; i++)
        {
            sb.Append(", ");
            sb.Append(Stops[i].ToString());
        }
    }
}

/// <summary><c>linear-gradient()</c> / <c>repeating-linear-gradient()</c>。</summary>
public sealed class LinearGradient : Gradient
{
    public LinearGradient(double angleDegrees, GradientCorner corner, bool repeating, IReadOnlyList<ColorStop> stops) : base(repeating, stops)
    {
        AngleDegrees = angleDegrees;
        Corner = corner;
    }

    /// <summary>渐变线角度（度，0 = 向上，90 = 向右）。<see cref="Corner"/> 非 None 时无意义。</summary>
    public double AngleDegrees { get; }

    /// <summary><c>to top left</c> 等对角方向。</summary>
    public GradientCorner Corner { get; }

    public override bool Equals(CssImage? other)
        => other is LinearGradient g && g.AngleDegrees.Equals(AngleDegrees) && g.Corner == Corner && StopsEqual(g);

    public override int GetHashCode() => HashCodeCompat.Combine(AngleDegrees.GetHashCode(), (int)Corner, StopsHash());

    public override string ToString()
    {
        var sb = new StringBuilder(Repeating ? "repeating-linear-gradient(" : "linear-gradient(");
        sb.Append(Corner switch
        {
            GradientCorner.TopLeft => "to top left",
            GradientCorner.TopRight => "to top right",
            GradientCorner.BottomRight => "to bottom right",
            GradientCorner.BottomLeft => "to bottom left",
            _ => CssSerializer.FormatNumber(AngleDegrees) + "deg",
        });
        WriteStops(sb);
        sb.Append(')');
        return sb.ToString();
    }
}

/// <summary>径向渐变的形状。</summary>
public enum RadialShape : byte
{
    Ellipse,
    Circle,
}

/// <summary>径向渐变的尺寸关键字；<see cref="Explicit"/> 表示显式半径。</summary>
public enum RadialSizeKeyword : byte
{
    FarthestCorner,
    ClosestSide,
    ClosestCorner,
    FarthestSide,
    Explicit,
}

/// <summary><c>radial-gradient()</c> / <c>repeating-radial-gradient()</c>。</summary>
public sealed class RadialGradient : Gradient
{
    public RadialGradient(RadialShape shape, RadialSizeKeyword size, LengthPercentage radiusX, LengthPercentage radiusY,
        LengthPercentage centerX, LengthPercentage centerY, bool repeating, IReadOnlyList<ColorStop> stops) : base(repeating, stops)
    {
        Shape = shape;
        Size = size;
        RadiusX = radiusX;
        RadiusY = radiusY;
        CenterX = centerX;
        CenterY = centerY;
    }

    public RadialShape Shape { get; }

    public RadialSizeKeyword Size { get; }

    /// <summary>显式水平半径（圆形时两半径相同）。</summary>
    public LengthPercentage RadiusX { get; }

    public LengthPercentage RadiusY { get; }

    /// <summary>圆心，百分比相对背景定位区域。</summary>
    public LengthPercentage CenterX { get; }

    public LengthPercentage CenterY { get; }

    public override bool Equals(CssImage? other)
        => other is RadialGradient g && g.Shape == Shape && g.Size == Size && g.RadiusX.Equals(RadiusX) && g.RadiusY.Equals(RadiusY)
           && g.CenterX.Equals(CenterX) && g.CenterY.Equals(CenterY) && StopsEqual(g);

    public override int GetHashCode()
        => HashCodeCompat.Combine(HashCodeCompat.Combine((int)Shape, (int)Size, RadiusX.GetHashCode(), RadiusY.GetHashCode()),
            CenterX.GetHashCode(), CenterY.GetHashCode(), StopsHash());

    public override string ToString()
    {
        var sb = new StringBuilder(Repeating ? "repeating-radial-gradient(" : "radial-gradient(");
        sb.Append(Shape == RadialShape.Circle ? "circle" : "ellipse");
        switch (Size)
        {
            case RadialSizeKeyword.Explicit:
                sb.Append(' ').Append(RadiusX.ToString());
                if (Shape == RadialShape.Ellipse) sb.Append(' ').Append(RadiusY.ToString());
                break;
            case RadialSizeKeyword.ClosestSide: sb.Append(" closest-side"); break;
            case RadialSizeKeyword.ClosestCorner: sb.Append(" closest-corner"); break;
            case RadialSizeKeyword.FarthestSide: sb.Append(" farthest-side"); break;
        }
        sb.Append(" at ").Append(CenterX.ToString()).Append(' ').Append(CenterY.ToString());
        WriteStops(sb);
        sb.Append(')');
        return sb.ToString();
    }
}

/// <summary>
/// <c>conic-gradient()</c> / <c>repeating-conic-gradient()</c>。色标位置是相对整圈的百分比（角度已换算：90deg = 25%）。
/// </summary>
public sealed class ConicGradient : Gradient
{
    public ConicGradient(double fromDegrees, LengthPercentage centerX, LengthPercentage centerY, bool repeating, IReadOnlyList<ColorStop> stops) : base(repeating, stops)
    {
        FromDegrees = fromDegrees;
        CenterX = centerX;
        CenterY = centerY;
    }

    /// <summary>起始角（度，0 = 向上，顺时针）。</summary>
    public double FromDegrees { get; }

    public LengthPercentage CenterX { get; }

    public LengthPercentage CenterY { get; }

    public override bool Equals(CssImage? other)
        => other is ConicGradient g && g.FromDegrees.Equals(FromDegrees) && g.CenterX.Equals(CenterX) && g.CenterY.Equals(CenterY) && StopsEqual(g);

    public override int GetHashCode() => HashCodeCompat.Combine(FromDegrees.GetHashCode(), CenterX.GetHashCode(), CenterY.GetHashCode(), StopsHash());

    public override string ToString()
    {
        var sb = new StringBuilder(Repeating ? "repeating-conic-gradient(" : "conic-gradient(");
        sb.Append("from ").Append(CssSerializer.FormatNumber(FromDegrees)).Append("deg at ").Append(CenterX.ToString()).Append(' ').Append(CenterY.ToString());
        WriteStops(sb);
        sb.Append(')');
        return sb.ToString();
    }
}

/// <summary>图层列表（<c>background-image</c> 的计算值）。<c>none</c> 层以 null 表示。</summary>
public sealed class ImageList : IEquatable<ImageList>
{
    /// <summary>单层 <c>none</c>（初始值）。</summary>
    public static readonly ImageList None = new(new CssImage?[] { null });

    public ImageList(IReadOnlyList<CssImage?> layers)
    {
        if (layers is null || layers.Count == 0) throw new ArgumentException("至少需要一层。", nameof(layers));
        Layers = layers;
    }

    /// <summary>图层，第一个在最上面。</summary>
    public IReadOnlyList<CssImage?> Layers { get; }

    /// <summary>是否所有层都是 none。</summary>
    public bool IsNone
    {
        get
        {
            // 按下标遍历：foreach 经 IReadOnlyList 接口会装箱枚举器（绘制时每个盒每帧都要判断）
            var layers = Layers;
            for (int i = 0; i < layers.Count; i++)
                if (layers[i] is not null) return false;
            return true;
        }
    }

    public bool Equals(ImageList? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || other.Layers.Count != Layers.Count) return false;
        for (int i = 0; i < Layers.Count; i++)
        {
            var a = Layers[i];
            var b = other.Layers[i];
            if (a is null ? b is not null : !a.Equals(b)) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is ImageList l && Equals(l);

    public override int GetHashCode()
    {
        // 按下标遍历：foreach 经 IReadOnlyList 接口会装箱枚举器（样式共享按分组哈希，每个元素的样式计算都会调用）
        var layers = Layers;
        int h = layers.Count;
        for (int i = 0; i < layers.Count; i++) h = HashCodeCompat.Combine(h, layers[i]?.GetHashCode() ?? 0);
        return h;
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Layers.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(Layers[i]?.ToString() ?? "none");
        }
        return sb.ToString();
    }
}

/// <summary>一个阴影（<c>box-shadow</c> 的一项）。长度为 px。</summary>
public readonly struct Shadow : IEquatable<Shadow>
{
    public Shadow(float offsetX, float offsetY, float blur, float spread, CssColor color, bool inset)
    {
        OffsetX = offsetX;
        OffsetY = offsetY;
        Blur = blur;
        Spread = spread;
        Color = color;
        Inset = inset;
    }

    public float OffsetX { get; }
    public float OffsetY { get; }
    public float Blur { get; }
    public float Spread { get; }

    /// <summary>颜色；未指定时为 <c>currentColor</c>。</summary>
    public CssColor Color { get; }

    public bool Inset { get; }

    public bool Equals(Shadow o)
        => OffsetX.Equals(o.OffsetX) && OffsetY.Equals(o.OffsetY) && Blur.Equals(o.Blur) && Spread.Equals(o.Spread)
           && Color.Equals(o.Color) && Inset == o.Inset;

    public override bool Equals(object? obj) => obj is Shadow s && Equals(s);

    public override int GetHashCode()
        => HashCodeCompat.Combine(HashCodeCompat.Combine(OffsetX.GetHashCode(), OffsetY.GetHashCode(), Blur.GetHashCode(), Spread.GetHashCode()),
            Color.GetHashCode(), Inset ? 1 : 0);

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Color.ToString()).Append(' ')
          .Append(ValueText.Px(OffsetX)).Append(' ').Append(ValueText.Px(OffsetY)).Append(' ')
          .Append(ValueText.Px(Blur)).Append(' ').Append(ValueText.Px(Spread));
        if (Inset) sb.Append(" inset");
        return sb.ToString();
    }
}

/// <summary>阴影列表（<c>box-shadow</c> 的计算值）；<see cref="None"/> 表示 none。</summary>
public sealed class ShadowList : IEquatable<ShadowList>
{
    public static readonly ShadowList None = new(Array.Empty<Shadow>());

    public ShadowList(IReadOnlyList<Shadow> shadows) => Shadows = shadows ?? throw new ArgumentNullException(nameof(shadows));

    public IReadOnlyList<Shadow> Shadows { get; }

    public bool IsNone => Shadows.Count == 0;

    public bool Equals(ShadowList? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || other.Shadows.Count != Shadows.Count) return false;
        for (int i = 0; i < Shadows.Count; i++)
            if (!Shadows[i].Equals(other.Shadows[i])) return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is ShadowList l && Equals(l);

    public override int GetHashCode()
    {
        // 按下标遍历，不装箱枚举器（同 ImageList.GetHashCode）
        var shadows = Shadows;
        int h = shadows.Count;
        for (int i = 0; i < shadows.Count; i++) h = HashCodeCompat.Combine(h, shadows[i].GetHashCode());
        return h;
    }

    public override string ToString()
    {
        if (IsNone) return "none";
        var sb = new StringBuilder();
        for (int i = 0; i < Shadows.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(Shadows[i].ToString());
        }
        return sb.ToString();
    }
}

/// <summary><c>image-set()</c> 的一个候选：图像、分辨率（dppx）与可选的 MIME 类型。</summary>
public readonly struct ImageSetOption : IEquatable<ImageSetOption>
{
    public ImageSetOption(CssImage image, double resolution, string? type)
    {
        Image = image ?? throw new ArgumentNullException(nameof(image));
        Resolution = resolution;
        Type = type;
    }

    public CssImage Image { get; }

    /// <summary>分辨率（dppx，<c>1x</c> = 1）：图像的自然尺寸除以它得到 CSS 像素尺寸。省略时为 1。</summary>
    public double Resolution { get; }

    /// <summary><c>type("image/webp")</c> 中的 MIME 类型；省略为 null。</summary>
    public string? Type { get; }

    public bool Equals(ImageSetOption o) => Image.Equals(o.Image) && Resolution.Equals(o.Resolution) && Type == o.Type;
    public override bool Equals(object? obj) => obj is ImageSetOption o && Equals(o);
    public override int GetHashCode() => HashCodeCompat.Combine(Image.GetHashCode(), Resolution.GetHashCode(), Type?.GetHashCode() ?? 0);

    public override string ToString()
    {
        var s = Image + " " + CssSerializer.FormatNumber(Resolution) + "x";
        return Type is null ? s : s + " type(" + CssSerializer.SerializeString(Type) + ")";
    }
}

/// <summary>
/// <c>image-set()</c> / <c>-webkit-image-set()</c>（CSS Images 4 §2.2）的计算值：全部候选，以及按设备像素比
/// （<see cref="Media.MediaEnvironment.Resolution"/>）在计算值阶段选出的一个（<see cref="Selected"/>）。
/// 选择规则：跳过不支持的 <c>type()</c>；取分辨率不低于设备像素比的候选中最小的，没有则取分辨率最大的；分辨率相同取靠前的。
/// 没有可用候选时 <see cref="Selected"/> 为 null（按无效图像处理，即不绘制）。
/// </summary>
public sealed class ImageSet : CssImage
{
    public ImageSet(IReadOnlyList<ImageSetOption> options, int selectedIndex)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        if (selectedIndex < -1 || selectedIndex >= options.Count) throw new ArgumentOutOfRangeException(nameof(selectedIndex));
        SelectedIndex = selectedIndex;
    }

    public IReadOnlyList<ImageSetOption> Options { get; }

    /// <summary>选中的候选下标；-1 表示没有可用的候选。</summary>
    public int SelectedIndex { get; }

    /// <summary>选中的图像（<c>url()</c> 或渐变）；没有可用候选时为 null。</summary>
    public CssImage? Selected => SelectedIndex >= 0 ? Options[SelectedIndex].Image : null;

    /// <summary>选中图像的分辨率（dppx）；绘制时图像的自然尺寸除以它。没有可用候选时为 1。</summary>
    public double SelectedResolution => SelectedIndex >= 0 ? Options[SelectedIndex].Resolution : 1;

    /// <summary>
    /// 按设备像素比选择候选（见类型说明）。<paramref name="isTypeSupported"/> 为 null 时用 <see cref="IsSupportedType"/>。
    /// </summary>
    public static int Select(IReadOnlyList<ImageSetOption> options, double devicePixelRatio, Func<string, bool>? isTypeSupported = null)
    {
        if (!(devicePixelRatio > 0) || double.IsInfinity(devicePixelRatio)) devicePixelRatio = 1;
        isTypeSupported ??= IsSupportedType;
        int best = -1, largest = -1;
        for (int i = 0; i < options.Count; i++)
        {
            var o = options[i];
            if (o.Type is not null && !isTypeSupported(o.Type)) continue;
            if (largest < 0 || o.Resolution > options[largest].Resolution) largest = i;
            if (o.Resolution >= devicePixelRatio && (best < 0 || o.Resolution < options[best].Resolution)) best = i;
        }
        return best >= 0 ? best : largest;
    }

    /// <summary>
    /// 本框架能解码的图像 MIME 类型（AwAUI.Imaging 的 PNG/JPEG/GIF/WebP/BMP/ICO 与 AwAUI.Svg 的 SVG），ASCII 大小写不敏感，
    /// 忽略 <c>;</c> 之后的参数。
    /// </summary>
    public static bool IsSupportedType(string type)
    {
        if (type is null) return false;
        int semi = type.IndexOf(';');
        var t = CssSerializer.ToAsciiLower((semi >= 0 ? type.Substring(0, semi) : type).Trim());
        return t is "image/png" or "image/apng" or "image/jpeg" or "image/jpg" or "image/pjpeg" or "image/gif" or "image/webp"
            or "image/bmp" or "image/x-bmp" or "image/x-icon" or "image/vnd.microsoft.icon" or "image/svg+xml";
    }

    public override bool Equals(CssImage? other)
    {
        if (other is not ImageSet s || s.SelectedIndex != SelectedIndex || s.Options.Count != Options.Count) return false;
        for (int i = 0; i < Options.Count; i++)
            if (!Options[i].Equals(s.Options[i])) return false;
        return true;
    }

    public override int GetHashCode()
    {
        int h = SelectedIndex;
        foreach (var o in Options) h = HashCodeCompat.Combine(h, o.GetHashCode());
        return h;
    }

    /// <summary>序列化为（不带前缀的）<c>image-set()</c>，字符串候选写成 <c>url()</c>，分辨率统一为 <c>x</c>。</summary>
    public override string ToString()
    {
        var sb = new StringBuilder("image-set(");
        for (int i = 0; i < Options.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append(Options[i].ToString());
        }
        return sb.Append(')').ToString();
    }
}

/// <summary><c>image-set()</c> 的指定值：候选在计算值阶段计算并按环境的设备像素比选择（因此总是依赖上下文）。</summary>
internal sealed class SpecifiedImageSet : SpecifiedImage
{
    readonly SpecifiedImage[] _images;
    readonly double[] _resolutions;
    readonly string?[] _types;

    SpecifiedImageSet(SpecifiedImage[] images, double[] resolutions, string?[] types)
    {
        _images = images;
        _resolutions = resolutions;
        _types = types;
    }

    /// <summary>选择取决于环境的分辨率（缩放变化时重算）。</summary>
    public override bool IsContextDependent => true;

    public override CssImage Compute(in LengthContext context)
    {
        var options = new ImageSetOption[_images.Length];
        for (int i = 0; i < options.Length; i++) options[i] = new ImageSetOption(_images[i].Compute(context), _resolutions[i], _types[i]);
        return new ImageSet(options, ImageSet.Select(options, context.Environment.Media.Resolution));
    }

    /// <summary>
    /// <c>image-set( &lt;image-set-option&gt;# )</c>，<c>&lt;image-set-option&gt; = [ &lt;image&gt; | &lt;string&gt; ] [ &lt;resolution&gt; || type(&lt;string&gt;) ]?</c>。
    /// 分辨率单位为 x / dppx / dpi / dpcm，不能为负，省略为 1x；候选不能再是 <c>image-set()</c>。
    /// </summary>
    public static SpecifiedImageSet? Parse(IReadOnlyList<CssComponentValue> args)
    {
        var r = new ValueReader(args);
        var images = new List<SpecifiedImage>();
        var resolutions = new List<double>();
        var types = new List<string?>();
        while (true)
        {
            if (images.Count >= 1024) return null;
            var v = r.Next();
            SpecifiedImage? image = v switch
            {
                CssToken { Type: CssTokenType.String } s => new SpecifiedUrlImage(s.Value),
                CssFunction f when IsImageSet(f.Name) => null,
                _ => ValueParsers.Image(v),
            };
            if (image is null) return null;
            double? resolution = null;
            string? type = null;
            bool typeSet = false;
            while (!r.AtEnd && r.Peek() is not CssToken { Type: CssTokenType.Comma })
            {
                var m = r.Next();
                if (resolution is null && m is CssToken { Type: CssTokenType.Dimension } d)
                {
                    double factor = Media.MediaFeature.ResolutionFactor(CssSerializer.ToAsciiLower(d.Unit));
                    if (double.IsNaN(factor) || d.Number < 0) return null;
                    resolution = d.Number * factor;
                    continue;
                }
                if (!typeSet && m is CssFunction tf && CssSerializer.EqualsIgnoreAsciiCase(tf.Name, "type"))
                {
                    var tr = new ValueReader(tf.Arguments);
                    if (tr.Next() is not CssToken { Type: CssTokenType.String } ts || !tr.AtEnd) return null;
                    type = ts.Value;
                    typeSet = true;
                    continue;
                }
                return null;
            }
            images.Add(image);
            resolutions.Add(resolution ?? 1);
            types.Add(type);
            if (r.AtEnd) break;
            if (!r.TryComma() || r.AtEnd) return null;
        }
        return new SpecifiedImageSet(images.ToArray(), resolutions.ToArray(), types.ToArray());
    }

    public static bool IsImageSet(string name)
    {
        var n = CssSerializer.ToAsciiLower(name);
        return n is "image-set" or "-webkit-image-set";
    }
}
