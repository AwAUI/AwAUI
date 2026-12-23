using System;
using System.Collections.Generic;
using System.Numerics;
using AwAUI.Text.OpenType;

namespace AwAUI.Graphics.Text;

/// <summary>绑定了默认可变轴取值的 <see cref="OpenTypeFace"/> 视图。</summary>
internal sealed class VariedFontFace : FontFace
{
    readonly OpenTypeFace _inner;
    readonly FontVariation _variation;
    readonly FontDescriptor _descriptor;

    public VariedFontFace(OpenTypeFace inner, in FontVariation variation)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _variation = variation;
        _descriptor = BuildDescriptor(inner.Descriptor, variation);
    }

    public OpenTypeFace Inner => _inner;
    public FontVariation Variation => _variation;

    public override FontDescriptor Descriptor => _descriptor;
    public override FontMetrics Metrics => _inner.GetMetrics(_variation);
    public override int GlyphCount => _inner.GlyphCount;
    public override OutlineFormat OutlineFormat => _inner.OutlineFormat;
    public override IReadOnlyList<VariationAxis> Axes => _inner.Axes;

    public override ReadOnlyMemory<byte> GetTable(uint tag) => _inner.GetTable(tag);
    public override bool TryGetGlyph(int codePoint, out ushort glyph) => _inner.TryGetGlyph(codePoint, out glyph);
    public override int GetAdvance(ushort glyph) => _inner.GetAdvance(glyph, _variation);
    public override int GetKerning(ushort left, ushort right) => _inner.GetKerning(left, right);

    public override bool TryGetGlyphBounds(ushort glyph, out Rect bounds) =>
        _inner.TryGetGlyphBounds(glyph, _variation, out bounds);

    public override bool GetOutline(ushort glyph, in FontVariation variation, PathBuilder sink, in Matrix3x2 transform) =>
        _inner.GetOutline(glyph, variation.IsDefault ? _variation : variation, sink, transform);

    public override GlyphImage? GetColorGlyph(ushort glyph, float size) => _inner.GetColorGlyph(glyph, size);

    static FontDescriptor BuildDescriptor(FontDescriptor d, in FontVariation variation)
    {
        var weight = d.Weight;
        var stretch = d.Stretch;
        foreach (var s in variation.Settings)
        {
            if (s.Tag == 0x77676874) // 'wght'
            {
                int w = (int)Math.Round(Math.Max(1, Math.Min(1000, s.Value)));
                weight = new FontWeight(w);
            }
            else if (s.Tag == 0x77647468) // 'wdth'
            {
                stretch = s.Value switch
                {
                    <= 56.25f => FontStretch.UltraCondensed,
                    <= 68.75f => FontStretch.ExtraCondensed,
                    <= 81.25f => FontStretch.Condensed,
                    <= 93.75f => FontStretch.SemiCondensed,
                    <= 106.25f => FontStretch.Normal,
                    <= 118.75f => FontStretch.SemiExpanded,
                    <= 137.5f => FontStretch.Expanded,
                    <= 175f => FontStretch.ExtraExpanded,
                    _ => FontStretch.UltraExpanded,
                };
            }
        }
        return new FontDescriptor(d.FamilyName, weight, d.Style, stretch);
    }
}

/// <summary><see cref="FontFace"/> 与 <see cref="GlyphRun"/> 的 M4 扩展方法（可变字体、彩色字形、精确墨迹包围盒）。</summary>
public static class FontFaceExtensions
{
    /// <summary>返回绑定了指定可变轴取值的 <see cref="FontFace"/>。</summary>
    public static FontFace WithVariations(this FontFace face, in FontVariation variation)
    {
        if (face is null) throw new ArgumentNullException(nameof(face));
        if (face is OpenTypeFace ot) return ot.WithVariations(variation);
        if (face is VariedFontFace vf) return vf.Inner.WithVariations(variation);
        return face;
    }

    /// <summary>读取 COLR v0 彩色字形的分层矢量列表（COLR v1 绘制图由渲染后端直接光栅化，不经过这里）。</summary>
    public static bool TryGetColorGlyphLayers(this FontFace face, ushort glyph, out IReadOnlyList<ColorGlyphLayer> layers, int paletteIndex = 0)
    {
        if (face is null) throw new ArgumentNullException(nameof(face));
        if (face is VariedFontFace vf) face = vf.Inner;
        if (face is OpenTypeFace ot) return ot.TryGetColorGlyphLayers(glyph, out layers, paletteIndex);
        layers = Array.Empty<ColorGlyphLayer>();
        return false;
    }

    /// <summary>读取 sbix 或 CBDT/CBLC 位图彩色字形。</summary>
    public static bool TryGetBitmapGlyph(this FontFace face, ushort glyph, float size, out BitmapGlyphData bitmap)
    {
        if (face is null) throw new ArgumentNullException(nameof(face));
        if (face is VariedFontFace vf) face = vf.Inner;
        if (face is OpenTypeFace ot) return ot.TryGetBitmapGlyph(glyph, size, out bitmap);
        bitmap = default;
        return false;
    }

    /// <summary>计算 <see cref="GlyphRun"/> 的逐字形实际墨迹包围盒（逻辑像素，相对绘制原点），而非 'head' 全局估计。</summary>
    public static Rect GetInkBounds(this GlyphRun run)
    {
        if (run is null) throw new ArgumentNullException(nameof(run));
        if (run.IsEmpty) return Rect.Empty;

        var face = run.Face;
        float size = run.Size;
        float scale = face.Metrics.GetScale(size);
        if (scale <= 0) return Rect.Empty;

        var glyphs = run.Glyphs;
        var positions = run.Positions;
        bool oblique = run.IsSyntheticOblique;
        bool bold = run.IsSyntheticBold;
        float boldExtent = bold ? GlyphRun.GetSyntheticBoldExtent(size) : 0f;
        float skew = GlyphRun.SyntheticObliqueSkew;
        var variation = run.Variation;
        if (variation.IsDefault && face is VariedFontFace vf) variation = vf.Variation;
        var otFace = face as OpenTypeFace ?? (face as VariedFontFace)?.Inner;

        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        bool any = false;

        for (int i = 0; i < glyphs.Length; i++)
        {
            var p = positions[i];
            if (float.IsNaN(p.X) || float.IsNaN(p.Y) || float.IsInfinity(p.X) || float.IsInfinity(p.Y))
                return new Rect(float.NaN, float.NaN, 0, 0);

            Rect gb;
            // COLR v1 彩色字形（如 Noto Color Emoji 的 COLRv1 版本）的基字形没有轮廓：用裁剪框 / 绘制图的范围
            bool hasBounds = otFace is not null && otFace.TryGetColrV1Bounds(glyphs[i], variation, out gb)
                || (otFace is not null && !variation.IsDefault
                    ? otFace.TryGetGlyphBounds(glyphs[i], variation, out gb)
                    : face.TryGetGlyphBounds(glyphs[i], out gb));
            if (!hasBounds || gb.Width <= 0 && gb.Height <= 0) continue;

            float l = gb.Left * scale;
            float t = gb.Top * scale;
            float r = gb.Right * scale;
            float b = gb.Bottom * scale;

            if (oblique)
            {
                float s0 = -b * skew, s1 = -t * skew;
                l += Math.Min(s0, s1);
                r += Math.Max(s0, s1);
            }
            if (bold)
            {
                l -= boldExtent;
                t -= boldExtent;
                r += boldExtent;
                b += boldExtent;
            }

            minX = Math.Min(minX, p.X + l);
            minY = Math.Min(minY, p.Y + t);
            maxX = Math.Max(maxX, p.X + r);
            maxY = Math.Max(maxY, p.Y + b);
            any = true;
        }

        return any ? Rect.FromLTRB(minX, minY, maxX, maxY) : Rect.Empty;
    }
}
