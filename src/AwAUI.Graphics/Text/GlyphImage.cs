using System;

namespace AwAUI.Graphics.Text;

/// <summary>彩色字形的位图（sbix / CBDT 或光栅化后的 COLR）。</summary>
public sealed class GlyphImage
{
    public GlyphImage(Bitmap bitmap, Point origin, float scale)
    {
        Bitmap = bitmap ?? throw new ArgumentNullException(nameof(bitmap));
        Origin = origin;
        Scale = scale;
    }

    /// <summary>
    /// <paramref name="origin"/> 与 <paramref name="scale"/> 按字号 <paramref name="emSize"/> 给出，渲染时换算到实际字号；
    /// 同一张位图可以缓存后用于多个字号。
    /// </summary>
    public GlyphImage(Bitmap bitmap, Point origin, float scale, float emSize) : this(bitmap, origin, scale)
    {
        if (!(emSize > 0)) throw new ArgumentOutOfRangeException(nameof(emSize));
        EmSize = emSize;
    }

    public Bitmap Bitmap { get; }

    /// <summary><see cref="Origin"/> 与 <see cref="Scale"/> 所对应的字号；0 表示两者已经是逻辑像素，不再换算。</summary>
    public float EmSize { get; }

    /// <summary>位图左上角相对于字形原点（基线上）的偏移，逻辑像素，y 向下。</summary>
    public Point Origin { get; }

    /// <summary>位图像素到逻辑像素的比例。</summary>
    public float Scale { get; }
}
