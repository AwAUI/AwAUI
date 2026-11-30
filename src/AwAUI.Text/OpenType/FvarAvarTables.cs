using System;
using System.Collections.Generic;
using AwAUI.Graphics.Text;

namespace AwAUI.Text.OpenType;

/// <summary>可变字体 'fvar' 表中的命名实例（如 "Bold"、"Condensed Light"）。</summary>
public sealed class NamedVariationInstance
{
    public NamedVariationInstance(string subfamilyName, string? postScriptName, VariationSetting[] coordinates)
    {
        SubfamilyName = subfamilyName ?? throw new ArgumentNullException(nameof(subfamilyName));
        PostScriptName = postScriptName;
        Coordinates = coordinates ?? throw new ArgumentNullException(nameof(coordinates));
    }

    public string SubfamilyName { get; }
    public string? PostScriptName { get; }
    public IReadOnlyList<VariationSetting> Coordinates { get; }

    public FontVariation ToFontVariation()
    {
        var arr = new VariationSetting[Coordinates.Count];
        for (int i = 0; i < arr.Length; i++) arr[i] = Coordinates[i];
        return new FontVariation(arr);
    }
}

/// <summary>'fvar' 表：可变字体轴与命名实例。</summary>
internal sealed class FvarTable
{
    public VariationAxis[] Axes { get; }
    public NamedVariationInstance[] Instances { get; }

    FvarTable(VariationAxis[] axes, NamedVariationInstance[] instances)
    {
        Axes = axes;
        Instances = instances;
    }

    public static FvarTable Parse(ReadOnlyMemory<byte> data, ReadOnlySpan<byte> nameTable)
    {
        var s = data.Span;
        if (s.Length < 16) throw new InvalidFontException("'fvar' table is too short.");
        int major = Be.U16(s, 0);
        if (major != 1) throw new InvalidFontException($"Unsupported 'fvar' major version {major}.");
        int axesOffset = Be.U16(s, 4);
        int axisCount = Be.U16(s, 8);
        int axisSize = Be.U16(s, 10);
        int instanceCount = Be.U16(s, 12);
        int instanceSize = Be.U16(s, 14);

        if (axisSize < 20) throw new InvalidFontException("'fvar' axisSize is too small.");
        long axesEnd = (long)axesOffset + (long)axisCount * axisSize;
        if (axesOffset < 16 || axesEnd > s.Length) throw new InvalidFontException("'fvar' axes array is out of range.");

        var axes = new VariationAxis[axisCount];
        for (int i = 0; i < axisCount; i++)
        {
            int p = axesOffset + i * axisSize;
            uint tag = Be.U32(s, p);
            float minVal = Be.Fixed(s, p + 4);
            float defVal = Be.Fixed(s, p + 8);
            float maxVal = Be.Fixed(s, p + 12);
            ushort flags = Be.U16(s, p + 16);
            ushort nameId = Be.U16(s, p + 18);
            string name = !nameTable.IsEmpty ? (NameTable.Get(nameTable, nameId) ?? OpenTypeTag.ToString(tag)) : OpenTypeTag.ToString(tag);
            axes[i] = new VariationAxis(tag, name, minVal, defVal, maxVal, (flags & 0x0001) != 0);
        }

        int minInstanceSize = 4 + axisCount * 4;
        var instances = Array.Empty<NamedVariationInstance>();
        if (instanceCount > 0 && instanceSize >= minInstanceSize)
        {
            long instEnd = axesEnd + (long)instanceCount * instanceSize;
            if (instEnd <= s.Length)
            {
                bool hasPsName = instanceSize >= minInstanceSize + 2;
                instances = new NamedVariationInstance[instanceCount];
                for (int i = 0; i < instanceCount; i++)
                {
                    int p = (int)axesEnd + i * instanceSize;
                    ushort subId = Be.U16(s, p);
                    string subName = !nameTable.IsEmpty ? (NameTable.Get(nameTable, subId) ?? string.Empty) : string.Empty;
                    var coords = new VariationSetting[axisCount];
                    for (int a = 0; a < axisCount; a++)
                    {
                        float v = Be.Fixed(s, p + 4 + a * 4);
                        coords[a] = new VariationSetting(axes[a].Tag, v);
                    }
                    string? psName = null;
                    if (hasPsName)
                    {
                        ushort psId = Be.U16(s, p + 4 + axisCount * 4);
                        if (psId != 0xFFFF && !nameTable.IsEmpty) psName = NameTable.Get(nameTable, psId);
                    }
                    instances[i] = new NamedVariationInstance(subName, psName, coords);
                }
            }
        }

        return new FvarTable(axes, instances);
    }

    /// <summary>把用户轴坐标夹紧、归一化到 [-1, 1] 并应用可选的 'avar' 分段映射。</summary>
    public void Normalize(in FontVariation variation, AvarTable? avar, Span<float> normalizedOut)
    {
        int n = Math.Min(Axes.Length, normalizedOut.Length);
        var settings = variation.Settings;
        for (int i = 0; i < n; i++)
        {
            var axis = Axes[i];
            float v = axis.DefaultValue;
            // 后设置者胜，与 CSS font-variation-settings 一致
            for (int k = 0; k < settings.Length; k++)
            {
                if (settings[k].Tag == axis.Tag) v = settings[k].Value;
            }
            if (v < axis.MinValue) v = axis.MinValue;
            else if (v > axis.MaxValue) v = axis.MaxValue;

            float norm;
            if (v < axis.DefaultValue)
            {
                float denom = axis.DefaultValue - axis.MinValue;
                norm = denom > 0 ? (v - axis.DefaultValue) / denom : 0f;
            }
            else if (v > axis.DefaultValue)
            {
                float denom = axis.MaxValue - axis.DefaultValue;
                norm = denom > 0 ? (v - axis.DefaultValue) / denom : 0f;
            }
            else
            {
                norm = 0f;
            }

            if (norm < -1f) norm = -1f;
            else if (norm > 1f) norm = 1f;

            if (avar is not null) norm = avar.Map(i, norm);
            normalizedOut[i] = norm;
        }
    }
}

/// <summary>'avar' 表：轴坐标的分段线性映射。</summary>
internal sealed class AvarTable
{
    readonly (float From, float To)[][] _maps;

    AvarTable((float From, float To)[][] maps) => _maps = maps;

    public int AxisCount => _maps.Length;

    public static AvarTable Parse(ReadOnlyMemory<byte> data, int expectedAxisCount)
    {
        var s = data.Span;
        if (s.Length < 8) throw new InvalidFontException("'avar' table is too short.");
        int major = Be.U16(s, 0);
        if (major != 1) throw new InvalidFontException($"Unsupported 'avar' major version {major}.");
        int axisCount = Be.U16(s, 6);
        if (axisCount != expectedAxisCount) throw new InvalidFontException("'avar' axisCount does not match 'fvar'.");

        var maps = new (float From, float To)[axisCount][];
        int p = 8;
        for (int i = 0; i < axisCount; i++)
        {
            int count = Be.U16(s, p);
            p += 2;
            if (p + (long)count * 4 > s.Length) throw new InvalidFontException("'avar' segment map is truncated.");
            var arr = new (float From, float To)[count];
            for (int j = 0; j < count; j++)
            {
                float from = Be.F2Dot14(s, p);
                float to = Be.F2Dot14(s, p + 2);
                p += 4;
                arr[j] = (from, to);
            }
            maps[i] = arr;
        }
        return new AvarTable(maps);
    }

    public float Map(int axisIndex, float normalized)
    {
        if ((uint)axisIndex >= (uint)_maps.Length) return normalized;
        var map = _maps[axisIndex];
        if (map.Length == 0) return normalized;
        if (normalized <= map[0].From) return Clamp(map[0].To);
        if (normalized >= map[map.Length - 1].From) return Clamp(map[map.Length - 1].To);

        for (int i = 0; i < map.Length - 1; i++)
        {
            var a = map[i];
            var b = map[i + 1];
            if (normalized <= b.From)
            {
                float span = b.From - a.From;
                if (span <= 0f) return Clamp(b.To);
                float t = (normalized - a.From) / span;
                return Clamp(a.To + t * (b.To - a.To));
            }
        }
        return normalized;
    }

    static float Clamp(float v) => v < -1f ? -1f : (v > 1f ? 1f : v);
}
