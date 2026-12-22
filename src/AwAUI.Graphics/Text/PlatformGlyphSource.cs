using System.Numerics;

namespace AwAUI.Graphics.Text;

/// <summary>
/// 平台字形源：系统字体文件里有引擎不能解析的字形数据时（Apple 的 'hvgl' 轮廓、sbix 中的 'emjc' 位图），
/// 由平台文本栈（iOS 为 CoreText）给出轮廓、度量与彩色位图。码点映射、整形与行度量仍由字体文件的 OpenType 表决定，
/// 因此字形 ID 必须与文件中的一致。一个实例绑定一个字型与一个字重；不可变，可跨线程调用。
/// 坐标与 <see cref="FontFace"/> 相同：设计单位、y 向下、原点在基线上。
/// </summary>
public abstract class PlatformGlyphSource
{
    /// <summary>实际生效的字重（可变字体会被限制在字体支持的范围内）。</summary>
    public abstract int Weight { get; }

    /// <summary>把字形轮廓经 <paramref name="transform"/> 追加到 <paramref name="sink"/>。没有矢量轮廓时返回 false 且不写入；空字形返回 true。</summary>
    public abstract bool GetOutline(ushort glyph, PathBuilder sink, in Matrix3x2 transform);

    /// <summary>字形边界框。空字形或未知时返回 false。</summary>
    public abstract bool TryGetGlyphBounds(ushort glyph, out Rect bounds);

    /// <summary>字形在当前字重下的水平前进量。未知时返回 false，由调用方使用字体文件的默认值。</summary>
    public abstract bool TryGetAdvance(ushort glyph, out int advance);

    /// <summary>
    /// 彩色字形的位图；不是彩色字形时返回 null。<paramref name="size"/> 为设备像素字号。
    /// 每帧都会调用，实现应缓存结果，并用 <see cref="GlyphImage.EmSize"/> 说明位图按哪个字号绘制。
    /// </summary>
    public virtual GlyphImage? GetColorGlyph(ushort glyph, float size) => null;
}
