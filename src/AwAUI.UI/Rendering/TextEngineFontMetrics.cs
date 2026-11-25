using System;
using System.Collections.Generic;
using AwAUI.Css;
using AwAUI.Css.Values;
using AwAUI.Graphics.Text;
using AwAUI.Text;

namespace AwAUI.UI;

/// <summary>
/// 字体相对单位（<c>ex</c>、<c>ch</c>、<c>cap</c>、<c>ic</c> 及其根单位）的度量来源：按 <c>font-family</c> 列表、字重与风格经文本引擎匹配
/// 第一可用字体（与段落排版使用同一个 <see cref="FontManager"/>），取 OS/2 的 x-height 与 cap-height、「0」与「水」的前进宽度。
/// 字体缺少某项度量时返回 NaN，由样式引擎按规范的回退值换算（cap-height 缺失时提供 ascent 作为回退）。
/// 结果由样式引擎按（族列表、字重、风格、字号）缓存；字体集合变化后 <see cref="RenderPipeline.InvalidateTextLayout"/> 清空缓存并重算依赖它的样式。
/// </summary>
internal sealed class TextEngineFontMetrics : CssFontMetricsProvider
{
    readonly TextEngine _text;

    public TextEngineFontMetrics(TextEngine text) => _text = text;

    public override CssFontMetrics GetMetrics(FontFamilyList families, float weight, CssFontStyle style, float fontSize)
    {
        var names = families.Families.Count == 0 ? _text.DefaultFontFamilies : Names(families);
        var query = new FontQuery(names, new FontWeight((int)Math.Round(Math.Max(1, Math.Min(1000, weight)))), style switch
        {
            CssFontStyle.Italic => FontStyle.Italic,
            CssFontStyle.Oblique => FontStyle.Oblique,
            _ => FontStyle.Normal,
        });
        FontFace? face;
        try
        {
            face = _text.Fonts.Match(query);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // 字体数据损坏等：按没有度量处理（回退值），不让样式计算失败
            face = null;
        }
        if (face is null) return CssFontMetrics.Unknown;
        var m = face.Metrics;
        float scale = m.GetScale(fontSize);
        if (!(scale > 0)) return CssFontMetrics.Unknown;
        return new CssFontMetrics(
            m.XHeight > 0 ? m.XHeight * scale : double.NaN,
            Advance(face, '0', scale),
            m.CapHeight > 0 ? m.CapHeight * scale : double.NaN,
            Advance(face, 0x6C34, scale),
            m.Ascender > 0 ? m.Ascender * scale : double.NaN);
    }

    static double Advance(FontFace face, int codePoint, float scale)
        => face.TryGetGlyph(codePoint, out var glyph) && glyph != 0 ? face.GetAdvance(glyph) * (double)scale : double.NaN;

    static IReadOnlyList<string> Names(FontFamilyList list)
    {
        var f = list.Families;
        var names = new string[f.Count];
        for (int i = 0; i < names.Length; i++) names[i] = f[i].Name;
        return names;
    }
}
