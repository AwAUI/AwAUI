using System;
using System.Collections.Generic;

namespace AwAUI.Tests.Shared;

/// <summary>
/// 测试用的 'COLR' v1 表构造器（AwAUI.Text.UnitTests 与 AwAUI.RenderTests 共用）：BaseGlyphList、LayerList、ClipList 与任意绘制表。
/// 绘制表之间的 Offset24 引用按拓扑序（父在前）布局，所以共享子图可以直接复用同一个 <see cref="Paint"/> 对象；
/// 成环只能经 PaintColrLayers（LayerList 索引）或 PaintColrGlyph（字形 ID）构造，与真实字体一样。
/// </summary>
public sealed class ColrV1TableBuilder
{
    /// <summary>一张绘制表（或颜色线、仿射矩阵等子表）：原始字节加上要回填的 Offset24 字段。</summary>
    public sealed class Paint
    {
        public Paint(byte[] body, params (int Position, Paint Target)[] links)
        {
            Body = body;
            Links = links;
        }

        public byte[] Body { get; }
        public (int Position, Paint Target)[] Links { get; }
        internal int Offset = -1;
    }

    public List<(ushort Glyph, Paint Paint)> BaseGlyphs { get; } = new();
    public List<Paint> Layers { get; } = new();
    public List<(ushort Start, ushort End, short XMin, short YMin, short XMax, short YMax)> Clips { get; } = new();

    /// <summary>可选的 v0 BaseGlyphRecord / LayerRecord（同一张表兼容 v0 渲染器）。</summary>
    public List<(ushort Glyph, (ushort Glyph, ushort Palette)[] Layers)> V0Glyphs { get; } = new();

    // ---------------------------------------------------------------- 绘制表工厂

    public static Paint ColrLayers(byte count, uint firstLayerIndex)
    {
        var b = new byte[6];
        b[0] = 1; b[1] = count; U32(b, 2, firstLayerIndex);
        return new Paint(b);
    }

    public static Paint Solid(ushort palette, float alpha = 1f, bool variable = false)
    {
        var b = new byte[variable ? 9 : 5];
        b[0] = (byte)(variable ? 3 : 2); U16(b, 1, palette); F2Dot14(b, 3, alpha);
        return new Paint(b);
    }

    public static Paint ColorLine(byte extend, params (float Offset, ushort Palette, float Alpha)[] stops)
    {
        var b = new byte[3 + stops.Length * 6];
        b[0] = extend; U16(b, 1, (ushort)stops.Length);
        for (int i = 0; i < stops.Length; i++)
        {
            F2Dot14(b, 3 + i * 6, stops[i].Offset);
            U16(b, 5 + i * 6, stops[i].Palette);
            F2Dot14(b, 7 + i * 6, stops[i].Alpha);
        }
        return new Paint(b);
    }

    public static Paint Linear(Paint colorLine, short x0, short y0, short x1, short y1, short x2, short y2)
    {
        var b = new byte[16];
        b[0] = 4;
        I16(b, 4, x0); I16(b, 6, y0); I16(b, 8, x1); I16(b, 10, y1); I16(b, 12, x2); I16(b, 14, y2);
        return new Paint(b, (1, colorLine));
    }

    public static Paint Radial(Paint colorLine, short x0, short y0, ushort r0, short x1, short y1, ushort r1)
    {
        var b = new byte[16];
        b[0] = 6;
        I16(b, 4, x0); I16(b, 6, y0); U16(b, 8, r0); I16(b, 10, x1); I16(b, 12, y1); U16(b, 14, r1);
        return new Paint(b, (1, colorLine));
    }

    /// <summary>扫掠渐变；角度为度数（写入时减去 +1.0 的偏置）。</summary>
    public static Paint Sweep(Paint colorLine, short cx, short cy, float startDegrees, float endDegrees)
    {
        var b = new byte[12];
        b[0] = 8;
        I16(b, 4, cx); I16(b, 6, cy); F2Dot14(b, 8, startDegrees / 180f - 1f); F2Dot14(b, 10, endDegrees / 180f - 1f);
        return new Paint(b, (1, colorLine));
    }

    public static Paint Glyph(ushort glyph, Paint child)
    {
        var b = new byte[6];
        b[0] = 10; U16(b, 4, glyph);
        return new Paint(b, (1, child));
    }

    public static Paint ColrGlyph(ushort glyph)
    {
        var b = new byte[3];
        b[0] = 11; U16(b, 1, glyph);
        return new Paint(b);
    }

    public static Paint Translate(Paint child, short dx, short dy)
    {
        var b = new byte[8];
        b[0] = 14; I16(b, 4, dx); I16(b, 6, dy);
        return new Paint(b, (1, child));
    }

    public static Paint Composite(Paint? source, byte mode, Paint? backdrop)
    {
        var b = new byte[8];
        b[0] = 32; b[4] = mode;
        var links = new List<(int, Paint)>();
        if (source is not null) links.Add((1, source));
        if (backdrop is not null) links.Add((5, backdrop));
        return new Paint(b, links.ToArray());
    }

    /// <summary>任意字节（用来构造损坏或未知格式的绘制表）。</summary>
    public static Paint Raw(params byte[] bytes) => new(bytes);

    // ---------------------------------------------------------------- 序列化

    public byte[] Build()
    {
        // 布局：表头 | v0 记录 | BaseGlyphList | LayerList | ClipList（+ ClipBox）| 绘制表（拓扑序）
        var order = new List<Paint>();
        var state = new Dictionary<Paint, int>(ReferenceEqualityComparer.Instance);
        void Visit(Paint p)
        {
            if (state.TryGetValue(p, out int s))
            {
                if (s == 1) throw new InvalidOperationException("Offset24 links must form a DAG.");
                return;
            }
            state[p] = 1;
            foreach (var (_, t) in p.Links) Visit(t);
            state[p] = 2;
            order.Add(p);
        }
        foreach (var (_, p) in BaseGlyphs) Visit(p);
        foreach (var p in Layers) Visit(p);
        order.Reverse();   // 逆后序：父在子之前

        var bytes = new List<byte>();
        bytes.AddRange(new byte[34]);
        int v0Base = 0, v0Layers = 0, numV0Layers = 0;
        if (V0Glyphs.Count > 0)
        {
            v0Base = bytes.Count;
            int first = 0;
            foreach (var (g, layers) in V0Glyphs)
            {
                Add16(bytes, g); Add16(bytes, (ushort)first); Add16(bytes, (ushort)layers.Length);
                first += layers.Length;
            }
            v0Layers = bytes.Count;
            foreach (var (_, layers) in V0Glyphs)
                foreach (var (g, pal) in layers) { Add16(bytes, g); Add16(bytes, pal); numV0Layers++; }
        }

        int bgl = bytes.Count;
        Add32(bytes, (uint)BaseGlyphs.Count);
        int bglRecords = bytes.Count;
        bytes.AddRange(new byte[BaseGlyphs.Count * 6]);

        int ll = 0, llRecords = 0;
        if (Layers.Count > 0)
        {
            ll = bytes.Count;
            Add32(bytes, (uint)Layers.Count);
            llRecords = bytes.Count;
            bytes.AddRange(new byte[Layers.Count * 4]);
        }

        int cl = 0;
        if (Clips.Count > 0)
        {
            cl = bytes.Count;
            bytes.Add(1);
            Add32(bytes, (uint)Clips.Count);
            int recs = bytes.Count;
            bytes.AddRange(new byte[Clips.Count * 7]);
            for (int i = 0; i < Clips.Count; i++)
            {
                var c = Clips[i];
                int box = bytes.Count - cl;
                bytes.Add(1);
                Add16(bytes, (ushort)c.XMin); Add16(bytes, (ushort)c.YMin); Add16(bytes, (ushort)c.XMax); Add16(bytes, (ushort)c.YMax);
                bytes[recs + i * 7] = (byte)(c.Start >> 8); bytes[recs + i * 7 + 1] = (byte)c.Start;
                bytes[recs + i * 7 + 2] = (byte)(c.End >> 8); bytes[recs + i * 7 + 3] = (byte)c.End;
                bytes[recs + i * 7 + 4] = (byte)(box >> 16); bytes[recs + i * 7 + 5] = (byte)(box >> 8); bytes[recs + i * 7 + 6] = (byte)box;
            }
        }

        foreach (var p in order)
        {
            p.Offset = bytes.Count;
            bytes.AddRange(p.Body);
        }
        var data = bytes.ToArray();
        foreach (var p in order)
        {
            foreach (var (pos, t) in p.Links)
            {
                int rel = t.Offset - p.Offset;
                data[p.Offset + pos] = (byte)(rel >> 16); data[p.Offset + pos + 1] = (byte)(rel >> 8); data[p.Offset + pos + 2] = (byte)rel;
            }
        }
        var sorted = new List<(ushort Glyph, Paint Paint)>(BaseGlyphs);
        sorted.Sort((a, b) => a.Glyph.CompareTo(b.Glyph));
        for (int i = 0; i < sorted.Count; i++)
        {
            U16(data, bglRecords + i * 6, sorted[i].Glyph);
            U32(data, bglRecords + i * 6 + 2, (uint)(sorted[i].Paint.Offset - bgl));
        }
        for (int i = 0; i < Layers.Count; i++) U32(data, llRecords + i * 4, (uint)(Layers[i].Offset - ll));

        U16(data, 0, 1);                                  // version
        U16(data, 2, (ushort)V0Glyphs.Count);
        U32(data, 4, (uint)v0Base);
        U32(data, 8, (uint)v0Layers);
        U16(data, 12, (ushort)numV0Layers);
        U32(data, 14, (uint)bgl);
        U32(data, 18, (uint)ll);
        U32(data, 22, (uint)cl);
        return data;
    }

    // ---------------------------------------------------------------- 字节

    public static byte[] Cpal(params (byte R, byte G, byte B, byte A)[] colors)
    {
        var data = new byte[14 + colors.Length * 4];
        U16(data, 2, (ushort)colors.Length);
        U16(data, 4, 1);
        U16(data, 6, (ushort)colors.Length);
        U32(data, 8, 14);
        for (int i = 0; i < colors.Length; i++)
        {
            data[14 + i * 4] = colors[i].B;
            data[15 + i * 4] = colors[i].G;
            data[16 + i * 4] = colors[i].R;
            data[17 + i * 4] = colors[i].A;
        }
        return data;
    }

    static void Add16(List<byte> b, ushort v) { b.Add((byte)(v >> 8)); b.Add((byte)v); }
    static void Add32(List<byte> b, uint v) { b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }
    public static void U16(byte[] b, int o, ushort v) { b[o] = (byte)(v >> 8); b[o + 1] = (byte)v; }
    public static void I16(byte[] b, int o, short v) => U16(b, o, (ushort)v);
    public static void U32(byte[] b, int o, uint v) { b[o] = (byte)(v >> 24); b[o + 1] = (byte)(v >> 16); b[o + 2] = (byte)(v >> 8); b[o + 3] = (byte)v; }
    public static void F2Dot14(byte[] b, int o, float v) => I16(b, o, (short)Math.Round(v * 16384f));
}
