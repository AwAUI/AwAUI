using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading;
using AwAUI.Graphics;
using AwAUI.ColorFonts;
using AwAUI.Graphics.Text;

namespace AwAUI.Text.OpenType;

/// <summary>'name' 表中的常用名称。缺失的条目为 null。</summary>
public sealed class FontNames
{
    internal FontNames(ReadOnlySpan<byte> name)
    {
        Family = NameTable.Get(name, NameTable.Family);
        Subfamily = NameTable.Get(name, NameTable.Subfamily);
        FullName = NameTable.Get(name, NameTable.FullName);
        PostScriptName = NameTable.Get(name, NameTable.PostScriptName);
        TypographicFamily = NameTable.Get(name, NameTable.TypographicFamily);
        TypographicSubfamily = NameTable.Get(name, NameTable.TypographicSubfamily);
    }

    internal FontNames() { }

    /// <summary>nameID 1（旧式族名，每族最多四个风格）。</summary>
    public string? Family { get; }
    /// <summary>nameID 2。</summary>
    public string? Subfamily { get; }
    /// <summary>nameID 4。</summary>
    public string? FullName { get; }
    /// <summary>nameID 6。</summary>
    public string? PostScriptName { get; }
    /// <summary>nameID 16（排版族名，优先于 nameID 1）。</summary>
    public string? TypographicFamily { get; }
    /// <summary>nameID 17。</summary>
    public string? TypographicSubfamily { get; }
}

/// <summary>
/// OpenType / TrueType 字型（.ttf、.otf 或 .ttc 中的一个面），直接在字体字节上按需解析，只读取用到的表。
/// 必需表（head、hhea、maxp）损坏时加载失败并抛出 <see cref="InvalidFontException"/>；
/// 可选表（name、OS/2、post、kern、cmap、GSUB、GPOS、GDEF、CFF）损坏时视为不存在。
/// 轮廓：TrueType 'glyf'、'CFF '（含 CID 键字体）与 'CFF2'；其他格式经 <see cref="PlatformGlyphSource"/> 由平台提供。
/// </summary>
public sealed class OpenTypeFace : FontFace, IFontFileSource
{
    readonly SfntDirectory _directory;
    readonly HeadTable _head;
    readonly HheaTable _hhea;
    readonly HmtxTable _hmtx;
    readonly int _numGlyphs;
    readonly FontMetrics _metrics;
    readonly FontDescriptor _descriptor;
    readonly PlatformGlyphSource? _platform;
    readonly Os2Table? _os2;
    readonly PostTable? _post;

    OpenTypeFace(SfntDirectory directory, int faceIndex)
    {
        _directory = directory;
        FaceIndex = faceIndex;

        // Apple 纯位图字体以 'bhed' 代替 'head'（布局相同）
        if (!directory.TryGetTable(OpenTypeTag.Head, out var head) && !directory.TryGetTable(BhedTag, out head))
            throw new InvalidFontException("Missing required 'head' table.");
        if (!directory.TryGetTable(OpenTypeTag.Hhea, out var hhea)) throw new InvalidFontException("Missing required 'hhea' table.");
        if (!directory.TryGetTable(OpenTypeTag.Maxp, out var maxp)) throw new InvalidFontException("Missing required 'maxp' table.");
        _head = HeadTable.Parse(head.Span);
        _hhea = HheaTable.Parse(hhea.Span);
        _numGlyphs = MaxpTable.ParseNumGlyphs(maxp.Span);
        _hmtx = new HmtxTable(directory.GetTable(OpenTypeTag.Hmtx), _hhea.NumberOfHMetrics, _numGlyphs);

        Os2Table? os2 = TryParse(OpenTypeTag.OS2, t => Os2Table.Parse(t.Span));
        PostTable? post = TryParse(OpenTypeTag.Post, t => PostTable.Parse(t.Span));
        Names = TryParse(OpenTypeTag.Name, t => new FontNames(t.Span)) ?? new FontNames();

        if (directory.Contains(OpenTypeTag.Glyf) && directory.Contains(OpenTypeTag.Loca)) OutlineFormat = OutlineFormat.TrueType;
        else if (directory.Contains(OpenTypeTag.Cff)) OutlineFormat = OutlineFormat.Cff;
        else if (directory.Contains(OpenTypeTag.Cff2)) OutlineFormat = OutlineFormat.Cff2;
        else OutlineFormat = OutlineFormat.None;

        _os2 = os2;
        _post = post;
        _metrics = BuildMetrics(os2, post, null, null);
        _descriptor = BuildDescriptor(os2, post);
    }

    /// <summary>与 <paramref name="source"/> 共享字体数据，字形由平台字形源提供；可变字体的字重取平台实际生效的值。</summary>
    OpenTypeFace(OpenTypeFace source, PlatformGlyphSource platform)
    {
        _directory = source._directory;
        FaceIndex = source.FaceIndex;
        _head = source._head;
        _hhea = source._hhea;
        _hmtx = source._hmtx;
        _numGlyphs = source._numGlyphs;
        _metrics = source._metrics;
        _os2 = source._os2;
        _post = source._post;
        Names = source.Names;
        OutlineFormat = source.OutlineFormat == OutlineFormat.None ? OutlineFormat.Platform : source.OutlineFormat;
        var d = source._descriptor;
        _descriptor = source.HasWeightAxis ? new FontDescriptor(d.FamilyName, new FontWeight(platform.Weight), d.Style, d.Stretch) : d;
        _platform = platform;
    }

    static readonly uint BhedTag = OpenTypeTag.Make("bhed");
    static readonly uint WeightAxisTag = OpenTypeTag.Make("wght");

    /// <summary>是否有 'wght' 轴。</summary>
    internal bool HasWeightAxis
    {
        get
        {
            var axes = Axes;
            for (int i = 0; i < axes.Count; i++)
                if (axes[i].Tag == WeightAxisTag) return true;
            return false;
        }
    }

    /// <summary>引擎能否自行绘制该字型：有可解析的轮廓、彩色图层或位图。为 false 时即使 cmap 收录了码点也画不出任何内容。</summary>
    internal bool HasRenderableGlyphs => OutlineFormat != OutlineFormat.None || Colr is not null || Cbdt is not null || Sbix is not null;

    /// <summary>字型是否需要平台字形源：没有可解析的轮廓，或彩色位图是 Apple 私有的 'emjc' 格式。</summary>
    internal bool NeedsPlatformGlyphs => _platform is null && (!HasRenderableGlyphs || Sbix is { UsesEmjc: true });

    /// <summary>返回由平台字形源提供字形的同一字型。</summary>
    internal OpenTypeFace WithPlatformGlyphs(PlatformGlyphSource platform) => new(this, platform);

    T? TryParse<T>(uint tag, Func<ReadOnlyMemory<byte>, T?> parse) where T : class
    {
        if (!_directory.TryGetTable(tag, out var t)) return null;
        try
        {
            return parse(t);
        }
        catch (InvalidFontException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- 加载

    /// <summary>从字节加载一个字型。<paramref name="faceIndex"/> 用于 .ttc 集合。</summary>
    public static OpenTypeFace Load(ReadOnlyMemory<byte> data, int faceIndex = 0)
    {
        var dir = SfntDirectory.Read(data, faceIndex);
        return new OpenTypeFace(dir, faceIndex);
    }

    /// <summary>从文件加载一个字型。</summary>
    public static OpenTypeFace Load(string path, int faceIndex = 0) => Load(File.ReadAllBytes(path), faceIndex);

    /// <summary>加载文件中的全部字型（单字体文件返回一个）。</summary>
    public static IReadOnlyList<OpenTypeFace> LoadAll(ReadOnlyMemory<byte> data)
    {
        int count = SfntDirectory.GetFaceCount(data.Span);
        var faces = new OpenTypeFace[count];
        for (int i = 0; i < count; i++) faces[i] = Load(data, i);
        return faces;
    }

    /// <summary>文件中的字型数量（.ttc 为集合大小，否则为 1）。</summary>
    public static int GetFaceCount(ReadOnlySpan<byte> data) => SfntDirectory.GetFaceCount(data);

    /// <summary>不抛出异常的加载；数据无效或格式不受支持时返回 false。</summary>
    public static bool TryLoad(ReadOnlyMemory<byte> data, int faceIndex, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out OpenTypeFace? face)
    {
        try
        {
            face = Load(data, faceIndex);
            return true;
        }
        catch (Exception e) when (e is InvalidFontException or NotSupportedException or ArgumentOutOfRangeException)
        {
            face = null;
            return false;
        }
    }

    // ---------------------------------------------------------------- 属性

    ReadOnlyMemory<byte> IFontFileSource.FontFile => _directory.File;
    public int FaceIndex { get; }
    public FontNames Names { get; }
    public override FontDescriptor Descriptor => _descriptor;
    public override FontMetrics Metrics => _metrics;
    public override int GlyphCount => _numGlyphs;
    public override OutlineFormat OutlineFormat { get; }
    public override IReadOnlyList<VariationAxis> Axes => Fvar?.Axes ?? Array.Empty<VariationAxis>();
    public IReadOnlyList<NamedVariationInstance> NamedInstances => Fvar?.Instances ?? Array.Empty<NamedVariationInstance>();

    /// <summary>返回绑定了指定可变轴取值的 <see cref="FontFace"/>。</summary>
    public FontFace WithVariations(in FontVariation variation) =>
        variation.IsDefault || Fvar is null ? this : new VariedFontFace(this, variation);

    /// <summary>字体中存在的表。</summary>
    public IEnumerable<uint> TableTags => _directory.Tags;

    public override ReadOnlyMemory<byte> GetTable(uint tag) => _directory.GetTable(tag);

    // 延迟解析的表：null = 尚未解析，Absent = 不存在或损坏。结果不可变，并发时重复解析也无害
    static readonly object Absent = new();
    object? _cmap, _kern, _morx, _kerx, _glyf, _cff, _layout;
    object? _fvar, _avar, _gvar, _hvar, _mvar, _cpal, _colr, _sbix, _cbdt;

    /// <summary>OpenType 布局数据与整形计划缓存（<see cref="OpenTypeShaper"/> 使用）。</summary>
    internal Layout.OtFaceData LayoutData
    {
        get
        {
            if (Volatile.Read(ref _layout) is Layout.OtFaceData d) return d;
            var created = new Layout.OtFaceData(this);
            return Interlocked.CompareExchange(ref _layout, created, null) as Layout.OtFaceData ?? created;
        }
    }

    static T? Publish<T>(ref object? field, T? value) where T : class
    {
        Volatile.Write(ref field, (object?)value ?? Absent);
        return value;
    }

    internal CmapTable? Cmap => Volatile.Read(ref _cmap) is { } v
        ? v as CmapTable
        : Publish(ref _cmap, TryParse(OpenTypeTag.Cmap, CmapTable.Parse));

    internal KernTable? Kern => Volatile.Read(ref _kern) is { } v
        ? v as KernTable
        : Publish(ref _kern, TryParse(OpenTypeTag.Kern, KernTable.Parse));

    internal MorxTable? Morx => Volatile.Read(ref _morx) is { } v
        ? v as MorxTable
        : Publish(ref _morx, TryParse(OpenTypeTag.Morx, MorxTable.Parse));

    internal KerxTable? Kerx => Volatile.Read(ref _kerx) is { } v
        ? v as KerxTable
        : Publish(ref _kerx, TryParse(OpenTypeTag.Kerx, KerxTable.Parse));

    internal GlyfTable? Glyf => Volatile.Read(ref _glyf) is { } v
        ? v as GlyfTable
        : Publish(ref _glyf, OutlineFormat == OutlineFormat.TrueType && _head.IndexToLocFormat is 0 or 1
            ? new GlyfTable(GetTable(OpenTypeTag.Glyf), GetTable(OpenTypeTag.Loca), _head.IndexToLocFormat == 1, _numGlyphs)
            : null);

    /// <summary>'CFF ' 或 'CFF2' 表（<see cref="OutlineFormat"/> 为 Cff / Cff2 时）；损坏时为 null。</summary>
    internal CffTable? Cff => Volatile.Read(ref _cff) is { } v
        ? v as CffTable
        : Publish(ref _cff, OutlineFormat is OutlineFormat.Cff or OutlineFormat.Cff2
            ? TryParse(OutlineFormat == OutlineFormat.Cff2 ? OpenTypeTag.Cff2 : OpenTypeTag.Cff,
                t => CffTable.Parse(t, OutlineFormat == OutlineFormat.Cff2, _numGlyphs, Fvar?.Axes.Length ?? 0))
            : null);

    internal FvarTable? Fvar => Volatile.Read(ref _fvar) is { } v
        ? v as FvarTable
        : Publish(ref _fvar, TryParse(OpenTypeTag.Fvar,
            t => FvarTable.Parse(t, _directory.TryGetTable(OpenTypeTag.Name, out var n) ? n.Span : default)));

    internal AvarTable? Avar => Volatile.Read(ref _avar) is { } v ? v as AvarTable : LoadAvar();

    internal GvarTable? Gvar => Volatile.Read(ref _gvar) is { } v ? v as GvarTable : LoadGvar();

    internal HvarTable? Hvar => Volatile.Read(ref _hvar) is { } v ? v as HvarTable : LoadHvar();

    internal MvarTable? Mvar => Volatile.Read(ref _mvar) is { } v ? v as MvarTable : LoadMvar();

    // 解析单独成方法：lambda 捕获的局部变量会让闭包在属性入口处分配，缓存命中的热路径也躲不掉
    AvarTable? LoadAvar() => Publish(ref _avar, Fvar is { } fvar
        ? TryParse(OpenTypeTag.Avar, t => AvarTable.Parse(t, fvar.Axes.Length))
        : null);

    GvarTable? LoadGvar() => Publish(ref _gvar, Fvar is { } fvar
        ? TryParse(OpenTypeTag.Gvar, t => GvarTable.Parse(t, fvar.Axes.Length))
        : null);

    HvarTable? LoadHvar() => Publish(ref _hvar, Fvar is { } fvar
        ? TryParse(OpenTypeTag.Make("HVAR"), t => HvarTable.Parse(t, fvar.Axes.Length))
        : null);

    MvarTable? LoadMvar() => Publish(ref _mvar, Fvar is { } fvar
        ? TryParse(OpenTypeTag.Make("MVAR"), t => MvarTable.Parse(t, fvar.Axes.Length))
        : null);

    internal CpalTable? Cpal => Volatile.Read(ref _cpal) is { } v
        ? v as CpalTable
        : Publish(ref _cpal, TryParse(OpenTypeTag.Cpal, CpalTable.TryParse));

    internal ColrTable? Colr => Volatile.Read(ref _colr) is { } v
        ? v as ColrTable
        : Publish(ref _colr, TryParse(OpenTypeTag.Colr, ColrTable.TryParse));

    internal SbixTable? Sbix => Volatile.Read(ref _sbix) is { } v
        ? v as SbixTable
        : Publish(ref _sbix, TryParse(OpenTypeTag.Sbix, t => SbixTable.Parse(t, _numGlyphs)));

    internal CbdtTable? Cbdt => Volatile.Read(ref _cbdt) is { } v
        ? v as CbdtTable
        : Publish(ref _cbdt, _directory.TryGetTable(OpenTypeTag.Cblc, out var cblc)
            ? TryParse(OpenTypeTag.Cbdt, cbdt => CbdtTable.Parse(cblc, cbdt))
            : null);

    /// <summary>是否含有可用的水平成对字距（'kern' 格式 0）。</summary>
    public bool HasKerning => Kern is not null;

    // ---------------------------------------------------------------- 字形

    public override bool TryGetGlyph(int codePoint, out ushort glyph)
    {
        var cmap = Cmap;
        if (cmap is not null && (uint)codePoint <= 0x10FFFF)
        {
            ushort g;
            try
            {
                g = cmap.Map(codePoint);
            }
            catch (InvalidFontException)
            {
                g = 0;
            }
            if (g != 0 && g < _numGlyphs)
            {
                glyph = g;
                return true;
            }
        }
        glyph = 0;
        return false;
    }

    public override int GetAdvance(ushort glyph)
    {
        if (OutlineFormat == OutlineFormat.Platform && _platform!.TryGetAdvance(glyph, out int advance)) return advance;
        try
        {
            return _hmtx.GetAdvance(glyph);
        }
        catch (InvalidFontException)
        {
            return 0;
        }
    }

    /// <summary>字形的左侧支撑（设计单位）。</summary>
    public int GetLeftSideBearing(ushort glyph)
    {
        try
        {
            return _hmtx.GetLeftSideBearing(glyph);
        }
        catch (InvalidFontException)
        {
            return 0;
        }
    }

    /// <summary>指定可变轴取值下的前进量（设计单位）：'HVAR'，没有时用 'gvar' 幻影点。</summary>
    public int GetAdvance(ushort glyph, in FontVariation variation) => GetAdvance(glyph, GetInstance(variation));

    internal int GetAdvance(ushort glyph, VariationInstance? instance)
    {
        int advance = GetAdvance(glyph);
        if (instance is null || glyph >= _numGlyphs) return advance;
        try
        {
            if (Hvar is { } hvar)
            {
                var scalars = instance.HvarScalars ??= hvar.Store.ComputeScalars(instance.Coords);
                return RoundAdvance(advance + hvar.GetAdvanceDelta(glyph, scalars));
            }
            if (Glyf is { } glyf && Gvar is { } gvar)
            {
                var cache = instance.GvarAdvances ??= new int[_numGlyphs];
                int cached = Volatile.Read(ref cache[glyph]);
                if (cached != 0) return cached - 1;
                int result = advance;
                try
                {
                    glyf.GetPhantomDeltas(glyph, gvar, instance.Coords, out float left, out float right);
                    result = RoundAdvance(advance + right - left);
                }
                catch (InvalidFontException)
                {
                    // 损坏的字形：缓存默认步进，不在每次整形时重复抛异常
                }
                Volatile.Write(ref cache[glyph], result + 1);
                return result;
            }
        }
        catch (InvalidFontException)
        {
        }
        return advance;
    }

    static int RoundAdvance(float v) => v > 0 ? (int)MathF.Floor(Math.Min(v, 1 << 24) + 0.5f) : 0;

    // ---------------------------------------------------------------- 可变实例

    const int MaxInstances = 32;
    Dictionary<FontVariation, VariationInstance>? _instances;
    VariationInstance? _lastInstance;

    /// <summary>
    /// 轴取值对应的实例数据；默认实例、非可变字体与平台字形返回 null（走静态表的原有路径）。命中缓存时不分配。
    /// </summary>
    internal VariationInstance? GetInstance(in FontVariation variation)
    {
        if (variation.IsDefault || OutlineFormat == OutlineFormat.Platform || Fvar is not { } fvar || fvar.Axes.Length == 0) return null;
        var instance = Volatile.Read(ref _lastInstance);
        if (instance is null || !instance.Variation.Equals(variation))
        {
            var instances = _instances ?? Interlocked.CompareExchange(ref _instances, new(), null) ?? _instances;
            lock (instances)
            {
                if (!instances.TryGetValue(variation, out instance))
                {
                    var coords = new float[fvar.Axes.Length];
                    fvar.Normalize(variation, Avar, coords);
                    // 轴动画每帧都是新取值：超出上限时整体清空
                    if (instances.Count >= MaxInstances) instances.Clear();
                    instances[variation] = instance = new VariationInstance(variation, coords);
                }
            }
            Volatile.Write(ref _lastInstance, instance);
        }
        return instance.IsDefault ? null : instance;
    }

    public override int GetKerning(ushort left, ushort right)
    {
        var kern = Kern;
        if (kern is null) return 0;
        try
        {
            return kern.GetKerning(left, right);
        }
        catch (InvalidFontException)
        {
            return 0;
        }
    }

    public override bool TryGetGlyphBounds(ushort glyph, out Rect bounds)
    {
        bounds = default;
        if (OutlineFormat == OutlineFormat.Platform) return glyph < _numGlyphs && _platform!.TryGetGlyphBounds(glyph, out bounds);
        if (Cff is not null) return TryGetCffBounds(glyph, null, out bounds);
        var glyf = Glyf;
        if (glyf is null) return false;
        try
        {
            if (!glyf.TryGetBounds(glyph, out short xMin, out short yMin, out short xMax, out short yMax)) return false;
            if (xMax < xMin || yMax < yMin) return false;
            bounds = new Rect(xMin, -yMax, xMax - xMin, yMax - yMin);
            return true;
        }
        catch (InvalidFontException)
        {
            return false;
        }
    }

    /// <summary>CFF 没有逐字形的边界框：解码轮廓后计算（含曲线极值点）。</summary>
    bool TryGetCffBounds(ushort glyph, VariationInstance? instance, out Rect bounds)
    {
        bounds = default;
        var o = DecodeCff(glyph, instance);
        if (o is null || !o.TryGetBounds(out float x0, out float y0, out float x1, out float y1)) return false;
        bounds = new Rect(x0, -y1, x1 - x0, y1 - y0);
        return true;
    }

    [ThreadStatic] static CffInterpreter? t_cffInterpreter;
    [ThreadStatic] static CffTable? t_cffTable;
    [ThreadStatic] static CffOutline? t_cffOutline;

    /// <summary>解码 CFF 字形到线程内复用的缓冲；无效或损坏时返回 null。</summary>
    CffOutline? DecodeCff(ushort glyph, VariationInstance? instance)
    {
        var cff = Cff;
        if (cff is null || glyph >= _numGlyphs) return null;
        if (!ReferenceEquals(t_cffTable, cff))
        {
            t_cffInterpreter = new CffInterpreter(cff);
            t_cffTable = cff;
        }
        var outline = t_cffOutline ??= new CffOutline();
        try
        {
            float[]? scalars = null;
            if (instance is not null && cff.VariationStore is { } store)
                scalars = instance.CffScalars ??= store.ComputeScalars(instance.Coords);
            t_cffInterpreter!.Decode(glyph, outline, scalars);
            if (cff.TryGetDesignFontMatrix(glyph, _head.UnitsPerEm, out var fm))
                outline.ApplyMatrix(fm);
            return outline;
        }
        catch (InvalidFontException)
        {
            return null;
        }
    }

    [ThreadStatic] static GlyphOutline? t_outline;

    public override bool GetOutline(ushort glyph, in FontVariation variation, PathBuilder sink, in Matrix3x2 transform)
    {
        if (sink is null) throw new ArgumentNullException(nameof(sink));
        if (glyph >= _numGlyphs) return false;
        // 字重已绑定在平台字形源上；其他显式的可变轴取值不生效
        if (OutlineFormat == OutlineFormat.Platform) return _platform!.GetOutline(glyph, sink, transform);
        if (OutlineFormat is OutlineFormat.Cff or OutlineFormat.Cff2)
        {
            var cff = DecodeCff(glyph, GetInstance(variation));
            if (cff is null) return false;
            cff.Emit(sink, transform);
            return true;
        }
        var glyf = Glyf;
        if (glyf is null) return false;
        var outline = t_outline ??= new GlyphOutline();
        try
        {
            if (GetInstance(variation) is { } instance && Gvar is { } gvar) glyf.Decode(glyph, outline, gvar, instance.Coords);
            else glyf.Decode(glyph, outline);
        }
        catch (InvalidFontException)
        {
            return false;
        }
        outline.Emit(sink, transform);
        return true;
    }

    /// <summary>获取应用可变轴取值后的精确字形边界框（设计单位，y 向下）。</summary>
    public bool TryGetGlyphBounds(ushort glyph, in FontVariation variation, out Rect bounds)
    {
        var varied = GetInstance(variation);
        if (varied is not null && OutlineFormat == OutlineFormat.Cff2) return TryGetCffBounds(glyph, varied, out bounds);
        if (varied is not { } instance || Gvar is not { } gvar || OutlineFormat != OutlineFormat.TrueType)
            return TryGetGlyphBounds(glyph, out bounds);
        bounds = default;
        var glyf = Glyf;
        if (glyf is null || glyph >= _numGlyphs) return false;
        var outline = t_outline ??= new GlyphOutline();
        try
        {
            glyf.Decode(glyph, outline, gvar, instance.Coords);
        }
        catch (InvalidFontException)
        {
            return false;
        }
        if (outline.PointCount == 0) return false;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in outline.Points)
        {
            if (p.X < minX) minX = p.X;
            if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.Y > maxY) maxY = p.Y;
        }
        bounds = new Rect(minX, -maxY, maxX - minX, maxY - minY);
        return true;
    }

    /// <summary>读取 COLR v0 彩色字形的分层矢量列表（底层到顶层）。</summary>
    public bool TryGetColorGlyphLayers(ushort glyph, out IReadOnlyList<ColorGlyphLayer> layers, int paletteIndex = 0)
    {
        var colr = Colr;
        if (colr is not null && colr.TryGetV0LayerRange(glyph, out int first, out int count))
        {
            var cpal = Cpal;
            var arr = new ColorGlyphLayer[count];
            for (int i = 0; i < count; i++)
            {
                colr.GetV0Layer(first + i, out ushort layerGid, out ushort palIdx);
                Color? color = null;
                if (palIdx != 0xFFFF && cpal is not null && cpal.TryGetColor(paletteIndex, palIdx, out var c))
                    color = c;
                arr[i] = new ColorGlyphLayer(layerGid, palIdx, color);
            }
            layers = arr;
            return true;
        }
        layers = Array.Empty<ColorGlyphLayer>();
        return false;
    }

    /// <summary>
    /// COLR v1 彩色字形的墨迹范围（设计单位、y 向下，与 <see cref="TryGetGlyphBounds(ushort, out Rect)"/> 一致）：ClipList 的裁剪框，
    /// 没有裁剪框时为绘制图里各 PaintGlyph 轮廓（经变换）的并集。v1 字形的基字形通常没有轮廓，不能用轮廓包围盒。
    /// </summary>
    internal bool TryGetColrV1Bounds(ushort glyph, in FontVariation variation, out Rect bounds)
    {
        bounds = default;
        if (Colr?.GetV1Glyph(glyph) is not { } g) return false;
        if (g.ClipBox is { } b)
        {
            bounds = new Rect(b.XMin, -b.YMax, b.XMax - b.XMin, b.YMax - b.YMin);
            return true;
        }
        return g.TryGetPaintBounds(this, variation, Matrix3x2.CreateScale(1, -1), out bounds, out _);
    }

    /// <summary>读取 sbix 或 CBDT/CBLC 位图彩色字形。</summary>
    public bool TryGetBitmapGlyph(ushort glyph, float size, out BitmapGlyphData bitmap)
    {
        var sbix = Sbix;
        if (sbix is not null && sbix.TryGetGlyph(glyph, size, out bitmap)) return true;
        var cbdt = Cbdt;
        if (cbdt is not null && cbdt.TryGetGlyph(glyph, size, out bitmap)) return true;
        bitmap = default;
        return false;
    }

    /// <summary>解码字形的原始 TrueType 轮廓（测试与诊断用）。</summary>
    internal GlyphOutline? DecodeOutline(ushort glyph)
    {
        var glyf = Glyf;
        if (glyf is null) return null;
        var outline = new GlyphOutline();
        glyf.Decode(glyph, outline);
        return outline;
    }

    /// <summary>平台字形源绘制的彩色字形；COLR 与 PNG 位图由渲染后端直接读表，这里返回 null。</summary>
    public override GlyphImage? GetColorGlyph(ushort glyph, float size) => _platform?.GetColorGlyph(glyph, size);

    // ---------------------------------------------------------------- 度量与描述符

    /// <summary>指定可变轴取值下的全局度量（'MVAR'）；默认实例、没有 'MVAR' 时与 <see cref="Metrics"/> 相同。</summary>
    public FontMetrics GetMetrics(in FontVariation variation)
    {
        if (GetInstance(variation) is not { } instance || Mvar is not { } mvar) return _metrics;
        if (instance.Metrics is { } cached) return cached.Value;
        FontMetrics result;
        try
        {
            result = BuildMetrics(_os2, _post, mvar, mvar.Store.ComputeScalars(instance.Coords));
        }
        catch (InvalidFontException)
        {
            result = _metrics;
        }
        instance.Metrics = new(result);
        return result;
    }

    /// <summary>字型在样式给定的轴取值下的度量；<paramref name="variation"/> 非默认时覆盖字型视图上绑定的取值（与轮廓一致）。</summary>
    internal static FontMetrics MetricsFor(FontFace face, in FontVariation variation)
    {
        if (variation.IsDefault) return face.Metrics;
        var openType = face as OpenTypeFace ?? (face as VariedFontFace)?.Inner;
        return openType?.GetMetrics(variation) ?? face.Metrics;
    }

    /// <summary><paramref name="mvar"/> 为 null 时得到默认实例。度量来源的选择总是按默认实例的值，增量只改变数值。</summary>
    FontMetrics BuildMetrics(Os2Table? os2, PostTable? post, MvarTable? mvar, float[]? scalars)
    {
        int D(string tag) => mvar is null ? 0 : mvar.GetDelta(OpenTypeTag.Make(tag), scalars!);
        int ascDelta = D("hasc"), descDelta = D("hdsc"), gapDelta = D("hlgp");
        int winAscDelta = D("hcla"), winDescDelta = D("hcld");
        VerticalMetrics Line(VerticalMetrics m) => new(m.Ascender + ascDelta, m.Descender + descDelta, m.LineGap + gapDelta);

        var hhea = new VerticalMetrics(_hhea.Ascender, _hhea.Descender, _hhea.LineGap);
        var typo = os2 is { HasTypoMetrics: true } ? new VerticalMetrics(os2.TypoAscender, os2.TypoDescender, os2.TypoLineGap) : default;
        var win = os2 is { HasTypoMetrics: true } ? new VerticalMetrics(os2.WinAscent, -os2.WinDescent, 0) : default;

        var variedHhea = Line(hhea);
        var variedTypo = os2 is { HasTypoMetrics: true } ? Line(typo) : default;
        var variedWin = os2 is { HasTypoMetrics: true } ? new VerticalMetrics(win.Ascender + winAscDelta, win.Descender - winDescDelta, 0) : default;

        // 与 HarfBuzz / 浏览器一致：设置 USE_TYPO_METRICS 时用 typo，否则用 hhea；两者都为 0 时依次退回 typo、win、bbox
        VerticalMetrics chosen;
        if (os2 is { UseTypoMetrics: true } && (typo.Ascender != 0 || typo.Descender != 0)) chosen = variedTypo;
        else if (hhea.Ascender != 0 || hhea.Descender != 0) chosen = variedHhea;
        else if (typo.Ascender != 0 || typo.Descender != 0) chosen = variedTypo;
        else if (win.Ascender != 0 || win.Descender != 0) chosen = variedWin;
        else chosen = new VerticalMetrics(_head.YMax, _head.YMin, 0);

        int upem = _head.UnitsPerEm;
        int upemThickness = upem / 14;
        // 由字形轮廓推出的高度只在默认实例计算一次
        int xHeight = os2 is { XHeight: > 0 } ? os2.XHeight + D("xhgt") : mvar is null ? GlyphTop('x') : _metrics.XHeight;
        int capHeight = os2 is { CapHeight: > 0 } ? os2.CapHeight + D("cpht") : mvar is null ? GlyphTop('H') : _metrics.CapHeight;
        int underlineThickness = post is { UnderlineThickness: > 0 } ? post.UnderlineThickness + D("unds") : upemThickness;

        return new FontMetrics
        {
            UnitsPerEm = upem,
            Ascender = chosen.Ascender,
            Descender = chosen.Descender,
            LineGap = chosen.LineGap,
            Hhea = variedHhea,
            Typo = variedTypo,
            Win = variedWin,
            XHeight = xHeight,
            CapHeight = capHeight,
            UnderlinePosition = post is null ? -upem / 10 : post.UnderlinePosition + D("undo"),
            UnderlineThickness = underlineThickness,
            StrikeoutPosition = os2 is { StrikeoutPosition: > 0 } ? os2.StrikeoutPosition + D("stro") : (xHeight > 0 ? xHeight / 2 : upem / 4),
            StrikeoutThickness = os2 is { StrikeoutSize: > 0 } ? os2.StrikeoutSize + D("strs") : underlineThickness,
            ItalicAngle = post?.ItalicAngle ?? 0,
            IsFixedPitch = post?.IsFixedPitch ?? false,
            XMin = _head.XMin,
            YMin = _head.YMin,
            XMax = _head.XMax,
            YMax = _head.YMax,
            AdvanceWidthMax = _hhea.AdvanceWidthMax,
        };
    }

    /// <summary>OS/2 没有 x 高度或大写高度时，取对应字形边界框的顶部。</summary>
    int GlyphTop(char c)
    {
        if (!TryGetGlyph(c, out var g)) return 0;
        return TryGetGlyphBounds(g, out var b) ? (int)-b.Top : 0;
    }

    FontDescriptor BuildDescriptor(Os2Table? os2, PostTable? post)
    {
        string family = Names.TypographicFamily ?? Names.Family ?? Names.FullName ?? string.Empty;

        int weight;
        if (os2 is not null && os2.WeightClass >= 1 && os2.WeightClass <= 1000)
            // 少数旧字体使用 1–9 表示字重
            weight = os2.WeightClass < 10 ? os2.WeightClass * 100 : os2.WeightClass;
        else weight = _head.IsBold ? 700 : 400;

        FontStyle style;
        if (os2 is not null && os2.IsOblique) style = FontStyle.Oblique;
        else if ((os2 is not null && os2.IsItalic) || _head.IsItalic) style = FontStyle.Italic;
        // 两处标志位都未设置时（不少字体如此），依次回退到子族名称与 post.italicAngle
        else if (StyleFromName(Names.TypographicSubfamily) is { } s1) style = s1;
        else if (StyleFromName(Names.Subfamily) is { } s2) style = s2;
        else if (post is not null && post.ItalicAngle != 0) style = FontStyle.Italic;
        else style = FontStyle.Normal;

        var stretch = os2 is not null && os2.WidthClass >= 1 && os2.WidthClass <= 9 ? (FontStretch)os2.WidthClass : FontStretch.Normal;
        return new FontDescriptor(family, new FontWeight(weight), style, stretch);
    }

    /// <summary>从子族名称（如 "Medium Italic"、"Bold Oblique"）推断样式；无法判断时返回 null。</summary>
    static FontStyle? StyleFromName(string? subfamily)
    {
        if (string.IsNullOrEmpty(subfamily)) return null;
        if (subfamily!.IndexOf("Oblique", StringComparison.OrdinalIgnoreCase) >= 0 ||
            subfamily.IndexOf("Slanted", StringComparison.OrdinalIgnoreCase) >= 0) return FontStyle.Oblique;
        if (subfamily.IndexOf("Italic", StringComparison.OrdinalIgnoreCase) >= 0) return FontStyle.Italic;
        return null;
    }
}
